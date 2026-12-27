using System;
using System.Collections.Generic;
using System.Reflection;
using Assets.Scripts.Craft.Parts.Modifiers.Weapons;
using Assets.Scripts.Craft.Parts.Modifiers.Weapons.Events;
using Assets.Scripts.Flight.Combat;
using Assets.Scripts.Flight.Combat.Events;

namespace HarmonyLib
{
    internal class HarmonyPatch : Attribute { }
    internal static class AccessTools
    {
        internal static MethodInfo Method(Type type, string name) => type.GetMethod(name);
    }
}

namespace UnityEngine
{
    internal class MonoBehaviour { }
    internal static class Time { internal static float unscaledTime; }
    internal class GameObject { internal bool activeInHierarchy = true; }
}

namespace Assets.Scripts.Craft
{
    internal class AircraftScript
    {
        internal bool RemoteAircraft;
        internal ushort TeamId = 2;
        internal Flight.FlightScenePlayer Player;
    }
}

namespace Assets.Scripts.Flight { internal class FlightScenePlayer { } }

namespace SP2MissileOptimization.Map
{
    internal interface ILaunchOwner { Assets.Scripts.Flight.FlightScenePlayer LaunchPlayer { get; } }
}

namespace Assets.Scripts.Craft.Parts
{
    internal class PartBody { internal object RigidBody = new object(); }
    internal class PartData { internal string Name; internal PartData PartType; }
    internal class PartScript
    {
        internal PartBody Body = new PartBody();
        internal UnityEngine.GameObject gameObject = new UnityEngine.GameObject();
        internal AircraftScript Aircraft = new AircraftScript();
        internal PartData Part;
    }
}

namespace Assets.Scripts.Craft.Parts.Modifiers.Weapons
{
    internal class MissileData { }
    internal class BombData { }
    internal class ExplosiveWeaponScriptBase<T>
    {
        internal bool Fired, Launched, IsDestroyed, Detonated;
        internal string CustomName;
        internal PartScript PartScript = new PartScript();
    }

    internal class MissileScript : ExplosiveWeaponScriptBase<MissileData>
    {
        internal event EventHandler<MissileExplodedEventArgs> Exploded;
        internal void NotifyEnd() => Exploded?.Invoke(this, new MissileExplodedEventArgs { Missile = this });
    }
    internal class BombScript : ExplosiveWeaponScriptBase<BombData>
    {
        internal event EventHandler<BombExplodedEventArgs> Exploded;
    }
}

namespace Assets.Scripts.Craft.Parts.Modifiers.Weapons.Events
{
    internal class MissileExplodedEventArgs : EventArgs { internal MissileScript Missile; }
    internal class BombExplodedEventArgs : EventArgs { internal BombScript Bomb; }
}

namespace Assets.Scripts.Flight
{
    internal class FlightSceneScript
    {
        internal static readonly FlightSceneScript Instance = new FlightSceneScript();
        internal readonly TargetRegistry TargetRegistry = new TargetRegistry();
    }
}

namespace Assets.Scripts.Flight.Combat.Events
{
    internal class TargetEventArgs : EventArgs { internal Target Target; }
}

namespace Assets.Scripts.Flight.Combat
{
    internal enum TargetType { AirAndGround }
    internal enum SignatureType { Infrared, Radar, Radiation, Laser }
    internal abstract class Target
    {
        internal string Name;
        internal ushort TeamId;
        internal bool IsDead;
        public abstract TargetType TargetType { get; }
        public abstract float GetSignature(SignatureType type);
    }

    internal class TargetRegistry
    {
        internal readonly List<Target> Targets = new List<Target>();
        internal event EventHandler<TargetEventArgs> TargetRegistered, TargetDied, TargetUnregistered;
        internal void RegisterTarget(Target target)
        {
            Targets.Add(target);
            TargetRegistered?.Invoke(this, new TargetEventArgs { Target = target });
        }
        internal void UnregisterTarget(Target target)
        {
            if (!Targets.Remove(target)) throw new InvalidOperationException("Duplicate removal");
            TargetUnregistered?.Invoke(this, new TargetEventArgs { Target = target });
        }
    }
}

namespace Assets.Scripts.Flight.WorldObjects.Combat.Targets
{
    internal abstract class EnemyWeaponMissileTarget : Target
    {
        internal MissileScript Missile { get; }
        protected EnemyWeaponMissileTarget(MissileScript missile) { Missile = missile; }
    }
    internal abstract class EnemyWeaponBombTarget : Target
    {
        internal readonly object RigidBody;
        protected EnemyWeaponBombTarget(BombScript bomb) { RigidBody = bomb.PartScript.Body.RigidBody; }
    }
}

namespace SP2MissileOptimization
{
    internal class MissileRelayHost
    {
        internal static MissileRelayHost Instance;
        internal void Observe(MissileScript missile) { }
        internal int BombSamples;
        internal void Observe(BombScript bomb) { BombSamples++; }
    }
}
