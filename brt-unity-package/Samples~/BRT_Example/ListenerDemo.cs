using System.Linq;
using BRT;
using UnityEngine;
using UnityEngine.Audio;

/// <summary>
/// Tries BRT's listeners and rooms while the spheres play: listens from the camera or from a drone
/// flying around the scene, seen from just behind it, mixes the two listeners, chooses a measured
/// (BRIR) or simulated (SDN) room and outlines it, switches the spheres' directivity, and routes
/// them through BRT_Mixer or not. A tone swinging past the camera, and Unity's Doppler switched on
/// and off, show that moving sources have Unity's Doppler and their reflections follow.
/// </summary>
public class ListenerDemo : MonoBehaviour
{
    [Tooltip("A configuration with the two listeners below, used instead of the project default. Empty to keep the project default.")]
    public BRTConfiguration configuration;

    [Tooltip("The listener at the AudioListener, which moves with the view.")]
    public string headListener = "Head";

    [Tooltip("The listener on the drone.")]
    public string droneListener = "Drone";

    [Tooltip("The mixer group with the BRT Manager effect, for 'Play through BRT_Mixer'.")]
    public AudioMixerGroup brtMixer;

    [Tooltip("The directivity 'Directivity' gives sources without a Spatializer Source.")]
    public SofaFile directivity;

    private enum RoomModel { None, BRIR, SDN }
    private static readonly string[] RoomModelNames = { "None", "BRIR", "SDN" };

    private Camera _mainCamera, _droneCamera;
    private Transform _drone;
    private LineRenderer[] _outline;
    private bool _throughMixer;
    private bool _directivity;
    private float _nextRouting;
    private AudioSource _tone;
    private bool _unityDoppler = true;

    // The tone swings along x, beside the camera, inside the sample's room: up to 13.5 m/s
    private const float ToneSwing = 4.5f, ToneRate = 3f;
    private static readonly Vector3 ToneLine = new Vector3(0, 1.2f, 1.5f);

    private void Start()
    {
        if (configuration != null)
            BRTSystem.SetConfig(configuration, reset: true);

        _mainCamera = Camera.main;

        _drone = GameObject.CreatePrimitive(PrimitiveType.Cube).transform;
        _drone.name = "Drone";
        _drone.localScale = new Vector3(0.4f, 0.15f, 0.4f);
        Destroy(_drone.GetComponent<Collider>());
        BRTSystem.SetListenerTransform(droneListener, _drone);

        // Not a child of the drone, which is scaled. Unity's AudioListener moves with the view.
        _droneCamera = new GameObject("Drone camera").AddComponent<Camera>();
        _droneCamera.gameObject.AddComponent<AudioListener>();
        _droneCamera.gameObject.SetActive(false);

        _outline = CreateOutline();
        _tone = CreateTone();
    }

    private void Update()
    {
        // Circles the other way, 3 m out, inside the spheres' circle, facing where it's going
        float angle = -Time.time * 2 * Mathf.PI / 15;
        var position = new Vector3(3 * Mathf.Cos(angle), 1.5f, 3 * Mathf.Sin(angle));
        _drone.SetPositionAndRotation(position, Quaternion.LookRotation(new Vector3(Mathf.Sin(angle), 0, -Mathf.Cos(angle))));
        // Just behind and above, inside the room with it
        _droneCamera.transform.SetPositionAndRotation(position - _drone.forward * 1.5f + Vector3.up * 0.4f,
            Quaternion.LookRotation(_drone.forward * 1.5f - Vector3.up * 0.4f));

        // Spheres added since are routed, and given directivity, too
        if (Time.unscaledTime >= _nextRouting)
        {
            _nextRouting = Time.unscaledTime + 0.5f;
            Route();
        }

        DrawOutline(SimulatedRoom());

        if (_tone.isPlaying)
            _tone.transform.position = ToneLine + Vector3.right * (ToneSwing * Mathf.Sin(Time.time * ToneRate));
    }

    private void Route()
    {
        foreach (var source in FindObjectsByType<AudioSource>(FindObjectsSortMode.None))
            if (source.spatialize)
            {
                source.outputAudioMixerGroup = _throughMixer ? brtMixer : null;
                source.dopplerLevel = _unityDoppler ? 1 : 0;
                SetDirectivity(source);
            }
    }

