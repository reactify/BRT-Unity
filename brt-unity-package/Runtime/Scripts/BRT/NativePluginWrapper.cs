using UnityEngine;
using System.Runtime.InteropServices;
using AOT;

namespace BRT
{
    /// <summary>What a SOFA file contains. Matches BRTUnity::SofaInfo in the native plugin.</summary>
    [System.Serializable]
    [StructLayout(LayoutKind.Sequential)]
    public struct SofaInfo
    {
        /// <summary>Hz, or -1 if the file can't be read.</summary>
        public int sampleRate;
        public int measurements;
        public int receivers;
        public int emitters;
        /// <summary>Length of each impulse response, in samples.</summary>
        public int samples;
        /// <summary>1 for impulse responses (HRTF, BRIR, directivity), 0 for other data such as SOS filters.</summary>
        public int isFIR;
        /// <summary>
        /// 10·log10(sampleRate × mean impulse response energy). The same filter recorded at different
        /// sample rates gives the same value, so files can be compared across rates.
        /// </summary>
        public float levelDb;

        public bool IsValid => sampleRate > 0;

        /// <summary>Length of each impulse response, in seconds.</summary>
        public double Duration => sampleRate > 0 ? (double)samples / sampleRate : 0;
    }

    public static class NativePluginWrapper
    {
#if UNITY_IOS && !UNITY_EDITOR
        private const string DLL_NAME = "__Internal";
#else
        private const string DLL_NAME = "AudioPluginBRTUnity";
#endif

        [DllImport(DLL_NAME)]
        public static extern void BRTSpatializerResetIfNeeded(int sampleRate, int dspBufferSize);

        [DllImport(DLL_NAME)]
        public static extern void BRTSpatializerDestroy();

        /// <summary>Adds BRT's binaural mix to a block of an AudioListener's output, identified by caller. Audio thread.</summary>
        [DllImport(DLL_NAME)]
        public static extern void BRTRenderListenerOutput(float[] buffer, int length, int channels, int sampleRate, int caller);

        [DllImport(DLL_NAME)]
        public static extern bool BRTCreateListener(string listenerId);
        
        /// <summary>
        /// Removes a listener. Remove its sound sources, environment models and listener models first,
        /// in that order: removing an object that still has something connected can crash. See
        /// AudioPluginBRTUnity.h. BRTClearGraph is always safe.
        /// </summary>
        [DllImport(DLL_NAME)]
        public static extern bool BRTRemoveListener(string listenerId);

        /// <summary>Makes a listener the only one heard, without rebuilding the graph. False if it doesn't exist.</summary>
        [DllImport(DLL_NAME)]
        [return: MarshalAs(UnmanagedType.I1)]
        public static extern bool BRTSetActiveListener(string listenerId);

        /// <summary>Sets how loud a listener is in the output (0 for not heard), fading to it. False if it doesn't exist.</summary>
        [DllImport(DLL_NAME)]
        [return: MarshalAs(UnmanagedType.I1)]
        public static extern bool BRTSetListenerGain(string listenerId, float gain);

        /// <summary>Puts a listener where a transform is, given its worldToLocalMatrix.</summary>
        [DllImport(DLL_NAME)]
        [return: MarshalAs(UnmanagedType.I1)]
        public static extern bool BRTSetListenerMatrix(string listenerId, ref Matrix4x4 worldToLocal);

        /// <summary>Puts a listener back at the AudioListener: pass IntPtr.Zero.</summary>
        [DllImport(DLL_NAME, EntryPoint = "BRTSetListenerMatrix")]
        [return: MarshalAs(UnmanagedType.I1)]
        public static extern bool BRTResetListenerMatrix(string listenerId, System.IntPtr none);

        [DllImport(DLL_NAME)]
        public static extern bool BRTCreateListenerModel(int type, string modelName);
        
        /// <summary>
        /// Removes a listener model. Remove its sound sources and environment models first. If it's
        /// connected to a listener, it stays connected until the listener is removed. See BRTRemoveListener.
        /// </summary>
        [DllImport(DLL_NAME)]
        public static extern bool BRTRemoveListenerModel(string modelName);

        [DllImport(DLL_NAME)]
        public static extern bool BRTConnectListenerModel(string listenerModelId, string listenerId);
        
        [DllImport(DLL_NAME)]
        public static extern bool BRTCreateEnvironmentModel(int type, string modelName);
        
        /// <summary>
        /// Removes an environment model. Remove its sound sources first. See BRTRemoveListener.
        /// </summary>
        [DllImport(DLL_NAME)]
        public static extern bool BRTRemoveEnvironmentModel(string modelName);

        [DllImport(DLL_NAME)]
        public static extern bool BRTConnectEnvironmentModel(string environmentModelId, string listenerModelId);

        [DllImport(DLL_NAME)]
        public static extern void BRTClearGraph();
        
        [DllImport(DLL_NAME)]
        public static extern void BRTSetListenerModelParameters(string listenerModelId, ref ListenerModelParameters parameters);
        
        [DllImport(DLL_NAME)]
        public static extern void BRTSetEnvironmentModelParameters(string environmentModelId, ref EnvironmentModelParameters parameters);

        // Loading files into listener models: each is loaded into the model given by ID, and models
        // using the same file share one copy (see the native ResourceCache).

        [DllImport(DLL_NAME)]
        public static extern bool BRTLoadHRTF(string listenerModelID, string hrtfFile);

        [DllImport(DLL_NAME)]
        public static extern bool BRTLoadNearFieldCompensationFilter(string listenerModelID, string nfcFile);

        [DllImport(DLL_NAME)]
        internal static extern bool BRTLoadBRIR(string listenerModelID, string brirFile, ref NativeBRIRWindow window);

        /// <summary>Frees loaded files no listener model uses any more.</summary>
        [DllImport(DLL_NAME)]
        public static extern void BRTTrimResourceCache();

        /// <summary>Describes a SOFA file's data. info.sampleRate is -1 if the file can't be read.</summary>
        [DllImport(DLL_NAME)]
        public static extern void BRTGetSofaInfo(string sofaFile, out SofaInfo info);
        
        [DllImport(DLL_NAME)]
        public static extern bool BRTLoadSourceDirectivityTF (string soundSourceID, string directivityFile);

        [DllImport(DLL_NAME)]
        public static extern void BRTSetSourceDirectivityEnabled (string soundSourceID, bool enabled);

        [DllImport(DLL_NAME)]
        public static extern bool BRTCreateSoundSource (string soundSourceID);

        [DllImport(DLL_NAME)]
        public static extern bool BRTConnectSoundSource (string soundSourceID, string listenerModelID);

        [DllImport(DLL_NAME)]
        public static extern void BRTReconnectAllSoundSources();

        /// <summary>
        /// Restricts the listener models a source feeds: those of listenerID (empty for every
        /// listener), except the listener model IDs in excludedModelIDs, separated by newlines.
        /// Kept across graph rebuilds until the source is released.
        /// </summary>
        [DllImport(DLL_NAME)]
        public static extern void BRTSetSourceRouting(string soundSourceID, string listenerID, string excludedModelIDs);
    }
}