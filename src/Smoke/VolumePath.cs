using Unity.Mathematics;
using UnityEngine;
using Knot = SP2MissileSmoke.SmokeTrailHistory.Knot;

namespace SP2MissileSmoke
{
    internal sealed class VolumePath
    {
        // Keep this layout in sync with Segment in TrailIntegration.hlsl.
        internal struct Segment
        {
            internal float4 A, B;               // Centre and radius in metres
            internal float4 PlaneA, PlaneB;     // Shared end planes and distance in glow lengths
            internal float4 FlowA, FlowB;       // Advected material position in metres and age
            internal float4 Profile;            // Endpoint densities, cooling, distance from strip start
            internal float4 AxisA, AxisB;       // Cross-section axes and joint blend distances
            internal float4 Pattern;            // Two axial coordinates, strip seed, inverse roll scale
            internal float4 CloudA, CloudB;     // Air-relative metres and dispersed fraction
            internal float4 LightA, LightB;     // Nozzle light gradient per metre and illumination
        }

        private struct Node
        {
            internal float4 Body, Flow, Cloud;
            internal float3 Direction, Tangent, Axis, Plane;
            internal float Length, Alpha, GlowDistance, Station, Tag, Blend;
        }

        // There can also be a nozzle guide and a nozzle anchor. No material
        // samples are redistributed when the trail grows or a knot expires.
        private readonly Node[] _nodes = new Node[SmokeTrailHistory.Capacity + 2];
        internal readonly Segment[] Segments = new Segment[SmokeTrailHistory.Capacity + 1];

        private static float3 Seed(uint id) => math.float3(
            math.hash(new uint2(id, 7919u)) >> 8,
            math.hash(new uint2(id, 3463u)) >> 8,
            math.hash(new uint2(id, 2521u)) >> 8) * (48f / 16777216f);

        private static bool ExpandingJet(in Knot knot) =>
            knot.ExhaustStopAge > 0f && knot.Profile.ExhaustThrust > 0f && knot.Profile.FirstStageScale > 1f;

        private static float JetRadius(in Knot knot, float remaining)
        {
            // Open the powered jet quickly, with the same nozzle, final width
            // and zero end slope as WidthAt. The shared history stays unchanged.
            if (remaining <= 0f || !ExpandingJet(in knot))
                return .36f * knot.Size;
            float r = remaining / knot.ExhaustStopAge;
            float r2 = r * r;
            float opening = 1f - r2 * r2 * r;
            return .36f * knot.Profile.NozzleWidth * math.lerp(1f, knot.Profile.FirstStageScale, opening);
        }

        private static void FromKnot(in Knot knot, float3 origin, float3 reference, float3 seed, out Node node)
        {
            // The fresh jet entrains slower air. Preserve most of the distance
            // it covers even if the launcher hasn't travelled a single metre.
            float3 air = (knot.Position - reference) - knot.WindOffset;
            float3 flow = air - knot.TurbulenceOffset;
            if (knot.ExhaustStopAge > 0f)
            {
                float3 travel = knot.Position - knot.Origin - knot.WindOffset - knot.TurbulenceOffset;
                flow -= .23f * travel;
            }
            // A slow launch can spread solely through turbulent drift. Retain
            // some of that separation, then carry mature smoke with the air.
            flow += knot.TurbulenceOffset * (.62f * math.rsqrt(1f + knot.Age * knot.Age));
            // Keep the large folds tied to the original strip. Include rearward
            // travel during launch, even if the nozzle itself is stationary.
            float remaining = math.max(0f, knot.ExhaustStopAge - knot.Age);
            float jet = remaining > 0f
                ? .5f * math.length(knot.ExhaustVelocity) * remaining * remaining / knot.ExhaustStopAge : 0f;
            // The fresh material follows individual parcels. Once dispersed,
            // neighbouring parcels can drift far apart or fold back together.
            // Blend into a second field carried by the wind, with no differential
            // turbulent displacement that could stretch its texture.
            float duration = math.clamp(knot.Profile.Lifetime / 30f, .2f, 1f);
            float dispersed = math.smoothstep(5f * duration, 13f * duration, knot.Age);
            node.Body = new float4(knot.Position - origin, JetRadius(in knot, remaining));
            node.Cloud = new float4(air + seed, dispersed);
            node.Flow = new float4(flow + seed, knot.Age);
            node.Alpha = knot.Alpha;
            node.Tangent = knot.Tangent;
            node.Axis = knot.MaterialAxis;
            node.Station = knot.TrailDistance + .77f * jet;
            node.Tag = 1f + seed.x * .25f;
            node.Direction = node.Plane = float3.zero;
            node.Length = node.GlowDistance = node.Blend = 0f;
        }

