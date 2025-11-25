using System.Collections;
using System.Collections.Generic;
using UnityEngine;

/// <summary>
/// Active hitbox used during attack active frames. Damage, knockback and owner are configurable.
/// It is an enabled trigger only during the weapon's active window.
/// </summary>
[RequireComponent(typeof(BoxCollider2D))]
public class Hitbox : MonoBehaviour
{
    public LayerMask hurtboxLayers;
    public float damage = 10f;
    public Vector2 knockback = new Vector2(8, 3);
    public Transform owner;

    private BoxCollider2D _col;

    void Awake()
    {
        _col = GetComponent<BoxCollider2D>();
        _col.isTrigger = true;
        gameObject.SetActive(false); // only active during attack active frames
    }

    void OnTriggerEnter2D(Collider2D other)
    {
        // Ignore self collisions (owner child)
        if (owner != null && other.transform.IsChildOf(owner)) return;

        // If mask non-zero, enforce layer filtering
        if (hurtboxLayers.value != 0 && (((1 << other.gameObject.layer) & hurtboxLayers.value) == 0)) return;

        var hurt = other.GetComponentInParent<Health>();
        if (!hurt) return;

        // If target already dead or invulnerable, ignore
        if (hurt.currentHp <= 0f) return;

        // Apply blocking reduction if target has FighterController
        var fc = other.GetComponentInParent<FighterController>();
        float appliedDamage = damage;
        if (fc && fc.Blocking) appliedDamage *= (1f - fc.stats.blockDamageReduction);

        hurt.TakeHit(appliedDamage);

        var rb = other.GetComponentInParent<Rigidbody2D>();
        if (rb)
        {
            float dir = (owner != null) ? Mathf.Sign(owner.localScale.x) : Mathf.Sign(transform.localScale.x);
            float kbMultiplier = 1f;
            if (fc != null && fc.Blocking)
            {
                kbMultiplier = 1f - Mathf.Clamp01(fc.stats.knockbackResistance);
            }

            // Reset x velocity then apply impulse knockback
            rb.velocity = new Vector2(0f, rb.velocity.y);
            rb.AddForce(new Vector2(knockback.x * dir, knockback.y) * kbMultiplier, ForceMode2D.Impulse);
        }
    }
}
