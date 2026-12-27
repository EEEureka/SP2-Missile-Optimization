using System;
using System.Collections.Generic;
using Assets.Scripts.Craft;
using Assets.Scripts.Craft.Parts;
using Assets.Scripts.Craft.Parts.Modifiers.Weapons;
using Assets.Scripts.Flight.Combat;
using Assets.Scripts.Flight.Combat.Events;
using Assets.Scripts.Flight.Combat.Teams;
using Assets.Scripts.Multiplayer;
using UnityEngine;

// Only value types and scalar math come from Unity. No scene or native object is created.
namespace UnityEngine
{
    internal class MonoBehaviour { }
    internal static class Time { internal static float deltaTime => 0f; }
    internal static class Physics { internal static Vector3 gravity => throw new InvalidOperationException(); }
}

namespace Assets.Scripts
{
    internal static class Utility
    {
        internal static Vector3 ConvertFloatingOriginToAbsolutePosition(Vector3 value) => value;
    }
    internal class GameWorld
    {
        internal static GameWorld Instance => null;
        internal float? FloatingOriginSeaLevel;
    }
}

namespace Assets.Scripts.Flight
{
    internal static class PauseManager { internal static bool Paused; }
    internal class FlightScenePlayer
    {
        internal AircraftScript Aircraft = new AircraftScript();
        internal ushort TeamId;
        internal bool IsUnloaded;
    }
    internal class FlightSceneScript
    {
        internal static FlightSceneScript Instance;
        internal TargetRegistry TargetRegistry = new TargetRegistry();
        internal readonly FlightSceneNetworkScript FlightSceneNetwork = new FlightSceneNetworkScript();
        internal readonly FlightScenePlayer LocalPlayer = new FlightScenePlayer();
        internal UI.FlightUIScript FlightUI = new UI.FlightUIScript();
        internal readonly TeamAggressionManager TeamAggressionManager = new TeamAggressionManager();
    }
}

namespace BepInEx.Configuration
{
    internal sealed class ConfigEntry<T> { internal T Value; }
    internal sealed class ConfigFile
    {
        private readonly Dictionary<string, object> _entries = new Dictionary<string, object>();
        internal ConfigEntry<T> Bind<T>(string section, string key, T fallback, string description)
        {
            if (!_entries.TryGetValue(key, out object item)) _entries[key] = item = new ConfigEntry<T> { Value = fallback };
            return (ConfigEntry<T>)item;
        }
    }
}

namespace Assets.Scripts.Flight.Combat.Events
{
    internal class TargetEventArgs : EventArgs { internal Target Target; }
}

namespace Assets.Scripts.Flight.Combat.Teams
{
    internal enum AggressionLevel { Neutral, Hostile, Friendly }
    internal class TeamAggressionManager
    {
        internal AggressionLevel GetAggressionLevel(ushort a, ushort b) => b == 2 ? AggressionLevel.Hostile : AggressionLevel.Neutral;
    }
}

namespace Assets.Scripts.Flight.Combat
{
    internal class TargetRegistry
    {
        private readonly List<Target> _items = new List<Target>();
        internal int Reads;
        internal List<Target> Targets { get { Reads++; return _items; } }
        internal event EventHandler<TargetEventArgs> TargetRegistered, TargetDied, TargetUnregistered;
        internal int Subscribers => TargetUnregistered?.GetInvocationList().Length ?? 0;
        internal void Add(Target target)
        {
            _items.Add(target);
            TargetRegistered?.Invoke(this, new TargetEventArgs { Target = target });
        }
        internal void Remove(Target target)
        {
            if (!_items.Remove(target)) throw new InvalidOperationException("Missing test entry");
            TargetUnregistered?.Invoke(this, new TargetEventArgs { Target = target });
        }
    }
    internal class Target
    {
        internal string Name => "fixture";
        internal bool Visible = true;
        internal bool IsDead;
        internal ushort TeamId;
        internal Vector3 Position, Velocity;
    }
    internal enum SignatureType { Radar, Infrared }
    internal class TrackedTarget { internal float Distance; }
    internal class TargetingSystem
    {
        internal enum TargetingSystemMode { Off, AirToAir, AirToGround, Chad, On = AirToAir }
        internal TargetingSystemMode Mode = TargetingSystemMode.On;
        internal bool Active = true;
        internal AircraftScript Aircraft;
        internal ushort TeamId;
        internal readonly List<WeaponSystem> WeaponSystems = new List<WeaponSystem>();
    }
    internal enum WeaponFunction { None, AirToAir, AirToSurface, MultiRole }
    internal class WeaponSystem { }
    internal class MissileWeaponSystem : WeaponSystem
    {
        internal readonly List<WeaponPart> Weapons = new List<WeaponPart>();
        internal string WeaponPartName = "fixture";
        internal WeaponFunction WeaponFunction = WeaponFunction.AirToAir;
    }
    internal class WeaponPart { internal object Weapon; }
}

