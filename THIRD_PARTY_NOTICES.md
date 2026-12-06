# Third-party notices

The Windows x64 ZIP includes the files from the official
[BepInEx 5.4.23.5 Mono bundle](https://github.com/BepInEx/BepInEx/releases/tag/v5.4.23.5).
The packaging script verifies the upstream archive's SHA-256 before copying its
files unchanged.

| Component | License | Corresponding source |
| --- | --- | --- |
| BepInEx 5.4.23.5 | MIT | [BepInEx v5.4.23.5](https://github.com/BepInEx/BepInEx/tree/v5.4.23.5) |
| UnityDoorstop 4.5.0 | LGPL-2.1 | [UnityDoorstop v4.5.0](https://github.com/NeighTools/UnityDoorstop/tree/v4.5.0) |
| HarmonyX 2.9.0 | MIT | [HarmonyX v2.9.0](https://github.com/BepInEx/HarmonyX/tree/v2.9.0) |
| MonoMod 22.01.29.01 | MIT | [MonoMod v22.01.29.01](https://github.com/MonoMod/MonoMod/tree/v22.01.29.01) |
| Mono.Cecil 0.10.4 | MIT | [Mono.Cecil 0.10.4](https://github.com/jbevain/cecil/tree/0.10.4) |

License texts are in [third_party/licenses](third_party/licenses/) in the
repository and in the same directory inside the ZIP. UnityDoorstop is a
separately replaceable library at `winhttp.dll`. SimplePlanes 2 and Unity
game files are supplied by the player's game installation.
