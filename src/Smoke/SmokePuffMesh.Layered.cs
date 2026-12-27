using Unity.Mathematics;
using Knot = SP2MissileSmoke.SmokeTrailHistory.Knot;

namespace SP2MissileSmoke
{
    internal sealed partial class SmokePuffMesh
    {
        // The two distance grids share the existing trajectory and wind simulation.
        // Material coordinates remain attached to a strip even as its oldest samples expire.
        private void BuildLayeredPuffs()
        {
            _billboards.Clear();
            _puffGroups = 0;
            int count = _history.RenderCount;
            if (count == 0 || !(_projectionPixels > 0f)) return;

            float shortLength = 0f, longLength = 0f;
            var last = At(_history, 0);
            for (int i = 1; i < count; i++)
            {
                var end = At(_history, i);
                if (Connected(in last, in end))
                {
                    float length = end.TrailDistance - last.TrailDistance;
                    longLength += length;
                    if (end.Age < SmokeLoop.MaxShortLife) shortLength += length;
                }
                last = end;
            }

            float shortStep = shortLength / 360f, longStep = longLength / 960f;
            var head = last;
            var next = At(_history, 0);
            for (int index = 0; index < count; index++)
            {
                var a = next;
                if (index + 1 < count) next = At(_history, index + 1);
                bool joined = Connected(in a, in next);
                var b = joined ? next : a;
                float3 start = a.Position - _origin, delta = b.Position - a.Position;
                float3 center = start + .5f * delta;
                float depth = math.dot(center - _eye, _forward);
                float pixels = _orthographic ? _projectionPixels : _projectionPixels / math.max(.1f, depth);
                float size = math.max(a.Size, b.Size);
                float minRadius = SmokePuffLayout.DrawRadiusFloor(size * pixels) / pixels;
                float padding = math.max(3f * math.max(size, minRadius), 2f * math.max(shortStep, longStep));
                if (!_frustum.Intersects(center, math.abs(delta) * .5f + padding)) continue;

                // A break can leave two fresh strips in view. Never measure an old
                // strip's opening from the next emitter position.
                if (b.Age < SmokeLoop.OpeningSeconds && head.Strip != a.Strip)
                {
                    head = a;
                    for (int j = index + 1; j < count; j++)
                    {
                        var candidate = At(_history, j);
                        if (!Connected(in head, in candidate)) break;
                        head = candidate;
                    }
                }
                float length = b.TrailDistance - a.TrailDistance;
                float3 tangent = math.normalizesafe(delta, a.Tangent);
                float2 along = InCameraPlane(tangent, _right, _up);
                float projected = math.length(along);
                float rotation = math.atan2(-along.x, along.y);
                float stretch = joined ? math.max(.5f, math.length(delta) / length) : 1f;
                float floor = SmokePuffLayout.LodRadiusFloor(in a, in b);
                float far = SmokePuffLayout.FarWeight(_viewportLimit.DiameterFraction(
                    math.max(.4f * size, floor), math.dot(center, _forward)), _lodThreshold);
                var span = new LayerSpan {
                    Start = index, End = joined ? index + 1 : index, Pixels = pixels,
                    MinRadius = minRadius, Projected = projected, Rotation = rotation,
                    Stretch = stretch, Far = far, HeadDistance = head.TrailDistance
                };
                if (b.Age < SmokeLoop.MaxShortLife)
                    AddLayer(in a, in b, in span, true, shortStep);
                if (b.EmittedAt >= SmokeLoop.LongStart)
                    AddLayer(in a, in b, in span, false, longStep);
            }
            _puffGroups = _billboards.Count;
            _depthOrder.Sort(_billboards.Count);
        }

        private struct LayerSpan
        {
            internal int Start, End;
            internal float Pixels, MinRadius, Projected, Rotation, Stretch, Far, HeadDistance;
        }

        private static bool Connected(in Knot a, in Knot b) =>
            a.Strip == b.Strip && b.Sequence == a.Sequence + 1u && b.TrailDistance > a.TrailDistance;

