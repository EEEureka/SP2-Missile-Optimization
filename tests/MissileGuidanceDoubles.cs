// Minimal managed doubles. Tests compile the ACTUAL read-only native legacy
// physics source alongside the production PN patch; no copied legacy algorithm.
using System;
using UnityEngine;
using NVector = System.Numerics.Vector3;
using NQuaternion = System.Numerics.Quaternion;

namespace System { public static class MathF { public const float PI = (float)Math.PI; } }

namespace UnityEngine
{
    // Fault injection approximating the small-angle losses observed in the
    // installed engine's startup probes and recorded flights. Not a claim to
    // reproduce all native Unity internals or their exact thresholds.
    internal static class ObservedUnityMath { internal static bool DropSmallTurns; }
    public struct Vector3
    {
        public float x, y, z;
        public Vector3(float x, float y, float z) { this.x = x; this.y = y; this.z = z; }
        internal NVector Native => new NVector(x, y, z);
        internal static Vector3 From(NVector v) => new Vector3(v.X, v.Y, v.Z);
        public static Vector3 zero => new Vector3();
        public static Vector3 up => new Vector3(0, 1, 0);
        public static Vector3 right => new Vector3(1, 0, 0);
        public static Vector3 forward => new Vector3(0, 0, 1);
        public float sqrMagnitude => x * x + y * y + z * z;
        public float magnitude => (float)Math.Sqrt(sqrMagnitude);
        public Vector3 normalized => magnitude > 0.0000001f ? this / magnitude : zero;
        public static float Dot(Vector3 a, Vector3 b) => NVector.Dot(a.Native, b.Native);
        public static Vector3 Cross(Vector3 a, Vector3 b) => From(NVector.Cross(a.Native, b.Native));
        public static Vector3 operator +(Vector3 a, Vector3 b) => From(a.Native + b.Native);
        public static Vector3 operator -(Vector3 a, Vector3 b) => From(a.Native - b.Native);
        public static Vector3 operator -(Vector3 a) => From(-a.Native);
        public static Vector3 operator *(Vector3 a, float s) => From(a.Native * s);
        public static Vector3 operator *(float s, Vector3 a) => a * s;
        public static Vector3 operator /(Vector3 a, float s) => From(a.Native / s);
        public static Vector3 RotateTowards(Vector3 current, Vector3 target, float maxRadiansDelta, float maxMagnitudeDelta)
        {
            float speed = current.magnitude, targetSpeed = target.magnitude;
            float newSpeed = speed + Math.Sign(targetSpeed - speed) * Math.Min(Math.Abs(targetSpeed - speed), maxMagnitudeDelta);
            if (speed < 0.000001f) return target.normalized * newSpeed;
            if (targetSpeed < 0.000001f) return current.normalized * newSpeed;
            Vector3 a = current / speed, b = target / targetSpeed;
            if (ObservedUnityMath.DropSmallTurns && Dot(a, b) > 0.99999f) return current;
            float angle = (float)Math.Atan2(Cross(a, b).magnitude, Dot(a, b));
            if (angle <= maxRadiansDelta || angle < 0.000001f) return b * newSpeed;
            Vector3 axis = Cross(a, b);
            if (axis.sqrMagnitude < 0.0000001f) axis = Cross(a, Math.Abs(a.y) < 0.9f ? up : right);
            return From(NVector.Transform(a.Native, NQuaternion.CreateFromAxisAngle(axis.normalized.Native, maxRadiansDelta))) * newSpeed;
        }
        public override string ToString() => $"({x:F5},{y:F5},{z:F5})";
    }
    public struct Quaternion
    {
        internal NQuaternion Native;
        public Quaternion(float x, float y, float z, float w) { Native = new NQuaternion(x, y, z, w); }
        public Quaternion normalized => new Quaternion { Native = NQuaternion.Normalize(Native) };
        public static Quaternion identity => new Quaternion { Native = NQuaternion.Identity };
        public static Quaternion Inverse(Quaternion q) => new Quaternion { Native = NQuaternion.Inverse(q.Native) };
        public static Quaternion operator *(Quaternion a, Quaternion b) => new Quaternion { Native = NQuaternion.Multiply(a.Native, b.Native) };
        public static Vector3 operator *(Quaternion q, Vector3 v) => Vector3.From(NVector.Transform(v.Native, q.Native));
        public static Quaternion Euler(float x, float y, float z) => new Quaternion {
            Native = NQuaternion.CreateFromYawPitchRoll(y * (float)Math.PI / 180, x * (float)Math.PI / 180, z * (float)Math.PI / 180)
        };
        public static Quaternion FromToRotation(Vector3 from, Vector3 to)
        {
            Vector3 a = from.normalized, b = to.normalized;
            float dot = Math.Max(-1f, Math.Min(1f, Vector3.Dot(a, b)));
            if (ObservedUnityMath.DropSmallTurns && dot > 0.999999f) return identity;
            Vector3 axis = Vector3.Cross(a, b);
            if (dot < -0.99999f)
                return new Quaternion { Native = NQuaternion.CreateFromAxisAngle(
                    Vector3.Cross(a, Math.Abs(a.y) < 0.9f ? Vector3.up : Vector3.right).normalized.Native, (float)Math.PI) };
            return new Quaternion { Native = NQuaternion.Normalize(new NQuaternion(axis.x, axis.y, axis.z, 1f + dot)) };
        }
        public static Quaternion RotateTowards(Quaternion from, Quaternion to, float maxDegrees)
        {
            NQuaternion relative = NQuaternion.Multiply(to.Native, NQuaternion.Inverse(from.Native));
            float angle = 2f * (float)Math.Atan2(Math.Sqrt(relative.X * relative.X + relative.Y * relative.Y + relative.Z * relative.Z),
                Math.Abs(relative.W)) * 180f / (float)Math.PI;
            return new Quaternion { Native = angle < 0.00001f ? to.Native : NQuaternion.Normalize(
                NQuaternion.Slerp(from.Native, to.Native, Math.Min(1f, maxDegrees / angle))) };
        }
    }
    public class Transform
    {
        public Vector3 position { get; set; }
        public Quaternion rotation = Quaternion.identity;
        public Vector3 forward => rotation * Vector3.forward;
        public Vector3 InverseTransformDirection(Vector3 direction) => Quaternion.Inverse(rotation) * direction;
        public Vector3 InverseTransformPoint(Vector3 point) => Quaternion.Inverse(rotation) * (point - position);
    }
    public enum ForceMode { Force }
    public class Rigidbody
    {
        public readonly Transform transform = new Transform();
        public bool IndependentPhysicsPose;
        private Vector3 physicalPosition;
        private Quaternion physicalRotation = Quaternion.identity;
        public Vector3 position { get => IndependentPhysicsPose ? physicalPosition : transform.position; set { physicalPosition = value; if (!IndependentPhysicsPose) transform.position = value; } }
        public Quaternion rotation { get => IndependentPhysicsPose ? physicalRotation : transform.rotation; set { physicalRotation = value; if (!IndependentPhysicsPose) transform.rotation = value; } }
        public Vector3 linearVelocity { get; set; }
        public Vector3 angularVelocity { get; set; }
        public bool useGravity;
        public float mass = 1f;
        public int ForceCalls;
        public void AddForceAtPosition(Vector3 force, Vector3 position, ForceMode mode) { ForceCalls++; linearVelocity += force * (Time.deltaTime / mass); }
    }
    public static class Time { public static float deltaTime = 0.02f; public static float time; }
    public static class Random { public static float Range(float min, float max) => min; }
    public static class Physics { public static Vector3 gravity = new Vector3(0, -9.81f, 0); }
    public static class Mathf
    {
        public static float Abs(float v) => Math.Abs(v);
        public static float Max(float a, float b) => Math.Max(a, b);
        public static float Clamp(float v, float a, float b) => Math.Max(a, Math.Min(b, v));
        public static float Clamp01(float v) => Clamp(v, 0, 1);
        public static float Pow(float v, float p) => (float)Math.Pow(v, p);
    }
}
namespace Assets.Scripts
{
    public class GameWorld { public static GameWorld Instance = new GameWorld(); public float? FloatingOriginSeaLevel = 0; }
    public class Game
    {
        public static Game Instance = new Game();
        public Multiplayer.NetworkGameManager NetworkGameManager = new Multiplayer.NetworkGameManager();
    }
}
namespace Assets.Scripts.Flight.Explosions { public enum ExplosiveWeaponImpactType { Air } }
namespace Assets.Scripts.Flight
{
    using Assets.Scripts.Flight.Explosions;
    public class FlightScenePlayer { public bool IsPrimaryLocal = true; }
    public class FlightUi { public void ShowMessage(string message) { } }
    public class CreateExplosionInfo { public Vector3 Position; }
    public class FlightSceneScript
    {
        public static FlightSceneScript Instance;
        public static bool IsPeacefulMode;
        public FlightUi FlightUI = new FlightUi();
        public Multiplayer.FlightSceneNetworkScript FlightSceneNetwork = new Multiplayer.FlightSceneNetworkScript();
        [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
        public void CreateExplosion(string prefab, Vector3 position, float scale, Vector3? direction, int? attacker,
            Vector3? impact, ExplosiveWeaponImpactType type)
        { FlightSceneNetwork.CreateExplosion(new CreateExplosionInfo { Position = position }); }
    }
}
namespace Assets.Scripts.Multiplayer
{
    using Assets.Scripts.Flight;
    public class NetworkGameManager { public Lobby SteamLobbyManager = new Lobby(); }
    public class Lobby { public bool IsInLobby; }
    public class Server { public System.Collections.Generic.List<int> Clients = new System.Collections.Generic.List<int> {0}; }
    public class FlightSceneNetworkScript
    {
        public Server ServerManager = new Server();
        public bool IsHostStarted = true;
        public int Queued, Immediate;
        public Vector3 LastPosition;
        public Action OnImmediate;
        [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
        public void CreateExplosion(CreateExplosionInfo creationExplosionInfo) { Queued++; LastPosition = creationExplosionInfo.Position; }
        public void CreateExplosionLocal(CreateExplosionInfo info) { Immediate++; LastPosition = info.Position; OnImmediate?.Invoke(); }
    }
}
namespace Assets.Scripts.Flight.WorldObjects.Combat.Targets
{
    public class EnemyWeaponMissileTarget : Assets.Scripts.Flight.Combat.Target
    { public Craft.Parts.Modifiers.Weapons.MissileScript Missile = new Craft.Parts.Modifiers.Weapons.MissileScript(); }
}
namespace Assets.Scripts.Craft
{
    public class AircraftScript
    {
        public bool RemoteAircraft;
        public bool IsPrimaryLocalPlayer = true;
        public ushort TeamId;
        public Flight.FlightScenePlayer Player = new Flight.FlightScenePlayer();
    }
}
namespace Assets.Scripts.Craft.Parts
{
    public class PartScript
    {
        public AircraftScript Aircraft = new AircraftScript();
        public BodyScript Body = new BodyScript();
    }
    public class BodyScript { public RigidBodyAdapter RigidBody = new RigidBodyAdapter(); }
    public class RigidBodyAdapter { public Rigidbody PhysxRigidBody; }
}
namespace Assets.Scripts.Flight.Combat
{
    public class Target
    {
        public Vector3 Position, Velocity;
        public bool IsDead;
        public int AlertCount;
        public bool LastAlertLocked;
        public virtual float GetSignature(SignatureType signature) => 0f;
        public float GetBreakLockProbability(SignatureType signature) => 0f;
        public float GetEvadeLockProbability(SignatureType signature) => 0f;
        public void Alert(bool locked, ITargetLockSource source, TrackedTarget track)
        {
            AlertCount++;
            LastAlertLocked = locked;
        }
    }
    public class TrackedTarget
    {
        public Target Target = new Target();
        public bool IsAcquiring, IsLocked, Occluded, IsFriendly;
        public float Angle, Distance, LockPercentage;
    }
    public class TargetingSystem
    {
        public Craft.AircraftScript Aircraft = new Craft.AircraftScript();
        public bool IsPlayerTargetingSystem => Aircraft.IsPrimaryLocalPlayer;
    }
    public class LaserTarget : Target { public bool IsActive = true; }
}
namespace Assets.Scripts.Craft.Parts.Modifiers.Weapons
{
    using UnityEngine;
    using Assets.Scripts.Flight.Combat;
    public enum SeekerType { Unguided, Infrared, SemiActiveRadar, ActiveRadar, Laser, AntiRadiation }
    public class MissileData
    {
        public SeekerType Seeker = SeekerType.ActiveRadar;
        public float MaxSpeed = 600, MaxHeadingAngleAdjustmentRate = 90, MaxVelocityAngleAdjustmentRate = 45;
        public float MaxThrustVectoringRate = 10, MaxForwardThrustForce, GuidanceActivationDelay, LoftPercentage;
        public float MaxFuelTime = 4;
        public float ProximityDetonationRangeMin = 1, ProximityDetonationRangeMax = 10;
    }
    public class MissileScript
    {
#pragma warning disable 0414 // Accessed by the production Harmony FieldRef delegates.
        private bool _lofting;
        private float _loftingInitialLaunchAsl, _loftingInitialTargetDistance;
        private Transform _centerOfThrust;
#pragma warning restore 0414
        public MissileData Modifier = new MissileData();
        public PartScript PartScript = new PartScript();
        public bool Fired = true, OutOfFuel, Detonated, IsLocked = true;
        public float MinRange = 20f, MaxRange = 50000f, MaxTargetingAngle = 25f;
        public TargetingStyle TargetingStyle = TargetingStyle.StandardLock;
        public float TimeSinceLaunch { get; set; }
        public TrackedTarget CurrentTarget = new TrackedTarget();
        public Transform transform = new Transform();
        public FrameStats Stats = new FrameStats(), PStats = new FrameStats();
        public bool TargetedExplosion = true;
        public Assets.Scripts.Flight.FlightSceneScript Scene = new Assets.Scripts.Flight.FlightSceneScript();
        public MissileScript() { Assets.Scripts.Flight.FlightSceneScript.Instance = Scene; }
        public Vector3 TargetExplosionPosition, WorldExplosionPosition;
        public int ExplosionCalls;
        public int FreeFallCalls;
        public float FuelRemaining = 3.5f;
        public void AdjustFreeFallHeading() { FreeFallCalls++; }
        public void ConfigureLoft(float distance, float altitude)
        { _lofting = true; _loftingInitialTargetDistance = distance; _loftingInitialLaunchAsl = altitude; }
        public void BindBody(Rigidbody body)
        { PartScript.Body.RigidBody.PhysxRigidBody = body; transform = _centerOfThrust = body.transform; }
        // Small native-method doubles for proximity/OnExplode. The runner also
        // checks their real installed-game IL call sites; only legacy steering
        // above is compiled from the complete decompiled native source.
        [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
        public bool CheckProximityDetonation() => Stats.ToTargetDistance <= Modifier.ProximityDetonationRangeMin ||
            (Stats.ToTargetDistance < Modifier.ProximityDetonationRangeMax && Stats.ToTargetDistance > PStats.ToTargetDistance);
        [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
        public void OnExplode()
        {
            if (TargetedExplosion) TargetExplosionPosition = transform.position;
            else
            {
                Scene.CreateExplosion("MissileExplosion", transform.position, 1, null, null, null, Assets.Scripts.Flight.Explosions.ExplosiveWeaponImpactType.Air);
                WorldExplosionPosition = Scene.FlightSceneNetwork.LastPosition;
            }
            ExplosionCalls++;
        }
        public class FrameStats
        {
            public Vector3 AdjustedTargetAngles { get; set; }
            public float Speed { get; set; }
            public float ToTargetDistance { get; set; }
        }
    }
}
namespace SP2MissileOptimization
{
    internal static class Plugin
    {
        internal static bool GuidanceInstalled;
    }
}
