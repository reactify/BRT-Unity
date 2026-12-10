using System.Linq;
using BRT;
using UnityEngine;
using UnityEngine.Audio;

/// <summary>
/// Tries BRT's listeners and rooms while the spheres play: listens from the camera or from a drone
/// flying around the scene, seen from just behind it, mixes the two listeners, chooses a measured
/// (BRIR) or simulated (SDN) room and outlines it, switches the spheres' directivity, and routes
/// them through BRT_Mixer or not.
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
    }

    private void Route()
    {
        foreach (var source in FindObjectsByType<AudioSource>(FindObjectsSortMode.None))
            if (source.spatialize)
            {
                source.outputAudioMixerGroup = _throughMixer ? brtMixer : null;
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
        GUILayout.BeginArea(new Rect(Screen.width - 290, 10, 280, 450), GUI.skin.box);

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
