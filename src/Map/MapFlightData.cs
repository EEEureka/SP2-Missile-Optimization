using System;
using System.Collections.Generic;
using Assets.Scripts;
using Assets.Scripts.Craft.Parts.Modifiers.Weapons;
using Assets.Scripts.Flight;
using Assets.Scripts.Flight.Combat;
using Assets.Scripts.Flight.Combat.Events;
using Assets.Scripts.Flight.Combat.Teams;
using Assets.Scripts.Flight.Events;
using Assets.Scripts.Flight.WorldObjects.Combat.Targets;
using Assets.Scripts.Multiplayer;
using UnityEngine;

namespace SP2MissileOptimization.Map
{
    internal readonly struct MapContact
    {
        // Use the registered object, even when multiple releases share a name.
        internal readonly Target Instance;
        internal readonly string Label;
        internal readonly AggressionLevel Reputation;
        internal readonly Vector3 WorldPosition;
        internal readonly float Distance;

        internal MapContact(TrackedTarget track, Vector3 position, Vector3 originOffset, Vector3 ownPosition,
            AggressionLevel? reputation = null)
        {
            Instance = track.Target;
            Label = Instance.Name;
            Reputation = reputation ?? track.AggressionLevel;
            WorldPosition = position + originOffset;
            Distance = (position - ownPosition).magnitude;
        }

        internal bool IsMissile => Instance is EnemyWeaponMissileTarget;
        internal bool IsBomb => Instance is EnemyWeaponBombTarget;
        internal string Kind(bool chinese) => IsBomb ? (chinese ? "炸弹" : "Bomb") :
            IsMissile ? (chinese ? "导弹" : "Missile") : (chinese ? "玩家" : "Player");
    }

    internal readonly struct MapMissileGroup
    {
        internal readonly MissileWeaponSystem Group;
        internal readonly int FirstMissile;
        internal readonly int MountedCount;

        internal MapMissileGroup(MissileWeaponSystem group, int firstMissile, int mountedCount)
        {
            Group = group;
            FirstMissile = firstMissile;
            MountedCount = mountedCount;
        }
    }

    internal readonly struct MapMountedMissile
    {
        internal readonly MissileScript Instance;
        internal readonly float FireDelay;
        internal readonly bool IsArmed;

        internal MapMountedMissile(MissileScript missile)
        {
            Instance = missile;
            FireDelay = missile.FireDelay;
            IsArmed = missile.IsArmed;
        }
    }

    // A map opens this reader for one flight scene. It only samples when its caller asks.
    internal sealed class MapFlightData : IDisposable
    {
        private readonly FlightSceneScript _scene;
        private TargetingSystem _radar;

        internal event Action<Target> TargetUnregistered;
        internal event Action<MissileFiredEventArgs> MissileFired;

        internal MapFlightData(FlightSceneScript scene)
        {
            _scene = scene;
            scene.PlayerAircraftLoadCompleted += OnAircraftLoaded;
            scene.PlayerAircraftUnloaded += OnAircraftUnloaded;
            scene.TargetRegistry.TargetUnregistered += OnTargetUnregistered;
            SetRadar(scene.LocalPlayer?.Aircraft?.TargetingSystem);
        }

        internal void ReadContacts(List<MapContact> contacts)
        {
            contacts.Clear();
            if (_radar == null || !_radar.Active || _radar.TargetFilter == TargetType.None)
                return;

            Vector3 ownPosition = _radar.Aircraft.Position;
            Vector3 originOffset = Utility.ConvertFloatingOriginToAbsolutePosition(Vector3.zero);
            foreach (TrackedTarget track in _radar.Targets)
            {
                Target target = track.Target;
                if (track.IsTracking && target.Visible && (_radar.TargetFilter & target.TargetType) != 0 &&
                    IsMapTarget(target) && !target.IsDead)
                    contacts.Add(new MapContact(track, target.Position, originOffset, ownPosition,
                        ChartStanding.Read(_scene, _radar.TeamId, target, track.AggressionLevel)));
            }
        }

        internal static Target LocalLink(MissileScript missile, TargetingSystem local)
        {
            // Friendly contacts include other players and AI. Only this vehicle owns green links.
            if (local == null || local.Aircraft == null || missile == null || !missile.Fired) return null;
            var part = missile.PartScript;
            if (part == null || part.Aircraft != local.Aircraft) return null;
            return missile.CurrentTarget?.Target;
        }

        internal void ReadInventory(List<MapMissileGroup> groups, List<MapMountedMissile> missiles)
        {
            groups.Clear();
            missiles.Clear();
            if (_radar == null) return;

            // The native mode-filtered list omits the other missile role.
            var allGroups = _radar.WeaponSystemsReadOnly;
            for (int i = 0; i < allGroups.Count; i++)
            {
                var group = allGroups[i] as MissileWeaponSystem;
                if (group == null || (group.WeaponFunction & WeaponFunction.MultiRole) == 0) continue;

                int first = missiles.Count;
                bool active = false;
                foreach (WeaponPart part in group.Weapons)
                {
                    var missile = part.Weapon as MissileScript;
                    if (missile == null || part.Part == null || !part.Part.ConnectedToMainCockpit ||
                        missile.Fired || missile.CurrentAmmo <= 0) continue;

                    var mounted = new MapMountedMissile(missile);
                    missiles.Add(mounted);
                    active |= mounted.IsArmed;
                }

                int count = missiles.Count - first;
                if (active) groups.Add(new MapMissileGroup(group, first, count));
                else missiles.RemoveRange(first, count);
            }
        }

        public void Dispose()
        {
            SetRadar(null);
            _scene.PlayerAircraftLoadCompleted -= OnAircraftLoaded;
            _scene.PlayerAircraftUnloaded -= OnAircraftUnloaded;
            _scene.TargetRegistry.TargetUnregistered -= OnTargetUnregistered;
        }

        private static bool IsMapTarget(Target target) =>
            target is PlayerTarget || target is EnemyWeaponMissileTarget || target is EnemyWeaponBombTarget;

        private void OnAircraftLoaded(object sender, FlightScenePlayerAircraftLoadCompletedEventArgs e)
        {
            if (e.Player.IsPrimaryLocal) SetRadar(e.Aircraft.TargetingSystem);
        }

        private void OnAircraftUnloaded(object sender, FlightScenePlayerAircraftEventArgs e)
        {
            if (e.Player.IsPrimaryLocal && ReferenceEquals(_radar?.Aircraft, e.Aircraft)) SetRadar(null);
        }

        private void SetRadar(TargetingSystem radar)
        {
            if (ReferenceEquals(radar, _radar)) return;
            if (_radar != null) _radar.MissileFired -= OnMissileFired;
            _radar = radar;
            if (_radar != null) _radar.MissileFired += OnMissileFired;
        }

        private void OnMissileFired(object sender, MissileFiredEventArgs e) => MissileFired?.Invoke(e);

        private void OnTargetUnregistered(object sender, TargetEventArgs e)
        {
            if (IsMapTarget(e.Target)) TargetUnregistered?.Invoke(e.Target);
        }
    }
}
