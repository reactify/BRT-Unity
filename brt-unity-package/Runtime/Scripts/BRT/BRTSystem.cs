namespace BRT
{
    using System;
    using System.Collections.Generic;
    using UnityEngine;

    public static class BRTSystem
    {
        private static bool _listenerCreated;

        private static bool _initialized;

        private static BRTConfiguration _activeConfig;

        // --------------------------------------------------------------------
        // Public API
        // --------------------------------------------------------------------

        public static BRTConfiguration ActiveConfig => _activeConfig;

        /// <summary>
        /// Raised after the BRT graph has been rebuilt from scratch, e.g. after the audio
        /// output device or its sample rate changed. Per-source state (such as directivity)
        /// must be applied again.
        /// </summary>
        public static event Action GraphRebuilt;

        public static void Initialize(BRTConfiguration config = null)
        {
            // Both the runtime bootstrap and the editor play-mode hook call this; set up once.
            if (config == null && _initialized)
                return;

            if (!IsSpatializerActive())
            {
                Logger.LogWarning("Spatializer not active, skipping initialization");
                return;
            }

            Logger.LogInfo("BRT.System.Initialize()");

            BRTResourceCatalog.Rebuild();

            // Rebuild the graph whenever Unity restarts audio output (device or sample rate change).
            AudioSettings.OnAudioConfigurationChanged -= OnAudioConfigurationChanged;
            AudioSettings.OnAudioConfigurationChanged += OnAudioConfigurationChanged;

            // Otherwise load default
            config ??= Resources.Load<BRTConfiguration>("BRTDefault");
            SetConfig(config, reset: true);

            _initialized = true;
        }

        public static void Shutdown()
        {
            Logger.LogInfo("BRT.System.Shutdown()");

            // NativePluginWrapper.BRTSpatializerDestroy();

            AudioSettings.OnAudioConfigurationChanged -= OnAudioConfigurationChanged;

            ClearState();
        }

        public static void ResetStatics()
        {
            ClearState();
            _activeConfig = null;
        }

        // --------------------------------------------------------------------
        // Config entry point
        // --------------------------------------------------------------------

        public static void SetConfig(BRTConfiguration config, bool reset = false)
        {
            if (config == null)
                return;
            
            _activeConfig = UnityEngine.Object.Instantiate(config);
            _activeConfig.name = config.name;

            if (reset)
            {
                RebuildGraph();
                return;
            }

            ApplyRuntimeConfig();
        }

        /// <summary>
        /// Recreates the native BRT instance for the current audio output configuration and
        /// builds the graph from the active configuration.
        /// </summary>
        private static void RebuildGraph()
        {
            // Create the native instance here rather than waiting for the mixer effects, so
            // resources can be loaded before the scene's audio starts. The effects reuse the
            // instance as long as their sample rate and buffer size match.
            if (Application.isPlaying)
            {
                AudioSettings.GetDSPBufferSize(out int bufferLength, out _);
                NativePluginWrapper.BRTSpatializerResetIfNeeded(AudioSettings.outputSampleRate, bufferLength);
            }

            NativePluginWrapper.BRTClearGraph();
            _listenerCreated = false;

            ApplyRuntimeConfig();

            GraphRebuilt?.Invoke();
        }

        private static void OnAudioConfigurationChanged(bool deviceWasChanged)
        {
            if (_activeConfig == null)
                return;

            Logger.LogInfo($"Audio configuration changed (device changed: {deviceWasChanged}, " +
                           $"{AudioSettings.outputSampleRate} Hz); rebuilding BRT graph");
            RebuildGraph();
        }

        // --------------------------------------------------------------------
        // Runtime application
        // --------------------------------------------------------------------
        public static void ApplyRuntimeConfig()
        {
            if (_activeConfig == null)
            {
                Logger.LogError("ApplyRuntimeConfig called with null config");
                return;
            }

            Logger.LogInfo($"Applying config: {_activeConfig.name}");

            var listenerModel = _activeConfig.listenerModels?[0];
            var listenerEnvironmentModel = _activeConfig.listenerEnvironmentModels?[0];
            var environmentModel = _activeConfig.environmentModel;

            if (listenerModel == null || listenerEnvironmentModel == null)
            {
                Logger.LogError("Invalid configuration");
                return;
            }

            // Only create listener once
            if (!_listenerCreated)
            {
                SetupListenerAndEnvironmentModels();
                _listenerCreated = true;
            }

            // Always safe to update these
            SetHRTF(listenerModel.HRTFResourceIndex);
            SetNFC(listenerModel.NFCResourceIndex);
            SetBRIR(listenerEnvironmentModel.BRIRResourceIndex);
            
            NativePluginWrapper.BRTSetListenerModelParameters(listenerModel.modelID, ref listenerModel.parameters);
            NativePluginWrapper.BRTSetListenerModelParameters(listenerEnvironmentModel.modelID, ref listenerEnvironmentModel.parameters);
            NativePluginWrapper.BRTSetEnvironmentModelParameters(environmentModel.modelID, ref environmentModel.parameters);

            NativePluginWrapper.BRTReconnectAllSoundSources();
        }

        // --------------------------------------------------------------------
        // Listener setup
        // --------------------------------------------------------------------

        private static void SetupListenerAndEnvironmentModels()
        {
            var listenerModel = _activeConfig.listenerModels?[0];
            var listenerEnvironmentModel = _activeConfig.listenerEnvironmentModels?[0];
            var environmentModel = _activeConfig.environmentModel;
            
            NativePluginWrapper.BRTCreateListener(listenerModel.listenerID);

            if (listenerModel != null)
            {
                var modelType = (int)listenerModel.parameters.type;
                NativePluginWrapper.BRTCreateListenerModel(modelType, listenerModel.modelID);
                NativePluginWrapper.BRTConnectListenerModel(
                    listenerModel.modelID,
                    listenerModel.listenerID);
            }

            if (listenerEnvironmentModel != null)
            {
                var modelType = (int)listenerEnvironmentModel.parameters.type;
                NativePluginWrapper.BRTCreateListenerModel(modelType, listenerEnvironmentModel.modelID);
                NativePluginWrapper.BRTConnectListenerModel(
                    listenerEnvironmentModel.modelID,
                    listenerEnvironmentModel.listenerID);
            }

            if (environmentModel != null)
            {
                var modelType = (int)environmentModel.parameters.type;
                NativePluginWrapper.BRTCreateEnvironmentModel(modelType, environmentModel.modelID);
                NativePluginWrapper.BRTConnectEnvironmentModel(environmentModel.modelID, environmentModel.listenerModelID);
            }
        }

        // --------------------------------------------------------------------
        // Resource setters
        // --------------------------------------------------------------------

        public static void SetHRTF(int index)
        {
            var model = _activeConfig?.listenerModels?[0];
            if (model == null) return;

            model.HRTFResourceIndex = index;

            string file = BRTResourceCatalog.GetHRTF(index);
            if (file == null) return;

            string path = BRTResourceCatalog.HRTFResourceFolder + file;

            if (!ResourceExtractor.ExtractToPersistentDataPath(path, path, out string fullPath))
            {
                Logger.LogError($"[HRTF] Failed to extract: {file}");
                return;
            }

            if (!NativePluginWrapper.BRTSpatializerLoadHRTF(fullPath))
            {
                Logger.LogError("Failed to load HRTF");
            }
        }

        public static void SetNFC(int index)
        {
            var model = _activeConfig?.listenerModels?[0];
            if (model == null) return;

            model.NFCResourceIndex = index;
            
            string file = BRTResourceCatalog.GetNFC(index);
            if (file == null) return;
            
            string path = BRTResourceCatalog.NFCFilterResourceFolder + file;

            if (!ResourceExtractor.ExtractToPersistentDataPath(path, path, out string fullPath))
            {
                Logger.LogError($"[HRTF] Failed to extract: {file}");
                return;
            }

            if (!NativePluginWrapper.BRTSpatializerLoadNearFieldCompensationFilter(fullPath))
            {
                Logger.LogError("Failed to load NFC filter");
            }
        }

        public static void SetBRIR(int index)
        {
            var env = _activeConfig?.listenerEnvironmentModels?[0];
            if (env == null) return;

            env.BRIRResourceIndex = index;

            string file = BRTResourceCatalog.GetBRIR(index);
            if (file == null) return;

            string path = BRTResourceCatalog.BRIRResourceFolder + file;

            if (!ResourceExtractor.ExtractToPersistentDataPath(path, path, out string fullPath))
            {
                Logger.LogError($"[BRIR] Failed to extract: {file}");
                return;
            }

            if (!NativePluginWrapper.BRTSpatializerLoadBRIR(fullPath))
            {
                Logger.LogError("Failed to load BRIR");
            }
        }

        // --------------------------------------------------------------------
        // State
        // --------------------------------------------------------------------

        private static void ClearState()
        {
            _listenerCreated = false;
            _initialized = false;
        }

        private static bool IsSpatializerActive()
        {
#if UNITY_EDITOR || UNITY_STANDALONE || UNITY_IOS || UNITY_ANDROID
            var name = AudioSettings.GetSpatializerPluginName();
            return !string.IsNullOrEmpty(name);
#else
            return false;
#endif
        }
    }
}