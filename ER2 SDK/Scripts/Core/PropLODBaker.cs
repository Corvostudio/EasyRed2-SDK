using System.Collections.Generic;
using System.IO;
using UnityEngine;

#if UNITY_EDITOR
using UnityEditor;
#endif

[AddComponentMenu("ER2/LOD/Prop LOD Baker")]
[DisallowMultipleComponent]
public class PropLODBaker : MonoBehaviour
{
#if UNITY_EDITOR
    [Tooltip("One section per distinct LOD material in the children. Use 'Auto Setup' to (re)populate.")]
    public List<LODBakeProfile> profiles = new List<LODBakeProfile>();
#endif
}

#if UNITY_EDITOR
// =====================================================================================
//  PropLODBaker — editor-only authoring tool. Bakes LOD/impostor textures for the
//  FarLodShader / CorvoTreeBillboard materials found in the children, one section
//  per distinct material. Not shipped at runtime.
// =====================================================================================

[System.Serializable]
public class LODBakeProfile
{
    [Tooltip("Target LOD material (FarLodShader or CorvoTreeBillboard). Its _BaseMap is what gets baked / overwritten.")]
    public Material material;

    [Header("Framing")]
    [Tooltip("Output atlas size in pixels.")]
    public int texSize = 256;
    [Tooltip("Camera distance from the prop and far clip basis.")]
    public float objectSize = 20f;
    [Tooltip("Orthographic size (half the captured height).")]
    public float aperture = 7.5f;
    [Tooltip("Pan applied to the camera to center the prop (pivot is rarely the visual center).")]
    public Vector3 shiftCenter = new Vector3(0, 3, 0);
    [Tooltip("Multiplies the brightness of the saved image. 1 = unchanged, >1 brighter, <1 darker.")]
    public float brightness = 1f;

    [Header("Options")]
    public bool allowAlpha = false;
    public bool flipY = false;
    public bool isTree = false;
    public bool includeTopView = false;
    [Tooltip("Only changes the default file name when creating a new texture (_DST suffix).")]
    public bool isDestroyed = false;

    [HideInInspector] public bool foldout = true;
}

// =====================================================================================
//  Custom inspector + baking pipeline
// =====================================================================================

[CustomEditor(typeof(PropLODBaker))]
public class PropLODBakerEditor : Editor
{
    const string FarLodShaderName = "CorvoShaders/FarLodShader";
    const string TreeBillboardShaderName = "CorvoShaders/Trees/CorvoTreeBillboard";
    const string MainTexProperty = "_BaseMap";

    // Preview foldouts, one per section, opened and closed together. Static, so they stay open while going from
    // one prop to the next.
    static bool s_preview;
    const int PreviewSize = 256;
    class SectionPreview { public Texture2D atlas; public string settings; } // settings: the section the atlas was shot with, as JSON
    readonly List<SectionPreview> _previews = new List<SectionPreview>();    // by section index

    // ---------------------------------------------------------------- inspector

    public override void OnInspectorGUI()
    {
        var baker = (PropLODBaker)target;
        serializedObject.Update();

        EditorGUILayout.HelpBox(
            "One section per distinct LOD material in the children. Auto Setup creates them.",
            MessageType.None);

        if (!CanBake(baker))
            EditorGUILayout.HelpBox(
                "Place the prop in a scene to bake: the bake camera cannot see a prefab asset or Prefab Mode.",
                MessageType.Info);

        if (GUILayout.Button("Auto Setup (scan children)"))
        {
            AutoSetup(baker, serializedObject);
            GUIUtility.ExitGUI();
        }

        using (new EditorGUILayout.HorizontalScope())
        {
            if (GUILayout.Button("Preview last LOD")) SetPreviewLOD(baker, true);
            if (GUILayout.Button("Reset LOD")) SetPreviewLOD(baker, false);
        }

        EditorGUILayout.Space();

        var profilesProp = serializedObject.FindProperty("profiles");
        for (int i = 0; i < profilesProp.arraySize; i++)
        {
            if (DrawProfile(baker, profilesProp.GetArrayElementAtIndex(i), i))
                GUIUtility.ExitGUI();   // structural change -> restart the GUI pass cleanly
        }

        EditorGUILayout.Space();
        if (GUILayout.Button("+ Add empty section"))
        {
            var arr = serializedObject.FindProperty("profiles");
            int idx = arr.arraySize;
            arr.InsertArrayElementAtIndex(idx);
            InitProfileProperty(arr.GetArrayElementAtIndex(idx), null);
            serializedObject.ApplyModifiedProperties();
            GUIUtility.ExitGUI();
        }

        using (new EditorGUI.DisabledScope(baker.profiles.Count == 0 || !CanBake(baker)))
        {
            if (GUILayout.Button("Override ALL textures"))
            {
                serializedObject.ApplyModifiedProperties();
                foreach (var p in baker.profiles) BakeOverride(baker, p);
                GUIUtility.ExitGUI();
            }
        }

        serializedObject.ApplyModifiedProperties();
    }

