namespace BRT
{
    using UnityEngine;

    /// <summary>
    /// A SOFA file in the project (an HRTF, BRIR, near-field compensation filter or directivity),
    /// as imported by the package's SOFA importer. It describes the file but doesn't hold its data,
    /// so configurations can reference many files without loading them: the editor reads the file
    /// itself, and a build copies the files its configurations and scenes use into StreamingAssets
    /// (see SofaFileLocator).
    /// </summary>
    public sealed class SofaFile : ScriptableObject
    {
        [SerializeField] private BRTResourceType type;
        [SerializeField] private SofaInfo info = new SofaInfo { sampleRate = -1 };
        [SerializeField] private string contentHash;

        /// <summary>What the file is used as, set in its import settings.</summary>
        public BRTResourceType Type => type;

        /// <summary>
        /// What the file contains, read when it was imported. sampleRate is -1 if it couldn't be
        /// read then, for example because the native plugin wasn't loaded; BRTSystem.GetResourceInfo
        /// reads it again.
        /// </summary>
        public SofaInfo Info => info;

        /// <summary>
        /// Identifies the file's contents. Copies of the file are named by it, so a file replaced
        /// under the same name is never mistaken for its old copy.
        /// </summary>
        public string ContentHash => contentHash;

        /// <summary>For the importer.</summary>
        public static SofaFile Create(string name, BRTResourceType type, SofaInfo info, string contentHash)
        {
            var file = CreateInstance<SofaFile>();
            file.name = name;
            file.type = type;
            file.info = info;
            file.contentHash = contentHash;
            return file;
        }
    }
}
