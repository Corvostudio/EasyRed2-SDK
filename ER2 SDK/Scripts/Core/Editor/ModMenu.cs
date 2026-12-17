#if UNITY_EDITOR && UNITY_STANDALONE
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text.RegularExpressions;
using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering;
using static TextureDetails;
using Object = UnityEngine.Object;
using Severity = ModContentReport.Severity;

//NOTE: chunk based compression seems to make bigger asset bundles, not smaller ones

/// <summary>
/// ER2 TOOLS > MOD COMPILER. A mod is an AssetBundle name: the window edits its Workshop page (index.xml and cover.jpg in
/// Documents/ER2 Mods/Export/[mod]), checks what the mod contains, then builds it and uploads it to the Workshop
/// (the upload runs in play mode, see SteamworkUpload).
/// </summary>
public class ModMenu : EditorWindow
{
    public const string MODDING_GUIDE_URL = "https://wiki.easyred2.com/category.php?path=modding-sdk";
    public const string YT_PLAYLIST = "https://www.youtube.com/watch?v=PLHL02d4bBI&list=PLLo17ahM0Ask7n7g9uppPRPhhrRDB2UBP";
    const string WORKSHOP_AGREEMENT_URL = "https://steamcommunity.com/workshop/workshoplegalagreement/";
    const string WORKSHOP_ITEM_URL = "https://steamcommunity.com/sharedfiles/filedetails/?id=";
    const string NO_AUTHOR = "Unknown";//the author of index.xml until the first upload sets the Steam name

    //graphics APIs the mods are built for
    static readonly GraphicsDeviceType[] SUPPORTED_GRAPHIC_API_WIN = { GraphicsDeviceType.Direct3D11, GraphicsDeviceType.Vulkan, GraphicsDeviceType.Direct3D12 };
    static readonly GraphicsDeviceType[] SUPPORTED_GRAPHIC_API_LIN = { GraphicsDeviceType.Vulkan, GraphicsDeviceType.OpenGLCore };
    static readonly GraphicsDeviceType[] SUPPORTED_GRAPHIC_API_MAC = { GraphicsDeviceType.Metal };

    //visibility on the Workshop: an update can leave the one the item has on Steam (SteamworkUpload sets none then)
    const int KEEP_VISIBILITY = -1;
    static readonly GUIContent[] NEW_ITEM_VISIBILITY = { new GUIContent("Public"), new GUIContent("Friends only"), new GUIContent("Unlisted"), new GUIContent("Private") };
    static readonly int[] NEW_ITEM_VISIBILITY_VALUES = { (int)ModVisibility.Public, (int)ModVisibility.FriendsOnly, (int)ModVisibility.Unlisted, (int)ModVisibility.Private };
    static readonly GUIContent[] UPDATE_VISIBILITY = new[] { new GUIContent("Keep as it is on Steam") }.Concat(NEW_ITEM_VISIBILITY).ToArray();
    static readonly int[] UPDATE_VISIBILITY_VALUES = new[] { KEEP_VISIBILITY }.Concat(NEW_ITEM_VISIBILITY_VALUES).ToArray();

    const float COVER_SIZE = 112;
    const int MAX_ROWS = 100;
    const int LARGEST_SHOWN = 50;
    static readonly string[,] SEVERITY_NAMES = { { "error", "errors" }, { "warning", "warnings" }, { "tip", "tips" } };

    enum ItemSort { Name, Type, Size, Triangles }

    //kept across script reloads and editor restarts
    [SerializeField] string selectedMod;
    [SerializeField] string changelog = "";
    [SerializeField] int visibility = (int)ModVisibility.Unlisted;
    [SerializeField] bool showReport;
    [SerializeField] int reportTab;
    [SerializeField] ItemSort itemSort = ItemSort.Size;

    string[] mods = new string[0];
    XmlParsingResult xmlData;//index.xml of the selected mod
    string xmlError;//why it can't be read
    bool xmlDirty;//edited here since it was read or written
    Texture2D cover;//cover.jpg of the mod, null if it has none yet
    Texture2D defaultCover;//the one the first build gives it
    bool editingWorkshopId;
    bool busy;//a check or a build is about to run
    string sdkVersion;
    ModContentReport report;
    ModContentReport.LastBuild lastBuild;
    ModContentReport.Item[] sortedItems;
    GUIContent[] reportTabs;
    int[] problemCounts;
    Vector2 mainScroll, reportScroll;
    Rect hover, hoverDrawn;//the clickable row under the mouse, now and in the last repaint

    //what the last scan found, for the report
    static readonly List<ModContentReport.Issue> scanIssues = new List<ModContentReport.Issue>();


    [MenuItem("ER2 TOOLS/Documentation/Tutorial playlist")]
    static void DocumentationTutorialPlaylist()
    {
        Application.OpenURL(YT_PLAYLIST);
    }

    [MenuItem("ER2 TOOLS/Documentation/Guides")]
    static void DocumentationStringTables()
    {
        Application.OpenURL(MODDING_GUIDE_URL);
    }

    [MenuItem("ER2 TOOLS/MOD COMPILER")]
    static void Init()
    {
        GetWindow<ModMenu>().Show();
        EnableFogStripping();
    }

    static void EnableFogStripping()
    {
        //fog settings
        RenderSettings.fog = true;
        RenderSettings.fogMode = FogMode.Linear;
        RenderSettings.fogStartDistance = 1;
        RenderSettings.fogEndDistance = 5000;
        KeepFogVariants();
    }

    /// <summary>The fog variants of the shaders go in the mod, whatever fog the open scene has</summary>
    static void KeepFogVariants()
    {
        SerializedObject serializedObject = new SerializedObject(GraphicsSettings.GetGraphicsSettings());
        serializedObject.FindProperty("m_FogStripping").intValue = 1;
        serializedObject.FindProperty("m_FogKeepLinear").boolValue = true;
        serializedObject.FindProperty("m_FogKeepExp").boolValue = true;
        serializedObject.FindProperty("m_FogKeepExp2").boolValue = true;
        serializedObject.ApplyModifiedPropertiesWithoutUndo();
    }


    // ---------------- WINDOW ----------------

    void OnEnable()
    {
        titleContent = new GUIContent("Mod Compiler");
        minSize = new Vector2(400, 420);
        wantsMouseMove = true;
        int version = ModMenuUpdater.VERSION;
        sdkVersion = version > 0 ? (version / 100f).ToString("0.00", CultureInfo.InvariantCulture) : null;
        EditorApplication.playModeStateChanged += OnPlayModeChanged;
        RefreshMods();
        LoadMod();
    }

    void OnDisable()
    {
        EditorApplication.playModeStateChanged -= OnPlayModeChanged;
        SaveXml();
        DestroyCover();
    }

    void OnLostFocus()
    {
        SaveXml();
    }

    void OnFocus()
    {
        RefreshMods();
        if (Array.IndexOf(mods, selectedMod) < 0)
            LoadMod();
        //read again what the Workshop upload (or anything else) wrote in index.xml, unless there are edits to save
        else if (!xmlDirty && !EditorApplication.isPlaying)
            ReadXml();
        lastBuild = ReadLastBuild();
    }

    void OnProjectChange()
    {
        RefreshMods();
        if (Array.IndexOf(mods, selectedMod) < 0)
            LoadMod();
        Repaint();
    }

    void OnPlayModeChanged(PlayModeStateChange change)
    {
        if (change == PlayModeStateChange.ExitingEditMode)
            SaveXml();
        else if (change == PlayModeStateChange.EnteredEditMode)
        {
            //the Workshop upload wrote the author and the Workshop ID: an update keeps the visibility the item has, by default
            bool wasNew = xmlData != null && xmlData.workshopFileId == 0;
            ReadXml();
            if (wasNew && xmlData != null && xmlData.workshopFileId != 0)
                visibility = KEEP_VISIBILITY;
            lastBuild = ReadLastBuild();
            Repaint();
        }
    }

    void RefreshMods()
    {
        mods = AssetDatabase.GetAllAssetBundleNames();
    }

    /// <summary>Switches to another mod; what was edited in the previous one is saved</summary>
    void SelectMod(string mod)
    {
        if (mod == selectedMod)
            return;
        SaveXml();
        selectedMod = mod;
        ResetModState();
        LoadMod();
        visibility = DefaultVisibility();
    }

