using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using Assets.Scripts.Craft;
using Assets.Scripts.Craft.Parts;
using Assets.Scripts.Flight;
using UnityEngine;

namespace UnityEngine
{
    public class MonoBehaviour { }
    public static class Time { public static float unscaledTime; public static int frameCount; }
    public static class Mathf
    {
        public static float Sqrt(float value) => (float)Math.Sqrt(value);
        public static float Max(float a, float b) => Math.Max(a, b);
        public static bool Approximately(float a, float b) => Math.Abs(a - b) < 0.00001f;
    }
    public struct Vector3
    {
        public float x, y, z;
        public Vector3(float x, float y, float z) { this.x = x; this.y = y; this.z = z; }
        public static Vector3 up => new Vector3(0f, 1f, 0f);
        public float magnitude => Mathf.Sqrt(x * x + y * y + z * z);
        public float sqrMagnitude => x * x + y * y + z * z;
        public Vector3 normalized => magnitude == 0f ? default : this / magnitude;
        public static Vector3 operator *(Vector3 v, float a) => a * v;
        public static Vector3 operator +(Vector3 a, Vector3 b) => new Vector3(a.x + b.x, a.y + b.y, a.z + b.z);
        public Vector3 ToVector3() => this;
        public static Vector3 operator -(Vector3 v) => new Vector3(-v.x, -v.y, -v.z);
        public static Vector3 operator -(Vector3 a, Vector3 b) => new Vector3(a.x - b.x, a.y - b.y, a.z - b.z);
        public static Vector3 operator *(float a, Vector3 b) => new Vector3(a * b.x, a * b.y, a * b.z);
        public static Vector3 operator /(Vector3 b, float a) => new Vector3(b.x / a, b.y / a, b.z / a);
    }
    public class Transform
    {
        public Vector3 position;
        public bool Reversed;
        public Vector3 TransformDirection(Vector3 direction) =>
            Reversed ? new Vector3(-direction.x, direction.y, -direction.z) : direction;
        public Vector3 InverseTransformDirection(Vector3 direction) => TransformDirection(direction);
    }
    public class GameObject { public bool activeInHierarchy = true; }
    public enum ParticleSystemSimulationSpace { Local, World }
    public class ParticleSystem
    {
        public struct Particle { public Vector3 position; }
        public struct MainModule { public ParticleSystemSimulationSpace simulationSpace; }
        public MainModule main;
        public Particle First;
        public int Writes;
        public int particleCount => 1;
        public int GetParticles(Particle[] particles) { particles[0] = First; return 1; }
        public void SetParticles(Particle[] particles, int count) { First = particles[0]; Writes++; }
    }
    public class Collider
    {
        public PartScript Part;
        public T GetComponentInParent<T>() where T : class => Part as T;
    }
    public enum ForceMode { Impulse }
    public class Rigidbody
    {
        public Vector3 position;
        public Vector3 LastImpulse;
        public int Impulses;
        public void AddForceAtPosition(Vector3 force, Vector3 position, ForceMode mode)
        {
            LastImpulse = force;
            Impulses++;
        }
    }
}

namespace FishNet.Connection
{
    public class NetworkConnection { public int ClientId; public bool IsValid = true; }
}

namespace Assets.Scripts
{
    public static class Utility
    {
        public static Vector3 ConvertFloatingOriginToAbsolutePosition(Vector3 position) => position;
    }
}

namespace Assets.Scripts.Craft
{
    public class AircraftScript
    {
        public object AIScript;
        public Multiplayer.NetworkAircraftScript NetworkAircraft;
        public bool RemoteAircraft;
        public int TotalHits;
    }
    public class BodyScript
    {
        public int Id;
        public Rigidbody RigidBody = new Rigidbody();
        [MethodImpl(MethodImplOptions.NoInlining)]
        public void HandleExplosiveBlast(List<PartScript> parts, float blastForce, float blastRadius,
            float criticalBlastRadius, Vector3 blastOrigin, AircraftScript owner) { }
    }
}

