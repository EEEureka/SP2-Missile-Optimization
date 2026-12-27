using System.Collections.Generic;
using Assets.Scripts;
using Assets.Scripts.Craft.Parts.Modifiers.Weapons;
using Assets.Scripts.Flight;
using Assets.Scripts.Flight.Cameras;
using Assets.Scripts.Flight.Simulation;
using Unity.Mathematics;
using UnityEngine;

namespace SP2MissileSmoke
{
    // Both the flight camera and the free camera finish their zoom in LateUpdate.
    [DefaultExecutionOrder(1000)]
    internal sealed class MissileSmokeTrail : MonoBehaviour
    {
        private static readonly Dictionary<MissileScript, MissileSmokeTrail> Trails =
            new Dictionary<MissileScript, MissileSmokeTrail>();
        private static readonly SmokeHistoryBatch Histories = new SmokeHistoryBatch(SmokePuffBatch.Workers);
        private static int _batchFrame = -1;
        private int _windFrame = -1;

        private MissileScript _missile;
        private ParticleSystem _source;
        private Transform _thrustAxis;
        private Transform _visualNozzle;
        private ParticleSystemRenderer _stockFlame;
        private MachDiamondFlame _machFlame;
        private SmokeTrailHistory _history;
        private SmokeAppearance _appearance;
        private MissileSmokeMesh _mesh;
        private MissileSmokeWind _wind;
        private Light _nozzleLight;
        private float _diameter, _nozzleDiameter, _maxParticleSize, _configuredThrust;
        private float _flamePhase, _unchangedHeadingTime;
        private Vector3 _previousForward, _neutralAft, _visualBend;
        private Quaternion _neutralNozzleRotation;
        private NozzleVisualTransition _nozzleTransition;
        private bool _animatedThrustAxis, _animatedVisualNozzle;
        private bool _vectoring, _jet, _stockFlameHidden;
        private bool _running, _suppressed, _nativeEmission;

        internal static void Begin(MissileScript missile, ParticleSystem smoke, ParticleSystem fire, Transform thrustAxis)
        {
            var flight = FlightSceneScript.Instance;
            if (missile == null || smoke == null || flight == null)
                return;
            var modifier = missile.PartModifier as MissileData;
            if (modifier == null)
                return;
            if (!Trails.TryGetValue(missile, out MissileSmokeTrail trail) || trail == null)
            {
                SmokePuffBatch.Ensure(flight.gameObject);
                var owner = new GameObject("Missile smoke trail") { layer = smoke.gameObject.layer };
                owner.transform.SetParent(flight.transform, false);
                trail = owner.AddComponent<MissileSmokeTrail>();
                trail._missile = missile;
                Trails[missile] = trail;
            }
            if (trail._running && trail._source == smoke)
                return;
            trail.StopEmission();
            trail._source = smoke;
            trail._thrustAxis = thrustAxis != null ? thrustAxis : missile.transform;
            trail._visualNozzle = fire != null ? fire.transform : smoke.transform;
            trail._stockFlame = fire != null ? fire.GetComponent<ParticleSystemRenderer>() : null;
            var engine = missile.PartScript?.Part?.GetModifier<ProceduralMissileData>()?.EngineData;
            trail._vectoring = modifier.MaxThrustVectoringRate > 0f || engine?.IsThrustVectoring == true;
            trail._jet = engine?.Type == MissileEngineType.Jet;
            trail._previousForward = missile.transform.forward;
            trail._neutralAft = missile.transform.InverseTransformDirection(-trail._thrustAxis.forward);
            trail._nozzleTransition.Reset(trail._neutralAft);
            trail._neutralNozzleRotation = Quaternion.Inverse(missile.transform.rotation) * trail._visualNozzle.rotation;
            trail._animatedThrustAxis = false;
            trail._animatedVisualNozzle = false;
            trail._visualBend = Vector3.zero;
            trail._unchangedHeadingTime = 0f;
            trail._flamePhase = Mathf.Repeat(missile.GetInstanceID() * 0.173f, 2f * Mathf.PI);
            trail._diameter = MissileSmokeDiameter.GetDiameter(missile.PartScript);
            trail._nozzleDiameter = MissileSmokeDiameter.GetNozzleDiameter(fire, trail._diameter);
            trail._configuredThrust = MissileSmokeThrust.ForVisuals(modifier);
            trail._running = true;
            if (trail._configuredThrust > 0f)
            {
                trail._nozzleLight = MissileNozzleLights.Start(trail._visualNozzle, trail._thrustAxis.forward, trail._diameter);
            }
            var renderer = smoke.GetComponent<ParticleSystemRenderer>();
            if (renderer == null)
                return;
            if (trail._mesh == null)
            {
                trail._mesh = MissileSmokeMesh.Create(renderer, trail.gameObject);
                if (trail._mesh == null)
                {
                    return;
                }
                trail._history = new SmokeTrailHistory((uint)missile.GetInstanceID());
                trail._appearance = SmokeAppearance.Default;
                trail._wind = new MissileSmokeWind();
            }
            float maxSize = renderer.maxParticleSize;
            trail._maxParticleSize = math.isfinite(maxSize) && maxSize >= 0f ? maxSize : 0.5f;
            var emission = smoke.emission;
            trail._nativeEmission = emission.enabled;
            emission.enabled = false;
            trail._suppressed = true;
        }

