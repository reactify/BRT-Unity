using UnityEngine;

namespace BRT
{
    [System.Serializable]
    public class ListenerEnvironmentModel
    {
        public string modelID;
        public string listenerID;

        public ResourceSelection BRIR = new ResourceSelection();

        // Legacy: index into the alphabetical list of resource files. Migrated to the selection above.
        [HideInInspector] public int BRIRResourceIndex = -1;

        public ListenerModelParameters parameters;

        public ListenerEnvironmentModel()
        {
            parameters = ListenerModelParameters.Default();
        }

        internal bool MigrateLegacyResourceIndices()
        {
            BRIR ??= new ResourceSelection();

            if (BRIRResourceIndex < 0)
                return false;

            if (BRIR.IsEmpty)
                BRIR.oldName = BRTResourceCatalog.FileFromLegacyIndex(BRTResourceType.BRIR, BRIRResourceIndex);
            BRIRResourceIndex = -1;
            return true;
        }
    }
}
