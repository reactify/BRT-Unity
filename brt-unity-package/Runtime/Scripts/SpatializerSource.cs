using System.Collections.Generic;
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

        [Tooltip("The directivity: a SOFA file in Resources/Data/Directivity. Empty for the first.")]
        [SerializeField] private ResourceSelection directivity = new ResourceSelection();

        [Tooltip("Draw the source's axes in the Scene view while playing.")]
        [SerializeField] private bool showOrientation;

        private AudioSource audioSource;
        private int instanceId = -1;
        private string loadedDirectivity;
        private string warnedListener;

        /// <summary>The spatializer instance's ID in the plugin, or -1 before Start.</summary>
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
            RefreshInstanceId();
            ApplyRouting();
            ApplyDirectivity();
        }

        private void Update()
        {
            if (!showOrientation)
                return;

            Debug.DrawRay(transform.position, transform.forward * 2f, Color.red);
            Debug.DrawRay(transform.position, transform.up * 2f, Color.green);
            Debug.DrawRay(transform.position, transform.right * 2f, Color.blue);
        }

        /// <summary>Uses a directivity by its index in BRTResourceCatalog.Directivity.</summary>
        public void SetDirectivityIndex(int index) => SetDirectivity(BRTResourceCatalog.GetDirectivity(index));

        /// <summary>Uses a directivity SOFA file from Resources/Data/Directivity (see BRTResourceCatalog).</summary>
        public void SetDirectivity(string file) => SetDirectivity(new ResourceSelection(file));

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
            RefreshInstanceId();
            loadedDirectivity = null;
            ApplyRouting();
            ApplyDirectivity();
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
                var selection = directivity != null && !directivity.IsEmpty
                    ? directivity
                    : new ResourceSelection(BRTResourceCatalog.GetDirectivity(0));

                // Loaded again only when the file or the output rate changes
                string key = $"{selection.file}|{selection.matchOutputRate}|{AudioSettings.outputSampleRate}";
                if (key != loadedDirectivity)
                {
                    DirectivityStatus = BRTSystem.LoadResource(BRTResourceType.Directivity, selection,
                        path => NativePluginWrapper.BRTLoadSourceDirectivityTF(id, path));
                    loadedDirectivity = DirectivityStatus.IsLoaded ? key : null;
                }
            }

            NativePluginWrapper.BRTSetSourceDirectivityEnabled(id, enableDirectivity && DirectivityStatus.IsLoaded);
        }

        private void RefreshInstanceId()
        {
            if (audioSource.GetSpatializerFloat((int)SpatializerParameter.InstanceId, out float idFloat))
                instanceId = Mathf.RoundToInt(idFloat);
            else
                Debug.LogWarning("[BRT] Could not get the spatializer instance ID. Is Spatialize on and the BRT spatializer selected?", this);
        }
    }
}