        private static bool Valid(in Node point) =>
            point.Body.w > 0f && math.all(math.isfinite(point.Body)) && math.all(math.isfinite(point.Flow))
                && math.all(math.isfinite(point.Cloud)) && math.isfinite(point.Alpha) && math.isfinite(point.Station);

        // A freshly deposited knot can be closer than the fixed nozzle guide.
        // A folded span here also clips the entire next span. Shorten only
        // the volume renderer's copy, leaving the simulation untouched.
        private static bool FitGuide(SmokeTrailHistory history, ref Knot anchor, out Knot guide)
        {
            int count = history.Sections.Count;
            guide = history.RenderKnot(count);
            float length = math.distance(guide.Position, anchor.Position);
            if (count > 0)
            {
                ref readonly Knot previous = ref history.Sections[count-1];
                if (previous.Strip == guide.Strip)
                {
                    float room = math.dot(anchor.Position - previous.Position, anchor.Tangent);
                    length = math.min(length, .5f * room);
                }
            }
            if (length <= .002f) return false;
            guide.Position = anchor.Position - length * anchor.Tangent;
            anchor.TrailDistance = guide.TrailDistance + length;
            return anchor.TrailDistance > guide.TrailDistance;
        }

        internal int Build(SmokeTrailHistory history, float3 origin, float glowLength) =>
            Build(history, origin, glowLength, null, default);