    /// <returns>true if a structural change happened (remove / new material) and the GUI pass must restart.</returns>
    bool DrawProfile(PropLODBaker baker, SerializedProperty prof, int index)
    {
        var foldout = prof.FindPropertyRelative("foldout");
        LODBakeProfile p = (index >= 0 && index < baker.profiles.Count) ? baker.profiles[index] : null;

        using (new EditorGUILayout.VerticalScope(EditorStyles.helpBox))
        {
            string matName = (p != null && p.material != null) ? p.material.name : "<no material>";
            string tags = p == null ? "" :
                (p.isTree ? "  [tree]" : "") + (p.includeTopView ? " [+top]" : "") + (p.isDestroyed ? "  [destroyed]" : "");

            using (new EditorGUILayout.HorizontalScope())
            {
                foldout.boolValue = EditorGUILayout.Foldout(foldout.boolValue, matName + tags, true);
                if (GUILayout.Button("X", GUILayout.Width(22)))
                {
                    serializedObject.FindProperty("profiles").DeleteArrayElementAtIndex(index);
                    serializedObject.ApplyModifiedProperties();
                    return true;
                }
            }

            if (!foldout.boolValue) return false;

            EditorGUILayout.PropertyField(prof.FindPropertyRelative("material"));

            EditorGUILayout.PropertyField(prof.FindPropertyRelative("texSize"));
            EditorGUILayout.PropertyField(prof.FindPropertyRelative("objectSize"));
            EditorGUILayout.PropertyField(prof.FindPropertyRelative("aperture"));
            EditorGUILayout.PropertyField(prof.FindPropertyRelative("shiftCenter"));
            EditorGUILayout.PropertyField(prof.FindPropertyRelative("brightness"));

            EditorGUILayout.PropertyField(prof.FindPropertyRelative("allowAlpha"));
            EditorGUILayout.PropertyField(prof.FindPropertyRelative("flipY"));
            var isTree = prof.FindPropertyRelative("isTree");
            EditorGUILayout.PropertyField(isTree);
            if (isTree.boolValue)
                EditorGUILayout.PropertyField(prof.FindPropertyRelative("includeTopView"));
            EditorGUILayout.PropertyField(prof.FindPropertyRelative("isDestroyed"));

            EditorGUILayout.Space(4);
            using (new EditorGUI.DisabledScope(!CanBake(baker)))
            using (new EditorGUILayout.HorizontalScope())
            {
                if (GUILayout.Button("Override texture"))
                {
                    serializedObject.ApplyModifiedProperties();
                    BakeOverride(baker, p);
                    GUIUtility.ExitGUI();
                }
                if (GUILayout.Button("New material + texture"))
                {
                    serializedObject.ApplyModifiedProperties();
                    BakeNew(baker, p);
                    return true; // material changed -> restart
                }
            }

            // Only where a bake can see the prop, and not in Play mode: the preview bakes on its own, and a bake
            // moves the prop and switches the lights off.
            if (p != null && CanBake(baker) && !EditorApplication.isPlayingOrWillChangePlaymode)
                PreviewGUI(p, index);
        }
        return false;
    }

    // ---------------------------------------------------------------- bake preview

