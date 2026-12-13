using System;
using Assets.Scripts.Flight;
using Assets.Scripts.Flight.Combat;
using Assets.Scripts.Flight.Combat.Events;
using HarmonyLib;

namespace SP2MissileOptimization.Map
{
    // A map click repeats the stock SP2 command. The stock group owns the clock and selects the next round.
    internal sealed class ChartManualSalvo
    {
        private static readonly Action<TargetingSystem> NativeFire =
            AccessTools.MethodDelegate<Action<TargetingSystem>>(AccessTools.Method(typeof(TargetingSystem), "FireWeapon"));
        private static readonly AccessTools.FieldRef<WeaponSystem, float> GroupTime =
            AccessTools.FieldRefAccess<WeaponSystem, float>("_time");
        private static readonly AccessTools.FieldRef<MissileWeaponSystem, float> ReadyAt =
            AccessTools.FieldRefAccess<MissileWeaponSystem, float>("_fireTime");
        private readonly FlightSceneScript _scene;
        private Target _target;
        private MissileWeaponSystem _group;
        private int _remaining;
        private bool _emitted;

        internal ChartManualSalvo(FlightSceneScript scene) { _scene = scene; }

        internal void Request(Target target, MissileWeaponSystem group, int count)
        {
            var radar = _scene.LocalPlayer?.Aircraft?.TargetingSystem;
            if (count != 1 && count != 2 && count != 4 && count != 8 && count != 16) return;
            if (radar == null || target == null || target.IsDead || !target.Visible || group == null ||
                group != radar.SelectedWeaponSystem || !radar.Active || group.Ammo <= 0) return;
            TrackedTarget track = null;
            foreach (var candidate in radar.Targets)
                if (candidate.Target == target && candidate.IsTracking) { track = candidate; break; }
            if (track == null || !group.CanFire(track)) return;
            if (radar.CurrentTarget != target) radar.CurrentTarget = target;
            if (!radar.CanFire) return;
            int queued = _target == target && _group == group ? _remaining : 0;
            _target = target;
            _group = group;
            _remaining = Math.Min(queued + count, group.Ammo);
        }

        internal void Update()
        {
            if (_remaining == 0 || PauseManager.Paused) return;
            var radar = _scene.LocalPlayer?.Aircraft?.TargetingSystem;
            if (radar == null || !radar.Active || radar.CurrentTarget != _target || radar.SelectedWeaponSystem != _group ||
                _target.IsDead || !_target.Visible || _group.Ammo <= 0 || radar.CurrentTrackedTarget?.IsTracking != true || !radar.CanFire)
            {
                _remaining = 0;
                return;
            }
            if (GroupTime(_group) < ReadyAt(_group)) return;
            _emitted = false;
            radar.MissileFired += OnFired;
            try { NativeFire(radar); }
            finally { radar.MissileFired -= OnFired; }
            _remaining = _emitted ? _remaining - 1 : 0;
        }

        private void OnFired(object sender, MissileFiredEventArgs e) { _emitted = true; }
    }
}
