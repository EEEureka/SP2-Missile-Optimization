// Replay the production host, pending effects and wave queue with a scripted scene.
// No live Unity objects, network connection or GPU are needed.
using System;
using System.Collections.Generic;
using System.Reflection;
using Assets.Scripts.Craft;
using Assets.Scripts.Craft.Parts.Modifiers.Weapons;
using Assets.Scripts.Environment.Water;
using Assets.Scripts.Flight;
using SP2MissileOptimization.Water;
using UnityEngine;

internal static class SplashHostReplay
{
    private static readonly MethodInfo Update = typeof(MissileSplashHost).GetMethod("LateUpdate", BindingFlags.NonPublic | BindingFlags.Instance);
    private static readonly MethodInfo Start = typeof(SplashMissilePatches).GetMethod("EngineStarted", BindingFlags.NonPublic | BindingFlags.Static);
    private static readonly MethodInfo Entered = typeof(SplashMissilePatches).GetMethod("Entered", BindingFlags.NonPublic | BindingFlags.Static);

    private static void Check(bool success, string message)
    {
        if (!success) throw new Exception(message);
    }

    public static void Main()
    {
        var host = MissileSplashHost.Install(new GameObject(), new HarmonyLib.Harmony());
        var aircraft = new AircraftScript { RemoteAircraft = true };
        var main = new BodyScript();
        aircraft.MainCockpit = new PartScript { Body = main };
        var display = new BodyScript();
        var part = new PartScript { Aircraft = aircraft, Body = main };
        var effect = new MissileScript { PartScript = part };
        var water = FlightSceneScript.Instance.WaterQueryManager;
        void Frame(float height)
        {
            part.Body.transform.position = part.transform.position = Vector3.up * height;
            Time.frameCount++;
            Time.time += 1f / 60f;
            Update.Invoke(host, null);
        }
        void Resolve(float level)
        {
            var entries = new List<(int, Action<float>)>();
            foreach (var cb in water.Pending) entries.Add((0, cb));
            WaterResultsPatch.Prefix(entries, new[] { level });
            water.Pending.Clear();
        }

        MissileSplashHost.Observe(effect);
        Start.Invoke(null, new object[] { effect });
        Start.Invoke(null, new object[] { effect });
        Frame(3);
        Frame(-2);
        Check(!MissileSplashHost.TracksRemote(aircraft) && water.Pending.Count == 0, "Attached effect sampled water");
        part.Body = display;
        display.SyncData.ParentBody = main;
        Frame(2);
        Check(!MissileSplashHost.TracksRemote(aircraft), "Attached child bound before visual separation");
        display.SyncData.ParentBody = null;
        Frame(3);
        Check(MissileSplashHost.TracksRemote(aircraft) && !effect.Launched, "Delayed display did not bind");
        Frame(-1);
        Check(water.Pending.Count == 4 && SplashParticles.Emitted == 0, "No displayed crossing without snapshots");
        Resolve(0.4f);
        Frame(-2);
        Check(SplashParticles.Emitted == 1 && Math.Abs(SplashParticles.Last.y - 0.4f) < 0.001f,
            "Rendered crossing did not use the returned wave height");
        MissileSplashHost.RemotePose(display, Vector3.up * 3, default, 1, 1);
        MissileSplashHost.RemotePose(display, Vector3.down, default, 2, 1);
        Frame(-3);
        Check(SplashParticles.Emitted == 1 && water.Pending.Count == 0, "Duplicate from late snapshot");
        effect.gameObject.activeInHierarchy = false;
        Frame(-3);
        Check(!MissileSplashHost.TracksRemote(aircraft), "Removed visual still registered");

        effect = new MissileScript { PartScript = part };
        Start.Invoke(null, new object[] { effect });
        Frame(4);
        PauseManager.Paused = true;
        Frame(-1);
        PauseManager.Paused = false;
        Frame(-2);
        Check(water.Pending.Count == 0, "Pause correction created a crossing");
        Frame(1);
        Frame(-0.5f);
        Resolve(-1f);
        Frame(-0.5f);
        Check(SplashParticles.Emitted == 1, "Still above a trough");
        Frame(-2);
        // An ordinary near-surface update may be batched. Disabling the visual must
        // still submit this last span without a packet announcing its removal.
        effect.gameObject.activeInHierarchy = false;
        Frame(-2);
        Check(water.Pending.Count == 4, "Lost last frame in the display sampling interval");
        Resolve(-1f);
        Frame(-2);
        Check(SplashParticles.Emitted == 2, "Delayed crossing through the trough was lost");
        effect = new MissileScript { PartScript = part };
        Start.Invoke(null, new object[] { effect });
        Frame(1.5f);
        Frame(0.5f);
        for (int i = 0; i < 3 && water.Pending.Count == 0; ++i) Frame(0.5f);
        Check(water.Pending.Count == 4, "Live wave crest candidate should not need a removal");
        Resolve(1f);
        Frame(0.5f);
        Check(SplashParticles.Emitted == 3 && Math.Abs(SplashParticles.Last.y - 1f) < 0.001f, "Displayed crest was lost");
        effect.gameObject.activeInHierarchy = false;
        Frame(2);
        effect = new MissileScript { PartScript = part };
        Start.Invoke(null, new object[] { effect });
        Frame(3);
        MissileSplashHost.RemotePose(display, Vector3.up * 3, default, 1, 1);
        MissileSplashHost.RemotePose(display, Vector3.down, default, 2, 1);
        Frame(-1);
        Resolve(0f);
        Frame(-2);
        Check(SplashParticles.Emitted == 4, "Simultaneous displayed and network crossings must produce just one column");
        effect.gameObject.activeInHierarchy = false;
        Frame(3);
        part.Body = main;
        effect = new MissileScript { PartScript = part };
        Start.Invoke(null, new object[] { effect });
        effect.gameObject.activeInHierarchy = false;
        Frame(3);
        part.Body = display;
        Frame(-2);
        Check(!MissileSplashHost.TracksRemote(aircraft) && water.Pending.Count == 0, "Discarded event was retained");
        aircraft.RemoteAircraft = false;
        effect = new MissileScript { PartScript = part };
        Start.Invoke(null, new object[] { effect });
        Frame(2);
        Frame(-2);
        Check(water.Pending.Count == 0, "Remote fallback must not change local eligibility");
        effect.Launched = effect.Fired = true;
        Time.fixedTime = 1f;
        display.transform.position = part.transform.position = Vector3.up * 3;
        MissileSplashHost.Observe(effect);
        Time.fixedTime = 1.1f;
        display.transform.position = part.transform.position = Vector3.down;
        MissileSplashHost.Observe(effect);
        Frame(-1);
        Resolve(0f);
        Frame(-2);
        Check(SplashParticles.Emitted == 5, "Local effect no longer follows its fixed update");
        Console.WriteLine("PASS remote visual before separation, missing snapshots, late and simultaneous updates, pause, crest, trough, cleanup and local playback");
        effect.gameObject.activeInHierarchy = false;
        Frame(3);
        aircraft.AIScript = new object();
        Time.fixedDeltaTime = 0.02f;
        void AiEntry(float finalHeight, float lowerEdge)
        {
            Time.fixedTime += 0.1f;
            display.transform.position = part.transform.position = Vector3.up * 3;
            part.PrimaryPartCollider = new Collider { enabled = true, bounds = new Bounds(Vector3.up * 3, Vector3.one) };
            effect = new MissileScript { PartScript = part, Launched = true, Fired = true };
            Start.Invoke(null, new object[] { effect });
            Check(!MissileSplashHost.TracksRemote(aircraft), "A local AI was treated as remote");
            display.transform.velocity = Vector3.down * 40;
            display.transform.position = part.transform.position = Vector3.up * finalHeight;
            part.PrimaryPartCollider.bounds = new Bounds(new Vector3(1, lowerEdge + 0.5f, 2), Vector3.one);
            Entered.Invoke(null, new object[] { effect });
            effect.gameObject.activeInHierarchy = false;
            Frame(-4);
        }
        AiEntry(3, 0.25f);
        Check(water.Pending.Count == 1, "One AI contact must use just one wave point");
        Resolve(0.4f);
        Frame(-5);
        Check(SplashParticles.Emitted == 6 && (SplashParticles.Last - new Vector3(1, 0.4f, 2)).sqrMagnitude < 0.00001f,
            "Missed local AI collider contact after the visual disappeared between fixed steps");
        AiEntry(3, 0.25f);
        Resolve(-0.5f);
        Frame(-5);
        Check(SplashParticles.Emitted == 6, "Stale native entry above the trough");
        AiEntry(-1, -1.5f);
        Resolve(0);
        Frame(-5);
        Check(SplashParticles.Emitted == 7 && SplashParticles.Last.x == 0, "Swept contact must win without duplicate playback");
        Physics.Land = true;
        AiEntry(3, -0.1f);
        Resolve(0);
        Frame(-5);
        Physics.Land = false;
        Check(SplashParticles.Emitted == 7, "AI entry over land created a splash");
        Console.WriteLine("PASS local AI, last-frame collider, one query, wave crest, trough, land, duplicate suppression");
    }
}

