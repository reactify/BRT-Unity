namespace BRT
{
    using System;
    using System.Collections.Generic;
    using System.Linq;
    using UnityEngine;
    using UnityEngine.SceneManagement;

    /// <summary>How a resource is used at the current output sample rate (see BRTSystem.PlanResource).</summary>
    public enum ResourceUse
    {
        /// <summary>No file selected.</summary>
        NotSelected,
        /// <summary>The selected file is recorded at the output rate and used as it is.</summary>
        AsMeasured,
        /// <summary>A listed alternative recorded at the output rate is used instead of the selected file.</summary>
        Alternative,
        /// <summary>The selected file is resampled to the output rate while loading.</summary>
        Resampled,
        /// <summary>Not used: an NFC filter at another rate, which can't be resampled. Near-field compensation is off.</summary>
        Off,
        /// <summary>The file is missing, unreadable or failed to load.</summary>
        Failed
    }

    /// <summary>Which file a resource uses and how, with an explanation for logs and the Inspector.</summary>
    public struct ResourceStatus
    {
        public BRTResourceType type;
        /// <summary>The file selected in the configuration.</summary>
        public string selectedFile;
        /// <summary>The file that is (or would be) loaded: the selected file or an alternative. Null if none.</summary>
        public string usedFile;
        /// <summary>Sample rate of usedFile before any resampling, or -1 if unknown.</summary>
        public int fileSampleRate;
        public int outputSampleRate;
        public ResourceUse use;
        public string message;

        public bool IsLoaded => use == ResourceUse.AsMeasured || use == ResourceUse.Alternative || use == ResourceUse.Resampled;
    }

    public static class BRTSystem
    {
        private static bool _listenerCreated;

        private static bool _initialized;

        private static BRTConfiguration _activeConfig;

        // The asset _activeConfig was copied from
        private static BRTConfiguration _sourceConfig;

        // Listeners and models of the graph as last built (see Structure)
        private static string _builtStructure;

        // --------------------------------------------------------------------
        // Public API
        // --------------------------------------------------------------------

        /// <summary>The configuration in use: a copy of ActiveConfigSource, which edits change without touching the asset.</summary>
        public static BRTConfiguration ActiveConfig => _activeConfig;

        /// <summary>The configuration asset ActiveConfig was copied from.</summary>
        public static BRTConfiguration ActiveConfigSource => _sourceConfig;

        /// <summary>
        /// Raised after the BRT graph has been rebuilt from scratch, e.g. after the audio
        /// output device or its sample rate changed. Per-source state (such as directivity)
        /// must be applied again.
        /// </summary>
        public static event Action GraphRebuilt;

        /// <summary>Raised whenever a resource is loaded or fails to load, with how it's used.</summary>
        public static event Action<ResourceStatus> ResourceStatusChanged;

        /// <summary>
        /// How the active configuration's HRTF, NFC filter or BRIR is used, as of the last time it was
        /// loaded. Directivity is per source: see SpatializerSource.DirectivityStatus.
        /// </summary>
        public static ResourceStatus GetResourceStatus(BRTResourceType type) =>
            _statuses.TryGetValue(type, out var status) ? status : new ResourceStatus { type = type, use = ResourceUse.NotSelected };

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

            // Each scene uses its own configuration or the project default (see BRTSettings).
            SceneManager.activeSceneChanged -= OnActiveSceneChanged;
            SceneManager.activeSceneChanged += OnActiveSceneChanged;

            config ??= BRTSettings.ConfigurationFor(SceneManager.GetActiveScene());
            SetConfig(config, reset: true);

            _initialized = true;
        }

        public static void Shutdown()
        {
            Logger.LogInfo("BRT.System.Shutdown()");

            // NativePluginWrapper.BRTSpatializerDestroy();

            AudioSettings.OnAudioConfigurationChanged -= OnAudioConfigurationChanged;
            SceneManager.activeSceneChanged -= OnActiveSceneChanged;

            ClearState();
        }

        public static void ResetStatics()
        {
            ClearState();
            _activeConfig = null;
            _sourceConfig = null;
        }

        /// <summary>Switches to the configuration <paramref name="scene"/> uses, unless it's already active.</summary>
        public static void SetConfigForScene(Scene scene)
        {
            var config = BRTSettings.ConfigurationFor(scene);
            if (config == null || config == _sourceConfig)
                return;

            Logger.LogInfo($"Scene '{scene.name}' uses configuration '{config.name}'");
            SetConfig(config, reset: true);
        }

        private static void OnActiveSceneChanged(Scene previous, Scene next) => SetConfigForScene(next);

        // --------------------------------------------------------------------
        // Config entry point
        // --------------------------------------------------------------------

        public static void SetConfig(BRTConfiguration config, bool reset = false)
        {
            if (config == null)
                return;
            
            _sourceConfig = config;
            _activeConfig = UnityEngine.Object.Instantiate(config);
            _activeConfig.name = config.name;

            if (_activeConfig.MigrateLegacyResourceIndices())
                Logger.LogWarning($"Configuration '{config.name}' stores resources by index (older format). " +
                                  "Select it in the Inspector to convert it to file names, then save.");

            if (reset)
            {
                RebuildGraph();
                return;
            }

            ApplyRuntimeConfig();
        }

        /// <summary>
        /// Applies edits made to ActiveConfig: rebuilds the graph if listeners or models were added,
        /// removed or changed type; otherwise updates parameters and reloads only the resources whose
        /// file changed. Outside Play mode nothing is applied, as there is no BRT instance.
        /// </summary>
        public static void ApplyChanges()
        {
            if (_activeConfig == null || !CanUsePlugin)
                return;

            if (Structure(_activeConfig) != _builtStructure)
                RebuildGraph();
            else
                ApplyRuntimeConfig();
        }

        // The native BRT instance only exists while playing (in a built player, always).
        private static bool CanUsePlugin => Application.isPlaying;

        // Identifies the listeners and models a configuration creates, which only a rebuild can change.
        private static string Structure(BRTConfiguration config)
        {
            var listeners = (config.listenerModels ?? new List<ListenerModel>())
                .Select(m => $"{m?.modelID}/{m?.listenerID}/{(int?)m?.parameters.type}");
            var environments = (config.listenerEnvironmentModels ?? new List<ListenerEnvironmentModel>())
                .Select(m => $"{m?.modelID}/{m?.listenerID}/{(int?)m?.parameters.type}");
            var environment = config.environmentModel;
            return string.Join("|", listeners) + "#" + string.Join("|", environments) + "#" +
                   $"{environment?.modelID}/{environment?.listenerModelID}/{(int?)environment?.parameters.type}";
        }

        /// <summary>
        /// Recreates the native BRT instance for the current audio output configuration and
        /// builds the graph from the active configuration.
        /// </summary>
        private static void RebuildGraph()
        {
            if (!CanUsePlugin)
                return;

            _builtStructure = Structure(_activeConfig);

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
            _statuses.Clear();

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
            if (!CanUsePlugin)
                return;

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
            SetHRTF(listenerModel.HRTF);
            SetNFC(listenerModel.NFC);
            SetBRIR(listenerEnvironmentModel.BRIR);

            ApplyListenerModelParameters();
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
        // Resources
        // --------------------------------------------------------------------

        // Resources are SOFA files in Resources/Data (see BRTResourceCatalog). Each is loaded at the
        // current output sample rate, as PlanResource decides.

        private static readonly Dictionary<BRTResourceType, ResourceStatus> _statuses = new();

        public static void SetHRTF(ResourceSelection selection)
        {
            var model = _activeConfig?.listenerModels?[0];
            if (model == null) return;

            model.HRTF = selection ?? new ResourceSelection();
            LoadResource(BRTResourceType.HRTF, model.HRTF, NativePluginWrapper.BRTSpatializerLoadHRTF);
        }

        public static void SetNFC(ResourceSelection selection)
        {
            var model = _activeConfig?.listenerModels?[0];
            if (model == null) return;

            model.NFC = selection ?? new ResourceSelection();
            LoadResource(BRTResourceType.NFC, model.NFC, NativePluginWrapper.BRTSpatializerLoadNearFieldCompensationFilter);

            // Near-field compensation is switched off while no usable filter is loaded.
            ApplyListenerModelParameters();
        }

        public static void SetBRIR(ResourceSelection selection)
        {
            var env = _activeConfig?.listenerEnvironmentModels?[0];
            if (env == null) return;

            env.BRIR = selection ?? new ResourceSelection();
            LoadResource(BRTResourceType.BRIR, env.BRIR, NativePluginWrapper.BRTSpatializerLoadBRIR);
        }

        /// <summary>Selects a file with no alternatives.</summary>
        public static void SetHRTF(string file) => SetHRTF(new ResourceSelection(file));

        /// <summary>Selects a file with no alternatives.</summary>
        public static void SetNFC(string file) => SetNFC(new ResourceSelection(file));

        /// <summary>Selects a file with no alternatives.</summary>
        public static void SetBRIR(string file) => SetBRIR(new ResourceSelection(file));

        /// <summary>Selects a resource by its index in BRTResourceCatalog.HRTF.</summary>
        public static void SetHRTF(int index) => SetHRTF(BRTResourceCatalog.GetHRTF(index));

        /// <summary>Selects a resource by its index in BRTResourceCatalog.NFC.</summary>
        public static void SetNFC(int index) => SetNFC(BRTResourceCatalog.GetNFC(index));

        /// <summary>Selects a resource by its index in BRTResourceCatalog.BRIR.</summary>
        public static void SetBRIR(int index) => SetBRIR(BRTResourceCatalog.GetBRIR(index));

        private static void ApplyListenerModelParameters()
        {
            var model = _activeConfig?.listenerModels?[0];
            if (model == null) return;

            var parameters = model.parameters;
            var nfc = GetResourceStatus(BRTResourceType.NFC);
            if (parameters.nearFieldEffectEnabled && (nfc.use == ResourceUse.Off || nfc.use == ResourceUse.Failed))
                parameters.nearFieldEffectEnabled = false;

            NativePluginWrapper.BRTSetListenerModelParameters(model.modelID, ref parameters);
        }

        /// <summary>
        /// Works out which file a resource uses at <paramref name="outputSampleRate"/>, without loading it:
        /// <list type="bullet">
        /// <item>the selected file, if it's recorded at that rate;</item>
        /// <item>otherwise the first listed alternative that is;</item>
        /// <item>otherwise the selected file, resampled. NFC filters can't be resampled, so they're Off instead.</item>
        /// </list>
        /// Sample rates are read from the files themselves.
        /// </summary>
        public static ResourceStatus PlanResource(BRTResourceType type, ResourceSelection selection, int outputSampleRate)
        {
            var status = new ResourceStatus
            {
                type = type,
                selectedFile = selection?.file,
                fileSampleRate = -1,
                outputSampleRate = outputSampleRate,
            };

            if (selection == null || selection.IsEmpty)
            {
                status.use = ResourceUse.NotSelected;
                status.message = "No file selected.";
                return status;
            }

            string file = selection.file;
            if (!BRTResourceCatalog.Contains(type, file))
                return Fail(ref status, $"'{file}' was not found in Resources/{BRTResourceCatalog.Folder(type)}.");

            var info = GetResourceInfo(type, file);
            if (!info.IsValid)
                return Fail(ref status, $"Could not read '{file}'.");

            bool expectFIR = type != BRTResourceType.NFC;
            if ((info.isFIR != 0) != expectFIR)
                return Fail(ref status, expectFIR
                    ? $"'{file}' doesn't contain impulse responses."
                    : $"'{file}' doesn't contain near-field compensation filters.");

            status.usedFile = file;
            status.fileSampleRate = info.sampleRate;

            if (info.sampleRate == outputSampleRate)
            {
                status.use = ResourceUse.AsMeasured;
                status.message = $"{file} is {Hz(info.sampleRate)} and is used as it is.";
                return status;
            }

            foreach (var alternative in selection.alternatives ?? new List<string>())
            {
                if (string.IsNullOrEmpty(alternative) || !BRTResourceCatalog.Contains(type, alternative))
                    continue;

                if (GetResourceInfo(type, alternative).sampleRate == outputSampleRate)
                {
                    status.use = ResourceUse.Alternative;
                    status.usedFile = alternative;
                    status.fileSampleRate = outputSampleRate;
                    status.message = $"{file} is {Hz(info.sampleRate)}, so its alternative {alternative} ({Hz(outputSampleRate)}) is used.";
                    return status;
                }
            }

            if (type == BRTResourceType.NFC)
            {
                status.use = ResourceUse.Off;
                status.usedFile = null;
                status.message = $"{file} is {Hz(info.sampleRate)} but the output is {Hz(outputSampleRate)}. " +
                                 "Near-field compensation filters can't be resampled, so near-field compensation is off. " +
                                 $"List a filter made for {Hz(outputSampleRate)} as an alternative.";
                return status;
            }

            status.use = ResourceUse.Resampled;
            status.message = $"{file} is {Hz(info.sampleRate)} and is resampled to {Hz(outputSampleRate)}.";
            return status;
        }

        /// <summary>Plans, extracts and loads a resource at the current output rate, and reports its status.</summary>
        internal static ResourceStatus LoadResource(BRTResourceType type, ResourceSelection selection, Func<string, bool> load)
        {
            var status = PlanResource(type, selection, AudioSettings.outputSampleRate);

            // Outside Play mode there is nothing to load into; the plan is what will happen.
            if (!CanUsePlugin)
                return status;

            // Unchanged since the last load (e.g. ApplyChanges after an edit to something else): keep it,
            // without loading or logging again. Failed loads are retried.
            if (type != BRTResourceType.Directivity && _statuses.TryGetValue(type, out var previous) &&
                previous.usedFile == status.usedFile && previous.outputSampleRate == status.outputSampleRate &&
                (previous.IsLoaded || previous.use == status.use))
            {
                _statuses[type] = status;
                return status;
            }

            if (status.IsLoaded)
            {
                if (!TryExtract(type, status.usedFile, out string fullPath))
                    Fail(ref status, $"Could not extract '{status.usedFile}'.");
                else if (!load(fullPath))
                    Fail(ref status, $"The plugin failed to load '{status.usedFile}'.");
            }

            switch (status.use)
            {
                case ResourceUse.NotSelected: break;
                case ResourceUse.Off: Logger.LogWarning($"{type}: {status.message}"); break;
                case ResourceUse.Failed: Logger.LogError($"{type}: {status.message}"); break;
                default: Logger.LogInfo($"{type}: {status.message}"); break;
            }

            if (type != BRTResourceType.Directivity)
                _statuses[type] = status;
            ResourceStatusChanged?.Invoke(status);
            return status;
        }

        /// <summary>Describes a bundled SOFA file's data. info.sampleRate is -1 if it can't be read.</summary>
        public static SofaInfo GetResourceInfo(BRTResourceType type, string file)
        {
            if (!BRTResourceCatalog.Contains(type, file))
                return new SofaInfo { sampleRate = -1 };

            if (InfoCache.TryGetValue((type, file), out var info))
                return info;

            info = new SofaInfo { sampleRate = -1 };
            if (TryExtract(type, file, out string fullPath))
            {
                try
                {
                    NativePluginWrapper.BRTGetSofaInfo(fullPath, out info);
                }
                catch (Exception e) when (e is EntryPointNotFoundException || e is DllNotFoundException)
                {
                    // Native plugin missing, or older than the C# scripts: don't cache, it may appear later.
                    return new SofaInfo { sampleRate = -1 };
                }
            }

            InfoCache[(type, file)] = info;
            return info;
        }

        private static readonly Dictionary<(BRTResourceType, string), SofaInfo> InfoCache = new();

        private static ResourceStatus Fail(ref ResourceStatus status, string message)
        {
            status.use = ResourceUse.Failed;
            status.message = message;
            return status;
        }

        private static string Hz(int sampleRate) => $"{sampleRate} Hz";

        private static bool TryExtract(BRTResourceType type, string file, out string fullPath)
        {
            string resourcePath = BRTResourceCatalog.ResourcePath(type, file);

            if (ResourceExtractor.ExtractToPersistentDataPath(resourcePath, resourcePath, out fullPath))
                return true;

            Logger.LogError($"[{type}] Failed to extract: {resourcePath}");
            return false;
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