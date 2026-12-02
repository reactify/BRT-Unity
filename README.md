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

## Sample

The package includes a sample scene demonstrating basic usage.

After adding the package to a Unity project, the sample can be imported from Package Manager:

1. Open **Window > Package Manager**.
2. Select **BRT Unity** from the installed packages list.
3. Open the **Samples** section.
4. Click **Import** next to the sample.

The imported sample can then be opened from the project’s `Assets/Samples` directory.

## Choosing a configuration

Open **BRT > Spatializer** and choose the **Project default** configuration, and optionally a different one for the open scene. The choice is saved in `Assets/Resources/BRTSettings.asset`, so builds use it too. Without it, every scene uses `BRTDefault`.

When a scene loads, BRT switches to that scene's configuration. Code can switch at any time with `BRTSystem.SetConfig(configuration, reset: true)`; the next scene load switches again.

Outside Play mode, the window edits the configuration asset itself and loads nothing. In Play mode it edits a live copy: changes apply immediately, reloading only the resources that changed, and **Revert** goes back to the asset.

## Sample rates

Unity processes audio at the output device's sample rate, so BRT runs at whatever rate the player's device uses. If the output device or its sample rate changes, the graph is rebuilt and its resources are loaded again.

In a configuration, each resource (HRTF, near-field compensation filter, BRIR) is a selected SOFA file plus optional alternatives: the same data recorded at other sample rates. Sample rates are read from the files themselves. When a resource is loaded:

- If the selected file is recorded at the output sample rate, it's used as it is.
- Otherwise, if one of its alternatives is recorded at the output rate, that alternative is used.
- Otherwise HRTFs, BRIRs and directivities are resampled to the output rate while loading. Near-field compensation filters can't be resampled, so near-field compensation is switched off and a warning is logged.

List as alternatives only files that really are the same data. The configuration Inspector compares each alternative with the selected file and warns if, for example, it's louder or has different measurements. It also shows how each resource will be used at the current output rate. At runtime, `BRTSystem.GetResourceStatus` and the `BRTSystem.ResourceStatusChanged` event report which file was loaded and how.

The bundled configurations list alternatives only for the near-field compensation filter, so their HRTF and BRIR are always the selected 48 kHz recordings. The bundled 96 kHz BRIRs, for example, are about 6 dB louder than their 48 kHz versions.

## Building from source

The repository contains both the Unity package and the native plugin source.

```text
native/
  Native plugin source and build setup.

brt-unity-package/
  Unity package contents.
```

Build the native plugin using the build setup provided in the `native` directory.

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
