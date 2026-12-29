#if UNITY_EDITOR
using System.Collections.Generic;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEditorInternal;
using UnityEngine;

/// <summary>
/// The animation tester of a gun, on the ROOT of FPS hands holding a copy of the gun: its Inspector plays the clips
/// (GunAnimationTools). Nothing of the tester is saved with the scene.
/// </summary>
[ExecuteAlways]
[DisallowMultipleComponent]
public class AnimationTesterChecker : MonoBehaviour
{
    public GenericGun attached_weapon;
}

public static partial class AnimationTesterTool
{
    private const string CenterSpineRelativePath = "ROOT/RIGROOT_BJ/CenterSpine2_BJ";
    private static readonly HashSet<string> alreadyAdded = new HashSet<string>();
    private static bool clipsChanged;//AddAnimation made a clip legacy: save them once at the end
    private static AnimationTesterChecker current;
    private static bool searched;

    /// <summary>The open tester, if any: there's one at a time</summary>
    public static AnimationTesterChecker CurrentTester()
    {
        if (!current && !searched)
        {
            searched = true;//after a script reload: once
            foreach (AnimationTesterChecker c in Resources.FindObjectsOfTypeAll<AnimationTesterChecker>())
                if (c && !EditorUtility.IsPersistent(c))
                    current = c;
        }
        return current;
    }

    /// <summary>The open tester of this gun, or of the gun this is the copy of: null if none</summary>
    public static AnimationTesterChecker TesterOf(GenericGun weapon)
    {
        AnimationTesterChecker c = CurrentTester();
        return c && weapon && (c.attached_weapon == weapon || weapon.transform.IsChildOf(c.transform)) ? c : null;
    }

    public static void ToggleAnimationTester(GenericGun weapon)
    {
        if (weapon == null) return;

        bool mine = false;
        foreach (AnimationTesterChecker c in Resources.FindObjectsOfTypeAll<AnimationTesterChecker>())
            if (c && !EditorUtility.IsPersistent(c) && (c.attached_weapon == weapon || weapon.transform.IsChildOf(c.transform)))
                mine = true;
        CloseTesters();
        if (!mine)
            CreateTester(weapon);
    }

    public static void CloseTesters()
    {
        foreach (AnimationTesterChecker c in Resources.FindObjectsOfTypeAll<AnimationTesterChecker>())
            if (c && !EditorUtility.IsPersistent(c))
                DestroyTester(c);
        current = null;
    }

    /// <summary>
    /// Puts the FPS hands of a tester where the camera of the scene is, looking its way: the eye is at the root of the
    /// hands, so the Game view frames what that camera framed. With no camera in the scene, at the middle of the Scene view.
    /// </summary>
    public static void PlaceAtSceneCamera(Transform hands)
    {
        Camera best = null;
        int bestScore = -1;
        foreach (Camera camera in Object.FindObjectsOfType<Camera>())
        {
            if (camera.targetTexture || (camera.gameObject.hideFlags & HideFlags.DontSaveInEditor) != 0)//scopes, the eye of another tester
                continue;
            int score = (camera.enabled ? 2 : 0) + (camera.CompareTag("MainCamera") ? 1 : 0);
            if (score > bestScore)
            {
                best = camera;
                bestScore = score;
            }
        }
        if (best)
            hands.SetPositionAndRotation(best.transform.position, best.transform.rotation);
        else if (SceneView.lastActiveSceneView)
            hands.position = SceneView.lastActiveSceneView.pivot;
    }

    private static void DestroyTester(AnimationTesterChecker checker)
    {
        if (checker == null) return;
        //the whole hands: the checker is on their ROOT (in testers of older versions, saved with a scene, on the hands)
        GameObject rig = checker.GetComponent<Animation>() && checker.transform.parent ? checker.transform.parent.gameObject : checker.gameObject;
        UnlockHierarchy(rig.transform); // sblocca prima di distruggere
        Object.DestroyImmediate(rig);
    }

