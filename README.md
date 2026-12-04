# 导弹优化补丁

SimplePlanes 2 的独立 BepInEx 插件。当前版本使用游戏 0.7.10.102 的程序集构建。

- **比例导引。** 可在游戏原生制导与比例导引之间切换。比例导引模式沿用通用插件原先的近炸判定。
- **离架武器目标化。** 让已离架的导弹和炸弹进入游戏的目标列表，按游戏原有规则选择或锁定。
- **导弹尾烟。** 整合 SP2 Missile Smoke 1.2.14 的烟团式尾迹、风场、喷口照明和远景渲染。

## 尾焰与尾烟设置

打开游戏原生的 **设置 → 游戏 → 导弹优化补丁**。点击 **应用** 后即时生效，并写入插件的 BepInEx 配置。

| 设置 | 默认值 | 效果 |
| --- | --- | --- |
| 新版马赫环尾焰 | 开启 | 开启时使用原创的多段发光尾焰。关闭时恢复游戏原版尾焰，烟迹继续使用下方设置。 |
| 烟迹乱流风速 | 18.31 米/秒 | 调整烟团自身的乱流运动。设为 0 时仍受游戏环境风影响。 |
| 一阶段扩散倍率 | 16× | 第一阶段结束时的烟团宽度，以起始宽度为基准。 |
| 二阶段扩散速度 | 16.25×/秒 | 第二阶段的基准增长速度，以每秒增加多少倍起始宽度表示。 |
| 烟雾寿命 | 30 秒 | 烟团的最长留存时间。 |

新版尾焰跟随喷口。游戏有动画喷口角度时直接使用该角度，当前版本的矢量导弹用弹体转向估算尾焰的视觉偏转。

## 马赫环独立菜单

按 **F7** 打开或关闭。粗细、长度、色相、饱和度、亮度和手动环数即时生效。环数设为 **自动** 时按游戏数据变化。设置会自动保存，快捷键可在配置的 `Input` 下修改 `MachDiamondMenu`。

尾焰粗细以弹径为基准。自动长度随游戏额定推力和高空低气压适度增加，环距随之拉开。高推力会增加可见环数，极低气压下则减少清晰的环。喷气发动机使用更短的尾焰和更少的环。倍率在自动外观上叠加，手动环数只替换环数。

这些曲线服务于游戏画面。环境趋势参考 NASA 对大气压力和喷流冲击结构的说明。 [NASA 大气参数](https://www1.grc.nasa.gov/beginners-guide-to-aeronautics/air-properties-definitions/) · [NASA 喷流流场图](https://fun3d.larc.nasa.gov/papers/aiaa-2014-0232.pdf#page=13)

## 构建与安装

需要 Windows 版 SimplePlanes 2、已安装的 BepInEx 5 Mono 和支持 C# 7.3 的 Roslyn `csc.exe`。在 PowerShell 中运行以下命令，将两个路径替换为本机路径。

```powershell
.\build.ps1 -GameDir '<游戏安装目录>' -Csc '<csc.exe 的完整路径>'
```

关闭游戏，把 `bin/SP2MissileOptimization.dll` 放入游戏的 `BepInEx/plugins`。从该目录移走旧 `SP2MissileSmoke.dll`。如果有 `SP2GameplayTweaks.dll`，请同时换成已拆出这三项功能的版本，0.4.63 或更新版本。插件遇到仍在生效的旧补丁时会跳过重叠功能，并在 BepInEx 日志中记录原因。

进入飞行场景后按 **F10** 切换制导方式，当前选择即时生效并保存。首次配置沿用通用插件已有的制导方式。没有旧设置时使用游戏原生制导。可在 `BepInEx/config/local.sp2.missileoptimization.cfg` 修改 `Weapons` 下的 `MissileGuidance` 和 `Input` 下的 `ToggleGuidance`。

## 离线测试

- `tests/run-missile-smoke-tests.ps1` 检查烟团扩张、风场、淡出和数量上限，并验证调整现有烟迹和马赫环轮廓。接受与构建脚本相同的参数，需要 .NET 8 或更新版本的运行时。
- `tests/run-missile-guidance-tests.ps1` 检查制导和近炸行为，并核对安装版游戏的挂接位置。另需 `-GameSourceDir` 指向本地游戏源码参考目录。可传入 `-RecordedLaunchCsv` 使用已有游戏记录做回归。

游戏、Unity、BepInEx 和 Harmony 程序集由本机安装提供。仓库包含插件源码、尾烟贴图和离线测试。
