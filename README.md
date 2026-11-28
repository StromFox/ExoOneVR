# Exo One VR

![Exo One VR in-game title screen](assets/InGameTitle.png)

A seated, gamepad-first OpenXR mod for the Steam edition of **Exo One**. Fly the original craft in native stereo with independent head tracking, a third-person chase camera, and the game's original controls and soundtrack.

<a href="https://ko-fi.com/stromfox"><img src="assets/KoFiSupport.png" width="196" alt="Support me on Ko-fi"></a>

## Install and play

You need **a legitimate Steam copy of Exo One**, Windows 10 or 11 x64, an OpenXR runtime and headset, and a gamepad. This release supports Steam build **`16676923`**. Setup checks Steam's build ID and validates the game executable, Unity player, and gameplay assembly before adding VR files. Setup stops on other builds or modified copies of those files.

The mod uses the same Direct3D 11 rendering path on AMD Radeon, NVIDIA GeForce, and Intel GPUs that meet the requirements of your OpenXR runtime. Testing so far used an AMD Radeon RX 9070 XT and a Quest 3 with Virtual Desktop and VDXR. NVIDIA and Intel hardware testing is pending. [OpenXR graphics requirements](https://registry.khronos.org/OpenXR/specs/1.0/man/html/XrGraphicsRequirementsD3D11KHR.html)

1. Download **Exo-One-VR-Launcher-1.0.0.exe** from the [Exo One VR 1.0.0 release](../../releases/tag/v1.0.0).
2. Open it to install automatically. Setup finds the Steam library and shows its progress. If Steam detection comes up empty, select **Browse for Exo One** and choose the game folder to start setup.
3. Start Steam, connect the headset to your OpenXR runtime, and select **Launch VR**. For future sessions, use the **Exo One VR** shortcut on the desktop or in the Windows Start menu.

Setup adds five VR support files to the Steam installation and keeps the plugin and its settings under `%LOCALAPPDATA%\StromFox\Exo One VR`. Use Steam's **Play** button for flatscreen and the launcher's **Launch VR** button for VR. Both use the same game saves. Close Exo One before updating or uninstalling. **Uninstall** removes the files created by setup and the launcher shortcuts, and moves VR settings and captures into `Saved`. If you installed an earlier release that created a separate game copy, that copy stays at its previous location.

If setup finds an existing Exo One VR installation in your Steam folder, it checks all five VR support files and reuses them. Each Windows profile keeps its own VR settings. Uninstalling also removes the shared VR support files from the Steam folder.

The launcher loops the game's intro track quietly once it's ready. Use the speaker icon in the top-right corner to mute or unmute it. The first playback downloads a small decoder, and the music stops when you launch VR or close the launcher.

The installer is unsigned. The release includes SHA-256 checksums for the launcher and source archive. Setup verifies the SHA-256 of both runtime downloads, including cached archives, before extracting them. [Dependency versions and sources](docs/Dependencies.md)

## Controls and presentation

| Action | Shortcut |
| --- | --- |
| Fly, change gravity, and navigate menus | The original gamepad mappings |
| Recenter while seated | Double-click the right stick, or press **F8** |
| Save a stereo diagnostic | Click both sticks together, or press **F9** |

Game-engine cinematics render in stereo. Prerecorded footage appears at its source aspect ratio on an anchored screen.

## Settings and troubleshooting

In the launcher, **Open VR files** opens the directory containing `BepInEx\config\dev.exoone.vr.cfg`. Run VR once to create the file. Exit the game before editing it.

| Setting | Default | What it does |
| --- | --- | --- |
| `OpenXR.AutoReconnect` | `true` | Reattempt the VR connection while the game is open. |
| `OpenXR.OverrideResolution` | `false` | Leave disabled to let VDXR or your OpenXR runtime set render resolution. |
| `Comfort.WorldUnitsPerMeter` | `1.0` | Increase for a smaller apparent world or decrease for a larger world. |
| `Comfort.SeatedHeightMeters` | `0` | Adjust seated height. |
| `Comfort.StabilizeGameplayHeading` | `false` | Enable to hold a fixed view heading between recenters. |
| `UI.HideHudCrosses` | `true` | Hide the game's calibration crosses in VR. |
| `Diagnostics.Verbose` | `false` | Record detailed camera, scene, and frame-interval logs. |

If VR stays on the desktop, check that the headset is connected to the active OpenXR runtime. If setup fails, open its log in the installer. To report an in-game issue, include the scene, headset and runtime, `BepInEx\LogOutput.log`, and the relevant `left.png`, `right.png`, and `frame.txt` folder from `BepInEx\diagnostics`. The PNGs show the eye textures submitted to OpenXR. The runtime handles the final headset composition.

On AMD D3D11 driver `32.0.32029.2010`, the mod suppresses legacy particles in Sagan4, the simple wormhole, and IceWorld to avoid native crashes. The wormhole's whiteout still plays and triggers the next level.

## Build from source

Build on Windows against the matching local Steam installation. Extract BepInEx 5.4.23.2 Windows x64 to `.work\bepinex`. The build uses the Windows .NET Framework C# compiler. `Build.ps1` accepts `-GamePath` and `-BepInExPath` for custom paths. [BepInEx 5.4.23.2](https://github.com/BepInEx/BepInEx/releases/tag/v5.4.23.2)

```powershell
.\Build.ps1
.\Build-Launcher.ps1
```

`dist\ExoOneVR.dll` is the BepInEx plugin. `dist\Exo-One-VR-Launcher-1.0.0.exe` is the launcher and installer. `Stage-TestCopy.ps1` can stage the plugin into a disposable local copy for development. The scripts under `tools` regenerate the project's artwork and icon.

Run `Build-SourceArchive.ps1` to package the public source tree for GitHub. Keep local game copies, dependencies, and personal diagnostics in `.work`. Attach the launcher EXE, source ZIP, and SHA-256 checksums to the GitHub release.

See the [architecture and validation notes](docs/Architecture.md) for the rendering design, driver workaround, and tested transitions.

## License and credits

This is an independent community mod. StromFox's mod code, launcher, and original artwork are available under the project's MIT license. Exo One and its game assets and soundtrack belong to their respective rights holders. Setup uses locally installed Steam game files and downloads runtime dependencies from their upstream publishers. [MIT License](LICENSE)