    private static void UnlockHierarchy(Transform t)
    {
        t.gameObject.hideFlags = HideFlags.None;
        foreach (Transform child in t) UnlockHierarchy(child);
    }

    private static void CreateTester(GenericGun weapon)
    {
        var skeletonPrefab = EditorAssetFinder.Find<GameObject>("skeleton for animations");
        if (skeletonPrefab == null)
        {
            Debug.LogError("Animation skeleton prefab not found (skeleton for animations)");
            return;
        }

        if (weapon == null) return;

        string weaponName = weapon.name;
        GameObject weaponObject = weapon.gameObject;

        GameObject animRoot = Object.Instantiate(skeletonPrefab);
        animRoot.name = "Animation Tester (" + weaponName + ")";
        PlaceAtSceneCamera(animRoot.transform);
        SceneView view = SceneView.lastActiveSceneView;

        Transform centerSpine = animRoot.transform.Find(CenterSpineRelativePath);
        Animation anim = centerSpine ? animRoot.transform.Find("ROOT").GetComponent<Animation>() : null;
        if (centerSpine == null || anim == null)
        {
            Debug.LogError("Could not find " + CenterSpineRelativePath + " in skeleton prefab.");
            Object.DestroyImmediate(animRoot);
            return;
        }

        //on ROOT, above its long list of clips: its Inspector plays them while the Animation window edits them
        var checker = anim.gameObject.AddComponent<AnimationTesterChecker>();
        checker.attached_weapon = weapon;
        ComponentUtility.MoveComponentUp(checker);
        InternalEditorUtility.SetIsInspectorExpanded(anim, false);
        current = checker;

        // Arma sotto CenterSpine2_BJ: an instance of its prefab (also from Prefab Mode), so that it changes when the prefab
        // does. Nothing of the tester is saved, and what's done to this instance reaches the prefab only with Apply
        PrefabStage stage = PrefabStageUtility.GetPrefabStage(weaponObject);
        GameObject weaponPrefab = stage != null && stage.prefabContentsRoot == weaponObject ? AssetDatabase.LoadAssetAtPath<GameObject>(stage.assetPath)
            : EditorUtility.IsPersistent(weaponObject) ? weaponObject : PrefabUtility.GetCorrespondingObjectFromSource(weaponObject);
        if (weaponPrefab == null)
            weaponPrefab = weaponObject;
        bool linked = EditorUtility.IsPersistent(weaponPrefab) && weaponPrefab.transform.parent == null;//else a gun that is no prefab: a plain copy
        GameObject cloneObject = linked ? (GameObject)PrefabUtility.InstantiatePrefab(weaponPrefab, centerSpine.gameObject.scene) : Object.Instantiate(weaponPrefab);
        cloneObject.name = weaponPrefab.name;
        GenericGun weapClone = cloneObject.GetComponent<GenericGun>();
        weapClone.transform.SetParent(centerSpine, false);
        weapClone.transform.localPosition = Vector3.zero;
        weapClone.transform.localScale = Vector3.one;
        weapClone.transform.rotation = animRoot.transform.rotation;

        // Mirror runtime behavior: when recycledAnimationsWeaponId is set, the weapon's
        // root GameObject is renamed to that ID so animation curve paths resolve.
        string recycleId = weapClone.fpsAnimations.recycledAnimationsWeaponId;
        if (!string.IsNullOrEmpty(recycleId))
            weapClone.gameObject.name = recycleId;

        // Spawna i magazine compatibili e gli attachment che cambiano le animazioni (bipode...)
        SpawnCompatibleMagazinesAndAttachments(weapClone);

        // Animazioni
        alreadyAdded.Clear();
        clipsChanged = false;

        // Equip clip (named fps_putaway for legacy reasons) first: the tester opens on its last frame, the hold pose.
        // Curves on spin_pos are listed by the checks of the weapon's Inspector, with a button that removes them.
        var equipClips = AddAnimation(weapClone.fpsAnimations.fps_putaway, anim);

        //tutte le altre animazioni che l'arma puo' riprodurre: set base, override attivati dagli attachment
        //(bipode e simili, varianti "deployed" comprese), override per-magazine del belt manager e dei magazine
        foreach (string anim_id in CollectWeaponAnimationIds(weapClone))
            AddAnimation(anim_id, anim);
        if (clipsChanged)
            AssetDatabase.SaveAssets();

        // Lock: tutto NotEditable, poi sblocca CenterSpine2_BJ + figli (per animare),
        // poi rilocka l'arma (figlia di CenterSpine) e gli SkinnedMeshRenderer
        SetHideFlagsRecursive(animRoot.transform, HideFlags.NotEditable);
        foreach (Transform child in centerSpine.parent)
            SetHideFlagsRecursive(child, HideFlags.None);
        weapClone.hideFlags = HideFlags.None;
        weapClone.transform.hideFlags = HideFlags.None;
        if(weapClone.GetComponent<Animation>())
            GameObject.DestroyImmediate(weapClone.GetComponent<Animation>());
        //SetHideFlagsRecursive(weapClone.transform, HideFlags.NotEditable);
        foreach (var smr in animRoot.GetComponentsInChildren<SkinnedMeshRenderer>(true))
            smr.gameObject.hideFlags = HideFlags.NotEditable;
        anim.gameObject.hideFlags = HideFlags.None;//ROOT, where the Inspector of the tester is
        anim.hideFlags = HideFlags.None;

        // a camera at the eye, as in game: the Game view shows what the player sees
        Transform eye = anim.transform.Find("RIGROOT_BJ/Camera1stBone/Camera1st");
        if (eye)
        {
            Camera camera = eye.gameObject.AddComponent<Camera>();
            camera.nearClipPlane = .01f;
            camera.farClipPlane = 1000;
            camera.fieldOfView = 55;//the default of the game
            float depth = 0;
            foreach (Camera other in Camera.allCameras)
                if (other != camera)
                    depth = Mathf.Max(depth, other.depth + 1);
            camera.depth = depth;//drawn last: the Game view shows it
        }

        // nothing of the tester goes in the scene file, nor what's added to it later (attachments...)
        foreach (Transform t in animRoot.GetComponentsInChildren<Transform>(true))
        {
            t.gameObject.hideFlags |= HideFlags.DontSaveInEditor;
            foreach (Component component in t.GetComponents<Component>())
                if (component)
                    component.hideFlags |= HideFlags.DontSaveInEditor;
            Object prefabLink = PrefabUtility.GetPrefabInstanceHandle(t.gameObject);//weapon, magazines, attachments: the link to their prefab is an object of its own
            if (prefabLink)
                prefabLink.hideFlags |= HideFlags.DontSaveInEditor;
        }
        if (linked)//the name and place given here go among the overrides of the instance: else a change of the prefab could put back the prefab's
        {
            PrefabUtility.RecordPrefabInstancePropertyModifications(cloneObject);
            PrefabUtility.RecordPrefabInstancePropertyModifications(cloneObject.transform);
        }

        if (equipClips.Count > 0)
            equipClips[0].SampleAnimation(anim.gameObject, equipClips[0].length);//the hold pose
        Selection.activeGameObject = weapClone.gameObject;
        if (view && eye)
            view.Frame(new Bounds(eye.position + eye.forward * .35f, Vector3.one * .8f), false);
    }

