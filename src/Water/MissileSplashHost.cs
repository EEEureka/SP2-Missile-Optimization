using System;
using System.Collections.Generic;
using Assets.Scripts;
using Assets.Scripts.Craft;
using Assets.Scripts.Craft.Parts.Modifiers.Weapons;
using Assets.Scripts.Flight;
using Assets.Scripts.Multiplayer;
using FishNet.Serializing;
using HarmonyLib;
using SP2MissileSmoke;
using UnityEngine;

namespace SP2MissileOptimization.Water
{
    // Read the follow camera after its normal LateUpdate, like the smoke renderer.
    [DefaultExecutionOrder(1000)]
    internal sealed class MissileSplashHost : MonoBehaviour
    {
        private static readonly int WaveAmplitude = Shader.PropertyToID("g_Crest_MaximumVerticalDisplacement");
        private static MissileSplashHost _instance;
        internal static bool AwaitingWaveResults => _instance != null && _instance._queue.AwaitingResults;

        internal sealed class Track
        {
            internal MissileScript Missile;
            internal BodyScript Body;
            internal AircraftScript Aircraft;
            internal bool Remote, LocalAi, HasPose, Done;
            internal int RemoteConfiguration;
            internal int WaitFrame = -1;
            internal int NetworkSampleFrame = -1;
            internal SplashDisplayHistory Display;
            internal float Length, Diameter, Time;
            internal Vector3 CenterOffset, Forward, LastTip, LastBottom, LastAbsoluteBodyPosition;
            internal SurfaceNode LastSample;
        }

        private FlightSceneScript _scene;
        private readonly Dictionary<MissileScript, Track> _tracks = new Dictionary<MissileScript, Track>();
        private readonly List<Track> _expired = new List<Track>();
        private readonly Dictionary<BodyScript, List<Track>> _remoteBodies = new Dictionary<BodyScript, List<Track>>();
        private readonly Dictionary<AircraftScript, int> _remoteAircraft = new Dictionary<AircraftScript, int>();
        private readonly List<MissileScript> _pendingVisuals = new List<MissileScript>();
        private SplashQueue _queue;
        private SplashParticles _particles;
        private int _amplitudeFrame = -1;
        private float _amplitude;

        internal static MissileSplashHost Install(GameObject parent, Harmony harmony)
        {
            harmony.CreateClassProcessor(typeof(WaterResultsPatch)).Patch();
            harmony.CreateClassProcessor(typeof(SplashMissilePatches)).Patch();
            harmony.CreateClassProcessor(typeof(SplashRemotePatch)).Patch();
            _instance = parent.AddComponent<MissileSplashHost>();
            _instance._queue = new SplashQueue(IsExposedWater, _instance.Emit);
            // Decode the shared atlas once, before the first in-flight splash.
            _instance._particles = new SplashParticles();
            try { harmony.CreateClassProcessor(typeof(SplashDisplayEndPatch)).Patch(); }
            catch (Exception) { }
            return _instance;
        }

        private void ClearScene()
        {
            _tracks.Clear();
            _remoteBodies.Clear();
            _remoteAircraft.Clear();
            _pendingVisuals.Clear();
            _queue?.Clear();
            _particles?.Clear();
            _amplitudeFrame = -1;
        }

        internal static void Observe(MissileScript missile, bool afterPhysics = false, bool visualEvent = false)
        {
            var host = _instance;
            if (host == null || missile == null || missile.IsDestroyed || missile.PartScript == null) return;
            var part = missile.PartScript;
            if (part.Aircraft == null) return;
            bool remote = part.Aircraft.RemoteAircraft;
            if (remote)
            {
                if (!visualEvent && !missile.Launched) return;
            }
            else if (!missile.Launched || !missile.Fired || part.Body == null) return;
            var scene = FlightSceneScript.Instance;
            if (scene == null || !GameWorld.Instance.SeaLevel.HasValue) return;
            if (host._scene != scene)
            {
                host.ClearScene();
                host._scene = scene;
            }
            if (host._tracks.TryGetValue(missile, out var track) && track.Body != part.Body)
            {
                if (track.Done) return;
                host.Remove(track);
                track.Done = true;
                track = null;
            }
            if (remote && track == null && !SeparateDisplay(missile))
            {
                if (visualEvent) host.DeferDisplay(missile);
                return;
            }
            if (track == null) track = host.Register(missile);
            if (track.Remote || track.Done || track.Body.RigidBody == null) return;
            Vector3 absolute = track.Body.RigidBody.position + GameWorld.Instance.FloatingOriginOffset;
            float timestamp = UnityEngine.Time.fixedTime;
            // Unity can call a water or collision event after integration with the same fixedTime
            // as the pre-physics sample. Retain the terminal swept segment when the body moved.
            if (afterPhysics && track.HasPose && timestamp == track.Time && absolute != track.LastAbsoluteBodyPosition)
                timestamp += UnityEngine.Time.fixedDeltaTime;
            host.Sample(track, absolute, track.Body.RigidBody.rotation, timestamp);
        }

