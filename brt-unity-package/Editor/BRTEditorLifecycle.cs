#if UNITY_EDITOR
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine.SceneManagement;

namespace BRT.Editor
{
    [InitializeOnLoad]
    internal static class BRTEditorLifecycle
    {
        static BRTEditorLifecycle()
        {
            EditorApplication.playModeStateChanged += OnPlayModeChanged;
            EditorSceneManager.activeSceneChangedInEditMode += OnActiveSceneChangedInEditMode;

            // Outside Play mode, the active configuration is the open scene's, so the BRT Spatializer
            // window shows it. Nothing is loaded until Play mode.
            EditorApplication.delayCall += SelectConfigForActiveScene;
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
                    SelectConfigForActiveScene();
                    break;
            }
        }

        private static void OnActiveSceneChangedInEditMode(Scene previous, Scene next) => SelectConfigForActiveScene();

        internal static void SelectConfigForActiveScene()
        {
            if (EditorApplication.isPlayingOrWillChangePlaymode)
                return;

            BRTSystem.SetConfigForScene(SceneManager.GetActiveScene());
        }
    }
}
#endif
