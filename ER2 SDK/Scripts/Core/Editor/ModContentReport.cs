#if UNITY_EDITOR && UNITY_STANDALONE
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using UnityEditor;
using UnityEditor.Experimental;
using UnityEngine;
using UnityEngine.Experimental.Rendering;
using UnityEngine.Profiling;
using UnityEngine.Rendering;
using Object = UnityEngine.Object;

/// <summary>
/// What a mod contains, how heavy it is and what in it could be lighter: the report of the Mod Compiler.
/// Sizes are estimates of the data in the mod files before compression, with textures at the size the mod is built at;
/// the last build gives the real size on disk.
/// </summary>
public class ModContentReport
{
    /// <summary>The Mod Compiler builds textures at most this big</summary>
    public const int BUILD_MAX_TEXTURE_SIZE = 2048;

    const long KB = 1024, MB = 1024 * 1024;
    const long MIN_TEXTURE_SAVING = 512 * KB;
    const long MIN_PCM_SOUND = 1 * MB;
    const long MIN_DECOMPRESSED_SOUND = 2 * MB;
    const int MIN_TRIANGLES_FOR_LOD = 10000;
    //passes URP draws: a built-in shader with none of them shows pink
    static readonly string[] URP_LIGHT_MODES = { "SRPDefaultUnlit", "UniversalForward", "UniversalForwardOnly", "LightweightForward" };
    //items the game draws at any distance, where a LOD Group helps
    static readonly ModPropType[] LOD_TYPES = { ModPropType.buildings, ModPropType.props, ModPropType.props_huge, ModPropType.vehicles };

    public enum Severity { Error, Warning, Tip }
    public enum Kind { Textures, Meshes, Sounds, Animations, Other }

    /// <summary>A problem the Mod Compiler found while scanning the mod (cameras, factions, clothing...)</summary>
    public class Issue
    {
        public readonly Severity severity;
        public readonly string title, fix, message;
        public readonly Object context;

        public Issue(Severity severity, string title, string fix, string message, Object context)
        {
            this.severity = severity;
            this.title = title;
            this.fix = fix;
            this.message = message;
            this.context = context;
        }
    }

    /// <summary>One kind of problem, the assets that have it and how to fix it</summary>
    public class Finding
    {
        public Severity severity;
        public string title, fix;
        /// <summary>Bytes that fixing all of it saves, and of what ("download", "memory"); 0 when it isn't about size</summary>
        public long saving;
        public string savingOf;
        public bool fromScan;
        public bool expanded;
        public readonly List<Entry> entries = new List<Entry>();
    }

    public struct Entry
    {
        /// <summary>What to select to fix it (null if nothing)</summary>
        public Object asset;
        /// <summary>What has the problem: the asset, or a Unity built-in object the asset uses</summary>
        public Object subject;
        public string text;

        public Entry(Object asset, string text, Object subject = null)
        {
            this.asset = asset;
            this.subject = subject != null ? subject : asset;
            this.text = text;
        }
    }

    /// <summary>An item the game lists: a prefab, a faction, a terrain texture...</summary>
    public class Item
    {
        public Object asset;
        public string name;
        public ModPropType type;
        /// <summary>Everything the item uses, what it shares with other items included</summary>
        public long size;
        /// <summary>Triangles of the model at full detail (LOD 0)</summary>
        public int triangles;
        /// <summary>The kinds of problem the item has, and the worst of them</summary>
        public readonly List<string> problems = new List<string>();
        public Severity worst = Severity.Tip;
        internal HashSet<Object> uses = new HashSet<Object>();
    }

    public class AssetInfo
    {
        public Object asset;
        public Kind kind;
        public string detail;
        public long size;
    }

    public class LastBuild
    {
        /// <summary>Everything the Workshop upload sends: bundles, index.xml and cover</summary>
        public long size;
        public bool shared;
        public DateTime time;
    }

