using System;
using System.Collections.Generic;
using Assets.Scripts.Craft;
using Assets.Scripts.Craft.Parts;
using Assets.Scripts.Craft.Parts.Modifiers.Weapons;
using Assets.Scripts.Craft.Parts.Modifiers.Weapons.Events;
using Assets.Scripts.Flight;
using Assets.Scripts.Flight.Combat;
using Assets.Scripts.Flight.WorldObjects.Combat.Targets;
using UnityEngine;

namespace SP2MissileOptimization
{
    internal sealed class WeaponRadarTargetLifecycle : MonoBehaviour
    {
        private float _nextCleanupTime;

        private void Update()
        {
            if (Time.unscaledTime < _nextCleanupTime)
            {
                return;
            }

            _nextCleanupTime = Time.unscaledTime + 0.25f;
            WeaponRadarTargetRegistry.CleanupDeadTargets();
        }

        private void OnDestroy()
        {
            WeaponRadarTargetRegistry.ClearAll();
        }
    }

    internal static class WeaponRadarTargetRegistry
    {
        private static readonly Dictionary<MissileScript, RadarMissileTarget> MissileTargets =
            new Dictionary<MissileScript, RadarMissileTarget>();

        private static readonly Dictionary<BombScript, RadarBombTarget> BombTargets =
            new Dictionary<BombScript, RadarBombTarget>();

        internal static void TryRegisterReleasedWeapon(object weapon, bool fromFireEvent = false)
        {
            MissileScript missile = weapon as MissileScript;
            if (missile != null)
            {
                MissileRelayHost.Instance?.Observe(missile);
                TryRegisterMissile(missile, fromFireEvent);
                return;
            }

            BombScript bomb = weapon as BombScript;
            if (bomb != null)
            {
                TryRegisterBomb(bomb);
            }
        }

        internal static void CleanupDeadTargets()
        {
            CleanupMissiles();
            CleanupBombs();
        }

        internal static void ClearAll()
        {
            List<MissileScript> missiles = new List<MissileScript>(MissileTargets.Keys);
            for (int i = 0; i < missiles.Count; i++)
            {
                UnregisterMissile(missiles[i]);
            }

            List<BombScript> bombs = new List<BombScript>(BombTargets.Keys);
            for (int i = 0; i < bombs.Count; i++)
            {
                UnregisterBomb(bombs[i]);
            }
        }

        private static void TryRegisterMissile(MissileScript missile, bool fromFireEvent)
        {
            if (MissileTargets.ContainsKey(missile) || !ShouldRegister(missile, fromFireEvent))
            {
                return;
            }

            RadarMissileTarget target = new RadarMissileTarget(missile);
            RegisterTarget(target);
            MissileTargets[missile] = target;
            missile.Exploded += OnMissileExploded;
        }

        private static void TryRegisterBomb(BombScript bomb)
        {
            if (!ShouldRegister(bomb))
            {
                return;
            }

            // Keep observing after registration. A detacher can also replace the
            // rigid body between the fire callback and the first free frame.
            MissileRelayHost.Instance?.Observe(bomb);
            if (BombTargets.TryGetValue(bomb, out var existing))
            {
                if (ReferenceEquals(existing.RigidBody, bomb.PartScript.Body.RigidBody)) return;
                UnregisterBomb(bomb);
            }
            if (FlightSceneScript.Instance?.TargetRegistry == null) return;
            RadarBombTarget target = new RadarBombTarget(bomb);
            RegisterTarget(target);
            BombTargets[bomb] = target;
            bomb.Exploded += OnBombExploded;
        }

        // SP2 的联机事件可能先于本地状态更新。只有逐帧补登记才需要读取这两个标记。
        private static bool ShouldRegister(MissileScript missile, bool fromFireEvent)
        {
            if (missile == null || missile.IsDestroyed || (!fromFireEvent && !missile.Fired && !missile.Launched))
            {
                return false;
            }

            return WeaponTargetValidity.HasUsableBody(missile.PartScript) && HasOwningAircraft(missile.PartScript);
        }

        private static bool ShouldRegister(BombScript bomb)
        {
            if (!WeaponTargetValidity.IsValidTarget(bomb))
            {
                return false;
            }

            return HasOwningAircraft(bomb.PartScript);
        }

        private static bool HasOwningAircraft(PartScript part)
        {
            AircraftScript aircraft = part != null ? part.Aircraft : null;
            return aircraft != null;
        }

        private static void RegisterTarget(Target target)
        {
            FlightSceneScript flightScene = FlightSceneScript.Instance;
            if (flightScene != null && flightScene.TargetRegistry != null)
            {
                flightScene.TargetRegistry.RegisterTarget(target);
            }
        }

        private static void UnregisterTarget(Target target)
        {
            FlightSceneScript flightScene = FlightSceneScript.Instance;
            if (flightScene != null && flightScene.TargetRegistry != null && target != null)
            {
                flightScene.TargetRegistry.UnregisterTarget(target);
            }
        }