    /// <summary>
    /// Hook implementato dal gioco (file partial fuori dall'SDK) per aggiungere le sorgenti di animazioni
    /// che l'SDK non conosce. Senza quella parte la chiamata viene rimossa dal compilatore.
    /// </summary>
    static partial void CollectGameSpecificAnimationIds(GenericGun weapon, List<string> ids);

    /// <summary>
    /// Ogni animazione che l'arma puo' riprodurre: AnimationData base, override attivati da un attachment
    /// installato (es. bipode, varianti "deployed" comprese), override per-magazine del belt manager
    /// e override dei magazine compatibili. I nomi duplicati vengono scartati.
    /// </summary>
    public static List<string> CollectWeaponAnimationIds(GenericGun weapon)
    {
        var ids = new List<string>();
        if (weapon == null) return ids;

        //set base dell'arma
        AddAnimationDataIds(weapon.fpsAnimations, ids);

        //override attivati da un attachment installato (bipode e simili)
        if (weapon.attachmentAnimationOverrides != null)
        {
            foreach (AttachmentAnimationOverride attachment_over in weapon.attachmentAnimationOverrides)
            {
                if (attachment_over == null) continue;

                if (attachment_over.overrides == null) continue;
                foreach (AnimationOverride anim_over in attachment_over.overrides)
                {
                    if (anim_over == null) continue;
                    AddAnimationId(anim_over.override_animation, ids);
                    AddAnimationId(anim_over.override_animation_deployed, ids);
                }
            }
        }

        //override per-magazine ospitati nel belt manager
        AmmoBeltsFPSManager beltManager = weapon.GetComponent<AmmoBeltsFPSManager>();
        if (beltManager != null && beltManager.compatibleMagazines != null)
        {
            foreach (FPSMagManager fps_mag in beltManager.compatibleMagazines)
            {
                if (fps_mag == null) continue;

                AddAnimationId(fps_mag.override_reload_anim_partial, ids);
                AddAnimationId(fps_mag.override_reload_anim_full, ids);
            }
        }

        //magazine compatibili (gia' montati da SpawnCompatibleMagazinesAndAttachments): i loro override
        foreach (Magazine mag in weapon.GetComponentsInChildren<Magazine>(true))
        {
            if (mag == null) continue;

            AddAnimationId(mag.override_anim_reload_half, ids);
            AddAnimationId(mag.override_anim_reload_full, ids);
        }

        //sorgenti specifiche del gioco (non presenti nell'SDK): no-op se questa parte non e' inclusa
        CollectGameSpecificAnimationIds(weapon, ids);
        return ids;
    }