        internal static void End(MissileScript missile)
        {
            if (Trails.TryGetValue(missile, out MissileSmokeTrail trail) && trail != null)
                trail.StopEmission();
        }

        private void RestoreEmission()
        {
            if (_suppressed && _source != null)
            {
                var emission = _source.emission;
                emission.enabled = _nativeEmission;
            }
            _suppressed = false;
        }

        private void StopEmission()
        {
            RestoreFlame();
            _stockFlame = null;
            MissileNozzleLights.Stop(_nozzleLight);
            _nozzleLight = null;
            RestoreEmission();
            _running = false;
            _source = null;
            _thrustAxis = null;
            _visualNozzle = null;
            _history?.Break();
        }

        private void RestoreFlame()
        {
            _machFlame?.Hide();
            if (_stockFlameHidden && _stockFlame != null)
                _stockFlame.forceRenderingOff = false;
            _stockFlameHidden = false;
        }

        private Vector3 ExhaustDirection(Vector3 aft, float dt)
        {
            if (!_vectoring) return aft;

            Transform body = _missile.transform;
            Vector3 requested = RequestedLocalExhaustDirection(body, body.InverseTransformDirection(aft), dt,
                out NozzleVisualSource source);
            return body.TransformDirection((Vector3)_nozzleTransition.Sample(requested, source, dt));
        }

        private Vector3 RequestedLocalExhaustDirection(Transform body, Vector3 localAft, float dt,
            out NozzleVisualSource source)
        {
            _animatedThrustAxis |= MachDiamondProfile.NativeNozzleMoved(_neutralAft, localAft);
            if (_animatedThrustAxis)
            {
                source = NozzleVisualSource.NativeThrust;
                return localAft;
            }
            if (_visualNozzle != null)
            {
                Quaternion rotation = Quaternion.Inverse(body.rotation) * _visualNozzle.rotation;
                Vector3 localVisualAft = (rotation * Quaternion.Inverse(_neutralNozzleRotation)) * _neutralAft;
                // Observe changes in the nozzle itself, not the rotation of the whole missile.
                _animatedVisualNozzle |= MachDiamondProfile.NativeNozzleMoved(_neutralAft, localVisualAft);
                if (_animatedVisualNozzle)
                {
                    source = NozzleVisualSource.NativeNozzle;
                    return localVisualAft.normalized;
                }
            }

            if (dt > 0f)
            {
                Vector3 forward = body.forward;
                // Render frames can repeat the last physics pose. Keep the last bend through a brief repeat.
                if ((forward - _previousForward).sqrMagnitude > 0.00000001f)
                {
                    float interval = dt + (_unchangedHeadingTime <= MachDiamondProfile.BendPoseHoldSeconds ? _unchangedHeadingTime : 0f);
                    Vector3 bend = MachDiamondProfile.TurnBend(_previousForward, forward, interval);
                    _visualBend = Vector3.Lerp(_visualBend, body.InverseTransformDirection(bend),
                        SmokeProfile.OneMinusExp(interval / MachDiamondProfile.BendResponseSeconds));
                    _previousForward = forward;
                    _unchangedHeadingTime = 0f;
                }
                else
                {
                    _unchangedHeadingTime += dt;
                    if (_unchangedHeadingTime > MachDiamondProfile.BendPoseHoldSeconds)
                        _visualBend *= Mathf.Exp(-dt / MachDiamondProfile.BendResponseSeconds);
                }
            }

            source = NozzleVisualSource.BodyEstimate;
            return (localAft + _visualBend).normalized;
        }

