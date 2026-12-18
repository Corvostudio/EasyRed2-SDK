#if UNITY_EDITOR && UNITY_STANDALONE
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEngine;
using Object = UnityEngine.Object;

/// <summary>
/// Builds a mod in the shared layout (SDK 1.31+): one bundle with everything but the shaders, the same file for
/// Windows, Linux and Mac, and the shaders in a small bundle per platform:
///   [mod folder]/[bundle]/Shared/[bundle]
///   [mod folder]/[bundle]/StandaloneWindows64/[bundle]_shaders   (and StandaloneLinux64, StandaloneOSX)
/// Players download the mod content once instead of three times. The game loads the shader bundle of its platform
/// before the shared bundle, and Unity links the materials to those shaders by bundle name.
/// Mods this can't work for (scenes, Unity built-in shaders) are built the old way, one full bundle per platform.
/// </summary>
public static class ModSharedBuild
{
    public const string SHARED_FOLDER = "Shared";
    public const string SHADERS_SUFFIX = "_shaders";
    //the shared bundle comes from the first build
    static readonly BuildTarget[] TARGETS = { BuildTarget.StandaloneWindows64, BuildTarget.StandaloneLinux64, BuildTarget.StandaloneOSX };

    /// <summary>
    /// Builds the bundle in the shared layout into modFolder/bundleName. stagingFolder keeps the build output of each
    /// platform between builds (incremental builds); it must be outside modFolder, which is uploaded.
    /// Returns false, with the reason, when the mod must be built the old way.
    /// </summary>
    public static bool TryBuild(string bundleName, string[] assetPaths, string modFolder, string stagingFolder, out string reason)
    {
        reason = null;
        if (assetPaths.Any(p => p.EndsWith(".unity", StringComparison.OrdinalIgnoreCase)))
        {
            reason = "the bundle contains scenes";
            return false;
        }

        //what the bundle contains and references, as the build collects it
        Object[] dependencies = EditorUtility.CollectDependencies(assetPaths.SelectMany(AssetDatabase.LoadAllAssetsAtPath).Where(o => o != null).ToArray());
        Material[] materials = dependencies.OfType<Material>().Distinct().ToArray();
        //shaders and compute shaders are compiled for the graphics APIs of each platform: they go in the bundle of each platform
        Object[] modShaders = dependencies.Where(o => (o is Shader || o is ComputeShader) && IsProjectAsset(AssetDatabase.GetAssetPath(o))).Distinct().ToArray();

        string[] builtinShaders = FindBuiltinShaders(dependencies).Select(o => o.name).Distinct().ToArray();
        if (builtinShaders.Length > 0)
        {
            reason = "it uses Unity built-in shaders (" + string.Join(", ", builtinShaders) + ")";
            return false;
        }

        string[] shaderPaths = modShaders.Select(AssetDatabase.GetAssetPath).Distinct().OrderBy(p => p, StringComparer.Ordinal).ToArray();
        string[] contentPaths = assetPaths.Except(shaderPaths).ToArray();
        if (contentPaths.Length == 0)
        {
            reason = "the bundle contains only shaders";
            return false;
        }

        string materialCopiesPath = null;
        try
        {
            var builds = new List<AssetBundleBuild> { new AssetBundleBuild { assetBundleName = bundleName, assetNames = contentPaths } };
            if (shaderPaths.Length > 0)
            {
                //Unity keeps the shader variants (shader_feature keywords, instancing) that the materials in the same bundle use:
                //copies of the mod materials go with the shaders, so their bundles keep the variants a full bundle has
                materialCopiesPath = SaveMaterialCopies(bundleName, materials);
                builds.Add(new AssetBundleBuild
                {
                    assetBundleName = bundleName + SHADERS_SUFFIX,
                    assetNames = materialCopiesPath != null ? shaderPaths.Append(materialCopiesPath).ToArray() : shaderPaths
                });
            }

            //the bundle of the first platform goes to all of them, the shaders of each platform to that one
            var files = new List<(string built, string copy)>();
            string bundleFolder = Path.Combine(modFolder, bundleName);
            for (int i = 0; i < TARGETS.Length; i++)
            {
                AssetBundleBuild[] targetBuilds = i == 0 ? builds.ToArray() : builds.Skip(1).ToArray();
                if (targetBuilds.Length == 0)
                    continue;
                string output = Path.Combine(stagingFolder, TARGETS[i].ToString());
                Directory.CreateDirectory(output);
                if (BuildPipeline.BuildAssetBundles(output, targetBuilds, BuildAssetBundleOptions.ChunkBasedCompression, TARGETS[i]) == null)
                {
                    reason = "the " + TARGETS[i] + " build failed";
                    return false;
                }
                if (i == 0)
                    files.Add((Path.Combine(output, bundleName), Path.Combine(bundleFolder, SHARED_FOLDER, bundleName)));
                if (builds.Count > 1)
                    files.Add((Path.Combine(output, bundleName + SHADERS_SUFFIX), Path.Combine(bundleFolder, TARGETS[i].ToString(), bundleName + SHADERS_SUFFIX)));
            }
            string missing = files.Select(f => f.built).FirstOrDefault(f => !File.Exists(f));
            if (missing != null)
            {
                reason = "the build did not make " + missing;
                return false;
            }

            //the mod folder gets only the files the game loads: those of the old layout go
            if (Directory.Exists(bundleFolder))
                Directory.Delete(bundleFolder, true);
            foreach (var (built, copy) in files)
            {
                Directory.CreateDirectory(Path.GetDirectoryName(copy));
                File.Copy(built, copy, true);
            }
        }
        catch (Exception e)
        {
            Debug.LogException(e);
            reason = "of an error in the shared build (" + e.Message + ")";
            return false;
        }
        finally
        {
            if (materialCopiesPath != null)
                AssetDatabase.DeleteAsset(materialCopiesPath);
        }

        Debug.Log("Mod '" + bundleName + "' built for all platforms in one bundle, with " + shaderPaths.Length + " shaders in a bundle per platform.");
        return true;
    }