    private static void AddAnimationDataIds(AnimationData data, List<string> ids)
    {
        if (data == null) return;

        AddAnimationId(data.fps_putaway, ids);
        AddAnimationId(data.fps_unequip, ids);
        AddAnimationId(data.fps_reload_full, ids);
        AddAnimationId(data.fps_reload_half, ids);
        AddAnimationId(data.fps_bolt_action, ids);
        AddAnimationId(data.fps_chamber_open, ids);
        AddAnimationId(data.fps_chamber_open_noAmmo, ids);
        AddAnimationId(data.fps_chamber, ids);
        AddAnimationId(data.fps_chamber_close, ids);
        AddAnimationId(data.fps_chamber_close_noAmmo, ids);
        AddAnimationId(data.fps_change_barrell, ids);
        AddAnimationId(data.fps_bipod_deploy, ids);
        AddAnimationId(data.fps_bipod_undeploy, ids);

        if (data.multi_ammo_chambering != null)
        {
            foreach (var multianim in data.multi_ammo_chambering)
                AddAnimationId(multianim.anim_id, ids);
        }
    }

    private static void AddAnimationId(string anim_id, List<string> ids)
    {
        if (!string.IsNullOrEmpty(anim_id) && !ids.Contains(anim_id))
            ids.Add(anim_id);
    }

    private static void SetHideFlagsRecursive(Transform t, HideFlags flags)
    {
        t.gameObject.hideFlags = flags;
        foreach (Transform child in t) SetHideFlagsRecursive(child, flags);
    }

