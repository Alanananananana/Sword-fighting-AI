using System.Collections;
using System.Collections.Generic;
using UnityEngine;

[CreateAssetMenu(menuName = "Fighter/PlayerConfig")]
public class PlayerConfig : ScriptableObject
{
    public bool isAI = true;
    public FighterStats stats;
    public WeaponData weapon;
}