        internal int Build(SmokeTrailHistory history, float3 origin, float glowLength,
            Plane[] planes, Vector4 surface, NozzleLightField nozzles = null)
        {
            if (history == null || history.RenderCount < 2 || !math.all(math.isfinite(origin))) return 0;
            int head = history.RenderCount - 1;
            Knot newer = history.RenderKnot(head);
            bool guided = history.HasNozzleGuide;
            Knot guide = default;
            if (guided && !FitGuide(history, ref newer, out guide))
            {
                --head;
                newer = history.Tip;
                guided = false;
            }
            float3 reference = history.VolumeReference;
            float3 seed = Seed(newer.FlowSeed);
            FromKnot(in newer, origin, reference, seed, out _nodes[head]);
            bool nextValid = Valid(in _nodes[head]);
            float cooling = glowLength > .001f && math.isfinite(glowLength)
                ? 1f - math.smoothstep(0f, .18f, newer.Age) : 0f;
            float distance = 0f;
            for (int i = head - 1; i >= 0; --i)
            {
                ref readonly Knot older = ref (guided && i == head-1 ? ref guide : ref history.RenderKnot(i));
                if (older.FlowSeed != newer.FlowSeed) seed = Seed(older.FlowSeed);
                ref Node point = ref _nodes[i];
                FromKnot(in older, origin, reference, seed, out point);
                bool valid = Valid(in point);
                ref Node next = ref _nodes[i+1];
                float3 delta = next.Body.xyz - point.Body.xyz;
                float length = math.length(delta);
                if (older.Strip == newer.Strip && older.Sequence + 1u == newer.Sequence &&
                    older.TrailDistance < newer.TrailDistance && length > .001f && math.isfinite(length) &&
                    valid && nextValid)
                {
                    point.Direction = delta / length;
                    point.Length = length;
                    distance += length;
                }
                else distance = float.PositiveInfinity;
                point.GlowDistance = cooling > 0f && math.isfinite(distance) ? distance / glowLength : 1f;
                nextValid = valid;
                newer.FlowSeed = older.FlowSeed;
                newer.Strip = older.Strip;
                newer.Sequence = older.Sequence;
                newer.TrailDistance = older.TrailDistance;
            }

            // The guide is a copy of the zero-age tip. Put it on the taper
            // so a new deposit cannot pinch the opening as the guide shortens.
            if (guided && head >= 2 && _nodes[head-2].Length > 0f && ExpandingJet(in guide))
            {
                ref Node shoulder = ref _nodes[head-1];
                ref Node previous = ref _nodes[head-2];
                float fraction = shoulder.Length / (shoulder.Length + previous.Length);
                shoulder.Body.w = math.lerp(_nodes[head].Body.w, previous.Body.w, fraction);
            }
            // After shutdown the exposed end has no outgoing span. Soften
            // its cut plane as the hot smoke expands away from the nozzle.
            if (!history.HasTip && head > 0 && ExpandingJet(in history.RenderKnot(head)))
            {
                ref Node cap = ref _nodes[head];
                cap.Blend = math.min(.76f * cap.Body.w, .32f * _nodes[head-1].Length)
                    * math.smoothstep(0f, .04f, cap.Flow.w);
            }

            const int blockSize = 16;
            int written = 0, lastFrame = -1;
            BlockState state = BlockState.Boundary;
            float arc = 0f;
            float4 light = default;
            for (int i = 0; i < head; ++i)
            {
                if (planes != null && i % blockSize == 0)
                    state = Classify(i, math.min(head, i+blockSize), planes, surface);
                ref Node a = ref _nodes[i];
                ref Node b = ref _nodes[i+1];
                if (a.Length == 0f) { arc = 0f; continue; }
                // Preserve the complete strip for glow distances and joint normals.
                // Only visible endpoints need a cross-section frame and GPU record.
                float station = arc;
                arc += a.Length;
                if (state == BlockState.Outside || (state == BlockState.Boundary &&
                    !Visible(a.Body, b.Body, planes, surface))) continue;
                if (lastFrame != i)
                {
                    PrepareFrame(i, head);
                    if (nozzles != null) light = nozzles.Probe(a.Body.xyz);
                }
                PrepareFrame(i+1, head);
                lastFrame = i+1;
                // A complete reversal cannot share a forward-facing plane.
                float3 planeA = math.dot(a.Plane,a.Direction) > 0f ? a.Plane : a.Direction;
                float3 planeB = math.dot(b.Plane,a.Direction) > 0f ? b.Plane : a.Direction;
                // Fill the GPU record in place to avoid clearing and
                // copying a temporary for every visible span.
                ref Segment segment = ref Segments[written++];
                segment.A = a.Body;
                segment.B = b.Body;
                segment.PlaneA = new float4(planeA, a.GlowDistance);
                segment.PlaneB = new float4(planeB, b.GlowDistance);
                segment.FlowA = a.Flow;
                segment.FlowB = b.Flow;
                segment.CloudA = a.Cloud;
                segment.CloudB = b.Cloud;
                segment.Profile = new float4(a.Alpha, b.Alpha, cooling, station);
                segment.AxisA = new float4(a.Axis, a.Blend);
                segment.AxisB = new float4(b.Axis, b.Blend);
                segment.Pattern = new float4(a.Station, b.Station, a.Tag, history.VolumeRollScale);
                // Shared endpoints must agree even across camera cuts and flame depth passes.
                segment.LightA = light;
                if (nozzles != null) light = nozzles.Probe(b.Body.xyz);
                segment.LightB = light;
            }
            return written;
        }

        private enum BlockState { Outside, Boundary, Inside }