    // Spatializer Source does the work; a source without one is given one, with the demo's directivity
    private void SetDirectivity(AudioSource source)
    {
        if (!source.TryGetComponent<SpatializerSource>(out var spatializerSource))
        {
            if (!_directivity || directivity == null)
                return;
            spatializerSource = source.gameObject.AddComponent<SpatializerSource>();
            spatializerSource.SetDirectivity(directivity);
        }
        if (spatializerSource.DirectivityEnabled != _directivity)
            spatializerSource.DirectivityEnabled = _directivity;
    }

    // The room of the first SDN or ISM environment that's on, or null
    private static Room SimulatedRoom()
    {
        var config = BRTSystem.ActiveConfig;
        var environment = config?.listeners.SelectMany(l => l.paths).SelectMany(p => p.environments)
            .FirstOrDefault(e => e.UsesRoom && e.enabled);
        return environment != null ? config.FindRoom(environment.room) : null;
    }

    private static RoomModel CurrentRoomModel()
    {
        var paths = BRTSystem.ActiveConfig?.listeners.SelectMany(l => l.paths).ToList();
        if (paths == null)
            return RoomModel.None;
        if (paths.Any(p => p.environments.Any(e => e.UsesRoom && e.enabled)))
            return RoomModel.SDN;
        return paths.Any(p => p.UsesBRIR && p.enabled) ? RoomModel.BRIR : RoomModel.None;
    }

    // Switches the configuration's BRIR paths or SDN rooms on, with their reflections, and the other off.
    // A room environment that's off passes the sound straight to its path.
    private static void SetRoomModel(RoomModel model)
    {
        var config = BRTSystem.ActiveConfig;
        if (config == null)
            return;
        foreach (var path in config.listeners.SelectMany(l => l.paths))
        {
            if (path.UsesBRIR)
                path.enabled = model == RoomModel.BRIR;
            foreach (var environment in path.environments.Where(e => e.UsesRoom))
            {
                environment.enabled = model == RoomModel.SDN;
                environment.reverbPath = true;
            }
        }
        BRTSystem.ApplyChanges();
    }

    // BRT renders an SDN room only for sources and listeners inside it
    private static bool IsInside(Room room, Vector3 position)
    {
        var half = room.WorldSize * 0.5f;
        var p = position - room.WorldCentre;
        return Mathf.Abs(p.x) < half.x && Mathf.Abs(p.y) < half.y && Mathf.Abs(p.z) < half.z;
    }

    private void OnGUI()
    {
        GUILayout.BeginArea(new Rect(Screen.width - 290, 10, 280, 560), GUI.skin.box);

        GUILayout.Label("Listen from");
        bool fromDrone = _droneCamera.gameObject.activeSelf;
        bool chosenDrone = GUILayout.Toolbar(fromDrone ? 1 : 0, new[] { "Camera", "Drone" }) == 1;
        if (chosenDrone != fromDrone)
            ListenFrom(chosenDrone);

        GUILayout.Label("Mix");
        GainSlider(headListener + " (camera)", headListener);
        GainSlider(droneListener + " (cube)", droneListener);

        GUILayout.Space(8);
        GUILayout.Label("Room");
        var current = CurrentRoomModel();
        var chosen = (RoomModel)GUILayout.Toolbar((int)current, RoomModelNames);
        if (chosen != current)
            SetRoomModel(chosen);
        if (SimulatedRoom() is { } room)
        {
            var size = room.WorldSize;
            GUILayout.Label($"Outlined: {size.x:0.#} × {size.z:0.#} m, {size.y:0.#} m high, standing on the origin. " +
                            "Outside it, SDN is silent.");
            var audioListener = FindAnyObjectByType<AudioListener>();
            if (audioListener != null)
                RoomStatus(room, headListener + " (camera)", headListener, audioListener.transform.position);
            RoomStatus(room, droneListener + " (cube)", droneListener, _drone.position);
        }

        GUILayout.Space(8);
        bool directivityOn = GUILayout.Toggle(_directivity, " Directivity (spheres face where they're going)");
        if (directivityOn != _directivity)
        {
            _directivity = directivityOn;
            Route();
        }

        bool throughMixer = GUILayout.Toggle(_throughMixer, " Play through BRT_Mixer");
        if (throughMixer != _throughMixer)
        {
            _throughMixer = throughMixer;
            Route();
        }

        GUILayout.Space(8);
        GUILayout.Label("Doppler");
        bool toneOn = GUILayout.Toggle(_tone.isPlaying, " Tone swinging past the camera");
        if (toneOn != _tone.isPlaying)
        {
            _tone.gameObject.SetActive(toneOn);
            if (toneOn)
                _tone.Play();
        }
        bool unityDoppler = GUILayout.Toggle(_unityDoppler, " Unity's Doppler (the sources' Doppler Level)");
        if (unityDoppler != _unityDoppler)
        {
            _unityDoppler = unityDoppler;
            Route();
        }
        GUILayout.Label(_unityDoppler
            ? "On: the tone bends in pitch as it passes, and its reflections with it."
            : "Off: the tone keeps its pitch; its reflections shift a little, as their delay after it changes.");

        GUILayout.EndArea();
    }

