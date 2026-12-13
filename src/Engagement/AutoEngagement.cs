using System.Runtime.CompilerServices;
using Assets.Scripts.Craft.Parts.Modifiers.Weapons;

namespace SP2MissileOptimization.Engagement
{
    // 自动交战的总开关。所有新增补丁从这里判定是否接管。
    //
    // 关闭时补丁必须完全退回原版：前缀直接返回 true，不改变任何游戏状态。
    // 手动交战模式下玩家的体验与未安装本功能时逐字一致。
    internal static class AutoEngagement
    {
        private static bool _enabled;
        internal static bool Enabled
        {
            get => _enabled;
            set
            {
                if (_enabled == value) return;
                _enabled = value;
                if (!value) AutoEngagementHost.Instance?.SuspendAll();
            }
        }

        internal static bool Active => Enabled;
    }

    // 由自动交战发射的导弹。
    //
    // 原版 MissileWeaponSystem.ProcessTarget 会把同组所有 ContinuousLock 导弹强制改指向当前
    // 选中目标。对这里登记过的导弹，插件恢复它们各自的目标绑定，否则多枚 Fox1 打不同目标时
    // 会被拉回同一个目标。
    //
    // 只标记、不写 XML、不改部件数据；导弹销毁后随弱表回收。
    internal static class AutoEngagementMissiles
    {
        private static readonly ConditionalWeakTable<MissileScript, object> AutoFired =
            new ConditionalWeakTable<MissileScript, object>();

        private static readonly object Marker = new object();

        internal static void MarkAutoFired(MissileScript missile)
        {
            if (missile == null)
            {
                return;
            }

            object existing;
            if (!AutoFired.TryGetValue(missile, out existing))
            {
                AutoFired.Add(missile, Marker);
            }
        }

        internal static bool WasAutoFired(MissileScript missile)
        {
            object unused;
            return missile != null && AutoFired.TryGetValue(missile, out unused);
        }
    }
}
