#if UNITY_EDITOR
using UnityEditor;

namespace BRT.Editor
{
    [InitializeOnLoad]
    internal static class BRTEditorLifecycle
    {
        static BRTEditorLifecycle()
        {
            EditorApplication.playModeStateChanged += OnPlayModeChanged;

            // Outside Play mode, the active configuration is the project's, so the BRT Spatializer
            // window shows it. Nothing is loaded until Play mode.
            EditorApplication.delayCall += SelectDefaultConfig;
        }

        private static void OnPlayModeChanged(PlayModeStateChange state)
        {
            switch (state)
            {
                case PlayModeStateChange.EnteredPlayMode:
                    BRTSystem.Initialize();
                    break;

                case PlayModeStateChange.ExitingPlayMode:
                    BRTSystem.Shutdown();
                    BRTSystem.ResetStatics();
                    break;

                case PlayModeStateChange.EnteredEditMode:
                    SelectDefaultConfig();
                    break;
            }
        }

        internal static void SelectDefaultConfig()
        {
            if (EditorApplication.isPlayingOrWillChangePlaymode)
                return;

            BRTSystem.SetDefaultConfig();
        }
    }
}
#endif