namespace Assets.Scripts.Craft.Parts
{
    using Modifiers.Weapons;
    public enum PartDamageLevel { None, Light, Moderate, Heavy, Critical }
    public class PartData { public int Id; }
    public class PartScript
    {
        private static readonly float[] _partDamageLevelThresholds = { 0.01f, 0.3f, 0.6f, 0.9f };
        public float PartDamage { get; protected set; }
        public PartDamageLevel PartDamageLevel { get; private set; }
        public float MaxHealth = 1000f;
        public bool ConnectedToMainCockpit;
        public AircraftScript Aircraft = new AircraftScript();
        public BodyScript Body = new BodyScript();
        public GameObject gameObject = new GameObject();
        public Transform transform = new Transform();
        public PartData Part = new PartData();
        public object Weapon;
        public T GetModifier<T>() where T : class => Weapon as T;
        public void OnDamageLevelIncreased(PartDamageLevel level, float damage, Vector3 position, Vector3 direction) =>
            PartDamageLevel = level;
        public void OnDamaged(int? attacker, float force, Vector3 position, Vector3 direction)
        {
            Aircraft.TotalHits++;
            GetModifier<MissileScript>()?.OnDamaged(force, position, direction);
        }
    }
}

namespace Assets.Scripts.Craft.Parts.Modifiers.Weapons
{
    using Assets.Scripts.Flight.Combat;
    public class MissileData
    {
        public float DetonationExplosiveForce = 30f;
    }
    public class ExplosiveWeaponScriptBase<T>
    {
        public bool Detonated;
        public MissileData Modifier = new MissileData();
        public void Detonate(Vector3 direction, ITarget target = null) => Detonated = true;
        public void OnExplosiveForceApplied(float force, Vector3 direction) { }
    }
    public class MissileScript : ExplosiveWeaponScriptBase<MissileData>, IWeapon
    {
        public int GetInstanceID() => PartScript.Part.Id;
        public bool IsDestroyed => Detonated;
        public TrackedTarget CurrentTarget;
        public MissileScript() { Modifier = new MissileData(); PartScript.Weapon = this; }
        public PartScript PartScript = new PartScript();
        public bool Fired = true;
        public bool Launched => !PartScript.ConnectedToMainCockpit;
        public int Hits;
        public void OnDamaged(float force, Vector3 position, Vector3 direction)
        {
            Hits++;
            if (Fired && force > 10f) Detonate(Vector3.up);
        }
        [MethodImpl(MethodImplOptions.NoInlining)]
        public void OnExplode(ITarget target, CreateExplosionInfo explosion) => FlightSceneScript.Instance.FlightSceneNetwork.CreateExplosion(explosion);
    }
    public class BombScript : IWeapon
    {
        public bool Fired = true;
        public bool IsDestroyed => Detonated;
        public PartScript PartScript = new PartScript();
        public BombScript() { PartScript.Weapon = this; }
        public bool Detonated;
        public bool Launched => !PartScript.ConnectedToMainCockpit;
        public int Hits;
        public Vector3 HitPoint;
        public void OnDamaged(float force, Vector3 position, Vector3 direction)
        {
            HitPoint = position;
            Hits++;
            if (Launched && force > 10f) Detonated = true;
        }
    }
}

namespace Assets.Scripts.Flight
{
    using Multiplayer;
    public class CreateExplosionInfo
    {
        public Vector3? BlastDirection;
        public int ImpactType;
        public static bool IsValidScale(float value) => value > 0 && !float.IsInfinity(value);
        public string ExplosionPrefabName = "MissileExplosion";
        public int? AttackerPlayerId;
        public Vector3 GlobalPosition;
        public float ExplosionScale = 1f;
        public bool IsValid() => ExplosionScale > 0f;
    }
    public class FlightScenePlayer
    {
        public AircraftScript Aircraft;
        public NetworkPlayerScript NetworkPlayer;
        public bool IsLocal, IsPrimaryLocal, IsUnloaded;
    }
    public class FlightSceneScript
    {
        public FlightScenePlayer LocalPlayer;
        public static FlightSceneScript Instance;
        public static bool IsPeacefulMode;
        public FlightSceneNetworkScript FlightSceneNetwork;
        public readonly List<FlightScenePlayer> AllPlayers = new List<FlightScenePlayer>();
        public readonly List<FlightScenePlayer> LocalPlayers = new List<FlightScenePlayer>();
    }
}

namespace Assets.Scripts.Flight.Combat
{
    public interface ITarget { }
    public interface IWeapon { }
    public class TrackedTarget { public ITarget Target; }
}

namespace Assets.Scripts.Flight.WorldObjects.Combat.Targets
{
    using Assets.Scripts.Craft.Parts.Modifiers.Weapons;
    public class EnemyWeaponMissileTarget : Flight.Combat.ITarget
    {
        public MissileScript Missile;
        public Vector3 Position => Missile.PartScript.Body.RigidBody.position;
    }
    public class EnemyWeaponBombTarget : Flight.Combat.ITarget
    {
        public BombScript Bomb;
    }
}

