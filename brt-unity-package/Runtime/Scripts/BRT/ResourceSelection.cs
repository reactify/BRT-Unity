using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using UnityEngine.Serialization;

namespace BRT
{
    /// <summary>
    /// A SOFA file chosen for a resource. When the output's sample rate differs from the file's,
    /// another version of the same data made for the output rate is used if there is one;
    /// otherwise the file is resampled, except near-field filters, which can't be
    /// (see BRTSystem.PlanResource).
    /// </summary>
    [System.Serializable]
    public class ResourceSelection
    {
        public SofaFile asset;

        /// <summary>
        /// Use one of <see cref="versions"/> when it's made for the output rate. Off to always use
        /// <see cref="asset"/>, resampled if needed.
        /// </summary>
        [Tooltip("Use the version of this file made for the output sample rate, if there is one.")]
        public bool matchOutputRate = true;

        /// <summary>
        /// The same data at other sample rates: files in the asset's folder named like it except
        /// for the rate (e.g. "Foo_44100Hz" for "Foo_48000Hz"). Kept up to date by the editor while
        /// matchOutputRate is on, and referenced so builds include them.
        /// </summary>
        public List<SofaFile> versions = new List<SofaFile>();

        // Older configurations named files in Resources/Data instead. The editor finds them among
        // the project's SOFA files (see RefreshInEditor).
        /// <summary>The file an older configuration named, until the editor finds it.</summary>
        [FormerlySerializedAs("file"), HideInInspector] public string oldName;
        [FormerlySerializedAs("alternatives"), SerializeField, HideInInspector] internal List<string> oldAlternatives = new List<string>();

        public ResourceSelection() { }

        public ResourceSelection(SofaFile asset) { this.asset = asset; }

        public bool IsEmpty => asset == null && string.IsNullOrEmpty(oldName);

        /// <summary>The chosen file's name, for messages.</summary>
        public string Name => asset != null ? asset.name : oldName;

        /// <summary>A copy that can be changed separately.</summary>
        public ResourceSelection Clone() => CopyTo(new ResourceSelection());

        protected T CopyTo<T>(T copy) where T : ResourceSelection
        {
            copy.asset = asset;
            copy.matchOutputRate = matchOutputRate;
            copy.versions = versions != null ? new List<SofaFile>(versions) : new List<SofaFile>();
            copy.oldName = oldName;
            copy.oldAlternatives = oldAlternatives != null ? new List<string>(oldAlternatives) : new List<string>();
            return copy;
        }

#if UNITY_EDITOR
        /// <summary>
        /// Finds the file an older configuration named, and lists the asset's versions at other
        /// sample rates as they are in the project now. Returns true if anything changed.
        /// </summary>
        public bool RefreshInEditor(BRTResourceType type)
        {
            bool changed = false;

            if (asset == null && !string.IsNullOrEmpty(oldName))
            {
                asset = SofaLibrary.FindByOldName(type, oldName);
                changed |= asset != null;
            }

            // Once converted, the old names have no use. Versions are found by name now.
            if (asset != null && (!string.IsNullOrEmpty(oldName) || oldAlternatives?.Count > 0))
            {
                oldName = "";
                oldAlternatives = new List<string>();
                changed = true;
            }

            var current = asset != null && matchOutputRate
                ? SofaLibrary.Versions(asset).Where(v => v != asset).ToList()
                : new List<SofaFile>();
            if (versions == null || !versions.SequenceEqual(current))
            {
                versions = current;
                changed = true;
            }

            return changed;
        }
#endif
    }
}
