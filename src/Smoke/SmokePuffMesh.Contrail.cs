using Unity.Mathematics;
using Knot = SP2MissileSmoke.SmokeTrailHistory.Knot;

namespace SP2MissileSmoke
{
    internal sealed partial class SmokePuffMesh
    {
        private struct ContrailSpan
        {
            internal int Start, End;
            internal float3 Tangent;
            internal float4 FlowA, FlowB;
            internal float Rotation, Pixels, MinRadius, Step, ProjectedStep, Animation;
        }

        private static float ContrailSize(in Knot a, in Knot b, float t, float seconds)
        {
            float size = math.lerp(a.Size, b.Size, t);
            float stop = math.lerp(a.ExhaustStopAge, b.ExhaustStopAge, t);
            if (!(seconds > 0f && seconds < .5f * stop) ||
                !(a.Profile.ExhaustThrust > 0f && a.Profile.FirstStageScale > 1f))
                return size;

            // Work at the sprite's age so a span crossing halfway keeps its
            // original grid and rejoins the shared width with zero added slope.
            float progress = seconds / stop;
            float opening = 1.125f * progress * (1f - math.smoothstep(0f, .5f, progress));
            return size + a.Profile.NozzleWidth * (a.Profile.FirstStageScale - 1f) * opening;
        }

        // IceClouds uses two looping veils and a wider, one-shot mist. Only the
        // faces turn towards the camera. Their centres travel with the missile history.
        private void BuildContrailPuffs()
        {
            _billboards.Clear();
            _puffGroups = 0;
            int count = _history.RenderCount;
            if (count == 0 || !(_projectionPixels > 0f)) return;
            float animation = math.sqrt(_distortion);
            var flow = new ContrailFlow();

            for (int i = 0; i < count; ++i)
            {
                ref readonly Knot a = ref _history.RenderKnot(i);
                ref readonly Knot b = ref _history.RenderKnot(math.min(i + 1, count - 1));
                bool joined = Connected(in a, in b);
                float3 start = a.Position - _origin;
                float3 delta = joined ? b.Position - a.Position : float3.zero;
                float3 center = start + .5f * delta;
                float depth = math.dot(center - _eye, _forward);
                float pixels = _orthographic ? _projectionPixels : _projectionPixels / math.max(.1f, depth);
                float size = joined ? math.max(a.Size, b.Size) : a.Size;
                float floor = SmokePuffLayout.DrawRadiusFloor(.36f * size * pixels) / pixels;
                if (!_frustum.Intersects(center, .5f * math.abs(delta) + 3f * math.max(size, floor))) continue;

                var span = new ContrailSpan {
                    Start = i, End = joined ? i + 1 : i, Pixels = pixels, MinRadius = floor, Animation = animation
                };
                if (!joined)
                {
                    // Cap each strip separately, including a stationary nozzle's first frame.
                    float2 facing = InCameraPlane(a.Tangent, _right, _up);
                    span.Tangent = a.Tangent;
                    span.Rotation = math.atan2(-facing.x, facing.y);
                    flow.Prepare(in a, in a, ref span);
                    AddContrailCloud(in a, in a, in span, 0f, a.TrailDistance, 1f);
                    continue;
                }

                float length = math.length(delta);
                if (!(length > .001f)) continue;
                span.Tangent = delta / length;
                float2 chord = InCameraPlane(OnDepthPlane(start + delta - _eye, _forward, depth)
                    - OnDepthPlane(start - _eye, _forward, depth), _right, _up);
                span.Rotation = math.atan2(-chord.x, chord.y);
                float distance = b.TrailDistance - a.TrailDistance;
                float radius = .36f * math.min(a.Size, b.Size);
                // Use a fixed grid along the emitted strip. Fade intermediate cells
                // as smoke expands so a camera move never re-rolls the texture phase.
                float spacing = math.max(.9f * radius, 1.1f / pixels);
                float step = distance * math.max(spacing / length, b.Age < SmokeLoop.OpeningSeconds ? 1f / 48f : .25f);
                // Emitted distances can be very short for a motionless launcher.
                const float units = 16f;
                var grid = new SmokePuffLayout.Grid(a.TrailDistance * units, b.TrailDistance * units, step * units);
                if (grid.First >= grid.End) continue;
                flow.Prepare(in a, in b, ref span);
                float fraction = grid.Step / (units * distance) * (2f / (1f + grid.MidpointOpacity));
                span.ProjectedStep = math.length(chord) * fraction;
                span.Step = length * fraction;
                for (int cell = grid.First; cell < grid.End; ++cell)
                {
                    float station = cell * grid.Step / units;
                    float t = math.saturate((station - a.TrailDistance) / distance);
                    AddContrailCloud(in a, in b, in span, t, station, grid.OpacityAt(cell));
                }
            }
            _puffGroups = _billboards.Count;
            _depthOrder.Sort(_billboards.Count);
        }

        // Grid steps are powers of two. Positive even/odd neighbours differ by
        // one bit, so each pair gets one Mist sprite, even on a coarser grid.
        // A station keeps its choice when the camera moves or the grid thins.
        private static bool ContrailMist(float station, uint seed) =>
            (math.countbits(math.asuint(station) ^ seed) & 1) == 0;

