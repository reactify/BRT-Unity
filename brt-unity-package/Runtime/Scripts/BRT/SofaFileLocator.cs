namespace BRT
{
    using System.IO;
    using UnityEngine;
#if UNITY_ANDROID && !UNITY_EDITOR
    using UnityEngine.Networking;
#endif

    /// <summary>
    /// Finds a SofaFile on disk for the native plugin. In the editor that's the imported file
    /// itself. A build has copies of the files it uses in StreamingAssets/BRT, named by content
    /// (made by the package's build step); on Android, where StreamingAssets are inside the APK,
    /// they're copied out to persistentDataPath first.
    /// </summary>
    public static class SofaFileLocator
    {
        /// <summary>The folder in StreamingAssets that builds copy SOFA files into.</summary>
        public const string StreamingFolder = "BRT";

        /// <summary>The name a file's copy has: its content hash, so a changed file gets a new copy.</summary>
        public static string CopyName(SofaFile file) => file.ContentHash + ".sofa";

        /// <summary>A path the native plugin can open, or false with the reason.</summary>
        public static bool TryGetPath(SofaFile file, out string path, out string error)
        {
            path = null;
            error = null;
            if (file == null)
            {
                error = "No file.";
                return false;
            }

#if UNITY_EDITOR
            string assetPath = UnityEditor.AssetDatabase.GetAssetPath(file);
            if (string.IsNullOrEmpty(assetPath))
            {
                error = $"'{file.name}' isn't an imported SOFA file.";
                return false;
            }

            // Resolves Packages/ paths to where the package is on disk
            path = Path.GetFullPath(assetPath);
            if (File.Exists(path))
                return true;
            error = $"'{assetPath}' isn't on disk.";
            return false;
#else
            if (string.IsNullOrEmpty(file.ContentHash))
            {
                error = $"'{file.name}' was imported by an older version of the package. Reimport it.";
                return false;
            }

            string copy = Path.Combine(Application.streamingAssetsPath, StreamingFolder, CopyName(file));
#if UNITY_ANDROID
            path = Path.Combine(Application.persistentDataPath, StreamingFolder, CopyName(file));
            if (File.Exists(path))
                return true;

            using (var request = UnityWebRequest.Get(copy))
            {
                var operation = request.SendWebRequest();
                while (!operation.isDone) { }

                if (request.result != UnityWebRequest.Result.Success)
                {
                    error = $"'{file.name}' wasn't included in the build ({request.error}).";
                    return false;
                }

                try
                {
                    Directory.CreateDirectory(Path.GetDirectoryName(path));
                    // Written under another name first, so an interrupted copy is never used
                    string partial = path + ".partial";
                    File.WriteAllBytes(partial, request.downloadHandler.data);
                    File.Move(partial, path);
                }
                catch (System.Exception e)
                {
                    error = $"Could not copy '{file.name}' out of the APK: {e.Message}";
                    return false;
                }
            }
            return true;
#else
            path = copy;
            if (File.Exists(path))
                return true;
            error = $"'{file.name}' wasn't included in the build.";
            return false;
#endif
#endif
        }
    }
}
