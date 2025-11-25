using UnityEngine;

/// <summary>
/// Stats for the fighter. Stored as ScriptableObject so multiple fighters can share presets.
/// </summary>
[CreateAssetMenu(menuName = "Combat/FighterStats")]
public class FighterStats : ScriptableObject
{
    [Header("Movement")]
    public float moveSpeed = 6f;
    public float acceleration = 60f;
    public float deceleration = 80f;
    public float jumpForce = 8f;
    public bool canJump = true;

    [Header("Combat")]
    public float stunDuration = 0.25f;
    public float invulnAfterHit = 0.2f;
    [Range(0f, 1f)]
    public float blockDamageReduction = 0.6f; // percent damage reduced when blocking
    [Range(0f, 1f)]
    public float knockbackResistance = 0.5f;
}