    /// <summary>Reads the files of the selected mod (the first one if it's gone)</summary>
    void LoadMod()
    {
        SaveXml();
        bool changed = Array.IndexOf(mods, selectedMod) < 0;
        if (changed)
        {
            selectedMod = mods.Length > 0 ? mods[0] : null;
            ResetModState();
        }
        ReadXml();
        LoadCover();
        lastBuild = ReadLastBuild();
        if (changed)
            visibility = DefaultVisibility();
    }

    void ResetModState()
    {
        report = null;
        showReport = false;
        editingWorkshopId = false;
        changelog = "";
    }

    /// <summary>A new item starts unlisted; an update keeps the visibility the item has on Steam</summary>
    int DefaultVisibility()
    {
        return xmlData != null && xmlData.workshopFileId != 0 ? KEEP_VISIBILITY : (int)ModVisibility.Unlisted;
    }

    ModContentReport.LastBuild ReadLastBuild()
    {
        return string.IsNullOrEmpty(selectedMod) ? null : ModContentReport.ReadLastBuild(selectedMod);
    }

    void ReadXml()
    {
        xmlData = null;
        xmlError = null;
        xmlDirty = false;
        if (string.IsNullOrEmpty(selectedMod))
            return;
        try
        {
            //a new mod gets its files when it's edited or built, not when it's only looked at
            xmlData = ModUtils.HasXML(selectedMod)
                ? ModUtils.ParseXmlString(ModUtils.GetXMLContentsFromFile(ModUtils.GetExportedModPath(selectedMod), ModUtils.XML_FILE_NAME))
                : new XmlParsingResult { modName = selectedMod };
            //the mod folder is named after the bundle, and so is the bundle in index.xml
            xmlData.bundleName = selectedMod;
        }
        catch (Exception e)
        {
            xmlData = null;
            xmlError = e.Message;
        }
    }

    void WriteXml()
    {
        WriteXml(xmlData);
        xmlDirty = false;
    }

    static void WriteXml(XmlParsingResult data)
    {
        ModUtils.SaveXmlToFile(ModUtils.CreateXmlString(data), ModUtils.GetExportedModPath(data.bundleName), ModUtils.XML_FILE_NAME);
    }

    /// <summary>Writes what was edited here to index.xml. Never in play mode, where the Workshop upload writes it</summary>
    void SaveXml()
    {
        if (xmlData == null || !xmlDirty || EditorApplication.isPlaying)
            return;
        try
        {
            WriteXml();
        }
        catch (Exception e)
        {
            Debug.LogError("Cannot save index.xml of the mod '" + xmlData.bundleName + "': " + e.Message);
        }
    }

    /// <summary>The cover of the mod, or the default one the first build gives it</summary>
    void LoadCover()
    {
        DestroyCover();
        if (xmlData == null)
            return;
        string path = ModUtils.GetCoverPhotoPath(xmlData.bundleName);
        if (!File.Exists(path))
            return;
        try
        {
            cover = ModUtils.LoadTextureFromFile(path);
            cover.hideFlags = HideFlags.HideAndDontSave;
        }
        catch (Exception e)
        {
            Debug.LogWarning("Cannot read the cover of the mod '" + xmlData.bundleName + "': " + e.Message);
        }
    }

    /// <summary>The Workshop needs a cover: a mod without one gets the default</summary>
    static void EnsureCover(string bundleName)
    {
        if (File.Exists(ModUtils.GetCoverPhotoPath(bundleName)))
            return;
        try
        {
            DestroyImmediate(ModUtils.GetCoverPhotoImage(bundleName));
        }
        catch (Exception e)
        {
            Debug.LogWarning("Cannot give the mod '" + bundleName + "' the default cover: " + e.Message);
        }
    }

    void DestroyCover()
    {
        if (cover != null)
            DestroyImmediate(cover);
        cover = null;
    }

    void ChooseCover()
    {
        string path = EditorUtility.OpenFilePanel("Choose the cover of the mod", "", "png,jpg,jpeg");
        if (!string.IsNullOrEmpty(path))
        {
            var image = new Texture2D(2, 2);
            try
            {
                if (image.LoadImage(File.ReadAllBytes(path)))
                {
                    ModUtils.SaveTextureToJPG(image, ModUtils.GetExportedModPath(xmlData.bundleName), "cover", ModUtils.COVER_RESOLUTION, ModUtils.COVER_RESOLUTION);
                    LoadCover();
                }
                else
                    ShowNotification(new GUIContent("Choose a PNG or JPG image"));
            }
            catch (Exception e)
            {
                Debug.LogError("Cannot use '" + path + "' as cover: " + e.Message);
            }
            finally
            {
                DestroyImmediate(image);
            }
        }
        //the dialog was modal: this GUI pass is over
        GUIUtility.ExitGUI();
    }

    /// <summary>Runs a check or a build after this GUI pass (they show dialogs and progress bars), once at a time</summary>
    void RunLater(Action action)
    {
        if (busy)
            return;
        busy = true;
        EditorApplication.delayCall += () =>
        {
            try
            {
                if (this != null)
                    action();
            }
            finally
            {
                busy = false;
                if (this != null)
                    Repaint();
            }
        };
    }


    // ---------------- GUI ----------------

    static class Styles
    {
        public static readonly GUIStyle textArea = new GUIStyle(EditorStyles.textArea) { wordWrap = true };
        public static readonly GUIStyle note = new GUIStyle(EditorStyles.miniLabel) { wordWrap = true };
        public static readonly GUIStyle fix = new GUIStyle(EditorStyles.label) { wordWrap = true, richText = true, padding = new RectOffset(18, 4, 0, 4) };
        public static readonly GUIStyle row = new GUIStyle(EditorStyles.label) { wordWrap = true, padding = new RectOffset(18, 4, 2, 2), margin = new RectOffset(0, 0, 0, 0) };
        public static readonly GUIStyle cell = new GUIStyle(EditorStyles.label) { padding = new RectOffset(2, 2, 2, 2), margin = new RectOffset(0, 0, 0, 0) };
        public static readonly GUIStyle cellRight = new GUIStyle(cell) { alignment = TextAnchor.MiddleRight };
        public static readonly GUIStyle cellMini = new GUIStyle(EditorStyles.miniLabel) { padding = new RectOffset(2, 2, 3, 2), margin = new RectOffset(0, 0, 0, 0) };
        public static readonly GUIStyle header = new GUIStyle(EditorStyles.miniLabel) { padding = new RectOffset(2, 2, 2, 2) };
        public static readonly GUIStyle headerActive = new GUIStyle(EditorStyles.miniBoldLabel) { padding = new RectOffset(2, 2, 2, 2) };
        public static readonly GUIStyle headerRight = new GUIStyle(header) { alignment = TextAnchor.MiddleRight };
        public static readonly GUIStyle headerActiveRight = new GUIStyle(headerActive) { alignment = TextAnchor.MiddleRight };
        public static readonly GUIStyle saving = new GUIStyle(EditorStyles.miniLabel) { alignment = TextAnchor.MiddleRight };
        public static readonly GUIStyle foldout = new GUIStyle(EditorStyles.foldout) { fontStyle = FontStyle.Bold };
        public static readonly GUIStyle section = new GUIStyle(EditorStyles.boldLabel) { fontSize = 12 };
        public static readonly GUIStyle total = new GUIStyle(EditorStyles.boldLabel) { fontSize = 18 };
        public static readonly GUIStyle bigButton = new GUIStyle(GUI.skin.button) { fontSize = 13, fontStyle = FontStyle.Bold, fixedHeight = 32 };
        public static readonly GUIContent[] severityIcons =
        {
            EditorGUIUtility.IconContent("console.erroricon.sml"),
            EditorGUIUtility.IconContent("console.warnicon.sml"),
            EditorGUIUtility.IconContent("console.infoicon.sml")
        };
        public static readonly GUIContent refresh = new GUIContent(EditorGUIUtility.IconContent("Refresh").image, "Read the mods and their files again");
        //textures, meshes, sounds, animations, other
        public static readonly Color[] kindColors =
        {
            new Color(0.30f, 0.56f, 0.86f), new Color(0.36f, 0.70f, 0.40f), new Color(0.95f, 0.60f, 0.20f), new Color(0.70f, 0.46f, 0.82f), new Color(0.58f, 0.58f, 0.58f)
        };
        public static readonly Color line = EditorGUIUtility.isProSkin ? new Color(1, 1, 1, 0.12f) : new Color(0, 0, 0, 0.15f);
        public static readonly Color stripe = EditorGUIUtility.isProSkin ? new Color(1, 1, 1, 0.03f) : new Color(0, 0, 0, 0.04f);
        public static readonly Color hover = EditorGUIUtility.isProSkin ? new Color(1, 1, 1, 0.07f) : new Color(0, 0, 0, 0.07f);
        public static readonly Color barBackground = EditorGUIUtility.isProSkin ? new Color(1, 1, 1, 0.08f) : new Color(0, 0, 0, 0.1f);
    }