    public string bundleName;
    /// <summary>False when the scan stopped at an error: the items after it aren't listed</summary>
    public bool scanCompleted;
    public long totalSize;
    public readonly long[] sizeByKind = new long[Enum.GetValues(typeof(Kind)).Length];
    public readonly List<Finding> findings = new List<Finding>();
    public readonly List<Item> items = new List<Item>();
    /// <summary>The assets in the mod, largest first</summary>
    public readonly List<AssetInfo> assets = new List<AssetInfo>();
    public LastBuild lastBuild;

    /// <summary>How many problems of this severity (assets or objects, not kinds of problem)</summary>
    public int Count(Severity severity)
    {
        return findings.Where(f => f.severity == severity).Sum(f => f.entries.Count);
    }

    /// <summary>
    /// Checks what the bundle contains, after the scan of the Mod Compiler registered its items in xml.
    /// scanIssues are the problems the scan found.
    /// </summary>
    public static ModContentReport Create(string bundleName, XmlParsingResult xml, IEnumerable<Issue> scanIssues, bool scanCompleted)
    {
        var report = new ModContentReport { bundleName = bundleName, scanCompleted = scanCompleted, lastBuild = ReadLastBuild(bundleName) };
        try
        {
            EditorUtility.DisplayProgressBar("Mod Compiler", "Checking the contents of " + bundleName + "...", 0.5f);
            report.Analyze(xml, scanIssues);
        }
        finally
        {
            EditorUtility.ClearProgressBar();
        }
        return report;
    }

    /// <summary>The files of the last build of the mod, as the Workshop upload sends them; null if it was never built</summary>
    public static LastBuild ReadLastBuild(string bundleName)
    {
        string modFolder = Path.Combine(ModUtils.GetDocumentPath, bundleName);
        string bundleFolder = Path.Combine(modFolder, bundleName);
        if (!Directory.Exists(bundleFolder))
            return null;
        FileInfo[] built = new DirectoryInfo(bundleFolder).GetFiles("*", SearchOption.AllDirectories);
        if (built.Length == 0)
            return null;
        return new LastBuild
        {
            size = new DirectoryInfo(modFolder).GetFiles("*", SearchOption.AllDirectories).Sum(f => f.Length),
            shared = Directory.Exists(Path.Combine(bundleFolder, ModSharedBuild.SHARED_FOLDER)),
            time = built.Max(f => f.LastWriteTime)
        };
    }