    /// <summary>Removes the files of a shared layout build, before a build in the old layout: the game would load them instead.</summary>
    public static void RemoveSharedLayout(string modFolder, string bundleName)
    {
        string bundleFolder = Path.Combine(modFolder, bundleName);
        string shared = Path.Combine(bundleFolder, SHARED_FOLDER);
        if (Directory.Exists(shared))
            Directory.Delete(shared, true);
        foreach (BuildTarget target in TARGETS)
        {
            string shaders = Path.Combine(bundleFolder, target.ToString(), bundleName + SHADERS_SUFFIX);
            if (File.Exists(shaders))
                File.Delete(shaders);
        }
    }

    /// <summary>
    /// The Unity built-in shaders among the dependencies of a mod that keep it from the shared layout. They can't be assigned
    /// to a bundle: the build copies them into each bundle that uses them, compiled for that platform only. Those that only
    /// the mod shaders use (fallbacks) are fine: they go with them, in the shader bundle of each platform.
    /// </summary>
    public static Object[] FindBuiltinShaders(Object[] dependencies)
    {
        Object[] compiled = dependencies.Where(o => o is Shader || o is ComputeShader).Distinct().ToArray();
        Object[] modShaders = compiled.Where(o => IsProjectAsset(AssetDatabase.GetAssetPath(o))).ToArray();
        var usedByMaterials = new HashSet<Object>(dependencies.OfType<Material>().Select(m => m.shader).Where(s => s != null));
        var usedByModShaders = new HashSet<Object>(EditorUtility.CollectDependencies(modShaders));
        return compiled
            .Where(o => !IsProjectAsset(AssetDatabase.GetAssetPath(o)) && (usedByMaterials.Contains(o) || !usedByModShaders.Contains(o)))
            .ToArray();
    }

    /// <summary>An asset of the project (Assets or Packages), not one of Unity's built-in resources</summary>
    public static bool IsProjectAsset(string path)
    {
        return path.StartsWith("Assets/", StringComparison.Ordinal) || path.StartsWith("Packages/", StringComparison.Ordinal);
    }

    /// <summary>
    /// Copies of the materials without their textures (those would be copied into every shader bundle), saved in a
    /// temporary asset: returns its path, or null when there are no materials.
    /// The file is an .asset, not a .mat: URP resets the keywords of imported .mat files from their textures, which the
    /// copies don't have (a normal map keyword would go, and its variants with it)
    /// </summary>
    static string SaveMaterialCopies(string bundleName, Material[] materials)
    {
        Material[] copies = materials.Where(m => m.shader != null).Select(m =>
        {
            var copy = new Material(m) { name = m.name };
#if UNITY_2022_1_OR_NEWER
            copy.parent = null; // material variants (Unity 2022.1+): the copy must not reference the parent
#endif
            copy.enableInstancing = m.enableInstancing;
            foreach (string texture in copy.GetTexturePropertyNames())
                copy.SetTexture(texture, null);
            return copy;
        }).ToArray();
        if (copies.Length == 0)
            return null;

        string path = "Assets/" + bundleName.Replace('/', '_').Replace('\\', '_') + "_mod_shader_variants.asset";
        AssetDatabase.DeleteAsset(path);
        AssetDatabase.CreateAsset(copies[0], path);
        for (int i = 1; i < copies.Length; i++)
            AssetDatabase.AddObjectToAsset(copies[i], copies[0]);
        AssetDatabase.SaveAssetIfDirty(copies[0]);
        return path;
    }
}
#endif
