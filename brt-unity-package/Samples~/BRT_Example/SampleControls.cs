using System.Linq;
using BRT;
using UnityEngine;
using UnityEngine.UI;

/// <summary>
/// The sample's toggles: reverb on the active configuration, spatialization of the spheres, and a
/// soak test that keeps adding and removing spheres.
/// </summary>
public class SampleControls : MonoBehaviour
{
    public SphereSpawner spawner;
    public Toggle reverbToggle;
    public Toggle spatializeToggle;

    [Tooltip("Seconds between adding or removing a sphere in the soak test.")]
    public float soakInterval = 0.5f;

    [Tooltip("The most spheres the soak test plays at once.")]
    public int soakMaxSources = 16;

    private bool _spatialize = true;
    private bool _soak;
    private float _nextSoak;

    private void Start()
    {
        _spatialize = spawner.sphereEmitterPrefab.GetComponent<AudioSource>().spatialize;
        spatializeToggle.SetIsOnWithoutNotify(_spatialize);
    }

    /// <summary>
    /// Turns the reflections of the active configuration's rooms on or off: the reverb path of
    /// its SDN and ISM environments that are on, and the BRIR paths of listeners without one.
    /// The asset isn't changed.
    /// </summary>
    public void EnableReverb(bool on)
    {
        var config = BRTSystem.ActiveConfig;
        if (config == null)
            return;

        bool found = false;
        foreach (var listener in config.listeners)
        {
            bool simulated = listener.paths.Any(p => p.environments.Any(e => e.UsesRoom && e.enabled));
            foreach (var path in listener.paths)
            {
                if (path.UsesBRIR && !simulated)
                {
                    path.enabled = on;
                    found = true;
                }
                foreach (var environment in path.environments)
                    if (environment.UsesRoom && environment.enabled)
                    {
                        environment.reverbPath = on;
                        found = true;
                    }
            }
        }

        if (found)
            BRTSystem.ApplyChanges();
        else
            Debug.Log($"Configuration '{config.name}' has no room: add an SDN or ISM environment or a BRIR path.");
    }

    public void EnableSpatialize(bool on) => _spatialize = on;

    public void EnableSoakTest(bool on) => _soak = on;

    private void Update()
    {
        // Follows the configuration, which ListenerDemo or BRT > Spatializer can change
        reverbToggle.SetIsOnWithoutNotify(HasReverb(BRTSystem.ActiveConfig));

        // Spheres added since follow too
        foreach (var sphere in spawner.SpawnedSphereEmitters)
            sphere.GetComponent<AudioSource>().spatialize = _spatialize;

        if (_soak && Time.time >= _nextSoak)
        {
            _nextSoak = Time.time + soakInterval;
            if (spawner.Count == 0 || spawner.Count < soakMaxSources && Random.value < 0.5f)
                spawner.Spawn();
            else
                spawner.RemoveSource();
        }
    }

    private static bool HasReverb(BRTConfiguration config)
    {
        if (config == null)
            return false;
        foreach (var listener in config.listeners)
            foreach (var path in listener.paths)
            {
                if (path.UsesBRIR && path.enabled)
                    return true;
                foreach (var environment in path.environments)
                    if (environment.UsesRoom && environment.enabled && environment.reverbPath)
                        return true;
            }
        return false;
    }
}
