using System.Linq;
using UnityEditor;
using UnityEditor.PackageManager;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace BRT.Editor
{
    /// <summary>
    /// Chooses the configuration each scene uses (the project default, or a scene's own, saved in
    /// BRTSettings) and edits the active one: the asset outside Play mode, the live copy in Play mode.
    /// </summary>
    public class BRTSpatializerWindow : EditorWindow
    {
        private BRTConfiguration[] _presets;
        private UnityEditor.Editor _configEditor;
        private Vector2 _scrollPosition;

        [MenuItem("BRT/Spatializer")]
        public static void Open()
        {
            GetWindow<BRTSpatializerWindow>("BRT Spatializer");
        }

        private void OnEnable()
        {
            LoadPresets();

            if (BRTSystem.ActiveConfig == null)
                BRTEditorLifecycle.SelectConfigForActiveScene();
        }

        private void OnDisable() => DestroyConfigEditor();

        private void OnFocus() => Repaint();

        private void OnInspectorUpdate() => Repaint();

        // --------------------------------------------------------------------
        // GUI
        // --------------------------------------------------------------------

        private void OnGUI()
        {
            _scrollPosition = EditorGUILayout.BeginScrollView(_scrollPosition);
            EditorGUILayout.Space(6);

            if (_presets == null || _presets.Length == 0)
            {
                EditorGUILayout.HelpBox("No BRTConfiguration presets found in Resources.", MessageType.Warning);
                if (GUILayout.Button("Refresh"))
                    LoadPresets();
            }
            else
            {
                DrawConfigurationChoice();
                EditorGUILayout.Space(16);
                DrawActiveConfiguration();
                EditorGUILayout.Space(16);

                if (GUILayout.Button("Refresh Presets"))
                    LoadPresets();
            }

            EditorGUILayout.Space(6);
            EditorGUILayout.EndScrollView();
        }

        // Which configuration the project and the open scene use.
        private void DrawConfigurationChoice()
        {
            EditorGUILayout.LabelField("Configuration", EditorStyles.boldLabel);

            var projectDefault = BRTSettings.DefaultConfiguration();
            var chosenDefault = PresetPopup("Project default", projectDefault, null);
            if (chosenDefault != null && chosenDefault != projectDefault)
            {
                var settings = GetOrCreateSettings();
                Undo.RecordObject(settings, "Set BRT project default configuration");
                settings.defaultConfiguration = chosenDefault;
                Save(settings);
                projectDefault = chosenDefault;
                BRTSystem.SetConfigForScene(SceneManager.GetActiveScene());
            }

            var scene = SceneManager.GetActiveScene();
            if (string.IsNullOrEmpty(scene.path))
            {
                EditorGUILayout.LabelField("This scene", "Save the scene to give it its own configuration.");
            }
            else
            {
                var own = BRTSettings.Load()?.OwnConfiguration(scene.path);
                var defaultLabel = $"Project default ({(projectDefault != null ? projectDefault.name : "none")})";
                var chosen = PresetPopup($"Scene '{scene.name}'", own, defaultLabel);
                if (chosen != own)
                {
                    SetSceneConfiguration(scene.path, chosen);
                    BRTSystem.SetConfigForScene(scene);
                }
            }

            EditorGUILayout.LabelField(" ",
                "Loading a scene switches to its configuration. Code can also switch with BRTSystem.SetConfig.",
                EditorStyles.wordWrappedMiniLabel);
        }

        // The active configuration's settings: the asset outside Play mode, the live copy in Play mode.
        private void DrawActiveConfiguration()
        {
            bool playing = Application.isPlaying;
            var source = BRTSystem.ActiveConfigSource;
            var target = playing ? BRTSystem.ActiveConfig : source;

            if (target == null)
            {
                EditorGUILayout.LabelField("Active configuration", "None");
                return;
            }

            bool modified = playing && source != null && ComputeHash(target) != ComputeHash(source);

            EditorGUILayout.BeginHorizontal();
            EditorGUILayout.LabelField("Active configuration", target.name + (modified ? " (modified)" : ""), EditorStyles.boldLabel);
            if (playing)
            {
                using (new EditorGUI.DisabledScope(!modified))
                {
                    if (GUILayout.Button(new GUIContent("Revert", $"Discard changes made in Play mode and reload {source?.name}"), GUILayout.Width(70)))
                    {
                        BRTSystem.SetConfig(source, reset: true);
                        GUIUtility.ExitGUI();
                    }
                }
            }
            EditorGUILayout.EndHorizontal();

            bool readOnly = !playing && IsReadOnly(target);
            string note = playing
                ? $"Changes apply immediately and last until Play mode ends. Edit {target.name} outside Play mode to keep them."
                : readOnly
                    ? $"{target.name} is part of the installed BRT Unity package and can't be changed. Duplicate it into your project's Resources folder to edit it."
                    : $"Changes are saved to {target.name}. Nothing is loaded until Play mode.";
            EditorGUILayout.LabelField(note, EditorStyles.wordWrappedMiniLabel);
            EditorGUILayout.Space(8);

            if (_configEditor == null || _configEditor.target != target)
            {
                DestroyConfigEditor();
                _configEditor = UnityEditor.Editor.CreateEditor(target);
            }

            EditorGUI.BeginChangeCheck();
            using (new EditorGUI.DisabledScope(readOnly))
                _configEditor.OnInspectorGUI();

            // The editor has applied the change to the target; in Play mode, apply it to BRT too,
            // reloading only what changed.
            if (EditorGUI.EndChangeCheck() && playing)
                BRTSystem.ApplyChanges();
        }

        // Popup of the presets, with an optional first entry for "none" (returned as null).
        private BRTConfiguration PresetPopup(string label, BRTConfiguration current, string noneLabel)
        {
            var options = _presets.ToList();
            if (current != null && !options.Contains(current))
                options.Add(current);

            var names = options.Select(p => p != null ? p.name : "<Missing>").ToList();
            int offset = 0;
            if (noneLabel != null)
            {
                names.Insert(0, noneLabel);
                offset = 1;
            }

            int index = current != null ? options.IndexOf(current) + offset : (noneLabel != null ? 0 : -1);
            int selected = EditorGUILayout.Popup(label, index, names.ToArray());

            if (selected == index || selected < 0)
                return current;
            return selected < offset ? null : options[selected - offset];
        }

        // --------------------------------------------------------------------
        // Settings
        // --------------------------------------------------------------------

        private static void SetSceneConfiguration(string scenePath, BRTConfiguration configuration)
        {
            var settings = configuration != null ? GetOrCreateSettings() : BRTSettings.Load();
            if (settings == null)
                return;

            Undo.RecordObject(settings, "Set BRT scene configuration");
            settings.scenes.RemoveAll(s => s == null || s.scenePath == scenePath);
            if (configuration != null)
                settings.scenes.Add(new SceneConfiguration { scenePath = scenePath, configuration = configuration });
            Save(settings);
        }

        private static BRTSettings GetOrCreateSettings()
        {
            var settings = BRTSettings.Load();
            if (settings != null)
                return settings;

            const string folder = "Assets/Resources";
            if (!AssetDatabase.IsValidFolder(folder))
                AssetDatabase.CreateFolder("Assets", "Resources");

            settings = CreateInstance<BRTSettings>();
            AssetDatabase.CreateAsset(settings, $"{folder}/{BRTSettings.ResourceName}.asset");
            Debug.Log($"[BRT] Created {folder}/{BRTSettings.ResourceName}.asset to store which configuration each scene uses.", settings);
            return settings;
        }

        private static void Save(BRTSettings settings)
        {
            EditorUtility.SetDirty(settings);
            AssetDatabase.SaveAssetIfDirty(settings);
        }

        // Assets of a package installed from a registry or git can't be changed.
        private static bool IsReadOnly(Object asset)
        {
            var path = AssetDatabase.GetAssetPath(asset);
            if (string.IsNullOrEmpty(path))
                return false;

            var package = UnityEditor.PackageManager.PackageInfo.FindForAssetPath(path);
            return package != null && package.source != PackageSource.Local && package.source != PackageSource.Embedded;
        }

        // --------------------------------------------------------------------
        // Helpers
        // --------------------------------------------------------------------

        private void DestroyConfigEditor()
        {
            if (_configEditor != null)
                DestroyImmediate(_configEditor);
            _configEditor = null;
        }

        private void LoadPresets()
        {
            _presets = Resources.LoadAll<BRTConfiguration>("");
        }

        // Hash of every visible serialized value, to tell whether the live copy differs from its asset.
        private static int ComputeHash(Object obj)
        {
            var so = new SerializedObject(obj);
            var prop = so.GetIterator();
            int hash = 17;

            while (prop.NextVisible(true))
            {
                if (prop.propertyPath == "m_Script")
                    continue;

                hash = hash * 31 + prop.propertyPath.GetHashCode();
                switch (prop.propertyType)
                {
                    case SerializedPropertyType.Integer: hash = hash * 31 + prop.intValue; break;
                    case SerializedPropertyType.Boolean: hash = hash * 31 + (prop.boolValue ? 1 : 0); break;
                    case SerializedPropertyType.Float: hash = hash * 31 + prop.floatValue.GetHashCode(); break;
                    case SerializedPropertyType.String: hash = hash * 31 + (prop.stringValue ?? "").GetHashCode(); break;
                    case SerializedPropertyType.Enum: hash = hash * 31 + prop.enumValueIndex; break;
                    case SerializedPropertyType.ArraySize: hash = hash * 31 + prop.intValue; break;
                    case SerializedPropertyType.ObjectReference:
                        hash = hash * 31 + (prop.objectReferenceValue ? prop.objectReferenceValue.GetInstanceID() : 0);
                        break;
                }
            }

            return hash;
        }
    }
}
