using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEditorInternal;
using UnityEngine;
using UnityEngine.SceneManagement;
using Object = UnityEngine.Object;

/// <summary>
/// First-person animations of melee weapons and of bayonets held as knives. A move set names its clips: clips of the
/// game, or .anim clips of the project that the Mod Compiler packs in the mod. In game a mod item plays the clip of its
/// mod when the mod has one by that name and the game doesn't. Here: the Inspector panel, the checks, copies of the
/// example clips to start from, the tester and the packing.
/// </summary>
[InitializeOnLoad]
public static class MeleeAnimationTools
{
    public const string ItemPath = "RIGROOT_BJ/CenterSpine2_BJ/Item_1";//the weapon in hand, as the game names it
    const string SkeletonGuid = "e9b29378b79923549ac1c7be134151fc", SkeletonName = "skeleton for animations";
    const string Example = "ExampleSword";//the example clips are ExampleSword_Equip and so on
    static readonly string[] Roles = { "Equip", "Unequip", "Swing_L", "Swing_R", "Sprint", "Block_In", "Block_Out", "Block_Recoil" };
    const float JumpCm = 1, JumpDegrees = 3;//how far a clip can start or end from where the clip before it ends

    /// <summary>The clips of the game a move set can name</summary>
    public static readonly string[] GameClips =
    {
        "Melee_Bayonet_Equip", "Melee_Bayonet_Unequip", "Melee_Bayonet_Swing_L", "Melee_Bayonet_Swing_R",
        "Melee_Katana_Equip", "Melee_Katana_Swing_L", "Melee_Katana_Swing_R",
        "Melee_Sword_Equip", "Melee_Sword_Unequip", "Melee_Sword_Swing_L", "Melee_Sword_Swing_R",
        "Melee_Sword_Block_In", "Melee_Sword_Block_Out", "Melee_Sword_Block_Recoil",
        "Melee_Gunto_Equip", "Melee_Gunto_Unequip", "Melee_Gunto_Swing_L", "Melee_Gunto_Swing_R", "Melee_Gunto_Swing_D",
        "Melee_Gunto_Sprint", "Melee_Gunto_Block_In", "Melee_Gunto_Block_Out", "Melee_Gunto_Block_Recoil",
        "Melee_Sprint", "Melee_Block_In", "Melee_Block_Out", "Melee_Block_Recoil", "Melee_Block_Idle",
    };
    static readonly HashSet<string> gameClips = new HashSet<string>(GameClips, StringComparer.OrdinalIgnoreCase);
    /// <summary>The FPS hands sets of the game</summary>
    public static readonly string[] HandsSets =
    {
        "anims_knife", "anims_rifle", "anims_rifle_german", "anims_rifle_bayonet", "anims_rifle_at", "anims_rifle_shotgun",
        "anims_auto_low", "anims_auto_high", "anims_pistol", "anims_auto_pistol", "anims_bazooka", "anims_flamethrower",
    };

    public static bool IsGameClip(string name) { return !string.IsNullOrEmpty(name) && gameClips.Contains(name); }

    // the single clips of a move set, in the order the panel shows them (the swings go after the unequip)
    struct Slot { public string field, label, tip; public bool optional; }
    static readonly Slot[] Slots =
    {
        new Slot { field = "fpsEquipAnim", label = "Equip", tip = "Taking the weapon in hand. Its last frame is the hold pose, where the other clips start and end." },
        new Slot { field = "fpsUnequipAnim", label = "Unequip", optional = true, tip = "Putting the weapon away, from the hold pose. Empty = the equip played backwards." },
        new Slot { field = "fpsSprintAnim", label = "Sprint", optional = true, tip = "Loop while sprinting: its last frame is its first. Empty = the procedural sprint pose." },
        new Slot { field = "fpsBlockInAnim", label = "Block in", optional = true, tip = "Into the guard (aim button), from the hold pose, held on its last frame. Empty = no guard animation." },
        new Slot { field = "fpsBlockOutAnim", label = "Block out", optional = true, tip = "Out of the guard, back to the hold pose." },
        new Slot { field = "fpsBlockRecoilAnim", label = "Block recoil", optional = true, tip = "A hit taken on the guard: starts and ends in the guard." },
    };
    const string SwingsTip = "Swing clips, played in turn, each from the hold pose back to it. None = the melee clip of the hands set.";

    // kinds of problems: the title groups them in the Mod Compiler report, the fix says what to do
    const string MISSING = "Melee clips not found", MISSING_FIX = "Pick the clip again in the weapon's Inspector (First-person animations): a clip of the project, or one of the game from the menu next to the field.";
    const string IN_MODEL = "Melee clips inside model files", IN_MODEL_FIX = "Extract, in the weapon's Inspector, makes a .anim copy of it: the game loads only .anim clips.";
    const string DUPLICATE = "Melee clips with the same name", DUPLICATE_FIX = "Rename all but one: the game finds clips by name.";
    const string GAME_NAME = "Melee clips named like clips of the game", GAME_NAME_FIX = "Rename yours to use it: with that name the game always plays its own clip.";
    const string NO_ITEM = "Melee clips that don't move the weapon", NO_ITEM_FIX = "Animate Item_1, the weapon in hand, in the tester: without it the weapon doesn't follow the hands.";
    const string STRAY = "Melee clips with curves on missing bones", STRAY_FIX = "Those curves do nothing in game. The weapon in hand is Item_1, under RIGROOT_BJ/CenterSpine2_BJ.";
    const string NOT_UNIQUE = "Melee clip names other mods may use", NOT_UNIQUE_FIX = "Rename, in the weapon's Inspector, starts their names with the name of the mod, for every weapon of the mod.";
    const string JUMPS = "Melee clips that don't join up", JUMPS_FIX = "Make each clip start and end on the hold pose, the last frame of the equip. Play all, in the tester, shows them in a row.";
    const string CLASH = "Melee clips named like other assets of the mod", CLASH_FIX = "Rename the clip or the other asset: the game loads clips by name.";
    const string HANDS = "Unknown FPS hands sets", HANDS_FIX = "Pick a hands set from the list in the weapon's Inspector.";

    /// <summary>Something wrong in a move set. Title and fix are the same for every problem of a kind.</summary>
    public class Problem
    {
        public readonly bool error;
        public readonly string title, fix, message;
        public readonly Object context;
        public string action;//the button that fixes it, null = none
        public Action<SerializedProperty> run;//the fix, given the move set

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
    static MeleeAnimationTools()
    {
        EditorApplication.projectChanged += Changed;
        EditorSceneManager.sceneOpened += (scene, mode) => CloseTesters();
        EditorSceneManager.newSceneCreated += (scene, setup, mode) => CloseTesters();
        EditorApplication.playModeStateChanged += state => { if (state == PlayModeStateChange.ExitingEditMode) CloseTesters(); };
    }
    static void Changed()
    {
        animPaths.Clear();
        modelClips.Clear();
        projectVersion++;
    }


    // ---------------- FINDING CLIPS ----------------

    static readonly Dictionary<string, List<string>> animPaths = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
    static readonly Dictionary<string, AnimationClip> modelClips = new Dictionary<string, AnimationClip>(StringComparer.OrdinalIgnoreCase);
    static readonly List<string> noPaths = new List<string>();