    void OnGUI()
    {
        EventType eventType = Event.current.type;
        if (eventType != EventType.Layout)
            hover = default;

        if (showReport && report != null)
            DrawReport();
        else
            DrawMain();

        //the highlight of the row under the mouse: a repaint when it moves to another row, not at every mouse move
        if (eventType == EventType.MouseMove && hover != hoverDrawn)
            Repaint();
        else if (eventType == EventType.Repaint)
            hoverDrawn = hover;
    }

    void DrawMain()
    {
        if (mods.Length == 0)
            DrawNoMods();
        else
        {
            bool playing = EditorApplication.isPlayingOrWillChangePlaymode;
            using (new EditorGUI.DisabledScope(playing || busy))
                DrawToolbar();
            if (playing)
                EditorGUILayout.HelpBox("Play mode: the Workshop upload runs in the Game view. Stop it to edit the mod again.", MessageType.Info);

            mainScroll = EditorGUILayout.BeginScrollView(mainScroll);
            if (xmlData == null)
                DrawXmlError();
            else
                using (new EditorGUI.DisabledScope(playing || busy))
                {
                    DrawPage();
                    DrawContents();
                    DrawUpload();
                }
            EditorGUILayout.EndScrollView();
        }
        DrawFooter();
    }

    void DrawToolbar()
    {
        using (new EditorGUILayout.HorizontalScope(EditorStyles.toolbar))
        {
            GUILayout.Label("Mod", EditorStyles.miniLabel, GUILayout.Width(28));
            int index = Array.IndexOf(mods, selectedMod);
            int picked = EditorGUILayout.Popup(index, mods, EditorStyles.toolbarPopup, GUILayout.MinWidth(140), GUILayout.MaxWidth(320));
            if (picked != index && picked >= 0)
                SelectMod(mods[picked]);
            GUILayout.FlexibleSpace();
            if (GUILayout.Button(Styles.refresh, EditorStyles.toolbarButton, GUILayout.Width(28)))
            {
                RefreshMods();
                LoadMod();
            }
        }
    }

    void DrawNoMods()
    {
        GUILayout.Space(8);
        EditorGUILayout.HelpBox("No mods yet.\n\nA mod is an AssetBundle: select the prefabs (or other assets) of your mod in the Project window and, at the bottom of the Inspector, set AssetBundle to a new name. The mod then shows up here.", MessageType.Info);
        if (GUILayout.Button("Look again"))
        {
            RefreshMods();
            LoadMod();
        }
        GUILayout.FlexibleSpace();
    }

    void DrawXmlError()
    {
        GUILayout.Space(8);
        EditorGUILayout.HelpBox("The index.xml of '" + selectedMod + "' can't be read: " + xmlError + "\n\nFix it, or delete it to start over (it keeps the Workshop ID of the mod: note it down first).", MessageType.Error);
        using (new EditorGUILayout.HorizontalScope())
        {
            if (GUILayout.Button("Open the mod folder"))
                RevealModFolder();
            if (GUILayout.Button("Read it again"))
                LoadMod();
        }
    }

    void DrawPage()
    {
        GUILayout.Space(8);
        EditorGUI.BeginChangeCheck();
        using (new EditorGUILayout.HorizontalScope())
        {
            if (cover == null && defaultCover == null)
                defaultCover = Resources.Load<Texture2D>("cover");
            Texture shown = cover != null ? cover : defaultCover;
            GUIContent coverButton = shown != null
                ? new GUIContent(shown, "The image of the mod on the Workshop. Click to change it (a PNG or JPG, square is best)")
                : new GUIContent("Choose\na cover", "The image of the mod on the Workshop (a PNG or JPG, square is best)");
            if (GUILayout.Button(coverButton, GUILayout.Width(COVER_SIZE), GUILayout.Height(COVER_SIZE)))
                ChooseCover();

            using (new EditorGUILayout.VerticalScope())
            {
                float labelWidth = EditorGUIUtility.labelWidth;
                EditorGUIUtility.labelWidth = 74;
                xmlData.modName = EditorGUILayout.TextField(new GUIContent("Title", "The name of the mod on the Workshop"), xmlData.modName);
                bool noAuthor = string.IsNullOrEmpty(xmlData.userName) || xmlData.userName == NO_AUTHOR;
                EditorGUILayout.LabelField(new GUIContent("Author"), new GUIContent(noAuthor ? "your Steam name, from the first upload" : xmlData.userName), noAuthor ? EditorStyles.miniLabel : EditorStyles.label);
                DrawWorkshopId();
                EditorGUIUtility.labelWidth = labelWidth;
            }
        }
        GUILayout.Label("Description", EditorStyles.miniBoldLabel);
        xmlData.modDescription = EditorGUILayout.TextArea(xmlData.modDescription, Styles.textArea, GUILayout.MinHeight(64));
        if (EditorGUI.EndChangeCheck())
            xmlDirty = true;
    }

    void DrawWorkshopId()
    {
        using (new EditorGUILayout.HorizontalScope())
        {
            EditorGUILayout.PrefixLabel(new GUIContent("Workshop", "The Workshop item this mod updates"));
            if (editingWorkshopId)
            {
                EditorGUI.BeginChangeCheck();
                string typed = EditorGUILayout.DelayedTextField(xmlData.workshopFileId == 0 ? "" : xmlData.workshopFileId.ToString());
                if (EditorGUI.EndChangeCheck())
                {
                    if (TryParseWorkshopId(typed, out ulong id))
                    {
                        SetWorkshopId(id);
                        editingWorkshopId = false;
                    }
                    else
                        ShowNotification(new GUIContent("Not a Workshop ID or link"));
                }
                if (GUILayout.Button("Cancel", EditorStyles.miniButton, GUILayout.Width(50)))
                    editingWorkshopId = false;
            }
            else
            {
                if (xmlData.workshopFileId == 0)
                    GUILayout.Label("new item, not uploaded yet", EditorStyles.miniLabel);
                else if (Link(xmlData.workshopFileId.ToString(), "Open the Workshop page of the mod"))
                    Application.OpenURL(WORKSHOP_ITEM_URL + xmlData.workshopFileId);
                GUILayout.FlexibleSpace();
                if (GUILayout.Button(new GUIContent("Edit", "Set the Workshop item this mod updates"), EditorStyles.miniButton, GUILayout.Width(50)))
                    editingWorkshopId = true;
            }
        }
        if (editingWorkshopId)
            GUILayout.Label("Paste the ID or the link of the mod's Workshop page and press Enter. Empty: the next upload makes a new item.", Styles.note);
    }

    static bool TryParseWorkshopId(string text, out ulong id)
    {
        id = 0;
        text = text.Trim();
        if (text.Length == 0)
            return true;
        Match link = Regex.Match(text, @"[?&]id=(\d+)");
        return ulong.TryParse(link.Success ? link.Groups[1].Value : text, NumberStyles.None, CultureInfo.InvariantCulture, out id);
    }

    void SetWorkshopId(ulong id)
    {
        if (id == xmlData.workshopFileId)
            return;
        xmlData.workshopFileId = id;
        xmlDirty = true;
        visibility = id != 0 ? KEEP_VISIBILITY : (int)ModVisibility.Unlisted;
    }

    void DrawContents()
    {
        Section("Contents");
        if (report == null)
            GUILayout.Label("Check what the mod contains, how heavy it is and what could be lighter.", Styles.note);
        else
            DrawReportLine();
        GUILayout.Label(LastBuildText(lastBuild), Styles.note);
        GUILayout.Space(2);
        using (new EditorGUILayout.HorizontalScope())
        {
            if (report != null && GUILayout.Button("Open the report"))
                showReport = true;
            if (GUILayout.Button(report == null ? "Check contents" : "Check again"))
                RunLater(CheckContents);
        }
    }

