# Exo One VR on Linux with Proton

The Proton package installs Exo One VR for the Windows Steam edition, build `16676923`. Use Steam on x86-64 Linux, Python 3.9 or newer with Tk, and a working SteamVR OpenXR setup. If needed, install Tk from your desktop's software manager. Common package names are `python3-tk`, `python3-tkinter`, or `tk`. Use a current Valve Proton version and its default DXVK Direct3D 11 renderer. Linux headset validation is pending. [Valve Proton](https://github.com/ValveSoftware/Proton) · [BepInEx on Proton](https://docs.bepinex.dev/master/articles/advanced/steam_interop.html)

## Install and play

1. Unzip `Exo-One-VR-Proton-<version>.zip` and open **Exo One VR.desktop**. If your file manager asks, use its **Run** or **Allow Launching** action to open the desktop file.
2. Select **Install VR**. Use **Browse** if setup needs the game folder. Steam's **Manage → Browse local files** opens the right folder.
3. Start SteamVR, confirm it is the active OpenXR runtime, then select **Launch VR**. For a fresh Proton setup, Steam opens flatscreen once to prepare the game's prefix. Close the game and select **Launch VR** again.

The launcher sends VR arguments when you select **Launch VR** and configures Wine's `winhttp` override for Exo One inside the game's Proton prefix. Use Steam's **Play** button for flatscreen. If you entered VR launch arguments for the earlier terminal installer, clear those arguments when switching to the graphical launcher.

Setup verifies the Steam build and hashes the game executable, Unity player, and main gameplay assembly. It downloads two pinned runtime archives and verifies their hashes before reading them. [Dependency downloads](Dependencies.md)

## Update or uninstall

Close Exo One and open the new package's launcher to update. Select **Uninstall** from the launcher to remove VR.

Uninstall removes the VR files and Wine override created by the Proton package. It leaves settings, logs, and captures in `ExoOneVR-Proton/BepInEx`, and keeps matching files already present when setup ran.

## Troubleshooting

- If setup rejects a file, check the path it reports. The installer can reuse identical shared files from a previous Windows-launcher attempt. It stops for a conflicting Doorstop or OpenXR file.
- If the game launches flat, check that SteamVR is running and active, then look for `ExoOneVR-Proton/BepInEx/LogOutput.log` in the game folder. Mention your Linux distribution, Proton version, GPU, and OpenXR runtime in a report. [Valve Proton logging](https://github.com/ValveSoftware/Proton#runtime-config-options)
- The package also includes `install.py` for command-line setup and removal. Run `python3 install.py --help` for available options, including `--archives` for offline setup with local copies of both pinned archives.
