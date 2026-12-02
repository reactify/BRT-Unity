namespace BRT.Editor
{
    using System;
    using System.Collections.Generic;
    using System.Linq;
    using UnityEditor;
    using UnityEngine;

    [CustomEditor(typeof(BRTConfiguration))]
    public class BRTConfigurationEditor : UnityEditor.Editor
    {
        private SerializedProperty listenerModels;
        private SerializedProperty listenerEnvironmentModels;
        private SerializedProperty environmentModel;

        private void OnEnable()
        {
            BRTResourceCatalog.Ensure();

            // Convert resource indices from older configurations to names.
            var config = (BRTConfiguration)target;
            if (config.MigrateLegacyResourceIndices())
            {
                EditorUtility.SetDirty(config);
                Debug.Log($"[BRT] Converted resource indices in '{config.name}' to file names. Save the project to keep the change.", config);
            }

            listenerModels = serializedObject.FindProperty("listenerModels");
            listenerEnvironmentModels = serializedObject.FindProperty("listenerEnvironmentModels");
            environmentModel = serializedObject.FindProperty("environmentModel");
        }

        public override void OnInspectorGUI()
        {
            serializedObject.Update();

            EditorGUILayout.LabelField("Output sample rate", $"{AudioSettings.outputSampleRate} Hz");
            EditorGUILayout.Space(SectionSpacing);

            DrawListenerModels();

            serializedObject.ApplyModifiedProperties();
        }

        private const float SectionSpacing = 18;
        private const float BlockSpacing = 10;

        private void DrawListenerModels()
        {
            if (listenerModels != null && listenerModels.arraySize > 0)
            {
                EditorGUILayout.LabelField("Listener Model", EditorStyles.boldLabel);
                DrawListenerModel(listenerModels.GetArrayElementAtIndex(0));
                EditorGUILayout.Space(SectionSpacing);
            }

            if (listenerEnvironmentModels != null && listenerEnvironmentModels.arraySize > 0)
            {
                EditorGUILayout.LabelField("Listener Environment Model", EditorStyles.boldLabel);
                DrawListenerModel(listenerEnvironmentModels.GetArrayElementAtIndex(0));
                EditorGUILayout.Space(SectionSpacing);
            }

            if (environmentModel != null)
            {
                EditorGUILayout.LabelField("Environment Model", EditorStyles.boldLabel);
                DrawListenerModel(environmentModel);
            }
        }

        private void DrawListenerModel(SerializedProperty modelProp)
        {
            EditorGUI.indentLevel++;

            SerializedProperty prop = modelProp.Copy();
            SerializedProperty end = prop.GetEndProperty();

            prop.NextVisible(true);

            while (!SerializedProperty.EqualContents(prop, end))
            {
                switch (prop.name)
                {
                    case "HRTF":
                        EditorGUILayout.Space(BlockSpacing);
                        DrawResource("HRTF", prop, BRTResourceType.HRTF);
                        break;

                    case "NFC":
                        EditorGUILayout.Space(BlockSpacing);
                        DrawResource("NFC Filter", prop, BRTResourceType.NFC);
                        break;

                    case "BRIR":
                        EditorGUILayout.Space(BlockSpacing);
                        DrawResource("BRIR", prop, BRTResourceType.BRIR);
                        break;

                    // Shown open, rather than as a foldout that has to be expanded every time
                    case "parameters":
                        EditorGUILayout.Space(BlockSpacing);
                        DrawChildren("Parameters", prop);
                        break;

                    // Legacy indices, migrated to the selections above
                    case "HRTFResourceIndex":
                    case "NFCResourceIndex":
                    case "BRIRResourceIndex":
                        break;

                    default:
                        EditorGUILayout.PropertyField(prop, true);
                        break;
                }

                if (!prop.NextVisible(false))
                    break;
            }

            EditorGUI.indentLevel--;
        }

        private static void DrawChildren(string label, SerializedProperty prop)
        {
            EditorGUILayout.LabelField(label, EditorStyles.miniBoldLabel);
            EditorGUI.indentLevel++;

            var child = prop.Copy();
            var end = prop.GetEndProperty();
            if (child.NextVisible(true))
            {
                while (!SerializedProperty.EqualContents(child, end))
                {
                    EditorGUILayout.PropertyField(child, true);
                    if (!child.NextVisible(false))
                        break;
                }
            }

            EditorGUI.indentLevel--;
        }

        // A resource: the selected file, its alternatives at other sample rates, and how it will be
        // used at the current output rate (the same decision BRTSystem makes at runtime).
        private static void DrawResource(string label, SerializedProperty selectionProp, BRTResourceType type)
        {
            var fileProp = selectionProp.FindPropertyRelative("file");
            var alternativesProp = selectionProp.FindPropertyRelative("alternatives");
            var files = BRTResourceCatalog.Files(type);

            if (files == null || files.Length == 0)
            {
                EditorGUILayout.LabelField(label, "No resources found");
                return;
            }

            FilePopup(label, fileProp, files, allowNone: true);
            string file = fileProp.stringValue;

            EditorGUI.indentLevel++;

            if (!string.IsNullOrEmpty(file) && BRTResourceCatalog.Contains(type, file))
            {
                var info = BRTSystem.GetResourceInfo(type, file);
                if (info.IsValid)
                    EditorGUILayout.LabelField(" ", Describe(info), EditorStyles.miniLabel);

                DrawAlternatives(type, file, info, alternativesProp, files);
            }

            DrawStatus(BRTSystem.PlanResource(type, ToSelection(fileProp, alternativesProp), AudioSettings.outputSampleRate));

            EditorGUI.indentLevel--;
        }

        private static void DrawAlternatives(BRTResourceType type, string file, SofaInfo selected,
            SerializedProperty alternativesProp, string[] files)
        {
            EditorGUILayout.LabelField("Alternatives", "Used instead of resampling when one matches the output rate",
                EditorStyles.miniLabel);

            var ratesSeen = new HashSet<int>();

            for (int i = 0; i < alternativesProp.arraySize; i++)
            {
                var altProp = alternativesProp.GetArrayElementAtIndex(i);

                EditorGUILayout.BeginHorizontal();
                FilePopup($"  {i + 1}", altProp, files, allowNone: false);
                bool remove = GUILayout.Button("Remove", EditorStyles.miniButton, GUILayout.Width(60));
                EditorGUILayout.EndHorizontal();

                if (remove)
                {
                    alternativesProp.DeleteArrayElementAtIndex(i);
                    break;
                }

                DrawAlternativeChecks(type, altProp.stringValue, selected, ratesSeen);
            }

            var listed = Enumerable.Range(0, alternativesProp.arraySize)
                .Select(i => alternativesProp.GetArrayElementAtIndex(i).stringValue).ToList();
            var suggestions = BRTResourceCatalog.SameNameAtOtherRates(type, file).Where(f => !listed.Contains(f)).ToList();

            EditorGUILayout.BeginHorizontal();
            GUILayout.Space(EditorGUI.indentLevel * 15);
            if (GUILayout.Button("Add", EditorStyles.miniButtonLeft))
                Append(alternativesProp, files.FirstOrDefault(f => f != file && !listed.Contains(f)) ?? files[0]);
            using (new EditorGUI.DisabledScope(suggestions.Count == 0))
            {
                if (GUILayout.Button(new GUIContent("Add same-named files",
                        "Adds files whose names differ only in the sample rate. Check below that they really match."),
                        EditorStyles.miniButtonRight))
                    foreach (var suggestion in suggestions)
                        Append(alternativesProp, suggestion);
            }
            EditorGUILayout.EndHorizontal();
        }

        // Compares an alternative with the selected file, so differences in the data are visible
        // before the alternative is relied on.
        private static void DrawAlternativeChecks(BRTResourceType type, string alternative, SofaInfo selected, HashSet<int> ratesSeen)
        {
            if (!BRTResourceCatalog.Contains(type, alternative))
                return; // FilePopup has already reported it

            var info = BRTSystem.GetResourceInfo(type, alternative);
            if (!info.IsValid)
            {
                EditorGUILayout.HelpBox($"Could not read '{alternative}'.", MessageType.Warning);
                return;
            }

            var details = Describe(info);
            var problems = new List<string>();

            if (selected.IsValid)
            {
                if (info.isFIR != 0 && selected.isFIR != 0)
                {
                    float difference = info.levelDb - selected.levelDb;
                    details += $" · {difference:+0.0;-0.0;0.0} dB";
                    if (Mathf.Abs(difference) >= 1f)
                        problems.Add($"{Mathf.Abs(difference):0.0} dB {(difference > 0 ? "louder" : "quieter")} than the selected file.");
                }

                if (info.sampleRate == selected.sampleRate)
                    problems.Add("Same sample rate as the selected file, so it's never used.");

                if (info.measurements != selected.measurements || info.receivers != selected.receivers || info.emitters != selected.emitters)
                    problems.Add($"{info.measurements} measurements and {info.receivers} receivers; the selected file has " +
                                 $"{selected.measurements} and {selected.receivers}. It's probably not the same data.");
            }

            if (!ratesSeen.Add(info.sampleRate))
                problems.Add($"An earlier alternative is also {info.sampleRate} Hz; only the first is used.");

            EditorGUILayout.LabelField(" ", details, EditorStyles.miniLabel);
            if (problems.Count > 0)
                EditorGUILayout.HelpBox(string.Join("\n", problems), MessageType.Warning);
        }

        private static void DrawStatus(ResourceStatus status)
        {
            if (status.use == ResourceUse.NotSelected)
                return;

            // The usual case needs no box
            if (status.use == ResourceUse.AsMeasured)
            {
                EditorGUILayout.LabelField(" ", $"Used as recorded at {status.outputSampleRate} Hz output", EditorStyles.miniLabel);
                return;
            }

            var messageType = status.use switch
            {
                ResourceUse.Failed => MessageType.Error,
                ResourceUse.Off => MessageType.Warning,
                _ => MessageType.Info
            };
            EditorGUILayout.HelpBox($"At {status.outputSampleRate} Hz output: {status.message}", messageType);
        }

        // Popup of the files in a resource folder, plus "None" if allowed, and the current value
        // marked as missing if it isn't in the folder.
        private static void FilePopup(string label, SerializedProperty prop, string[] files, bool allowNone)
        {
            string current = prop.stringValue;
            int index = Array.IndexOf(files, current);
            bool missing = !string.IsNullOrEmpty(current) && index < 0;

            var options = new List<string>();
            if (allowNone)
                options.Add("None");
            int first = options.Count;
            options.AddRange(files);
            if (missing)
                options.Add($"{current} (missing)");

            int selected = index >= 0 ? first + index : missing ? options.Count - 1 : 0;
            int newSelected = EditorGUILayout.Popup(label, selected, options.ToArray());

            if (newSelected != selected)
            {
                if (allowNone && newSelected == 0)
                    prop.stringValue = "";
                else if (newSelected - first < files.Length)
                    prop.stringValue = files[newSelected - first];
            }

            if (missing)
                EditorGUILayout.HelpBox($"'{current}' was not found in this resource folder.", MessageType.Error);
        }

        private static string Describe(SofaInfo info)
        {
            double seconds = info.Duration;
            string length = seconds < 1 ? $"{seconds * 1000:0.#} ms" : $"{seconds:0.##} s";
            string measurements = info.measurements == 1 ? "1 measurement" : $"{info.measurements} measurements";
            return $"{info.sampleRate} Hz · {measurements} · {length}";
        }

        private static ResourceSelection ToSelection(SerializedProperty fileProp, SerializedProperty alternativesProp)
        {
            var selection = new ResourceSelection(fileProp.stringValue);
            for (int i = 0; i < alternativesProp.arraySize; i++)
                selection.alternatives.Add(alternativesProp.GetArrayElementAtIndex(i).stringValue);
            return selection;
        }

        private static void Append(SerializedProperty arrayProp, string value)
        {
            arrayProp.arraySize++;
            arrayProp.GetArrayElementAtIndex(arrayProp.arraySize - 1).stringValue = value;
        }
    }
}