    void Analyze(XmlParsingResult xml, IEnumerable<Issue> scanIssues)
    {
        string[] paths = AssetDatabase.GetAssetPathsFromAssetBundle(bundleName);
        string[] scenes = paths.Where(IsScene).ToArray();
        //what the bundle contains (scenes through the assets they use) and what that uses, as the build collects it
        Object[] roots = paths.Where(p => !IsScene(p))
            .Concat(scenes.SelectMany(s => AssetDatabase.GetDependencies(s, true)).Where(p => !IsScene(p)))
            .Distinct()
            .SelectMany(AssetDatabase.LoadAllAssetsAtPath)
            .Where(o => o != null)
            .ToArray();
        Object[] dependencies = EditorUtility.CollectDependencies(roots).Where(o => o != null).Distinct()
            .OrderBy(o => AssetDatabase.GetAssetPath(o), StringComparer.Ordinal).ThenBy(o => o.name, StringComparer.Ordinal)
            .ToArray();

        var infos = new Dictionary<Object, AssetInfo>();
        foreach (Object o in dependencies)
        {
            AssetInfo info = Measure(o);
            if (info == null || info.size <= 0)
                continue;
            infos[o] = info;
            totalSize += info.size;
            sizeByKind[(int)info.kind] += info.size;
        }
        assets.AddRange(infos.Values.OrderByDescending(i => i.size).ThenBy(i => AssetDatabase.GetAssetPath(i.asset)).ThenBy(i => i.asset.name));

        ListItems(paths, xml, infos);

        //textures the game reads or uses as they are: LUTs and crosshairs, terrain layers, terrain details
        var gameTextures = new HashSet<Object>(EditorUtility.CollectDependencies(
            roots.Where(o => o is TextureDetails || o is TerrainLayer || (o is GameObject go && go.tag == "TerrainDetail")).ToArray()).OfType<Texture>());

        CheckMaterials(dependencies);
        CheckSharedLayout(dependencies, scenes);
        CheckTextures(assets.Where(i => i.kind == Kind.Textures && !gameTextures.Contains(i.asset)));
        CheckSounds(assets.Where(i => i.kind == Kind.Sounds));
        CheckMissingScripts(dependencies);
        CheckLods();

        foreach (var group in scanIssues.GroupBy(i => (i.severity, i.title)))
        {
            var finding = new Finding { severity = group.Key.severity, title = group.Key.title, fix = group.First().fix, fromScan = true };
            foreach (Issue issue in group)
                finding.entries.Add(new Entry(issue.context, issue.message));
            findings.Add(finding);
        }

        //errors first, then what the scan found, then what saves the most
        findings.RemoveAll(f => f.entries.Count == 0);
        findings.Sort((a, b) => a.severity != b.severity ? a.severity.CompareTo(b.severity)
            : a.fromScan != b.fromScan ? b.fromScan.CompareTo(a.fromScan)
            : b.saving != a.saving ? b.saving.CompareTo(a.saving)
            : b.entries.Count.CompareTo(a.entries.Count));
        foreach (Finding finding in findings)
            finding.expanded = finding.severity == Severity.Error;

        //the problems of each item
        foreach (Finding finding in findings)
            foreach (Entry entry in finding.entries)
                foreach (Item item in items)
                    if (entry.subject != null && (item.asset == entry.subject || item.uses.Contains(entry.subject)) && !item.problems.Contains(finding.title))
                    {
                        if (item.problems.Count == 0 || finding.severity < item.worst)
                            item.worst = finding.severity;
                        item.problems.Add(finding.title);
                    }
    }