    /// <summary>The .anim clips of the project with that name, any case. None: a clip of the game, or a missing one.</summary>
    public static List<string> AnimPaths(string name)
    {
        if (string.IsNullOrEmpty(name))
            return noPaths;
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

    /// <summary>The .anim clip of the project with that name, when there's exactly one</summary>
    public static AnimationClip FindClip(string name)
    {
        List<string> paths = AnimPaths(name);
        return paths.Count == 1 ? AssetDatabase.LoadAssetAtPath<AnimationClip>(paths[0]) : null;
    }
    /// <summary>The clip of the project the game plays for that name: none for a name of the game, which plays its own</summary>
    static AnimationClip OwnClip(string name) { return IsGameClip(name) ? null : FindClip(name); }

    /// <summary>A clip inside a model file named that way: an FBX export not extracted yet</summary>
    static AnimationClip ClipInModel(string name)
    {
        if (modelClips.TryGetValue(name, out AnimationClip found))
            return found;
        foreach (string guid in AssetDatabase.FindAssets(name, new[] { "Assets" }))
        {
            string path = AssetDatabase.GUIDToAssetPath(guid);
            if (found || !(AssetImporter.GetAtPath(path) is ModelImporter) ||
                !string.Equals(Path.GetFileNameWithoutExtension(path), name, StringComparison.OrdinalIgnoreCase))
                continue;
            foreach (AnimationClip clip in ClipsInModel(path))
            {
                found = clip;
                break;
            }
        }
        modelClips[name] = found;
        return found;
    }
    static List<AnimationClip> ClipsInModel(string path)
    {
        var clips = new List<AnimationClip>();
        foreach (Object sub in AssetDatabase.LoadAllAssetRepresentationsAtPath(path))
            if (sub is AnimationClip clip && !clip.name.StartsWith("__preview__"))
                clips.Add(clip);
        return clips;
    }

    /// <summary>A .anim copy of a clip inside a model file, next to the model</summary>
    static AnimationClip Extract(AnimationClip source, string name)
    {
        string model = AssetDatabase.GetAssetPath(source);
        string path = AssetDatabase.GenerateUniqueAssetPath(Path.GetDirectoryName(model).Replace('\\', '/') + "/" + Clean(name) + ".anim");
        AnimationClip copy = Object.Instantiate(source);
        copy.name = Path.GetFileNameWithoutExtension(path);//the game finds it by this name
        copy.legacy = true;
        copy.wrapMode = WrapMode.ClampForever;
        AssetDatabase.CreateAsset(copy, path);
        AssetDatabase.SaveAssets();
        Changed();
        Debug.Log("Made " + path + " from the clip '" + source.name + "' of " + model + ".", copy);
        return copy;
    }

    /// <summary>The bones of the FPS hands, as clip paths</summary>
    static HashSet<string> rigPaths;
    static HashSet<string> RigPaths()
    {
        if (rigPaths == null)
        {
            rigPaths = new HashSet<string>();
            GameObject skeleton = Skeleton();
            Transform root = skeleton ? skeleton.transform.Find("ROOT") : null;
            if (root)
                foreach (Transform t in root.GetComponentsInChildren<Transform>(true))
                    if (t != root)
                        rigPaths.Add(AnimationUtility.CalculateTransformPath(t, root));
        }
        return rigPaths;
    }

    /// <summary>The FPS hands of the SDK, the rig the clips animate</summary>
    static GameObject Skeleton()
    {
        string path = AssetDatabase.GUIDToAssetPath(SkeletonGuid);
        GameObject prefab = string.IsNullOrEmpty(path) ? null : AssetDatabase.LoadAssetAtPath<GameObject>(path);
        if (!prefab)
            foreach (string guid in AssetDatabase.FindAssets(SkeletonName + " t:Prefab"))
            {
                prefab = AssetDatabase.LoadAssetAtPath<GameObject>(AssetDatabase.GUIDToAssetPath(guid));
                if (prefab && prefab.name == SkeletonName)
                    break;
                prefab = null;
            }
        if (!prefab)
            Debug.LogError("The FPS hands of the SDK (" + SkeletonName + ".prefab) are missing: import the SDK again.");
        return prefab;
    }


    // ---------------- ITEMS AND MOVE SETS ----------------

    /// <summary>The move set in use of a melee weapon or of a bayonet held as a knife, null for anything else</summary>
    public static MeleeMoveSet MovesOf(ItemObject item)
    {
        if (item is MeleeWeapon weapon)
            return weapon.moveSetData ? weapon.moveSetData.moveSet : weapon.moveSet;
        if (item is AttachmentBayonet bayonet && bayonet.holdable)
            return bayonet.knifeMoveSetData ? bayonet.knifeMoveSetData.moveSet : bayonet.knifeMoveSet;
        return null;
    }
    /// <summary>The clips of the tester: the move set, or for binoculars their equip clip only (the unequip is the equip backwards, as in game)</summary>
    static MeleeMoveSet TestedMovesOf(ItemObject item)
    {
        return item is Binoculars ? binocularMoves : MovesOf(item);
    }
    static readonly MeleeMoveSet binocularMoves = new MeleeMoveSet { fpsEquipAnim = Binoculars.fpsEquipAnim, fpsUnequipAnim = "", fpsSwingAnims = new string[0], fpsSprintAnim = "", fpsBlockInAnim = "", fpsBlockOutAnim = "", fpsBlockRecoilAnim = "" };
    /// <summary>Its fields: the shared move set and the inline one</summary>
    static void Fields(ItemObject item, out string shared, out string inline)
    {
        bool bayonet = item is AttachmentBayonet;
        shared = bayonet ? "knifeMoveSetData" : "moveSetData";
        inline = bayonet ? "knifeMoveSet" : "moveSet";
    }
    /// <summary>The serialized move set in use: in the shared asset when there's one, else in the item</summary>
    static SerializedProperty MovesProperty(SerializedObject itemObject, ItemObject item)
    {
        Fields(item, out string shared, out string inline);
        MeleeMoveSetData data = itemObject.FindProperty(shared).objectReferenceValue as MeleeMoveSetData;
        return data ? new SerializedObject(data).FindProperty("moveSet") : itemObject.FindProperty(inline);
    }

    /// <summary>The clip names of a move set, each once</summary>
    public static List<string> Names(MeleeMoveSet moves)
    {
        var names = new List<string>();
        if (moves == null)
            return names;
        AddName(names, moves.fpsEquipAnim);
        AddName(names, moves.fpsUnequipAnim);
        if (moves.fpsSwingAnims != null)
            foreach (string swing in moves.fpsSwingAnims)
                AddName(names, swing);
        AddName(names, moves.fpsSprintAnim);
        AddName(names, moves.fpsBlockInAnim);
        AddName(names, moves.fpsBlockOutAnim);
        AddName(names, moves.fpsBlockRecoilAnim);
        return names;
    }
    static List<string> Names(SerializedProperty moves)
    {
        var names = new List<string>();
        foreach (SerializedProperty field in NameFields(moves))
            AddName(names, field.stringValue);
        return names;
    }
    static List<SerializedProperty> NameFields(SerializedProperty moves)
    {
        var fields = new List<SerializedProperty>();
        foreach (Slot slot in Slots)
            fields.Add(moves.FindPropertyRelative(slot.field));
        SerializedProperty swings = moves.FindPropertyRelative("fpsSwingAnims");
        for (int i = 0; i < swings.arraySize; i++)
            fields.Add(swings.GetArrayElementAtIndex(i));
        return fields;
    }
    static void AddName(List<string> names, string name)
    {
        if (!string.IsNullOrEmpty(name) && !names.Contains(name))
            names.Add(name);
    }
    /// <summary>Every field of the move set naming that clip names the other one</summary>
    static void SetName(SerializedProperty moves, string name, string newName)
    {
        foreach (SerializedProperty field in NameFields(moves))
            if (string.Equals(field.stringValue, name, StringComparison.OrdinalIgnoreCase))
                field.stringValue = newName;
    }

    /// <summary>The prefab of the item: its path, "" when it has none</summary>
    static string PrefabPathOf(Object item)
    {
        GameObject go = item is Component component ? component.gameObject : item as GameObject;
        if (!go)
            return "";
        if (EditorUtility.IsPersistent(go))
            return AssetDatabase.GetAssetPath(go);
        PrefabStage stage = PrefabStageUtility.GetPrefabStage(go);
        if (stage != null)
            return stage.assetPath;
        return PrefabUtility.GetPrefabAssetPathOfNearestInstanceRoot(go) ?? "";
    }
    static string PrefabName(Object item)
    {
        string path = PrefabPathOf(item);
        return string.IsNullOrEmpty(path) ? item.name : Path.GetFileNameWithoutExtension(path);
    }
    /// <summary>The mod (AssetBundle) the prefab of the item goes in, "" when none</summary>
    public static string ModOf(Object item)
    {
        string path = PrefabPathOf(item);
        return string.IsNullOrEmpty(path) ? "" : AssetDatabase.GetImplicitAssetBundleName(path);
    }
    /// <summary>The start of the names of the clips made for the item: its mod and its prefab, names no other mod uses</summary>
    static string ClipPrefix(Object item)
    {
        string mod = Clean(ModOf(item)), prefab = Clean(PrefabName(item));
        if (prefab.Length == 0)
            prefab = "MyWeapon";
        return mod.Length == 0 ? prefab : mod + "_" + prefab;
    }
    /// <summary>A name made of letters, digits, - and _ only</summary>
    static string Clean(string text)
    {
        var clean = new StringBuilder();
        foreach (char c in text ?? "")
            if (char.IsLetterOrDigit(c) || c == '_' || c == '-')
                clean.Append(c);
            else if (c == '/' || c == '.')
                clean.Append('_');
        return clean.ToString();
    }
    /// <summary>The folder for the clips made for the item, next to its prefab</summary>
    static string FolderFor(Object item)
    {
        string path = PrefabPathOf(item);
        string parent = string.IsNullOrEmpty(path) ? "Assets" : Path.GetDirectoryName(path).Replace('\\', '/');
        return parent + "/" + PrefabName(item) + " Animations";
    }
    static void CreateFolder(string folder)
    {
        if (!AssetDatabase.IsValidFolder(folder))
            AssetDatabase.CreateFolder(Path.GetDirectoryName(folder).Replace('\\', '/'), Path.GetFileName(folder));
    }


    // ---------------- CHECKS ----------------

    static readonly Dictionary<int, string> checkKeys = new Dictionary<int, string>();
    static readonly Dictionary<int, List<Problem>> checkResults = new Dictionary<int, List<Problem>>();

    /// <summary>The checks of the item, run again when its clips, its mod or the project change</summary>
    public static List<Problem> ChecksOf(ItemObject item)
    {
        MeleeMoveSet moves = MovesOf(item);
        var key = new StringBuilder();
        key.Append(projectVersion).Append('|').Append(ModOf(item)).Append('|');
        if (moves != null)
        {
            key.Append(moves.fpsHandsSet).Append('|').Append(moves.fpsSwingAnims != null ? moves.fpsSwingAnims.Length : 0).Append('|');
            foreach (string name in Names(moves))
            {
                AnimationClip clip = FindClip(name);
                key.Append(name).Append(':').Append(clip ? EditorUtility.GetDirtyCount(clip) : -1).Append(';');//edits in the Animation window too
            }
        }
        int id = item.GetInstanceID();
        if (!checkKeys.TryGetValue(id, out string old) || old != key.ToString() || !checkResults.ContainsKey(id))
        {
            checkResults[id] = Check(moves, item, null);
            checkKeys[id] = key.ToString();
        }
        return checkResults[id];
    }

    /// <summary>
    /// What would go wrong in game with this move set: clips missing, inside models, doubled, named like clips of the game,
    /// not moving the weapon, with names another mod may use, not joining up. mod = its AssetBundle, null = the item's.
    /// </summary>
    public static List<Problem> Check(MeleeMoveSet moves, Object item, string mod)
    {
        var problems = new List<Problem>();
        if (moves == null)
            return problems;
        if (mod == null)
            mod = ModOf(item);

        if (string.IsNullOrEmpty(moves.fpsEquipAnim))
            problems.Add(new Problem(true, MISSING, MISSING_FIX, "No equip clip: the weapon needs one to come out.", item));
        if (moves.fpsSwingAnims != null)
            for (int i = 0; i < moves.fpsSwingAnims.Length; i++)
                if (string.IsNullOrEmpty(moves.fpsSwingAnims[i]))
                    problems.Add(new Problem(true, MISSING, MISSING_FIX, "Swing " + (i + 1) + " has no clip: pick one or remove it.", item));
        if (Array.IndexOf(HandsSets, moves.fpsHandsSet) < 0)
            problems.Add(new Problem(false, HANDS, HANDS_FIX, "'" + moves.fpsHandsSet + "' isn't a hands set of the game: it falls back to anims_rifle.", item));

        var clips = new List<AnimationClip>();//the clips of the project in use, each once
        foreach (string name in Names(moves))
        {
            List<string> paths = AnimPaths(name);
            if (IsGameClip(name))
            {
                if (paths.Count > 0)
                    problems.Add(new Problem(false, GAME_NAME, GAME_NAME_FIX, "'" + name + "' is a clip of your project named like one of the game: the game plays its own.", Load(paths[0])));
                continue;
            }
            if (paths.Count == 0)
            {
                AnimationClip inModel = ClipInModel(name);
                if (inModel)
                    problems.Add(new Problem(true, IN_MODEL, IN_MODEL_FIX, "'" + name + "' is inside the model file " + AssetDatabase.GetAssetPath(inModel) + ": the game loads only .anim clips.", inModel)
                    { action = "Extract", run = moves_ => SetName(moves_, name, Extract(inModel, name).name) });
                else
                    problems.Add(new Problem(true, MISSING, MISSING_FIX, "No clip named '" + name + "' in the project or in the game.", item));
                continue;
            }
            if (paths.Count > 1)
            {
                problems.Add(new Problem(true, DUPLICATE, DUPLICATE_FIX, paths.Count + " clips are named '" + name + "': " + string.Join(", ", paths) + ".", Load(paths[1])));
                continue;
            }
            AnimationClip clip = Load(paths[0]);
            if (clip && !clips.Contains(clip))
                clips.Add(clip);
        }

        foreach (AnimationClip clip in clips)
            CheckCurves(clip, problems);
        CheckModNames(clips, mod, item, problems);
        CheckJoins(moves, problems);
        return problems;
    }
    static AnimationClip Load(string path) { return AssetDatabase.LoadAssetAtPath<AnimationClip>(path); }

    /// <summary>Curves on Item_1 (the weapon in hand), and none on bones the hands don't have</summary>
    static void CheckCurves(AnimationClip clip, List<Problem> problems)
    {
        HashSet<string> rig = RigPaths();
        bool movesItem = false;
        var strays = new List<string>();
        void Look(string path)
        {
            if (path == ItemPath)
                movesItem = true;
            else if (path.Length > 0 && path != "RIGROOT_BJ" && !path.StartsWith(ItemPath + "/") && rig.Count > 0 && !rig.Contains(path) && !strays.Contains(path))
                strays.Add(path);//the root of the rig is the game's: the Mod Compiler takes its curves away
        }
        foreach (EditorCurveBinding binding in AnimationUtility.GetCurveBindings(clip))
            Look(binding.path);
        foreach (EditorCurveBinding binding in AnimationUtility.GetObjectReferenceCurveBindings(clip))
            Look(binding.path);
        if (!movesItem)
            problems.Add(new Problem(false, NO_ITEM, NO_ITEM_FIX, "'" + clip.name + "' has no curves on Item_1, the weapon in hand.", clip));
        if (strays.Count > 0)
            problems.Add(new Problem(false, STRAY, STRAY_FIX, "'" + clip.name + "' animates " + strays[0] + (strays.Count > 1 ? " and " + (strays.Count - 1) + " more" : "") + ", which the hands don't have.", clip));
    }

    /// <summary>The clips of a mod start with its name: another mod can't have them, and the game keeps one clip per name</summary>
    static void CheckModNames(List<AnimationClip> clips, string mod, Object item, List<Problem> problems)
    {
        string prefix = Clean(mod) + "_";
        if (prefix.Length == 1)
            return;//not in a mod yet
        var names = new List<string>();
        foreach (AnimationClip clip in clips)
            if (!clip.name.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                names.Add("'" + clip.name + "'");
        if (names.Count > 0)
            problems.Add(new Problem(false, NOT_UNIQUE, NOT_UNIQUE_FIX, string.Join(", ", names) + (names.Count > 1 ? " don't" : " doesn't") + " start with '" + prefix +
                "': another mod may have a clip with the same name, and the game keeps one clip per name.", item)
            { action = "Rename", run = moves => RenameForMod(moves, item, mod) });
    }

    /// <summary>Each clip starts and ends where the game hands over to it: the hold pose (the end of the equip), or the guard</summary>
    static void CheckJoins(MeleeMoveSet moves, List<Problem> problems)
    {
        AnimationClip equip = OwnClip(moves.fpsEquipAnim), unequip = OwnClip(moves.fpsUnequipAnim), sprint = OwnClip(moves.fpsSprintAnim);
        AnimationClip blockIn = OwnClip(moves.fpsBlockInAnim), blockOut = OwnClip(moves.fpsBlockOutAnim), recoil = OwnClip(moves.fpsBlockRecoilAnim);
        var swings = new List<AnimationClip>();
        if (moves.fpsSwingAnims != null)
            foreach (string name in moves.fpsSwingAnims)
            {
                AnimationClip swing = OwnClip(name);
                if (swing && !swings.Contains(swing))
                    swings.Add(swing);
            }
        if (!equip && !blockIn && !sprint)
            return;//nothing to compare: clips of the game can't be sampled here

        using (var rig = new SampleRig())
        {
            if (!rig.Ok)
                return;
            //{0} the clip before, {1} the clip checked
            void Join(AnimationClip before, bool beforeEnd, AnimationClip clip, bool clipEnd, string what)
            {
                if (!before || !clip)
                    return;
                string off = rig.Off(before, beforeEnd ? before.length : 0, clip, clipEnd ? clip.length : 0);
                if (off != null)
                    problems.Add(new Problem(false, JUMPS, JUMPS_FIX, string.Format(what, before.name, clip.name) + " (" + off + ").", clip));
            }
            foreach (AnimationClip swing in swings)
            {
                Join(equip, true, swing, false, "'{1}' doesn't start on the hold pose, where '{0}' ends");
                Join(equip, true, swing, true, "'{1}' doesn't end on the hold pose, where '{0}' ends");
            }
            Join(equip, true, unequip, false, "'{1}' doesn't start on the hold pose, where '{0}' ends");
            Join(equip, true, blockIn, false, "'{1}' doesn't start on the hold pose, where '{0}' ends");
            Join(blockIn, true, blockOut, false, "'{1}' doesn't start in the guard, where '{0}' ends");
            Join(equip, true, blockOut, true, "'{1}' doesn't end on the hold pose, where '{0}' ends");
            Join(blockIn, true, recoil, false, "'{1}' doesn't start in the guard, where '{0}' ends");
            Join(blockIn, true, recoil, true, "'{1}' doesn't end in the guard, where '{0}' ends");
            Join(sprint, true, sprint, false, "'{1}' doesn't loop: its last frame isn't its first");
        }
    }

    /// <summary>A hidden copy of the FPS hands, in a preview scene, to sample clips on. Poses are measured from RIGROOT_BJ,
    /// which the game moves itself.</summary>
    sealed class SampleRig : IDisposable
    {
        readonly Scene scene;
        readonly GameObject rig, root;
        readonly Transform rigRoot, item, right, left, eye;
        readonly Transform[] bones;
        readonly Vector3[] restPositions;
        readonly Quaternion[] restRotations;
        public bool Ok { get { return root; } }

        public SampleRig()
        {
            GameObject skeleton = Skeleton();
            if (!skeleton)
                return;
            scene = EditorSceneManager.NewPreviewScene();
            rig = Object.Instantiate(skeleton);
            SceneManager.MoveGameObjectToScene(rig, scene);
            Transform top = rig.transform.Find("ROOT");
            rigRoot = top ? top.Find("RIGROOT_BJ") : null;
            Transform spine = rigRoot ? rigRoot.Find("CenterSpine2_BJ") : null;
            if (!spine)
                return;
            item = new GameObject("Item_1").transform;
            item.SetParent(spine, false);
            right = Deep(top, "RightHand_BJ");
            left = Deep(top, "LeftHand_BJ");
            eye = top.Find("RIGROOT_BJ/Camera1stBone");
            bones = top.GetComponentsInChildren<Transform>(true);
            restPositions = new Vector3[bones.Length];
            restRotations = new Quaternion[bones.Length];
            for (int i = 0; i < bones.Length; i++)
            {
                restPositions[i] = bones[i].localPosition;
                restRotations[i] = bones[i].localRotation;
            }
            root = top.gameObject;
        }

        /// <summary>How far clip at time is from before at beforeTime ("6 cm off", "14° off"), null when they join up</summary>
        public string Off(AnimationClip before, float beforeTime, AnimationClip clip, float time)
        {
            for (int i = 0; i < bones.Length; i++)
            {
                bones[i].localPosition = restPositions[i];
                bones[i].localRotation = restRotations[i];
            }
            before.SampleAnimation(root, beforeTime);
            Vector3[] a = Points();
            Quaternion itemA = Turn(item), eyeA = Turn(eye);
            clip.SampleAnimation(root, time);//the bones it doesn't animate stay where the clip before left them, as in game
            Vector3[] b = Points();
            float cm = 0;
            for (int i = 0; i < a.Length; i++)
                cm = Mathf.Max(cm, 100 * Vector3.Distance(a[i], b[i]));
            float degrees = Mathf.Max(Quaternion.Angle(itemA, Turn(item)), Quaternion.Angle(eyeA, Turn(eye)));
            if (cm <= JumpCm && degrees <= JumpDegrees)
                return null;
            return cm / JumpCm >= degrees / JumpDegrees ? Mathf.RoundToInt(cm) + " cm off" : Mathf.RoundToInt(degrees) + "° off";
        }
        Vector3[] Points()
        {
            return new[] { Place(item), Place(right), Place(left), Place(eye) };
        }
        Vector3 Place(Transform t) { return t ? rigRoot.InverseTransformPoint(t.position) : Vector3.zero; }
        Quaternion Turn(Transform t) { return t ? Quaternion.Inverse(rigRoot.rotation) * t.rotation : Quaternion.identity; }

        public void Dispose()
        {
            if (rig)
                Object.DestroyImmediate(rig);
            if (scene.IsValid())
                EditorSceneManager.ClosePreviewScene(scene);
        }
    }
    static Transform Deep(Transform parent, string name)
    {
        foreach (Transform t in parent.GetComponentsInChildren<Transform>(true))
            if (t.name == name)
                return t;
        return null;
    }


    // ---------------- MAKING CLIPS ----------------

    /// <summary>
    /// Copies of the example clips for the item, named after its mod and its prefab, in a folder next to the prefab: the
    /// move set then uses them. Clips with those names already in the project are used as they are.
    /// </summary>
    static void CreateMyAnimations(SerializedProperty moves, ItemObject item)
    {
        if (EditorUtility.DisplayDialog("Create my animations",
            "Copies of the example clips, named " + ClipPrefix(item) + "_Equip and so on, go in " + FolderFor(item) + ", and '" + item.name +
            "' uses them. Then change them in the tester.\n\nThe clips set now are replaced.", "Create", "Cancel"))
            CopyExampleClips(moves, item);
    }
    static void CopyExampleClips(SerializedProperty moves, ItemObject item)
    {
        string prefix = ClipPrefix(item), folder = FolderFor(item);
        CreateFolder(folder);
        var made = new Dictionary<string, string>();//role, clip name
        foreach (string role in Roles)
        {
            string name = prefix + "_" + role;
            if (AnimPaths(name).Count == 0)
            {
                AnimationClip example = FindClip(Example + "_" + role);
                if (!example)
                {
                    Debug.LogWarning("The example clip " + Example + "_" + role + " is missing: import the SDK again.");
                    continue;
                }
                string path = folder + "/" + name + ".anim";
                if (!AssetDatabase.CopyAsset(AssetDatabase.GetAssetPath(example), path))
                    continue;
                AnimationClip copy = AssetDatabase.LoadAssetAtPath<AnimationClip>(path);
                if (copy && copy.name != name)
                {
                    copy.name = name;
                    EditorUtility.SetDirty(copy);
                    AssetDatabase.SaveAssetIfDirty(copy);
                }
            }
            made[role] = name;
        }
        Changed();

        void Set(string field, string role)
        {
            if (made.TryGetValue(role, out string name))
                moves.FindPropertyRelative(field).stringValue = name;
        }
        Set("fpsEquipAnim", "Equip");
        Set("fpsUnequipAnim", "Unequip");
        Set("fpsSprintAnim", "Sprint");
        Set("fpsBlockInAnim", "Block_In");
        Set("fpsBlockOutAnim", "Block_Out");
        Set("fpsBlockRecoilAnim", "Block_Recoil");
        var swings = new List<string>();
        foreach (string role in new[] { "Swing_L", "Swing_R" })
            if (made.TryGetValue(role, out string name))
                swings.Add(name);
        if (swings.Count > 0)
        {
            SerializedProperty array = moves.FindPropertyRelative("fpsSwingAnims");
            array.arraySize = swings.Count;
            for (int i = 0; i < swings.Count; i++)
                array.GetArrayElementAtIndex(i).stringValue = swings[i];
        }
        Object folderAsset = AssetDatabase.LoadAssetAtPath<Object>(folder);
        if (folderAsset)
            EditorGUIUtility.PingObject(folderAsset);
    }

    /// <summary>
    /// The clips of the move set renamed to start with the name of the mod (the example's own ones copied instead), and
    /// every move set of the mod naming them changed to match: its prefabs and the shared move sets.
    /// </summary>
    static void RenameForMod(SerializedProperty moves, Object item, string mod)
    {
        string prefix = Clean(mod) + "_";
        var renamed = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (string name in Names(moves))
        {
            AnimationClip clip = OwnClip(name);
            if (!clip || name.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                continue;
            string newName = name.StartsWith(Example + "_", StringComparison.OrdinalIgnoreCase) ? ClipPrefix(item) + name.Substring(Example.Length) : prefix + name;
            if (AnimPaths(newName).Count == 0)
            {
                string path = AssetDatabase.GetAssetPath(clip);
                if (path.Contains("/Examples/"))//the SDK's own clips stay as they are
                {
                    string folder = FolderFor(item);
                    CreateFolder(folder);
                    if (!AssetDatabase.CopyAsset(path, folder + "/" + newName + ".anim"))
                        continue;
                }
                else
                {
                    string error = AssetDatabase.RenameAsset(path, newName);
                    if (!string.IsNullOrEmpty(error))
                    {
                        Debug.LogWarning("Can't rename " + path + ": " + error, clip);
                        continue;
                    }
                }
                Changed();
            }
            renamed[name] = newName;
        }
        if (renamed.Count == 0)
            return;

        PrefabStage stage = PrefabStageUtility.GetCurrentPrefabStage();//the prefab open is saved from its stage
        foreach (string guid in AssetDatabase.FindAssets("t:MeleeMoveSetData"))
        {
            MeleeMoveSetData data = AssetDatabase.LoadAssetAtPath<MeleeMoveSetData>(AssetDatabase.GUIDToAssetPath(guid));
            if (data)
                SetNames(new SerializedObject(data), "moveSet", renamed);
        }
        foreach (string path in AssetDatabase.GetAssetPathsFromAssetBundle(mod))
        {
            GameObject prefab = path.EndsWith(".prefab", StringComparison.OrdinalIgnoreCase) && (stage == null || stage.assetPath != path) ? AssetDatabase.LoadAssetAtPath<GameObject>(path) : null;
            if (prefab)
                foreach (ItemObject other in prefab.GetComponentsInChildren<ItemObject>(true))
                    if (other is MeleeWeapon || other is AttachmentBayonet)
                    {
                        Fields(other, out _, out string inline);
                        SetNames(new SerializedObject(other), inline, renamed);
                    }
        }
        AssetDatabase.SaveAssets();
        moves.serializedObject.Update();//the item itself: a prefab open, or one in a scene
        foreach (KeyValuePair<string, string> pair in renamed)
            SetName(moves, pair.Key, pair.Value);
    }
    static void SetNames(SerializedObject owner, string field, Dictionary<string, string> renamed)
    {
        SerializedProperty moves = owner.FindProperty(field);
        if (moves == null)
            return;
        foreach (KeyValuePair<string, string> pair in renamed)
            SetName(moves, pair.Key, pair.Value);
        owner.ApplyModifiedPropertiesWithoutUndo();
    }

    /// <summary>The name to keep for a clip picked or dropped on a field: a clip inside a model file gets a .anim copy first</summary>
    static void SetClip(SerializedProperty field, AnimationClip clip)
    {
        string path = clip ? AssetDatabase.GetAssetPath(clip) : "";
        if (!clip || path.EndsWith(".anim", StringComparison.OrdinalIgnoreCase) || !(AssetImporter.GetAtPath(path) is ModelImporter))
        {
            field.stringValue = clip ? clip.name : "";
            return;
        }
        bool copy = EditorUtility.DisplayDialog("Clip inside a model", "The game loads only .anim clips. Make a .anim copy of '" + clip.name + "' next to the model, and use it?", "Make a copy", "Cancel");
        if (copy)
        {
            string model = Path.GetFileNameWithoutExtension(path);
            field.stringValue = Extract(clip, ClipsInModel(path).Count > 1 ? model + "_" + clip.name : model).name;
        }
        field.serializedObject.ApplyModifiedProperties();
        GUIUtility.ExitGUI();
    }


    // ---------------- PACKING ----------------

    /// <summary>
    /// Mod Compiler: the checks of the move set of a melee weapon or bayonet, and its .anim clips set up as the game plays
    /// them (legacy, nothing on the root of the rig) and put in the bundle of the mod. Returns the problems found.
    /// </summary>
    public static List<Problem> PackForMod(ItemObject item, string bundle)
    {
        MeleeMoveSet moves = MovesOf(item);
        if (moves == null)
            return new List<Problem>();
        List<Problem> problems = Check(moves, item, bundle);
        string[] modAssets = AssetDatabase.GetAssetPathsFromAssetBundle(bundle);
        foreach (string name in Names(moves))
        {
            List<string> paths = AnimPaths(name);
            if (IsGameClip(name) || paths.Count != 1)
                continue;
            AnimationClip clip = Load(paths[0]);
            if (!clip)
                continue;
            Prepare(clip, string.Equals(name, moves.fpsSprintAnim, StringComparison.OrdinalIgnoreCase) ? WrapMode.Loop : WrapMode.ClampForever);//a swing plays with its own wrap mode
            foreach (string other in modAssets)//the game loads it by name: an asset of the mod with that name could come instead
                if (other != paths[0] && string.Equals(Path.GetFileNameWithoutExtension(other), name, StringComparison.OrdinalIgnoreCase))
                    problems.Add(new Problem(true, CLASH, CLASH_FIX, "'" + name + "' is also the name of " + other + ", in the mod: the game may load that instead of the clip.", clip));
            AssetImporter importer = AssetImporter.GetAtPath(paths[0]);
            if (importer && importer.assetBundleName != bundle)
            {
                importer.assetBundleName = bundle;
                importer.SaveAndReimport();
            }
        }
        return problems;
    }

    /// <summary>A clip as the hands of the game play it: legacy, no curves on the root of the rig (the game moves that)</summary>
    static void Prepare(AnimationClip clip, WrapMode wrap)
    {
        bool dirty = false;
        if (!clip.legacy || clip.wrapMode != wrap)
        {
            clip.legacy = true;
            clip.wrapMode = wrap;
            dirty = true;
        }
        foreach (EditorCurveBinding binding in AnimationUtility.GetCurveBindings(clip))
            if (binding.path.Length == 0 || binding.path == "RIGROOT_BJ")
            {
                AnimationUtility.SetEditorCurve(clip, binding, null);
                dirty = true;
            }
        if (dirty)
        {
            EditorUtility.SetDirty(clip);
            AssetDatabase.SaveAssetIfDirty(clip);
        }
    }
    static void MakeLegacy(AnimationClip clip)
    {
        if (clip.legacy)
            return;
        clip.legacy = true;
        EditorUtility.SetDirty(clip);
        AssetDatabase.SaveAssetIfDirty(clip);
        Debug.Log("'" + clip.name + "' set to Legacy: the FPS hands play legacy clips.", clip);
    }


    // ---------------- INSPECTOR PANEL ----------------

    static bool timingOpen;

    /// <summary>
    /// The first-person animations of a melee weapon or of a bayonet held as a knife: shared move set, hands set, one field
    /// per clip (a clip of the project, dropped or picked, or one of the game from the menu), the checks and the buttons.
    /// The caller applies the changes of so.
    /// </summary>
    public static void DrawPanel(SerializedObject so, ItemObject item, string title)
    {
        Fields(item, out string sharedField, out string inlineField);
        EditorGUILayout.Space(8);
        EditorGUILayout.LabelField(title, EditorStyles.boldLabel);
        if (PrefabUtility.IsPartOfPrefabInstance(item) && PrefabStageUtility.GetPrefabStage(item.gameObject) == null)
            using (new EditorGUILayout.HorizontalScope())
            {
                EditorGUILayout.HelpBox("This is a copy of the prefab placed in a scene: changes made here stay in the scene, and the mod gets the prefab.", MessageType.Warning);
                if (GUILayout.Button("Open the prefab", GUILayout.Width(110), GUILayout.Height(38)))
                {
                    AssetDatabase.OpenAsset(AssetDatabase.LoadAssetAtPath<GameObject>(PrefabPathOf(item)));
                    GUIUtility.ExitGUI();
                }
            }
        SerializedProperty shared = so.FindProperty(sharedField);
        EditorGUILayout.PropertyField(shared, new GUIContent("Shared move set", "Optional: a Melee Move Set asset (Create > Weapons > Melee Move Set) that several weapons use. Empty = the clips below are this weapon's own."));
        MeleeMoveSetData data = shared.objectReferenceValue as MeleeMoveSetData;
        SerializedObject owner = data ? new SerializedObject(data) : so;
        SerializedProperty moves = owner.FindProperty(data ? "moveSet" : inlineField);
        if (data)
            EditorGUILayout.HelpBox("These are the fields of '" + data.name + "': every weapon using it changes with them.", MessageType.None);

        HandsSetField(moves.FindPropertyRelative("fpsHandsSet"));
        ClipField(EditorGUILayout.GetControlRect(), moves, Slots[0], item);
        ClipField(EditorGUILayout.GetControlRect(), moves, Slots[1], item);
        SwingFields(moves.FindPropertyRelative("fpsSwingAnims"), item);
        for (int i = 2; i < Slots.Length; i++)
            ClipField(EditorGUILayout.GetControlRect(), moves, Slots[i], item);
        EditorGUILayout.PropertyField(moves.FindPropertyRelative("swingSounds"), new GUIContent("Swing sounds", "Swing sounds of the game (er2sounds), one at random."), true);
        timingOpen = EditorGUILayout.Foldout(timingOpen, new GUIContent("Timing", "When the sprint or a swing hands over to the next clip."), true);
        if (timingOpen)
        {
            EditorGUI.indentLevel++;
            EditorGUILayout.PropertyField(moves.FindPropertyRelative("sprintEndEquipStart"), new GUIContent("Equip after sprint from", "Where the equip clip restarts when the sprint ends, as a fraction of its length."));
            EditorGUILayout.PropertyField(moves.FindPropertyRelative("swingInterruptFrames"), new GUIContent("Swing interrupt frames", "Frames before the end of a swing within which the next swing can already start."));
            EditorGUILayout.PropertyField(moves.FindPropertyRelative("swingSkipFrames"), new GUIContent("Swing skip frames", "Frames skipped at the start of a swing chained early."));
            EditorGUI.indentLevel--;
        }
        if (data)
            owner.ApplyModifiedProperties();

        EditorGUILayout.Space(4);
        DrawChecks(item);
        using (new EditorGUILayout.HorizontalScope())
        {
            if (GUILayout.Button(new GUIContent("Create my animations", "Copies of the example clips for this weapon, named after it and its mod, which it then uses. Change them in the tester.")))
            {
                moves.serializedObject.ApplyModifiedProperties();
                CreateMyAnimations(moves, item);
                moves.serializedObject.ApplyModifiedProperties();
                GUIUtility.ExitGUI();
            }
            MeleeAnimationTester tester = CurrentTester();
            bool testing = tester && tester.item == item;
            if (GUILayout.Button(new GUIContent(testing ? "Close tester" : "Test animations", "The FPS hands holding this weapon: the Game view shows what the player sees. Play the clips, or change them in the Animation window.")))
            {
                so.ApplyModifiedProperties();
                if (testing)
                    CloseTesters();
                else
                    Test(item);
                GUIUtility.ExitGUI();
            }
        }
        if (GUILayout.Button(new GUIContent("Open the Mod Compiler", "It checks the mod and packs this weapon in it, with its clips.")))
            EditorApplication.ExecuteMenuItem("ER2 TOOLS/MOD COMPILER");
    }

    static void HandsSetField(SerializedProperty field)
    {
        int index = Array.IndexOf(HandsSets, field.stringValue);
        var options = new List<GUIContent>();
        foreach (string set in HandsSets)
            options.Add(new GUIContent(set));
        if (index < 0)
        {
            index = options.Count;
            options.Add(new GUIContent(field.stringValue + " (not a set of the game)"));
        }
        EditorGUI.BeginChangeCheck();
        int picked = EditorGUILayout.Popup(new GUIContent("Hands set", "FPS hands set for sway and walk. anims_knife suits most melee weapons."), index, options.ToArray());
        if (EditorGUI.EndChangeCheck() && picked < HandsSets.Length)
            field.stringValue = HandsSets[picked];
    }

    static void SwingFields(SerializedProperty swings, ItemObject item)
    {
        EditorGUILayout.LabelField(new GUIContent("Swings", SwingsTip));
        EditorGUI.indentLevel++;
        for (int i = 0; i < swings.arraySize; i++)
        {
            Rect line = EditorGUILayout.GetControlRect();
            Rect remove = new Rect(line.xMax - 20, line.y, 20, line.height);
            line.xMax -= 22;
            ClipField(line, swings.GetArrayElementAtIndex(i), new GUIContent("Swing " + (i + 1), SwingsTip), false, item);
            if (GUI.Button(remove, new GUIContent("-", "Remove this swing"), EditorStyles.miniButton))
            {
                swings.DeleteArrayElementAtIndex(i);
                swings.serializedObject.ApplyModifiedProperties();
                GUIUtility.ExitGUI();
            }
        }
        Rect add = EditorGUI.IndentedRect(EditorGUILayout.GetControlRect());
        add.width = 100;
        if (GUI.Button(add, new GUIContent("Add a swing", "Swings play in turn, one per attack."), EditorStyles.miniButton))
        {
            swings.arraySize++;
            swings.GetArrayElementAtIndex(swings.arraySize - 1).stringValue = "";
        }
        EditorGUI.indentLevel--;
    }

    static void ClipField(Rect line, SerializedProperty moves, Slot slot, ItemObject item)
    {
        ClipField(line, moves.FindPropertyRelative(slot.field), new GUIContent(slot.label, slot.tip), slot.optional, item);
    }

    /// <summary>
    /// A clip of the move set. A clip of the project shows as a clip field: drop one on it or pick one. A name with no clip
    /// of its own in the project shows as text: a clip of the game, or in red a missing one. The menu on the right lists the
    /// clips of the game.
    /// </summary>
    static void ClipField(Rect line, SerializedProperty field, GUIContent label, bool optional, ItemObject item)
    {
        Rect box = EditorGUI.PrefixLabel(line, label);
        Rect menu = new Rect(box.xMax - 18, box.y, 18, box.height);
        box.xMax -= 20;
        int indent = EditorGUI.indentLevel;
        EditorGUI.indentLevel = 0;
        string name = field.stringValue;
        AnimationClip clip = FindClip(name);
        if (clip || string.IsNullOrEmpty(name))
        {
            EditorGUI.BeginChangeCheck();
            AnimationClip picked = (AnimationClip)EditorGUI.ObjectField(box, clip, typeof(AnimationClip), false);
            if (EditorGUI.EndChangeCheck())
                SetClip(field, picked);
        }
        else
        {
            bool game = IsGameClip(name) && AnimPaths(name).Count == 0;
            Rect tag = new Rect(box.xMax - 34, box.y, 34, box.height);
            if (game)
                box.xMax -= 36;
            Color color = GUI.color;
            if (!game)
                GUI.color = new Color(1, .55f, .55f);
            EditorGUI.BeginChangeCheck();
            string typed = EditorGUI.DelayedTextField(box, name);
            if (EditorGUI.EndChangeCheck())
                field.stringValue = typed.Trim();
            GUI.color = color;
            if (game)
                GUI.Label(tag, new GUIContent("game", "A clip of the game: it plays in game, not in the tester."), EditorStyles.miniLabel);
            Event e = Event.current;//a clip dropped on the text takes its place
            if ((e.type == EventType.DragUpdated || e.type == EventType.DragPerform) && box.Contains(e.mousePosition))
            {
                AnimationClip dropped = null;
                foreach (Object dragged in DragAndDrop.objectReferences)
                    if (dragged is AnimationClip draggedClip)
                    {
                        dropped = draggedClip;
                        break;
                    }
                if (dropped)
                {
                    DragAndDrop.visualMode = DragAndDropVisualMode.Copy;
                    if (e.type == EventType.DragPerform)
                    {
                        DragAndDrop.AcceptDrag();
                        SetClip(field, dropped);
                        GUI.changed = true;
                    }
                    e.Use();
                }
            }
        }
        if (EditorGUI.DropdownButton(menu, new GUIContent("", "Clips of the game"), FocusType.Passive))
            ClipMenu(field, optional).DropDown(menu);
        EditorGUI.indentLevel = indent;
    }

    static GenericMenu ClipMenu(SerializedProperty field, bool optional)
    {
        var menu = new GenericMenu();
        SerializedObject so = field.serializedObject;
        string path = field.propertyPath, current = field.stringValue;
        GenericMenu.MenuFunction2 set = value =>
        {
            so.Update();
            so.FindProperty(path).stringValue = (string)value;
            so.ApplyModifiedProperties();
        };
        if (optional)
            menu.AddItem(new GUIContent("None"), string.IsNullOrEmpty(current), set, "");
        AnimationClip clip = FindClip(current);
        if (clip)
            menu.AddItem(new GUIContent("Show in the Project"), false, () => EditorGUIUtility.PingObject(clip));
        if (optional || clip)
            menu.AddSeparator("");
        foreach (string game in GameClips)
        {
            string[] parts = game.Split('_');
            string group = parts.Length > 2 && Array.IndexOf(new[] { "Bayonet", "Katana", "Sword", "Gunto" }, parts[1]) >= 0 ? parts[1] : "Any weapon";
            menu.AddItem(new GUIContent("Clips of the game/" + group + "/" + game), string.Equals(game, current, StringComparison.OrdinalIgnoreCase), set, game);
        }
        return menu;
    }

    /// <summary>The checks of the item: what's wrong and its fix, or that it's ready</summary>
    static void DrawChecks(ItemObject item)
    {
        List<Problem> problems = ChecksOf(item);
        if (problems.Count == 0)
        {
            EditorGUILayout.HelpBox(Ready(item), MessageType.Info);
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
                        var so = new SerializedObject(item);
                        SerializedProperty moves = MovesProperty(so, item);
                        problem.run(moves);
                        moves.serializedObject.ApplyModifiedProperties();
                        Changed();
                        GUIUtility.ExitGUI();
                    }
                }
                else if (problem.context && problem.context != item && EditorUtility.IsPersistent(problem.context) && GUILayout.Button("Show", GUILayout.Width(64), GUILayout.Height(38)))
                    EditorGUIUtility.PingObject(problem.context);
            }
    }
    static string Ready(ItemObject item)
    {
        bool own = false;
        foreach (string name in Names(MovesOf(item)))
            if (OwnClip(name))
                own = true;
        if (!own)
            return "Ready. All clips are the game's: Create my animations makes your own.";
        string mod = ModOf(item);
        if (string.IsNullOrEmpty(mod))
            return "Ready. This weapon isn't in a mod yet: select its prefab in the Project window and pick an AssetBundle at the bottom of the Inspector. The Mod Compiler then packs its clips with it.";
        return "Ready. The Mod Compiler packs these clips in the mod '" + mod + "'.";
    }


    // ---------------- TESTER ----------------

    static MeleeAnimationTester current;
    static bool searched;

    /// <summary>The open tester, if any: one at a time</summary>
    public static MeleeAnimationTester CurrentTester()
    {
        if (!current && !searched)
        {
            searched = true;//after a script reload: once
            foreach (MeleeAnimationTester tester in Resources.FindObjectsOfTypeAll<MeleeAnimationTester>())
                if (tester && !EditorUtility.IsPersistent(tester))
                    current = tester;
        }
        return current;
    }

    /// <summary>
    /// Opens the tester: the FPS hands of the SDK holding a copy of the item, named Item_1 as in game, with the clips of
    /// its move set, and a camera at the eye for the Game view. Nothing of it is saved with the scene.
    /// </summary>
    public static void Test(ItemObject item)
    {
        CloseTesters();
        MeleeMoveSet moves = TestedMovesOf(item);
        GameObject skeleton = Skeleton();
        if (!item || moves == null || !skeleton)
            return;
        GameObject rig = Object.Instantiate(skeleton);
        rig.name = "Melee animation tester (" + item.name + ")";
        Transform root = rig.transform.Find("ROOT");
        Transform spine = root ? root.Find("RIGROOT_BJ/CenterSpine2_BJ") : null;
        Animation animation = root ? root.GetComponent<Animation>() : null;
        if (!spine || !animation)
        {
            Object.DestroyImmediate(rig);
            Debug.LogError("The FPS hands of the SDK (" + SkeletonName + ".prefab) are not as expected: import the SDK again.");
            return;
        }
        AnimationTesterTool.PlaceAtSceneCamera(rig.transform);//as the tester of guns
        SceneView view = SceneView.lastActiveSceneView;

        GameObject weapon = Object.Instantiate(item.gameObject, spine, false);
        weapon.name = "Item_1";
        weapon.transform.localPosition = Vector3.zero;
        weapon.transform.localRotation = Quaternion.identity;
        weapon.transform.localScale = Vector3.one;
        foreach (Transform part in weapon.GetComponentsInChildren<Transform>(true))//no scripts or physics on the copy
        {
            GameObjectUtility.RemoveMonoBehavioursWithMissingScript(part.gameObject);
            Component[] components = part.GetComponents<Component>();
            for (int i = components.Length - 1; i >= 0; i--)//the ones depending on others first
                if (components[i] is MonoBehaviour || components[i] is Joint || components[i] is Rigidbody || components[i] is Collider || components[i] is Animation || components[i] is Animator)
                    Object.DestroyImmediate(components[i]);
        }

        Transform eye = root.Find("RIGROOT_BJ/Camera1stBone/Camera1st");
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

        animation.playAutomatically = false;
        animation.clip = null;
        MeleeAnimationTester tester = root.gameObject.AddComponent<MeleeAnimationTester>();
        tester.item = item;
        ComponentUtility.MoveComponentUp(tester);//its Inspector above the long list of clips
        InternalEditorUtility.SetIsInspectorExpanded(animation, false);
        foreach (Transform t in rig.GetComponentsInChildren<Transform>(true))
        {
            t.gameObject.hideFlags |= HideFlags.DontSaveInEditor;
            foreach (Component component in t.GetComponents<Component>())
                if (component)
                    component.hideFlags |= HideFlags.DontSaveInEditor;
        }
        current = tester;
        Sync(tester, moves);
        AnimationClip equip = OwnClip(moves.fpsEquipAnim);
        if (equip)
            equip.SampleAnimation(root.gameObject, equip.length);//the hold pose
        Selection.activeGameObject = root.gameObject;
        if (view && eye)
            view.Frame(new Bounds(eye.position + eye.forward * .35f, Vector3.one * .8f), false);
    }

    public static void CloseTesters()
    {
        FpsClipPlayer.Stop();
        foreach (MeleeAnimationTester tester in Resources.FindObjectsOfTypeAll<MeleeAnimationTester>())
            if (tester && !EditorUtility.IsPersistent(tester))
                Object.DestroyImmediate(tester.transform.root.gameObject);
        current = null;
    }

    /// <summary>The clips of the move set on the Animation of the tester, under their own names (the Animation window edits them)</summary>
    static void Sync(MeleeAnimationTester tester, MeleeMoveSet moves)
    {
        Animation animation = tester.GetComponent<Animation>();
        if (!animation)
            return;
        foreach (string name in Names(moves))
        {
            AnimationClip clip = OwnClip(name);
            if (!clip)
                continue;
            MakeLegacy(clip);
            if (animation.GetClip(clip.name) != clip)
                animation.AddClip(clip, clip.name);
        }
    }

    static List<FpsClipPlayer.Step> UnequipSteps(MeleeMoveSet moves)
    {
        if (!string.IsNullOrEmpty(moves.fpsUnequipAnim))
            return FpsClipPlayer.Forward(OwnClip(moves.fpsUnequipAnim));
        return FpsClipPlayer.Backward(OwnClip(moves.fpsEquipAnim));//the equip backwards, as in game
    }
    /// <summary>The clips as a round in game: equip, swings, guard, sprint and back, unequip</summary>
    static List<FpsClipPlayer.Step> AllSteps(MeleeMoveSet moves)
    {
        AnimationClip equip = OwnClip(moves.fpsEquipAnim), sprint = OwnClip(moves.fpsSprintAnim);
        var list = FpsClipPlayer.Forward(equip);
        if (moves.fpsSwingAnims != null)
            foreach (string swing in moves.fpsSwingAnims)
                list.AddRange(FpsClipPlayer.Forward(OwnClip(swing)));
        list.AddRange(FpsClipPlayer.Forward(OwnClip(moves.fpsBlockInAnim)));
        list.AddRange(FpsClipPlayer.Forward(OwnClip(moves.fpsBlockRecoilAnim)));
        list.AddRange(FpsClipPlayer.Forward(OwnClip(moves.fpsBlockOutAnim)));
        if (sprint)
        {
            list.AddRange(FpsClipPlayer.Forward(sprint, 2));
            if (equip)
                list.Add(new FpsClipPlayer.Step { clip = equip, from = equip.length * moves.sprintEndEquipStart, to = equip.length });
        }
        list.AddRange(UnequipSteps(moves));
        return list;
    }

    /// <summary>The Inspector of the tester: the clips to play, the Animation window, the checks</summary>
    public static void DrawTester(MeleeAnimationTester tester)
    {
        ItemObject item = tester.item;
        MeleeMoveSet moves = TestedMovesOf(item);
        if (moves == null)
        {
            EditorGUILayout.HelpBox("The weapon tested is gone.", MessageType.Warning);
            if (GUILayout.Button("Close tester"))
            {
                CloseTesters();
                GUIUtility.ExitGUI();
            }
            return;
        }
        Sync(tester, moves);
        EditorGUILayout.HelpBox("The Game view shows '" + item.name + "' as the player sees it. To change a clip: Edit clips, pick it at the top left of the Animation window, press its record button, then move the bones under this object in the Hierarchy (Item_1 is the weapon). The weapon here is a copy: changes to it are not kept.", MessageType.Info);
        if (GUILayout.Button(new GUIContent("Play all", "The clips in a row, as in game: equip, swings, guard, sprint, unequip."), GUILayout.Height(26)))
            FpsClipPlayer.Play(tester.gameObject, AllSteps(moves));
        ClipRow(tester, "Equip", moves.fpsEquipAnim, FpsClipPlayer.Forward(OwnClip(moves.fpsEquipAnim)), "");
        ClipRow(tester, "Unequip", moves.fpsUnequipAnim, UnequipSteps(moves), "the equip backwards");
        if (moves.fpsSwingAnims != null)
            for (int i = 0; i < moves.fpsSwingAnims.Length; i++)
                ClipRow(tester, "Swing " + (i + 1), moves.fpsSwingAnims[i], FpsClipPlayer.Forward(OwnClip(moves.fpsSwingAnims[i])), "");
        ClipRow(tester, "Sprint", moves.fpsSprintAnim, FpsClipPlayer.Forward(OwnClip(moves.fpsSprintAnim), 3), "the procedural sprint pose");
        ClipRow(tester, "Block in", moves.fpsBlockInAnim, FpsClipPlayer.Forward(OwnClip(moves.fpsBlockInAnim)), "none");
        ClipRow(tester, "Block recoil", moves.fpsBlockRecoilAnim, FpsClipPlayer.Forward(OwnClip(moves.fpsBlockRecoilAnim)), "none");
        ClipRow(tester, "Block out", moves.fpsBlockOutAnim, FpsClipPlayer.Forward(OwnClip(moves.fpsBlockOutAnim)), "none");
        EditorGUILayout.Space(4);
        using (new EditorGUILayout.HorizontalScope())
        {
            if (GUILayout.Button(new GUIContent("Edit clips", "Opens the Animation window on these hands: pick a clip at its top left.")))
            {
                Selection.activeGameObject = tester.gameObject;
                EditorApplication.ExecuteMenuItem("Window/Animation/Animation");
            }
            if (GUILayout.Button(new GUIContent("Select the weapon", "Back to the weapon, to change its clips or close the tester.")))
                Selection.activeObject = item;
            if (GUILayout.Button("Close tester"))
            {
                CloseTesters();
                GUIUtility.ExitGUI();
            }
        }
        EditorGUILayout.Space(4);
        DrawChecks(item);
    }
    static void ClipRow(MeleeAnimationTester tester, string label, string name, List<FpsClipPlayer.Step> play, string empty)
    {
        using (new EditorGUILayout.HorizontalScope())
        {
            EditorGUILayout.LabelField(label, GUILayout.Width(90));
            string text = string.IsNullOrEmpty(name) ? (empty.Length > 0 ? "Empty: " + empty : "Empty") :
                IsGameClip(name) ? name + " (game clip: it plays in game only)" : OwnClip(name) ? name : name + " (not found)";
            EditorGUILayout.LabelField(new GUIContent(text, text), EditorStyles.miniLabel);
            using (new EditorGUI.DisabledScope(play.Count == 0))
                if (GUILayout.Button("Play", GUILayout.Width(50)))
                    FpsClipPlayer.Play(tester.gameObject, play);
        }
    }
}

[CustomEditor(typeof(MeleeAnimationTester))]
public class MeleeAnimationTesterEditor : Editor
{
    public override void OnInspectorGUI()
    {
        MeleeAnimationTools.DrawTester((MeleeAnimationTester)target);
    }
}
