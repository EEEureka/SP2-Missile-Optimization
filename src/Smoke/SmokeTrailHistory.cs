using System.Collections.Generic;
using Unity.Mathematics;

namespace SP2MissileSmoke
{
    internal readonly struct SmokeAppearance
    {
        // Saved values stay in slider units. Only the simulation profile uses nozzle widths.
        private const float WidthsPerUnit = 2f;
        internal static readonly SmokeAppearance Default = new SmokeAppearance(
            MissileSmokePreset.FirstStageScale, MissileSmokePreset.ExpansionRate, MissileSmokePreset.LifetimeSeconds);

        internal readonly float FirstStageScale, ExpansionRate, Lifetime;

        internal SmokeAppearance(float firstStageScale, float expansionRate, float lifetime)
        {
            FirstStageScale = firstStageScale;
            ExpansionRate = expansionRate;
            Lifetime = lifetime;
        }

        internal bool Matches(SmokeAppearance other) => FirstStageScale == other.FirstStageScale &&
            ExpansionRate == other.ExpansionRate && Lifetime == other.Lifetime;

        internal void Apply(ref SmokeProfile profile)
        {
            profile.FirstStageScale = FirstStageScale * WidthsPerUnit;
            profile.ExpansionRate = ExpansionRate * WidthsPerUnit;
            profile.Lifetime = Lifetime;
        }
    }

    internal struct SmokeProfile
    {
        internal float Width, EmitterScale, ExpansionRate, Density, Lifetime, SegmentLength;
        internal float FirstStageScale, MaxParticleSize;
        internal float ExhaustBaseSpeed, ExhaustDeceleration, ExhaustThrust;
        internal bool AlignExhaustToNozzle;

        internal bool HasExhaustMotion => ExhaustBaseSpeed > 0f && ExhaustDeceleration > 0f;

        internal float PoweredExhaustSpeed
        {
            get
            {
                // Artistic response to the game's configured thrust. Use a soft knee so
                // high custom settings still give controllable lengths on screen.
                const float ReferenceGameThrust = 100000f;
                float thrust = math.isfinite(ExhaustThrust) ? math.max(0f, ExhaustThrust) : 0f;
                float strength = thrust / (ReferenceGameThrust + thrust);
                return ExhaustBaseSpeed * (1f + 1.5f * strength);
            }
        }

        internal float NozzleWidth => Width * EmitterScale;

        // Estimate the width of a developed roll once. Scaling by the current
        // radius would shift the pattern along the whole trail every frame.
        internal float VolumeRollScale()
        {
            float stop = HasExhaustMotion ? PoweredExhaustSpeed / ExhaustDeceleration : 0f;
            float radius = WidthAt(math.min(4f, Lifetime), stop) * .36f;
            return 1f / math.max(1f, radius / 9.25f);
        }

        internal float WidthAt(float age, float exhaustStopAge = 0f)
        {
            if (exhaustStopAge <= 0f)
                return NozzleWidth * (1f + ExpansionRate * ExpansionTime(age));
            float target = math.max(1f, FirstStageScale);
            if (age < exhaustStopAge)
            {
                float progress = age / exhaustStopAge;
                return NozzleWidth * math.lerp(1f, target, progress * (2f - progress));
            }

            // Ease the old curve in from rest to match the first stage's zero slope.
            const float blendTime = 0.12f;
            float elapsed = age - exhaustStopAge;
            float curveAge = elapsed < blendTime
                ? 0.5f * elapsed * elapsed / blendTime
                : elapsed - 0.5f * blendTime;
            return NozzleWidth * (target + ExpansionRate * ExpansionTime(curveAge));
        }

        internal static float ExpansionTime(float age)
        {
            // Integrate a fast initial expansion that settles to a constant fraction of the
            // selected speed. Width stays independent of how long the smoke will live.
            const float steadyRate = 0.34f;
            return steadyRate * age + (1f - steadyRate) * OneMinusExp(3f * age) / 3f;
        }

