using UnityEngine;

/// <summary>
/// Binoculars held in hand. They live in the inventory and come out with their key (4 by default) or from the
/// inventory menu, like a sword. Aim to look through them: a narrow view and, in first person, the overlay with the
/// distance of what is in the middle. The fire button, while looking through, spots the enemy in view for the squad.
/// Third person animations come from tpsAnims.userController (CCV2_pistol: held in one hand).
/// Register the prefab among the items (PropType.items).
/// </summary>
public partial class Binoculars : HandheldItem
{
    public const string fpsEquipAnim = "Binoculars_Equip";//first-person equip clip: its last frame is the hold pose, the unequip plays it backwards

    [Header("Binoculars")]
    [Tooltip("Vertical field of view while looking through, in degrees. A tank commander's sight has 17.")]
    [Range(1, 60)]
    public float aimingFOV = 17;
    [Tooltip("Name of the Tank Scope Data asset (in the er2gui bundle) drawn while looking through, in first person.")]
    public string scopeSprite_id = "tank_scope_commander";
}
