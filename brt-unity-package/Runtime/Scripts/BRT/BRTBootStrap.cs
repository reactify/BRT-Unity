using UnityEngine;

namespace BRT
{
    internal static class BRTBootstrap
    {
        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.BeforeSceneLoad)]
        private static void Init()
        {
            BRTSystem.Initialize();
        }

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void Reset()
        {
            // Ensures clean state when domain reload is disabled
            BRTSystem.ResetStatics();
        }

        // Keeps BRT's output on the AudioListeners and listeners at their transforms, and shuts BRT
        // down on quit. After Update, where cameras are usually switched and objects moved.
        private class Runner : MonoBehaviour
        {
            private void LateUpdate() => BRTSystem.Tick();

            private void OnApplicationQuit()
            {
                BRTSystem.Shutdown();
            }
        }

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
        private static void CreateRunner()
        {
            var go = new GameObject("BRT");
            Object.DontDestroyOnLoad(go);
            go.hideFlags = HideFlags.HideAndDontSave;
            go.AddComponent<Runner>();
        }
    }
}