

#if UNITY_EDITOR
using static UnityEngine.GraphicsBuffer;
using UnityEditor;
using UnityEngine;
using UnityEngine.SceneManagement;

[CustomEditor(typeof(ItemHelmet))]
public partial class ItemHelmetEditor : Editor
{
    public override void OnInspectorGUI()
    {
        ItemHelmet helmet = (ItemHelmet)target;

        // === Linked banner ===
        if (TPSRigTesterManager.IsHelmetLinked(helmet))
            TPSRigTesterManager.DrawLinkedBanner("● LIVE-LINKED TO TPS TESTER (HEADGEAR)");

        // === TPS Rig Tester buttons ===
        GUILayout.Space(8);
        GUILayout.Label(" --- TPS Rig Tester ---");

        if (!TPSRigTesterAutoSelection.DrawInspectorUI())
        {
            if (GUILayout.Button("Test on Rig"))
                TPSRigTesterManager.LinkHelmet(helmet);

            EditorGUILayout.BeginHorizontal();
            if (TPSRigTesterManager.IsHelmetLinked(helmet))
            {
                /*if (GUILayout.Button("Detach from Rig"))
                    TPSRigTesterManager.UnlinkHelmet();*/
            }
            EditorGUILayout.EndHorizontal();
        }
        else
        {
            if (TPSRigTesterManager.FindTester() != null)
            {
                if (GUILayout.Button("Disable Tester"))
                    TPSRigTesterManager.DisableTester();
            }
        }

        GUILayout.Space(8);

        // === Existing head placement checker ===
        //the head shows on the helmet in the Scene view: a prefab picked in the Project window isn't shown there
        bool shown = !EditorUtility.IsPersistent(helmet);
        using (new EditorGUI.DisabledScope(!shown || Application.isPlaying))
            if (GUILayout.Button(new GUIContent("Enable / Disable head placement checker", shown ? "A head wearing the helmet, in the Scene view."
                    : "Open the prefab, or put it in a scene: the head shows under the helmet there.")))
                ToggleHeadPlacementChecker(helmet);

        DrawDefaultInspector();
    }

    /// <summary>The head placement checker of the helmet on or off: one at a time, in the scene of the helmet (Prefab Mode too)</summary>
    static void ToggleHeadPlacementChecker(ItemHelmet helmet)
    {
        var existing = Resources.FindObjectsOfTypeAll<HeadPlacementChecker>();
        HeadPlacementChecker mine = null;
        foreach (var c in existing)
        {
            if (c == null || EditorUtility.IsPersistent(c)) continue;
            if (c.attached_headgear == helmet) { mine = c; continue; }
            DestroyImmediate(c.gameObject); // sweep stale ones
        }

        if (mine != null)
        {
            DestroyImmediate(mine.gameObject);
        }
        else
        {
            var checker = Instantiate(EditorAssetFinder.Find<GameObject>("HeadPlacementChecker"))
                .GetComponent<HeadPlacementChecker>();
            checker.attached_headgear = helmet;
            if (helmet.gameObject.scene.IsValid())
                SceneManager.MoveGameObjectToScene(checker.gameObject, helmet.gameObject.scene);//else it would be in the scene behind Prefab Mode
        }
    }
}
#endif