        private void UpdateFlame(Vector3 nozzle, Vector3 aft, bool customFlame, GameWorld world)
        {
            if (!customFlame || _stockFlame == null || !_stockFlame.enabled || !_stockFlame.gameObject.activeInHierarchy ||
                (!_stockFlameHidden && _stockFlame.forceRenderingOff))
            {
                RestoreFlame();
                return;
            }

            if (_machFlame == null)
                _machFlame = MachDiamondFlame.Create(transform, _stockFlame.gameObject.layer);
            if (_machFlame == null) return;

            float seaLevel = world.FloatingOriginSeaLevel ?? -world.FloatingOriginOffset.y;
            float pressureRatio = Atmosphere.SampleAltitude(nozzle.y - seaLevel).AirDensityRatio;
            float lengthPerDiameter = MachDiamondProfile.LengthPerDiameter(_configuredThrust, pressureRatio, _jet);
            float expansion = MachDiamondProfile.Expansion(pressureRatio, _jet);
            _machFlame.Draw(nozzle, aft, _missile.transform.up, _diameter, _nozzleDiameter, lengthPerDiameter,
                pressureRatio, _jet, expansion, Time.time, _flamePhase);
            _stockFlame.forceRenderingOff = true;
            _stockFlameHidden = true;
        }

        private static void AdvanceHistories(int frame, float3 origin, float dt, SmokeAppearance appearance,
            float turbulence, float wind)
        {
            _batchFrame = frame;
            try
            {
                foreach (var trail in Trails.Values)
                {
                    // Newly created, stopping or reconfigured trails keep their normal
                    // LateUpdate ordering. Unity objects are touched only on this thread.
                    if (trail == null || !trail.isActiveAndEnabled || trail._history == null ||
                        trail._history.Sections.Count == 0 || !trail._appearance.Matches(appearance) ||
                        trail._history.AdvancedFrame == frame)
                        continue;
                    if (trail._running && (trail._missile == null || !trail._missile.gameObject.activeInHierarchy ||
                        trail._source == null))
                        continue;
                    trail._wind.Queue(trail._history, dt, wind);
                    trail._windFrame = frame;
                    Histories.Add(trail._history);
                }
                MissileSmokeWind.Flush(origin);
                Histories.Run(frame, dt, turbulence, wind);
            }
            catch (System.Exception)
            {
                MissileSmokeWind.Clear();
                Histories.Clear();
            }
        }

