using System.Collections;
using System.Collections.Generic;
using UnityEngine;

/// <summary>
/// Controls a single fighter's movement, attacks, and basic state (stun, block, jump).
/// Designed to be fed input by any IFighterInput provider (HumanInput, FighterAgent, AIInput).
/// This file is documented and mildly refactored for readability — behavior is unchanged.
/// </summary>
[RequireComponent(typeof(Rigidbody2D))]
public class FighterController : MonoBehaviour
{
    [Header("Config")]
    public FighterStats stats;              // ScriptableObject-like container for movement/attack numbers
    public WeaponData weapon;               // Weapon/attack timing and damage
    public Transform visual;                // Sprite root used to flip facing
    public bool Blocking => _blocking;      // Public read-only block state

    [Header("Hitbox")]
    public Hitbox hitbox;                   // Child object used for attack collisions
    public Transform weaponVisual;          // Optional sword sprite to show during attack

    [Header("Input Provider")]
    public MonoBehaviour inputSource;       // Must implement IFighterInput at runtime

    [Header("Physics")]
    public float groundNormalY = 0.65f;     // Minimum contact normal.y to treat as ground
    public LayerMask groundMask = ~0;       // Layers considered ground for jumping

    [Header("Demo")]
    [Tooltip("Multiplier applied to horizontal moveSpeed for demo (set < 1 to slow down).")]
    public float demoSpeedMultiplier = 1f;  // Use <1 for demonstration slow-down; keep 1.0 for training

    [Header("Movement Mode")]
    [Tooltip("When true, controller sets velocity directly (smoothed). When false, uses AddForce (legacy).")]
    public bool useVelocityControl = true;  // Toggle to revert to force-based movement if desired

    [Header("Attack Movement")]
    [Tooltip("Fraction of top move speed allowed while attacking (0..1)")]
    public float attackMoveSpeedMultiplier = 0.6f;
    [Tooltip("Fraction of acceleration applied while attacking when moving (0..1)")]
    public float attackAccelerationMultiplier = 0.5f;

    // ---- Private runtime state ----
    private IFighterInput _input;
    private Rigidbody2D _rb;
    private Health _health;

    private bool _attacking;
    private bool _recovering;
    private bool _stunned;
    private bool _blocking;
    private float _lastAttackTime;

    // Jump permission is tracked per-instance (do not mutate shared ScriptableObject)
    private bool _canJump;

    // Track ground contacts (handles multiple colliders touching)
    private readonly HashSet<Collider2D> _groundColliders = new HashSet<Collider2D>();

    // Track wall contacts (used by AI penalty logic in FighterAgent)
    private readonly HashSet<Collider2D> _wallColliders = new HashSet<Collider2D>();
    public bool IsTouchingWall => _wallColliders.Count > 0;

    // Facing cache so we only update hitbox offsets on facing changes
    private float _lastFacingSign = 1f;

    // Cache weapon visual base transforms so we can mirror/rotate correctly
    private Vector3 _weaponVisualBaseLocalPos;
    private Vector3 _weaponVisualBaseLocalScale;
    private Vector3 _weaponVisualBaseLocalEuler;

    // ---- Unity messages ----

    /// <summary>
    /// One-time initialization. Cache components, configure hitbox from WeaponData,
    /// enable interpolation to reduce jitter when velocity is set directly.
    /// </summary>
    void Awake()
    {
        _rb = GetComponent<Rigidbody2D>();
        // Improve visual smoothness when we set velocity directly in FixedUpdate.
        _rb.interpolation = RigidbodyInterpolation2D.Interpolate;

        _health = GetComponent<Health>();
        _input = inputSource as IFighterInput;

        // initialize instance jump flag from stats default
        _canJump = stats != null && stats.canJump;

        // Configure hitbox properties from the assigned WeaponData (if present)
        if (hitbox != null && weapon != null)
        {
            var box = hitbox.GetComponent<BoxCollider2D>();
            if (box != null)
            {
                box.size = weapon.boxSize;
                box.offset = weapon.localOffset;
            }
            hitbox.damage = weapon.damage;
            hitbox.knockback = weapon.knockback;
            hitbox.owner = transform;
        }

        // Initialize facing sign from visual's scale if available
        if (visual != null)
            _lastFacingSign = Mathf.Sign(visual.localScale.x);

        // Cache weapon visual base transforms (for mirroring/rotation)
        if (weaponVisual != null)
        {
            _weaponVisualBaseLocalPos = weaponVisual.localPosition;
            _weaponVisualBaseLocalScale = weaponVisual.localScale;
            _weaponVisualBaseLocalEuler = weaponVisual.localEulerAngles;
            weaponVisual.gameObject.SetActive(false);
        }

        // Ensure initial hitbox/weapon visuals are oriented correctly
        UpdateHitboxFacing();

        // Register to health events for stun/death handling
        if (_health != null)
        {
            _health.OnDamaged += _ => StartCoroutine(ApplyStun(stats.stunDuration));
            _health.OnDeath += () => enabled = false;
        }
    }