        internal static float OneMinusExp(float value) =>
            value < 0.01f ? value * (1f - 0.5f * value + value * value / 6f) : 1f - math.exp(-value);
    }

    internal sealed class SmokeTrailHistory
    {
        // Reserve headroom for bends and changes of speed at the longest supported lifetime.
        internal const int Capacity = 1024;
        internal struct Knot
        {
            internal float3 Origin, Tangent, Wind, WindOffset, Position, Pull;
            internal float3 ExhaustVelocity, TurbulenceOffset, MaterialAxis;
            internal float Age, Phase, Size, Alpha, Seed, ExhaustStopAge;
            internal float TrailDistance, EmittedAt;
            internal int Strip;
            internal uint Sequence;
            internal SmokeProfile Profile;
            internal float FlowCoordinate;
            internal uint FlowSeed;
            private int _flowPeriod;
            private float3 _previousFlow, _nextFlow;

            internal void Advance(float dt, float turbulence, float windScale)
            {
                float fromAge = Age;
                Age += dt;
                // The first eddy is already moving when smoke appears. Keep that direction
                // briefly before blending into the next part of the flow field.
                const float initialDirectionSeconds = 0.85f;
                float initialTime = math.min(Age, initialDirectionSeconds) - math.min(fromAge, initialDirectionSeconds);
                TurbulenceOffset += Pull * (turbulence * initialTime);
                AdvanceFlow(math.max(0f, fromAge - initialDirectionSeconds), math.max(0f, Age - initialDirectionSeconds),
                    turbulence, 3.6f);
                WindOffset += Wind * (windScale * dt);
                Position = Origin + WindOffset + TurbulenceOffset;
                if (ExhaustStopAge > 0f)
                {
                    // Integrate only the excess jet velocity. Ambient motion continues after it stops.
                    float jetAge = math.min(Age, ExhaustStopAge);
                    Position += ExhaustVelocity * (jetAge * (1f - 0.5f * jetAge / ExhaustStopAge));
                }
                RefreshAppearance();
            }

            internal void RefreshAppearance()
            {
                Size = Profile.WidthAt(Age, ExhaustStopAge);
                Alpha = Profile.Density * (1f - math.smoothstep(0.26f, 1f, Age / Profile.Lifetime));
            }

            private void AdvanceFlow(float start, float end, float speed, float duration)
            {
                // Blend bounded 3D velocities shared by neighboring parcels. Integrating them
                // adds new drift without applying a radius or pulling smoke back to its source.
                while (start < end)
                {
                    if (_flowPeriod == 0)
                    {
                        _flowPeriod = 1;
                        _previousFlow = Pull;
                        _nextFlow = FlowDirection(FlowCoordinate, FlowSeed, _flowPeriod);
                    }
                    float periodEnd = _flowPeriod * duration;
                    if (start >= periodEnd)
                    {
                        _previousFlow = _nextFlow;
                        _nextFlow = FlowDirection(FlowCoordinate, FlowSeed, ++_flowPeriod);
                        continue;
                    }
                    float stop = math.min(end, periodEnd);
                    float amount = duration * (SmoothIntegral((stop - periodEnd) / duration + 1f)
                        - SmoothIntegral((start - periodEnd) / duration + 1f));
                    float elapsed = stop - start;
                    TurbulenceOffset += speed * (_previousFlow * (elapsed - amount) + _nextFlow * amount);
                    start = stop;
                }
            }

            private static float SmoothIntegral(float t) => t*t*t*(1f - 0.5f*t);
        }

        // Simultaneously launched trails reach each capacity boundary together.
        // Grow in small pages, keeping existing parcels in place when the oldest expires.
        internal sealed class KnotBuffer
        {
            private const int PageSize = 32;
            private readonly Knot[][] _pages = new Knot[Capacity/PageSize][];
            private int _first;
            internal int Count { get; private set; }

            internal ref Knot this[int index]
            {
                get
                {
                    if ((uint)index >= (uint)Count) throw new System.ArgumentOutOfRangeException(nameof(index));
                    int slot = (_first+index) & (Capacity-1);
                    return ref _pages[slot/PageSize][slot % PageSize];
                }
            }