        // Each block includes both endpoints of every span plus its largest
        // plume padding. Only boundary blocks need per-span plane tests.
        private BlockState Classify(int first, int last, Plane[] planes, Vector4 surface)
        {
            float4 lo = _nodes[first].Body, hi = lo;
            for (int i = first+1; i <= last; ++i)
            {
                float4 p = _nodes[i].Body;
                lo = math.min(lo, p);
                hi = math.max(hi, p);
            }
            float3 center = (lo.xyz + hi.xyz) * .5f;
            float3 extent = (hi.xyz - lo.xyz) * .5f + hi.w * 2.22f;
            // Keep uncertain results on the exact path, including cancellation
            // when the floating origin is far from the visible strip.
            extent += 1e-5f * math.max(1f, math.cmax(math.abs(center) + extent));
            float water = center.y * surface.y + surface.w;
            if (surface.y != 0f && water < -extent.y) return BlockState.Outside;
            bool inside = surface.y == 0f || water > extent.y;
            foreach (var plane in planes)
            {
                float3 normal = plane.normal;
                float distance = math.dot(normal, center) + plane.distance;
                float support = math.dot(math.abs(normal), extent);
                if (distance < -support) return BlockState.Outside;
                if (distance <= support) inside = false;
            }
            return inside ? BlockState.Inside : BlockState.Boundary;
        }

        private static bool Visible(float4 a, float4 b, Plane[] planes, Vector4 surface)
        {
            float pad = 2.22f * math.max(a.w, b.w);
            if (math.max(surface.y*a.y, surface.y*b.y) + surface.w + pad <= 0f) return false;
            if (planes == null) return true;
            // Build runs on worker threads. Compare the box's projected radius
            // with the signed distance using only the captured plane values.
            float3 center = (a.xyz+b.xyz)*.5f;
            float3 extent = (math.abs(b.xyz-a.xyz) + 2f * pad)*.5f;
            foreach (var plane in planes)
            {
                float3 normal = plane.normal;
                if (math.dot(normal, center) + plane.distance < -math.dot(math.abs(normal), extent))
                    return false;
            }
            return true;
        }

        private void PrepareFrame(int i, int head)
        {
            ref var node = ref _nodes[i];
            float3 incoming = i > 0 ? _nodes[i-1].Direction : float3.zero;
            node.Plane = JointNormal(i, head, incoming, node.Direction);
            node.Axis = SmokeTrailHistory.TransportAxis(node.Axis, node.Tangent, node.Plane);
            if (i > 0 && node.Length > 0f && math.dot(incoming, node.Direction) > -.9999f)
                node.Blend = math.min(.12f * node.Body.w, .32f * math.min(node.Length, _nodes[i-1].Length));
        }

        // Close to launch a single roll can cover many very short spans. A
        // sharp change of normal across one such span cuts through the cloud.
        // Average directions over a radius on each side, stopping at breaks.
        private float3 JointNormal(int i, int head, float3 incoming, float3 outgoing)
        {
            float radius = _nodes[i].Body.w * 1.6f;
            float3 sum = float3.zero;
            // Once the trail spreads out, the first span on each side often
            // covers the whole smoothing radius. Keep both weights before
            // adding the vectors to preserve rounding at shared planes.
            if (i > 0 && _nodes[i-1].Length >= radius && _nodes[i].Length >= radius)
            {
                float weight = radius * radius;
                sum += incoming * weight;
                sum += outgoing * weight;
            }
            else
            {
                for (int step = -1; step <= 1; step += 2)
                {
                    float left = radius;
                    int j = step < 0 ? i - 1 : i;
                    for (int k = 0; k < 12 && j >= 0 && j < head && left > 0f; ++k, j += step)
                    {
                        ref var span = ref _nodes[j];
                        if (span.Length == 0f) break;
                        float next = math.max(0f, left - span.Length);
                        sum += span.Direction * ((left-next)*(left+next));
                        left = next;
                    }
                }
            }
            // Match normalizesafe but defer the second normalization until
            // a degenerate sum or a tight reversal actually needs it.
            float lengthSq = math.lengthsq(sum);
            if (lengthSq > math.FLT_MIN_NORMAL)
            {
                float3 normal = sum * math.rsqrt(lengthSq);
                if (!(math.dot(normal,incoming) < 0f || math.dot(normal,outgoing) < 0f)) return normal;
            }
            return math.normalizesafe(incoming + outgoing, outgoing);
        }
    }
}