        internal static void EnterWater(MissileScript missile)
        {
            Observe(missile, true);
            var host = _instance;
            if (host == null || missile == null || missile.IsDestroyed || !host._tracks.TryGetValue(missile, out var t) ||
                !t.LocalAi || host._scene == null || host._scene != FlightSceneScript.Instance || PauseManager.Paused) return;
            if (t.Done || t.Body == null || missile.PartScript == null || missile.PartScript.Body != t.Body) return;

            // Local AI uses PartScript's collider bounds for entry. Its last visible pose
            // can touch the water before either fixed-step sample does. Keep this event
            // behind the existing sweeps so the first verified crossing wins.
            Collider shape = missile.PartScript.PrimaryPartCollider;
            if (shape == null || !shape.enabled || !shape.gameObject.activeInHierarchy) return;
            Bounds bounds = shape.bounds;
            if (bounds.size.sqrMagnitude <= 0f) return;
            Vector3 contact = bounds.center;
            contact.y = bounds.min.y;
            contact += GameWorld.Instance.FloatingOriginOffset;
            if (!SplashSweep.Finite(contact)) return;
            float speed = t.Body.RigidBody != null ? -t.Body.RigidBody.velocity.y : 0f;
            host._queue.Enqueue(new SurfaceSegment(t, contact, SplashSweep.Finite(speed) ? Mathf.Max(0f, speed) : 0f,
                UnityEngine.Time.frameCount));
        }

        // On remote craft the effect message can arrive while the part still belongs to
        // the cockpit graph. Its displayed body is updated by a separate scene message.
        private static bool SeparateDisplay(MissileScript missile)
        {
            var part = missile.PartScript;
            var body = part.Body;
            if (body == null || body.SyncData == null || body.SyncData.ParentBody != null) return false;
            var cockpit = part.Aircraft.MainCockpit;
            if (cockpit == null || cockpit.Body == null) return missile.Launched;
            return body != cockpit.Body && !cockpit.Body.transform.IsChildOf(body.transform);
        }

        private void DeferDisplay(MissileScript missile)
        {
            if (!_pendingVisuals.Contains(missile)) _pendingVisuals.Add(missile);
        }

        private void BindPendingDisplays()
        {
            for (int i = _pendingVisuals.Count - 1; i >= 0; i--)
            {
                var effect = _pendingVisuals[i];
                if (effect != null && !effect.IsDestroyed && effect.gameObject.activeInHierarchy &&
                    effect.PartScript != null && effect.PartScript.Aircraft != null &&
                    effect.PartScript.Aircraft.RemoteAircraft && !_tracks.ContainsKey(effect))
                {
                    if (!SeparateDisplay(effect)) continue;
                    Register(effect);
                }
                _pendingVisuals.RemoveAt(i);
            }
        }

        private Track Register(MissileScript missile)
        {
            var part = missile.PartScript;
            Transform body = part.Body.transform;
            Collider shape = part.PrimaryPartCollider;
            var procedural = part.Part?.GetModifier<ProceduralMissileData>();
            float diameter = MissileSmokeDiameter.GetDiameter(part);
            float length;
            if (procedural != null)
                length = Mathf.Max(procedural.Length, procedural.MissileLength) * Mathf.Abs(part.transform.lossyScale.z);
            else if (shape != null)
            {
                // A straight body's projection on its long axis can be recovered from its collider shape.
                Vector3 size;
                if (shape is MeshCollider mesh && mesh.sharedMesh != null) size = mesh.sharedMesh.bounds.size;
                else if (shape is BoxCollider box) size = box.size;
                else if (shape is CapsuleCollider capsule)
                {
                    size = Vector3.one * capsule.radius * 2f;
                    size[capsule.direction] = capsule.height;
                }
                else size = Vector3.zero;
                length = Mathf.Abs(Vector3.Dot(part.transform.forward, shape.transform.TransformVector(Vector3.right * size.x)))
                    + Mathf.Abs(Vector3.Dot(part.transform.forward, shape.transform.TransformVector(Vector3.up * size.y)))
                    + Mathf.Abs(Vector3.Dot(part.transform.forward, shape.transform.TransformVector(Vector3.forward * size.z)));
            }
            else length = 0f;
            var center = shape != null && shape.enabled && shape.gameObject.activeInHierarchy &&
                shape.bounds.size.sqrMagnitude > 0f ? shape.bounds.center : part.transform.position;
            var track = new Track
            {
                Missile = missile, Body = part.Body, Aircraft = part.Aircraft, Remote = part.Aircraft.RemoteAircraft,
                LocalAi = !part.Aircraft.RemoteAircraft && part.Aircraft.AIScript != null,
                CenterOffset = Quaternion.Inverse(body.rotation) * (center - body.position),
                Forward = Quaternion.Inverse(body.rotation) * part.transform.forward,
                Length = length > 0.01f ? length : diameter * 6f, Diameter = diameter
            };
            _tracks.Add(missile, track);
            if (track.Remote)
            {
                if (!_remoteBodies.TryGetValue(track.Body, out var list)) _remoteBodies.Add(track.Body, list = new List<Track>());
                list.Add(track);
                _remoteAircraft.TryGetValue(track.Aircraft, out int count);
                _remoteAircraft[track.Aircraft] = count + 1;
            }
            return track;
        }

