namespace BRT.Editor
{
    using System.Collections.Generic;
    using System.Linq;
    using UnityEditor;
    using UnityEngine;

    /// <summary>
    /// Inspector for SpatializerSource: which listener and paths hear the source, its directivity,
    /// and debugging aids. Lists the listeners and paths of the project's configuration.
    /// </summary>
    [CustomEditor(typeof(SpatializerSource))]
    public class SpatializerSourceEditor : UnityEditor.Editor
    {
        private SerializedProperty listener, excludedPaths, enableDirectivity, directivity, showOrientation;
        private static bool debugOpen;

        private void OnEnable()
        {
            listener = serializedObject.FindProperty("listener");
            excludedPaths = serializedObject.FindProperty("excludedPaths");
            enableDirectivity = serializedObject.FindProperty("enableDirectivity");
            directivity = serializedObject.FindProperty("directivity");
            showOrientation = serializedObject.FindProperty("showOrientation");
        }

        // The configuration the source is heard through: the running one in Play mode, otherwise
        // the project's.
        private BRTConfiguration Configuration =>
            Application.isPlaying && BRTSystem.ActiveConfig != null
                ? BRTSystem.ActiveConfig
                : BRTSettings.DefaultConfiguration();

        public override void OnInspectorGUI()
        {
            serializedObject.Update();
            var source = (SpatializerSource)target;
            var config = Configuration;

            EditorGUILayout.LabelField("Optional: a spatialized AudioSource is heard by every path of every listener " +
                                       "without this component. Use it to change that.", EditorStyles.wordWrappedMiniLabel);

            var audio = source.GetComponent<AudioSource>();
            if (audio != null && !audio.spatialize)
                EditorGUILayout.HelpBox("Spatialize is off on the AudioSource, so BRT doesn't render it.", MessageType.Warning);

            EditorGUILayout.Space(4);
            EditorGUILayout.LabelField(new GUIContent("Configuration", "Listeners and paths are those of this configuration: the running " +
                                                                       "one in Play mode, otherwise the project's (BRT > Spatializer)."),
                new GUIContent(config != null ? config.name : "None"), EditorStyles.label);

            DrawRouting(config);

            EditorGUILayout.Space(8);
            EditorGUILayout.PropertyField(enableDirectivity, new GUIContent("Directivity", enableDirectivity.tooltip));
            if (enableDirectivity.boolValue)
            {
                EditorGUI.indentLevel++;
                DirectivityPopup();
                if (Application.isPlaying && source.DirectivityStatus.use != ResourceUse.NotSelected)
                    EditorGUILayout.LabelField(" ", source.DirectivityStatus.message, EditorStyles.wordWrappedMiniLabel);
                EditorGUI.indentLevel--;
            }

            EditorGUILayout.Space(4);
            debugOpen = EditorGUILayout.Foldout(debugOpen, "Debug", true);
            if (debugOpen)
            {
                EditorGUI.indentLevel++;
                EditorGUILayout.PropertyField(showOrientation);
                if (Application.isPlaying)
                    EditorGUILayout.LabelField("Instance ID", source.InstanceId >= 0 ? source.InstanceId.ToString() : "none");
                EditorGUI.indentLevel--;
            }

            serializedObject.ApplyModifiedProperties();
        }

        // The listener, then a toggle for each of its paths (for every listener, each path name once).
        private void DrawRouting(BRTConfiguration config)
        {
            var listeners = config?.listeners?.Where(l => l != null && !string.IsNullOrEmpty(l.name)).ToList()
                            ?? new List<ListenerConfiguration>();

            var names = listeners.Select(l => l.name).Distinct().ToList();
            var options = new List<string> { "Every listener" };
            options.AddRange(names.Select(n => config.listeners.Count > 1 && config.ActiveListener?.name == n ? $"{n} (active)" : n));
            int index = string.IsNullOrEmpty(listener.stringValue) ? 0 : names.IndexOf(listener.stringValue) + 1;
            if (index == 0 && !string.IsNullOrEmpty(listener.stringValue))
            {
                options.Add($"{listener.stringValue} (not in this configuration)");
                index = options.Count - 1;
            }

            int chosen = EditorGUILayout.Popup(new GUIContent("Listener", "Only this listener hears the source. You hear the active listener; " +
                                                                          "switch with BRTSystem.SetActiveListener."), index, options.Select(o => new GUIContent(o)).ToArray());
            if (chosen != index)
                listener.stringValue = chosen == 0 ? "" : chosen - 1 < names.Count ? names[chosen - 1] : listener.stringValue;

            if (index == options.Count - 1 && index > names.Count)
                EditorGUILayout.LabelField(" ", "This configuration doesn't have that listener, so every listener hears the source.",
                    EditorStyles.wordWrappedMiniLabel);

            // Paths of the chosen listener, or of all of them
            var heard = string.IsNullOrEmpty(listener.stringValue) || !names.Contains(listener.stringValue)
                ? listeners
                : listeners.Where(l => l.name == listener.stringValue).ToList();
            var paths = heard.SelectMany(l => l.paths ?? new List<RenderPath>()).Where(p => p != null && !string.IsNullOrEmpty(p.name))
                .GroupBy(p => p.name).Select(g => g.First()).ToList();

            var excluded = Enumerable.Range(0, excludedPaths.arraySize).Select(i => excludedPaths.GetArrayElementAtIndex(i).stringValue).ToList();
            for (int i = 0; i < paths.Count; i++)
            {
                var path = paths[i];
                var rect = EditorGUI.PrefixLabel(EditorGUILayout.GetControlRect(),
                    new GUIContent(i == 0 ? "Paths" : " ", "The paths that render this source. A path left out doesn't process it at all."));
                bool on = !excluded.Contains(path.name);
                bool now = EditorGUI.ToggleLeft(rect, new GUIContent($"{path.name}   ", ModelTooltip(path)), on);
                var detail = new Rect(rect.x + 18 + EditorStyles.label.CalcSize(new GUIContent(path.name + "   ")).x, rect.y,
                    rect.width, rect.height);
                GUI.Label(detail, ModelLabel(path), EditorStyles.miniLabel);
                if (now != on)
                    SetExcluded(path.name, !now);
            }

            // Names left out that this configuration doesn't have stay listed, so they can be removed
            foreach (var name in excluded.Where(n => paths.All(p => p.name != n)).ToList())
            {
                var rect = EditorGUI.PrefixLabel(EditorGUILayout.GetControlRect(), new GUIContent(paths.Count == 0 ? "Paths" : " "));
                if (EditorGUI.ToggleLeft(rect, new GUIContent($"{name} (not in this configuration)",
                        "Left out of a path of this name. Tick to forget it."), false))
                    SetExcluded(name, false);
            }

            if (paths.Count > 0 && paths.All(p => excluded.Contains(p.name)))
                EditorGUILayout.HelpBox("No path renders this source, so it's silent.", MessageType.Warning);
        }