            internal void Add(in Knot knot)
            {
                int slot = (_first+Count) & (Capacity-1);
                int page = slot/PageSize;
                if (_pages[page] == null) _pages[page] = new Knot[PageSize];
                _pages[page][slot % PageSize] = knot;
                if (Count < Capacity) ++Count;
                else _first = (_first+1) & (Capacity-1);
            }

            internal void Retain(int start, int count)
            {
                _first = count == 0 ? 0 : (_first+start) & (Capacity-1);
                Count = count;
            }

            public IEnumerator<Knot> GetEnumerator()
            {
                for (int i = 0; i < Count; ++i) yield return this[i];
            }
        }

        private readonly KnotBuffer _knots = new KnotBuffer();
        internal KnotBuffer Sections => _knots;
        private readonly uint _seed;
        internal float3 VolumeReference { get; private set; }
        internal float VolumeRollScale { get; private set; } = 1f;
        private float3 _lastNozzle, _lastTangent, _lastExhaustDirection, _lastNozzleVelocity, _materialAxis;
        private float _distance, _eddyCoordinate, _untilKnot, _heldSeconds, _stripAge;
        private int _strip;
        private uint _nextSequence;
        private bool _recording;
        private bool _hasNozzleGuide;
        private Knot _nozzleGuide, _nozzleAnchor;
        internal bool HasTip { get; private set; }
        internal bool HasNozzleGuide => HasTip && _hasNozzleGuide;
        internal int AdvancedFrame { get; private set; } = -1;
        private Knot _tip;
        internal Knot Tip { get => _tip; private set => _tip = value; }
        internal int RenderCount => _knots.Count + (HasTip ? (_hasNozzleGuide ? 2 : 1) : 0);

        internal SmokeTrailHistory(uint seed) { _seed = seed; }

        internal ref readonly Knot RenderKnot(int index)
        {
            if (index < _knots.Count) return ref _knots[index];
            if (!_hasNozzleGuide) return ref _tip;
            if (index == _knots.Count) return ref _nozzleGuide;
            return ref _nozzleAnchor;
        }

        internal void SetNozzleGuide(float3 position, float3 aft, float length)
        {
            _hasNozzleGuide = HasTip && length > 0f && math.isfinite(length) && math.all(math.isfinite(position));
            if (!_hasNozzleGuide) return;

            // These two knots only shape the live rendering. Deposited smoke keeps its position and velocity.
            aft = math.normalizesafe(aft, _lastExhaustDirection);
            _nozzleAnchor = Tip;
            _nozzleAnchor.Position = position;
            _nozzleAnchor.Tangent = -aft;
            _nozzleAnchor.MaterialAxis = TransportAxis(Tip.MaterialAxis, Tip.Tangent, -aft);
            _nozzleGuide = _nozzleAnchor;
            _nozzleGuide.Position += aft * length;
            _nozzleAnchor.Sequence++;
            _nozzleAnchor.TrailDistance += length;
        }

        private const float NozzlePositionTolerance = 0.002f;

        internal void ObservePausedNozzle(float3 position)
        {
            if (_recording && math.distancesq(position, _lastNozzle) > NozzlePositionTolerance * NozzlePositionTolerance)
                Break();
        }

        internal void Break()
        {
            if (HasTip)
                Append(Tip);
            _recording = false;
            _heldSeconds = 0f;
            HasTip = false;
            _hasNozzleGuide = false;
        }

