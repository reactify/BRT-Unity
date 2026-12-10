using System;
using System.Linq;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using UnityEngine;

namespace BRT
{
    /// <summary>
    /// A listener: the data files its paths use, and the paths themselves. Each path is one BRT
    /// listener model; sound sources feed every path, and the listener sums them.
    /// </summary>
    [Serializable]
    public class ListenerConfiguration
    {
        /// <summary>Unique in the configuration. Also the BRT listener ID.</summary>
        public string name = "Listener";

        /// <summary>
        /// Older configurations: files the listener's paths used unless they had their own.
        /// BRTConfiguration.Upgrade moves them to the paths.
        /// </summary>
        [HideInInspector] public ListenerFiles files = new ListenerFiles();

        public List<RenderPath> paths = new List<RenderPath>();

        public RenderPath FindPath(string pathName) => paths?.Find(p => p != null && p.name == pathName);
    }

    /// <summary>
    /// Older configurations: files a listener's paths used (ListenerConfiguration.files), and a
    /// path's own instead (RenderPath.fileOverrides). Now each path has its files.
    /// </summary>
    [Serializable]
    public class ListenerFiles
    {
        public ResourceSelection HRTF = new ResourceSelection();
        public ResourceSelection nearFieldFilter = new ResourceSelection();
        public BRIRSelection BRIR = new BRIRSelection();

        public bool IsEmpty => (HRTF == null || HRTF.IsEmpty) && (nearFieldFilter == null || nearFieldFilter.IsEmpty) &&
                               (BRIR == null || BRIR.IsEmpty);
    }

    /// <summary>A BRIR file, with fades applied when it's loaded (see BRIRWindow).</summary>
    [Serializable]
    public class BRIRSelection : ResourceSelection
    {
        public BRIRWindow window;

        public BRIRSelection() { }

        public BRIRSelection(SofaFile asset) : base(asset) { }

        /// <summary>A copy that can be changed separately.</summary>
        public new BRIRSelection Clone()
        {
            var copy = CopyTo(new BRIRSelection());
            copy.window = window;
            return copy;
        }
    }

    /// <summary>
    /// Fades applied to a BRIR when it's loaded. Each is centred on its time and lasts its ramp;
    /// 0 and 0 leave that end as it is. A fade-in just after the direct sound removes it, for
    /// configurations that render the direct sound with an HRTF path.
    /// </summary>
    [Serializable]
    public struct BRIRWindow
    {
        [Tooltip("Centre of the fade-in, in milliseconds from the start of the BRIR. 0 for none.")]
        public float fadeInMs;
        [Tooltip("Length of the fade-in, in milliseconds.")]
        public float fadeInRampMs;
        [Tooltip("Centre of the fade-out, in milliseconds from the start of the BRIR. 0 for none.")]
        public float fadeOutMs;
        [Tooltip("Length of the fade-out, in milliseconds.")]
        public float fadeOutRampMs;

        public bool IsEmpty => fadeInMs == 0 && fadeInRampMs == 0 && fadeOutMs == 0 && fadeOutRampMs == 0;

        internal NativeBRIRWindow ToNative() => new NativeBRIRWindow
        {
            fadeInCentre = fadeInMs / 1000f,
            fadeInRamp = fadeInRampMs / 1000f,
            fadeOutCentre = fadeOutMs / 1000f,
            fadeOutRamp = fadeOutRampMs / 1000f,
        };
    }

    /// <summary>BRIRWindow in seconds. Matches BRTUnity::BRIRWindow in the native plugin.</summary>
    [StructLayout(LayoutKind.Sequential, Pack = 1)]
    internal struct NativeBRIRWindow
    {
        public float fadeInCentre;
        public float fadeInRamp;
        public float fadeOutCentre;
        public float fadeOutRamp;
    }

    /// <summary>BRT's listener models. The values match the native plugin's.</summary>
    public enum PathModel
    {
        /// <summary>Convolves each source with the HRTF (CListenerDirectHRTFConvolutionModel).</summary>
        DirectHRTF = 0,
        /// <summary>HRTF rendering through ambisonic virtual loudspeakers (CListenerAmbisonicVirtualLoudspeakersModel).</summary>
        AmbisonicHRTF = 1,
        /// <summary>Convolves each source with the BRIR (CListenerDirectBRIRConvolutionModel).</summary>
        DirectBRIR = 2,
        /// <summary>BRIR rendering through ambisonic reverberant virtual loudspeakers (CListenerAmbisonicReverberantVirtualLoudspeakersModel).</summary>
        AmbisonicBRIR = 3,
    }