    void DrawReportLine()
    {
        using (new EditorGUILayout.HorizontalScope())
        {
            GUILayout.Label(Count(report.items.Count, "item", "items") + " · " + ModContentReport.Size(report.totalSize), GUILayout.ExpandWidth(false));
            GUILayout.Space(8);
            if (problemCounts.Sum() == 0)
                GUILayout.Label("no problems found", GUILayout.ExpandWidth(false));
            for (int s = 0; s < problemCounts.Length; s++)
                if (problemCounts[s] > 0)
                    GUILayout.Label(new GUIContent(" " + Count(problemCounts[s], SEVERITY_NAMES[s, 0], SEVERITY_NAMES[s, 1]), Styles.severityIcons[s].image), GUILayout.ExpandWidth(false), GUILayout.Height(18));
            GUILayout.FlexibleSpace();
        }
    }

    void DrawUpload()
    {
        Section("Upload to the Workshop");
        bool isNew = xmlData.workshopFileId == 0;
        if (isNew && visibility == KEEP_VISIBILITY)
            visibility = (int)ModVisibility.Unlisted;
        float labelWidth = EditorGUIUtility.labelWidth;
        EditorGUIUtility.labelWidth = 74;
        visibility = EditorGUILayout.IntPopup(new GUIContent("Visibility", "Who can see the mod on the Workshop"), visibility,
            isNew ? NEW_ITEM_VISIBILITY : UPDATE_VISIBILITY, isNew ? NEW_ITEM_VISIBILITY_VALUES : UPDATE_VISIBILITY_VALUES);
        EditorGUIUtility.labelWidth = labelWidth;
        GUILayout.Label(new GUIContent("Changelog", "What changed in this version, for the Workshop page"), EditorStyles.miniBoldLabel);
        changelog = EditorGUILayout.TextArea(changelog ?? "", Styles.textArea, GUILayout.MinHeight(40));
        GUILayout.Space(6);
        if (GUILayout.Button(isNew ? "Build and upload as a new Workshop item" : "Build and upload the update", Styles.bigButton))
            RunLater(BuildAndUpload);
        GUILayout.Label("Close the games you're running on Steam first. The mod is checked, built for Windows, Linux and Mac, then uploaded in play mode.", Styles.note);
        GUILayout.Space(6);
    }

    void DrawFooter()
    {
        using (new EditorGUILayout.HorizontalScope(EditorStyles.toolbar))
        {
            if (GUILayout.Button("Guides", EditorStyles.toolbarButton))
                Application.OpenURL(MODDING_GUIDE_URL);
            if (GUILayout.Button("Video tutorials", EditorStyles.toolbarButton))
                Application.OpenURL(YT_PLAYLIST);
            if (GUILayout.Button("Workshop agreement", EditorStyles.toolbarButton))
                Application.OpenURL(WORKSHOP_AGREEMENT_URL);
            using (new EditorGUI.DisabledScope(string.IsNullOrEmpty(selectedMod)))
                if (GUILayout.Button(new GUIContent("Mod folder", "The files of the mod that the upload sends"), EditorStyles.toolbarButton))
                    RevealModFolder();
            GUILayout.FlexibleSpace();
            if (GUILayout.Button(new GUIContent(sdkVersion != null ? "SDK " + sdkVersion : "SDK updates", "Check for SDK updates"), EditorStyles.toolbarButton))
                EditorApplication.delayCall += ModMenuUpdater.AutoDownload;
        }
    }

    void RevealModFolder()
    {
        string folder = ModUtils.GetExportedModPath(selectedMod);
        string xml = Path.Combine(folder, ModUtils.XML_FILE_NAME);
        EditorUtility.RevealInFinder(File.Exists(xml) ? xml : folder);
    }

    // ---------------- REPORT ----------------

    void CheckContents()
    {
        if (xmlData == null)
            return;
        bool scanned = ScanAssetsInBundle(xmlData);
        SetReport(ModContentReport.Create(xmlData.bundleName, xmlData, scanIssues, scanned));
        showReport = true;
    }

    void SetReport(ModContentReport newReport)
    {
        report = newReport;
        lastBuild = report.lastBuild;
        problemCounts = new[] { report.Count(Severity.Error), report.Count(Severity.Warning), report.Count(Severity.Tip) };
        reportTabs = new[]
        {
            new GUIContent("Problems (" + problemCounts.Sum() + ")"),
            new GUIContent("Items (" + report.items.Count + ")"),
            new GUIContent("Largest assets")
        };
        SortItems();
    }

    void SortItems()
    {
        if (report == null)
            return;
        IEnumerable<ModContentReport.Item> items = report.items;
        switch (itemSort)
        {
            case ItemSort.Name: items = items.OrderBy(i => i.name, StringComparer.OrdinalIgnoreCase); break;
            case ItemSort.Type: items = items.OrderBy(i => i.type.ToString()).ThenBy(i => i.name, StringComparer.OrdinalIgnoreCase); break;
            case ItemSort.Triangles: items = items.OrderByDescending(i => i.triangles); break;
            default: items = items.OrderByDescending(i => i.size); break;
        }
        sortedItems = items.ToArray();
    }

    void DrawReport()
    {
        using (new EditorGUILayout.HorizontalScope(EditorStyles.toolbar))
        {
            if (GUILayout.Button("Back", EditorStyles.toolbarButton, GUILayout.Width(50)))
                showReport = false;
            GUILayout.Label("Contents of '" + report.bundleName + "'", EditorStyles.miniBoldLabel);
            GUILayout.FlexibleSpace();
            if (GUILayout.Button(new GUIContent("Copy as text", "Copy the whole report, to paste it in a message or a file"), EditorStyles.toolbarButton))
            {
                EditorGUIUtility.systemCopyBuffer = report.ToText();
                ShowNotification(new GUIContent("Report copied"));
            }
            using (new EditorGUI.DisabledScope(EditorApplication.isPlayingOrWillChangePlaymode || busy))
                if (GUILayout.Button("Check again", EditorStyles.toolbarButton))
                    RunLater(CheckContents);
        }

        reportScroll = EditorGUILayout.BeginScrollView(reportScroll);
        DrawSizes();
        if (!report.scanCompleted)
            EditorGUILayout.HelpBox("The check stopped at the first error below: fix it and check again. The items after it aren't listed yet.", MessageType.Error);
        GUILayout.Space(6);
        reportTab = GUILayout.Toolbar(reportTab, reportTabs);
        GUILayout.Space(4);
        EditorGUIUtility.SetIconSize(new Vector2(16, 16));
        if (reportTab == 0)
            DrawProblems();
        else if (reportTab == 1)
            DrawItems();
        else
            DrawLargest();
        EditorGUIUtility.SetIconSize(Vector2.zero);
        GUILayout.Space(8);
        EditorGUILayout.EndScrollView();
    }

    void DrawSizes()
    {
        GUILayout.Space(6);
        using (new EditorGUILayout.HorizontalScope())
        {
            GUILayout.Label(ModContentReport.Size(report.totalSize), Styles.total, GUILayout.ExpandWidth(false));
            GUILayout.Label(new GUIContent("estimated, before compression · " + Count(report.items.Count, "item", "items"),
                "Textures at the size the mod is built at (" + ModContentReport.BUILD_MAX_TEXTURE_SIZE + " at most) with their mipmaps, sounds as imported, models with all their vertex data."),
                EditorStyles.miniLabel, GUILayout.ExpandWidth(false), GUILayout.Height(24));
            GUILayout.FlexibleSpace();
        }

        if (report.totalSize > 0)
        {
            Rect bar = GUILayoutUtility.GetRect(0, 10, GUILayout.ExpandWidth(true));
            if (Event.current.type == EventType.Repaint)
            {
                EditorGUI.DrawRect(bar, Styles.barBackground);
                float x = bar.x;
                for (int kind = 0; kind < report.sizeByKind.Length; kind++)
                {
                    float width = bar.width * report.sizeByKind[kind] / report.totalSize;
                    EditorGUI.DrawRect(new Rect(x, bar.y, width, bar.height), Styles.kindColors[kind]);
                    x += width;
                }
            }
            using (new EditorGUILayout.HorizontalScope())
            {
                for (int kind = 0; kind < report.sizeByKind.Length; kind++)
                {
                    if (report.sizeByKind[kind] <= 0)
                        continue;
                    Rect swatch = GUILayoutUtility.GetRect(10, 16, GUILayout.Width(10));
                    EditorGUI.DrawRect(new Rect(swatch.x + 1, swatch.y + 5, 8, 8), Styles.kindColors[kind]);
                    GUILayout.Label((ModContentReport.Kind)kind + " " + ModContentReport.Size(report.sizeByKind[kind]), EditorStyles.miniLabel, GUILayout.ExpandWidth(false));
                    GUILayout.Space(6);
                }
                GUILayout.FlexibleSpace();
            }
        }
        GUILayout.Label(LastBuildText(report.lastBuild), Styles.note);
    }

