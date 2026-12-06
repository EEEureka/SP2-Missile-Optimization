# SP2 Missile Optimization

[简体中文](doc/README.zh-CN.md)

A standalone BepInEx plugin for SimplePlanes 2 on Windows x64. It adds new missile exhaust and smoke, proportional navigation, and target selection for released missiles and bombs. Built against **SimplePlanes 2 0.7.10.102**.

![A nighttime launch with smoke lit by the exhaust](doc/media/night-launch.png)

## Features

- **Smoke trails.** Smoke puffs expand in two stages, drift with wind and turbulence, and linger after burnout. GPU instancing, simpler distant trails, and adaptive half-resolution rendering reduce the cost of overlapping smoke. CPU rendering remains available.
- **Mach-diamond exhaust.** The plume spreads in thinner air. Diamond spacing and visibility adapt to the nozzle size, engine type, and pressure. The bright pattern fades into the rest of the plume. On thrust-vectoring missiles, the plugin flame and fresh smoke follow the same nozzle direction with a short visual transition.
- **Proportional navigation.** The plugin uses proportional navigation for eligible missiles simulated locally. The missile's own `loft` controls its arc when the game's normal loft conditions apply.
- **Released weapon targets.** Missiles and bombs can appear in the game's target list after release. The plugin also carries over the blast-damage rules for fired missiles from SP2 Gameplay Tweaks.

| Plume detail | Smoke trail in motion |
| --- | --- |
| ![Missile exhaust against a blue sky](doc/media/mach-diamond-plume.png) | ![A lingering smoke trail spreading and drifting](doc/media/exhaust-trails.gif) |

## Use in game

Open **Settings → Game → Missile Optimization** and click **Apply** after making changes.

| Setting | Effect |
| --- | --- |
| **Mach Diamond Flame** | Toggle between the plugin plume and the stock flame. Smoke settings apply in both modes. |
| **Smoke Turbulence** | Set the extra turbulence speed in m/s. The game's wind still applies at zero. |
| **Stage 1 Scale** | Set the smoke width at the end of the first expansion stage, relative to its starting width. |
| **Stage 2 Growth Rate** | Set the rate of later expansion in starting widths per second. |
| **Smoke Lifetime** | Set how long the puffs stay visible. |

Proportional navigation is enabled on installation. There is no guidance-mode hotkey or setting. The plugin does not use **F10** or change the game's self-destruct binding.

The release uses a **1.5× width** and **1.5× automatic length** for the Mach-diamond plume, with its original tint and brightness and an automatic diamond count. The experimental F7 menu has been removed.

## Install on Windows x64

1. Close SimplePlanes 2.
2. Download `SP2-Missile-Optimization-v1.4.9-win-x64.zip` from the repository's **Releases** page and check it against `SHA256SUMS.txt`.
3. Extract the ZIP into the folder containing `SimplePlanes 2.exe`. It includes [BepInEx 5.4.23.5 Mono x64](https://github.com/BepInEx/BepInEx/releases/tag/v5.4.23.5).
4. Remove the older standalone `SP2MissileSmoke.dll` from `BepInEx/plugins` if installed. Start the game and open the settings above.

**Existing BepInEx install or upgrade.** Copy only `BepInEx/plugins/SP2MissileOptimization.dll` from the ZIP into the matching game folder. This keeps the shared runtime and your settings.

**SP2 Gameplay Tweaks.** Use **0.4.64 or newer** alongside this release to put the two fired-missile damage hooks under Missile Optimization. If an older version already owns an overlapping hook, the plugin skips its own copy. Part of the plugin can therefore remain managed by the older mod.

**Uninstall.** Close the game and remove `BepInEx/plugins/SP2MissileOptimization.dll`. Leave the shared BepInEx runtime in place if other mods use it.

## Build and package

Use Windows PowerShell, a local copy of SimplePlanes 2 with BepInEx 5 Mono installed, and a Roslyn C# compiler.

```powershell
.\build.ps1 -GameDir '<folder containing SimplePlanes 2.exe>' -Csc '<path to Roslyn csc.exe>'
.\package.ps1
```

The build writes `bin/SP2MissileOptimization.dll`. Packaging checks the pinned upstream BepInEx archive, then writes the ZIP and its checksum to `release/`. Pass `-BepInExArchive` to use a verified local copy of the official ZIP. No game files are bundled. [Third-party notices](THIRD_PARTY_NOTICES.md)
