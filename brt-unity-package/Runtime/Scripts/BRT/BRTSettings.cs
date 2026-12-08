namespace BRT
{
    using UnityEngine;

    /// <summary>
    /// The project's configuration. Set in the BRT Spatializer window (BRT > Spatializer), which
    /// saves it as Assets/Resources/BRTSettings.asset, so it's included in builds. Without it, BRT
    /// uses BRTDefault.
    /// </summary>
    public class BRTSettings : ScriptableObject
    {
        public const string ResourceName = "BRTSettings";
        public const string DefaultConfigurationName = "BRTDefault";

        [Tooltip("Used by every scene. BRTDefault if empty.")]
        public BRTConfiguration defaultConfiguration;

        public static BRTSettings Load() => Resources.Load<BRTSettings>(ResourceName);

        /// <summary>The project's configuration: the settings' default configuration, otherwise BRTDefault.</summary>
        public static BRTConfiguration DefaultConfiguration()
        {
            var settings = Load();
            return settings != null && settings.defaultConfiguration != null
                ? settings.defaultConfiguration
                : Resources.Load<BRTConfiguration>(DefaultConfigurationName);
        }
    }
}