        private void Remove(Track track)
        {
            _tracks.Remove(track.Missile);
            if (!track.Remote) return;
            if (_remoteBodies.TryGetValue(track.Body, out var list))
            {
                list.Remove(track);
                if (list.Count == 0) _remoteBodies.Remove(track.Body);
            }
            if (_remoteAircraft.TryGetValue(track.Aircraft, out int count))
            {
                if (count == 1) _remoteAircraft.Remove(track.Aircraft);
                else _remoteAircraft[track.Aircraft] = count - 1;
            }
        }

        internal static bool TracksRemote(AircraftScript aircraft) =>
            _instance != null && aircraft != null && _instance._remoteAircraft.ContainsKey(aircraft);

        internal static void RemotePose(BodyScript body, Vector3 absolute, Quaternion rotation, float sourceTime, int configuration)
        {
            var host = _instance;
            if (host == null || body == null || !host._remoteBodies.TryGetValue(body, out var tracks)) return;
            foreach (var t in tracks)
            {
                if (t.Done || t.Missile == null || t.Missile.IsDestroyed || !t.Missile.gameObject.activeInHierarchy) continue;
                if (t.RemoteConfiguration != configuration)
                {
                    t.RemoteConfiguration = configuration;
                    t.HasPose = false;
                    t.LastSample = null;
                }
                // A paused multiplayer snapshot corrects the displayed pose even when its clock goes back.
                host.Sample(t, absolute, rotation, sourceTime, PauseManager.Paused);
            }
        }

        private static void GetPoints(Track t, Vector3 absolute, Quaternion rotation, out Vector3 tip, out Vector3 bottom)
        {
            Vector3 center = absolute + rotation * t.CenterOffset;
            Vector3 axis = rotation * t.Forward * (0.5f * t.Length);
            tip = center + axis;
            float radius = Mathf.Min(t.Diameter, t.Length) * 0.5f;
            Vector3 barrel = axis * (1f - 2f * radius / t.Length);
            bottom = center + (axis.y > 0f ? -barrel : barrel) - Vector3.up * radius;
        }

        private void RefreshWaves(int frame)
        {
            if (_amplitudeFrame == frame) return;
            _amplitude = Mathf.Max(2f, Shader.GetGlobalFloat(WaveAmplitude) + 1f);
            _amplitudeFrame = frame;
        }

        private void Sample(Track t, Vector3 absolute, Quaternion rotation, float time, bool pausedCorrection = false)
        {
            var step = SplashSweep.ClassifyPose(t.HasPose, t.Time, time, pausedCorrection);
            if (step == SplashPoseStep.Ignore) return;
            GetPoints(t, absolute, rotation, out var tip, out var bottom);
            if (!SplashSweep.Finite(tip) || !SplashSweep.Finite(bottom)) return;
            float? sea = GameWorld.Instance.SeaLevel;
            if (!sea.HasValue) return;
            int frame = UnityEngine.Time.frameCount;
            RefreshWaves(frame);
            float low = Mathf.Min(bottom.y, tip.y), high = Mathf.Max(bottom.y, tip.y);
            if (step == SplashPoseStep.Sweep)
            {
                low = Mathf.Min(low, Mathf.Min(t.LastBottom.y, t.LastTip.y));
                high = Mathf.Max(high, Mathf.Max(t.LastBottom.y, t.LastTip.y));
            }
            bool near = SplashSweep.NearSurface(low, high, sea.Value, _amplitude);
            if (near && step == SplashPoseStep.Sweep)
            {
                var first = t.LastSample ?? new SurfaceNode(t.LastTip, t.LastBottom, t.Time);
                var last = new SurfaceNode(tip, bottom, time);
                _queue.Enqueue(new SurfaceSegment(t, first, last, SplashSweep.Intervals(tip - t.LastTip), frame));
                if (t.Remote)
                {
                    t.NetworkSampleFrame = frame;
                }
                t.LastSample = last;
            }
            else t.LastSample = null;
            t.HasPose = true;
            t.LastTip = tip;
            t.LastBottom = bottom;
            t.LastAbsoluteBodyPosition = absolute;
            t.Time = time;
        }