    void DrawProblems()
    {
        if (report.findings.Count == 0)
        {
            EditorGUILayout.HelpBox("No problems found.", MessageType.Info);
            return;
        }
        foreach (ModContentReport.Finding finding in report.findings)
        {
            using (new EditorGUILayout.VerticalScope(EditorStyles.helpBox))
            {
                using (new EditorGUILayout.HorizontalScope())
                {
                    var title = new GUIContent(" " + finding.title + " (" + finding.entries.Count + ")", Styles.severityIcons[(int)finding.severity].image);
                    finding.expanded = EditorGUILayout.Foldout(finding.expanded, title, true, Styles.foldout);
                    if (finding.saving > 0)
                        GUILayout.Label("saves ~" + ModContentReport.Size(finding.saving) + " of " + finding.savingOf, Styles.saving, GUILayout.ExpandWidth(false));
                }
                if (!finding.expanded)
                    continue;
                GUILayout.Label("<b>Fix:</b> " + finding.fix, Styles.fix);
                for (int i = 0; i < finding.entries.Count && i < MAX_ROWS; i++)
                    AssetRow(finding.entries[i].asset, finding.entries[i].text);
                if (finding.entries.Count > MAX_ROWS)
                    GUILayout.Label("... and " + (finding.entries.Count - MAX_ROWS) + " more: Copy as text lists them all.", Styles.note);
            }
        }
    }

    void DrawItems()
    {
        if (report.items.Count == 0)
        {
            EditorGUILayout.HelpBox("No items: the mod has nothing the game lists yet (prefabs, factions, terrain textures...).", MessageType.Info);
            return;
        }
        using (new EditorGUILayout.HorizontalScope())
        {
            GUILayout.Space(22);
            SortHeader("Name", ItemSort.Name, false, GUILayout.ExpandWidth(true));
            SortHeader("Type", ItemSort.Type, false, GUILayout.Width(96));
            SortHeader("Size", ItemSort.Size, true, GUILayout.Width(72));
            SortHeader("Triangles", ItemSort.Triangles, true, GUILayout.Width(72));
        }
        for (int i = 0; i < sortedItems.Length; i++)
        {
            ModContentReport.Item item = sortedItems[i];
            Rect rowRect = EditorGUILayout.BeginHorizontal();
            if (i % 2 == 1 && Event.current.type == EventType.Repaint)
                EditorGUI.DrawRect(rowRect, Styles.stripe);
            GUIContent problems = item.problems.Count > 0
                ? new GUIContent(Styles.severityIcons[(int)item.worst].image, string.Join("\n", item.problems))
                : GUIContent.none;
            GUILayout.Label(problems, GUILayout.Width(18), GUILayout.Height(18));
            if (item.asset != null)
            {
                if (Clickable(new GUIContent(item.name, "Click to select it"), Styles.cell, GUILayout.ExpandWidth(true)))
                    Select(item.asset);
            }
            else
                GUILayout.Label(item.name + " (not found)", Styles.cell, GUILayout.ExpandWidth(true));
            GUILayout.Label(item.type.ToString(), Styles.cellMini, GUILayout.Width(96));
            GUILayout.Label(ModContentReport.Size(item.size), Styles.cellRight, GUILayout.Width(72));
            GUILayout.Label(item.triangles > 0 ? ModContentReport.Number(item.triangles) : "-", Styles.cellRight, GUILayout.Width(72));
            EditorGUILayout.EndHorizontal();
        }
        GUILayout.Space(4);
        GUILayout.Label("Size: everything the item uses, what it shares with other items too. Triangles: its model at full detail.", Styles.note);
    }

    void SortHeader(string label, ItemSort sort, bool right, params GUILayoutOption[] options)
    {
        GUIStyle style = itemSort == sort ? (right ? Styles.headerActiveRight : Styles.headerActive) : (right ? Styles.headerRight : Styles.header);
        if (Clickable(new GUIContent(label, "Sort by " + label.ToLowerInvariant()), style, options) && itemSort != sort)
        {
            itemSort = sort;
            SortItems();
        }
    }

    void DrawLargest()
    {
        if (report.assets.Count == 0)
        {
            EditorGUILayout.HelpBox("No assets found.", MessageType.Info);
            return;
        }
        int shown = 0;
        foreach (ModContentReport.AssetInfo info in report.assets)
        {
            if (shown >= LARGEST_SHOWN)
                break;
            if (info.asset == null)
                continue;
            Rect rowRect = EditorGUILayout.BeginHorizontal();
            if (shown % 2 == 1 && Event.current.type == EventType.Repaint)
                EditorGUI.DrawRect(rowRect, Styles.stripe);
            var name = new GUIContent(info.asset.name, AssetPreview.GetMiniThumbnail(info.asset), AssetDatabase.GetAssetPath(info.asset));
            if (Clickable(name, Styles.cell, GUILayout.ExpandWidth(true), GUILayout.Height(20)))
                Select(info.asset);
            GUILayout.Label(info.detail, Styles.cellMini, GUILayout.Width(170));
            GUILayout.Label(ModContentReport.Size(info.size), Styles.cellRight, GUILayout.Width(72));
            EditorGUILayout.EndHorizontal();
            shown++;
        }
        if (report.assets.Count > LARGEST_SHOWN)
            GUILayout.Label("The " + LARGEST_SHOWN + " largest of " + report.assets.Count + " assets. Copy as text lists the 30 largest with their paths.", Styles.note);
    }

    // ---------------- GUI HELPERS ----------------

    static void Section(string title)
    {
        GUILayout.Space(12);
        GUILayout.Label(title, Styles.section);
        Rect line = GUILayoutUtility.GetRect(1, 1, GUILayout.ExpandWidth(true));
        EditorGUI.DrawRect(line, Styles.line);
        GUILayout.Space(4);
    }

    /// <summary>A row of the report: the asset it's about, selected on click</summary>
    void AssetRow(Object asset, string text)
    {
        if (asset == null)
        {
            GUILayout.Label(text, Styles.row);
            return;
        }
        var content = new GUIContent(text, AssetPreview.GetMiniThumbnail(asset), "Click to select it");
        if (Clickable(GUILayoutUtility.GetRect(content, Styles.row), content, Styles.row))
            Select(asset);
    }

    bool Clickable(GUIContent content, GUIStyle style, params GUILayoutOption[] options)
    {
        return Clickable(GUILayoutUtility.GetRect(content, style, options), content, style);
    }

    /// <summary>Text that works as a button: link cursor and highlight on hover</summary>
    bool Clickable(Rect rect, GUIContent content, GUIStyle style)
    {
        EditorGUIUtility.AddCursorRect(rect, MouseCursor.Link);
        if (IsHovered(rect) && Event.current.type == EventType.Repaint)
            EditorGUI.DrawRect(rect, Styles.hover);
        return GUI.Button(rect, content, style);
    }

    bool Link(string text, string tooltip)
    {
        var content = new GUIContent(text, tooltip);
        Rect rect = GUILayoutUtility.GetRect(content, EditorStyles.linkLabel, GUILayout.ExpandWidth(false));
        EditorGUIUtility.AddCursorRect(rect, MouseCursor.Link);
        IsHovered(rect);
        return GUI.Button(rect, content, EditorStyles.linkLabel);
    }

    bool IsHovered(Rect rect)
    {
        if (Event.current.type == EventType.Layout || !rect.Contains(Event.current.mousePosition))
            return false;
        hover = rect;
        return true;
    }

    static void Select(Object asset)
    {
        Selection.activeObject = asset;
        EditorGUIUtility.PingObject(asset);
    }

    static string Count(int count, string one, string many)
    {
        return count + " " + (count == 1 ? one : many);
    }

    static string LastBuildText(ModContentReport.LastBuild build)
    {
        if (build == null)
            return "Not built yet.";
        return "Last build: " + ModContentReport.Size(build.size) + ", " + (build.shared ? "one copy for all platforms" : "a copy for each platform") + ", " + Ago(build.time) + ".";
    }