namespace Assets.Scripts.Multiplayer
{
    using FishNet.Connection;
    public enum FlightSceneClientRpcType : byte { Stock }
    public class NetworkPlayerScript
    {
        public NetworkConnection Owner;
        public int PlayerId;
        public bool IsNPC;
    }
    public class NetworkAircraftScript
    {
        public int PlayerId;
        public ushort NetworkSpawnId;
    }
    public class FlightSceneNetworkScript
    {
        public bool IsClientInitialized = true;
        public float PhysicsTime;
        public Action<CreateExplosionInfo> SendNative, ApplyNative;
        public Action<NetworkConnection, byte[]> Relay;
        private Action<ArraySegment<byte>> _receiver;
        public void SubscribeToClientRpc(FlightSceneClientRpcType type, Action<ArraySegment<byte>> receiver, bool allowMultipleSubscribers) => _receiver += receiver;
        public void UnsubscribeFromClientRpc(FlightSceneClientRpcType type, Action<ArraySegment<byte>> receiver) => _receiver -= receiver;
        public void Receive(byte[] bytes) => _receiver?.Invoke(new ArraySegment<byte>(bytes));
        public void SendTargetRpc(FlightSceneClientRpcType type, ArraySegment<byte> data, NetworkConnection target) => Relay(target, data.Array);
        [MethodImpl(MethodImplOptions.NoInlining)]
        public void CreateExplosion(CreateExplosionInfo creationExplosionInfo) => SendNative(creationExplosionInfo);
        [MethodImpl(MethodImplOptions.NoInlining)]
        public void CreateExplosionLocal(CreateExplosionInfo info) => ApplyNative(info);
    }
}

namespace Assets.Scripts.Flight.Explosions
{
    public class MissileExplosionScript
    {
        public ExplosiveForceScript ExplosiveForce;
        public bool isActiveAndEnabled = true;
        public Transform transform = new Transform();
        public ParticleSystem Local = new ParticleSystem(), World = new ParticleSystem();
        public MissileExplosionScript(ExplosiveForceScript source)
        {
            ExplosiveForce = source;
            source.Effect = this;
            transform.position = source.Origin;
            World.main.simulationSpace = ParticleSystemSimulationSpace.World;
            World.First.position = source.Origin + Vector3.up;
        }
        public void GetComponentsInChildren(bool inactive, List<ParticleSystem> systems)
        {
            systems.Clear();
            systems.Add(Local);
            systems.Add(World);
        }
    }
    public class ExplosiveForceScript
    {
        public MissileExplosionScript Effect;
        public T GetComponentInParent<T>() where T : class => Effect as T;
        public float BlastForce = 60f, BlastRadius = 20f, CriticalBlastRadius = 4f;
        public List<PartScript> Parts;
        public Vector3 Origin;
        public void Simulate(int? attacker)
        {
#if RELEASE_CALLBACK
            Detonate(null, null, null);
#else
            Detonate(null, null, null, attacker);
#endif
        }
        [MethodImpl(MethodImplOptions.NoInlining)]
#if RELEASE_CALLBACK
        public void Detonate(AircraftScript owner, Rigidbody body, Vector3? impact)
#else
        public void Detonate(AircraftScript owner, Rigidbody body, Vector3? impact, int? attacker)
#endif
        {
            foreach (var part in Parts)
            {
                if (!part.gameObject.activeInHierarchy || (part.transform.position - Origin).magnitude >= BlastRadius) continue;
                part.Body.HandleExplosiveBlast(new List<PartScript> { part }, BlastForce, BlastRadius, CriticalBlastRadius, Origin, owner);
            }
        }
    }
}

namespace Assets.Scripts.Flight.Combat.Bullets
{
    public struct Bullet { public IntPtr BulletPool; public uint RemoteId; }
    public class BulletData { public bool RemoteBullet; public AircraftScript Owner; public float Damage; }
    public class BulletPool { public BulletData BulletData; }
    public class BulletPoolManager
    {
        public bool ValidContact = true;
        [MethodImpl(MethodImplOptions.NoInlining)]
        public bool OnBulletHit(in Bullet bullet, Collider collider, Vector3 hitPosition, Vector3 hitNormal) => ValidContact;
    }
}