        private static bool IsExposedWater(Vector3 absolute)
        {
            Vector3 local = absolute - GameWorld.Instance.FloatingOriginOffset;
            return !Physics.Raycast(local + Vector3.up * 20000f, Vector3.down, 19999.98f, 1 << 20, QueryTriggerInteraction.Ignore);
        }

        private void ObserveDisplay(Track track, Vector3 origin, float time, float sea, int frame, bool final)
        {
            RefreshWaves(frame);
            var body = track.Body.transform;
            body.GetPositionAndRotation(out var local, out var rotation);
            GetPoints(track, local + origin, rotation, out var tip, out var bottom);
            track.Display.Record(tip, bottom, time, sea, _amplitude);
            SubmitDisplay(track, time, sea, frame, final);
        }

        private void SubmitDisplay(Track track, float time, float sea, int frame, bool final)
        {
            var span = track.Display.TakeSegment(track, frame, time, sea, final, track.NetworkSampleFrame == frame);
            if (span == null) return;
            _queue.Enqueue(span);
        }

        // The game skips PartScript.OnLateUpdate for remote craft. Take one last visual
        // sample before a confirmed removal hides the body, without predicting its path.
        internal static void BeforeHide(AircraftScript aircraft, List<int> removed)
        {
            var host = _instance;
            if (!TracksRemote(aircraft) || removed == null || removed.Count == 0 || PauseManager.Paused ||
                host._scene == null || host._scene != FlightSceneScript.Instance) return;
            var sea = GameWorld.Instance.SeaLevel;
            if (!sea.HasValue) return;
            var origin = GameWorld.Instance.FloatingOriginOffset;
            float time = UnityEngine.Time.time;
            foreach (int id in removed)
            {
                var body = aircraft.GetBody(id);
                if (body == null || !host._remoteBodies.TryGetValue(body, out var tracks)) continue;
                foreach (var t in tracks)
                {
                    if (t.Done || t.Missile == null || t.Missile.IsDestroyed ||
                        !t.Missile.gameObject.activeInHierarchy || t.Missile.PartScript?.Body != body) continue;
                    host.ObserveDisplay(t, origin, time, sea.Value, UnityEngine.Time.frameCount, true);
                }
            }
        }

        private void Emit(SurfaceSegment segment, Vector3 hit, float speed)
        {
            _particles.Add(hit, new SplashProfile(segment.Owner.Length, segment.Owner.Diameter, speed));
        }

        private void LateUpdate()
        {
            if (_scene == null || _scene != FlightSceneScript.Instance)
            {
                if (_tracks.Count != 0 || _queue.Active || !ReferenceEquals(_scene, null)) ClearScene();
                _scene = null;
                return;
            }
            int frame = UnityEngine.Time.frameCount;
            float time = UnityEngine.Time.time;
            bool paused = PauseManager.Paused;
            var sea = GameWorld.Instance.SeaLevel;
            Vector3 origin = GameWorld.Instance.FloatingOriginOffset;
            if (_pendingVisuals.Count != 0) BindPendingDisplays();
            foreach (var t in _tracks.Values)
            {
                if (t.Missile == null || t.Missile.IsDestroyed || !t.Missile.gameObject.activeInHierarchy)
                {
                    // Some visuals are disabled without a DeadBodies notification. Flush only
                    // positions observed while visible, never the transform of an inactive object.
                    if (t.Remote && !t.Done && !paused && sea.HasValue)
                        SubmitDisplay(t, time, sea.Value, frame, true);
                    _expired.Add(t);
                }
                else if (t.Remote && !t.Done)
                {
                    var part = t.Missile.PartScript;
                    if (part == null || t.Body == null || part.Body != t.Body)
                    {
                        t.Done = true;
                        _expired.Add(t);
                        if (part != null) DeferDisplay(t.Missile);
                    }
                    else if (paused || !sea.HasValue) t.Display = default;
                    else ObserveDisplay(t, origin, time, sea.Value, frame, false);
                }
            }
            foreach (var t in _expired) Remove(t);
            _expired.Clear();

            if (_queue.Active)
            {
                bool flat = !Assets.Scripts.Game.Instance.Settings.Quality.Water.RiversAndWaves.Value;
                _queue.Advance(frame, _scene.WaterQueryManager, sea, flat, origin);
            }
            _particles?.Animate(paused ? 0f : UnityEngine.Time.deltaTime, origin);
        }