    public static class PathModelExtensions
    {
        public static bool UsesHRTF(this PathModel model) => model == PathModel.DirectHRTF || model == PathModel.AmbisonicHRTF;
        public static bool UsesBRIR(this PathModel model) => !model.UsesHRTF();
    }

    /// <summary>When an HRTF path delays the direct sound by the time it takes to travel.</summary>
    public enum PropagationDelay
    {
        /// <summary>While the path has a simulated room (SDN or ISM), whose reflections are delayed by their own travel.</summary>
        WithSimulatedRooms = 0,
        On = 1,
        Off = 2,
    }

    /// <summary>
    /// One BRT listener model of a listener, with its settings. HRTF paths can also have
    /// environment models, which turn each source into the direct sound and reflections of a room.
    /// </summary>
    [Serializable]
    public class RenderPath
    {
        /// <summary>Unique in its listener.</summary>
        public string name = "HRTF";
        public PathModel model = PathModel.DirectHRTF;
        public bool enabled = true;
        public float gain = 1f;

        public bool spatialization = true;
        public bool interpolation = true;
        [Tooltip("BRIR paths only. On HRTF paths, the direct sound follows the AudioSource's volume rolloff.")]
        public bool distanceAttenuation = true;

        [Tooltip("HRTF paths only: delay the direct sound by the time it takes to travel. Moving sources then get Doppler " +
                 "on top of the AudioSource's Doppler Level, so set one of them to 0.")]
        public PropagationDelay propagationDelay = PropagationDelay.WithSimulatedRooms;

        [Tooltip("BRIR paths only: the BRIR plays the direct sound it was measured with, so this listener's HRTF paths don't. " +
                 "For using the measured room as a complete model.")]
        public bool rendersDirectSound;

        [Tooltip("HRTF paths only. Needs a near-field compensation filter.")]
        public bool nearField = true;
        [Tooltip("HRTF paths only.")]
        public bool itd = true;
        [Tooltip("HRTF paths only.")]
        public bool parallaxCorrection = true;

        /// <summary>HRTF paths only.</summary>
        public ResourceSelection hrtf = new ResourceSelection();

        /// <summary>HRTF paths only. Used while near field is on.</summary>
        public ResourceSelection nearFieldFilter = new ResourceSelection();

        /// <summary>BRIR paths only: the measured room this path renders.</summary>
        public BRIRSelection brir = new BRIRSelection();

        /// <summary>Older configurations: files this path used instead of its listener's. BRTConfiguration.Upgrade moves them.</summary>
        [HideInInspector] public ListenerFiles fileOverrides = new ListenerFiles();

        /// <summary>HRTF paths only: the simulated rooms each source's send reaches.</summary>
        public List<PathEnvironment> environments = new List<PathEnvironment>();

        public bool UsesHRTF => model.UsesHRTF();
        public bool UsesBRIR => model.UsesBRIR();

        /// <summary>Whether the direct sound is delayed by distance: propagationDelay, resolved.</summary>
        public bool DelaysDirectSound => UsesHRTF && propagationDelay switch
        {
            PropagationDelay.On => true,
            PropagationDelay.Off => false,
            _ => environments?.Any(e => e != null && e.enabled && e.UsesRoom) ?? false,
        };

        /// <summary>The BRIR's fades as loaded: with no fade-in while the BRIR renders the direct sound.</summary>
        public BRIRWindow LoadedWindow
        {
            get
            {
                var window = brir?.window ?? default;
                if (rendersDirectSound)
                    window.fadeInMs = window.fadeInRampMs = 0;
                return window;
            }
        }


        internal ListenerModelParameters ToNative(bool nearFieldAvailable) => new ListenerModelParameters
        {
            type = (ListenerModelType)model,
            enabled = enabled,
            gain = gain,
            spatializationEnabled = spatialization,
            interpolationEnabled = interpolation,
            itdSimulationEnabled = UsesHRTF && itd,
            nearFieldEffectEnabled = UsesHRTF && nearField && nearFieldAvailable,
            parallaxCorrectionEnabled = UsesHRTF && parallaxCorrection,
            distanceAttenuationEnabled = distanceAttenuation,
            propagationDelayEnabled = DelaysDirectSound,
            rendersDirectSound = UsesBRIR && rendersDirectSound,
        };
    }

