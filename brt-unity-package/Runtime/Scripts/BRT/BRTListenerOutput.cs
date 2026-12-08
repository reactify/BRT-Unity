using UnityEngine;

namespace BRT
{
    /// <summary>
    /// Adds BRT's binaural mix to the AudioListener's output. BRTSystem puts it on every
    /// AudioListener, so sources don't have to play through a particular mixer, and switching
    /// cameras doesn't miss a block. Unity runs it after every source and mixer in each block,
    /// only for enabled AudioListeners. If a BRT Manager mixer effect renders BRT instead, or
    /// another enabled AudioListener already has, this does nothing.
    /// </summary>
    [AddComponentMenu("")]
    [DisallowMultipleComponent]
    internal class BRTListenerOutput : MonoBehaviour
    {
        // Read on the audio thread; set on the main thread when the graph is built.
        internal static volatile int SampleRate;

        // A native plugin built before this existed renders only through a BRT Manager mixer effect.
        private static volatile bool _unavailable;

        // Which AudioListener calls, for the audio thread
        private int _id;

        private void Awake() => _id = GetInstanceID();

        private void OnAudioFilterRead(float[] data, int channels)
        {
            if (channels <= 0 || _unavailable)
                return;
            try
            {
                NativePluginWrapper.BRTRenderListenerOutput(data, data.Length / channels, channels, SampleRate, _id);
            }
            catch (System.EntryPointNotFoundException)
            {
                _unavailable = true;
            }
        }
    }
}
