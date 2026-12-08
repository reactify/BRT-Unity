namespace BRT.Editor
{
    using System;
    using System.Collections.Generic;
    using System.Linq;
    using UnityEditor;
    using UnityEngine;

    /// <summary>
    /// The project settings BRT needs, and fixes for them: BRT selected as the spatializer plugin,
    /// and stereo output. Shown in the BRT Spatializer window, and logged once per editor session
    /// while something's missing.
    /// </summary>
    [InitializeOnLoad]
    internal static class BRTProjectSetup
    {
        internal class Issue
        {
            public string message;
            public string fixLabel;
            public Action fix;
        }

        private const string AudioManagerPath = "ProjectSettings/AudioManager.asset";
        private const string SpeakerModeProperty = "Default Speaker Mode";
        private const string SpatializerProperty = "m_SpatializerPlugin";
        private const string LoggedKey = "BRT.ProjectSetup.Logged";

        static BRTProjectSetup()
        {
            EditorApplication.delayCall += () =>
            {
                var issues = Issues().ToList();
                if (issues.Count == 0 || SessionState.GetBool(LoggedKey, false))
                    return;
                SessionState.SetBool(LoggedKey, true);
                Debug.LogWarning("[BRT] The project isn't set up for BRT yet: " + string.Join(" ", issues.Select(i => i.message)) +
                                 " Open BRT > Spatializer to fix it.");
            };
        }

        public static IEnumerable<Issue> Issues()
        {
            string spatializer = AudioSettings.GetSpatializerPluginName();
            if (spatializer != BRTSystem.SpatializerPluginName)
            {
                bool available = AudioSettings.GetSpatializerPluginNames().Contains(BRTSystem.SpatializerPluginName);
                string now = string.IsNullOrEmpty(spatializer) ? "No spatializer plugin is selected" : $"The spatializer plugin is '{spatializer}'";
                yield return available
                    ? new Issue
                    {
                        message = $"{now}, so BRT renders nothing.",
                        fixLabel = "Use BRT Spatializer",
                        fix = () =>
                        {
                            AudioSettings.SetSpatializerPluginName(BRTSystem.SpatializerPluginName);
                            Save(SpatializerProperty, p => p.stringValue = BRTSystem.SpatializerPluginName);
                        },
                    }
                    : new Issue
                    {
                        message = $"{now}, and the BRT native plugin isn't loaded for this platform, so BRT can't be selected.",
                    };
            }

            var speakerMode = SpeakerMode();
            if (speakerMode != null && speakerMode.intValue != (int)AudioSpeakerMode.Stereo)
                yield return new Issue
                {
                    message = $"The default speaker mode is {(AudioSpeakerMode)speakerMode.intValue}; BRT renders stereo for headphones.",
                    fixLabel = "Use stereo",
                    fix = () => Save(SpeakerModeProperty, p => p.intValue = (int)AudioSpeakerMode.Stereo),
                };
        }

        private static SerializedProperty SpeakerMode() => AudioManagerProperty(SpeakerModeProperty);

        private static SerializedProperty AudioManagerProperty(string name)
        {
            var manager = AssetDatabase.LoadAllAssetsAtPath(AudioManagerPath).FirstOrDefault();
            return manager != null ? new SerializedObject(manager).FindProperty(name) : null;
        }

        // Changes an audio project setting as Project Settings > Audio does, and saves it.
        private static void Save(string name, Action<SerializedProperty> set)
        {
            var property = AudioManagerProperty(name);
            if (property == null)
                return;
            set(property);
            property.serializedObject.ApplyModifiedProperties();
            AssetDatabase.SaveAssets();
        }

        /// <summary>Each issue with its fix button. Draws nothing when the project is set up.</summary>
        public static void Draw()
        {
            foreach (var issue in Issues().ToList())
            {
                EditorGUILayout.BeginHorizontal();
                EditorGUILayout.HelpBox(issue.message, MessageType.Warning);
                if (issue.fix != null && GUILayout.Button(issue.fixLabel, GUILayout.Width(130), GUILayout.ExpandHeight(true)))
                    issue.fix();
                EditorGUILayout.EndHorizontal();
            }
        }
    }
}