    static bool IsScene(string path)
    {
        return path.EndsWith(".unity", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>The size of an asset the mod contains; null for what isn't one (components, shaders, scripts, Unity built-in or in another bundle)</summary>
    AssetInfo Measure(Object o)
    {
        if (o is GameObject || o is Component || o is Shader || o is ComputeShader || o is MonoScript)
            return null;
        string path = AssetDatabase.GetAssetPath(o);
        if (!ModSharedBuild.IsProjectAsset(path))
            return null;
        string bundle = AssetDatabase.GetImplicitAssetBundleName(path);
        if (!string.IsNullOrEmpty(bundle) && bundle != bundleName)
            return null;

        var info = new AssetInfo { asset = o };
        switch (o)
        {
            case Texture2D texture:
                info.kind = Kind.Textures;
                info.size = TextureSize(texture, 1, out info.detail);
                break;
            case Cubemap cubemap:
                info.kind = Kind.Textures;
                info.size = TextureSize(cubemap, 6, out info.detail);
                break;
            case Texture texture:
                info.kind = Kind.Textures;
                info.size = Profiler.GetRuntimeMemorySizeLong(texture);
                info.detail = texture.width + "x" + texture.height + " " + texture.GetType().Name;
                break;
            case Mesh mesh:
                info.kind = Kind.Meshes;
                info.size = MeshSize(mesh);
                info.detail = Number(Triangles(mesh)) + " triangles";
                break;
            case AudioClip clip:
                info.kind = Kind.Sounds;
                info.size = SoundSize(clip, path, out info.detail);
                break;
            case AnimationClip clip:
                info.kind = Kind.Animations;
                info.size = Profiler.GetRuntimeMemorySizeLong(clip);
                info.detail = Seconds(clip.length);
                break;
            default:
                info.kind = Kind.Other;
                info.size = Profiler.GetRuntimeMemorySizeLong(o);
                info.detail = o.GetType().Name;
                break;
        }
        return info;
    }

    void ListItems(string[] paths, XmlParsingResult xml, Dictionary<Object, AssetInfo> infos)
    {
        //the scan registers each item with the name of its asset
        var byName = new Dictionary<string, Queue<Object>>();
        foreach (string path in paths)
        {
            Object main = AssetDatabase.LoadMainAssetAtPath(path);
            if (main == null)
                continue;
            if (!byName.TryGetValue(main.name, out Queue<Object> queue))
                byName[main.name] = queue = new Queue<Object>();
            queue.Enqueue(main);
        }

        for (int i = 0; i < xml.prefab_name.Count; i++)
        {
            var item = new Item { name = xml.prefab_name[i], type = xml.prefab_prop_type[i] };
            if (byName.TryGetValue(item.name, out Queue<Object> queue) && queue.Count > 0)
            {
                item.asset = queue.Dequeue();
                item.uses = new HashSet<Object>(EditorUtility.CollectDependencies(new[] { item.asset }).Where(o => o != null));
                item.size = item.uses.Where(infos.ContainsKey).Sum(o => infos[o].size);
                if (item.asset is GameObject go)
                    item.triangles = Triangles(go);
            }
            items.Add(item);
        }
    }

    Finding Add(Severity severity, string title, string fix, string savingOf = null)
    {
        var finding = new Finding { severity = severity, title = title, fix = fix, savingOf = savingOf };
        findings.Add(finding);
        return finding;
    }

    void CheckMaterials(Object[] dependencies)
    {
        Finding pink = Add(Severity.Error, "Materials that show pink in game",
            "Give them a URP shader (Universal Render Pipeline/Lit, Simple Lit, Unlit...) or an ER2 shader.");
        foreach (Material material in dependencies.OfType<Material>())
        {
            string problem = MaterialProblem(material);
            if (problem != null)
                pink.entries.Add(MaterialEntry(material, problem));
        }
    }

    static string MaterialProblem(Material material)
    {
        Shader shader = material.shader;
        if (shader == null || shader.name == "Hidden/InternalErrorShader")
            return "its shader is missing";
        if (ShaderUtil.ShaderHasError(shader))
            return "its shader '" + shader.name + "' has errors";
        //the project's own shaders can use passes of the game's renderer: only the Unity built-in ones are checked
        if (!ModSharedBuild.IsProjectAsset(AssetDatabase.GetAssetPath(shader)) && !HasUrpPass(shader))
            return "it uses '" + shader.name + "', a shader of Unity's old render pipeline";
        return null;
    }

    static bool HasUrpPass(Shader shader)
    {
        var lightMode = new ShaderTagId("LightMode");
        for (int pass = 0; pass < shader.passCount; pass++)
        {
            string mode = shader.FindPassTagValue(pass, lightMode).name;
            if (string.IsNullOrEmpty(mode) || URP_LIGHT_MODES.Contains(mode))
                return true;
        }
        return false;
    }

    /// <summary>A material of the mod, or for a Unity built-in one (Default-Material) the items that use it</summary>
    Entry MaterialEntry(Material material, string problem)
    {
        string name = "'" + material.name + "': " + problem;
        if (ModSharedBuild.IsProjectAsset(AssetDatabase.GetAssetPath(material)))
            return new Entry(material, name);
        Item[] users = items.Where(i => i.uses.Contains(material)).ToArray();
        if (users.Length == 0)
            return new Entry(null, name, material);
        return new Entry(users[0].asset, name + " (Unity built-in material, used by " + string.Join(", ", users.Take(5).Select(i => i.name)) + (users.Length > 5 ? "..." : "") + ")", material);
    }

    void CheckSharedLayout(Object[] dependencies, string[] scenes)
    {
        Finding copies = Add(Severity.Warning, "Built as three copies, one per platform",
            "Players download all three. Give these materials a URP or ER2 shader, and keep scenes out of the mod, so it's built once for all platforms.",
            "download");
        foreach (string scene in scenes)
            copies.entries.Add(new Entry(AssetDatabase.LoadMainAssetAtPath(scene), "'" + Path.GetFileNameWithoutExtension(scene) + "' is a scene"));

        var builtinShaders = new HashSet<Object>(ModSharedBuild.FindBuiltinShaders(dependencies));
        var fromMaterials = new HashSet<Object>();
        foreach (Material material in dependencies.OfType<Material>())
            if (material.shader != null && builtinShaders.Contains(material.shader))
            {
                fromMaterials.Add(material.shader);
                copies.entries.Add(MaterialEntry(material, "it uses the Unity built-in shader '" + material.shader.name + "'"));
            }
        //the fallbacks of those shaders go with them
        fromMaterials.UnionWith(EditorUtility.CollectDependencies(fromMaterials.ToArray()));
        foreach (Object shader in builtinShaders.Where(s => !fromMaterials.Contains(s)))
            copies.entries.Add(new Entry(null, "the Unity built-in shader '" + shader.name + "', used by a script or a shader of the mod"));

        if (copies.entries.Count > 0)
            //two of the three copies: measured on the last build, if it was built that way
            copies.saving = lastBuild != null && !lastBuild.shared ? lastBuild.size * 2 / 3 : totalSize * 2;
    }

    void CheckTextures(IEnumerable<AssetInfo> textures)
    {
        Finding uncompressed = Add(Severity.Warning, "Uncompressed textures",
            "In the texture's import settings set Compression to Normal Quality (High Quality for normal maps you want sharper), and remove any 'PC, Mac & Linux Standalone' override with an uncompressed format.",
            "download and memory");
        Finding readable = Add(Severity.Warning, "Textures with Read/Write on",
            "Untick Read/Write in the texture's import settings: the game doesn't read these textures, and Read/Write keeps a second copy of each in memory.",
            "memory");

        foreach (AssetInfo info in textures)
        {
            var texture = (Texture)info.asset;
            if (!(AssetImporter.GetAtPath(AssetDatabase.GetAssetPath(texture)) is TextureImporter importer))
                continue;

            if (!GraphicsFormatUtility.IsCompressedFormat(texture.graphicsFormat) && (texture is Texture2D || texture is Cubemap))
            {
                long compressed = CompressedTextureSize(texture, importer);
                if (info.size - compressed >= MIN_TEXTURE_SAVING)
                {
                    string text = "'" + texture.name + "' " + info.detail + ": " + Size(info.size) + ", about " + Size(compressed) + " compressed";
                    if (texture.width % 4 != 0 || texture.height % 4 != 0)
                        text += ". Unity can only compress sizes that are multiples of 4: resize it (a power of two is best)";
                    uncompressed.entries.Add(new Entry(texture, text));
                    uncompressed.saving += info.size - compressed;
                }
            }

            if (importer.isReadable && info.size >= MIN_TEXTURE_SAVING)
            {
                readable.entries.Add(new Entry(texture, "'" + texture.name + "' " + info.detail + ": " + Size(info.size) + " more in memory"));
                readable.saving += info.size;
            }
        }
    }

    void CheckSounds(IEnumerable<AssetInfo> sounds)
    {
        Finding pcm = Add(Severity.Warning, "Uncompressed sounds",
            "In the sound's import settings set Compression Format to Vorbis: at Quality 50-70 it sounds the same in game.",
            "download");
        Finding decompressed = Add(Severity.Warning, "Long sounds decompressed when loaded",
            "In the sound's import settings set Load Type to Compressed In Memory: they stay small in memory, for a little CPU when they play.",
            "memory");

        foreach (AssetInfo info in sounds)
        {
            var clip = (AudioClip)info.asset;
            if (!(AssetImporter.GetAtPath(AssetDatabase.GetAssetPath(clip)) is AudioImporter importer))
                continue;
            AudioImporterSampleSettings settings = SampleSettings(importer);
            long pcmSize = PcmSize(clip);
            if (settings.compressionFormat == AudioCompressionFormat.PCM && pcmSize >= MIN_PCM_SOUND)
            {
                long vorbis = pcmSize / 7;
                pcm.entries.Add(new Entry(clip, "'" + clip.name + "' " + info.detail + ": " + Size(info.size) + ", about " + Size(vorbis) + " as Vorbis"));
                pcm.saving += Math.Max(0, info.size - vorbis);
            }
            else if (settings.loadType == AudioClipLoadType.DecompressOnLoad && settings.compressionFormat != AudioCompressionFormat.PCM && pcmSize >= MIN_DECOMPRESSED_SOUND)
            {
                decompressed.entries.Add(new Entry(clip, "'" + clip.name + "' " + info.detail + ": " + Size(pcmSize) + " in memory once loaded, " + Size(info.size) + " if it stays compressed"));
                decompressed.saving += Math.Max(0, pcmSize - info.size);
            }
        }
    }

    void CheckMissingScripts(Object[] dependencies)
    {
        Finding missing = Add(Severity.Warning, "Missing scripts",
            "Open these prefabs and remove the components named 'Missing (Mono Script)': the game can't load them.");
        foreach (var prefab in dependencies.OfType<GameObject>().GroupBy(go => go.transform.root.gameObject))
        {
            int count = prefab.Sum(GameObjectUtility.GetMonoBehavioursWithMissingScriptCount);
            if (count > 0)
                missing.entries.Add(new Entry(prefab.Key, "'" + prefab.Key.name + "': " + count + (count == 1 ? " missing script" : " missing scripts")));
        }
    }

    void CheckLods()
    {
        Finding lods = Add(Severity.Tip, "Detailed models without LODs",
            "Add a LOD Group to the root of the prefab, with lighter models for the distance: without it the full model is drawn even when it's a few pixels on screen.");
        foreach (Item item in items.OrderByDescending(i => i.triangles))
        {
            if (!(item.asset is GameObject go) || item.triangles < MIN_TRIANGLES_FOR_LOD || !LOD_TYPES.Contains(item.type))
                continue;
            //vehicles: the game reads the LODs (and where bullet holes go) from a LOD Group on the root
            bool hasLods = item.type == ModPropType.vehicles ? go.GetComponent<LODGroup>() != null : go.GetComponentInChildren<LODGroup>(true) != null;
            if (!hasLods)
                lods.entries.Add(new Entry(go, "'" + item.name + "': " + Number(item.triangles) + " triangles" + (item.type == ModPropType.vehicles ? ", no LOD Group on the root" : "")));
        }
    }

    // ---------------- SIZES ----------------

    /// <summary>The texture data as the mod is built: at most BUILD_MAX_TEXTURE_SIZE, with its mipmaps</summary>
    static long TextureSize(Texture texture, int faces, out string detail)
    {
        BuildDimensions(texture, out int width, out int height, out int mips);
        long size = DataSize(width, height, mips, texture.graphicsFormat) * faces;
        string format = texture is Texture2D t2 ? t2.format.ToString() : texture is Cubemap cube ? cube.format.ToString() : texture.graphicsFormat.ToString();
        detail = (width != texture.width || height != texture.height
            ? texture.width + "x" + texture.height + " (built at " + width + "x" + height + ")"
            : width + "x" + height) + " " + format;
        return size > 0 ? size : Profiler.GetRuntimeMemorySizeLong(texture);
    }

    static void BuildDimensions(Texture texture, out int width, out int height, out int mips)
    {
        width = texture.width;
        height = texture.height;
        int max = Mathf.Max(width, height);
        if (max > BUILD_MAX_TEXTURE_SIZE)
        {
            float scale = (float)BUILD_MAX_TEXTURE_SIZE / max;
            width = Mathf.Max(1, Mathf.RoundToInt(width * scale));
            height = Mathf.Max(1, Mathf.RoundToInt(height * scale));
        }
        mips = texture.mipmapCount > 1 ? (int)Math.Floor(Math.Log(Mathf.Max(width, height), 2)) + 1 : 1;
    }

    static long DataSize(int width, int height, int mips, GraphicsFormat format)
    {
        long size = 0;
        for (int mip = 0; mip < mips; mip++)
            size += GraphicsFormatUtility.ComputeMipmapSize(Mathf.Max(1, width >> mip), Mathf.Max(1, height >> mip), format);
        return size;
    }

    /// <summary>About what the texture would be compressed: 1 byte a pixel with alpha, for normal maps and HDR, half that otherwise</summary>
    static long CompressedTextureSize(Texture texture, TextureImporter importer)
    {
        BuildDimensions(texture, out int width, out int height, out int mips);
        bool alpha = importer.alphaSource == TextureImporterAlphaSource.FromGrayScale
            || (importer.alphaSource == TextureImporterAlphaSource.FromInput && importer.DoesSourceTextureHaveAlpha());
        bool hdr = GraphicsFormatUtility.IsIEEE754Format(texture.graphicsFormat);
        GraphicsFormat target = alpha || hdr || importer.textureType == TextureImporterType.NormalMap ? GraphicsFormat.RGBA_DXT5_UNorm : GraphicsFormat.RGBA_DXT1_UNorm;
        return DataSize(width, height, mips, target) * (texture is Cubemap ? 6 : 1);
    }

    /// <summary>Vertices and indices; an estimate, the build drops the vertex data no shader uses</summary>
    static long MeshSize(Mesh mesh)
    {
        long size = 0;
        for (int stream = 0; stream < mesh.vertexBufferCount; stream++)
            size += (long)mesh.GetVertexBufferStride(stream) * mesh.vertexCount;
        long indices = 0;
        for (int sub = 0; sub < mesh.subMeshCount; sub++)
            indices += mesh.GetIndexCount(sub);
        return size + indices * (mesh.indexFormat == IndexFormat.UInt32 ? 4 : 2);
    }

    static int Triangles(Mesh mesh)
    {
        long triangles = 0;
        for (int sub = 0; sub < mesh.subMeshCount; sub++)
            if (mesh.GetTopology(sub) == MeshTopology.Triangles)
                triangles += mesh.GetIndexCount(sub) / 3;
        return (int)triangles;
    }

    /// <summary>The triangles the prefab draws at full detail: its renderers but those only in the farther LODs</summary>
    static int Triangles(GameObject prefab)
    {
        var lod0 = new HashSet<Renderer>();
        var farther = new HashSet<Renderer>();
        foreach (LODGroup group in prefab.GetComponentsInChildren<LODGroup>(true))
        {
            LOD[] levels = group.GetLODs();
            for (int i = 0; i < levels.Length; i++)
                foreach (Renderer renderer in levels[i].renderers)
                    if (renderer != null)
                        (i == 0 ? lod0 : farther).Add(renderer);
        }

        long triangles = 0;
        foreach (Renderer renderer in prefab.GetComponentsInChildren<Renderer>(true))
        {
            if (farther.Contains(renderer) && !lod0.Contains(renderer))
                continue;
            Mesh mesh = null;
            if (renderer is SkinnedMeshRenderer skinned)
                mesh = skinned.sharedMesh;
            else if (renderer is MeshRenderer && renderer.TryGetComponent(out MeshFilter filter))
                mesh = filter.sharedMesh;
            if (mesh != null)
                triangles += Triangles(mesh);
        }
        return (int)Math.Min(triangles, int.MaxValue);
    }

    /// <summary>The imported sound, as the mod contains it</summary>
    static long SoundSize(AudioClip clip, string path, out string detail)
    {
        AudioImporterSampleSettings settings = default;
        var importer = AssetImporter.GetAtPath(path) as AudioImporter;
        if (importer != null)
            settings = SampleSettings(importer);
        string channels = clip.channels == 1 ? "mono" : clip.channels == 2 ? "stereo" : clip.channels + " channels";
        detail = Seconds(clip.length) + " " + channels + (importer != null ? ", " + settings.compressionFormat : "");

        long size = ImportedSize(path);
        if (size > 0)
            return size;
        //without the imported file: about what each format makes of the samples
        long pcmSize = PcmSize(clip);
        if (importer == null || settings.compressionFormat == AudioCompressionFormat.PCM)
            return pcmSize;
        return settings.compressionFormat == AudioCompressionFormat.ADPCM ? pcmSize * 2 / 7 : pcmSize / 7;
    }

    static AudioImporterSampleSettings SampleSettings(AudioImporter importer)
    {
        return importer.ContainsSampleSettingsOverride("Standalone") ? importer.GetOverrideSampleSettings("Standalone") : importer.defaultSampleSettings;
    }

    /// <summary>The samples at 16 bits, as a sound decompressed in memory takes them</summary>
    static long PcmSize(AudioClip clip)
    {
        return (long)clip.samples * clip.channels * 2;
    }

    /// <summary>The size of the files the import of the asset made, 0 if they aren't there</summary>
    static long ImportedSize(string path)
    {
        try
        {
            ArtifactID id = AssetDatabaseExperimental.LookupArtifact(new ArtifactKey(new GUID(AssetDatabase.AssetPathToGUID(path))));
            if (id.isValid && AssetDatabaseExperimental.GetArtifactPaths(id, out string[] files) && files != null)
                return files.Where(File.Exists).Sum(f => new FileInfo(f).Length);
        }
        catch (Exception)
        {
            //an estimate then
        }
        return 0;
    }

    public static string Size(long bytes)
    {
        return EditorUtility.FormatBytes(bytes);
    }

    //numbers as the rest of the window writes them (English), whatever the language of the system
    public static string Number(int value)
    {
        return value.ToString("N0", CultureInfo.InvariantCulture);
    }

    static string Seconds(float seconds)
    {
        return seconds.ToString(seconds < 10 ? "0.##" : "0.#", CultureInfo.InvariantCulture) + " s";
    }

    // ---------------- TEXT ----------------

    /// <summary>The whole report as text, to paste in a message or a file</summary>
    public string ToText()
    {
        var text = new StringBuilder();
        text.AppendLine("Mod '" + bundleName + "': contents report");
        text.AppendLine("Estimated size: " + Size(totalSize) + " (" + string.Join(", ", Enum.GetValues(typeof(Kind)).Cast<Kind>()
            .Where(k => sizeByKind[(int)k] > 0).Select(k => k + " " + Size(sizeByKind[(int)k]))) + ")");
        text.AppendLine(lastBuild == null ? "Not built yet"
            : "Last build: " + Size(lastBuild.size) + " on disk, " + (lastBuild.shared ? "one copy for all platforms" : "a copy for each platform") + ", " + lastBuild.time.ToString("d MMM yyyy HH:mm", CultureInfo.InvariantCulture));
        if (!scanCompleted)
            text.AppendLine("The scan stopped at an error: the items after it aren't listed.");

        text.AppendLine();
        text.AppendLine(findings.Count == 0 ? "No problems found." : "PROBLEMS");
        foreach (Finding finding in findings)
        {
            text.AppendLine("[" + finding.severity + "] " + finding.title + " (" + finding.entries.Count + ")"
                + (finding.saving > 0 ? " - fixing them saves about " + Size(finding.saving) + " of " + finding.savingOf : ""));
            text.AppendLine("  Fix: " + finding.fix);
            foreach (Entry entry in finding.entries)
                text.AppendLine("  - " + entry.text + (entry.asset != null && AssetDatabase.Contains(entry.asset) ? "  <" + AssetDatabase.GetAssetPath(entry.asset) + ">" : ""));
        }

        text.AppendLine();
        text.AppendLine("ITEMS (" + items.Count + ")");
        foreach (Item item in items.OrderByDescending(i => i.size))
            text.AppendLine("  " + item.name + " | " + item.type + " | " + Size(item.size)
                + (item.triangles > 0 ? " | " + Number(item.triangles) + " triangles" : "")
                + (item.problems.Count > 0 ? " | problems: " + string.Join(", ", item.problems) : ""));

        text.AppendLine();
        text.AppendLine("LARGEST ASSETS");
        foreach (AssetInfo info in assets.Where(i => i.asset != null).Take(30))
            text.AppendLine("  " + Size(info.size) + " | " + info.kind + " | " + info.asset.name + " | " + info.detail + "  <" + AssetDatabase.GetAssetPath(info.asset) + ">");
        return text.ToString();
    }
}
#endif