namespace UnityEngine
{
    internal class MonoBehaviour { public Transform transform = new Transform(); public GameObject gameObject = new GameObject(); }
    internal class GameObject { public bool activeInHierarchy = true; public T AddComponent<T>() where T : new() => new T(); }
    internal class Transform
    {
        public Vector3 position, velocity, lossyScale = Vector3.one, forward = Vector3.forward;
        public Quaternion rotation;
        public void GetPositionAndRotation(out Vector3 p, out Quaternion r) { p = position; r = rotation; }
        public bool IsChildOf(Transform other) => this == other;
        public Vector3 TransformVector(Vector3 v) => v;
    }
    internal struct Quaternion
    {
        public static Quaternion Inverse(Quaternion q) => q;
        public static Vector3 operator *(Quaternion q, Vector3 v) => v;
    }
    internal class Collider : MonoBehaviour { public bool enabled; public Bounds bounds; }
    internal class MeshCollider : Collider { public Collider sharedMesh; }
    internal class BoxCollider : Collider { public Vector3 size; }
    internal class CapsuleCollider : Collider { public float radius, height; public int direction; }
    internal static class Shader { public static int PropertyToID(string name) => 1; public static float GetGlobalFloat(int id) => 1; }
    internal static class Time { public static int frameCount; public static float time, fixedTime, fixedDeltaTime, deltaTime, unscaledTime; }
    internal enum QueryTriggerInteraction { Ignore }
    internal static class Physics { public static bool Land; public static bool Raycast(Vector3 a, Vector3 b, float c, int d, QueryTriggerInteraction e) => Land; }
}
namespace Assets.Scripts
{
    internal class GameWorld { public static GameWorld Instance = new GameWorld(); public Vector3 FloatingOriginOffset; public float? SeaLevel = 0; }
    internal class Game
    {
        public static Game Instance = new Game();
        public Game Settings => this;
        public Game Quality => this;
        public Game Water => this;
        public Game RiversAndWaves => this;
        public bool Value => true;
    }
}
namespace Assets.Scripts.Environment.Water
{
    internal class WaterQueryManager
    {
        public List<Action<float>> Pending = new List<Action<float>>();
        public void QueryHeightDisplacement(Vector3 pos, Action<float> cb) => Pending.Add(cb);
    }
}
namespace Assets.Scripts.Flight
{
    internal class FlightSceneScript { public static FlightSceneScript Instance = new FlightSceneScript(); public WaterQueryManager WaterQueryManager = new WaterQueryManager(); }
    internal static class PauseManager { public static bool Paused; }
}
namespace Assets.Scripts.Craft
{
    internal class Sync { public BodyScript ParentBody; }
    internal class BodyScript : MonoBehaviour { public Sync SyncData = new Sync(); public Transform RigidBody => transform; }
    internal class AircraftScript { public bool RemoteAircraft; public object AIScript; public PartScript MainCockpit; public BodyScript GetBody(int id) => null; }
    internal class PartScript : MonoBehaviour
    {
        public BodyScript Body;
        public AircraftScript Aircraft;
        public Collider PrimaryPartCollider;
        public PartScript Part => this;
        public T GetModifier<T>() where T : class => null;
    }
}
namespace Assets.Scripts.Craft.Parts.Modifiers.Weapons
{
    internal class MissileScript : MonoBehaviour
    {
        public PartScript PartScript;
        public bool Launched, Fired, IsDestroyed;
        public void Detonate() { }
        public void OnEnterWater() { }
    }
    internal class ProceduralMissileData { public float Length, MissileLength; }
    internal class ExplosiveWeaponScriptBase<T> { }
    internal class MissileData { }
}
namespace Assets.Scripts.Multiplayer
{
    internal class NetworkAircraftScript { public AircraftScript AircraftScript; }
    internal class BodyConfigurationMessage { public List<int> DeadBodies; }
    internal class BodyConfigurationState { public void UpdateAircraftFromMessage() { } }
    internal class CraftStateSerializer : NetworkAircraftScript { public void SerializeRead() { } }
}
namespace SP2MissileSmoke { internal static class MissileSmokeDiameter { public static float GetDiameter(PartScript p) => 0.25f; } }
namespace SP2MissileOptimization.Water
{
    internal class SplashParticles
    {
        public static Vector3 Last;
        public static int Emitted;
        public void Add(Vector3 pos, SplashProfile profile) { Last = pos; Emitted++; }
        public void Animate(float dt, Vector3 origin) { }
        public void Clear() { }
        public void Destroy() { }
    }
}
namespace HarmonyLib { internal class Harmony { public Harmony CreateClassProcessor(Type t) => this; public void Patch() { } } }
namespace FishNet.Serializing
{
    internal class Reader
    {
        public int Position, Remaining;
        public object NetworkManager;
        public ArraySegment<byte> GetRemainingData() => default;
        public int ReadInt32() => 0;
        public float ReadSingle() => 0;
        public Vector3 ReadVector3() => default;
        public int ReadUInt8Unpacked() => 0;
        public Quaternion ReadQuaternion32() => default;
        public void Store() { }
    }
    internal static class ReaderPool { public static Reader Retrieve(ArraySegment<byte> data, object manager) => new Reader(); }
}
