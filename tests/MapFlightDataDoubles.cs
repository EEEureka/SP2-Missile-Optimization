using System;
using System.Collections.Generic;
using Assets.Scripts.Craft.Parts.Modifiers.Weapons;
using Assets.Scripts.Flight.Combat;
using Assets.Scripts.Flight.Combat.Events;
using Assets.Scripts.Flight.Combat.Teams;
using Assets.Scripts.Flight.Events;
using UnityEngine;

namespace Assets.Scripts
{
    internal static class Utility
    {
        internal static Vector3 Offset;
        internal static Vector3 ConvertFloatingOriginToAbsolutePosition(Vector3 local) => local + Offset;
    }
}

namespace Assets.Scripts.Craft.Parts.Modifiers.Weapons
{
    internal class MissileScript
    {
        internal bool IsArmed = true;
        internal bool Fired;
        internal Part PartScript;
        internal TrackedTarget CurrentTarget;
        internal int CurrentAmmo = 1;
        internal float FireDelay;
    }
}

namespace Assets.Scripts.Multiplayer { internal class PlayerTarget : Target { internal Flight.FlightScenePlayer Player; } }
namespace Assets.Scripts.Flight.WorldObjects.Combat.Targets
{
    internal class EnemyWeaponMissileTarget : Target, SP2MissileOptimization.Map.ILaunchOwner
    {
        internal MissileScript Missile;
        public FlightScenePlayer LaunchPlayer { get; set; }
    }
    internal class EnemyWeaponBombTarget : Target { }
}
namespace Assets.Scripts.Flight.Combat.Teams
{
    internal enum AggressionLevel { Friendly, Neutral, Hostile }
    internal class TeamAggressionManager
    {
        internal AggressionLevel GetAggressionLevel(ushort a, ushort b) =>
            a == b ? AggressionLevel.Friendly : AggressionLevel.Neutral;
    }
}
namespace Assets.Scripts.Flight.Combat.Events
{
    internal class TargetEventArgs : EventArgs { internal Target Target; }
    internal class MissileFiredEventArgs : EventArgs { internal MissileScript Missile; }
}
namespace Assets.Scripts.Flight.Events
{
    internal class FlightScenePlayerAircraftEventArgs : EventArgs
    {
        internal FlightScenePlayer Player;
        internal Aircraft Aircraft;
    }
    internal class FlightScenePlayerAircraftLoadCompletedEventArgs : FlightScenePlayerAircraftEventArgs { }
}
namespace Assets.Scripts.Flight
{
    internal class FlightScenePlayer
    {
        internal bool IsPrimaryLocal, IsUnloaded;
        internal ushort TeamId;
        internal Aircraft Aircraft;
    }
    internal class FlightSceneScript
    {
        internal FlightScenePlayer LocalPlayer = new FlightScenePlayer { IsPrimaryLocal = true };
        internal TeamAggressionManager TeamAggressionManager = new TeamAggressionManager();
        internal TargetRegistry TargetRegistry = new TargetRegistry();
        internal event EventHandler<FlightScenePlayerAircraftLoadCompletedEventArgs> PlayerAircraftLoadCompleted;
        internal event EventHandler<FlightScenePlayerAircraftEventArgs> PlayerAircraftUnloaded;

        internal void Load(Aircraft aircraft)
        {
            LocalPlayer.Aircraft = aircraft;
            PlayerAircraftLoadCompleted?.Invoke(this, new FlightScenePlayerAircraftLoadCompletedEventArgs
                { Aircraft = aircraft, Player = LocalPlayer });
        }

        internal void Unload(Aircraft aircraft)
        {
            if (aircraft == LocalPlayer.Aircraft) LocalPlayer.Aircraft = null;
            PlayerAircraftUnloaded?.Invoke(this, new FlightScenePlayerAircraftEventArgs
                { Aircraft = aircraft, Player = LocalPlayer });
        }
    }
}
namespace Assets.Scripts.Flight.Combat
{
    internal enum WeaponFunction { None = 0, AirToAir = 1, AirToSurface = 2, MultiRole = 3 }
    internal enum TargetType { None = 0, Air = 1, Ground = 2 }
    internal class Target
    {
        internal ushort TeamId;
        internal bool Visible = true, IsDead;
        internal TargetType TargetType = TargetType.Air;
        internal string Name;
        internal Vector3 Position;
    }
    internal class TrackedTarget { internal bool IsTracking = true; internal Target Target; internal AggressionLevel AggressionLevel; }
    internal class Part { internal bool ConnectedToMainCockpit = true; internal Aircraft Aircraft; }
    internal class WeaponPart { internal Part Part = new Part(); internal object Weapon; }
    internal class WeaponSystem { }
    internal class MissileWeaponSystem : WeaponSystem
    {
        internal WeaponFunction WeaponFunction;
        internal readonly List<WeaponPart> Weapons = new List<WeaponPart>();
    }
    internal class TargetRegistry
    {
        internal event EventHandler<TargetEventArgs> TargetUnregistered;
        internal void Unregister(Target target) => TargetUnregistered?.Invoke(this, new TargetEventArgs { Target = target });
    }
    internal class Aircraft
    {
        internal FlightScenePlayer Player;
        internal readonly TargetingSystem TargetingSystem;
        internal Vector3 Position;
        internal Aircraft() { TargetingSystem = new TargetingSystem { Aircraft = this }; }
    }
    internal class TargetingSystem
    {
        internal ushort TeamId;
        internal Aircraft Aircraft;
        internal bool Active = true;
        internal TargetType TargetFilter = TargetType.Air;
        internal readonly List<TrackedTarget> Targets = new List<TrackedTarget>();
        internal readonly List<WeaponSystem> WeaponSystemsReadOnly = new List<WeaponSystem>();
        internal event EventHandler<MissileFiredEventArgs> MissileFired;
        internal void ReportFired(MissileScript missile) => MissileFired?.Invoke(this, new MissileFiredEventArgs { Missile = missile });
    }
}
