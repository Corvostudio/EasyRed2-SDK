using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using Object = UnityEngine.Object;

/// <summary>
/// First-person animations of guns, in their Inspector: the clips a gun plays, what would go wrong with them in game, the
/// tester (AnimationTesterTool) and the packing in the mod. With Animation Set "Use Custom" a gun of a mod plays .anim
/// clips of its mod, found by name; with a generic set, the generic clips of the game.
/// </summary>
[InitializeOnLoad]
public static class GunAnimationTools
{
    const string HandsPath = "RIGROOT_BJ/CenterSpine2_BJ/";//the gun in hand is a child of this bone, under its name in game

    /// <summary>The clips of the game for the generic Animation Sets</summary>
    static readonly HashSet<string> GenericClips = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        "Generic_BA_Bolt_Action", "Generic_BA_Close_Bolt", "Generic_BA_Loading_Bolt", "Generic_BA_Open_Bolt", "Generic_BA_Reload_Empty",
        "Generic_BA_Reload_Partial", "Generic_Bipod_Open", "Generic_GWM_Equip", "Generic_GWM_Reload_Empty", "Generic_GWM_Reload_Partial",
        "Generic_HG_Equip", "Generic_HG_Reload", "Generic_MG_Reload", "Generic_RL_Equip", "Generic_RL_Reload",
        "Generic_SG_Finalize_Reload_Full", "Generic_SG_Finalize_Reload_Partial", "Generic_SG_Initial_Reload", "Generic_SG_Pump_Action", "Generic_SG_Reload",
    };

    // the clip fields of AnimationData, with what each clip is for
    struct Slot { public string field, label; public Func<AnimationData, string> clip; }
    static readonly Slot[] Slots =
    {
        new Slot { field = nameof(AnimationData.fps_putaway), label = "Equip", clip = d => d.fps_putaway },
        new Slot { field = nameof(AnimationData.fps_unequip), label = "Unequip", clip = d => d.fps_unequip },
        new Slot { field = nameof(AnimationData.fps_reload_full), label = "Reload, empty", clip = d => d.fps_reload_full },
        new Slot { field = nameof(AnimationData.fps_reload_half), label = "Reload, partial", clip = d => d.fps_reload_half },
        new Slot { field = nameof(AnimationData.fps_bolt_action), label = "Bolt action", clip = d => d.fps_bolt_action },
        new Slot { field = nameof(AnimationData.fps_chamber_open), label = "Chamber open", clip = d => d.fps_chamber_open },
        new Slot { field = nameof(AnimationData.fps_chamber_open_noAmmo), label = "Chamber open, empty", clip = d => d.fps_chamber_open_noAmmo },
        new Slot { field = nameof(AnimationData.fps_chamber), label = "Load a round", clip = d => d.fps_chamber },
        new Slot { field = nameof(AnimationData.fps_chamber_close), label = "Chamber close", clip = d => d.fps_chamber_close },
        new Slot { field = nameof(AnimationData.fps_chamber_close_noAmmo), label = "Chamber close, empty", clip = d => d.fps_chamber_close_noAmmo },
        new Slot { field = nameof(AnimationData.fps_change_barrell), label = "Barrel change", clip = d => d.fps_change_barrell },
        new Slot { field = nameof(AnimationData.fps_bipod_deploy), label = "Bipod deploy", clip = d => d.fps_bipod_deploy },
        new Slot { field = nameof(AnimationData.fps_bipod_undeploy), label = "Bipod undeploy", clip = d => d.fps_bipod_undeploy },
    };
    static string SlotLabel(string field)
    {
        foreach (Slot slot in Slots)
            if (slot.field == field)
                return slot.label;
        return field;
    }

    // kinds of problems: the title groups them in the Mod Compiler report, the fix says what to do
    const string NO_EQUIP = "Guns without an equip clip", NO_EQUIP_FIX = "Type the name of its equip clip in Fps Animations > Fps_putaway, or pick a generic Animation Set there.";
    const string GENERIC = "Guns with a generic Animation Set and clips of their own", GENERIC_FIX = "To play your clips, set Animation Set (in Fps Animations) to Use Custom. To keep the generic ones, empty those fields.";
    const string MISSING = "Gun clips not found", MISSING_FIX = "Check the name in the gun's fields: the game finds a clip by the name of its .anim file.";
    const string IN_MODEL = "Gun clips inside model files", IN_MODEL_FIX = "The game loads only .anim clips. Extract (in the gun's Inspector) makes a .anim copy of it next to the model.";
    const string DUPLICATE = "Gun clips with the same name", DUPLICATE_FIX = "Rename all but one: the game finds clips by name.";
    const string OTHER_GUN = "Gun clips made for a gun with another name", OTHER_GUN_FIX = "Clips find the parts of the gun by its name. Rename the prefab like the gun of the clips, or set Recycled Animations Weapon Id (in Fps Animations) to that name.";
    const string MAGAZINE = "Gun clips that move the magazine itself", MAGAZINE_FIX = "The Mod Compiler removes these curves. Animate the Magazine Position of the gun instead: the magazine follows it.";
    const string SPIN = "Equip and bipod clips that move Spin_pos", SPIN_FIX = "The game moves Spin_pos itself, so the Mod Compiler removes these curves from equip and bipod clips.";

    /// <summary>Something that would go wrong in game. Title and fix are the same for every problem of a kind.</summary>
    public class Problem
    {
        public readonly bool error;
        public readonly string title, fix, message;
        public readonly Object context;
        public string action;//the button that fixes it, null = none
        public Action run;//the fix

        public Problem(bool error, string title, string fix, string message, Object context)
        {
            this.error = error;
            this.title = title;
            this.fix = fix;
            this.message = message;
            this.context = context;
        }
    }

    static int projectVersion;//changes with the project: the checks run again
    static GunAnimationTools()
    {
        EditorApplication.projectChanged += Changed;
        EditorSceneManager.sceneOpened += (scene, mode) => CloseTester();
        EditorSceneManager.newSceneCreated += (scene, setup, mode) => CloseTester();
        EditorApplication.playModeStateChanged += state => { if (state == PlayModeStateChange.ExitingEditMode) CloseTester(); };
    }
    static void Changed()
    {
        animPaths.Clear();
        projectVersion++;
    }
    static void CloseTester()
    {
        FpsClipPlayer.Stop();
        AnimationTesterTool.CloseTesters();
    }


    // ---------------- FINDING CLIPS ----------------

    static readonly Dictionary<string, List<string>> animPaths = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);

    /// <summary>The .anim files of the project with that name, any case: the game loads a clip by the name of its file</summary>
    public static List<string> AnimPaths(string name)
    {
        if (string.IsNullOrEmpty(name))
            return new List<string>();
        if (!animPaths.TryGetValue(name, out List<string> paths))
        {
            paths = new List<string>();
            foreach (string guid in AssetDatabase.FindAssets(name + " t:AnimationClip", new[] { "Assets" }))
            {
                string path = AssetDatabase.GUIDToAssetPath(guid);
                if (path.EndsWith(".anim", StringComparison.OrdinalIgnoreCase) && !paths.Contains(path) &&
                    string.Equals(Path.GetFileNameWithoutExtension(path), name, StringComparison.OrdinalIgnoreCase))
                    paths.Add(path);
            }
            animPaths[name] = paths;
        }
        return paths;
    }
    /// <summary>The clip with that name, when there's exactly one</summary>
    static AnimationClip Find(string name)
    {
        List<string> paths = AnimPaths(name);
        return paths.Count == 1 ? Load(paths[0]) : null;
    }
    static AnimationClip Load(string path) { return AssetDatabase.LoadAssetAtPath<AnimationClip>(path); }

    /// <summary>A clip inside a model file named that way: an FBX export not extracted yet</summary>
    static AnimationClip ClipInModel(string name)
    {
        foreach (string guid in AssetDatabase.FindAssets(name, new[] { "Assets" }))
        {
            string path = AssetDatabase.GUIDToAssetPath(guid);
            if (!(AssetImporter.GetAtPath(path) is ModelImporter) || !string.Equals(Path.GetFileNameWithoutExtension(path), name, StringComparison.OrdinalIgnoreCase))
                continue;
            foreach (Object sub in AssetDatabase.LoadAllAssetRepresentationsAtPath(path))
                if (sub is AnimationClip clip && !clip.name.StartsWith("__preview__"))
                    return clip;
        }
        return null;
    }

    /// <summary>A .anim copy, named that way, of a clip inside a model file, next to the model</summary>
    static void Extract(AnimationClip source, string name)
    {
        string model = AssetDatabase.GetAssetPath(source);
        string path = AssetDatabase.GenerateUniqueAssetPath(Path.GetDirectoryName(model).Replace('\\', '/') + "/" + name + ".anim");
        AnimationClip copy = Object.Instantiate(source);
        copy.name = Path.GetFileNameWithoutExtension(path);
        copy.legacy = true;
        copy.wrapMode = WrapMode.ClampForever;
        AssetDatabase.CreateAsset(copy, path);
        AssetDatabase.SaveAssets();
        Debug.Log("Made " + path + " from the clip '" + source.name + "' of " + model + ".", copy);
    }


    // ---------------- GUNS AND THEIR CLIPS ----------------

    struct Clip { public string name, label; }

    /// <summary>The clips the gun plays, each once, with what they're for</summary>
    static List<Clip> ClipsOf(GenericGun gun)
    {
        var roles = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
        void Role(string name, string role)
        {
            if (string.IsNullOrEmpty(name))
                return;
            if (!roles.TryGetValue(name, out List<string> list))
                roles[name] = list = new List<string>();
            if (!list.Contains(role))
                list.Add(role);
        }
        AnimationData data = gun.fpsAnimations;
        foreach (Slot slot in Slots)
            Role(slot.clip(data), slot.label);
        if (data.multi_ammo_chambering != null)
            foreach (var multi in data.multi_ammo_chambering)
                Role(multi.anim_id, "Load " + multi.ammo_count + " rounds");
        if (gun.attachmentAnimationOverrides != null)
            foreach (AttachmentAnimationOverride attachment in gun.attachmentAnimationOverrides)
                if (attachment != null && attachment.overrides != null)
                    foreach (AnimationOverride row in attachment.overrides)
                        if (row != null)
                        {
                            string role = SlotLabel(row.animation_field) + ", with " + attachment.attachment_id;
                            Role(row.override_animation, role);
                            Role(row.override_animation_deployed, role + ", deployed");
                        }
        AmmoBeltsFPSManager belts = gun.GetComponent<AmmoBeltsFPSManager>();
        if (belts && belts.compatibleMagazines != null)
            foreach (FPSMagManager magazine in belts.compatibleMagazines)
                if (magazine != null)
                {
                    Role(magazine.override_reload_anim_partial, "Reload, partial, with " + magazine.mag_id);
                    Role(magazine.override_reload_anim_full, "Reload, empty, with " + magazine.mag_id);
                }
        foreach (Magazine magazine in gun.GetComponentsInChildren<Magazine>(true))
        {
            Role(magazine.override_anim_reload_half, "Reload, partial, with " + magazine.name);
            Role(magazine.override_anim_reload_full, "Reload, empty, with " + magazine.name);
        }

        var clips = new List<Clip>();
        foreach (string name in AnimationTesterTool.CollectWeaponAnimationIds(gun))
            clips.Add(new Clip { name = name, label = roles.TryGetValue(name, out List<string> list) ? string.Join(" / ", list) : "Other" });
        return clips;
    }

    /// <summary>
    /// The clips that take the gun in or out of the hands, and the bipod in or out (deployed, the hands hold the last frame
    /// of the deploy): the game moves Spin_pos, they must not
    /// </summary>
    static HashSet<string> EquipClips(GenericGun gun)
    {
        var clips = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        void Add(string name)
        {
            if (!string.IsNullOrEmpty(name))
                clips.Add(name);
        }
        Add(gun.fpsAnimations.fps_putaway);
        Add(gun.fpsAnimations.fps_unequip);
        Add(gun.fpsAnimations.fps_bipod_deploy);
        Add(gun.fpsAnimations.fps_bipod_undeploy);
        if (gun.attachmentAnimationOverrides != null)
            foreach (AttachmentAnimationOverride attachment in gun.attachmentAnimationOverrides)
                if (attachment != null && attachment.overrides != null)
                    foreach (AnimationOverride row in attachment.overrides)
                        if (row != null && (row.animation_field == nameof(AnimationData.fps_putaway) || row.animation_field == nameof(AnimationData.fps_unequip) ||
                            row.animation_field == nameof(AnimationData.fps_bipod_deploy) || row.animation_field == nameof(AnimationData.fps_bipod_undeploy)))
                        {
                            Add(row.override_animation);
                            Add(row.override_animation_deployed);
                        }
        return clips;
    }

    /// <summary>The prefab of the gun: itself, the one it's a copy of in a scene, or the one open in Prefab Mode. Null: none.</summary>
    static GameObject PrefabOf(GenericGun gun)
    {
        GameObject go = gun.gameObject;
        PrefabStage stage = PrefabStageUtility.GetPrefabStage(go);
        if (stage != null)
            return stage.prefabContentsRoot == go ? AssetDatabase.LoadAssetAtPath<GameObject>(stage.assetPath) : null;
        return EditorUtility.IsPersistent(go) ? go : PrefabUtility.GetCorrespondingObjectFromSource(go);
    }

    /// <summary>The name of the gun in game, which clips use to find its parts: Recycled Animations Weapon Id, else its prefab's</summary>
    public static string NameInGame(GenericGun gun)
    {
        string recycled = gun.fpsAnimations.recycledAnimationsWeaponId;
        if (!string.IsNullOrEmpty(recycled))
            return recycled;
        GameObject prefab = PrefabOf(gun);
        return prefab ? prefab.name : gun.gameObject.name;
    }

    /// <summary>The mod (AssetBundle) the prefab of the gun goes in, "" when none</summary>
    static string ModOf(GenericGun gun)
    {
        GameObject prefab = PrefabOf(gun);
        AssetImporter importer = prefab ? AssetImporter.GetAtPath(AssetDatabase.GetAssetPath(prefab)) : null;
        return importer ? importer.assetBundleName : "";
    }

    /// <summary>The gun the checks and fixes are for: the gun itself, or the one the tester's copy is of</summary>
    static GenericGun OwnerOf(GenericGun gun, AnimationTesterChecker tester)
    {
        return tester && tester.attached_weapon && tester.attached_weapon != gun && gun.transform.IsChildOf(tester.transform) ? tester.attached_weapon : gun;
    }


    // ---------------- CHECKS ----------------

    static readonly Dictionary<int, string> checkKeys = new Dictionary<int, string>();
    static readonly Dictionary<int, List<Problem>> checkResults = new Dictionary<int, List<Problem>>();

    /// <summary>The checks of the gun, run again when its clips, its fields or the project change</summary>
    public static List<Problem> ChecksOf(GenericGun gun)
    {
        AnimationData data = gun.fpsAnimations;
        var key = new StringBuilder();
        key.Append(projectVersion).Append('|').Append((int)data.animationSet).Append('|').Append(NameInGame(gun)).Append('|')
            .Append(data.fps_putaway).Append('|').Append(data.fps_unequip).Append('|').Append(data.fps_bipod_deploy).Append('|').Append(data.fps_bipod_undeploy).Append('|')
            .Append(gun.spin_pos ? gun.spin_pos.name : "").Append('|').Append(gun.magazinePosition ? gun.magazinePosition.name : "").Append('|');
        foreach (string name in AnimationTesterTool.CollectWeaponAnimationIds(gun))
        {
            List<string> paths = AnimPaths(name);
            AnimationClip clip = paths.Count == 1 ? Load(paths[0]) : null;
            key.Append(name).Append(':').Append(paths.Count).Append(':').Append(clip ? EditorUtility.GetDirtyCount(clip) : -1).Append(';');//edits in the Animation window too
        }
        int id = gun.GetInstanceID();
        if (!checkKeys.TryGetValue(id, out string old) || old != key.ToString() || !checkResults.ContainsKey(id))
        {
            checkResults[id] = Check(gun);
            checkKeys[id] = key.ToString();
        }
        return checkResults[id];
    }

    /// <summary>
    /// What would go wrong in game with the clips of the gun: a generic set ignoring them, no equip, clips missing, inside
    /// models or doubled, made for a gun with another name, moving what the Mod Compiler strips (the magazine, Spin_pos).
    /// Only a missing equip is an error: a clip name can sit in a field this gun never uses.
    /// </summary>
    public static List<Problem> Check(GenericGun gun)
    {
        var problems = new List<Problem>();
        AnimationData data = gun.fpsAnimations;
        List<string> names = AnimationTesterTool.CollectWeaponAnimationIds(gun);
        if (data.animationSet != AnimationData.FPSAnimationSet.UseCustom)
        {
            List<string> own = names.FindAll(name => !GenericClips.Contains(name));
            if (own.Count > 0)
                problems.Add(new Problem(false, GENERIC, GENERIC_FIX, "Animation Set is " + ObjectNames.NicifyVariableName(data.animationSet.ToString()) +
                    ": in game this gun plays the generic clips of the game, not " + Quote(own) + ".", gun)
                { action = "Use mine", run = () => SetField(gun, "fpsAnimations.animationSet", p => p.intValue = (int)AnimationData.FPSAnimationSet.UseCustom) });
            return problems;
        }
        if (string.IsNullOrEmpty(data.fps_putaway))
            problems.Add(new Problem(true, NO_EQUIP, NO_EQUIP_FIX, "No equip clip: in game a gun of a mod then plays the generic animations of the game.", gun));

        string nameInGame = NameInGame(gun);
        string magazine = gun.magazinePosition ? gun.magazinePosition.name : null, spin = gun.spin_pos ? gun.spin_pos.name : null;
        HashSet<string> equips = EquipClips(gun);
        var otherGuns = new Dictionary<string, List<string>>();//name of the gun the clips are made for: the clips
        var magazineClips = new List<string>();
        var spinClips = new List<AnimationClip>();
        foreach (string name in names)
        {
            bool equip = string.Equals(name, data.fps_putaway, StringComparison.OrdinalIgnoreCase);
            string inGame = equip ? ": in game a gun of a mod then plays the generic animations of the game." : ": where the game plays it, nothing moves.";
            List<string> paths = AnimPaths(name);
            if (paths.Count == 0)
            {
                AnimationClip inModel = ClipInModel(name);
                if (inModel)
                    problems.Add(new Problem(equip, IN_MODEL, IN_MODEL_FIX, "'" + name + "' is inside the model file " + AssetDatabase.GetAssetPath(inModel) + inGame, inModel)
                    { action = "Extract", run = () => Extract(inModel, name) });
                else
                    problems.Add(new Problem(equip, MISSING, MISSING_FIX, "No clip named '" + name + "' in the project" + inGame, gun));
                continue;
            }
            if (paths.Count > 1)
            {
                problems.Add(new Problem(equip, DUPLICATE, DUPLICATE_FIX, paths.Count + " clips are named '" + name + "': " + string.Join(", ", paths) + ".", Load(paths[1])));
                continue;
            }
            AnimationClip clip = Load(paths[0]);
            if (!clip)
                continue;

            var guns = new Dictionary<string, int>();//the guns whose parts the clip moves: their curves
            int magazineCurves = 0, spinCurves = 0;
            foreach (EditorCurveBinding binding in AnimationUtility.GetCurveBindings(clip))
            {
                string path = binding.path;
                if (path.StartsWith(HandsPath, StringComparison.Ordinal))
                {
                    string first = path.Substring(HandsPath.Length);
                    int slash = first.IndexOf('/');
                    if (slash >= 0)
                        first = first.Substring(0, slash);
                    if (!first.EndsWith("_BJ", StringComparison.Ordinal) && first != "Camera1st")//the bones of the hands, the camera of old rigs
                        guns[first] = guns.TryGetValue(first, out int count) ? count + 1 : 1;
                }
                //what the Mod Compiler strips (RemoveKeyframes), which leaves the curves there without keys
                bool onMagazine = magazine != null && path.Contains("/" + magazine + "/");
                bool onSpin = spin != null && equips.Contains(name) && path.EndsWith("/" + spin, StringComparison.Ordinal);
                if ((onMagazine || onSpin) && AnimationUtility.GetEditorCurve(clip, binding)?.length > 0)
                {
                    if (onMagazine)
                        magazineCurves++;
                    if (onSpin)
                        spinCurves++;
                }
            }
            if (guns.Count > 0 && !guns.ContainsKey(nameInGame))
            {
                string other = null;
                foreach (KeyValuePair<string, int> pair in guns)
                    if (other == null || pair.Value > guns[other])
                        other = pair.Key;
                if (!otherGuns.TryGetValue(other, out List<string> list))
                    otherGuns[other] = list = new List<string>();
                list.Add(name);
            }
            if (magazineCurves > 0)
                magazineClips.Add(name);
            if (spinCurves > 0)
                spinClips.Add(clip);
        }

        foreach (KeyValuePair<string, List<string>> pair in otherGuns)
        {
            string other = pair.Key;
            var problem = new Problem(false, OTHER_GUN, OTHER_GUN_FIX, Quote(pair.Value) + (pair.Value.Count == 1 ? " moves" : " move") +
                " the parts of a gun named '" + other + "', but in game this gun is named '" + nameInGame + "': its parts stay still.", gun);
            if (otherGuns.Count == 1)
            {
                problem.action = "Use name";
                problem.run = () => SetField(gun, "fpsAnimations.recycledAnimationsWeaponId", p => p.stringValue = other);
            }
            problems.Add(problem);
        }
        if (magazineClips.Count > 0)
            problems.Add(new Problem(false, MAGAZINE, MAGAZINE_FIX, Quote(magazineClips) + (magazineClips.Count == 1 ? " moves" : " move") +
                " the magazine itself, under '" + magazine + "'.", gun));
        if (spinClips.Count > 0)
            problems.Add(new Problem(false, SPIN, SPIN_FIX, Quote(spinClips.ConvertAll(clip => clip.name)) + (spinClips.Count == 1 ? " moves" : " move") +
                " Spin_pos ('" + spin + "').", spinClips[0])
            { action = "Remove", run = () => RemoveCurves(spinClips, "/" + spin) });
        return problems;
    }

    /// <summary>'a', 'b' and 'c', or the first three and how many more</summary>
    static string Quote(List<string> names)
    {
        var quoted = new List<string>();
        for (int i = 0; i < names.Count && i < 3; i++)
            quoted.Add("'" + names[i] + "'");
        if (names.Count > 3)
            return string.Join(", ", quoted) + " and " + (names.Count - 3) + " more";
        if (quoted.Count > 1)
            return string.Join(", ", quoted.GetRange(0, quoted.Count - 1)) + " and " + quoted[quoted.Count - 1];
        return quoted.Count == 1 ? quoted[0] : "";
    }

    static void SetField(GenericGun gun, string path, Action<SerializedProperty> set)
    {
        var so = new SerializedObject(gun);
        set(so.FindProperty(path));
        so.ApplyModifiedProperties();//with undo, and as an override on a prefab in a scene
        if (EditorUtility.IsPersistent(gun))
            AssetDatabase.SaveAssetIfDirty(gun);
    }

    /// <summary>Removes from the clips the curves whose path ends that way (undo brings them back)</summary>
    static void RemoveCurves(List<AnimationClip> clips, string pathEnd)
    {
        foreach (AnimationClip clip in clips)
        {
            if (!clip)
                continue;
            Undo.RegisterCompleteObjectUndo(clip, "Remove curves");
            foreach (EditorCurveBinding binding in AnimationUtility.GetCurveBindings(clip))
                if (binding.path.EndsWith(pathEnd, StringComparison.Ordinal))
                    AnimationUtility.SetEditorCurve(clip, binding, null);
            EditorUtility.SetDirty(clip);
        }
        AssetDatabase.SaveAssets();
    }

    static string Ready(GenericGun gun)
    {
        if (gun.fpsAnimations.animationSet != AnimationData.FPSAnimationSet.UseCustom)
            return "Ready: in game this gun plays the generic clips of the game.";
        string equip = gun.fpsAnimations.fps_putaway;
        AnimationClip clip = Find(equip);
        AssetImporter importer = clip ? AssetImporter.GetAtPath(AssetDatabase.GetAssetPath(clip)) : null;
        if (importer && importer.assetBundleName == GenericGun.baseGameAnimationsBundleName)
            return "Ready.";//a gun of the game
        if (!PrefabOf(gun))
            return "Ready. To put this gun in a mod, drag it into the Project window to make a prefab of it.";
        string mod = ModOf(gun);
        if (string.IsNullOrEmpty(mod))
            return "Ready. This gun isn't in a mod yet: select its prefab in the Project window and pick an AssetBundle at the bottom of the Inspector. The Mod Compiler then packs its clips with it.";
        return "Ready. The Mod Compiler packs these clips in the mod '" + mod + "'.";
    }


    // ---------------- PACKING ----------------

    /// <summary>
    /// Puts in the mod every .anim clip the gun names (also for its attachments and belts), as the game plays them: legacy,
    /// ClampForever, without the curves the game drives (RemoveKeyframes). Returns what the checks found before.
    /// </summary>
    public static List<Problem> PackForMod(GenericGun gun, string bundle)
    {
        List<Problem> problems = Check(gun);//before the curves the Mod Compiler strips are gone: the report says which
        HashSet<string> equips = EquipClips(gun);
        foreach (string name in AnimationTesterTool.CollectWeaponAnimationIds(gun))
            foreach (string path in AnimPaths(name))
                PackClip(path, WrapMode.ClampForever, bundle, gun, equips.Contains(name));
        Changed();
        return problems;
    }

    /// <summary>The reload clips a magazine brings, in the mod with it</summary>
    public static void PackForMod(Magazine magazine, string bundle)
    {
        foreach (string name in new[] { magazine.override_anim_reload_half, magazine.override_anim_reload_full })
            foreach (string path in AnimPaths(name))
                PackClip(path, WrapMode.ClampForever, bundle, null, false);
    }

    /// <summary>A .anim clip in the mod: legacy, with that wrap mode; for a gun also without the curves the game drives. Not the game's own clips.</summary>
    public static void PackClip(string path, WrapMode wrap, string bundle, GenericGun gun, bool equip)
    {
        AnimationClip clip = path.EndsWith(".anim", StringComparison.OrdinalIgnoreCase) ? Load(path) : null;
        AssetImporter importer = clip ? AssetImporter.GetAtPath(path) : null;
        if (!importer || importer.assetBundleName == GenericGun.baseGameAnimationsBundleName || importer.assetBundleName == GenericGun.genericAnimBundleName)
            return;
        if (clip.wrapMode != wrap || !clip.legacy)
        {
            clip.wrapMode = wrap;
            clip.legacy = true;
            EditorUtility.SetDirty(clip);
        }
        if (gun)
            RemoveKeyframes.RemoveSpecificKeyframes(path, gun, equip);
        AssetDatabase.SaveAssetIfDirty(clip);//before the reimport below
        if (importer.assetBundleName != bundle)
        {
            importer.assetBundleName = bundle;
            EditorUtility.SetDirty(importer);
            importer.SaveAndReimport();
        }
    }


    // ---------------- INSPECTOR PANEL ----------------

    /// <summary>
    /// The first-person animations of a gun, in its Inspector or in the tester's: its clips, the checks and the buttons of
    /// the tester. For the tester's copy of a gun, the checks and fixes are for the gun it's a copy of.
    /// </summary>
    public static void DrawPanel(GenericGun gun)
    {
        if (Application.isPlaying)//the tester closes in play mode, and guns in game aren't their prefabs
            return;
        AnimationTesterChecker tester = AnimationTesterTool.TesterOf(gun);
        GenericGun owner = OwnerOf(gun, tester);
        EditorGUILayout.Space(6);
        EditorGUILayout.LabelField("First-person animations", EditorStyles.boldLabel);
        if (owner != gun)
            EditorGUILayout.HelpBox("This is the tester's copy of '" + owner.name + "': changes made to it are not kept.", MessageType.None);
        AnimationData.FPSAnimationSet set = owner.fpsAnimations.animationSet;
        if (set != AnimationData.FPSAnimationSet.UseCustom)
            EditorGUILayout.HelpBox("Animation Set: " + ObjectNames.NicifyVariableName(set.ToString()) + ". In game this gun plays the generic clips of the game, which the tester can't show. To use your own clips, set Animation Set (in Fps Animations, below) to Use Custom.", MessageType.Info);

        List<Clip> clips = ClipsOf(gun);//of the copy when testing: it holds the magazines
        foreach (Clip clip in clips)
            ClipRow(clip, tester);
        if (clips.Count == 0)
            EditorGUILayout.LabelField("No clips named in Fps Animations.", EditorStyles.miniLabel);

        EditorGUILayout.Space(2);
        DrawChecks(owner);
        if (tester)
        {
            EditorGUILayout.HelpBox("The Game view shows the gun as the player sees it. To change a clip: press Edit clips, pick the clip at the top left of the Animation window, press its record button, then move the bones or the parts of the gun in the Hierarchy, under '" + tester.transform.root.name + "'.", MessageType.Info);
            using (new EditorGUILayout.HorizontalScope())
            {
                if (GUILayout.Button(new GUIContent("Play all", "Every clip once, from the equip to the unequip.")))
                    FpsClipPlayer.Play(tester.gameObject, AllSteps(gun, clips));
                if (GUILayout.Button(new GUIContent("Edit clips", "Opens the Animation window on these hands: pick a clip at its top left.")))
                {
                    Selection.activeGameObject = tester.gameObject;
                    EditorApplication.ExecuteMenuItem("Window/Animation/Animation");
                }
                if (GUILayout.Button("Close tester"))
                {
                    CloseTester();
                    GUIUtility.ExitGUI();
                }
            }
        }
        else
            using (new EditorGUILayout.HorizontalScope())
            {
                if (GUILayout.Button(new GUIContent("Test animations", "FPS hands holding this gun, with its clips: the Game view shows what the player sees. Play the clips, or change them in the Animation window.")))
                {
                    AnimationTesterTool.ToggleAnimationTester(owner);
                    GUIUtility.ExitGUI();
                }
                if (GUILayout.Button(new GUIContent("Open the Mod Compiler", "It checks the mod and packs this gun in it, with its clips.")))
                    EditorApplication.ExecuteMenuItem("ER2 TOOLS/MOD COMPILER");
            }
    }

    static void ClipRow(Clip clip, AnimationTesterChecker tester)
    {
        List<string> paths = AnimPaths(clip.name);
        AnimationClip asset = paths.Count == 1 ? Load(paths[0]) : null;
        using (new EditorGUILayout.HorizontalScope())
        {
            EditorGUILayout.LabelField(new GUIContent(clip.label, clip.label), GUILayout.Width(EditorGUIUtility.labelWidth));
            string text = asset ? clip.name : paths.Count > 1 ? clip.name + " (" + paths.Count + " clips by this name)" : clip.name + " (not found)";
            EditorGUILayout.LabelField(new GUIContent(text, asset ? AssetDatabase.GetAssetPath(asset) : text), EditorStyles.miniLabel);
            using (new EditorGUI.DisabledScope(!asset))
                if (tester)
                {
                    if (GUILayout.Button("Play", EditorStyles.miniButton, GUILayout.Width(44)))
                        FpsClipPlayer.Play(tester.gameObject, FpsClipPlayer.Forward(asset));
                }
                else if (GUILayout.Button("Show", EditorStyles.miniButton, GUILayout.Width(44)))
                    EditorGUIUtility.PingObject(asset);
        }
    }

    /// <summary>Every clip once: the equip, the others in the order of the list, the unequip (or the equip backwards, as in game)</summary>
    static List<FpsClipPlayer.Step> AllSteps(GenericGun gun, List<Clip> clips)
    {
        AnimationClip equip = Find(gun.fpsAnimations.fps_putaway), unequip = Find(gun.fpsAnimations.fps_unequip);
        List<FpsClipPlayer.Step> steps = FpsClipPlayer.Forward(equip);
        foreach (Clip clip in clips)
        {
            AnimationClip asset = Find(clip.name);
            if (asset && asset != equip && asset != unequip)
                steps.AddRange(FpsClipPlayer.Forward(asset));
        }
        steps.AddRange(unequip ? FpsClipPlayer.Forward(unequip) : FpsClipPlayer.Backward(equip));
        return steps;
    }

    /// <summary>The checks of the gun: what's wrong and its fix, or that it's ready</summary>
    static void DrawChecks(GenericGun gun)
    {
        List<Problem> problems = ChecksOf(gun);
        if (problems.Count == 0)
        {
            EditorGUILayout.HelpBox(Ready(gun), MessageType.Info);
            return;
        }
        foreach (Problem problem in problems)
            using (new EditorGUILayout.HorizontalScope())
            {
                EditorGUILayout.HelpBox(problem.message + "\n" + problem.fix, problem.error ? MessageType.Error : MessageType.Warning);
                if (problem.run != null)
                {
                    if (GUILayout.Button(problem.action, GUILayout.Width(64), GUILayout.Height(38)))
                    {
                        problem.run();
                        Changed();
                        GUIUtility.ExitGUI();
                    }
                }
                else if (problem.context && problem.context != gun && EditorUtility.IsPersistent(problem.context) && GUILayout.Button("Show", GUILayout.Width(64), GUILayout.Height(38)))
                    EditorGUIUtility.PingObject(problem.context);
            }
    }
}

[CustomEditor(typeof(AnimationTesterChecker))]
public class AnimationTesterCheckerEditor : Editor
{
    public override void OnInspectorGUI()
    {
        var tester = (AnimationTesterChecker)target;
        GenericGun copy = tester.GetComponentInChildren<GenericGun>(true);
        if (!copy || !tester.attached_weapon)
        {
            EditorGUILayout.HelpBox("The gun tested is gone.", MessageType.Warning);
            if (GUILayout.Button("Close tester"))
            {
                FpsClipPlayer.Stop();
                AnimationTesterTool.CloseTesters();
                GUIUtility.ExitGUI();
            }
            return;
        }
        GunAnimationTools.DrawPanel(copy);
    }
}