        private void AddContrailCloud(in Knot a, in Knot b, in ContrailSpan span, float t, float station, float weight)
        {
            float seconds = math.lerp(a.Age, b.Age, t);
            float life = math.lerp(a.Profile.Lifetime, b.Profile.Lifetime, t);
            if (!(seconds < life)) return;
            float age = seconds / life;
            float heat = _heat.At(span.Start, span.End, t);
            float radius = .36f * ContrailSize(in a, in b, t, seconds);
            float density = math.lerp(a.Alpha, b.Alpha, t) * SmokePuffLayout.ScreenCoverage(radius * span.Pixels);
            float3 center = math.lerp(a.Position, b.Position, t) - _origin;
            float far = SmokePuffLayout.FarWeight(_viewportLimit.DiameterFraction(radius, math.dot(center, _forward)),
                _lodThreshold);
            float detail = math.smoothstep(.65f, 2.6f, radius * span.Pixels) * (1f - far);
            float width = math.max(span.MinRadius, radius);
            float halfLength = math.max(1.98f * width, 1.93f * span.ProjectedStep);
            // End-on views stack many faces. Match the optical depth to the projected spacing.
            float coverage = span.Start == span.End ? .5f :
                math.min(.62f, (span.ProjectedStep + .013f * span.Step) / halfLength);
            float target = math.min(.965f, density * math.lerp(.98f, .76f, math.smoothstep(.45f, 10f, seconds)));
            float opacity = SmokePuffLayout.PuffOpacity(target, coverage * math.lerp(1.24f, .94f, detail)) * 1.1f * weight;
            if (opacity < 1f / 255f) return;

            // Mix the shared trailing zero bits before selecting a Veil row and phase.
            uint seed = math.hash(new uint2(a.FlowSeed, math.asuint(station)));
            uint hash = Unity.Mathematics.Random.CreateFromIndex(seed % uint.MaxValue).NextUInt();
            float noise = ((hash >> 8) & 255) / 255f;
            float turn = ((hash >> 16) & 255) * (2f * math.PI / 255f);
            math.sincos(turn, out float sn, out float cs);
            // Project the transported axis into this bent span's cross-section.
            float3 axis = math.lerp(a.MaterialAxis, b.MaterialAxis, t);
            float3 side = math.cross(span.Tangent, axis);
            if (math.lengthsq(side) < 1e-8f)
                side = math.cross(span.Tangent, math.abs(span.Tangent.y) < .92f ? new float3(0,1,0) : new float3(1,0,0));
            side = math.normalize(side);
            float3 across = math.cross(side, span.Tangent);
            float3 radial = across * cs + side * sn;
            float stop = math.lerp(a.ExhaustStopAge, b.ExhaustStopAge, t);
            float overlap = math.smoothstep(0f, .4f, seconds - stop);
            float tilt = 0f;
            if (overlap > 0f && span.Animation > 0f)
            {
                float strength = overlap * (1f - heat) * math.min(span.Animation, 1.2f);
                float4 curl = math.lerp(span.FlowA, span.FlowB, t) * strength;
                // Turn the cross-section without changing its radius or the sprite sizes.
                // The tangent of the half angle gives a unit rotation without a second sincos.
                float q = .66f * curl.w;
                radial += (side * cs - across * sn - q * radial) * (2f * q / (1f + q * q));
                center += math.min(radius, 24f) * (.34f * (across * curl.x + side * curl.y)
                    + .11f * span.Tangent * curl.z);
                tilt = .32f * curl.z;
            }
            float phase = math.frac((hash >> 24) / 256f + seconds * span.Animation * (.10f + .038f * noise));
            float3 core = center + radial * (radius * (.13f + .16f * noise));
            var puff = new Billboard {
                Center = core, ColumnOffset = core - center, Depth = math.dot(core, _forward), Age = age, Heat = heat,
                HalfWidth = width * math.lerp(1.34f, 1.43f + .13f * sn, detail), Radius = halfLength,
                Rotation = span.Rotation + ((noise - .5f) * .42f + tilt) * detail,
                Variant = (int)(hash & 1), LoopFrame = SmokeLoop.Frames * phase, Alpha = opacity
            };
            AddBillboard(puff, a.Profile.MaxParticleSize);

            // Keep the opening intact. As the jet slows, overlap softer outer
            // faces along the trail and limit how far a single face sticks out.
            float shell = opacity * detail * math.lerp(.22f + .13f * noise, .22f + .04f * noise, overlap);
            if (shell < 1f / 255f) return;
            float mist = math.smoothstep(4f / 30f, 18f / 30f, age);
            float offset = math.lerp(.49f + .32f * noise, .34f + .08f * noise, overlap);
            puff.Center = center - radial * (radius * offset);
            puff.ColumnOffset = puff.Center - center;
            puff.Depth = math.dot(puff.Center, _forward);
            puff.Variant ^= 1;
            puff.LoopFrame = SmokeLoop.Frames * math.frac(phase + .37f);
            float halfWidth = puff.HalfWidth;
            puff.HalfWidth = halfWidth * math.lerp(1.13f, 1.30f, overlap);
            puff.Radius = halfLength * math.lerp(.91f, 1.12f, overlap);
            puff.Alpha = shell * (1f - .6f * mist);
            if (puff.Alpha >= 1f / 255f) AddBillboard(puff, a.Profile.MaxParticleSize);
            if (shell * mist < 1f / 255f || !ContrailMist(station, a.FlowSeed)) return;
            puff.Mist = true;
            puff.HalfWidth = halfWidth * 1.65f;
            puff.Radius = halfLength * math.lerp(1.2f, 1.41f, overlap);
            puff.Alpha = shell * mist;
            AddBillboard(puff, a.Profile.MaxParticleSize);
        }
    }
}