    /// <summary>
    /// Frame update: read input provider, handle attack start, update facing and jump.
    /// This runs every frame (not physics).
    /// </summary>
    void Update()
    {
        // Ensure input reference (inputSource may be assigned at runtime)
        if (_input == null) _input = inputSource as IFighterInput;
        if (_input == null) return;

        // Compute blocking flag (blocking reduces damage, handled elsewhere)
        _blocking = _input.BlockHeld && !_attacking && !_stunned;

        // Start attack if one-shot pressed
        if (_input.AttackPressed) TryAttack();

        // Flip the visual to face movement direction (if any)
        float move = _input.MoveAxis;
        if (Mathf.Abs(move) > 0.01f && visual != null)
        {
            float sign = Mathf.Sign(move);
            visual.localScale = new Vector3(sign, 1f, 1f);

            // Update hitbox/weapon facing only when sign changes
            if (!Mathf.Approximately(Mathf.Sign(_lastFacingSign), Mathf.Sign(sign)))
                UpdateHitboxFacing();
        }

        // Jump input handled here (one-shot impulse)
        if (_canJump && _input.JumpPressed && !_stunned)
        {
            _rb.AddForce(Vector2.up * stats.jumpForce, ForceMode2D.Impulse);
            _canJump = false;
        }
    }

    /// <summary>
    /// Physics update: move the character either by direct velocity control (smoothed)
    /// or by legacy force application. This is the heart of movement behaviour.
    /// </summary>
    void FixedUpdate()
    {
        if (_stunned) return;

        float inputAxis = _input?.MoveAxis ?? 0f;

        // Reduce top speed while attacking if configured
        float speedMultiplier = _attacking ? Mathf.Clamp01(attackMoveSpeedMultiplier) : 1f;
        float maxSpeed = stats.moveSpeed * speedMultiplier * demoSpeedMultiplier;

        // Desired horizontal velocity for this frame
        float desired = inputAxis * maxSpeed;
        float currentX = _rb.velocity.x;

        // If input is non-zero we treat it as "trying to move" otherwise decelerating
        bool tryingToMove = Mathf.Abs(desired) > 0.01f;
        float accel = tryingToMove ? stats.acceleration : stats.deceleration;

        // Reduce acceleration while attacking (tuning to keep steering but limit momentum)
        if (_attacking && tryingToMove)
        {
            accel *= Mathf.Clamp01(attackAccelerationMultiplier);
        }

        if (useVelocityControl)
        {
            // Treat accel as the max change in velocity per second (units/s^2 approximated).
            float maxDelta = accel * Time.fixedDeltaTime;
            float newX = Mathf.MoveTowards(currentX, desired, maxDelta);

            // Avoid tiny oscillations: snap when close to desired
            if (Mathf.Abs(newX - desired) < 0.01f)
            {
                newX = desired;
            }

            _rb.velocity = new Vector2(newX, _rb.velocity.y);

            // If attacking, enforce a hard cap so knockback or external forces can't exceed attack max
            if (_attacking)
            {
                float clampedX = Mathf.Clamp(_rb.velocity.x, -maxSpeed, maxSpeed);
                if (!Mathf.Approximately(clampedX, _rb.velocity.x))
                    _rb.velocity = new Vector2(clampedX, _rb.velocity.y);
            }
        }
        else
        {
            // Legacy force-based approach (left for compatibility / training experiments)
            float diff = desired - currentX;
            float force = Mathf.Clamp(diff * accel, -accel, accel);
            _rb.AddForce(new Vector2(force, 0f), ForceMode2D.Force);

            // Enforce cap while attacking
            if (_attacking)
            {
                float clampedX = Mathf.Clamp(_rb.velocity.x, -maxSpeed, maxSpeed);
                if (!Mathf.Approximately(clampedX, _rb.velocity.x))
                    _rb.velocity = new Vector2(clampedX, _rb.velocity.y);
            }
        }
    }

    // ---- Attack handling ----

    /// <summary>
    /// Attempts to begin an attack if cooldown/recovery/stun allow it.
    /// </summary>
    void TryAttack()
    {
        if (_stunned || _recovering) return;
        if (Time.time - _lastAttackTime < weapon.cooldown) return;
        if (_attacking) return;
        StartCoroutine(AttackRoutine());
    }

    /// <summary>
    /// Attack lifecycle coroutine: startup -> active (enable hitbox) -> recovery.
    /// </summary>
    IEnumerator AttackRoutine()
    {
        _attacking = true;
        _lastAttackTime = Time.time;

        // Startup (windup)
        yield return new WaitForSeconds(weapon.startup);

        // Active frames: enable hitbox and optional visual
        if (hitbox) hitbox.gameObject.SetActive(true);
        if (weaponVisual) weaponVisual.gameObject.SetActive(true);

        yield return new WaitForSeconds(weapon.active);

        // End active frames
        if (hitbox) hitbox.gameObject.SetActive(false);
        if (weaponVisual) weaponVisual.gameObject.SetActive(false);

        // Recovery (endlag)
        _recovering = true;
        yield return new WaitForSeconds(weapon.recovery);
        _recovering = false;
        _attacking = false;
    }

