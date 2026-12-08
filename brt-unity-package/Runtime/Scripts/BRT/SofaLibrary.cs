#if UNITY_EDITOR
namespace BRT
{
    using System;
    using System.Collections.Generic;
    using System.IO;
    using System.Linq;
    using UnityEditor;

    /// <summary>
    /// The SOFA files in the project, for the editor: what the pickers list, the versions of a
    /// file at other sample rates, and the files older configurations named.
    /// </summary>
    public static class SofaLibrary
    {
        /// <summary>Where the package's own files are.</summary>
        public const string BundledFolder = "Packages/co.uk.reactify.brt-unity/Data/";

        private static List<SofaFile> _all;
        private static readonly Dictionary<SofaFile, string> _locations = new Dictionary<SofaFile, string>();
        private static readonly Dictionary<BRTResourceType, List<SofaFile[]>> _groups = new Dictionary<BRTResourceType, List<SofaFile[]>>();

        /// <summary>Forgets the files found, after SOFA files are imported, moved or deleted.</summary>
        public static void Invalidate()
        {
            _all = null;
            _locations.Clear();
            _groups.Clear();
        }

        public static IReadOnlyList<SofaFile> All()
        {
            if (_all == null)
            {
                _all = AssetDatabase.FindAssets("t:" + nameof(SofaFile))
                    .Select(AssetDatabase.GUIDToAssetPath)
                    .Distinct()
                    .Select(AssetDatabase.LoadAssetAtPath<SofaFile>)
                    .Where(f => f != null)
                    .OrderBy(f => IsBundled(f) ? 1 : 0)
                    .ThenBy(Location, StringComparer.Ordinal)
                    .ThenBy(f => f.name, StringComparer.Ordinal)
                    .ToList();
            }
            return _all;
        }

        public static IEnumerable<SofaFile> OfType(BRTResourceType type) => All().Where(f => f.Type == type);

        public static bool IsBundled(SofaFile file) => AssetDatabase.GetAssetPath(file).StartsWith(BundledFolder, StringComparison.Ordinal);

        /// <summary>
        /// The folder a file is in, for menus: "BRT/HRTF" for the package's own files, otherwise its
        /// folder under Assets.
        /// </summary>
        public static string Location(SofaFile file)
        {
            if (_locations.TryGetValue(file, out var location))
                return location;
            return _locations[file] = FindLocation(file);
        }

        private static string FindLocation(SofaFile file)
        {
            string folder = Path.GetDirectoryName(AssetDatabase.GetAssetPath(file))?.Replace('\\', '/') ?? "";
            if (folder.StartsWith(BundledFolder, StringComparison.Ordinal) || folder + "/" == BundledFolder)
                return "BRT/" + folder.Substring(Math.Min(folder.Length, BundledFolder.Length));
            if (folder.StartsWith("Assets/", StringComparison.Ordinal))
                return folder.Substring("Assets/".Length);
            return folder;
        }

        /// <summary>
        /// The sample rate in a file's header, or 0 if it can't be read. Versions are grouped by the
        /// rates in their names, but chosen and labelled by this one, as BRTSystem.PlanResource does.
        /// </summary>
        public static int SampleRate(SofaFile file)
        {
            var info = BRTSystem.GetResourceInfo(file);
            return info.IsValid ? info.sampleRate : 0;
        }

        /// <summary>The versions of a file's data: files in its folder named like it except for the sample rate, sorted by rate.</summary>
        public static SofaFile[] Versions(SofaFile file)
        {
            if (file == null)
                return new SofaFile[0];

            var (stem, rate) = BRTResourceCatalog.SplitSampleRate(file.name);
            if (rate == 0)
                return new[] { file };

            string folder = Location(file);
            return OfType(file.Type)
                .Where(f => f == file || Location(f) == folder && BRTResourceCatalog.SplitSampleRate(f.name) is var s && s.sampleRate != 0 && s.stem == stem)
                .OrderBy(SampleRate)
                .ThenBy(f => f.name, StringComparer.Ordinal)
                .ToArray();
        }

        /// <summary>The files of a type grouped by data (see Versions), in menu order.</summary>
        public static List<SofaFile[]> Groups(BRTResourceType type)
        {
            if (_groups.TryGetValue(type, out var cached))
                return cached;

            var groups = _groups[type] = new List<SofaFile[]>();
            var seen = new HashSet<SofaFile>();
            foreach (var file in OfType(type))
            {
                if (seen.Contains(file))
                    continue;
                var versions = Versions(file);
                foreach (var version in versions)
                    seen.Add(version);
                groups.Add(versions);
            }
            return groups;
        }

        /// <summary>
        /// What a new listener or BRIR path starts with: the package's 256-sample IRCAM 1008 HRTF,
        /// its 1.95 m near-field filters (the HRTFs' measurement distance) and the library BRIR.
        /// The HRTF and BRIR stay at 48 kHz, as the package's other versions differ in level.
        /// Null if the project has no file of the type.
        /// </summary>
        public static ResourceSelection DefaultSelection(BRTResourceType type)
        {
            var (name, match) = type switch
            {
                BRTResourceType.HRTF => ("3DTI_HRTF_IRC1008_256s_48000Hz", false),
                BRTResourceType.NFC => ("NearFieldCompensation_ILD_1.95m_48Khz", true),
                BRTResourceType.BRIR => ("BRIR_Library_48000Hz", false),
                _ => ("", true),
            };
            var file = OfType(type).FirstOrDefault(f => f.name == name && IsBundled(f))
                       ?? OfType(type).FirstOrDefault(IsBundled)
                       ?? OfType(type).FirstOrDefault();
            if (file == null)
                return null;

            var selection = type == BRTResourceType.BRIR ? new BRIRSelection(file) : new ResourceSelection(file);
            selection.matchOutputRate = match;
            selection.RefreshInEditor(type);
            return selection;
        }

        /// <summary>
        /// The file an older configuration named, e.g. "Foo_48000Hz.sofa" in Resources/Data/HRTF:
        /// the package's file of that name, otherwise one in the project. Null if there's none.
        /// </summary>
        public static SofaFile FindByOldName(BRTResourceType type, string fileName)
        {
            if (string.IsNullOrEmpty(fileName))
                return null;

            string name = fileName.EndsWith(".sofa", StringComparison.OrdinalIgnoreCase)
                ? fileName.Substring(0, fileName.Length - ".sofa".Length)
                : fileName;
            var named = OfType(type).Where(f => f.name == name).ToList();
            return named.FirstOrDefault(IsBundled) ?? named.FirstOrDefault();
        }

        /// <summary>
        /// The names the oldest configurations indexed: the package's files of a type, as
        /// "Foo.sofa", in the order the index counted them.
        /// </summary>
        public static string[] OldIndexedNames(BRTResourceType type) =>
            OfType(type).Where(IsBundled).Select(f => f.name + ".sofa").OrderBy(n => n).ToArray();
    }
}
#endif
