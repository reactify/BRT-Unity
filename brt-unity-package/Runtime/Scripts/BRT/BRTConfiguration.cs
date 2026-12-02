namespace BRT
{
    using System.Collections.Generic;
    using UnityEngine;
#if UNITY_EDITOR
    using UnityEditor;
#endif

    [CreateAssetMenu(menuName = "BRT/Configuration", fileName = "BRTConfiguration")]
    public class BRTConfiguration : ScriptableObject
    {
        [SerializeField] public List<ListenerModel> listenerModels = new();
        [SerializeField] public List<ListenerEnvironmentModel> listenerEnvironmentModels = new();
        [SerializeField] public EnvironmentModel environmentModel;

        private void OnEnable()
        {
            if (listenerModels == null || listenerModels.Count == 0)
            {
                listenerModels.Add(new ListenerModel());
#if UNITY_EDITOR
                EditorUtility.SetDirty(this);
#endif
            }

            if (listenerEnvironmentModels == null || listenerEnvironmentModels.Count == 0)
            {
                listenerEnvironmentModels.Add(new ListenerEnvironmentModel());
#if UNITY_EDITOR
                EditorUtility.SetDirty(this);
#endif
            }
        }

        /// <summary>
        /// Converts resource indices from older configurations to file names.
        /// Returns true if anything changed.
        /// </summary>
        public bool MigrateLegacyResourceIndices()
        {
            bool changed = false;

            if (listenerModels != null)
                foreach (var model in listenerModels)
                    changed |= model != null && model.MigrateLegacyResourceIndices();

            if (listenerEnvironmentModels != null)
                foreach (var model in listenerEnvironmentModels)
                    changed |= model != null && model.MigrateLegacyResourceIndices();

            return changed;
        }
    }
}