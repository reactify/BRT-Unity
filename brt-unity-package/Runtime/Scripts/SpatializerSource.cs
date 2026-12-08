using System.Collections.Generic;
using System.Linq;
using UnityEngine;

namespace BRT
{
    /// <summary>
    /// Optional settings for a spatialized AudioSource. Without this component a source is heard
    /// by every path of every listener; with it, it can be heard by one listener only, leave out
    /// paths, and use a directivity.
    /// </summary>
    [DisallowMultipleComponent]
    [RequireComponent(typeof(AudioSource))]
    [AddComponentMenu("BRT/Spatializer Source")]
    public sealed class SpatializerSource : MonoBehaviour
    {
        [Tooltip("The listener that hears this source. Empty for every listener.")]
        [SerializeField] private string listener = "";

        [Tooltip("Paths, by name, that don't render this source.")]
        [SerializeField] private List<string> excludedPaths = new List<string>();

        [Tooltip("Filter the source by the direction it faces, with a directivity.")]
        [SerializeField] private bool enableDirectivity;

        [Tooltip("The directivity: a SOFA file imported as a directivity.")]
        [SerializeField] private ResourceSelection directivity = new ResourceSelection();

        [Tooltip("Draw the direction the source faces, which its directivity depends on: forward in blue, up in green, " +
                 "right in red. Shown in the Scene view, and in the Game view with Gizmos on.")]
        [SerializeField] private bool showOrientation;

        private AudioSource audioSource;
        private int instanceId = -1;
        private string loadedDirectivity;
        private string warnedListener;
        private bool spatialized;

        /// <summary>The spatializer instance's ID in the plugin, or -1 without one.</summary>
        public int InstanceId => instanceId;

        /// <summary>The listener that hears this source, or empty for every listener.</summary>
        public string Listener
        {
            get => listener;
            set { listener = value ?? ""; ApplyRouting(); }
        }

        /// <summary>The paths, by name, that don't render this source.</summary>
        public IReadOnlyList<string> ExcludedPaths => excludedPaths;

        public bool IsPathEnabled(string path) => !excludedPaths.Contains(path);

        /// <summary>Whether a path (by name, in every listener) renders this source.</summary>
        public void SetPathEnabled(string path, bool enabled)
        {
            excludedPaths.RemoveAll(p => p == path);
            if (!enabled)
                excludedPaths.Add(path);
            ApplyRouting();
        }

        public bool DirectivityEnabled
        {
            get => enableDirectivity;
            set { enableDirectivity = value; ApplyDirectivity(); }
        }

        /// <summary>How this source's directivity is used, as of the last time it was loaded.</summary>
        public ResourceStatus DirectivityStatus { get; private set; }

        private void OnValidate()
        {
#if UNITY_EDITOR
            // Not now: OnValidate also runs while prefabs are imported, when assets can't be looked up
            UnityEditor.EditorApplication.delayCall += () =>
            {
                if (this != null && RefreshInEditor())
                    UnityEditor.EditorUtility.SetDirty(this);
            };
#endif
            if (!Application.isPlaying || audioSource == null) return;
            ApplyRouting();
            ApplyDirectivity();
        }

        private void Awake()
        {
            audioSource = GetComponent<AudioSource>();
        }

        private void OnEnable()
        {
            BRTSystem.GraphRebuilt += OnGraphRebuilt;
        }

        private void OnDisable()
        {
            BRTSystem.GraphRebuilt -= OnGraphRebuilt;
        }

        private void Start()
        {
            if (!SyncInstance(force: true) && audioSource.spatialize)
                Debug.LogWarning("[BRT] Could not get the spatializer instance ID. Is the BRT spatializer selected?", this);
        }

        private void Update() => SyncInstance();

        private void OnDrawGizmos()
        {
            if (!showOrientation)
                return;

            var position = transform.position;
            var forward = position + transform.forward * 2f;
            Gizmos.color = Color.blue;
            Gizmos.DrawLine(position, forward);
            Gizmos.DrawLine(forward, forward - transform.forward * 0.3f + transform.right * 0.15f);
            Gizmos.DrawLine(forward, forward - transform.forward * 0.3f - transform.right * 0.15f);
            Gizmos.color = Color.green;
            Gizmos.DrawLine(position, position + transform.up);
            Gizmos.color = Color.red;
            Gizmos.DrawLine(position, position + transform.right);
        }

