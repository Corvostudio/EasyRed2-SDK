using UnityEditor;
// Inspector of a melee weapon: its fields, then its first-person animations (MeleeAnimationTools).
[CustomEditor(typeof(MeleeWeapon), true)]
public class MeleeWeaponEditor : Editor
{
    public override void OnInspectorGUI()
    {
        serializedObject.Update();
        if (targets.Length > 1)//several weapons: their fields only
            DrawPropertiesExcluding(serializedObject);
        else
        {
            DrawPropertiesExcluding(serializedObject, "moveSetData", "moveSet");
            MeleeAnimationTools.DrawPanel(serializedObject, (MeleeWeapon)target, "First-person animations");
        }
        serializedObject.ApplyModifiedProperties();
    }
}