        private static void CleanupMissiles()
        {
            if (MissileTargets.Count == 0)
            {
                return;
            }

            List<MissileScript> stale = null;
            foreach (KeyValuePair<MissileScript, RadarMissileTarget> pair in MissileTargets)
            {
                if (!WeaponTargetValidity.IsLiveMissile(pair.Value))
                {
                    if (stale == null)
                    {
                        stale = new List<MissileScript>();
                    }

                    stale.Add(pair.Key);
                }
            }

            if (stale == null)
            {
                return;
            }

            for (int i = 0; i < stale.Count; i++)
            {
                UnregisterMissile(stale[i]);
            }
        }

        private static void CleanupBombs()
        {
            if (BombTargets.Count == 0)
            {
                return;
            }

            List<BombScript> stale = null;
            foreach (KeyValuePair<BombScript, RadarBombTarget> pair in BombTargets)
            {
                if (ShouldRemove(pair.Key, pair.Value))
                {
                    if (stale == null)
                    {
                        stale = new List<BombScript>();
                    }

                    stale.Add(pair.Key);
                }
            }

            if (stale == null)
            {
                return;
            }

            for (int i = 0; i < stale.Count; i++)
            {
                UnregisterBomb(stale[i]);
            }
        }

        private static bool ShouldRemove(BombScript bomb, Target target)
        {
            return target == null || !WeaponTargetValidity.IsValidTarget(bomb) || target.IsDead;
        }

        private static void UnregisterMissile(MissileScript missile)
        {
            RadarMissileTarget target;
            if (!MissileTargets.TryGetValue(missile, out target))
            {
                return;
            }

            if (missile != null)
            {
                missile.Exploded -= OnMissileExploded;
            }

            UnregisterTarget(target);
            MissileTargets.Remove(missile);
        }

        private static void UnregisterBomb(BombScript bomb)
        {
            RadarBombTarget target;
            if (!BombTargets.TryGetValue(bomb, out target))
            {
                return;
            }

            if (bomb != null)
            {
                bomb.Exploded -= OnBombExploded;
            }

            UnregisterTarget(target);
            BombTargets.Remove(bomb);
        }

        private static void OnMissileExploded(object sender, MissileExplodedEventArgs e)
        {
            MissileScript missile = e != null ? e.Missile : sender as MissileScript;
            UnregisterMissile(missile);
        }

        private static void OnBombExploded(object sender, BombExplodedEventArgs e)
        {
            BombScript bomb = e != null ? e.Bomb : sender as BombScript;
            UnregisterBomb(bomb);
        }
    }

    internal sealed class RadarMissileTarget : EnemyWeaponMissileTarget, Map.ILaunchOwner
    {
        // A pilot may eject or change craft while the missile is still tracked.
        public FlightScenePlayer LaunchPlayer { get; }

        internal RadarMissileTarget(MissileScript missile)
            : base(missile)
        {
            var part = missile.PartScript.Part;
            Name = WeaponTargetLabel.Format("Missile", missile.CustomName, part?.Name, part?.PartType?.Name);
            TeamId = missile.PartScript.Aircraft.TeamId;
            LaunchPlayer = missile.PartScript.Aircraft.Player;
        }

        public override TargetType TargetType
        {
            get
            {
                return TargetType.AirAndGround;
            }
        }

        public override float GetSignature(SignatureType signatureType)
        {
            switch (signatureType)
            {
                case SignatureType.Infrared:
                    return 350f;
                case SignatureType.Radar:
                    return 60f;
                case SignatureType.Radiation:
                    return 0f;
                case SignatureType.Laser:
                    return 0f;
                default:
                    return 0f;
            }
        }
    }

    internal static class WeaponTargetLabel
    {
        internal static string Format(string kind, string weaponName, string partName, string defaultPartName)
        {
            string name = weaponName?.Trim();
            if (string.IsNullOrEmpty(name))
            {
                name = partName?.Trim();
                if (string.Equals(name, defaultPartName?.Trim(), StringComparison.OrdinalIgnoreCase))
                    name = null;
            }

            return string.IsNullOrEmpty(name) || string.Equals(name, kind, StringComparison.OrdinalIgnoreCase)
                ? kind
                : kind + " · " + name;
        }
    }

    internal sealed class RadarBombTarget : EnemyWeaponBombTarget
    {
        internal RadarBombTarget(BombScript bomb)
            : base(bomb)
        {
            var part = bomb.PartScript.Part;
            Name = WeaponTargetLabel.Format("Bomb", bomb.CustomName, part?.Name, part?.PartType?.Name);
            TeamId = bomb.PartScript.Aircraft.TeamId;
        }

        public override TargetType TargetType
        {
            get
            {
                return TargetType.AirAndGround;
            }
        }

        public override float GetSignature(SignatureType signatureType)
        {
            switch (signatureType)
            {
                case SignatureType.Infrared:
                    return 30f;
                case SignatureType.Radar:
                    return 40f;
                case SignatureType.Radiation:
                    return 0f;
                case SignatureType.Laser:
                    return 0f;
                default:
                    return 0f;
            }
        }
    }
}
