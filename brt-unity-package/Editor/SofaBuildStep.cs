namespace BRT.Editor
{
    using System;
    using System.Collections.Generic;
    using System.IO;
    using System.Linq;
    using UnityEditor;
    using UnityEditor.Build;
    using UnityEditor.Build.Reporting;
    using UnityEngine;
    using UnityEngine.SceneManagement;

    /// <summary>
    /// Puts the SOFA files a build uses into it: those its scenes and Resources reference, plus
    /// every directivity. From a configuration, only the files its paths use (see
    /// BRTConfiguration.UsedFiles), not choices kept for paths that don't use them. They're copied into StreamingAssets/BRT under their content hash (see
    /// SofaFileLocator) and removed again when the build ends.
    /// </summary>
    internal class SofaBuildStep : IPreprocessBuildWithReport, IPostprocessBuildWithReport, IProcessSceneWithReport
    {
        private const string StreamingAssets = "Assets/StreamingAssets";
        private const string Folder = StreamingAssets + "/" + SofaFileLocator.StreamingFolder;

        // The copies and folders the last build made, so they can be removed even if it failed
        private const string Record = "Library/BRTBuildCopies.txt";

        public int callbackOrder => 0;

        public void OnPreprocessBuild(BuildReport report)
        {
            RemoveCopies();
            RefreshConfigurations();
            Copy(UsedFiles());
        }

        public void OnPostprocessBuild(BuildReport report) => RemoveCopies();

        // Scenes from older versions name their sources' directivities; converted as they're built.
        public void OnProcessScene(Scene scene, BuildReport report)
        {
            if (report == null)
                return;

            foreach (var root in scene.GetRootGameObjects())
                foreach (var source in root.GetComponentsInChildren<SpatializerSource>(true))
                    source.RefreshInEditor();
        }

        // A build that failed doesn't get OnPostprocessBuild
        [InitializeOnLoadMethod]
        private static void RemoveCopiesOfFailedBuild()
        {
            if (!BuildPipeline.isBuildingPlayer)
                EditorApplication.delayCall += RemoveCopies;
        }

        // Converts files older configurations name, and lists versions added since they were saved.
        private static void RefreshConfigurations()
        {
            bool saved = false;
            foreach (var path in AssetDatabase.FindAssets("t:" + nameof(BRTConfiguration)).Select(AssetDatabase.GUIDToAssetPath).Distinct())
            {
                var config = AssetDatabase.LoadAssetAtPath<BRTConfiguration>(path);
                if (config == null || !config.RefreshFilesInEditor())
                    continue;
                EditorUtility.SetDirty(config);
                saved = true;
            }
            if (saved)
                AssetDatabase.SaveAssets();
        }

        private static List<SofaFile> UsedFiles()
        {
            var roots = EditorBuildSettings.scenes.Where(s => s.enabled).Select(s => s.path)
                .Concat(AssetDatabase.GetAllAssetPaths().Where(InResources));

            // Follows references from the roots, but takes a configuration's used files rather
            // than everything it references.
            var files = new List<SofaFile>();
            var seen = new HashSet<string>();
            var pending = new Queue<string>(roots);
            while (pending.Count > 0)
            {
                string path = pending.Dequeue();
                if (!seen.Add(path))
                    continue;

                if (path.EndsWith(".sofa", StringComparison.OrdinalIgnoreCase))
                    files.Add(AssetDatabase.LoadAssetAtPath<SofaFile>(path));
                else if (AssetDatabase.GetMainAssetTypeAtPath(path) == typeof(BRTConfiguration))
                    files.AddRange(AssetDatabase.LoadAssetAtPath<BRTConfiguration>(path).UsedFiles());
                else
                    foreach (var dependency in AssetDatabase.GetDependencies(path, false))
                        pending.Enqueue(dependency);
            }

            // Directivities named by older scenes are only converted as the scene is built, after this
            return files
                .Concat(SofaLibrary.OfType(BRTResourceType.Directivity))
                .Where(f => f != null)
                .Distinct()
                .ToList();
        }

        // In a Resources folder, so in every build
        private static bool InResources(string path) =>
            path.Contains("/Resources/") && !path.Contains("/Editor/") && !AssetDatabase.IsValidFolder(path);

        private static void Copy(List<SofaFile> files)
        {
            if (files.Count == 0)
                return;

            var made = new List<string>();
            foreach (var folder in new[] { StreamingAssets, Folder })
                if (!Directory.Exists(folder))
                {
                    Directory.CreateDirectory(folder);
                    made.Add(folder);
                }

            long bytes = 0;
            foreach (var file in files)
            {
                string destination = Folder + "/" + SofaFileLocator.CopyName(file);
                if (File.Exists(destination))
                    continue;
                File.Copy(Path.GetFullPath(AssetDatabase.GetAssetPath(file)), destination);
                made.Add(destination);
                bytes += new FileInfo(destination).Length;
            }

            File.WriteAllLines(Record, made);
            Debug.Log($"[BRT] Added {files.Count} SOFA files ({bytes / (1024f * 1024f):0.#} MB) to the build:\n" +
                      string.Join("\n", files.Select(AssetDatabase.GetAssetPath).OrderBy(p => p)));
        }

        private static void RemoveCopies()
        {
            if (!File.Exists(Record))
                return;

            // Files first, then the folders, deepest first, if nothing else was put in them
            var made = File.ReadAllLines(Record);
            foreach (var path in made.Where(File.Exists))
                Delete(path);
            foreach (var folder in made.Where(Directory.Exists).OrderByDescending(p => p.Length))
                if (!Directory.EnumerateFileSystemEntries(folder).Any())
                {
                    Directory.Delete(folder);
                    Delete(folder + ".meta");
                }

            File.Delete(Record);
            AssetDatabase.Refresh();
        }

        private static void Delete(string path)
        {
            if (File.Exists(path))
                File.Delete(path);
            if (File.Exists(path + ".meta"))
                File.Delete(path + ".meta");
        }
    }
}