    /// <summary>Foldout with the atlas "Override texture" would write for this section if pressed now. That atlas is
    /// the bake itself at a small fixed size, so it has the same views in the same layout and cannot drift apart
    /// from it; while it shoots it also does to the scene what a bake does (see Bake).</summary>
    void PreviewGUI(LODBakeProfile p, int index)
    {
        s_preview = EditorGUILayout.Foldout(s_preview, "Preview", true);
        if (!s_preview)
        {
            ReleasePreviews();
            return;
        }

        while (_previews.Count <= index) _previews.Add(new SectionPreview());
        SectionPreview preview = _previews[index];

        // Shot again as soon as a field of the section differs from the atlas on screen; compared as JSON, so undo,
        // revert and fields added later all count. Queued for the next editor update: the bake moves objects and
        // renders cameras, which has no place in the middle of the inspector's own layout and drawing.
        if (JsonUtility.ToJson(p) != preview.settings)
        {
            EditorApplication.delayCall -= ShootPreviews;
            EditorApplication.delayCall += ShootPreviews;
        }

        float aspect = p.isTree && p.includeTopView ? 2f : 1f; // the atlas with the top view is twice as wide
        Rect rect = GUILayoutUtility.GetAspectRect(aspect, GUILayout.MaxWidth(PreviewSize * aspect));
        if (preview.atlas != null)
            EditorGUI.DrawTextureTransparent(rect, preview.atlas, ScaleMode.ScaleToFit);
    }

    void ShootPreviews()
    {
        var baker = (PropLODBaker)target;
        if (baker == null || EditorApplication.isPlayingOrWillChangePlaymode) return;

        for (int i = 0; i < _previews.Count && i < baker.profiles.Count; i++)
        {
            LODBakeProfile p = baker.profiles[i];
            SectionPreview preview = _previews[i];
            string settings = JsonUtility.ToJson(p);
            if (!p.foldout || settings == preview.settings) continue; // a collapsed section draws no preview

            preview.settings = settings; // first: a bake that throws must not be retried at every repaint
            if (preview.atlas != null) Object.DestroyImmediate(preview.atlas);

            // The very same bake, on a copy of the section that only asks for a smaller atlas.
            var small = JsonUtility.FromJson<LODBakeProfile>(settings);
            small.texSize = PreviewSize;
            preview.atlas = Bake(baker.gameObject, small);
            preview.atlas.hideFlags = HideFlags.HideAndDontSave; // owned by this inspector, freed in ReleasePreviews
            preview.atlas.wrapMode = TextureWrapMode.Clamp;      // scaled to the inspector: nothing bleeds in from the opposite edge
        }
        Repaint();
    }

    void ReleasePreviews()
    {
        EditorApplication.delayCall -= ShootPreviews;
        foreach (SectionPreview preview in _previews)
            if (preview.atlas != null) Object.DestroyImmediate(preview.atlas);
        _previews.Clear();
    }

    void OnDisable()
    {
        ReleasePreviews();
    }

    // ---------------------------------------------------------------- auto setup / preview

    static void AutoSetup(PropLODBaker baker, SerializedObject so)
    {
        // distinct LOD materials in the children, in deterministic hierarchy order
        var currentMats = new List<Material>();
        var seen = new HashSet<Material>();
        foreach (var r in baker.GetComponentsInChildren<MeshRenderer>(true))
            foreach (var m in r.sharedMaterials)
                if (UsesLodShader(m) && seen.Add(m))
                    currentMats.Add(m);

        if (currentMats.Count == 0)
        {
            Debug.LogWarning($"PropLODBaker: no child renderer uses '{FarLodShaderName}' or " +
                             $"'{TreeBillboardShaderName}'.", baker);
            return;
        }

        var arr = so.FindProperty("profiles");

        // 1) remap existing sections by position — write ONLY material, and only when it changed.
        //    On a prefab variant this overrides just 'material'; framing stays inherited from the base.
        int common = Mathf.Min(arr.arraySize, currentMats.Count);
        for (int i = 0; i < common; i++)
        {
            var matProp = arr.GetArrayElementAtIndex(i).FindPropertyRelative("material");
            if (matProp.objectReferenceValue != currentMats[i])
                matProp.objectReferenceValue = currentMats[i];
        }

        // 2) append sections only for genuinely extra LOD materials (more than existing sections)
        int oldSize = arr.arraySize;
        if (currentMats.Count > oldSize)
        {
            arr.arraySize = currentMats.Count;
            for (int i = oldSize; i < currentMats.Count; i++)
                InitProfileProperty(arr.GetArrayElementAtIndex(i), currentMats[i]);
        }

        so.ApplyModifiedProperties();
    }

