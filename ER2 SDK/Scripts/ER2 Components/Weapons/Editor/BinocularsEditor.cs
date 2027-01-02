using UnityEditor;
using UnityEngine;
// Inspector of binoculars: their fields, then the first-person animation tester (MeleeAnimationTools), as for melee weapons.
[CustomEditor(typeof(Binoculars))]
public class BinocularsEditor : Editor
{
    public override void OnInspectorGUI()
    {
        DrawDefaultInspector();
        if (targets.Length > 1)
            return;
        MeleeAnimationTester tester = MeleeAnimationTools.CurrentTester();
        bool testing = tester && tester.item == target;
        if (GUILayout.Button(new GUIContent(testing ? "Close tester" : "Test animations", "The FPS hands holding these binoculars: the Game view shows what the player sees. Play the clip, or change it in the Animation window.")))
        {
            if (testing)
                MeleeAnimationTools.CloseTesters();
            else
                MeleeAnimationTools.Test((Binoculars)target);
            GUIUtility.ExitGUI();
        }
    }
}