    /// <summary>
    /// Applies a stun for the configured duration. Blocking shortens stun.
    /// Also starts a short invulnerability window on the Health component.
    /// </summary>
    IEnumerator ApplyStun(float seconds)
    {
        if (_blocking)
        {
            seconds *= 0.4f; // milder stun while blocking
        }

        _stunned = true;
        if (_health != null)
        {
            StartCoroutine(_health.TempInvuln(stats.invulnAfterHit));
        }
        yield return new WaitForSeconds(seconds);
        _stunned = false;
    }

    // ---- Hitbox / visual facing helper ----

    /// <summary>
    /// Updates hitbox offset and weapon visual to match current facing direction.
    /// Call when visual scale flips.
    /// </summary>
    private void UpdateHitboxFacing()
    {
        if (hitbox == null || weapon == null || visual == null) return;

        var box = hitbox.GetComponent<BoxCollider2D>();
        if (box != null)
        {
            // Mirror the weapon offset on X according to facing sign
            var off = weapon.localOffset; // copy
            off.x = Mathf.Abs(off.x) * Mathf.Sign(visual.localScale.x);
            box.offset = off;

            // Also update weapon visual (position, flip, rotation) if present
            if (weaponVisual != null)
            {
                // Position weapon visual to match offset
                weaponVisual.localPosition = new Vector3(off.x, off.y, weaponVisual.localPosition.z);

                // Mirror scale X to match facing
                var vs = _weaponVisualBaseLocalScale;
                vs.x = Mathf.Abs(vs.x) * Mathf.Sign(visual.localScale.x);
                weaponVisual.localScale = vs;

                // Compute rotation so sprite points along the knockback direction
                float facing = Mathf.Sign(visual.localScale.x);
                Vector2 kb = weapon.knockback;
                Vector2 dir = new Vector2(Mathf.Abs(kb.x) * facing, kb.y);
                float angleDeg = Mathf.Atan2(dir.y, dir.x) * Mathf.Rad2Deg;

                // Apply rotation relative to cached base local Euler
                var euler = _weaponVisualBaseLocalEuler;
                euler.z = _weaponVisualBaseLocalEuler.z + angleDeg;
                weaponVisual.localEulerAngles = euler;
            }
        }

        _lastFacingSign = Mathf.Sign(visual.localScale.x);
    }

    // ---- Ground / wall collision detection ----

    // These handlers maintain sets of colliders that count as ground or wall so we can
    // reliably determine jump permission and whether the fighter is pinned to a wall.

    void OnCollisionEnter2D(Collision2D collision)
    {
        if (collision.collider.isTrigger) return;

        // Track wall contacts (walls should be tagged exactly "wall")
        if (collision.collider.CompareTag("wall"))
        {
            _wallColliders.Add(collision.collider);
        }

        // Only consider ground contacts for layers included in groundMask
        if ((groundMask.value & (1 << collision.collider.gameObject.layer)) == 0) return;

        foreach (var contact in collision.contacts)
        {
            if (contact.normal.y >= groundNormalY)
            {
                _groundColliders.Add(collision.collider);
                _canJump = true;
                break;
            }
        }
    }

    void OnCollisionStay2D(Collision2D collision)
    {
        if (collision.collider.isTrigger) return;

        // Maintain wall contact set while staying in contact
        if (collision.collider.CompareTag("wall"))
        {
            if (!_wallColliders.Contains(collision.collider))
                _wallColliders.Add(collision.collider);
        }

        if ((groundMask.value & (1 << collision.collider.gameObject.layer)) == 0) return;

        // If any contact qualifies as ground, keep it tracked
        foreach (var contact in collision.contacts)
        {
            if (contact.normal.y >= groundNormalY)
            {
                if (!_groundColliders.Contains(collision.collider))
                    _groundColliders.Add(collision.collider);
                _canJump = true;
                return;
            }
        }

        // If we reached here, the collision no longer has qualifying ground contacts
        if (_groundColliders.Remove(collision.collider) && _groundColliders.Count == 0)
        {
            _canJump = false;
        }
    }

    void OnCollisionExit2D(Collision2D collision)
    {
        if (collision.collider.isTrigger) return;

        // Remove from wall contact set on exit
        if (collision.collider.CompareTag("wall"))
        {
            _wallColliders.Remove(collision.collider);
        }

        // Remove from ground contacts on exit
        if ((groundMask.value & (1 << collision.collider.gameObject.layer)) == 0) return;

        if (_groundColliders.Remove(collision.collider) && _groundColliders.Count == 0)
        {
            _canJump = false;
        }
    }
}