        private void AddLayer(in Knot a, in Knot b, in LayerSpan span, bool shortLayer, float budgetStep)
        {
            float unit = math.max(.25f, a.Profile.NozzleWidth * 2.2f);
            float size = .5f * (a.Size + b.Size);
            // Keep the core dense. As the veil expands, increase the spacing to limit transparent overdraw.
            float spread = shortLayer ? math.lerp(.18f, .49f, math.smoothstep(.06f, .20f, b.Age)) : .40f;
            float spacing = math.max(unit * (shortLayer ? 1f : 3.5f), size * spread);
            spacing = math.max(1.1f / span.Pixels, spacing * (1f + .45f * span.Far)) / span.Stretch;
            spacing = math.max(spacing, budgetStep);
            if (span.Start == span.End)
            {
                AddLayerPuff(in a, in b, in span, shortLayer, a.TrailDistance, 0f, 1f, spacing);
                return;
            }
            // Looking down a trail, the wider opening already covers adjacent
            // samples. Reduce overlap here without thinning the side silhouette.
            if (shortLayer && a.Age < SmokeLoop.OpeningSeconds)
                spacing *= 1f + 1.6f * (1f - math.smoothstep(.04f, .45f, span.Projected)) *
                    (1f - SmokeLoop.OpeningDetail(a.Age));
            var grid = new SmokePuffLayout.Grid(a.TrailDistance, b.TrailDistance, spacing);
            float projected = span.Stretch * span.Projected;
            float floor = math.max(span.MinRadius, .6f * a.Profile.NozzleWidth);
            float begin = math.max(a.TrailDistance, span.HeadDistance - 4f * spacing);
            bool fill = shortLayer && b.Age < .04f && a.Profile.HasExhaustMotion &&
                begin < b.TrailDistance && grid.Step * projected > .5f * floor;
            for (int cell = grid.First; cell < grid.End; cell++)
            {
                float distance = cell * grid.Step;
                float t = math.saturate((distance - a.TrailDistance) / (b.TrailDistance - a.TrailDistance));
                float weight = grid.OpacityAt(cell);
                // Preserve the midpoint as the base grid fades between resolutions.
                if (fill && weight < 1f && distance >= begin)
                    weight = math.max(weight, OpeningWeight(in a, in b, t, span.HeadDistance - distance,
                        grid.Step * projected, floor, spacing));
                AddLayerPuff(in a, in b, in span, shortLayer, distance, t, weight, spacing);
            }
            if (!fill) return;
            // Only fill visible gaps within four spacings of the tip. Odd
            // indices stay anchored to the same strip and never duplicate a parent.
            for (int level = 1; level <= 3; level++)
            {
                float step = grid.Step / (1 << level);
                if (step * projected <= .5f * floor) break;
                int first = (int)math.ceil(begin / step) | 1;
                int end = (int)math.ceil(b.TrailDistance / step);
                for (int cell = first; cell < end; cell += 2)
                {
                    float distance = cell * step, travel = span.HeadDistance - distance;
                    float t = math.saturate((distance - a.TrailDistance) / (b.TrailDistance - a.TrailDistance));
                    float weight = OpeningWeight(in a, in b, t, travel, step * projected, floor, spacing);
                    if (weight > .005f)
                        AddLayerPuff(in a, in b, in span, true, distance, t, weight, spacing);
                }
            }
        }

        private static float OpeningWeight(in Knot a, in Knot b, float t, float travel,
            float projectedStep, float floor, float spacing)
        {
            float seconds = math.lerp(a.Age, b.Age, t);
            float radius = SmokeLoop.OpeningRadius(seconds, travel, a.Profile.NozzleWidth, a.Profile.FirstStageScale);
            return math.smoothstep(.5f, 1f, projectedStep / math.max(floor, radius)) *
                (1f - math.smoothstep(2f, 4f, travel / spacing)) *
                (1f - math.smoothstep(.015f, .04f, seconds));
        }

