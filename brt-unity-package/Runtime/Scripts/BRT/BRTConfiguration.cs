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
#if UNITY_EDITOR
            changed |= RefreshFilesInEditor();
#endif
            return changed;
        }

        /// <summary>Every file selection, with the type of file it takes.</summary>
        public IEnumerable<(ResourceSelection selection, BRTResourceType type)> FileSelections()
        {
            foreach (var listener in listeners ?? new List<ListenerConfiguration>())
            {
                if (listener == null)
                    continue;
                foreach (var selection in Selections(listener.files))
                    yield return selection;
                foreach (var path in listener.paths ?? new List<RenderPath>())
                    if (path != null)
                        foreach (var selection in Selections(path.fileOverrides))
                            yield return selection;
            }
        }

        private static IEnumerable<(ResourceSelection, BRTResourceType)> Selections(ListenerFiles files)
        {
            if (files == null)
                yield break;
            if (files.HRTF != null) yield return (files.HRTF, BRTResourceType.HRTF);
            if (files.nearFieldFilter != null) yield return (files.nearFieldFilter, BRTResourceType.NFC);
            if (files.BRIR != null) yield return (files.BRIR, BRTResourceType.BRIR);
        }

#if UNITY_EDITOR
        /// <summary>
        /// Finds files older configurations named, and lists each file's versions at other sample
        /// rates as they are in the project now. Returns true if anything changed.
        /// </summary>
        public bool RefreshFilesInEditor()
        {
            bool changed = false;
            foreach (var (selection, type) in FileSelections().ToList())
                changed |= selection.RefreshInEditor(type);
            return changed;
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
