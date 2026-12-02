namespace BRT
{
    using System.Collections.Generic;
    using UnityEngine;
    using UnityEngine.SceneManagement;

    /// <summary>A scene that uses its own configuration instead of the project default.</summary>
    [System.Serializable]
    public class SceneConfiguration
    {
        /// <summary>The scene's path, e.g. "Assets/Scenes/Main.unity", as Scene.path gives it.</summary>
        public string scenePath;
        public BRTConfiguration configuration;
    }

    /// <summary>
    /// Which configuration each scene uses: the project default, or a scene's own. Set in the BRT
    /// Spatializer window (BRT > Spatializer), which saves it as Assets/Resources/BRTSettings.asset,
    /// so it's included in builds. Without it, every scene uses BRTDefault.
    /// </summary>
    public class BRTSettings : ScriptableObject
    {
        public const string ResourceName = "BRTSettings";
        public const string DefaultConfigurationName = "BRTDefault";

        [Tooltip("Used by every scene that doesn't have its own configuration. BRTDefault if empty.")]
        public BRTConfiguration defaultConfiguration;

        public List<SceneConfiguration> scenes = new List<SceneConfiguration>();

        public static BRTSettings Load() => Resources.Load<BRTSettings>(ResourceName);

        /// <summary>The project default: the settings' default configuration, otherwise BRTDefault.</summary>
        public static BRTConfiguration DefaultConfiguration()
        {
            var settings = Load();
            return settings != null && settings.defaultConfiguration != null
                ? settings.defaultConfiguration
                : Resources.Load<BRTConfiguration>(DefaultConfigurationName);
        }

        /// <summary>The configuration a scene uses: its own if it has one, otherwise the project default.</summary>
        public static BRTConfiguration ConfigurationFor(Scene scene)
        {
            var own = Load()?.OwnConfiguration(scene.path);
            return own != null ? own : DefaultConfiguration();
        }

        /// <summary>The scene's own configuration, or null if it uses the project default.</summary>
        public BRTConfiguration OwnConfiguration(string scenePath)
        {
            if (string.IsNullOrEmpty(scenePath))
                return null;

            foreach (var scene in scenes)
                if (scene != null && scene.scenePath == scenePath && scene.configuration != null)
                    return scene.configuration;

            return null;
        }
    }
}