        private void SetExcluded(string path, bool exclude)
        {
            for (int i = excludedPaths.arraySize - 1; i >= 0; i--)
                if (excludedPaths.GetArrayElementAtIndex(i).stringValue == path)
                    excludedPaths.DeleteArrayElementAtIndex(i);

            if (exclude)
            {
                excludedPaths.arraySize++;
                excludedPaths.GetArrayElementAtIndex(excludedPaths.arraySize - 1).stringValue = path;
            }
        }

        // The project's directivities, grouped like the configuration's files: versions of one at
        // different sample rates are one choice, and the one for the output rate is used.
        private void DirectivityPopup()
        {
            var assetProp = directivity.FindPropertyRelative("asset");
            var current = assetProp.objectReferenceValue as SofaFile;
            var groups = SofaLibrary.Groups(BRTResourceType.Directivity);

            var options = groups.Select(g => (SofaLibrary.Location(g[0]).Length > 0 ? SofaLibrary.Location(g[0]) + "/" : "") +
                                             BRTResourceCatalog.GroupName(g[0].name)).ToList();
            int index = current != null ? groups.FindIndex(g => System.Array.IndexOf(g, current) >= 0) : -1;
            if (index < 0)
            {
                options.Add(current != null ? $"{current.name} (not imported as a directivity)"
                    : !string.IsNullOrEmpty(directivity.FindPropertyRelative("oldName").stringValue)
                        ? $"{directivity.FindPropertyRelative("oldName").stringValue} (missing)" : "None");
                index = options.Count - 1;
            }

            int chosen = EditorGUILayout.Popup(new GUIContent("File",
                    "SOFA files imported as directivities. To add your own, put a .sofa file anywhere under Assets, select it " +
                    "and set Used as to Directivity in the Inspector."), index,
                options.Select(o => new GUIContent(o)).ToArray());
            if (chosen != index && chosen < groups.Count)
            {
                var versions = groups[chosen];
                var file = versions.FirstOrDefault(f => BRTResourceCatalog.SplitSampleRate(f.name).sampleRate == AudioSettings.outputSampleRate)
                           ?? versions[versions.Length - 1];
                assetProp.objectReferenceValue = file;
                directivity.FindPropertyRelative("oldName").stringValue = "";
                var versionsProp = directivity.FindPropertyRelative("versions");
                var others = versions.Where(v => v != file).ToArray();
                versionsProp.arraySize = others.Length;
                for (int i = 0; i < others.Length; i++)
                    versionsProp.GetArrayElementAtIndex(i).objectReferenceValue = others[i];
            }
        }

        private static string ModelLabel(RenderPath path) => path.model switch
        {
            PathModel.DirectHRTF => path.environments?.Count > 0 ? "HRTF, with environments" : "HRTF",
            PathModel.AmbisonicHRTF => path.environments?.Count > 0 ? "Ambisonic HRTF, with environments" : "Ambisonic HRTF",
            PathModel.DirectBRIR => "BRIR",
            PathModel.AmbisonicBRIR => "Ambisonic BRIR",
            _ => ""
        };

        private static string ModelTooltip(RenderPath path) => path.UsesHRTF
            ? "Renders the source with the HRTF, through the path's environments if it has any."
            : "Renders the source with the BRIR: the measured room.";
    }
}