    static string Ago(DateTime time)
    {
        TimeSpan ago = DateTime.Now - time;
        if (ago.TotalMinutes < 1)
            return "just now";
        if (ago.TotalHours < 1)
            return (int)ago.TotalMinutes + " min ago";
        if (ago.TotalDays < 1)
            return (int)ago.TotalHours + " h ago";
        return time.ToString("d MMM yyyy", CultureInfo.InvariantCulture);
    }


    // ---------------- SCAN ----------------

    const string CLOTHING = "Clothing not set up";
    const string CLOTHING_FIX = "Fill in the missing fields of the ItemClothing component: until then the item is left out of the mod.";
    const string FACTION = "Factions not set up";
    const string FACTION_FIX = "Fix the faction or its voice set as described: the mod can't be built until then.";

    static void ScanProblem(Severity severity, string title, string fix, string message, Object context)
    {
        scanIssues.Add(new ModContentReport.Issue(severity, title, fix, message, context));
        if (severity == Severity.Error)
            Debug.LogError(message, context);
        else
            Debug.LogWarning(message, context);
    }

    /// <summary>
    /// Registers the items of the mod in xmlParsingdata (giving them their ids) and fixes what it can (animations, convex
    /// colliders, bundle names). Returns false at the first problem the mod can't be built with. What it finds goes in scanIssues.
    /// </summary>
    private static bool ScanAssetsInBundle(XmlParsingResult xmlParsingdata)
    {
        scanIssues.Clear();
        //cleanup old data
        xmlParsingdata.Clear();

        //start scanning stuff in the bundle
        string[] assetPaths = AssetDatabase.GetAssetPathsFromAssetBundle(xmlParsingdata.bundleName);
        foreach (string assetPath in assetPaths)
        {
            Object asset_object = AssetDatabase.LoadAssetAtPath<Object>(assetPath);
            GameObject asset = (asset_object is GameObject) ? (GameObject)asset_object : null;

            if (asset) //assets gameobjects
            {
                //cameras can't be in assets
                Camera cam = asset.GetComponentInChildren<Camera>();
                if (cam)
                {
                    ScanProblem(Severity.Error, "Cameras in prefabs", "A mod can't contain cameras: remove the Camera component, then check again.",
                        "Prefab '" + asset.name + "' contains a Camera component (on '" + cam.name + "').", cam.gameObject);
                    return false;
                }

                //lights shouldn't be in assets
                Light light = asset.GetComponentInChildren<Light>();
                if (light)
                {
                    ScanProblem(Severity.Warning, "Lights in prefabs", "Make sure you want them: each light costs performance wherever the prefab is.",
                        "Prefab '" + asset.name + "' contains a Light component (on '" + light.name + "').", light.gameObject);
                }

                //explosion effects: the sounds of their sound set go in the bundle of the mod, where the game loads them by name
                foreach (ExplosionManager explosion in asset.GetComponentsInChildren<ExplosionManager>(true))
                    if (explosion.soundSet)
                        explosion.soundSet.SyncForMod(xmlParsingdata.bundleName);

                //start adding to prefab map
                if (asset.GetComponent<ItemObject>())
                {
                    ForceMeshCollidersConvex(asset);
                    ItemObject io = asset.GetComponent<ItemObject>();

                    //add id to itemobject
                    string new_id = xmlParsingdata.bundleName + "_" + asset.name;
                    if (io.item_id != new_id)
                    {
                        io.item_id = new_id;//assign id to asset (bundlename_assetname)
                        EditorUtility.SetDirty(io); // Mark the asset as dirty to ensure changes are saved


                        // Save changes to the asset if it is a prefab
                        PrefabAssetType assetType = PrefabUtility.GetPrefabAssetType(asset);
                        if (assetType == PrefabAssetType.Regular || assetType == PrefabAssetType.Variant)
                        {
                            try
                            {
                                PrefabUtility.SaveAsPrefabAsset(asset, assetPath);
                                Debug.Log("Changes saved for asset: " + asset.name);
                            }
                            catch (Exception e)
                            {
                                ScanProblem(Severity.Error, "Assets that can't be saved", "Only prefabs can go in a mod as items: check these are prefabs (not models or other imported files) and open without errors.",
                                    "Cannot save '" + asset.name + "' (" + assetPath + "): " + e.Message, asset);
                            }
                        }
                    }

                    //reggister in xml
                    if (io is GenericGun)
                    {
                        AddItemToXml(asset, ModPropType.weapons, xmlParsingdata);

                        //fix bundle name of the weapon
                        asset.GetComponent<GenericGun>().modBundleName = xmlParsingdata.bundleName;
                        //fix asset bundle name for weapon anims
                        FinalizeWeaponAnimations(asset.GetComponent<GenericGun>(), xmlParsingdata.bundleName);
                        //Magazine
                    }
                    else if (io is Magazine)
                    {
                        AddItemToXml(asset, ModPropType.ammo, xmlParsingdata);
                    }
                    else if (io is AmmoItem)
                    {
                        AddItemToXml(asset, ModPropType.ammo, xmlParsingdata);
                    }
                    else if (io is Attachment)
                    {
                        AddItemToXml(asset, ModPropType.attachment, xmlParsingdata);
                        if (io is AttachmentBipod)
                        {
                            Animation an = io.GetComponent<Animation>();
                            if (an)
                                foreach (AnimationState state in an)
                                    FixAnimation(state.clip.name, WrapMode.Default, xmlParsingdata.bundleName);
                        }
                    }
                    else if (io is ItemClothing || io is ItemHelmet)
                    {
                        if (io is ItemClothing)
                        {
                            ItemClothing ic = (ItemClothing)io;
                            if (ic.mesh == null)
                            {
                                ScanProblem(Severity.Error, CLOTHING, CLOTHING_FIX, "'" + io.name + "' doesn't have its third-person mesh (mesh) assigned.", io);
                                continue;
                            }
                            if (ic.mesh_lod == null)
                            {
                                ScanProblem(Severity.Error, CLOTHING, CLOTHING_FIX, "'" + io.name + "' doesn't have its LOD mesh (mesh_lod) assigned.", io);
                                continue;
                            }
                            if (ic.materials.Length == 0)
                            {
                                ScanProblem(Severity.Error, CLOTHING, CLOTHING_FIX, "'" + io.name + "' doesn't have its third-person material(s) assigned.", io);
                                continue;
                            }
                            if (ic.type == WearableType.uniform)
                            {
                                if (ic.fps_mesh == null)
                                {
                                    ScanProblem(Severity.Error, CLOTHING, CLOTHING_FIX, "'" + io.name + "' doesn't have its first-person mesh (fps_mesh) assigned.", io);
                                    continue;
                                }
                            }
                        }
                        AddItemToXml(asset, ModPropType.uniforms, xmlParsingdata);
                    }
                    else if (io is MeleeWeapon)
                    {
                        AddItemToXml(asset, ModPropType.melee, xmlParsingdata);
                    }
                    else
                    {
                        AddItemToXml(asset, ModPropType.items, xmlParsingdata);
                    }
                }
                else if (asset.GetComponent<DestructibleManager>() || asset.GetComponent<DoorRegister>())//buildings
                {
                    if (asset.GetComponentInChildren<ColliderAlwaysActive>())
                        AddItemToXml(asset, ModPropType.props_huge, xmlParsingdata);
                    else
                        AddItemToXml(asset, ModPropType.buildings, xmlParsingdata);
                }
                else if (asset.GetComponent<Vehicle>())
                {
                    ForceMeshCollidersConvex(asset);
                    AddItemToXml(asset, ModPropType.vehicles, xmlParsingdata);
                }
                else if (asset.GetComponent<VoiceManager>())
                {
                    //voice currently is not indexable from the xml as the reference is already contained in the faction data
                }
                else if (asset.tag == "TerrainDetail")//terrain grass
                {
                    AddItemToXml(asset, ModPropType.terrain_details, xmlParsingdata);
                }
                else//props
                {
                    if (asset.GetComponentInChildren<ColliderAlwaysActive>())
                        AddItemToXml(asset, ModPropType.props_huge, xmlParsingdata);
                    else
                        AddItemToXml(asset, ModPropType.props, xmlParsingdata);
                }
            }
            else//non-gameobjects
            {
                if (asset_object is TerrainLayer)//terrain layers
                {
                    AddItemToXml(asset_object, ModPropType.terrain_textures, xmlParsingdata);
                }
                if (asset_object is TextureDetails details)//LUTs and crosshairs
                {
                    if (!details.IsValid())
                    {
                        ScanProblem(Severity.Error, "LUT and crosshair textures not valid", "A LUT texture must be 1024x32, a crosshair texture 512x512: fix the texture, then check again.",
                            "'" + details.name + "': " + DescribeInvalidTexture(details), details);
                        return false;
                    }
                    AddItemToXml(asset_object, GetModPropType(details), xmlParsingdata);
                }
                else if (asset_object is FactionDetails)//factions
                {
                    FactionDetails faction = (FactionDetails)asset_object;

                    if (faction.bundleName != xmlParsingdata.bundleName)
                    {
                        faction.bundleName = xmlParsingdata.bundleName;
                        EditorUtility.SetDirty(faction);
                    }

                    //anthem
                    string[] guids = string.IsNullOrEmpty(faction.anthem_id) ? null : AssetDatabase.FindAssets(faction.anthem_id + " t:AudioClip");
                    if (guids == null || guids.Length == 0)
                    {
                        ScanProblem(Severity.Error, FACTION, FACTION_FIX, "Cannot find the anthem '" + faction.anthem_id + "' of the faction '" + asset_object.name + "'.", faction);
                        return false;
                    }
                    //make sure anthem is in the right asset bundle (set it automatically if not)
                    AssetImporter importer = AssetImporter.GetAtPath(AssetDatabase.GUIDToAssetPath(guids[0]));
                    if (xmlParsingdata.bundleName != importer.assetBundleName)
                    {
                        importer.assetBundleName = xmlParsingdata.bundleName;
                        EditorUtility.SetDirty(importer);
                        importer.SaveAndReimport();
                    }

                    AudioClip ac = (AudioClip)AssetDatabase.LoadAssetAtPath(AssetDatabase.GUIDToAssetPath(guids[0]), typeof(AudioClip));
                    if (ac == null)
                    {
                        ScanProblem(Severity.Error, FACTION, FACTION_FIX, "The anthem of the faction '" + asset_object.name + "' can't be loaded.", faction);
                        return false;
                    }

                    if (ac.length > 30)
                    {
                        ScanProblem(Severity.Error, FACTION, FACTION_FIX, "The anthem of the faction '" + asset_object.name + "' is longer than 30 seconds (" + ac.length.ToString("0.#", CultureInfo.InvariantCulture) + " s).", faction);
                        return false;
                    }

                    //flag
                    if (faction.flag == null)
                    {
                        ScanProblem(Severity.Error, FACTION, FACTION_FIX, "The faction '" + asset_object.name + "' has no flag sprite.", faction);
                        return false;
                    }

                    //ranks
                    if (faction.ranks.Length != 12)
                    {
                        ScanProblem(Severity.Error, FACTION, FACTION_FIX, "The faction '" + asset_object.name + "' has " + faction.ranks.Length + " ranks: it needs 12.", faction);
                        return false;
                    }

                    //voices
                    if (faction.voices_id.Length == 0)
                    {
                        ScanProblem(Severity.Error, FACTION, FACTION_FIX, "The faction '" + asset_object.name + "' has no voice sets.", faction);
                        return false;
                    }

                    foreach (string voice_acting_id in faction.voices_id)
                    {
                        VoiceManager vm = null;
                        string asset_path = "";

                        if (!string.IsNullOrEmpty(voice_acting_id))
                        {
                            guids = AssetDatabase.FindAssets(voice_acting_id + " t:GameObject");
                            if (guids != null && guids.Length > 0)
                            {
                                asset_path = AssetDatabase.GUIDToAssetPath(guids[0]);
                                GameObject vm_obj = (GameObject)AssetDatabase.LoadAssetAtPath(asset_path, typeof(GameObject));
                                if (vm_obj != null)
                                    vm = vm_obj.GetComponent<VoiceManager>();
                            }
                        }

                        if (vm == null)
                        {
                            ScanProblem(Severity.Error, FACTION, FACTION_FIX, "The voice set '" + voice_acting_id + "' of the faction '" + asset_object.name + "' was not found.", faction);
                            return false;
                        }


                        //check if all parameters in vm class are setted and there are not null voiceclips in the arrays
                        SerializedObject serializedObject = new SerializedObject(vm);
                        SerializedProperty property = serializedObject.GetIterator();
                        while (property.NextVisible(true)) // Loop through each AudioClip array in the target script
                        {
                            if (!property.hasVisibleChildren) continue;// Skip non-serialized properties
                            if (!property.isArray) continue;

                            if (property.arraySize > 0)
                            {
                                for (int i = 0; i < property.arraySize; i++)
                                {
                                    SerializedProperty element = property.GetArrayElementAtIndex(i);
                                    AudioClip actemp = element.objectReferenceValue as AudioClip;
                                    if (actemp == null)
                                    {
                                        ScanProblem(Severity.Error, FACTION, FACTION_FIX, "The voice set '" + vm.name + "' has empty clips in '" + property.displayName + "'.", vm.gameObject);
                                        return false;
                                    }
                                }
                            }
                            else
                            {
                                ScanProblem(Severity.Error, FACTION, FACTION_FIX, "The voice set '" + vm.name + "' has no clips in '" + property.displayName + "'.", vm.gameObject);
                                return false;
                            }
                        }

                        //check if numbers has exacly 10 elements
                        if (vm.numbers.Length != 10)
                        {
                            ScanProblem(Severity.Error, FACTION, FACTION_FIX, "The voice set '" + vm.name + "' has " + vm.numbers.Length + " number voices: it needs exactly 10.", vm.gameObject);
                            return false;
                        }


                        //make sure vm is in the right asset bundle (set it automatically if not)
                        importer = AssetImporter.GetAtPath(asset_path);
                        if (xmlParsingdata.bundleName != importer.assetBundleName)
                        {
                            importer.assetBundleName = xmlParsingdata.bundleName;
                            EditorUtility.SetDirty(importer);
                            importer.SaveAndReimport();
                        }
                    }

                    //everything is ok
                    AddItemToXml(asset_object, ModPropType.factions, xmlParsingdata);
                }
            }
        }


        //Done
        AssetDatabase.SaveAssets();
        AssetDatabase.Refresh();

        return true;
    }

