namespace BRT.Editor
{
    using System;
    using System.IO;
    using System.Linq;
    using UnityEditor;
    using UnityEditor.AssetImporters;
    using UnityEngine;

    /// <summary>What a SOFA file is used as, in its import settings.</summary>
    public enum SofaUse
    {
        /// <summary>Near-field compensation filters for files of second-order sections, otherwise HRTF.</summary>
        Automatic,
        HRTF,
        BRIR,
        NearFieldFilter,
        Directivity,
        /// <summary>Filters for both ears' signals, such as an ear muff effect. Not used by the package yet.</summary>
        BinauralFilter,
    }

    /// <summary>
    /// Imports .sofa files as SofaFile assets, which configurations and sources reference. The
    /// file's data stays in the file: the importer records what it's used as, what it contains and
    /// a hash of its contents.
    /// </summary>
    [ScriptedImporter(1, "sofa")]
    public class SofaImporter : ScriptedImporter
    {
        [Tooltip("What the file is used as. Files can't tell HRTFs, BRIRs and directivities apart reliably, so " +
                 "Automatic takes impulse responses to be HRTFs; choose BRIR or Directivity for those.")]
        public SofaUse use = SofaUse.Automatic;

        public override void OnImportAsset(AssetImportContext ctx)
        {
            string path = Path.GetFullPath(ctx.assetPath);
            var bytes = File.ReadAllBytes(path);
            var info = ReadInfo(path);

            var file = SofaFile.Create(Path.GetFileNameWithoutExtension(ctx.assetPath), TypeFor(use, info), info,
                Hash128.Compute(bytes).ToString());
            ctx.AddObjectToAsset("sofa", file);
            ctx.SetMainObject(file);
        }

        public static BRTResourceType TypeFor(SofaUse use, SofaInfo info) => use switch
        {
            SofaUse.HRTF => BRTResourceType.HRTF,
            SofaUse.BRIR => BRTResourceType.BRIR,
            SofaUse.NearFieldFilter => BRTResourceType.NFC,
            SofaUse.Directivity => BRTResourceType.Directivity,
            SofaUse.BinauralFilter => BRTResourceType.BinauralFilter,
            _ => info.IsValid && info.isFIR == 0 ? BRTResourceType.NFC : BRTResourceType.HRTF,
        };

        // What the native plugin reads from the file. Without the plugin (e.g. a platform it isn't
        // built for yet) the sample rate is -1, and BRTSystem reads it when the file is used.
        private static SofaInfo ReadInfo(string path)
        {
            try
            {
                NativePluginWrapper.BRTGetSofaInfo(path, out var info);
                return info;
            }
            catch (Exception e) when (e is DllNotFoundException || e is EntryPointNotFoundException)
            {
                return new SofaInfo { sampleRate = -1 };
            }
        }
    }

    [CustomEditor(typeof(SofaImporter))]
    public class SofaImporterEditor : ScriptedImporterEditor
    {
        public override void OnInspectorGUI()
        {
            serializedObject.Update();
            var use = serializedObject.FindProperty("use");
            EditorGUILayout.PropertyField(use, new GUIContent("Used as", use.tooltip));
            serializedObject.ApplyModifiedProperties();

            var file = assetTarget as SofaFile;
            if (file != null && use.enumValueIndex == (int)SofaUse.Automatic && !use.hasMultipleDifferentValues)
                EditorGUILayout.LabelField(" ", $"Imported as {Label(file.Type)}. For a BRIR or a directivity, choose it above.",
                    EditorStyles.wordWrappedMiniLabel);

            ApplyRevertGUI();

            if (file == null || targets.Length > 1)
                return;

            EditorGUILayout.Space(8);
            var info = file.Info;
            if (!info.IsValid)
            {
                EditorGUILayout.HelpBox("The native plugin couldn't read this file when it was imported. If the plugin " +
                                        "wasn't loaded then, reimport the file.", MessageType.Info);
                return;
            }

            EditorGUILayout.LabelField("Sample rate", $"{info.sampleRate} Hz");
            EditorGUILayout.LabelField("Contents", info.isFIR != 0
                ? $"{info.measurements} measurements · {info.receivers} receivers · {Length(info)}"
                : $"{info.measurements} measurements of second-order sections");

            var versions = SofaLibrary.Versions(file).Where(v => v != file).ToList();
            if (versions.Count > 0)
                EditorGUILayout.LabelField(new GUIContent("Other versions", "Files in this folder named like this one except for the " +
                                                                            "sample rate. A configuration that chooses this file uses the one made for the output rate."),
                    new GUIContent(string.Join(", ", versions.Select(v => v.Info.IsValid ? $"{v.Info.sampleRate / 1000f:0.#} kHz" : v.name))));
        }

        private static string Length(SofaInfo info)
        {
            double seconds = info.Duration;
            return seconds < 1 ? $"{seconds * 1000:0.#} ms long" : $"{seconds:0.##} s long";
        }

        private static string Label(BRTResourceType type) => type switch
        {
            BRTResourceType.NFC => "a near-field filter",
            BRTResourceType.Directivity => "a directivity",
            BRTResourceType.BinauralFilter => "a binaural filter",
            _ => "an " + type,
        };
    }

    /// <summary>Keeps SofaLibrary's list of files current.</summary>
    internal class SofaPostprocessor : AssetPostprocessor
    {
        private static void OnPostprocessAllAssets(string[] imported, string[] deleted, string[] movedTo, string[] movedFrom)
        {
            if (imported.Concat(deleted).Concat(movedTo).Concat(movedFrom).Any(p => p.EndsWith(".sofa", StringComparison.OrdinalIgnoreCase)))
                SofaLibrary.Invalidate();
        }
    }
}
