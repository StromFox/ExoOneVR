# Runtime dependencies and release contents

The launcher downloads these pinned archives over HTTPS. Setup compares the complete archive against its SHA-256 before extraction. The same check applies when setup reuses a local cached download.

| Runtime archive | SHA-256 |
| --- | --- |
| [BepInEx 5.4.23.2 Windows x64](https://github.com/BepInEx/BepInEx/releases/tag/v5.4.23.2) | `F752CE4E838F4C305B9DA1404B6745F2CFF23B8BFD494F79F0C84D0A01F59B46` |
| [Unity OpenXR 1.2.8](https://docs.unity3d.com/2021.1/Documentation/Manual/com.unity.xr.openxr.html) | `AAE987F49AB4AA356A7B9D1C6A9AE24ADBF927DC4E4EC8DB190B11EAB739FA3E` |

Launcher music uses the optional vgmstream r2168 Windows x64 archive, downloaded on first playback. Its pinned SHA-256 is `692D45070852A35C1FA42726AA3C9DE528E44EEC925D37D99B1074256B99A229`. The launcher reads the track from the user's local Steam installation. The launcher and source packages contain no soundtrack files. [vgmstream r2168](https://github.com/vgmstream/vgmstream/releases/tag/r2168)

BepInEx and its included Doorstop loader have their own licenses. The Unity OpenXR archive identifies the Unity Companion License for package source and the Unity Package Distribution License for the other contents, and includes third-party notices for the OpenXR SDK. These dependencies are fetched from upstream during setup. [BepInEx license](https://github.com/BepInEx/BepInEx/blob/v5.4.23.2/LICENSE) · [Doorstop license](https://github.com/NeighTools/UnityDoorstop/blob/v4.3.0/LICENSE) · [Unity OpenXR package](https://packages.unity.com/com.unity.xr.openxr/-/com.unity.xr.openxr-1.2.8.tgz)

The public source ZIP contains project code, build and setup scripts, documentation, and artwork. The launcher embeds the compiled mod, setup scripts, project license, and launcher artwork and icon. Build-time references to the locally installed game and dependency libraries stay external.

The Proton ZIP contains the same compiled mod, a graphical launcher, a Python installer, and package metadata. Its installer verifies and reads the pinned dependency archives above.

`assets/MenuPlanet.mp4` is a silent 3840×2160 H.264 encode of *Black Marble 2016 (Rotating Globe)*, credited to NASA's Goddard Space Flight Center. The source ZIP includes the encode, and the plugin embeds it for offline playback. NASA's media usage guidelines apply to the footage. [Original video and credits](https://svs.gsfc.nasa.gov/30878/) · [NASA media usage guidelines](https://www.nasa.gov/nasa-brand-center/images-and-media/)

The README uses Ko-fi's official blue support badge. The launcher pairs a cyan cup icon with its Support me button. Both link to StromFox's creator page. [Ko-fi creator kit](https://more.ko-fi.com/brand-assets) · [Ko-fi logo permission](https://help.ko-fi.com/hc/en-us/articles/360007169493-Can-I-use-the-Ko-fi-logo-to-promote-my-page)
