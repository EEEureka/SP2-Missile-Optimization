# 导弹优化补丁

SimplePlanes 2 的独立 BepInEx 插件。当前版本使用游戏 0.7.10.102 的程序集构建。

- **比例导引。** 可在游戏原生制导与比例导引之间切换。比例导引模式沿用通用插件原先的近炸判定。
- **离架武器目标化。** 让已离架的导弹和炸弹进入游戏的目标列表，按游戏原有规则选择或锁定。
- **导弹尾烟。** 整合 SP2 Missile Smoke 1.2.14 的烟团式尾迹、风场、喷口照明和远景渲染。

## 构建与安装

需要 Windows 版 SimplePlanes 2、已安装的 BepInEx 5 Mono 和支持 C# 7.3 的 Roslyn `csc.exe`。在 PowerShell 中运行以下命令，将两个路径替换为本机路径。

```powershell
.\build.ps1 -GameDir '<游戏安装目录>' -Csc '<csc.exe 的完整路径>'
```

关闭游戏，把 `bin/SP2MissileOptimization.dll` 放入游戏的 `BepInEx/plugins`。从该目录移走旧 `SP2MissileSmoke.dll`。如果有 `SP2GameplayTweaks.dll`，请同时换成已拆出这三项功能的版本，0.4.63 或更新版本。插件遇到仍在生效的旧补丁时会跳过重叠功能，并在 BepInEx 日志中记录原因。

进入飞行场景后按 **F10** 切换制导方式，当前选择即时生效并保存。首次配置沿用通用插件已有的制导方式。没有旧设置时使用游戏原生制导。可在 `BepInEx/config/local.sp2.missileoptimization.cfg` 修改 `Weapons` 下的 `MissileGuidance` 和 `Input` 下的 `ToggleGuidance`。

## 离线测试

- `tests/run-missile-smoke-tests.ps1` 检查烟团扩张、风场、淡出和数量上限。接受与构建脚本相同的参数，需要 .NET 8 或更新版本的运行时。
- `tests/run-missile-guidance-tests.ps1` 检查制导和近炸行为，并核对安装版游戏的挂接位置。另需 `-GameSourceDir` 指向本地游戏源码参考目录。可传入 `-RecordedLaunchCsv` 使用已有游戏记录做回归。

游戏、Unity、BepInEx 和 Harmony 程序集由本机安装提供。仓库包含插件源码、尾烟贴图和离线测试。