    /// <summary>BRT's environment models. The values match the native plugin's.</summary>
    public enum EnvironmentType
    {
        /// <summary>
        /// Older configurations only, and ignored: every HRTF path now has its own free field, with its
        /// propagation delay set on the path.
        /// </summary>
        FreeField = 1,
        /// <summary>Scattering delay network for a shoebox room (CSDNEnvironmentModel).</summary>
        SDN = 2,
        /// <summary>Image source method for early reflections (CISMEnvironmentModel).</summary>
        ISM = 3,
    }

    /// <summary>An environment model feeding an HRTF path.</summary>
    [Serializable]
    public class PathEnvironment
    {
        /// <summary>Unique in its path.</summary>
        public string name = "SDN room";
        public EnvironmentType type = EnvironmentType.SDN;
        public bool enabled = true;
        public float gain = 1f;

        [Tooltip("SDN only: the room renders the direct sound too, so this listener's HRTF paths don't. For using the room " +
                 "as a complete model. Off, the room adds only reflections.")]
        public bool rendersDirectSound;
        [Tooltip("SDN and ISM only: render the reflections.")]
        public bool reverbPath = true;
        /// <summary>Older free-field environments only (see EnvironmentType.FreeField).</summary>
        [HideInInspector] public bool propagationDelay = true;
        /// <summary>Older free-field environments only. SDN always attenuates sound by 1/distance, and ISM by its own law.</summary>
        [HideInInspector] public bool distanceAttenuation = true;
        /// <summary>Older free-field environments only.</summary>
        [HideInInspector] public float distanceAttenuationDb = -6.0206f;

        [Tooltip("SDN and ISM only: the name of one of the configuration's rooms.")]
        public string room;

        public bool UsesRoom => type == EnvironmentType.SDN || type == EnvironmentType.ISM;

        internal EnvironmentModelParameters ToNative(Room roomData)
        {
            var parameters = new EnvironmentModelParameters
            {
                type = (EnvironmentModelType)type,
                enabled = enabled,
                gain = gain,
                directPathEnabled = type == EnvironmentType.SDN && rendersDirectSound,
                reverbPathEnabled = reverbPath,
                propagationDelayEnabled = propagationDelay,
                distanceAttenuationEnabled = distanceAttenuation,
                distanceAttenuationFactor = distanceAttenuationDb,
                roomLength = 1f,
                roomWidth = 1f,
                roomHeight = 1f,
                wallAbsorptionCoefficients = new float[Room.WallCount * Room.BandCount],
            };

            if (UsesRoom && roomData != null)
            {
                // The native plugin builds BRT with Unity's axes, so its shoebox's length, width and
                // height lie along Unity's x, y and z.
                var worldSize = roomData.WorldSize;
                parameters.roomLength = worldSize.x;
                parameters.roomWidth = worldSize.y;
                parameters.roomHeight = worldSize.z;
                var centre = roomData.WorldCentre;
                parameters.roomCentreX = centre.x;
                parameters.roomCentreY = centre.y;
                parameters.roomCentreZ = centre.z;
                roomData.CopyAbsorption(parameters.wallAbsorptionCoefficients);
            }

            return parameters;
        }
    }

    /// <summary>A shoebox room, shared by the environments that name it.</summary>
    [Serializable]
    public class Room
    {
        public const int WallCount = 6;
        public const int BandCount = 9;

        /// <summary>The walls, in the order of <see cref="walls"/>. Front faces Unity's +z, left -x and the ceiling +y.</summary>
        public static readonly string[] WallNames = { "Front", "Left", "Right", "Back", "Floor", "Ceiling" };

        // For each of BRT's walls (+x, +y, -y, -x, -z, +z, with Unity's axes), the index of ours.
        private static readonly int[] NativeWallOrder = { 2, 5, 4, 1, 3, 0 };

        /// <summary>Centre frequencies of the absorption bands, in Hz.</summary>
        public static readonly float[] BandFrequencies = { 62.5f, 125, 250, 500, 1000, 2000, 4000, 8000, 16000 };

        /// <summary>Unique in the configuration.</summary>
        public string name = "Room";

        [Tooltip("Length (front to back, along z), width (left to right, along x) and height (along y), in metres. " +
                 "The room stands on the scene's origin: its floor is at y = 0, centred on x = 0 and z = 0.")]
        public Vector3 size = new Vector3(6f, 5f, 3f);

