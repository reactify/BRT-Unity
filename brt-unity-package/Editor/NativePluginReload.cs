#if UNITY_EDITOR_OSX
using System;
using System.IO;
using System.Runtime.InteropServices;
using UnityEditor;
using UnityEngine;

namespace BRT.Editor
{
    /// <summary>
    /// Reloads the native plugin without restarting Unity, when it's a development build with the hot
    /// reload loader (the BRT_HOT_RELOAD CMake option): from BRT > Reload Native Plugin, and on its own
    /// when the plugin is rebuilt. Does nothing with the plugin as it's shipped.
    /// </summary>
    [InitializeOnLoad]
    internal static class NativePluginReload
    {
        private const string MenuPath = "BRT/Reload Native Plugin";
        private const string PluginName = "AudioPluginBRTUnity";

        [DllImport(PluginName)]
        private static extern IntPtr BRTHotReloadLibraryPath();

        [DllImport(PluginName)]
        [return: MarshalAs(UnmanagedType.I1)]
        private static extern bool BRTHotReload();

        // The library the loader loads, or null with the plugin as it's shipped
        private static readonly string LibraryPath;
        private static DateTime _built;          // the build last seen
        private static double _changedAt = -1;   // when it was first seen, while it's not loaded yet
        private static double _checkedAt;

        static NativePluginReload()
        {
            try
            {
                LibraryPath = Marshal.PtrToStringAnsi(BRTHotReloadLibraryPath());
            }
            catch (Exception e) when (e is EntryPointNotFoundException || e is DllNotFoundException)
            {
                return;
            }
            _built = BuiltAt();
            EditorApplication.update += WatchForBuilds;
        }

        [MenuItem(MenuPath, false, 200)]
        private static void Reload()
        {
            _built = BuiltAt();
            _changedAt = -1;
            if (!BRTHotReload())
            {
                Debug.LogError($"[BRT] Couldn't reload the native plugin from {LibraryPath}");
                return;
            }
            Debug.Log($"[BRT] Reloaded the native plugin, built {_built.ToLocalTime():HH:mm:ss}");
            if (Application.isPlaying)
                BRTSystem.Rebuild();
        }

        [MenuItem(MenuPath, true)]
        private static bool CanReload() => LibraryPath != null;

        // Reloads once a new build has stopped changing for half a second, so it's complete
        private static void WatchForBuilds()
        {
            double now = EditorApplication.timeSinceStartup;
            if (now - _checkedAt < 0.25)
                return;
            _checkedAt = now;

            var built = BuiltAt();
            if (built == DateTime.MinValue)
                return;
            if (built != _built)
            {
                _built = built;
                _changedAt = now;
            }
            else if (_changedAt >= 0 && now - _changedAt > 0.5)
                Reload();
        }

        private static DateTime BuiltAt() =>
            File.Exists(LibraryPath) ? File.GetLastWriteTimeUtc(LibraryPath) : DateTime.MinValue;
    }
}
#endif