    /// <summary>Init a freshly inserted array element to clean defaults (Insert/resize copies the previous element, so set every field explicitly).</summary>
    static void InitProfileProperty(SerializedProperty e, Material m)
    {
        e.FindPropertyRelative("material").objectReferenceValue = m;
        e.FindPropertyRelative("texSize").intValue = 256;
        e.FindPropertyRelative("objectSize").floatValue = 20f;
        e.FindPropertyRelative("aperture").floatValue = 7.5f;
        e.FindPropertyRelative("shiftCenter").vector3Value = new Vector3(0, 3, 0);
        e.FindPropertyRelative("brightness").floatValue = 1f;
        e.FindPropertyRelative("allowAlpha").boolValue = false;
        e.FindPropertyRelative("flipY").boolValue = false;
        e.FindPropertyRelative("isTree").boolValue = IsTreeMaterial(m);
        e.FindPropertyRelative("includeTopView").boolValue = false;
        e.FindPropertyRelative("foldout").boolValue = true;

        string ln = m != null ? m.name.ToLowerInvariant() : "";
        e.FindPropertyRelative("isDestroyed").boolValue =
            ln.Contains("dst") || ln.Contains("destr") || ln.Contains("distrut") || ln.Contains("rubble") || ln.Contains("ruin");
    }

    static void SetPreviewLOD(PropLODBaker baker, bool lastLevel)
    {
        foreach (var g in baker.GetComponentsInChildren<LODGroup>(true))
            g.ForceLOD(lastLevel ? Mathf.Max(0, g.lodCount - 1) : -1);
        SceneView.RepaintAll();
    }

    // ---------------------------------------------------------------- actions

    /// <summary>True when the prop is placed in an open scene. The bake shoots it where it stands, with a camera of
    /// that scene, and such a camera sees neither a prefab asset nor Prefab Mode: there every atlas would come out
    /// empty, and "Override texture" would write it over the good one.</summary>
    static bool CanBake(PropLODBaker baker)
    {
        var scene = baker.gameObject.scene;
        return scene.IsValid() && !UnityEditor.SceneManagement.EditorSceneManager.IsPreviewScene(scene);
    }

    static void BakeOverride(PropLODBaker baker, LODBakeProfile p)
    {
        if (p == null || p.texSize < 4) { Debug.LogError("Invalid section / texture size."); return; }
        if (p.material == null) { Debug.LogError("Assign the target LOD material to override."); return; }

        var baked = Bake(baker.gameObject, p);
        if (baked == null) return;
        bool ok = OverwriteMaterialTexture(p.material, baked, out string path);
        Object.DestroyImmediate(baked);
        if (ok) Debug.Log($"LOD texture overwritten: {path}", p.material);
    }

    static void BakeNew(PropLODBaker baker, LODBakeProfile p)
    {
        if (p == null || p.texSize < 4) { Debug.LogError("Invalid section / texture size."); return; }

        string baseName = (p.material != null ? p.material.name : baker.name) +
                          (p.isDestroyed ? "_DST" : "") + "_LOD_TEX";
        string rel = EditorUtility.SaveFilePanelInProject(
            "Save new LOD texture", baseName, "png", "Choose where to save the baked LOD texture");
        if (string.IsNullOrEmpty(rel)) return;

        var baked = Bake(baker.gameObject, p);
        if (baked == null) return;

        var newTex = SaveAsNewTexture(baked, rel, p.allowAlpha);
        Object.DestroyImmediate(baked);
        if (newTex == null) { Debug.LogError("Failed to save new texture."); return; }

        string dir = Path.GetDirectoryName(rel).Replace('\\', '/');
        string name = Path.GetFileNameWithoutExtension(rel);
        string matPath = AssetDatabase.GenerateUniqueAssetPath($"{dir}/{name}.mat");

        Material oldMat = p.material;
        Material newMat = CreateNewLodMaterial(oldMat, newTex, matPath);
        if (newMat == null) return;

        // re-point every child renderer that was using the old material
        if (oldMat != null)
            ReplaceMaterialOnRenderers(RenderersUsing(baker.gameObject, oldMat), oldMat, newMat);

        Undo.RecordObject(baker, "New LOD Material");
        p.material = newMat;
        EditorUtility.SetDirty(baker);

        Selection.activeObject = newMat;
        EditorGUIUtility.PingObject(newMat);
        Debug.Log($"Created new LOD material + texture:\n- {matPath}\n- {rel}", newMat);
    }

