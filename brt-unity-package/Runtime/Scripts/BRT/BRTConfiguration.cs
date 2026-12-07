namespace BRT
{
    using System.Collections.Generic;
    using System.Linq;
    using UnityEngine;

    /// <summary>
    /// A BRT setup: listeners, each with rendering paths (BRT listener models) and the data files
    /// they use, plus the rooms their environment models share. Sound sources feed every path of
    /// every listener; you hear the active listener.
    /// </summary>
    [CreateAssetMenu(menuName = "BRT/Configuration", fileName = "BRTConfiguration")]
    public class BRTConfiguration : ScriptableObject
    {
        public List<ListenerConfiguration> listeners = new List<ListenerConfiguration>
        {
            new ListenerConfiguration { paths = { new RenderPath() } }
        };

        [Tooltip("The listener you hear. Empty for the first.")]
        public string activeListener;

        /// <summary>Rooms for SDN and ISM environments, by name.</summary>
        public List<Room> rooms = new List<Room>();

        // Older format: one listener model, one listener model for the BRIR and one environment
        // model. Converted to listeners by Upgrade, then left empty.
        [SerializeField, HideInInspector] internal List<ListenerModel> listenerModels = new List<ListenerModel>();
        [SerializeField, HideInInspector] internal List<ListenerEnvironmentModel> listenerEnvironmentModels = new List<ListenerEnvironmentModel>();
        [SerializeField, HideInInspector] internal EnvironmentModel environmentModel;

        /// <summary>The listener you hear: the one named activeListener, otherwise the first.</summary>
        public ListenerConfiguration ActiveListener
        {
            get
            {
                if (listeners == null || listeners.Count == 0)
                    return null;
                return FindListener(activeListener) ?? listeners[0];
            }
        }

        public ListenerConfiguration FindListener(string listenerName) =>
            string.IsNullOrEmpty(listenerName) ? null : listeners?.Find(l => l != null && l.name == listenerName);

        public Room FindRoom(string roomName) =>
            string.IsNullOrEmpty(roomName) ? null : rooms?.Find(r => r != null && r.name == roomName);

        /// <summary>
        /// Converts a configuration saved in an older format: the fixed listener model, BRIR model
        /// and environment model to a listener with paths, and, in the editor, files named in
        /// Resources/Data to the project's SOFA files (see ResourceSelection.RefreshInEditor).
        /// Returns true if anything changed.
        /// </summary>
        public bool Upgrade()
        {
            bool changed = UpgradeModels();
            changed |= UpgradeFiles();
#if UNITY_EDITOR
            changed |= RefreshFilesInEditor();
#endif
            return changed;
        }

        /// <summary>Every path's file selections, with the type of file each takes.</summary>
        public IEnumerable<(ResourceSelection selection, BRTResourceType type)> FileSelections() => Selections(usedOnly: false);

        /// <summary>
        /// The file selections paths use: an HRTF path's HRTF, its near-field filter while near
        /// field is on, and a BRIR path's BRIR. Paths that are off count, as they can be switched
        /// on while playing. A near-field filter kept while near field is off isn't loaded or built.
        /// </summary>
        public IEnumerable<(ResourceSelection selection, BRTResourceType type)> UsedFileSelections() => Selections(usedOnly: true);

        private IEnumerable<(ResourceSelection selection, BRTResourceType type)> Selections(bool usedOnly)
        {
            foreach (var listener in listeners ?? new List<ListenerConfiguration>())
                foreach (var path in listener?.paths ?? new List<RenderPath>())
                {
                    if (path == null)
                        continue;
                    if (path.UsesHRTF)
                    {
                        if (path.hrtf != null) yield return (path.hrtf, BRTResourceType.HRTF);
                        if (path.nearFieldFilter != null && (path.nearField || !usedOnly)) yield return (path.nearFieldFilter, BRTResourceType.NFC);
                    }
                    else if (path.brir != null)
                        yield return (path.brir, BRTResourceType.BRIR);
                }
        }

        /// <summary>The files the used selections can load: each chosen file and its versions at other sample rates.</summary>
        public IEnumerable<SofaFile> UsedFiles() => UsedFileSelections()
            .SelectMany(f => new[] { f.selection.asset }.Concat(f.selection.versions ?? new List<SofaFile>()))
            .Where(f => f != null)
            .Distinct();

        // Older configurations gave listeners files that their paths used unless they had their
        // own. Each path now has its own: the one it used.
        private bool UpgradeFiles()
        {
            bool changed = false;
            foreach (var listener in listeners ?? new List<ListenerConfiguration>())
            {
                if (listener == null)
                    continue;
                var shared = listener.files ?? new ListenerFiles();

                foreach (var path in listener.paths ?? new List<RenderPath>())
                {
                    if (path == null)
                        continue;
                    var own = path.fileOverrides ?? new ListenerFiles();
                    if (path.UsesHRTF)
                    {
                        changed |= Take(ref path.hrtf, own.HRTF, shared.HRTF);
                        changed |= Take(ref path.nearFieldFilter, own.nearFieldFilter, shared.nearFieldFilter);
                    }
                    else
                    {
                        ResourceSelection brir = path.brir;
                        if (Take(ref brir, own.BRIR, shared.BRIR))
                        {
                            path.brir = (BRIRSelection)brir;
                            changed = true;
                        }
                    }
                    if (!own.IsEmpty)
                    {
                        path.fileOverrides = new ListenerFiles();
                        changed = true;
                    }
                }

                if (!shared.IsEmpty)
                {
                    listener.files = new ListenerFiles();
                    changed = true;
                }
            }
            return changed;
        }

        // An empty selection takes a copy of the path's own old file, or else the listener's.
        private static bool Take(ref ResourceSelection selection, ResourceSelection own, ResourceSelection listeners)
        {
            if (!IsEmpty(selection))
                return false;
            var from = !IsEmpty(own) ? own : listeners;
            if (IsEmpty(from))
                return false;
            selection = from is BRIRSelection brir ? brir.Clone() : from.Clone();
            return true;
        }

        private static bool IsEmpty(ResourceSelection selection) => selection == null || selection.IsEmpty;

#if UNITY_EDITOR
        /// <summary>
        /// Gives every path its files, the package's until others are chosen, finds files older
        /// configurations named, and lists each file's versions at other sample rates as they are
        /// in the project now. Returns true if anything changed.
        /// </summary>
        public bool RefreshFilesInEditor()
        {
            bool changed = false;
            foreach (var listener in listeners ?? new List<ListenerConfiguration>())
                foreach (var path in listener?.paths ?? new List<RenderPath>())
                {
                    if (path == null)
                        continue;
                    if (path.UsesHRTF)
                    {
                        changed |= Default(ref path.hrtf, BRTResourceType.HRTF);
                        changed |= Default(ref path.nearFieldFilter, BRTResourceType.NFC);
                    }
                    else
                    {
                        ResourceSelection brir = path.brir;
                        if (Default(ref brir, BRTResourceType.BRIR))
                        {
                            path.brir = (BRIRSelection)brir;
                            changed = true;
                        }
                    }
                }

            foreach (var (selection, type) in FileSelections().ToList())
                changed |= selection.RefreshInEditor(type);
            return changed;
        }

        private static bool Default(ref ResourceSelection selection, BRTResourceType type)
        {
            if (!IsEmpty(selection))
                return false;
            selection = SofaLibrary.DefaultSelection(type) ?? selection;
            return !IsEmpty(selection);
        }
#endif

        /// <summary>True if saved with the fixed models of an older format, which Upgrade converts.</summary>
        public bool HasOldModels => listenerModels != null && listenerModels.Count > 0 ||
                                      listenerEnvironmentModels != null && listenerEnvironmentModels.Count > 0;

        private bool UpgradeModels()
        {
            if (!HasOldModels)
                return false;

            var listener = new ListenerConfiguration();
            rooms ??= new List<Room>();

            var model = listenerModels?.Count > 0 ? listenerModels[0] : null;
            if (model != null)
            {
                model.MigrateLegacyResourceIndices();
                listener.name = string.IsNullOrEmpty(model.listenerID) ? listener.name : model.listenerID;
                // HRTFs and BRIRs keep the chosen file, as before; versions at other rates may differ in level.
                listener.files.HRTF = Copy(model.HRTF);
                listener.files.HRTF.matchOutputRate = false;
                listener.files.nearFieldFilter = Copy(model.NFC);
                listener.paths.Add(PathFrom(model.modelID, "Direct_Path", model.parameters));
            }

            var brirModel = listenerEnvironmentModels?.Count > 0 ? listenerEnvironmentModels[0] : null;
            if (brirModel != null)
            {
                brirModel.MigrateLegacyResourceIndices();
                var brir = Copy(brirModel.BRIR);
                listener.files.BRIR = new BRIRSelection { asset = brir.asset, oldName = brir.oldName, matchOutputRate = false };
                listener.paths.Add(PathFrom(brirModel.modelID, "Reverb_Path", brirModel.parameters));
            }

            var environment = environmentModel;
            if (environment != null && environment.parameters.type != EnvironmentModelType.NoEnvironment)
            {
                // Kept even if it names a BRIR path, where it's ignored (Validate reports it), so nothing is lost.
                var path = listener.FindPath(environment.listenerModelID);
                if (path != null)
                {
                    var p = environment.parameters;
                    string roomName = null;
                    var type = (EnvironmentType)p.type;
                    if (type == EnvironmentType.SDN || type == EnvironmentType.ISM)
                    {
                        roomName = UniqueRoomName("Room");
                        var room = new Room { name = roomName, size = new Vector3(p.roomLength, p.roomWidth, p.roomHeight) };
                        for (int wall = 0; wall < Room.WallCount; wall++)
                            for (int band = 0; band < Room.BandCount; band++)
                            {
                                int i = wall * Room.BandCount + band;
                                room.walls[wall].absorption[band] =
                                    p.wallAbsorptionCoefficients != null && i < p.wallAbsorptionCoefficients.Length ? p.wallAbsorptionCoefficients[i] : 0f;
                            }
                        rooms.Add(room);
                    }

                    path.environments.Add(new PathEnvironment
                    {
                        name = string.IsNullOrEmpty(environment.modelID) ? "Environment" : environment.modelID,
                        type = type,
                        enabled = p.enabled,
                        gain = p.gain,
                        directPath = p.directPathEnabled,
                        reverbPath = p.reverbPathEnabled,
                        propagationDelay = p.propagationDelayEnabled,
                        distanceAttenuation = p.distanceAttenuationEnabled,
                        distanceAttenuationDb = p.distanceAttenuationFactor,
                        room = roomName,
                    });
                }
            }

            listeners = new List<ListenerConfiguration> { listener };
            activeListener = "";
            listenerModels = new List<ListenerModel>();
            listenerEnvironmentModels = new List<ListenerEnvironmentModel>();
            environmentModel = null;
            return true;
        }

        private static RenderPath PathFrom(string modelID, string fallbackName, ListenerModelParameters p) => new RenderPath
        {
            name = string.IsNullOrEmpty(modelID) ? fallbackName : modelID,
            model = (PathModel)p.type,
            enabled = p.enabled,
            gain = p.gain,
            spatialization = p.spatializationEnabled,
            interpolation = p.interpolationEnabled,
            itd = p.itdSimulationEnabled,
            nearField = p.nearFieldEffectEnabled,
            parallaxCorrection = p.parallaxCorrectionEnabled,
            distanceAttenuation = p.distanceAttenuationEnabled,
        };

        private static ResourceSelection Copy(ResourceSelection selection) =>
            selection != null ? selection.Clone() : new ResourceSelection();

        private string UniqueRoomName(string baseName)
        {
            string candidate = baseName;
            for (int i = 2; FindRoom(candidate) != null; i++)
                candidate = $"{baseName} {i}";
            return candidate;
        }
    }
}