        private void OnDestroy()
        {
            if (_instance == this) _instance = null;
            ClearScene();
            _particles?.Destroy();
        }
    }

    [HarmonyPatch]
    internal static class SplashMissilePatches
    {
        [HarmonyPostfix, HarmonyPatch(typeof(MissileScript), "OnFixedUpdate")]
        private static void PhysicsStep(MissileScript __instance) => MissileSplashHost.Observe(__instance);

        [HarmonyPostfix, HarmonyPatch(typeof(MissileScript), "OnFire")]
        private static void Fired(MissileScript __instance) => MissileSplashHost.Observe(__instance, visualEvent: true);

        [HarmonyPostfix, HarmonyPatch(typeof(MissileScript), "StartEngineEffectsLocal")]
        private static void EngineStarted(MissileScript __instance) => MissileSplashHost.Observe(__instance, visualEvent: true);

        [HarmonyPrefix, HarmonyPatch(typeof(MissileScript), nameof(MissileScript.OnEnterWater))]
        private static void Entered(MissileScript __instance) => MissileSplashHost.EnterWater(__instance);

        [HarmonyPrefix, HarmonyPatch(typeof(ExplosiveWeaponScriptBase<MissileData>), nameof(MissileScript.Detonate))]
        private static void BeforeRemoval(object __instance)
        {
            if (__instance is MissileScript missile) MissileSplashHost.Observe(missile, true);
        }
    }

    [HarmonyPatch(typeof(BodyConfigurationState), nameof(BodyConfigurationState.UpdateAircraftFromMessage))]
    internal static class SplashDisplayEndPatch
    {
        private static void Prefix(NetworkAircraftScript netAircraft, BodyConfigurationMessage message)
        {
            if (netAircraft != null && message != null && message.DeadBodies.Count != 0)
                MissileSplashHost.BeforeHide(netAircraft.AircraftScript, message.DeadBodies);
        }
    }

    [HarmonyPatch(typeof(CraftStateSerializer), nameof(CraftStateSerializer.SerializeRead))]
    internal static class SplashRemotePatch
    {
        // Peek only after the native serializer has consumed and accepted this exact body snapshot.
        private static void Prefix(CraftStateSerializer __instance, Reader reader, out ArraySegment<byte> __state)
        {
            __state = MissileSplashHost.TracksRemote(__instance.AircraftScript) ? reader.GetRemainingData() : default;
        }

        private static void Postfix(CraftStateSerializer __instance, Reader reader, int currentState,
            ArraySegment<byte> __state, float ____lastPhysicsTime)
        {
            int consumed = reader.Position - __state.Offset;
            if (__state.Array == null || consumed < 18 || consumed > __state.Count) return;
            var peek = ReaderPool.Retrieve(new ArraySegment<byte>(__state.Array, __state.Offset, consumed), reader.NetworkManager);
            try
            {
                if (peek.ReadInt32() != currentState || peek.Remaining < 17) return;
                float time = peek.ReadSingle();
                if (time != ____lastPhysicsTime || !SplashSweep.Finite(time)) return;
                Vector3 origin = peek.ReadVector3();
                if (!SplashSweep.Finite(origin)) return;
                int count = peek.ReadUInt8Unpacked();
                for (int i = 0; i < count; i++)
                {
                    if (peek.Remaining < 41) return;
                    int id = peek.ReadInt32();
                    if (peek.Remaining < 40) return;
                    Vector3 position = peek.ReadVector3();
                    Quaternion rotation = peek.ReadQuaternion32();
                    Vector3 linear = peek.ReadVector3(), angular = peek.ReadVector3();
                    if (SplashSweep.Finite(linear) && SplashSweep.Finite(angular))
                        MissileSplashHost.RemotePose(__instance.AircraftScript.GetBody(id), position + origin, rotation, time, currentState);
                }
            }
            finally { peek.Store(); }
        }
    }
}
