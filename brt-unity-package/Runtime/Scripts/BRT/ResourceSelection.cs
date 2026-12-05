using System.Collections.Generic;
using UnityEngine;

namespace BRT
{
    /// <summary>
    /// A SOFA file chosen for a resource (see BRTResourceCatalog). When the output's sample rate
    /// differs from the file's, another version of the same data made for the output rate is used
    /// if there is one; otherwise the file is resampled, except NFC filters, which can't be
    /// (see BRTSystem.PlanResource).
    /// </summary>
    [System.Serializable]
    public class ResourceSelection
    {
        public string file;

        /// <summary>
        /// Use a file whose name differs from <see cref="file"/> only in the sample rate, when it's
        /// made for the output rate (e.g. "Foo_44100Hz.sofa" for "Foo_48000Hz.sofa"). Off to always
        /// use <see cref="file"/>, resampled if needed.
        /// </summary>
        [Tooltip("Use the version of this file made for the output sample rate, if there is one.")]
        public bool matchOutputRate = true;

        /// <summary>
        /// Other files with the same data at other sample rates, for names that don't follow the
        /// "_48000Hz" pattern. Tried before same-named files.
        /// </summary>
        public List<string> alternatives = new List<string>();

        public ResourceSelection() { }

        public ResourceSelection(string file) { this.file = file; }

        public bool IsEmpty => string.IsNullOrEmpty(file);

        /// <summary>Drops alternatives that matchOutputRate finds anyway. Returns true if any were dropped.</summary>
        internal bool DropRedundantAlternatives(BRTResourceType type)
        {
            if (!matchOutputRate || alternatives == null || alternatives.Count == 0 || IsEmpty)
                return false;

            var sameNamed = new HashSet<string>(BRTResourceCatalog.SameNameAtOtherRates(type, file));
            return alternatives.RemoveAll(a => sameNamed.Contains(a)) > 0;
        }
    }
}