    /// <summary>
    /// Mette sull'arma di test tutto cio' che serve ad animare: i magazine compatibili (per socket) e gli
    /// attachment che portano un override di animazioni (es. il bipode), cosi' le clip si animano sul modello
    /// reale invece che su un'arma spoglia. Un solo scan dei prefab del progetto.
    /// </summary>
    private static void SpawnCompatibleMagazinesAndAttachments(GenericGun weapon)
    {
        bool wantsMagazines = weapon.magazinePosition != null && !string.IsNullOrEmpty(weapon.magazineSocket);

        string[] guids = AssetDatabase.FindAssets("t:Prefab");
        foreach (string guid in guids)
        {
            string path = AssetDatabase.GUIDToAssetPath(guid);
            GameObject prefab = AssetDatabase.LoadAssetAtPath<GameObject>(path);
            if (prefab == null) continue;

            //magazine compatibili -> magazinePosition
            Magazine mag = prefab.GetComponent<Magazine>();
            if (mag != null)
            {
                if (wantsMagazines && mag.socket == weapon.magazineSocket)
                    SpawnOnTester(prefab, weapon.magazinePosition);
                continue;
            }

            //attachment con override di animazioni -> la loro slot (serve vederli mentre si anima)
            Attachment att = prefab.GetComponent<Attachment>();
            if (att == null || string.IsNullOrEmpty(att.item_id)) continue;
            if (!HasAnimationOverrideFor(weapon, att.item_id)) continue;

            Transform slot = FindAttachmentSlot(weapon, att.item_id);
            if (slot != null && slot.childCount == 0)
                SpawnOnTester(prefab, slot);
        }
    }

    private static void SpawnOnTester(GameObject prefab, Transform parent)
    {
        GameObject inst = (GameObject)PrefabUtility.InstantiatePrefab(prefab);
        inst.transform.SetParent(parent, false);
        inst.transform.localPosition = Vector3.zero;
        inst.transform.localRotation = Quaternion.identity;
        inst.transform.localScale = Vector3.one;
    }

    private static bool HasAnimationOverrideFor(GenericGun weapon, string attachment_id)
    {
        if (weapon.attachmentAnimationOverrides == null) return false;

        foreach (AttachmentAnimationOverride attachment_over in weapon.attachmentAnimationOverrides)
        {
            if (attachment_over != null && attachment_id.Equals(attachment_over.attachment_id))
                return true;
        }
        return false;
    }

    private static Transform FindAttachmentSlot(GenericGun weapon, string attachment_id)
    {
        if (weapon.supportedAttachments == null) return null;

        foreach (SupportedAttachment slot in weapon.supportedAttachments)
        {
            if (slot != null && attachment_id.Equals(slot.attachment_id))
                return slot.attachmentPos;
        }
        return null;
    }

    /// <summary>
    /// Loads the .anim named exactly <paramref name="anim_name"/> (what the game loads from the bundle), ensures
    /// it is legacy + ClampForever, and adds it to the Animation component. Returns the
    /// list of clips actually added (so callers can post-process the asset itself).
    /// </summary>
    private static List<AnimationClip> AddAnimation(string anim_name, Animation anim)
    {
        var added = new List<AnimationClip>();
        if (string.IsNullOrEmpty(anim_name)) return added;

        string[] assets = AssetDatabase.FindAssets(anim_name + " t:AnimationClip");
        foreach (string guid in assets)
        {
            string path = AssetDatabase.GUIDToAssetPath(guid);
            //FindAssets matches by substring: keep only the .anim named like the id (M1903_BoltCycle must not pull in M1903_BoltCycle_UNERTL)
            if (!path.EndsWith(".anim", System.StringComparison.OrdinalIgnoreCase)) continue;
            if (!string.Equals(System.IO.Path.GetFileNameWithoutExtension(path), anim_name, System.StringComparison.OrdinalIgnoreCase)) continue;
            if (alreadyAdded.Contains(guid)) continue;

            AnimationClip temp = AssetDatabase.LoadAssetAtPath<AnimationClip>(path);
            if (temp == null) continue;

            if (temp.wrapMode != WrapMode.ClampForever || !temp.legacy)
            {
                temp.wrapMode = WrapMode.ClampForever;
                temp.legacy = true;
                EditorUtility.SetDirty(temp);
                clipsChanged = true;
            }
            //under its own name: a legacy state is named after its clip, so AddClip with a different name (SVT40_ReloadPArtial
            //stored in the asset vs SVT40_ReloadPartial id) adds a renamed COPY and the Animation window would edit that, not the asset
            anim.AddClip(temp, temp.name);
            alreadyAdded.Add(guid);
            added.Add(temp);
        }
        return added;
    }
}
#endif