        internal void Record(float3 nozzle, float3 exhaustDirection, float dt, SmokeProfile profile, float turbulence,
            float3? pointVelocity = null, float windScale = 0f)
        {
            if (!(dt > 0f) || !math.isfinite(dt))
                return;
            if (!math.all(math.isfinite(nozzle)) || profile.Density <= 0f ||
                profile.NozzleWidth <= 0f || !math.isfinite(profile.WidthAt(profile.Lifetime)))
            {
                Break();
                return;
            }
            exhaustDirection = math.normalizesafe(exhaustDirection, new float3(0f, 0f, -1f));
            float3 delta = nozzle - _lastNozzle;
            float length = math.length(delta);
            bool hasExhaust = profile.HasExhaustMotion;
            float exhaustSpeed = hasExhaust ? profile.PoweredExhaustSpeed : 0f;
            bool velocityKnown = pointVelocity.HasValue && math.all(math.isfinite(pointVelocity.Value));
            float3 nativeVelocity = pointVelocity.GetValueOrDefault();
            float3 referenceVelocity = velocityKnown ? nativeVelocity : _lastNozzleVelocity;
            bool nozzleTurned = _recording && profile.AlignExhaustToNozzle &&
                math.dot(_lastExhaustDirection, exhaustDirection) < 0.9994f;
            // Physics and render updates need not arrive together. While a moving nozzle's
            // pose repeats, retain the interval for the next distinct pose.
            if (_recording && hasExhaust && !nozzleTurned && length <= NozzlePositionTolerance && math.lengthsq(referenceVelocity) > 1f &&
                _heldSeconds + dt <= 0.12f)
            {
                _heldSeconds += dt;
                return;
            }
            dt += _heldSeconds;
            _heldSeconds = 0f;
            if (!_recording || !math.isfinite(length) || length > math.max(200f, dt * 6000f))
            {
                Break();
                _strip++;
                if (_strip == 1)
                {
                    VolumeReference = nozzle;
                    VolumeRollScale = profile.VolumeRollScale();
                }
                _stripAge = 0f;
                _distance = 0f;
                _eddyCoordinate = 0f;
                _lastNozzle = nozzle;
                _lastTangent = -exhaustDirection;
                _materialAxis = Perpendicular(_lastTangent);
                _lastExhaustDirection = exhaustDirection;
                _lastNozzleVelocity = velocityKnown ? nativeVelocity : float3.zero;
                _untilKnot = 0f;
                _recording = true;
                float3 jet = InitialExhaustVelocity(_lastNozzleVelocity, exhaustDirection, exhaustSpeed, profile.AlignExhaustToNozzle);
                Tip = MakeKnot(nozzle, _lastTangent, 0f, profile, jet);
                HasTip = true;
                return;
            }

            if (length <= 0.0001f && !hasExhaust)
                return;
            float3 tangent = math.normalizesafe(delta, -exhaustDirection);
            _materialAxis = TransportAxis(_materialAxis, _lastTangent, tangent);
            float3 emitterVelocity = velocityKnown ? nativeVelocity :
                math.lerp(_lastNozzleVelocity, delta / dt, SmokeProfile.OneMinusExp(dt / 0.08f));
            if (hasExhaust)
            {
                // A newly estimated carry velocity must not move its parcel past the one
                // emitted before it. Bound the change in carry per travelled span.
                float3 change = emitterVelocity - _lastNozzleVelocity;
                float longestJet = exhaustSpeed + math.max(math.length(emitterVelocity), math.length(_lastNozzleVelocity));
                float carryTime = math.clamp(longestJet / profile.ExhaustDeceleration, 0.01f, profile.Lifetime);
                float maxChange = 0.55f * math.max(length, dt) / carryTime;
                emitterVelocity = _lastNozzleVelocity +
                    change * math.min(1f, maxChange / math.max(math.length(change), 0.00001f));
            }
            // A slow nozzle can still lay down a moving plume. Sample its emission in time
            // at the higher of the nozzle speed and visual exhaust speed.
            float sampleSpeed = math.max(0.001f, math.max(length / dt, exhaustSpeed));
            float spacing = math.max(1f, profile.Width * 1.4f);
            float interval = math.max(spacing / sampleSpeed, profile.Lifetime / (Capacity * 0.8f));
            float spanDistance = math.max(length, hasExhaust ? math.min(exhaustSpeed, 10f) * dt : 0f);
            if (nozzleTurned || math.dot(tangent, _lastTangent) < 0.985f)
                _untilKnot = 0f;
            _untilKnot = math.min(_untilKnot, interval);
            // Discard samples that would already have expired after a long frame.
            float first = _untilKnot;
            if (dt - first >= profile.Lifetime)
                first += (1f + math.floor((dt - profile.Lifetime - first) / interval)) * interval;
            float step = first;
            for (; step < dt; step += interval)
            {
                float fraction = step / dt;
                float3 direction = math.normalizesafe(math.lerp(_lastExhaustDirection, exhaustDirection, fraction), exhaustDirection);
                float3 velocity = math.lerp(_lastNozzleVelocity, emitterVelocity, fraction);
                float3 jet = InitialExhaustVelocity(velocity, direction, exhaustSpeed, profile.AlignExhaustToNozzle);
                Knot knot = MakeKnot(math.lerp(_lastNozzle, nozzle, fraction), tangent, spanDistance * fraction,
                    profile, jet);
                knot.EmittedAt += step;
                knot.Advance(dt - step, turbulence, windScale);
                Append(knot);
            }
            _untilKnot = step - dt;
            float3 tipJet = InitialExhaustVelocity(emitterVelocity, exhaustDirection, exhaustSpeed, profile.AlignExhaustToNozzle);
            _stripAge += dt;
            Tip = MakeKnot(nozzle, tangent, spanDistance, profile, tipJet);
            HasTip = true;
            _distance += spanDistance;
            _eddyCoordinate += spanDistance / profile.SegmentLength;
            _lastNozzle = nozzle;
            _lastTangent = tangent;
            _lastExhaustDirection = exhaustDirection;
            _lastNozzleVelocity = emitterVelocity;
        }

