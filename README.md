# SP2 Missile Optimization

[简体中文](doc/README.zh-CN.md)

A standalone BepInEx plugin for SimplePlanes 2 on Windows x64. It adds a tactical chart with picture-in-picture, new missile exhaust and smoke, proportional navigation, and target selection for released missiles and bombs. This alpha was built against **SimplePlanes 2 0.7.11.104f (Steam public build 27450468)**.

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

In flight, press **M** to show or hide the inset. Rebind **Toggle Picture-in-Picture** under **Other** in the game's controls. Press **Left Shift + M** or use the inset's top-right button to swap the flight and chart views. Drag the inset by its title bar and resize it from any edge or corner.

Opening the in-flight designer hides both chart views and releases the mouse. Returning to the same flight restores your layout. An inset you hid with **M** stays hidden.

On the full-screen chart, select a human or AI pilot on another team and choose **Friendly**, **Neutral** or **Hostile**. The choice applies to that entire team on your chart and the game's radar. AI pilots controlled on this computer use the same relationship between the two teams. Remote players, including your teammates, keep their own view.

Choose **Default** to follow the game's current standing again. Your choices last for the current flight and clear when you change teams or the target team empties. Tracking or locking another player leaves their standing unchanged and still triggers the game's usual alerts. Damage follows the existing rules. A local hostile mark alone cannot authorize automatic fire against a neutral player in multiplayer.

Open **Rules** at the bottom right of the full-screen chart to select hostile players, hostile missiles, neutral players and neutral missiles independently. The neutral player option is available only in single-player. New installations start with hostile missiles only. Upgrades keep the existing selection, and switching between Manual and Auto preserves it.

In **Rules**, choose which missiles the plugin can fire automatically against air and surface targets. It saves each list by craft name. Clearing a list disables automatic launches for that role. Laser-guided missiles are excluded. In air-to-surface mode, drag a targeting pod's laser marker on the full-screen chart to move its aim point.

Left-click a radar contact to select it, double-click to observe it, or choose a weapon and salvo size, then right-click a valid contact to fire. A native camera command leaves the observation view. Distance labels measure the 3D distance to your aircraft.

The full-screen chart shows the game clock at the top right. In single-player, use the controls below it to pause, resume or change speed. In multiplayer only the clock appears. Hover over a blue info icon for 0.2 seconds to view a group without changing the selection. The current selection stays amber. Scroll over the list or use the arrows to see more entries.

In multiplayer, click the **chat bubble** at the top left of the full-screen chart. Type a message and press **Enter** or click **Send**. You can send the first message in a room. The game's chat restrictions and 500-character limit apply.

Missiles touching the water can produce a splash column. The smoke transition setting uses the puff diameter as a percentage of the current view height. Its initial value is **0.6%**.

Open **Settings → Game → Missile Optimization** and click **Apply** after making changes.

| Setting | Effect |
| --- | --- |
| **Smoke Trail** | Choose **Layered Puffs** for a smooth trail of overlapping smoke particles, **Volumetric Smoke** (default) for a full 3D plume, or **Soft Contrail** for wispy edges. Soft Contrail uses the included IceClouds sprites from SP2 Turbofan Contrails and keeps the missile trail’s lighting, glow, expansion and fade. **Apply** also updates trails already in the air. |
| **Smoke Quality** | Only affects **Volumetric Smoke**. **High** is the default. Choose **Balanced** or **Performance** to reduce GPU load. If volumetric rendering is unavailable, the plugin falls back to particles. |
| **Mach Diamond Flame** | Toggle between the plugin plume and the stock flame. Smoke settings apply in both modes. |
| **Smoke Turbulence** | Set the extra turbulence speed in m/s. The game's wind still applies at zero. |
| **Stage 1 Scale** | Each unit represents two initial puff widths at the end of stage one. The default of 16 gives 32 initial widths. |
| **Stage 2 Growth Rate** | Each unit adds two initial widths per second to the base growth rate. The default of 16.25 gives 32.5 initial widths per second. |
| **Smoke Lifetime** | Set how long the puffs stay visible. |

Proportional navigation is enabled on installation. There is no guidance-mode hotkey or setting. The plugin does not use **F10** or change the game's self-destruct binding.

The release uses a **1.5× width** and **1.5× automatic length** for the Mach-diamond plume, with its original tint and brightness and an automatic diamond count. The experimental F7 menu has been removed.

## Install on Windows x64

1. Close SimplePlanes 2.
2. Download `SP2-Missile-Optimization-v1.6.0-alpha.1-win-x64.zip` from [v1.6.0-alpha.1](https://github.com/EEEureka/SP2-Missile-Optimization/releases/tag/v1.6.0-alpha.1) and check it against `SHA256SUMS.txt`. The [latest stable release](https://github.com/EEEureka/SP2-Missile-Optimization/releases/latest) is also available.
3. Extract the ZIP into the folder containing `SimplePlanes 2.exe`. It includes [BepInEx 5.4.23.5 Mono x64](https://github.com/BepInEx/BepInEx/releases/tag/v5.4.23.5).
4. Remove the older standalone `SP2MissileSmoke.dll` from `BepInEx/plugins` if installed. Start the game and open the settings above.

**Existing BepInEx install or upgrade.** Copy only `BepInEx/plugins/SP2MissileOptimization.dll` from the ZIP into the matching game folder. This keeps the shared runtime and your settings.

**Update notices.** Release builds check GitHub for newer releases by default. Open **News** on the main menu and scroll to the bottom to read the notice. To opt out, turn off **Plugin Update Notices** under **Settings → Game → Plugin Updates**.

**SP2 Gameplay Tweaks.** Use **0.4.64 or newer** alongside this release to put the two fired-missile damage hooks under Missile Optimization. If an older version already owns an overlapping hook, the plugin skips its own copy. Part of the plugin can therefore remain managed by the older mod.

**Uninstall.** Close the game and remove `BepInEx/plugins/SP2MissileOptimization.dll`. Leave the shared BepInEx runtime in place if other mods use it.

## Build and package

Use Windows PowerShell, a local copy of SimplePlanes 2 with BepInEx 5 Mono installed, and a Roslyn C# compiler.

```powershell
.\build.ps1 -GameDir '<folder containing SimplePlanes 2.exe>' -Csc '<path to Roslyn csc.exe>' -ReleaseVersion '<full release version>'
.\package.ps1
```

Include the prerelease suffix in `-ReleaseVersion` when applicable. Omitting it uses a clean checkout's exact release tag. A build without a known release version is marked `dev`, skips update checks and is for local testing.

The build writes `bin/SP2MissileOptimization.dll`. Packaging checks the pinned upstream BepInEx archive, then writes the ZIP and its checksum to `release/`. Pass `-BepInExArchive` to use a verified local copy of the official ZIP. No game files are bundled. [Third-party notices](THIRD_PARTY_NOTICES.md)