        /// <summary>The room's extent along Unity's x, y and z axes: width, height and length.</summary>
        public Vector3 WorldSize => new Vector3(size.y, size.z, size.x);

        /// <summary>The room's centre in the scene. It stands on the origin, its floor at y = 0.</summary>
        public Vector3 WorldCentre => new Vector3(0f, size.z * 0.5f, 0f);

        /// <summary>Absorption of each wall, in the order of WallNames.</summary>
        public RoomWall[] walls = DefaultWalls();

        /// <summary>An ordinary room: plasterboard walls, a wooden floor and an acoustic tile ceiling.</summary>
        public static RoomWall[] DefaultWalls()
        {
            var defaults = new RoomWall[WallCount];
            for (int i = 0; i < WallCount; i++)
                defaults[i] = new RoomWall(WallMaterial.Find(i == 4 ? "Wood floor" : i == 5 ? "Acoustic ceiling tiles" : "Plasterboard"));
            return defaults;
        }

        public static RoomWall[] DefaultWalls(float absorption)
        {
            var defaults = new RoomWall[WallCount];
            for (int i = 0; i < WallCount; i++)
                defaults[i] = new RoomWall(absorption);
            return defaults;
        }

        /// <summary>Gives a wall (see WallNames) a material's absorption. False if there's no such material.</summary>
        public bool SetMaterial(int wall, string material) =>
            walls != null && wall >= 0 && wall < walls.Length && walls[wall] != null && walls[wall].SetMaterial(material);

        /// <summary>The area of a wall (see WallNames) in square metres.</summary>
        public float Area(int wall) => wall switch
        {
            0 or 3 => size.y * size.z, // front, back: width × height
            1 or 2 => size.x * size.z, // left, right: length × height
            _ => size.x * size.y,      // floor, ceiling: length × width
        };

        /// <summary>
        /// Estimated reverberation time (RT60) in a band, in seconds, by Eyring's formula: a
        /// guide to how the absorption sounds, not what the SDN or ISM simulation measures.
        /// </summary>
        public float EstimatedReverbTime(int band)
        {
            float volume = size.x * size.y * size.z, area = 0, absorbed = 0;
            for (int wall = 0; wall < WallCount; wall++)
            {
                var bands = walls != null && wall < walls.Length ? walls[wall]?.absorption : null;
                float a = bands != null && band < bands.Length ? Mathf.Clamp01(bands[band]) : 0f;
                area += Area(wall);
                absorbed += Area(wall) * a;
            }
            if (area <= 0 || volume <= 0)
                return 0;

            float mean = Mathf.Min(absorbed / area, 0.999f);
            if (mean <= 0)
                return float.PositiveInfinity;
            return 0.161f * volume / (-area * Mathf.Log(1 - mean));
        }

        // In BRT's order of the walls
        internal void CopyAbsorption(float[] destination)
        {
            for (int nativeWall = 0; nativeWall < WallCount; nativeWall++)
            {
                int wall = NativeWallOrder[nativeWall];
                for (int band = 0; band < BandCount; band++)
                {
                    var bands = walls != null && wall < walls.Length ? walls[wall]?.absorption : null;
                    destination[nativeWall * BandCount + band] = bands != null && band < bands.Length ? Mathf.Clamp01(bands[band]) : 0f;
                }
            }
        }
    }

    /// <summary>A wall's absorption coefficient in each band (see Room.BandFrequencies), from 0 (reflects all) to 1.</summary>
    [Serializable]
    public class RoomWall
    {
        /// <summary>
        /// The WallMaterial the absorption was taken from, or empty if it was set by hand. Only a
        /// label: the absorption is what BRT uses.
        /// </summary>
        public string material;

        public float[] absorption = new float[Room.BandCount];

        public RoomWall() { }

        public RoomWall(float value)
        {
            for (int i = 0; i < absorption.Length; i++)
                absorption[i] = value;
        }

        public RoomWall(WallMaterial material)
        {
            this.material = material.Name;
            absorption = material.Absorption;
        }

        /// <summary>Takes a material's absorption. False if there's no such material (see WallMaterial.All).</summary>
        public bool SetMaterial(string name)
        {
            var found = WallMaterial.Find(name);
            if (found == null)
                return false;
            material = found.Name;
            absorption = found.Absorption;
            return true;
        }
    }
}