    // ---------------------------------------------------------------- detection

    static bool UsesLodShader(Material m)
    {
        if (m == null || m.shader == null) return false;
        string n = m.shader.name;
        return n == FarLodShaderName || n == TreeBillboardShaderName;
    }

    static bool IsTreeMaterial(Material m)
    {
        return m != null && m.shader != null && m.shader.name == TreeBillboardShaderName;
    }

    static List<Renderer> CollectLodRenderers(GameObject root)
    {
        var list = new List<Renderer>();
        foreach (var r in root.GetComponentsInChildren<Renderer>(true))
        {
            var mats = r.sharedMaterials;
            for (int i = 0; i < mats.Length; i++)
                if (UsesLodShader(mats[i])) { list.Add(r); break; }
        }
        return list;
    }

    static List<Renderer> RenderersUsing(GameObject root, Material mat)
    {
        var list = new List<Renderer>();
        if (mat == null) return list;
        foreach (var r in root.GetComponentsInChildren<Renderer>(true))
        {
            var mats = r.sharedMaterials;
            for (int i = 0; i < mats.Length; i++)
                if (mats[i] == mat) { list.Add(r); break; }
        }
        return list;
    }

    // ---------------------------------------------------------------- baking pipeline

    static Texture2D Bake(GameObject root, LODBakeProfile p)
    {
        Vector3 originalPos = root.transform.position;

        var hidden = new List<Renderer>();
        var disabledLights = new List<Light>();
        Component volume = null; // a UnityEngine.Rendering.Volume, looked up by name: the SDK also compiles without the render pipeline package
        bool volumeWasActive = false;
        Color restoreAmbient = RenderSettings.ambientLight;

        Texture2D finalTex = null;
        try
        {
            root.transform.position = new Vector3(0, 1000, 1000); // isolate from the rest of the scene

            foreach (var r in CollectLodRenderers(root))         // hide every LOD billboard so it isn't captured
                if (r.enabled) { hidden.Add(r); r.enabled = false; }

            foreach (var l in Object.FindObjectsOfType<Light>())
                if (l.gameObject.activeSelf) { disabledLights.Add(l); l.gameObject.SetActive(false); }

            System.Type volumeType = System.Type.GetType("UnityEngine.Rendering.Volume, Unity.RenderPipelines.Core.Runtime");
            if (volumeType != null) volume = (Component)Object.FindObjectOfType(volumeType);
            volumeWasActive = volume != null && volume.gameObject.activeSelf;
            if (volumeWasActive) volume.gameObject.SetActive(false);

            RenderSettings.ambientLight = Color.white;

            SetLODs(root, 0);
            finalTex = CaptureAndCompose(root, p);
        }
        finally
        {
            SetLODs(root, -1);
            foreach (var l in disabledLights) if (l != null) l.gameObject.SetActive(true);
            if (volumeWasActive && volume != null) volume.gameObject.SetActive(true);
            foreach (var r in hidden) if (r != null) r.enabled = true;
            RenderSettings.ambientLight = restoreAmbient;
            root.transform.position = originalPos;
        }
        return finalTex;
    }

    static Texture2D CaptureAndCompose(GameObject root, LODBakeProfile p)
    {
        int F = p.texSize;
        Texture2D finalTex;

        if (p.isTree)
        {
            if (!p.includeTopView)
            {
                Texture2D front = Shot(root, p, Vector3.forward, F / 2, F);
                Texture2D right = Shot(root, p, Vector3.right, F / 2, F);
                finalTex = p.flipY ? ComposeVerticalHalf(front, right, F)
                                   : ComposeVerticalHalf(right, front, F);
                Object.DestroyImmediate(front);
                Object.DestroyImmediate(right);
            }
            else
            {
                int x = (int)((F / 3f) * 2f);
                Texture2D front = Shot(root, p, Vector3.forward, x, F);
                Texture2D right = Shot(root, p, Vector3.right, x, F);
                Texture2D top = Shot(root, p, Vector3.up, x, F);
                finalTex = p.flipY ? ComposeVerticalHalfWithTop(front, right, top, F)
                                   : ComposeVerticalHalfWithTop(right, front, top, F);
                Object.DestroyImmediate(front);
                Object.DestroyImmediate(right);
                Object.DestroyImmediate(top);
            }
        }
        else
        {
            int sub = F / 2;
            Texture2D front = Shot(root, p, Vector3.forward, sub, sub);
            Texture2D back = Shot(root, p, Vector3.back, sub, sub);
            Texture2D right = Shot(root, p, Vector3.right, sub, sub);
            Texture2D left = Shot(root, p, Vector3.left, sub, sub);
            finalTex = p.flipY ? GenerateCompositeTexture(back, front, left, right, F)
                               : GenerateCompositeTexture(front, back, right, left, F);
            Object.DestroyImmediate(front);
            Object.DestroyImmediate(back);
            Object.DestroyImmediate(right);
            Object.DestroyImmediate(left);
        }
        MultiplyBrightness(finalTex, p.brightness);
        return finalTex;
    }