        private static float3 InitialExhaustVelocity(float3 velocity, float3 aft, float rearwardSpeed, bool alignToNozzle)
        {
            if (rearwardSpeed <= 0f)
                return float3.zero;

            // The plume moves in world space. Forward carry can cancel the visual jet,
            // so keep only aft carry along the nozzle and a portion of its sideways motion.
            float axialSpeed = math.dot(velocity, aft);
            float jetSpeed = rearwardSpeed + math.max(0f, axialSpeed);
            if (alignToNozzle)
                return aft * jetSpeed;
            float3 lateral = velocity - aft * axialSpeed;
            float lateralLimit = 0.5f * jetSpeed;
            lateral *= math.min(1f, lateralLimit / math.max(math.length(lateral), 0.00001f));
            return aft * jetSpeed + lateral;
        }

        private void Append(Knot knot)
        {
            knot.Sequence = _nextSequence++;
            _knots.Add(in knot);
        }

        private Knot MakeKnot(float3 origin, float3 tangent, float step, SmokeProfile profile, float3 exhaustVelocity)
        {
            float coord = _eddyCoordinate + step / profile.SegmentLength;
            uint salt = _seed + (uint)_strip * 7919u;
            float3 pull = FlowDirection(coord, salt, 0);
            float dist = _distance + step;
            float phase = 3f * math.dot(pull, new float3(0.71f, 0.32f, 0.61f));
            float stopAge = profile.HasExhaustMotion ? math.length(exhaustVelocity) / profile.ExhaustDeceleration : 0f;
            return new Knot {
                Origin = origin, Position = origin, Tangent = tangent, Strip = _strip, Sequence = _nextSequence, Profile = profile,
                ExhaustVelocity = exhaustVelocity, MaterialAxis = _materialAxis,
                ExhaustStopAge = stopAge,
                TrailDistance = dist, EmittedAt = _stripAge, FlowCoordinate = coord, FlowSeed = salt, Pull = pull, Phase = phase,
                Wind = _knots.Count > 0 ? _knots[_knots.Count - 1].Wind : float3.zero,
                Size = profile.NozzleWidth, Alpha = profile.Density,
                Seed = (math.hash(new uint2(math.asuint(dist), salt)) >> 8) * (1f / 16777216f)
            };
        }

        private static float3 Perpendicular(float3 tangent)
        {
            float3 pole = math.abs(tangent.y) < 0.92f ? new float3(0f, 1f, 0f) : new float3(1f, 0f, 0f);
            return math.normalizesafe(math.cross(pole, tangent));
        }