    static string DescribeInvalidTexture(TextureDetails details)
    {
        if (details.texture == null)
            return "no texture assigned.";
        string size = details.texture.width + "x" + details.texture.height;
        switch (details.textureType)
        {
            case TextureType.LUT: return "a LUT must be 1024x32, its texture is " + size + ".";
            case TextureType.Crosshair: return "a crosshair must be 512x512, its texture is " + size + ".";
            default: return "its texture type is not set.";
        }
    }

    private static ModPropType GetModPropType(TextureDetails texDetails)
    {
        switch (texDetails.textureType)
        {
            case TextureType.LUT:
                return global::ModPropType.lut_texture;
            case TextureType.Crosshair:
                return global::ModPropType.crosshair_texture;
            default:
                Debug.LogError("Texture type not assigned correctly!", texDetails);
                return global::ModPropType.crosshair_texture;
        }
    }

    private static void ForceMeshCollidersConvex(GameObject go)
    {
        int made_convex = 0;

        //fix colliders
        foreach (MeshCollider mc in go.GetComponentsInChildren<MeshCollider>())
        {
            if (!mc.convex)
            {
                mc.convex = true;
                made_convex++;
            }
        }

        //set dirty
        if (made_convex > 0)
        {
            ScanProblem(Severity.Warning, "Mesh colliders made convex",
                "Done for you: items and vehicles need convex mesh colliders. Check their collisions still fit, and prefer Box Colliders where they do: they're cheaper.",
                "'" + go.name + "': " + Count(made_convex, "mesh collider", "mesh colliders") + " set to convex.", go);
            EditorUtility.SetDirty(go);
        }
    }

    private static void FinalizeWeaponAnimations(GenericGun asset, string bundleName)
    {
        FixAnimation(asset.fpsAnimations.fps_putaway, WrapMode.ClampForever, bundleName, asset, true);
        FixAnimation(asset.fpsAnimations.fps_unequip, WrapMode.ClampForever, bundleName, asset, true);
        FixAnimation(asset.fpsAnimations.fps_reload_full, WrapMode.ClampForever, bundleName, asset, false);
        FixAnimation(asset.fpsAnimations.fps_reload_half, WrapMode.ClampForever, bundleName, asset, false);
        FixAnimation(asset.fpsAnimations.fps_bolt_action, WrapMode.ClampForever, bundleName, asset, false);
        FixAnimation(asset.fpsAnimations.fps_chamber_open, WrapMode.ClampForever, bundleName, asset, false);
        FixAnimation(asset.fpsAnimations.fps_chamber, WrapMode.ClampForever, bundleName, asset, false);
        FixAnimation(asset.fpsAnimations.fps_chamber_close, WrapMode.ClampForever, bundleName, asset, false);
        FixAnimation(asset.fpsAnimations.fps_chamber_close_noAmmo, WrapMode.ClampForever, bundleName, asset, false);
        FixAnimation(asset.fpsAnimations.fps_change_barrell, WrapMode.ClampForever, bundleName, asset, false);
    }