        private void AddLayerPuff(in Knot a, in Knot b, in LayerSpan span, bool shortLayer,
            float distance, float t, float weight, float spacing)
        {
            if (!shortLayer && math.lerp(a.EmittedAt, b.EmittedAt, t) < SmokeLoop.LongStart) return;
            float seconds = math.lerp(a.Age, b.Age, t);
            float life = math.lerp(a.Profile.Lifetime, b.Profile.Lifetime, t);
            var pattern = new SmokeLoop.Pattern(a.FlowSeed, distance, shortLayer, life);
            if (seconds >= pattern.Life) return;
            float age = seconds / pattern.Life;
            float3 envelope = SmokeLoop.Envelope(shortLayer, age, seconds);
            float size = math.lerp(a.Size, b.Size, t);
            float heat = _heat.At(span.Start, span.End, t);
            // Keep the warm core visible while the softer veil is still fading in.
            if (shortLayer)
                envelope.z = math.max(envelope.z, .95f * heat * (1f - math.smoothstep(0f, .25f, age)));
            float coverage = SmokePuffLayout.ScreenCoverage(size * span.Pixels);
            float alpha = math.lerp(a.Profile.Density, b.Profile.Density, t) * coverage * weight * envelope.z;
            if (alpha <= 1f / 255f) return;

            // Sample in absolute space. Neither the floating origin nor a previous render offset
            // can move the field relative to neighbouring puffs.
            float3 absolute = math.lerp(a.Position, b.Position, t);
            float3 offset = SmokeLoop.Offset(absolute, shortLayer, _distortion * envelope.x, .4f * size);
            float radius = size * envelope.y * pattern.Size * (shortLayer ? .86f : 1.05f);
            float detail = 1f;
            if (seconds < SmokeLoop.OpeningSeconds)
            {
                detail = SmokeLoop.OpeningDetail(seconds);
                if (shortLayer && a.Profile.HasExhaustMotion)
                {
                    float opening = SmokeLoop.OpeningRadius(seconds, span.HeadDistance - distance,
                        a.Profile.NozzleWidth, a.Profile.FirstStageScale);
                    radius = math.lerp(math.max(radius, opening), radius, detail);
                }
            }
            float3 axis = math.lerp(a.MaterialAxis, b.MaterialAxis, t);
            float3 side = math.cross(math.lerp(a.Tangent, b.Tangent, t), axis);
            float3 scatter = (radius * detail) * (axis * pattern.Scatter.x + side * pattern.Scatter.y);
            float3 center = (absolute - _origin) + offset + scatter;
            float width = math.max(span.MinRadius, radius);
            float height = math.max(width * (1f + .85f * span.Projected),
                spacing * span.Stretch * span.Projected * 1.1f);
            // A terminal sample has no gap to bridge. Keep the young sprites
            // aligned with their segment until there is room for visible curl.
            if (detail < 1f)
                height = math.lerp(math.min(height, width * (span.Start == span.End ? 1f : 2.1f)), height, detail);
            var puff = new Billboard {
                Center = center, HalfWidth = width, Radius = height, Depth = math.dot(center, _forward),
                Age = seconds / life, Heat = heat,
                Rotation = span.Rotation + pattern.Twist * detail, LoopFrame = pattern.Frame(shortLayer, age),
                MirrorX = pattern.MirrorX, MirrorY = pattern.MirrorY
            };
            // Rows are indexed from the bottom for the CPU mesh. The top pair is dense smoke.
            float soft = shortLayer ? 1f : span.Far;
            if (soft < 1f)
            {
                puff.Variant = 3 - pattern.Variant;
                puff.Alpha = alpha * (1f - soft) * .77f;
                if (puff.Alpha > 1f / 255f) AddBillboard(puff, a.Profile.MaxParticleSize);
            }
            if (soft > 0f)
            {
                puff.Variant = 1 - pattern.Variant;
                // Reserve Mist for a stable subset of the diffuse long-lived layer.
                // The short core always samples a looping Veil in the contrail atlas.
                puff.Mist = !shortLayer && pattern.Phase < .25f;
                puff.Alpha = math.saturate(alpha * soft * (shortLayer ? 1.1f : 1f));
                if (puff.Alpha > 1f / 255f) AddBillboard(puff, a.Profile.MaxParticleSize);
            }
        }
    }
}
