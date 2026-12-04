using System.Collections.Generic;
using Unity.Mathematics;

namespace SP2MissileSmoke
{
    internal sealed class SmokeExhaustHeat
    {
        // Reference values for scaling the visual glow length.
        internal const float ReferenceThrust = 20000f;
        internal const float ReferenceDiameter = 0.12f;
        private const float CoolingSeconds = 0.18f;
        private readonly List<float> _distances = new List<float>();
        private int _head;
        private float _length, _cooling;
        internal bool IsHot => _distances.Count != 0;

        internal static float ResolveThrust(float? configuredThrust)
        {
            float thrust = configuredThrust ?? ReferenceThrust;
            return math.isfinite(thrust) && thrust >= 0f ? thrust : ReferenceThrust;
        }

        internal static float ScaleLength(float referenceLength, float thrust, float diameter)
        {
            if (!(referenceLength > 0f) || !math.isfinite(referenceLength) || !(thrust > 0f) || !math.isfinite(thrust))
                return 0f;
            double diameterRatio = ReferenceDiameter / (double)MissileSmokePreset.ResolveDiameter(diameter);
            double length = referenceLength * (thrust / (double)ReferenceThrust) * diameterRatio * diameterRatio;
            return length <= float.MaxValue ? (float)length : 0f;
        }

        internal void Update(SmokeTrailHistory history, float length)
        {
            _distances.Clear();
            _length = length;
            if (length <= 0f || (!history.HasTip && history.Sections.Count == 0))
                return;

            _head = history.HasTip ? history.Sections.Count : history.Sections.Count - 1;
            var head = history.HasTip ? history.Tip : history.Sections[_head];
            _cooling = 1f - math.smoothstep(0f, CoolingSeconds, head.Age);
            if (_cooling <= 0f)
                return;

            _distances.Add(0f);
            float distance = 0f;
            var next = head;
            for (int i = _head - 1; i >= 0 && distance < length; i--)
            {
                var knot = history.Sections[i];
                if (knot.Strip != next.Strip || knot.Sequence + 1u != next.Sequence ||
                    knot.TrailDistance >= next.TrailDistance)
                    break;
                distance += math.distance(knot.Position, next.Position);
                _distances.Add(distance);
                next = knot;
            }
        }

        private float DistanceAt(int index)
        {
            int offset = _head - index;
            return (uint)offset < (uint)_distances.Count ? _distances[offset] : float.PositiveInfinity;
        }

        internal float At(int start, int end, float fraction)
        {
            float a = DistanceAt(start);
            float b = DistanceAt(end);
            if (!math.isfinite(a) || !math.isfinite(b))
                return 0f;
            return _cooling * (1f - math.smoothstep(0.12f * _length, _length, math.lerp(a, b, fraction)));
        }

        internal float Across(int start, int end)
        {
            float a = DistanceAt(start);
            float b = DistanceAt(end);
            if (!math.isfinite(a) || !math.isfinite(b))
                return 0f;
            float covered = a > b ? math.saturate((_length - b) / (a - b)) : 1f;
            return covered * At(start, end, 1f - 0.5f * covered);
        }
    }
}
