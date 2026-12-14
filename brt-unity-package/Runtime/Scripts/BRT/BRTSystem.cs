namespace BRT
{
    using System;
    using System.Collections.Generic;
    using System.Linq;
    using UnityEngine;

    /// <summary>How a resource is used at the current output sample rate (see BRTSystem.PlanResource).</summary>
    public enum ResourceUse
    {
        /// <summary>No file selected.</summary>
        NotSelected,
        /// <summary>The selected file is recorded at the output rate and used as it is.</summary>
        AsMeasured,
        /// <summary>Another version of the selected file, made for the output rate, is used instead.</summary>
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
        /// <summary>The listener model (path) it's loaded into, as "listener/path". Null for directivity.</summary>
        public string modelID;
        /// <summary>The file selected in the configuration.</summary>
        public SofaFile selectedFile;
        /// <summary>The file that is (or would be) loaded: the selected file or another version of it. Null if none.</summary>
        public SofaFile usedFile;
        /// <summary>Sample rate of usedFile before any resampling, or -1 if unknown.</summary>
        public int fileSampleRate;
        public int outputSampleRate;
        public ResourceUse use;
        public string message;

        public bool IsLoaded => use == ResourceUse.AsMeasured || use == ResourceUse.Alternative || use == ResourceUse.Resampled;
    }

    public static class BRTSystem
    {
        private static bool _initialized;

        /// <summary>The spatializer plugin name BRT registers (Project Settings > Audio > Spatializer Plugin).</summary>
        public const string SpatializerPluginName = "BRT Spatializer";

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

        /// <summary>The name of the listener you hear, or null without a configuration.</summary>
        public static string ActiveListener => _activeConfig?.ActiveListener?.name;

        /// <summary>Raised when SetActiveListener switches to another listener, with its name.</summary>
        public static event Action<string> ActiveListenerChanged;

        /// <summary>
        /// Makes a listener of the active configuration the only one you hear, fading over 50 ms,
        /// without rebuilding anything. The asset isn't changed. Returns false if the configuration
        /// has no listener of that name.
        /// </summary>
        public static bool SetActiveListener(string listenerName)
        {
            var listener = FindValidListener(listenerName, "make active");
            if (listener == null)
                return false;

            bool changed = _activeConfig.ActiveListener != listener;
            // Before the active listener changes, which gives listeners without a gain theirs
            foreach (var each in ValidListeners(_activeConfig))
                ChangeGain(each, each == listener ? 1f : 0f);
            _activeConfig.activeListener = listenerName;
            if (changed)
                ActiveListenerChanged?.Invoke(listenerName);
            return true;
        }

        /// <summary>
        /// Sets how loud a listener of the active configuration is, fading over 50 ms: 1 for the
        /// active listener and 0 for the others until changed. Listeners at 0 aren't rendered, so
        /// they cost nothing. Use it to mix listeners, e.g. one at a transform (SetListenerTransform)
        /// with the active one. SetActiveListener and switching configuration reset it. Returns false
        /// if the configuration has no listener of that name.
        /// </summary>
        public static bool SetListenerGain(string listenerName, float gain)
        {
            var listener = FindValidListener(listenerName, "set the gain of");
            if (listener == null)
                return false;
            ChangeGain(listener, gain);
            return true;
        }

        /// <summary>How loud a listener of the active configuration is (see SetListenerGain).</summary>
        public static float GetListenerGain(string listenerName) =>
            _activeConfig?.FindListener(listenerName) is { } listener ? Gain(listener) : 0f;

        /// <summary>
        /// Puts a listener at a transform, e.g. a second camera or a microphone in the scene, and
        /// keeps it there as it moves; null puts it back at the AudioListener, where listeners are
        /// by default. Kept by name across configurations, and dropped when the transform is
        /// destroyed. A listener is heard only if its gain is above 0 (see SetListenerGain).
        /// </summary>
        public static void SetListenerTransform(string listenerName, Transform transform)
        {
            if (string.IsNullOrEmpty(listenerName))
                return;
            if (transform != null)
            {
                _transforms[listenerName] = transform;
                SendTransform(listenerName, transform);
            }
            else if (_transforms.Remove(listenerName) && CanUsePlugin)
                NativePluginWrapper.BRTResetListenerMatrix(listenerName, IntPtr.Zero);
        }

        /// <summary>The transform a listener is at, or null if it's at the AudioListener.</summary>
        public static Transform GetListenerTransform(string listenerName) =>
            listenerName != null && _transforms.TryGetValue(listenerName, out var t) && t != null ? t : null;

        /// <summary>
        /// Sets which paths a sound source feeds: those of <paramref name="listener"/> (empty for
        /// every listener) except the paths named in <paramref name="excludedPaths"/>. Used by
        /// SpatializerSource; sources without one feed every path.
        /// </summary>
        internal static void RouteSource(int instanceId, string listener, ICollection<string> excludedPaths)
        {
            if (!CanUsePlugin || instanceId < 0 || _activeConfig == null)
                return;

            var excluded = ValidListeners(_activeConfig)
                .Where(l => string.IsNullOrEmpty(listener) || l.name == listener)
                .SelectMany(l => ValidPaths(l).Where(p => excludedPaths != null && excludedPaths.Contains(p.name))
                    .Select(p => ModelID(l.name, p.name)));
            NativePluginWrapper.BRTSetSourceRouting(instanceId.ToString(), listener ?? "", string.Join("\n", excluded));
        }

        /// <summary>
        /// Raised after the BRT graph has been rebuilt from scratch, e.g. after the audio
        /// output device or its sample rate changed. Per-source state (such as directivity)
        /// must be applied again.
        /// </summary>
        public static event Action GraphRebuilt;

        /// <summary>Raised whenever a resource is loaded or fails to load, with how it's used.</summary>
        public static event Action<ResourceStatus> ResourceStatusChanged;

        /// <summary>
        /// How a path's HRTF, near-field compensation filter or BRIR is used, as of the last time it was
        /// loaded. Directivity is per source: see SpatializerSource.DirectivityStatus.
        /// </summary>
        public static ResourceStatus GetResourceStatus(string listener, string path, BRTResourceType type) =>
            _statuses.TryGetValue((ModelID(listener, path), type), out var status)
                ? status
                : new ResourceStatus { type = type, modelID = ModelID(listener, path), use = ResourceUse.NotSelected };

        /// <summary>The status of every file loaded into the active configuration's paths.</summary>
        public static IEnumerable<ResourceStatus> ResourceStatuses => _statuses.Values;

        /// <summary>BRT's ID for a path's listener model.</summary>
        public static string ModelID(string listener, string path) => $"{listener}/{path}";

        /// <summary>BRT's ID for one of a path's environment models.</summary>
        public static string EnvironmentID(string listener, string path, string environment) => $"{listener}/{path}/{environment}";

        public static void Initialize(BRTConfiguration config = null)
        {
            // Both the runtime bootstrap and the editor play-mode hook call this; set up once.
            if (config == null && _initialized)
                return;

            if (!IsSpatializerActive())
            {
                Logger.LogWarning($"BRT renders nothing: select '{SpatializerPluginName}' in Project Settings > Audio > " +
                                  "Spatializer Plugin (BRT > Spatializer can do it for you).");
                return;
            }

            Logger.LogInfo("BRT.System.Initialize()");

            // Files may have been replaced since the last run
            InfoCache.Clear();
            Unreadable.Clear();

            // Rebuild the graph whenever Unity restarts audio output (device or sample rate change).
            AudioSettings.OnAudioConfigurationChanged -= OnAudioConfigurationChanged;
            AudioSettings.OnAudioConfigurationChanged += OnAudioConfigurationChanged;

            config ??= BRTSettings.DefaultConfiguration();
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
            _sourceConfig = null;
        }

        /// <summary>Switches to the project's configuration (BRT > Spatializer), unless it's already active.</summary>
        public static void SetDefaultConfig()
        {
            var config = BRTSettings.DefaultConfiguration();
            if (config == null || config == _sourceConfig)
                return;

            SetConfig(config, reset: true);
        }

        // --------------------------------------------------------------------
        // Config entry point
        // --------------------------------------------------------------------

        public static void SetConfig(BRTConfiguration config, bool reset = false)
        {
            if (config == null)
                return;
            
            _sourceConfig = config;
            _activeConfig = UnityEngine.Object.Instantiate(config);
            _gains.Clear();
            _silencedAt.Clear();
            _activeConfig.name = config.name;

            bool oldModels = _activeConfig.HasOldModels;
            if (_activeConfig.Upgrade() && oldModels)
                Logger.LogWarning($"Configuration '{config.name}' is in an older format. " +
                                  "Select it in the Inspector to convert it, then save.");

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
        // The active listener isn't part of it: switching is done without rebuilding.
        private static string Structure(BRTConfiguration config)
        {
            var parts = new List<string>();
            foreach (var listener in config.listeners ?? new List<ListenerConfiguration>())
            {
                parts.Add("L:" + listener?.name);
                foreach (var path in listener?.paths ?? new List<RenderPath>())
                {
                    parts.Add($"P:{path?.name}:{(int?)path?.model}");
                    if (path != null && path.UsesHRTF)
                        foreach (var environment in path.environments ?? new List<PathEnvironment>())
                            parts.Add($"E:{environment?.name}:{(int?)environment?.type}");
                }
            }
            return string.Join("|", parts);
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
            BRTListenerOutput.SampleRate = AudioSettings.outputSampleRate;

            // Create the native instance here rather than waiting for the mixer effects, so
            // resources can be loaded before the scene's audio starts. The effects reuse the
            // instance as long as their sample rate and buffer size match.
            if (Application.isPlaying)
            {
                AudioSettings.GetDSPBufferSize(out int bufferLength, out _);
                NativePluginWrapper.BRTSpatializerResetIfNeeded(AudioSettings.outputSampleRate, bufferLength);
            }

            NativePluginWrapper.BRTClearGraph();
            _roomsOn.Clear();
            _roomsSilencedAt.Clear();
            _statuses.Clear();
            _loaded.Clear();

            foreach (var problem in Validate(_activeConfig))
            {
                string message = $"Configuration '{_activeConfig.name}': {problem.message}";
                if (problem.severity == ProblemSeverity.Error)
                    Logger.LogError(message);
                else
                    Logger.LogWarning(message);
            }

            CreateGraph();
            ApplyRuntimeConfig();

            // The sources playing, in the new graph. Later changes reconnect only the sources whose
            // routing they change, in the native plugin.
            NativePluginWrapper.BRTReconnectAllSoundSources();

            GraphRebuilt?.Invoke();
        }

        /// <summary>
        /// Builds the native graph again from the active configuration, as when the audio output changes.
        /// For after the native plugin is reloaded (BRT > Reload Native Plugin, in a development build).
        /// </summary>
        public static void Rebuild()
        {
            if (_activeConfig != null)
                RebuildGraph();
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
        // Graph
        // --------------------------------------------------------------------

        // Valid listeners, paths and environments, skipping any whose name is empty or repeats an
        // earlier one (Validate reports them).
        private static IEnumerable<ListenerConfiguration> ValidListeners(BRTConfiguration config) =>
            Unique(config.listeners, l => l.name);

        private static IEnumerable<RenderPath> ValidPaths(ListenerConfiguration listener) =>
            Unique(listener.paths, p => p.name);

        private static IEnumerable<PathEnvironment> ValidEnvironments(RenderPath path) =>
            path.UsesHRTF ? Unique(path.environments, e => e.name).Where(e => e.type != EnvironmentType.FreeField) : Enumerable.Empty<PathEnvironment>();

        private static IEnumerable<T> Unique<T>(List<T> items, Func<T, string> name) where T : class
        {
            var seen = new HashSet<string>();
            foreach (var item in items ?? new List<T>())
                if (item != null && !string.IsNullOrEmpty(name(item)) && seen.Add(name(item)))
                    yield return item;
        }

        /// <summary>
        /// Problems that stop part of a configuration from being built or working as expected, each
        /// naming the listener, path, environment or room it concerns. For logs and the Inspector.
        /// </summary>
        public static List<ConfigurationProblem> Validate(BRTConfiguration config)
        {
            var problems = new List<ConfigurationProblem>();
            if (config == null)
                return problems;

            void Add(ProblemSeverity severity, string message, string listener = null, string path = null, string environment = null, string room = null) =>
                problems.Add(new ConfigurationProblem
                {
                    severity = severity, message = message,
                    listener = listener, path = path, environment = environment, room = room
                });

            if (config.listeners == null || config.listeners.Count == 0)
                Add(ProblemSeverity.Error, "There are no listeners, so nothing is rendered.");
            if (!string.IsNullOrEmpty(config.activeListener) && config.FindListener(config.activeListener) == null)
                Add(ProblemSeverity.Warning, $"The active listener '{config.activeListener}' doesn't exist; the first listener is used.");

            CheckNames(config.listeners, l => l.name, "listener", (n, m) => Add(ProblemSeverity.Error, m, listener: n));
            CheckNames(config.rooms, r => r.name, "room", (n, m) => Add(ProblemSeverity.Error, m, room: n));

            foreach (var listener in config.listeners ?? new List<ListenerConfiguration>())
            {
                if (listener == null) continue;
                string l = listener.name;
                CheckNames(listener.paths, p => p.name, $"path in listener '{l}'", (n, m) => Add(ProblemSeverity.Error, m, l, n));

                foreach (var path in listener.paths ?? new List<RenderPath>())
                {
                    if (path == null) continue;
                    string p = path.name;
                    string where = $"Path '{l}/{p}'";

                    if (path.UsesHRTF && IsEmpty(path.hrtf))
                        Add(ProblemSeverity.Error, $"{where} has no HRTF, so it's silent.", l, p);
                    if (path.UsesBRIR && IsEmpty(path.brir))
                        Add(ProblemSeverity.Error, $"{where} has no BRIR, so it's silent.", l, p);
                    if (path.UsesHRTF && path.nearField && IsEmpty(path.nearFieldFilter))
                        Add(ProblemSeverity.Warning, $"{where} has near field on but no near-field filter, so near field is off.", l, p);

                    if (path.UsesBRIR && path.enabled && !path.rendersDirectSound && !IsEmpty(path.brir) && path.brir.window.fadeInMs <= 0 &&
                        listener.paths.Any(x => x != null && x.enabled && x.UsesHRTF))
                        Add(ProblemSeverity.Warning, $"{where}: its BRIR's direct sound isn't faded out, and an HRTF path renders the direct sound too, " +
                                                     "so it's heard twice. Fade it in after the direct sound, or let the BRIR render the direct sound.", l, p);

                    if (!path.UsesHRTF)
                    {
                        if (path.environments?.Count > 0)
                            Add(ProblemSeverity.Warning, $"{where}: only HRTF paths can have environments; its environments are ignored.", l, p);
                        continue;
                    }

                    CheckNames(path.environments, e => e.name, $"environment in path '{l}/{p}'", (n, m) => Add(ProblemSeverity.Error, m, l, p, n));
                    foreach (var environment in path.environments ?? new List<PathEnvironment>())
                        if (environment != null && environment.UsesRoom && config.FindRoom(environment.room) == null)
                            Add(ProblemSeverity.Error, $"{where}: environment '{environment.name}' needs a room; " +
                                (string.IsNullOrEmpty(environment.room) ? "none is chosen." : $"'{environment.room}' doesn't exist."),
                                l, p, environment.name);

                    if (path.environments?.Count(e => e != null && e.enabled && e.type == EnvironmentType.SDN && e.rendersDirectSound) > 1)
                        Add(ProblemSeverity.Warning, $"{where}: more than one SDN room renders the direct sound, so it's heard several times.", l, p);
                }
            }

            return problems;
        }

        private static bool IsEmpty(ResourceSelection selection) => selection == null || selection.IsEmpty;

        // Reports items with no name, a '/' in their name, or the name of an earlier item, as (name, message).
        private static void CheckNames<T>(List<T> items, Func<T, string> name, string what, Action<string, string> report) where T : class
        {
            var seen = new HashSet<string>();
            foreach (var item in items ?? new List<T>())
            {
                if (item == null) continue;
                string n = name(item);
                if (string.IsNullOrEmpty(n))
                    report(n, $"A {what} has no name and is ignored.");
                else if (n.Contains("/"))
                    report(n, $"The {what} name '{n}' contains '/', which BRT IDs use as a separator.");
                else if (!seen.Add(n))
                    report(n, $"There's more than one {what} named '{n}'; only the first is used.");
            }
        }

        // Creates the listeners, their listener models (paths) and environment models.
        // ApplyRuntimeConfig then tells the plugin which listener to output.
        private static void CreateGraph()
        {
            foreach (var listener in ValidListeners(_activeConfig))
            {
                NativePluginWrapper.BRTCreateListener(listener.name);

                foreach (var path in ValidPaths(listener))
                {
                    string modelID = ModelID(listener.name, path.name);
                    NativePluginWrapper.BRTCreateListenerModel((int)path.model, modelID);
                    NativePluginWrapper.BRTConnectListenerModel(modelID, listener.name);

                    foreach (var environment in ValidEnvironments(path))
                    {
                        string environmentID = EnvironmentID(listener.name, path.name, environment.name);
                        NativePluginWrapper.BRTCreateEnvironmentModel((int)environment.type, environmentID);
                        NativePluginWrapper.BRTConnectEnvironmentModel(environmentID, modelID);
                    }
                }
            }
        }

        /// <summary>
        /// Loads each path's files (skipping those already loaded), applies every path's and
        /// environment's settings, and reconnects the sound sources.
        /// </summary>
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

            foreach (var listener in ValidListeners(_activeConfig))
            {
                foreach (var path in ValidPaths(listener))
                {
                    string modelID = ModelID(listener.name, path.name);
                    bool nearFieldAvailable = false;

                    if (path.UsesHRTF)
                    {
                        LoadResource(BRTResourceType.HRTF, path.hrtf, modelID,
                            file => NativePluginWrapper.BRTLoadHRTF(modelID, file));

                        // Near-field compensation needs a filter at the output rate; without one it's off.
                        if (path.nearField)
                            nearFieldAvailable = LoadResource(BRTResourceType.NFC, path.nearFieldFilter, modelID,
                                file => NativePluginWrapper.BRTLoadNearFieldCompensationFilter(modelID, file)).IsLoaded;
                        else
                            Forget(modelID, BRTResourceType.NFC);
                    }
                    else
                    {
                        var brir = path.brir;
                        var window = path.LoadedWindow.ToNative();
                        LoadResource(BRTResourceType.BRIR, brir, modelID,
                            file => NativePluginWrapper.BRTLoadBRIR(modelID, file, ref window),
                            variant: brir != null ? WindowKey(path.LoadedWindow) : "");
                    }

                    SendParameters(listener, path, nearFieldAvailable);
                }

                // How loud each listener is, and where those at transforms are
                NativePluginWrapper.BRTSetListenerGain(listener.name, Gain(listener));
                if (GetListenerTransform(listener.name) is { } transform)
                    SendTransform(listener.name, transform);
            }

            // Free loaded files no path uses any more
            NativePluginWrapper.BRTTrimResourceCache();
        }

        // A path's and its environments' settings. Those of listeners not heard are switched off,
        // so they aren't rendered.
        private static void SendParameters(ListenerConfiguration listener, RenderPath path, bool nearFieldAvailable)
        {
            bool rendered = IsRendered(listener);
            var parameters = path.ToNative(nearFieldAvailable);
            parameters.enabled &= rendered;
            NativePluginWrapper.BRTSetListenerModelParameters(ModelID(listener.name, path.name), ref parameters);

            foreach (var environment in ValidEnvironments(path))
            {
                var environmentParameters = environment.ToNative(_activeConfig.FindRoom(environment.room));
                environmentParameters.enabled &= rendered;
                string environmentID = EnvironmentID(listener.name, path.name, environment.name);

                // A room switched off is faded out first, and switched off once it has (Tick): cut off, its
                // reverberation clicks
                if (environmentParameters.enabled)
                {
                    _roomsOn.Add(environmentID);
                    _roomsSilencedAt.Remove(environmentID);
                }
                else if (_roomsOn.Remove(environmentID))
                    _roomsSilencedAt[environmentID] = Time.unscaledTime;
                if (_roomsSilencedAt.ContainsKey(environmentID))
                {
                    environmentParameters.enabled = true;
                    environmentParameters.gain = 0f;
                }

                NativePluginWrapper.BRTSetEnvironmentModelParameters(environmentID, ref environmentParameters);
            }
        }

        private static void SendParameters(ListenerConfiguration listener)
        {
            foreach (var path in ValidPaths(listener))
                SendParameters(listener, path, path.UsesHRTF && path.nearField &&
                                               GetResourceStatus(listener.name, path.name, BRTResourceType.NFC).IsLoaded);
        }

        private static string WindowKey(BRIRWindow w) => $"{w.fadeInMs}/{w.fadeInRampMs}/{w.fadeOutMs}/{w.fadeOutRampMs}";

        // --------------------------------------------------------------------
        // Resources
        // --------------------------------------------------------------------

        // Resources are SOFA files (see SofaFile). Each is loaded at the current output sample rate,
        // as PlanResource decides.

        private static readonly Dictionary<(string modelID, BRTResourceType type), ResourceStatus> _statuses = new();

        // What each path has loaded: file, output rate and, for BRIRs, window
        private static readonly Dictionary<(string modelID, BRTResourceType type), string> _loaded = new();

        private static void Forget(string modelID, BRTResourceType type)
        {
            _statuses.Remove((modelID, type));
            _loaded.Remove((modelID, type));
        }

        /// <summary>
        /// Works out which file a resource uses at <paramref name="outputSampleRate"/>, without loading it:
        /// <list type="bullet">
        /// <item>the selected file, if it's recorded at that rate;</item>
        /// <item>otherwise, with matchOutputRate, the version of it that is;</item>
        /// <item>otherwise the selected file, resampled. Near-field filters can't be resampled, so they're Off instead.</item>
        /// </list>
        /// Sample rates are read from the files themselves.
        /// </summary>
        public static ResourceStatus PlanResource(BRTResourceType type, ResourceSelection selection, int outputSampleRate)
        {
#if UNITY_EDITOR
            // Configurations from older versions named files; find them, and versions added since
            selection?.RefreshInEditor(type);
#endif
            var status = new ResourceStatus
            {
                type = type,
                selectedFile = selection?.asset,
                fileSampleRate = -1,
                outputSampleRate = outputSampleRate,
            };

            if (selection == null || selection.IsEmpty)
            {
                status.use = ResourceUse.NotSelected;
                status.message = "No file selected.";
                return status;
            }

            var file = selection.asset;
            if (file == null)
                return Fail(ref status, $"'{selection.oldName}' is named by an older configuration, and isn't among the project's " +
                                        $"{Describe(type)} files. Open the configuration in the Unity editor and choose a file.");

            var info = GetResourceInfo(file);
            if (!info.IsValid)
                return Fail(ref status, WhyUnreadable(file));

            bool expectFIR = type != BRTResourceType.NFC;
            if ((info.isFIR != 0) != expectFIR)
                return Fail(ref status, expectFIR
                    ? $"{file.name} doesn't contain impulse responses."
                    : $"{file.name} doesn't contain near-field compensation filters.");

            status.usedFile = file;
            status.fileSampleRate = info.sampleRate;

            if (info.sampleRate == outputSampleRate)
            {
                status.use = ResourceUse.AsMeasured;
                status.message = $"{file.name} is {Hz(info.sampleRate)} and is used as it is.";
                return status;
            }

            if (selection.matchOutputRate)
            {
                foreach (var version in selection.versions ?? new List<SofaFile>())
                {
                    if (version == null || version == file || GetResourceInfo(version).sampleRate != outputSampleRate)
                        continue;

                    status.use = ResourceUse.Alternative;
                    status.usedFile = version;
                    status.fileSampleRate = outputSampleRate;
                    status.message = $"{version.name} is used: it's the version of {file.name} made for {Hz(outputSampleRate)}.";
                    return status;
                }
            }

            if (type == BRTResourceType.NFC)
            {
                status.use = ResourceUse.Off;
                status.usedFile = null;
                status.message = $"{file.name} is {Hz(info.sampleRate)} but the output is {Hz(outputSampleRate)}. " +
                                 "Near-field compensation filters can't be resampled, so near-field compensation is off. " +
                                 (selection.matchOutputRate
                                     ? $"Add a version made for {Hz(outputSampleRate)} next to it, named like {file.name} but with that rate."
                                     : $"Choose a filter made for {Hz(outputSampleRate)}, or match the output rate.");
                return status;
            }

            status.use = ResourceUse.Resampled;
            status.message = $"{file.name} is {Hz(info.sampleRate)} and is resampled to {Hz(outputSampleRate)}.";
            return status;
        }

        private static string Describe(BRTResourceType type) => type switch
        {
            BRTResourceType.NFC => "near-field filter",
            BRTResourceType.Directivity => "directivity",
            _ => type.ToString(),
        };

        /// <summary>Plans and loads a resource at the current output rate, and reports its status.</summary>
        internal static ResourceStatus LoadResource(BRTResourceType type, ResourceSelection selection, Func<string, bool> load) =>
            LoadResource(type, selection, null, load);

        /// <summary>
        /// Plans and loads a resource into a path at the current output rate, and reports its
        /// status. Skips loading if the path already has the same file loaded the same way.
        /// </summary>
        private static ResourceStatus LoadResource(BRTResourceType type, ResourceSelection selection, string modelID,
            Func<string, bool> load, string variant = "")
        {
            var status = PlanResource(type, selection, AudioSettings.outputSampleRate);
            status.modelID = modelID;

            // Outside Play mode there is nothing to load into; the plan is what will happen.
            if (!CanUsePlugin)
                return status;

            // Unchanged since the last load (e.g. ApplyChanges after an edit to something else): keep it,
            // without loading or logging again. Failed loads are retried.
            var key = (modelID, type);
            string loaded = $"{(status.usedFile != null ? status.usedFile.ContentHash + status.usedFile.GetInstanceID() : "")}|{status.outputSampleRate}|{variant}";
            if (modelID != null && _statuses.TryGetValue(key, out var previous) && _loaded.TryGetValue(key, out var previousLoaded) &&
                previousLoaded == loaded && (previous.IsLoaded || previous.use == status.use))
            {
                _statuses[key] = status;
                return status;
            }

            if (status.IsLoaded)
            {
                if (!SofaFileLocator.TryGetPath(status.usedFile, out string fullPath, out string error))
                    Fail(ref status, error);
                else if (!load(fullPath))
                    Fail(ref status, $"The plugin failed to load {status.usedFile.name}.");
            }

            string label = modelID != null ? $"{modelID} {type}" : type.ToString();
            switch (status.use)
            {
                case ResourceUse.NotSelected:
                    if (modelID != null && type == BRTResourceType.NFC)
                        Logger.LogWarning($"{label}: no file is selected, so near field is off.");
                    else if (modelID != null)
                        Logger.LogError($"{label}: no file is selected, so this path is silent.");
                    break;
                case ResourceUse.Off: Logger.LogWarning($"{label}: {status.message}"); break;
                case ResourceUse.Failed: Logger.LogError($"{label}: {status.message}"); break;
                default: Logger.LogInfo($"{label}: {status.message}"); break;
            }

            if (modelID != null)
            {
                _statuses[key] = status;
                _loaded[key] = loaded;
            }
            ResourceStatusChanged?.Invoke(status);
            return status;
        }

        /// <summary>
        /// Describes a SOFA file's data: what was read when it was imported, otherwise read now.
        /// info.sampleRate is -1 if it can't be read.
        /// </summary>
        public static SofaInfo GetResourceInfo(SofaFile file)
        {
            if (file == null)
                return new SofaInfo { sampleRate = -1 };
            if (file.Info.IsValid)
                return file.Info;

            if (InfoCache.TryGetValue(file, out var info))
                return info;

            info = new SofaInfo { sampleRate = -1 };
            if (SofaFileLocator.TryGetPath(file, out string fullPath, out string error))
            {
                try
                {
                    NativePluginWrapper.BRTGetSofaInfo(fullPath, out info);
                    _pluginUnavailable = null;
                }
                catch (Exception e) when (e is EntryPointNotFoundException || e is DllNotFoundException)
                {
                    // Native plugin missing, or older than the C# scripts: don't cache, it may appear later.
                    _pluginUnavailable = e is DllNotFoundException
                        ? "The BRT native plugin isn't loaded for this platform."
                        : "The loaded BRT native plugin is older than the package's scripts. Restart Unity to load the current one.";
                    return new SofaInfo { sampleRate = -1 };
                }

                if (!info.IsValid)
                    Unreadable[file] = "it isn't a SOFA file BRT can open.";
            }
            else
            {
                Unreadable[file] = error;
            }

            InfoCache[file] = info;
            return info;
        }

        private static readonly Dictionary<SofaFile, SofaInfo> InfoCache = new();

        // Why file information can't be read at all, if that's the case, and why it couldn't be read
        // for particular files.
        private static string _pluginUnavailable;
        private static readonly Dictionary<SofaFile, string> Unreadable = new();

        // Why GetResourceInfo failed for a file.
        private static string WhyUnreadable(SofaFile file)
        {
            if (_pluginUnavailable != null)
                return $"Could not read {file.name}: {_pluginUnavailable}";
            return Unreadable.TryGetValue(file, out var reason)
                ? $"Could not read {file.name}: {reason}"
                : $"Could not read {file.name}.";
        }

        private static ResourceStatus Fail(ref ResourceStatus status, string message)
        {
            status.use = ResourceUse.Failed;
            status.message = message;
            return status;
        }

        private static string Hz(int sampleRate) => $"{sampleRate} Hz";

        // --------------------------------------------------------------------
        // State
        // --------------------------------------------------------------------

        // Gains set by SetListenerGain and SetActiveListener; listeners without one use 1 if active, else 0
        private static readonly Dictionary<string, float> _gains = new();

        // When listeners were faded out: they're rendered until the fade ends
        private static readonly Dictionary<string, float> _silencedAt = new();
        private const float FadeOutSeconds = 0.1f;   // the native fades are 50 ms, and a block for rooms

        // Rooms (environments) on, and when those switched off were faded out: they're rendered until the fade ends
        private static readonly HashSet<string> _roomsOn = new();
        private static readonly Dictionary<string, float> _roomsSilencedAt = new();

        // Listeners at transforms rather than the AudioListener, by name
        private static readonly Dictionary<string, Transform> _transforms = new();

        private static ListenerConfiguration FindValidListener(string listenerName, string what)
        {
            var listener = _activeConfig?.FindListener(listenerName);
            if (listener != null && ValidListeners(_activeConfig).Contains(listener))
                return listener;
            Logger.LogWarning($"No listener '{listenerName}' in configuration '{_activeConfig?.name}' to {what}.");
            return null;
        }

        private static float Gain(ListenerConfiguration listener) =>
            _gains.TryGetValue(listener.name, out var gain) ? gain : listener == _activeConfig.ActiveListener ? 1f : 0f;

        private static bool IsRendered(ListenerConfiguration listener) =>
            Gain(listener) > 0f || _silencedAt.ContainsKey(listener.name);

        private static void ChangeGain(ListenerConfiguration listener, float gain)
        {
            gain = Mathf.Max(0f, gain);
            bool wasRendered = IsRendered(listener);
            float old = Gain(listener);
            _gains[listener.name] = gain;

            if (gain > 0f)
                _silencedAt.Remove(listener.name);
            else if (old > 0f)
                _silencedAt[listener.name] = Time.unscaledTime;

            if (!CanUsePlugin)
                return;
            // Switch its paths on before it fades in; they're switched off once it has faded out (Tick)
            if (gain > 0f && !wasRendered)
                SendParameters(listener);
            NativePluginWrapper.BRTSetListenerGain(listener.name, gain);
        }

        private static void SendTransform(string listenerName, Transform transform)
        {
            if (!CanUsePlugin)
                return;
            // Position and rotation only: BRT reads the matrix as a rigid transform, so a scaled
            // object's scale would move the listener
            var matrix = Matrix4x4.TRS(transform.position, transform.rotation, Vector3.one).inverse;
            NativePluginWrapper.BRTSetListenerMatrix(listenerName, ref matrix);
        }

        private static readonly List<string> _done = new();

        /// <summary>
        /// Keeps BRT's output on the AudioListeners and listeners at their transforms, and stops
        /// rendering listeners that have faded out. Every frame, after Update.
        /// </summary>
        internal static void Tick()
        {
            if (!_initialized)
                return;
            KeepListenerOutput();

            _done.Clear();
            foreach (var (name, transform) in _transforms)
                if (transform != null)
                    SendTransform(name, transform);
                else
                    _done.Add(name);
            foreach (var name in _done)
                SetListenerTransform(name, null);

            _done.Clear();
            foreach (var (name, since) in _silencedAt)
                if (Time.unscaledTime - since >= FadeOutSeconds)
                    _done.Add(name);
            foreach (var name in _done)
            {
                _silencedAt.Remove(name);
                if (_activeConfig?.FindListener(name) is { } listener && CanUsePlugin && ValidListeners(_activeConfig).Contains(listener))
                    SendParameters(listener);
            }

            if (_roomsSilencedAt.Count > 0)
            {
                _done.Clear();
                foreach (var (id, since) in _roomsSilencedAt)
                    if (Time.unscaledTime - since >= FadeOutSeconds)
                        _done.Add(id);
                foreach (var id in _done)
                    _roomsSilencedAt.Remove(id);
                if (_done.Count > 0 && _activeConfig != null && CanUsePlugin)
                    foreach (var listener in ValidListeners(_activeConfig))
                        SendParameters(listener);
            }
        }

        // An enabled AudioListener with BRT's output (see BRTListenerOutput), and when to look again
        private static BRTListenerOutput _output;
        private static float _nextListenerSearch, _nextFailedSearch;

        // Puts a BRTListenerOutput on every AudioListener, enabled or not, so switching cameras
        // doesn't miss a block. Looks again when the enabled one goes, and every second for new ones.
        private static void KeepListenerOutput()
        {
            bool current = _output != null && _output.isActiveAndEnabled && _output.TryGetComponent(out AudioListener enabled) && enabled.enabled;
            float now = Time.unscaledTime;
            if (current ? now < _nextListenerSearch : now < _nextFailedSearch)
                return;
            _nextListenerSearch = now + 1f;

            _output = null;
            foreach (var listener in UnityEngine.Object.FindObjectsByType<AudioListener>(FindObjectsInactive.Include, FindObjectsSortMode.None))
            {
                if (!listener.TryGetComponent(out BRTListenerOutput output))
                {
                    output = listener.gameObject.AddComponent<BRTListenerOutput>();
                    output.hideFlags = HideFlags.HideInInspector | HideFlags.DontSave;
                }
                if (_output == null && listener.isActiveAndEnabled)
                    _output = output;
            }
            if (_output == null)
                _nextFailedSearch = now + 0.25f;
        }

        private static void ClearState()
        {
            _initialized = false;
            _output = null;
            _gains.Clear();
            _silencedAt.Clear();
            _roomsOn.Clear();
            _roomsSilencedAt.Clear();
            _transforms.Clear();
        }

        private static bool IsSpatializerActive()
        {
#if UNITY_EDITOR || UNITY_STANDALONE || UNITY_IOS || UNITY_ANDROID
            return AudioSettings.GetSpatializerPluginName() == SpatializerPluginName;
#else
            return false;
#endif
        }
    }
}