        private void LateUpdate()
        {
            if (_running && (_missile == null || !_missile.gameObject.activeInHierarchy || _source == null))
                StopEmission();
            var world = GameWorld.Instance;
            if (world == null)
            {
                Destroy(gameObject);
                return;
            }
            float dt = PauseManager.Paused ? 0f : Time.deltaTime;
            bool ticking = dt > 0f && math.isfinite(dt);
            var visuals = MissileVisualSettings.Instance;
            bool customFlame = visuals?.CustomFlame ?? true;
            Vector3 aft = Vector3.back;
            Vector3 nozzle = Vector3.zero;
            if (_running)
            {
                nozzle = _visualNozzle != null ? _visualNozzle.position : _source.transform.position;
                Transform axis = _thrustAxis != null ? _thrustAxis : _missile.transform;
                aft = ExhaustDirection(-axis.forward, ticking ? dt : 0f);
                UpdateFlame(nozzle, aft, customFlame, world);
                if (_nozzleLight != null)
                    _nozzleLight.transform.position = nozzle + aft * Mathf.Clamp(0.5f * _diameter, 0.3f, 1.2f);
            }
            if (_history != null)
            {
#if SP2_SMOKE_MONITOR
                long historyStart = SmokeMonitor.Stamp();
#endif
                SmokeAppearance appearance = visuals?.Appearance ?? SmokeAppearance.Default;
                if (!_appearance.Matches(appearance))
                {
                    _history.ApplyAppearance(appearance);
                    _appearance = appearance;
                }
                float3 origin = world.FloatingOriginOffset;
                if (PauseManager.Paused && _running && _missile.PartScript?.Aircraft?.RemoteAircraft == true)
                    _history.ObservePausedNozzle((float3)nozzle + origin);
                if (ticking)
                {
                    float turbulence = visuals?.Turbulence ?? MissileSmokePreset.Turbulence;
                    float wind = MissileSmokePreset.WindInfluence;
                    int frame = Time.frameCount;
                    if (frame != _batchFrame && Trails.Count >= 4 && Histories.Enabled)
                        AdvanceHistories(frame, origin, dt, appearance, turbulence, wind);
                    if (_history.AdvancedFrame != frame)
                    {
                        if (_windFrame != frame)
                            _wind.Sample(_history, origin, dt, wind);
                        _history.Advance(dt, turbulence, wind, frame);
                    }
                    var modifier = _running && _missile != null ? _missile.PartModifier as MissileData : null;
                    if (_running && modifier == null)
                        StopEmission();
                    if (modifier != null && _suppressed && _nativeEmission)
                    {
                        float opacity = modifier.SmokeOpacity;
                        float scale = modifier.SmokeScale;
                        var profile = new SmokeProfile {
                            Width = _diameter * MissileSmokePreset.WidthScale,
                            MaxParticleSize = _maxParticleSize,
                            EmitterScale = math.isfinite(scale) ? math.abs(scale) : MissileSmokePreset.DefaultEmitterScale,
                            Density = MissileSmokePreset.Density *
                                (math.isfinite(opacity) ? math.saturate(opacity) : MissileSmokePreset.DefaultEmitterOpacity),
                            SegmentLength = MissileSmokePreset.SegmentLengthMeters,
                            ExhaustBaseSpeed = MissileSmokePreset.ExhaustBaseSpeed,
                            ExhaustDeceleration = MissileSmokePreset.ExhaustDeceleration,
                            ExhaustThrust = _configuredThrust,
                            AlignExhaustToNozzle = _vectoring
                        };
                        appearance.Apply(ref profile);
                        var body = _missile.PartScript?.Body?.RigidBody;
                        float3? velocity = body != null && !body.isKinematic
                            ? (float3?)body.GetPointVelocity(nozzle) : null;
                        float3 worldNozzle = (float3)nozzle + origin;
                        _history.Record(worldNozzle, aft, dt, profile, turbulence, velocity, wind);
                        if (_vectoring)
                            _history.SetNozzleGuide(worldNozzle, aft, math.clamp(5.2f * _nozzleDiameter, 0.24f, 4f));
                    }
                }
#if SP2_SMOKE_MONITOR
                SmokeMonitor.History(historyStart, _history.Sections.Count);
#endif
                var cameras = CameraManagerScript.Instance;
                float glowLength = SmokeExhaustHeat.ScaleLength(
                    MissileSmokePreset.GlowReferenceLengthMeters, _configuredThrust, _diameter);
                var camera = cameras != null ? cameras.MainCamera : null;
#if SP2_SMOKE_MONITOR
                SmokeMonitor.View(camera, origin);
#endif
                if (!SmokePuffBatch.QueueVolume(_mesh, _history, camera, origin, glowLength, gameObject.layer))
                    _mesh.Draw(_history, camera, origin, glowLength);
            }
            if (!_running && (_history == null || _history.Sections.Count == 0))
                Destroy(gameObject);
        }

        private void OnDestroy()
        {
            StopEmission();
            _mesh?.Dispose();
            _wind?.Dispose();
            if (!ReferenceEquals(_missile, null) && Trails.TryGetValue(_missile, out MissileSmokeTrail trail) &&
                ReferenceEquals(this, trail))
                Trails.Remove(_missile);
        }

        internal static void Shutdown()
        {
            MissileSmokeWind.Shutdown();
            SmokePuffBatch.Shutdown();
            foreach (MissileSmokeTrail trail in Trails.Values)
            {
                if (trail == null)
                    continue;
                trail.StopEmission();
                trail.enabled = false;
                Destroy(trail.gameObject);
            }
            Trails.Clear();
            MachDiamondFlame.ReleaseResources();
            MissileSmokeMesh.ReleaseMaterials();
        }
    }
}
