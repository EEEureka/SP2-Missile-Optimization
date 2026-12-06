# SP2 导弹优化补丁

[English](../README.md)

适用于 Windows x64 版《SimplePlanes 2》的独立 BepInEx 插件，提供新版导弹羽流和尾烟、比例导引，以及离架导弹和炸弹的目标登记。插件基于 **SimplePlanes 2 0.7.10.102** 构建。

![夜间发射时，尾焰照亮了附近的烟雾](media/night-launch.png)

## 插件功能

- **烟团尾迹。** 烟团分两阶段扩张，受原生风场和乱流影响，发动机熄火后逐渐消散。GPU 实例化、远景简化和按需半分辨率渲染用于降低大量重叠烟雾的开销，也保留 CPU 渲染路径。
- **马赫环尾焰。** 气压降低时外焰逐渐展开。环距和可见环数根据喷口尺寸、发动机类型和气压调整，亮环在尾焰中后段逐个变淡。矢量喷口偏转时，插件尾焰和新烟共用方向，并有短暂的视觉过渡。
- **比例导引。** 安装后，本地模拟、满足制导条件的导弹会使用比例导引。满足游戏原有高抛条件时，弹体自带的 `loft` 决定飞行弧线。
- **离架武器目标化。** 导弹和炸弹离架后可进入游戏目标列表。新版也接管了通用插件原有的已发射导弹爆炸伤害规则。

| 羽流细节 | 烟迹动图 |
| --- | --- |
| ![蓝天背景下的导弹尾焰](media/mach-diamond-plume.png) | ![烟迹持续扩散和漂移](media/exhaust-trails.gif) |

## 游戏内用法

打开 **设置 → 游戏 → Missile Optimization**，调整后点击 **应用**。

| 设置 | 效果 |
| --- | --- |
| **Mach Diamond Flame** | 使用新版或原版尾焰。两种模式都可使用下方的烟雾设置。 |
| **Smoke Turbulence** | 烟团额外的乱流速度，单位为米/秒。设为 0 时仍受原生风场影响。 |
| **Stage 1 Scale** | 第一阶段结束时，烟团宽度相对于起始宽度的倍率。 |
| **Stage 2 Growth Rate** | 第二阶段每秒增加多少倍起始宽度。 |
| **Smoke Lifetime** | 烟团的最长存留时间。 |

安装即启用比例导引，不需要开关或快捷键。插件不占用 **F10**，也不改变游戏原有的自毁按键。

发布版固定使用 **1.5 倍宽度**和 **1.5 倍自动长度**，保留原来的颜色和亮度，环数仍自动计算。试验用的 F7 菜单已移除。

## Windows x64 安装

1. 关闭 SimplePlanes 2。
2. 在仓库的 **Releases** 页下载 `SP2-Missile-Optimization-v1.4.9-win-x64.zip`，用 `SHA256SUMS.txt` 核对文件。
3. 解压到含 `SimplePlanes 2.exe` 的游戏目录。包内附 [BepInEx 5.4.23.5 Mono x64](https://github.com/BepInEx/BepInEx/releases/tag/v5.4.23.5)。
4. 如果装过独立尾烟插件，从 `BepInEx/plugins` 移除旧的 `SP2MissileSmoke.dll`。打开游戏后可在设置中确认插件出现。

**已有 BepInEx 或只升级插件。** 只替换 ZIP 内的 `BepInEx/plugins/SP2MissileOptimization.dll`，原有运行库和配置会保留。

**和通用插件一起使用。** 建议使用 **SP2 Gameplay Tweaks 0.4.64 或更新版本**，由导弹优化补丁接管飞行中导弹的两处爆炸伤害挂接。如果旧版通用插件仍在处理某项功能，导弹优化补丁会跳过对应的重复挂接。

**卸载。** 关闭游戏后删除 `BepInEx/plugins/SP2MissileOptimization.dll`。如果其他插件还在用 BepInEx，可以保留运行库。

## 编译与打包

需要 Windows PowerShell、已装 BepInEx 5 Mono 的 SimplePlanes 2 游戏目录，以及 Roslyn C# 编译器。

```powershell
.\build.ps1 -GameDir '<含 SimplePlanes 2.exe 的目录>' -Csc '<Roslyn csc.exe 的路径>'
.\package.ps1
```

编译产物是 `bin/SP2MissileOptimization.dll`。打包环节先核验固定版本的 BepInEx 上游 ZIP，再将发行 ZIP 和校验文件写到 `release/`。已有上游压缩包可用 `-BepInExArchive` 指定。安装包不含游戏程序集或游戏资产。 [第三方声明](../THIRD_PARTY_NOTICES.md)
