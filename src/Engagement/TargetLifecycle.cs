using System;
using System.Collections.Generic;
using Assets.Scripts.Flight;
using Assets.Scripts.Flight.Combat;
using Assets.Scripts.Flight.Combat.Events;
using Assets.Scripts.Flight.WorldObjects.Combat.Targets;

namespace SP2MissileOptimization.Engagement
{
    // 自动交战的目标入口。
    //
    // 与 MapFlightData 的区别：地图只关心「本机雷达当前可见」的目标，会按 Visible / IsTracking /
    // TargetFilter 过滤；自动交战要看全部有效目标，因此直接读 TargetRegistry，不做可见性过滤。
    //
    // 事件顺序已在原版核实：
    //   RegisterTarget  : 加入列表 -> OnRegistered -> TargetRegistered
    //   UnregisterTarget: 移出列表 -> OnUnregistered -> TargetUnregistered
    //   Update 发现 IsDead: 移出列表 -> OnUnregistered -> TargetDied -> TargetUnregistered
    //
    // 单独注销也会发生，例如返回编辑器。此时要清理记录，不能把注销当成死亡。
    internal sealed class TargetLifecycle : IDisposable
    {
        private readonly TargetRegistry _registry;
        private readonly Predicate<Target> _canAdmit;

        internal event Action<Target> Registered;
        internal event Action<Target> Died;
        internal event Action<Target> Removed;

        internal TargetLifecycle(FlightSceneScript scene, Predicate<Target> canAdmit = null)
        {
            _canAdmit = canAdmit;
            _registry = scene != null ? scene.TargetRegistry : null;
            if (_registry == null)
            {
                return;
            }

            _registry.TargetRegistered += OnRegistered;
            _registry.TargetDied += OnDied;
            _registry.TargetUnregistered += OnRemoved;
        }

        internal bool IsUsable => _registry != null;

        internal bool Matches(FlightSceneScript scene) =>
            scene != null && ReferenceEquals(scene.TargetRegistry, _registry);

        // 炸弹只供手动选择，快照和事件都不交给自动交战。
        private static bool Include(Target target) => target != null && !(target is EnemyWeaponBombTarget);

        // Removal notifications must still reach the owner after a mode or team change.
        private bool CanAdmit(Target target) => Include(target) && (_canAdmit == null || _canAdmit(target));

        internal void ReadTargets(List<Target> buffer)
        {
            buffer.Clear();
            if (_registry == null)
            {
                return;
            }

            IReadOnlyList<Target> targets = _registry.Targets;
            for (int i = 0; i < targets.Count; i++)
            {
                Target target = targets[i];
                if (CanAdmit(target) && !target.IsDead)
                {
                    buffer.Add(target);
                }
            }
        }

        public void Dispose()
        {
            if (_registry == null)
            {
                return;
            }

            _registry.TargetRegistered -= OnRegistered;
            _registry.TargetDied -= OnDied;
            _registry.TargetUnregistered -= OnRemoved;
        }

        private void OnRegistered(object sender, TargetEventArgs e)
        {
            if (CanAdmit(e.Target)) Registered?.Invoke(e.Target);
        }

        private void OnDied(object sender, TargetEventArgs e)
        {
            if (Include(e.Target)) Died?.Invoke(e.Target);
        }

        private void OnRemoved(object sender, TargetEventArgs e)
        {
            if (Include(e.Target)) Removed?.Invoke(e.Target);
        }
    }
}