    // Sees from the camera or the drone and hears only that listener
    private void ListenFrom(bool drone)
    {
        _droneCamera.gameObject.SetActive(drone);
        _mainCamera.gameObject.SetActive(!drone);
        BRTSystem.SetActiveListener(drone ? droneListener : headListener);
    }

    private static void RoomStatus(Room room, string label, string listener, Vector3 position)
    {
        if (BRTSystem.GetListenerGain(listener) > 0)
            GUILayout.Label($"{label}: {(IsInside(room, position) ? "inside" : "outside, so silent")}");
    }

    private static void GainSlider(string label, string listener)
    {
        float gain = BRTSystem.GetListenerGain(listener);
        GUILayout.Label($"{label}: {gain:0.00}");
        float changed = GUILayout.HorizontalSlider(gain, 0, 1);
        if (!Mathf.Approximately(changed, gain))
            BRTSystem.SetListenerGain(listener, changed);
    }

    // A small sphere playing a steady tone with a few harmonics, off until it's switched on
    private AudioSource CreateTone()
    {
        var tone = GameObject.CreatePrimitive(PrimitiveType.Sphere);
        tone.name = "Tone";
        tone.transform.localScale = Vector3.one * 0.25f;
        tone.transform.position = ToneLine;
        Destroy(tone.GetComponent<Collider>());

        // One second holds a whole number of cycles of 330 Hz, so the clip loops without a click
        int rate = AudioSettings.outputSampleRate;
        var samples = new float[rate];
        for (int i = 0; i < samples.Length; i++)
        {
            float phase = 2 * Mathf.PI * 330 * i / rate;
            samples[i] = 0.5f * (Mathf.Sin(phase) + Mathf.Sin(2 * phase) / 2 + Mathf.Sin(3 * phase) / 3) / 1.83f;
        }
        var clip = AudioClip.Create("Tone", samples.Length, 1, rate, false);
        clip.SetData(samples, 0);

        var source = tone.AddComponent<AudioSource>();
        source.clip = clip;
        source.loop = true;
        source.volume = 0.5f;
        source.spatialize = true;
        source.spatialBlend = 1;
        source.dopplerLevel = _unityDoppler ? 1 : 0;
        source.outputAudioMixerGroup = _throughMixer ? brtMixer : null;
        tone.SetActive(false);
        return source;
    }

    // The room's 12 edges, one line each
    private LineRenderer[] CreateOutline()
    {
        var parent = new GameObject("Room outline").transform;
        var shader = Shader.Find("Sprites/Default") ?? Shader.Find("UI/Default");
        var material = new Material(shader) { color = new Color(0.3f, 0.85f, 1f) };
        var lines = new LineRenderer[12];
        for (int i = 0; i < lines.Length; i++)
        {
            var line = new GameObject("Edge").AddComponent<LineRenderer>();
            line.transform.SetParent(parent, false);
            line.sharedMaterial = material;
            line.widthMultiplier = 0.04f;
            line.positionCount = 2;
            line.useWorldSpace = true;
            lines[i] = line;
        }
        parent.gameObject.SetActive(false);
        return lines;
    }

    private void DrawOutline(Room room)
    {
        var parent = _outline[0].transform.parent.gameObject;
        parent.SetActive(room != null);
        if (room == null)
            return;

        var h = room.WorldSize * 0.5f;
        var c = room.WorldCentre;
        Vector3 Corner(int i) => c + new Vector3((i & 1) != 0 ? h.x : -h.x, (i & 2) != 0 ? h.y : -h.y, (i & 4) != 0 ? h.z : -h.z);
        int line = 0;
        for (int i = 0; i < 8; i++)
            for (int axis = 1; axis < 8; axis <<= 1)
                if ((i & axis) == 0)
                {
                    _outline[line].SetPosition(0, Corner(i));
                    _outline[line].SetPosition(1, Corner(i | axis));
                    line++;
                }
    }
}