    static Texture2D Shot(GameObject root, LODBakeProfile p, Vector3 dir, int w, int h)
    {
        Texture2D tex = new Texture2D(w, h);

        Camera cam = new GameObject("EditorCamera_LODBake").AddComponent<Camera>();
        cam.orthographic = true;
        cam.orthographicSize = p.aperture;
        cam.farClipPlane = p.objectSize * 2f;
        cam.backgroundColor = Color.clear;
        cam.clearFlags = CameraClearFlags.SolidColor;
        cam.transform.position = root.transform.position + dir * p.objectSize;
        cam.transform.LookAt(root.transform.position);
        cam.transform.position += p.shiftCenter;

        RenderTexture rt = RenderTexture.GetTemporary(w, h, 24);
        cam.targetTexture = rt;
        cam.Render();

        RenderTexture prev = RenderTexture.active;
        RenderTexture.active = rt;
        tex.ReadPixels(new Rect(0, 0, w, h), 0, 0);
        if (!p.allowAlpha) RemoveAlphaValue(tex, -1f);
        tex.Apply();
        RenderTexture.active = prev;

        RenderTexture.ReleaseTemporary(rt);
        Object.DestroyImmediate(cam.gameObject);
        return tex;
    }

    static void SetLODs(GameObject root, int lod)
    {
        foreach (var g in root.GetComponentsInChildren<LODGroup>(true))
            g.ForceLOD(lod);
    }

    /// <summary>Forces alpha to 1 wherever alpha > threshold. With threshold = -1 the whole texture becomes opaque.</summary>
    static void RemoveAlphaValue(Texture2D _texture, float threeshold = 0)
    {
        int width = _texture.width;
        int height = _texture.height;
        for (int x = 0; x < width; x++)
        {
            for (int y = 0; y < height; y++)
            {
                Color color = _texture.GetPixel(x, y);
                if (color.a > threeshold)
                    color.a = 1;
                _texture.SetPixel(x, y, color);
            }
        }
    }

    static void MultiplyBrightness(Texture2D tex, float mult)
    {
        if (mult < 0f) mult = 0f;
        if (Mathf.Approximately(mult, 1f)) return;
        var px = tex.GetPixels32();
        for (int i = 0; i < px.Length; i++)
        {
            px[i].r = (byte)Mathf.Clamp(px[i].r * mult, 0f, 255f);
            px[i].g = (byte)Mathf.Clamp(px[i].g * mult, 0f, 255f);
            px[i].b = (byte)Mathf.Clamp(px[i].b * mult, 0f, 255f);
        }
        tex.SetPixels32(px);
        tex.Apply();
    }

    // ---------------------------------------------------------------- compose (layouts preserved 1:1)

    static Texture2D GenerateCompositeTexture(Texture2D front, Texture2D back, Texture2D right, Texture2D left, int F)
    {
        int sub = F / 2;
        Texture2D t = new Texture2D(F, F);
        t.SetPixels32(0, 0, sub, sub, front.GetPixels32());
        t.SetPixels32(sub, 0, sub, sub, back.GetPixels32());
        t.SetPixels32(0, sub, sub, sub, right.GetPixels32());
        t.SetPixels32(sub, sub, sub, sub, left.GetPixels32());
        t.Apply();
        return t;
    }

    static Texture2D ComposeVerticalHalf(Texture2D leftFull, Texture2D rightFull, int F)
    {
        Texture2D c = new Texture2D(F, F, leftFull.format, false);
        c.SetPixels32(0, 0, leftFull.width, leftFull.height, leftFull.GetPixels32());
        c.SetPixels32(leftFull.width, 0, rightFull.width, rightFull.height, rightFull.GetPixels32());
        c.Apply();
        return c;
    }

