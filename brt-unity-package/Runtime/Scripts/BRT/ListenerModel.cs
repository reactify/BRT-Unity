using System.Collections.Generic;
using UnityEngine;

namespace BRT
{
    /// <summary>A listener model in the older configuration format (see BRTConfiguration.Upgrade).</summary>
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
                    HRTF.oldName = BRTResourceCatalog.FileFromLegacyIndex(BRTResourceType.HRTF, HRTFResourceIndex);
                HRTFResourceIndex = -1;
                changed = true;
            }

            if (NFCResourceIndex >= 0)
            {
                if (NFC.IsEmpty)
                    NFC.oldName = BRTResourceCatalog.FileFromLegacyIndex(BRTResourceType.NFC, NFCResourceIndex);
                NFCResourceIndex = -1;
                changed = true;
            }

            return changed;
        }
    }

}