    private static void AddItemToXml(Object asset, ModPropType type, XmlParsingResult xmlParsingdata)
    {
        xmlParsingdata.prefab_name.Add(asset.name);
        xmlParsingdata.display_name.Add(asset.name);
        xmlParsingdata.prefab_prop_type.Add(type);
    }

    private static void FixAnimation(string anim, WrapMode wrapMode, string bundleName, GenericGun gg = null, bool isEquip = false)
    {
        if (string.IsNullOrEmpty(anim))
            return;

        //paths of the clips with that name
        string[] assets = AssetDatabase.FindAssets(anim + " t:AnimationClip");

        foreach (string guid in assets)
        {
            //fix as legacy
            string path = AssetDatabase.GUIDToAssetPath(guid);
            if (path.EndsWith(".fbx"))
                continue;

            AnimationClip temp = (AnimationClip)AssetDatabase.LoadAssetAtPath(path, typeof(AnimationClip));
            if (temp.wrapMode != wrapMode || !temp.legacy)
            {
                temp.wrapMode = wrapMode;
                temp.legacy = true;
                EditorUtility.SetDirty(temp);
            }

            if (gg != null)
                RemoveKeyframes.RemoveSpecificKeyframes(path, gg, isEquip);

            //make sure the clip is in the right asset bundle (set it automatically if not)
            AssetImporter importer = AssetImporter.GetAtPath(path);
            if (bundleName != importer.assetBundleName)
            {
                importer.assetBundleName = bundleName;
                EditorUtility.SetDirty(importer);
                importer.SaveAndReimport();
            }
        }
    }


    // ---------------- BUILD ----------------

    /// <summary>Checks the mod, builds it for Windows, Linux and Mac and starts the Workshop upload (in play mode)</summary>
    void BuildAndUpload()
    {
        //the dialogs below give the focus back to the window, which can read index.xml again: the build keeps this
        XmlParsingResult data = xmlData;
        if (data == null)
            return;
        string bundleName = data.bundleName;

        //what the mod contains: the scan registers its items (giving them their ids) and stops at what can't be built
        bool scanned = ScanAssetsInBundle(data);
        SetReport(ModContentReport.Create(bundleName, data, scanIssues, scanned));
        if (!scanned)
        {
            showReport = true;
            ShowNotification(new GUIContent("Fix the errors, then build again"));
            return;
        }
        int errors = report.Count(Severity.Error);
        if (errors > 0 && !EditorUtility.DisplayDialog("Build with problems?",
                Count(errors, "problem", "problems") + " will show in game: pink materials, items left out...\nThe report lists them, with how to fix them.",
                "Build anyway", "Show the problems"))
        {
            showReport = true;
            return;
        }
        if (data.workshopFileId == 0 && !EditorUtility.DisplayDialog("Upload as a new Workshop item?",
                "This mod has no Workshop ID, so the upload makes a new Workshop item.\n\nIf the mod is already on the Workshop, cancel and set its Workshop ID first (Edit, next to Workshop), or it will be there twice.",
                "Upload as new", "Cancel"))
            return;

        SetupGraphicAPI();
        KeepFogVariants();
        xmlData = data;
        WriteXml();
        EnsureCover(bundleName);

        var stopwatch = System.Diagnostics.Stopwatch.StartNew();
        EditorUserBuildSettings.overrideMaxTextureSize = ModContentReport.BUILD_MAX_TEXTURE_SIZE;
        string path = ModUtils.GetExportedModPath(bundleName);
        //what is in the bundle is read again here: the scan above can add assets to it (animations, anthem, explosion sounds)
        string[] assetPaths = AssetDatabase.GetAssetPathsFromAssetBundle(bundleName);
        //one bundle for all the platforms and the shaders in a bundle per platform (players download the mod once instead of three times)
        string buildPath = ModUtils.GetModsRootPath + "/Build/" + bundleName;
        bool shared = ModSharedBuild.TryBuild(bundleName, assetPaths, path, buildPath, out string reason);
        if (!shared)
        {
            //otherwise one full bundle per platform, as before
            Debug.Log("Building one full bundle per platform, because " + reason + ".");
            ModSharedBuild.RemoveSharedLayout(path, bundleName);
            List<AssetBundleBuild> bundles_to_build = new List<AssetBundleBuild> { new AssetBundleBuild { assetBundleName = bundleName, assetNames = assetPaths } };
            BuildSelectedBundles(BuildTarget.StandaloneWindows64, bundles_to_build, path, bundleName);
            BuildSelectedBundles(BuildTarget.StandaloneLinux64, bundles_to_build, path, bundleName);
            BuildSelectedBundles(BuildTarget.StandaloneOSX, bundles_to_build, path, bundleName);
        }
        Debug.Log("Mod '" + bundleName + "' built in " + stopwatch.Elapsed.TotalMinutes.ToString("0.0", CultureInfo.InvariantCulture) + " min, " + (shared ? "one bundle for all platforms." : "a bundle for each platform."));
        lastBuild = report.lastBuild = ModContentReport.ReadLastBuild(bundleName);

        PlayerSettings.SetScriptingBackend(BuildTargetGroup.Standalone, ScriptingImplementation.IL2CPP);
        EditorUserBuildSettings.SwitchActiveBuildTarget(BuildTargetGroup.Standalone, BuildTarget.StandaloneLinux64);

        //what the Workshop upload reads in play mode
        int uploadVisibility = data.workshopFileId == 0 && visibility == KEEP_VISIBILITY ? (int)ModVisibility.Unlisted : visibility;
        string workshopInfo = ModUtils.CreateWorkshopInfoXml(bundleName, (ModVisibility)uploadVisibility, changelog ?? "");
        ModUtils.SaveXmlToFile(workshopInfo, ModUtils.GetModsRootPath, "temp.xml");

        PrepareEditorForUploadPlayMode();
        SteamworkUpload.RequestUpload();
        EditorApplication.isPlaying = true;
    }

    private static void PrepareEditorForUploadPlayMode()
    {
        EditorPrefs.SetBool("ScriptCompilationDuringPlay", false);

        var consoleWindowType = typeof(EditorWindow).Assembly.GetType("UnityEditor.ConsoleWindow");
        if (consoleWindowType != null)
        {
            var pauseField = consoleWindowType.GetField("ms_PauseOnError", BindingFlags.Static | BindingFlags.NonPublic);
            if (pauseField != null)
                pauseField.SetValue(null, false);
        }
    }

    private static void SetupGraphicAPI()
    {
        PlayerSettings.SetUseDefaultGraphicsAPIs(BuildTarget.StandaloneLinux64, false);
        PlayerSettings.SetGraphicsAPIs(BuildTarget.StandaloneLinux64, SUPPORTED_GRAPHIC_API_LIN);
        PlayerSettings.SetUseDefaultGraphicsAPIs(BuildTarget.StandaloneOSX, false);
        PlayerSettings.SetGraphicsAPIs(BuildTarget.StandaloneOSX, SUPPORTED_GRAPHIC_API_MAC);
        PlayerSettings.SetUseDefaultGraphicsAPIs(BuildTarget.StandaloneWindows, false);
        PlayerSettings.SetGraphicsAPIs(BuildTarget.StandaloneWindows, SUPPORTED_GRAPHIC_API_WIN);
    }

    private static void BuildSelectedBundles(BuildTarget buildTarget, List<AssetBundleBuild> builds_compressed, string path, string bundleName)
    {
        path = Path.Combine(path, bundleName, buildTarget.ToString());

        if (!Directory.Exists(path))
            Directory.CreateDirectory(path);

        if (builds_compressed.Count > 0)
            BuildPipeline.BuildAssetBundles(path, builds_compressed.ToArray(), BuildAssetBundleOptions.ChunkBasedCompression, buildTarget);
    }
}
#endif