        /// <summary>
        /// Uses a directivity: a SOFA file imported as one. Its version made for the output sample
        /// rate is used if there is one, otherwise it's resampled (see BRTSystem.PlanResource).
        /// In a build, only files a scene or configuration references are included.
        /// </summary>
        public void SetDirectivity(SofaFile file)
        {
            var selection = new ResourceSelection(file);
#if UNITY_EDITOR
            selection.RefreshInEditor(BRTResourceType.Directivity);
#endif
            SetDirectivity(selection);
        }

        /// <summary>
        /// Uses a directivity, its version made for the output sample rate if there is one,
        /// otherwise resampled (see BRTSystem.PlanResource). Loaded while directivity is enabled.
        /// </summary>
        public void SetDirectivity(ResourceSelection selection)
        {
            directivity = selection ?? new ResourceSelection();
            ApplyDirectivity();
        }

        // The graph is recreated when the audio configuration or the configuration changes, and the
        // spatializer instance may have a new ID.
        private void OnGraphRebuilt()
        {
            if (audioSource == null) return;
            SyncInstance(force: true);
        }

        // Applies the settings to a new spatializer instance: Unity creates one, without them, when
        // Spatialize is turned off and on, and IDs are reused. Returns whether there is an instance.
        private bool SyncInstance(bool force = false)
        {
            bool wasSpatialized = spatialized;
            spatialized = audioSource.spatialize;
            int id = spatialized && audioSource.GetSpatializerFloat((int)SpatializerParameter.InstanceId, out float idFloat)
                ? Mathf.RoundToInt(idFloat)
                : -1;
            if (force || id != instanceId || spatialized && !wasSpatialized)
            {
                instanceId = id;
                loadedDirectivity = null;
                ApplyRouting();
                ApplyDirectivity();
            }
            return id >= 0;
        }

        private void ApplyRouting()
        {
            if (instanceId < 0) return;

            // A listener the configuration doesn't have (e.g. after switching configuration) would
            // make the source silent; it's heard by every listener instead.
            string routed = listener;
            var config = BRTSystem.ActiveConfig;
            if (!string.IsNullOrEmpty(listener) && config != null && config.FindListener(listener) == null)
            {
                if (warnedListener != listener)
                    Debug.LogWarning($"[BRT] Configuration '{config.name}' has no listener '{listener}', " +
                                     $"so '{name}' is heard by every listener.", this);
                warnedListener = listener;
                routed = "";
            }

            BRTSystem.RouteSource(instanceId, routed, excludedPaths);
        }

        private void ApplyDirectivity()
        {
            if (instanceId < 0) return;

            string id = instanceId.ToString();
            if (enableDirectivity)
            {
                var selection = directivity ?? new ResourceSelection();

                // Loaded again only when the file or the output rate changes
                string key = $"{(selection.asset != null ? selection.asset.GetInstanceID() : 0)}|{selection.matchOutputRate}|{AudioSettings.outputSampleRate}";
                if (key != loadedDirectivity)
                {
                    DirectivityStatus = BRTSystem.LoadResource(BRTResourceType.Directivity, selection,
                        path => NativePluginWrapper.BRTLoadSourceDirectivityTF(id, path));
                    loadedDirectivity = DirectivityStatus.IsLoaded ? key : null;
                }
            }

            NativePluginWrapper.BRTSetSourceDirectivityEnabled(id, enableDirectivity && DirectivityStatus.IsLoaded);
        }

#if UNITY_EDITOR
        private void Reset() => RefreshInEditor();

        /// <summary>
        /// Converts a directivity named by an older version, and lists the file's versions at other
        /// sample rates. Without a file, takes the package's directivity, as older versions did.
        /// Returns true if anything changed.
        /// </summary>
        public bool RefreshInEditor()
        {
            directivity ??= new ResourceSelection();
            bool changed = false;
            if (directivity.IsEmpty)
            {
                directivity.asset = SofaLibrary.OfType(BRTResourceType.Directivity).FirstOrDefault(SofaLibrary.IsBundled)
                                    ?? SofaLibrary.OfType(BRTResourceType.Directivity).FirstOrDefault();
                changed = directivity.asset != null;
            }
            return directivity.RefreshInEditor(BRTResourceType.Directivity) | changed;
        }
#endif
    }
}