    static Texture2D ComposeVerticalHalfWithTop(Texture2D leftFull, Texture2D rightFull, Texture2D topView, int F)
    {
        Texture2D c = new Texture2D(F * 2, F, leftFull.format, false);
        c.SetPixels32(0, 0, leftFull.width, leftFull.height, leftFull.GetPixels32());
        c.SetPixels32(leftFull.width, 0, rightFull.width, rightFull.height, rightFull.GetPixels32());
        c.SetPixels32(leftFull.width + rightFull.width, 0, topView.width, topView.height, topView.GetPixels32());
        c.Apply();
        return c;
    }

    // ---------------------------------------------------------------- asset I/O

    /// <summary>Overwrites in place the PNG asset bound to the material's _BaseMap, keeping its GUID and import settings.</summary>
    static bool OverwriteMaterialTexture(Material mat, Texture2D baked, out string assetPath)
    {
        assetPath = null;
        Texture current = mat.GetTexture(MainTexProperty);
        if (current == null)
        {
            Debug.LogError($"Material '{mat.name}' has no {MainTexProperty} texture to overwrite. Use 'New material + texture' instead.");
            return false;
        }
        string rel = AssetDatabase.GetAssetPath(current);
        if (string.IsNullOrEmpty(rel))
        {
            Debug.LogError("Current _BaseMap is not a saved asset; cannot overwrite. Use 'New material + texture' instead.");
            return false;
        }

        File.WriteAllBytes(ToAbsolute(rel), baked.EncodeToPNG());
        AssetDatabase.ImportAsset(rel, ImportAssetOptions.ForceUpdate); // re-ingest pixels, keep existing import settings
        assetPath = rel;
        return true;
    }

    static Texture2D SaveAsNewTexture(Texture2D baked, string projectRelativePath, bool allowAlpha)
    {
        string abs = ToAbsolute(projectRelativePath);
        Directory.CreateDirectory(Path.GetDirectoryName(abs));
        File.WriteAllBytes(abs, baked.EncodeToPNG());
        AssetDatabase.ImportAsset(projectRelativePath, ImportAssetOptions.ForceUpdate);

        var ti = AssetImporter.GetAtPath(projectRelativePath) as TextureImporter;
        if (ti != null)
        {
            ti.alphaSource = allowAlpha ? TextureImporterAlphaSource.FromInput : TextureImporterAlphaSource.None;
            ti.alphaIsTransparency = allowAlpha;
            ti.wrapMode = TextureWrapMode.Clamp; // avoid bleeding off the atlas edges
            ti.npotScale = TextureImporterNPOTScale.None;
            ti.SaveAndReimport();
        }
        return AssetDatabase.LoadAssetAtPath<Texture2D>(projectRelativePath);
    }

    /// <summary>New material asset: copies the template if it already uses a LOD shader, otherwise uses FarLodShader.</summary>
    static Material CreateNewLodMaterial(Material template, Texture2D newTex, string materialAssetPath)
    {
        Material mat = (template != null && UsesLodShader(template))
            ? new Material(template)
            : new Material(Shader.Find(FarLodShaderName));

        if (mat.shader == null) { Debug.LogError($"Shader '{FarLodShaderName}' not found."); return null; }

        mat.SetTexture(MainTexProperty, newTex);
        AssetDatabase.CreateAsset(mat, materialAssetPath);
        AssetDatabase.SaveAssets();
        return mat;
    }

    static void ReplaceMaterialOnRenderers(IEnumerable<Renderer> renderers, Material oldMat, Material newMat)
    {
        if (newMat == null) return;
        foreach (var r in renderers)
        {
            if (r == null) continue;
            var mats = r.sharedMaterials;
            bool changed = false;
            for (int i = 0; i < mats.Length; i++)
                if (mats[i] == oldMat) { mats[i] = newMat; changed = true; }
            if (changed)
            {
                Undo.RecordObject(r, "Assign LOD Material");
                r.sharedMaterials = mats;
                EditorUtility.SetDirty(r);
            }
        }
    }

    static string ToAbsolute(string projectRelativePath)
    {
        string projectRoot = Directory.GetParent(Application.dataPath).FullName;
        return Path.Combine(projectRoot, projectRelativePath);
    }
}
#endif