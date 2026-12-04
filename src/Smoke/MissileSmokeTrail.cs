using System.Collections.Generic;
using Assets.Scripts;
using Assets.Scripts.Craft.Parts.Modifiers.Weapons;
using Assets.Scripts.Flight;
using Assets.Scripts.Flight.Cameras;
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

        private MissileScript _missile;
        private ParticleSystem _source;
        private Transform _thrustAxis;
        private SmokeTrailHistory _history;
        private MissileSmokeMesh _mesh;
        private MissileSmokeWind _wind;
        private Light _nozzleLight;
        private float _diameter, _maxParticleSize, _configuredThrust;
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
            trail._diameter = MissileSmokeDiameter.GetDiameter(missile.PartScript);
            trail._configuredThrust = MissileSmokeThrust.ForVisuals(modifier);
            trail._running = true;
            if (trail._configuredThrust > 0f)
            {
                Transform nozzle = fire != null ? fire.transform : smoke.transform;
                trail._nozzleLight = MissileNozzleLights.Start(nozzle, trail._thrustAxis.forward, trail._diameter);
            }
            var renderer = smoke.GetComponent<ParticleSystemRenderer>();
            if (renderer == null)
                return;
            if (trail._mesh == null)
            {
                trail._mesh = MissileSmokeMesh.Create(renderer, trail.gameObject);
                if (trail._mesh == null)
                {
                    Debug.LogWarning("SP2 Missile Smoke could not load the smoke material. Using native exhaust.");
                    return;
                }
                trail._history = new SmokeTrailHistory((uint)missile.GetInstanceID());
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
            MissileNozzleLights.Stop(_nozzleLight);
            _nozzleLight = null;
            RestoreEmission();
            _running = false;
            _source = null;
            _thrustAxis = null;
            _history?.Break();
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
            if (_history != null)
            {
                float3 origin = world.FloatingOriginOffset;
                if (ticking)
                {
                    float turbulence = MissileSmokePreset.Turbulence;
                    float wind = MissileSmokePreset.WindInfluence;
                    _wind.Sample(_history, origin, dt, wind);
                    _history.Advance(dt, turbulence, wind);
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
                            ExpansionRate = MissileSmokePreset.ExpansionRate,
                            FirstStageScale = MissileSmokePreset.FirstStageScale,
                            Density = MissileSmokePreset.Density *
                                (math.isfinite(opacity) ? math.saturate(opacity) : MissileSmokePreset.DefaultEmitterOpacity),
                            Lifetime = MissileSmokePreset.LifetimeSeconds,
                            SegmentLength = MissileSmokePreset.SegmentLengthMeters,
                            ExhaustBaseSpeed = MissileSmokePreset.ExhaustBaseSpeed,
                            ExhaustDeceleration = MissileSmokePreset.ExhaustDeceleration,
                            ExhaustThrust = _configuredThrust
                        };
                        Transform axis = _thrustAxis != null ? _thrustAxis : _missile.transform;
                        Vector3 nozzle = _source.transform.position;
                        var body = _missile.PartScript?.Body?.RigidBody;
                        float3? velocity = body != null && !body.isKinematic
                            ? (float3?)body.GetPointVelocity(nozzle) : null;
                        _history.Record((float3)nozzle + origin, -(float3)axis.forward, dt, profile, turbulence, velocity, wind);
                    }
                }
                var cameras = CameraManagerScript.Instance;
                float glowLength = SmokeExhaustHeat.ScaleLength(
                    MissileSmokePreset.GlowReferenceLengthMeters, _configuredThrust, _diameter);
                _mesh.Draw(_history, cameras != null ? cameras.MainCamera : null, origin, glowLength);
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
            foreach (MissileSmokeTrail trail in Trails.Values)
            {
                if (trail == null)
                    continue;
                trail.StopEmission();
                trail.enabled = false;
                Destroy(trail.gameObject);
            }
            Trails.Clear();
            MissileSmokeMesh.ReleaseMaterials();
        }
    }
}
