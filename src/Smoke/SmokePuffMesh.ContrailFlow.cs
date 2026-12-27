using System.Runtime.CompilerServices;
using Unity.Mathematics;
using Knot = SP2MissileSmoke.SmokeTrailHistory.Knot;

namespace SP2MissileSmoke
{
    internal sealed partial class SmokePuffMesh
    {
        // Consecutive visible spans share one end. All caches are local to
        // this draw, so clipping, pausing and changing cameras need no reset.
        private struct ContrailFlow
        {
            private int _next;
            private float4 _last;
            private Layer _broad, _fine;

            internal void Prepare(in Knot a, in Knot b, ref ContrailSpan span)
            {
                if (!(span.Animation > 0f) || (a.Age <= a.ExhaustStopAge && b.Age <= b.ExhaustStopAge))
                    return;
                span.FlowA = _next == span.Start + 1 ? _last : At(in a, span.Animation);
                span.FlowB = span.Start == span.End ? span.FlowA : At(in b, span.Animation);
                _next = span.End + 1;
                _last = span.FlowB;
            }

            private float4 At(in Knot knot, float speed)
            {
                // Anchor rolls to the emitted material. The time term separates
                // parcels released while the launcher is barely moving.
                float station = knot.TrailDistance + 24f * knot.EmittedAt;
                float time = speed * knot.Age / (1f + .055f * knot.Age);
                float4 broad = _broad.At(station / 96f, time * .23f, knot.FlowSeed);
                float4 fine = _fine.At(station / 37f, time * .53f, knot.FlowSeed ^ 0x756ca9bdu);
                return math.lerp(broad, fine, .32f);
            }

            // Several consecutive knots usually occupy the same cell. Reuse
            // both axes there, and carry the right one into the next cell.
            private struct Layer
            {
                private uint _seed, _rightIndex;
                private Roll _left, _right;

                internal float4 At(float station, float turns, uint seed)
                {
                    uint cell = (uint)station;
                    if (_rightIndex != cell + 1 || _seed != seed)
                    {
                        // Right index zero means the cache is empty.
                        _left = cell != 0 && _rightIndex == cell && _seed == seed ? _right : new Roll(cell, seed);
                        _right = new Roll(cell + 1, seed);
                        _rightIndex = cell + 1;
                        _seed = seed;
                    }
                    float u = station - cell;
                    return math.lerp(_left.At(turns), _right.At(turns), u * u * (3f - 2f * u));
                }
            }

            private readonly struct Roll
            {
                private readonly float2 _axis;
                private readonly float _inverseLength, _sign, _rate, _phase;

                internal Roll(uint cell, uint seed)
                {
                    uint id = math.hash(new uint2(cell, seed));
                    uint bits = Unity.Mathematics.Random.CreateFromIndex(id % uint.MaxValue).NextUInt();
                    _axis = new float2(bits & 255, (bits >> 8) & 255) - 127.5f;
                    _inverseLength = math.rsqrt(math.lengthsq(_axis));
                    _sign = (bits & 0x80000000u) == 0 ? 1f : -1f;
                    _rate = .74f + ((bits >> 24) & 127) * (.52f / 127f);
                    _phase = ((bits >> 16) & 255) * (1f / 256f);
                }

                [MethodImpl(MethodImplOptions.AggressiveInlining)]
                internal float4 At(float turns)
                {
                    float phase = _phase + turns * _rate * _sign;
                    // Keep the original multiplication order to preserve rounding.
                    float2 lateral = _axis * (Wave(phase) * _inverseLength);
                    float axial = Wave(phase + .25f);
                    return new float4(lateral, axial, _sign * axial);
                }
            }

            // A periodic cubic with matching slopes at both joins. Adjacent
            // rolls turn at different rates without evaluating trigonometry per sprite.
            [MethodImpl(MethodImplOptions.AggressiveInlining)]
            private static float Wave(float turns)
            {
                float t = math.abs(2f * math.frac(turns) - 1f);
                return t * t * (6f - 4f * t) - 1f;
            }
        }
    }
}
