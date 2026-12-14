# BRT Unity

BRT Unity is a Unity wrapper for the **[Binaural Rendering Toolbox](https://grupodiana.github.io/BRT-Documentation) (BRT)**.

It exposes BRT functionality to Unity through a standard Unity package interface, allowing BRT-based binaural rendering to be used from Unity projects.

## Adding the package to a Unity project

The package can be added to a Unity project through Unity’s Package Manager.

1. Open the Unity project.
2. Open **Window > Package Manager**.
3. Click the **+** button.
4. Select **Add package from git URL...**.
5. Enter the package URL:

   ```text
   https://github.com/reactify/BRT-Unity.git?path=/brt-unity-package
   ```

6. Click **Add**.

Unity will download the package and add it to the project.

Then open **BRT > Spatializer**. It checks the project's audio settings, such as BRT being the spatializer plugin, and fixes them for you.

## Sample

The package includes a sample scene demonstrating basic usage.

After adding the package to a Unity project, the sample can be imported from Package Manager:

1. Open **Window > Package Manager**.
2. Select **BRT Unity** from the installed packages list.
3. Open the **Samples** section.
4. Click **Import** next to the sample.

The imported sample can then be opened from the project’s `Assets/Samples` directory.

In Play mode, its toggles switch reverb, spatialization and a soak test that keeps adding and removing spheres.

## Configurations

A configuration (**Create > BRT > Configuration**) describes what BRT builds:

- **Listeners**: all are built; you hear the **active** one.
- **Paths**: each listener sums its paths. A path renders every source with an HRTF or a BRIR, directly or through ambisonics, and has its own files and options (near field, ITD, gain and so on).
- **Environments**: SDN or ISM rooms, on HRTF paths only. They add a room's reflections, fed by each source's Reverb Zone Mix. The direct sound follows the AudioSource's volume rolloff and has Unity's Doppler; reflections follow it by their extra travel time.
- **Rooms**: shoebox rooms with a material per surface, used by SDN and ISM environments. Rooms stand on the scene's origin, their floor at y = 0, and SDN is silent for sources and listeners outside the room.

The package includes three configurations:

| Configuration | Setup |
| --- | --- |
| `BRTHRTFOnly` | One HRTF path. |
| `BRTSDNRoom` | One HRTF path with an SDN room. |
| `BRTDefault` | An HRTF path for the direct sound and a BRIR path for the room, with the BRIR's direct sound faded out. |

Choose the project's configuration in **BRT > Spatializer**. In Play mode, changes there apply immediately. From code, use `BRTSystem.SetConfig(configuration)`.

## Sound sources

Any AudioSource with **Spatialize** on is rendered by every path, with no mixer routing. To process BRT's mix with mixer effects, add the **BRT Manager** effect to a mixer group and route the sources to it.

The optional **BRT > Spatializer Source** component sends a source to one listener, leaves out paths, and adds a directivity.

## Listeners

Listeners are at the AudioListener, and you hear the active one. From scripts:

- `BRTSystem.SetActiveListener(name)` switches to another listener, with a short fade.
- `BRTSystem.SetListenerTransform(name, transform)` puts a listener at a transform instead, such as a second camera.
- `BRTSystem.SetListenerGain(name, gain)` mixes listeners. Listeners at 0 aren't rendered.

## SOFA files

HRTFs, BRIRs, near-field filters and directivities are SOFA files. To add your own, put `.sofa` files anywhere in `Assets`. Files of impulse responses are imported as HRTFs; select a file and set **Used as** for a BRIR or a directivity.

Files in one folder whose names differ only in the sample rate (`Foo_44100Hz.sofa`, `Foo_48000Hz.sofa`) are versions of the same data. By default, the version matching the output rate is used; otherwise the file is resampled.

Builds include only the files that are used.

## Building from source

The repository contains both the Unity package and the native plugin source.

```text
native/
  Native plugin source and build setup.

brt-unity-package/
  Unity package contents.
```

Build the native plugin using the build setup provided in the `native` directory.

While developing it on macOS, configure with `-DBRT_HOT_RELOAD=ON`: Unity then gets a loader, and a rebuilt plugin is loaded into the running editor, on its own or from **BRT > Reload Native Plugin**. Restart Unity once after turning it on or off. Changes to the effects' parameters, or a new function for C#, still need a restart.

After building, the local package can be added to a Unity project through Package Manager:

1. Open **Window > Package Manager**.
2. Click the **+** button.
3. Select **Add package from disk...**.
4. Select the package manifest:

   ```text
   brt-unity-package/package.json
   ```

Unity will add the local package to the project.

## Requirements

- Unity with Package Manager support.
- A supported native build toolchain for the target platform.
- The platform-specific build tools required by the native plugin.

## Acknowledgements
This project has received funding from the European Union’s Horizon 2020 research and innovation programme under grant agreement No. 101017743.