        internal static float3 TransportAxis(float3 axis, float3 previousTangent, float3 tangent)
        {
            float cosine = math.dot(previousTangent, tangent);
            if (cosine > -0.999f)
                axis -= math.dot(axis, tangent) / (1f + cosine) * (previousTangent + tangent);
            return math.normalizesafe(axis - tangent * math.dot(axis, tangent), Perpendicular(tangent));
        }

        private static float3 FlowDirection(float coordinate, uint salt, int period)
        {
            uint phaseSeed = salt + (uint)period * 2246822519u;
            return 0.77f * SampleFlow(coordinate, phaseSeed, salt)
                + 0.23f * SampleFlow(coordinate * 2.77f + 0.43f, phaseSeed + 137u, salt + 137u);
        }

        private static float3 SampleFlow(float coordinate, uint phaseSeed, uint spatialSeed)
        {
            int cell = (int)math.floor(coordinate);
            float lower = FlowKnot(cell, spatialSeed);
            if (coordinate < lower)
            {
                cell--;
                lower = FlowKnot(cell, spatialSeed);
            }
            float upper = FlowKnot(cell + 1, spatialSeed);
            if (coordinate > upper)
            {
                cell++;
                lower = upper;
                upper = FlowKnot(cell + 1, spatialSeed);
            }
            float blend = math.smoothstep(lower, upper, coordinate);
            return math.lerp(Direction(cell, phaseSeed), Direction(cell + 1, phaseSeed), blend);
        }

        private static float FlowKnot(int cell, uint seed)
        {
            uint hash = math.hash(new uint2((uint)cell, seed));
            return cell + ((hash >> 8) * (1f / 16777216f) - 0.5f) * 0.68f;
        }

        private static float3 Direction(int cell, uint salt)
        {
            var rng = Unity.Mathematics.Random.CreateFromIndex(math.hash(new uint2((uint)cell, salt)) % uint.MaxValue);
            return rng.NextFloat3Direction();
        }

        internal void SetWind(int index, float3 wind)
        {
            _knots[index].Wind = math.all(math.isfinite(wind)) ? wind : float3.zero;
        }

        internal void ApplyAppearance(SmokeAppearance appearance)
        {
            int live = 0;
            for (int i = 0; i < _knots.Count; i++)
            {
                ref Knot knot = ref _knots[i];
                if (knot.Age >= appearance.Lifetime)
                    continue;
                appearance.Apply(ref knot.Profile);
                knot.RefreshAppearance();
                if (live != i) _knots[live] = knot;
                ++live;
            }
            if (live < _knots.Count) _knots.Retain(0, live);

            if (HasTip)
            {
                Knot tip = Tip;
                appearance.Apply(ref tip.Profile);
                tip.RefreshAppearance();
                Tip = tip;
                if (_hasNozzleGuide)
                {
                    appearance.Apply(ref _nozzleAnchor.Profile);
                    appearance.Apply(ref _nozzleGuide.Profile);
                    _nozzleAnchor.RefreshAppearance();
                    _nozzleGuide.RefreshAppearance();
                }
            }
        }

        internal void Advance(float dt, float turbulence, float windScale, int frame = -1) =>
            AdvanceForFrame(frame, dt, turbulence, windScale);

        internal void AdvanceForFrame(int frame, float dt, float turbulence, float windScale)
        {
            if (frame >= 0 && AdvancedFrame == frame) return;
            int first = 0, live = 0;
            for (int i = 0; i < _knots.Count; i++)
            {
                ref Knot k = ref _knots[i];
                if (k.Age + dt >= k.Profile.Lifetime)
                {
                    if (i == first) ++first;
                    continue;
                }
                k.Advance(dt, turbulence, windScale);
                // Mixed lifetimes can leave a hole inside the retained range.
                if (first+live != i) _knots[first+live] = k;
                ++live;
            }
            if (live < _knots.Count) _knots.Retain(first, live);
            AdvancedFrame = frame;
        }
    }
}
