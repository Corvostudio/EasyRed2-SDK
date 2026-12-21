#if UNITY_EDITOR
using UnityEngine;

/// <summary>
/// The FPS hands of the melee animation tester, opened from the Inspector of a melee weapon or of a bayonet: editor
/// only and never saved. Its Inspector plays the clips of the item (MeleeAnimationTools).
/// </summary>
[AddComponentMenu("")]
public class MeleeAnimationTester : MonoBehaviour
{
    public ItemObject item;//the weapon or bayonet tested
}
#endif