namespace Assets.Scripts.Multiplayer
{
    internal class NetworkAircraftScript { internal int PlayerId; internal ushort NetworkSpawnId; }
    internal class FlightSceneNetworkScript { internal bool IsClientInitialized = true; internal float PhysicsTime; }
    internal class PlayerTarget : Target
    {
        internal Flight.FlightScenePlayer Player = new Flight.FlightScenePlayer();
        internal float GetBreakLockProbability(SignatureType value) => 0;
        internal float GetEvadeLockProbability(SignatureType value) => 0;
    }
}

namespace Assets.Scripts.Craft
{
    internal class CraftInfo { internal string Name = "055"; }
    internal class AircraftScript
    {
        internal Flight.FlightScenePlayer Player;
        internal AircraftScript() { TargetingSystem = new TargetingSystem { Aircraft = this }; }
        internal CraftInfo Aircraft = new CraftInfo();
        internal TargetingSystem TargetingSystem;
        internal NetworkAircraftScript NetworkAircraft;
        internal Vector3 Position, Velocity;
    }
}

namespace Assets.Scripts.Craft.Parts
{
    internal class PartScript { internal AircraftScript Aircraft; internal PartBody Body; }
    internal class PartBody { internal PartBody RigidBody; internal Vector3 position, velocity; }
}

namespace Assets.Scripts.Craft.Parts.Modifiers.Weapons
{
    internal class MissileScript
    {
        internal bool Detonated, IsDestroyed, Fired, Launched, OutOfFuel;
        internal float MaxRange, MinRange, FireDelay;
        internal PartScript PartScript;
        internal MissileData Modifier = new MissileData();
        internal WeaponFunction Function = WeaponFunction.AirToAir;
        internal object CurrentTarget;
        internal MissileScript Seeker;
        internal int GetInstanceID() => 0;
        internal bool GetSuitabilityForTarget(TrackedTarget value) => value != null;
    }
    internal class MissileData
    {
        internal string CustomName;
        internal float MaxSpeed, MaxRange, MaxHeadingAngleAdjustmentRate, MaxThrustVectoringRate, ProximityDetonationRangeMax;
    }
}

namespace Assets.Scripts.Flight.WorldObjects.Combat.Targets
{
    internal class EnemyWeaponMissileTarget : Target { internal MissileScript Missile; }
    internal class EnemyWeaponBombTarget : Target { }
}

namespace SP2MissileOptimization.Engagement
{
    internal static class AutoEngagement { internal static bool Active, Enabled; }
    internal static class WeaponTargetValidity { internal static bool IsLiveMissile(Target target) => false; }
    internal enum OodaState { Track, Allocate, Queued, InFlight, AwaitResult, Closed }
    internal class MotionEstimate { internal Vector3 Position, Velocity; internal ConfidenceTier Confidence; }
    internal class EngagementTarget
    {
        internal EngagementTarget(Target target, TargetIdentity identity) { Target = target; Identity = identity; }
        internal readonly Target Target;
        internal readonly TargetIdentity Identity;
        internal readonly MotionEstimate Motion = new MotionEstimate();
        internal readonly TrackedTarget Track = new TrackedTarget();
        internal ThreatResult Threat;
        internal bool IsAlive => !Target.IsDead;
        internal OodaState State;
        internal long Ticket;
        internal MissileScript Missile;
        internal int Observations, ThreatRank, FailedAttempts;
        internal float InterferenceUntil, HoldUntil, StateSince, ResultDeadline, ConfirmUntil, MinMissileSpeed, MinMissileTurnRate;
        internal const float SubmergedMargin = 0f;
        internal bool ObserveOnly;
        internal bool Interfered(float time) => false;
        internal void Observe(Vector3 a, Vector3 b, float c, float d) => Observations++;
        internal void Evaluate(float a, Vector3 b, Vector3 c, float d, float e, float f, bool g, bool h, bool i) { }
    }
    internal static class ThreatMath
    {
        internal static float ClosingSpeed(Vector3 a, Vector3 b, Vector3 c, Vector3 d) => 0f;
    }
    // An accidental transition into the game execution layer must fail the test.
    internal static class EngagementFireControl
    {
        internal static void MountedParts(MissileWeaponSystem group, List<WeaponPart> parts)
        {
            parts.Clear();
            parts.AddRange(group.Weapons);
        }
        internal static bool TryFire(MissileWeaponSystem group, MissileScript item, TrackedTarget entry) => throw new InvalidOperationException();
    }
    internal static class AutoEngagementMissiles
    {
        internal static void MarkAutoFired(MissileScript item) => throw new InvalidOperationException();
    }
    internal class InterceptorWatch
    {
        internal float FiredAt, RecedeSince, EnergySince, TurnSince, MissileEnergyRate, TargetEnergyRate;
        internal bool HasTrend;
        internal void Reset(float now) => throw new InvalidOperationException();
        internal void Observe(float a, float b, float c, float d) => throw new InvalidOperationException();
    }
}
