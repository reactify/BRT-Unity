using System.Collections.Generic;
using UnityEngine;

namespace BRT
{
    /// <summary>
    /// A SOFA file chosen for a resource (see BRTResourceCatalog), plus optional alternatives:
    /// recordings of the same data at other sample rates. When the output's sample rate differs
    /// from the file's, an alternative recorded at the output rate is used if one is listed.
    /// Otherwise the file is resampled, except NFC filters, which can't be (see BRTSystem.PlanResource).
    /// </summary>
    [System.Serializable]
    public class ResourceSelection
    {
        public string file;
        public List<string> alternatives = new List<string>();

        public ResourceSelection() { }

        public ResourceSelection(string file) { this.file = file; }

        public bool IsEmpty => string.IsNullOrEmpty(file);
    }

    [System.Serializable]
    public class ListenerModel
    {
        public string modelID;
        public string listenerID;

        public ResourceSelection HRTF = new ResourceSelection();
        public ResourceSelection NFC = new ResourceSelection();

        // Legacy: index into the alphabetical list of resource files. Migrated to the selections above.
        [HideInInspector] public int HRTFResourceIndex = -1;
        [HideInInspector] public int NFCResourceIndex = -1;

        public ListenerModelParameters parameters;

        public ListenerModel()
        {
            parameters = ListenerModelParameters.Default();
        }

        internal bool MigrateLegacyResourceIndices()
        {
            bool changed = false;
            HRTF ??= new ResourceSelection();
            NFC ??= new ResourceSelection();

            if (HRTFResourceIndex >= 0)
            {
                if (HRTF.IsEmpty)
                    HRTF.file = BRTResourceCatalog.FileFromLegacyIndex(BRTResourceType.HRTF, HRTFResourceIndex);
                HRTFResourceIndex = -1;
                changed = true;
            }

            if (NFCResourceIndex >= 0)
            {
                if (NFC.IsEmpty)
                    NFC.file = BRTResourceCatalog.FileFromLegacyIndex(BRTResourceType.NFC, NFCResourceIndex);
                NFCResourceIndex = -1;
                changed = true;
            }

            return changed;
        }
    }

}
