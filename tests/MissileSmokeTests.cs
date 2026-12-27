using System;
using System.Collections.Generic;
using System.IO;
using Unity.Mathematics;

namespace SP2MissileSmoke
{
    internal static class MissileSmokeTests
    {
        private static readonly float3 Aft = new float3(-1f, 0f, 0f);

        private static void Check(bool passed, string message)
        {
            if (!passed) throw new Exception(message);
        }

        private static SmokeProfile Profile(float lifetime = 30f) => new SmokeProfile {
            Width = 1.2f, EmitterScale = 1f, ExpansionRate = 6f, Density = 0.92f, Lifetime = lifetime,
            SegmentLength = 173.11f, MaxParticleSize = 0.5f
        };

        private static SmokeTrailHistory Emit(int frames = 60, float fps = 60f)
        {
            var h = new SmokeTrailHistory(931);
            var profile = Profile();
            for (int i = 0; i <= frames; i++)
            {
                h.Advance(1f/fps, 5f, 0f);
                h.Record(new float3(i*900f/fps, 180f, 0f), Aft, 1f/fps, profile, 5f);
            }
            return h;
        }

        private static void CheckNozzleLight()
        {
            const float oldRangeSq = 27000f;
            float rangeSq = MissileSmokePreset.NozzleLightRangeSquared;
            Check(MissileSmokePreset.NozzleLightIntensity == 1000f &&
                math.abs(MissileSmokePreset.NozzleSmokeEnergy(0f) - 1000f / 48f) < .0001f,
                "nozzle source intensity and near-field smoke contribution");
            Check(math.abs(oldRangeSq / rangeSq - .5f) < .00001f &&
                math.abs(MissileSmokePreset.NozzleSmokeEnergy(oldRangeSq) * (oldRangeSq + 48f) - 562.5f) < .001f,
                "lamp and smoke should share half the previous distance coefficient");
            float last = MissileSmokePreset.NozzleSmokeEnergy(0f);
            for (int metres = 1; metres <= 232; metres++)
            {
                float energy = MissileSmokePreset.NozzleSmokeEnergy(metres * metres);
                Check(energy > 0f && energy < last, "nozzle lighting must fade smoothly to the new edge");
                last = energy;
            }
            Check(MissileSmokePreset.NozzleSmokeEnergy(rangeSq) == 0f &&
                MissileSmokePreset.NozzleSmokeEnergy(233f * 233f) == 0f &&
                MissileSmokePreset.NozzleSmokeEnergy(float.NaN) == 0f, "invalid or out-of-range samples stay dark");
        }

        private static void CheckPlumeWidth()
        {
            var p = Profile();
            p.Width = 4f;
            p.EmitterScale = 2f;
            Check(p.WidthAt(0f) == 8f, "craft smoke scale or nozzle width lost");
            float oneSecond = p.WidthAt(1f);
            Check(oneSecond > 2.5f * p.NozzleWidth, "fresh exhaust still looks like a thread at 30 s lifetime");
            var h = new SmokeTrailHistory(4);
            h.Record(float3.zero, Aft, 0.02f, p, 1f);
            h.Record(new float3(10f,0,0), Aft, 0.02f, p, 1f);
            Check(h.Tip.Size == p.WidthAt(0f), "nozzle discontinuity");
            float last = p.WidthAt(0f);
            for (int i = 1; i <= 300; i++)
            {
                float width = p.WidthAt(i * 0.1f);
                Check(width > last && width - last <= p.NozzleWidth * p.ExpansionRate * 0.1001f,
                    "plume stopped expanding or exceeded expansion speed");
                last = width;
            }
            Check(p.WidthAt(35f) > last, "plume width must grow past the old lifetime-based limit");
            p.Lifetime = 4f;
            Check(p.WidthAt(1f) == oneSecond, "changes to lifetime must not change the expansion speed");
            p.EmitterScale = 1f;
            Check(p.WidthAt(1f) == oneSecond * 0.5f, "authored scale must apply equally at every age");
            p.ExpansionRate = 0f;
            Check(p.WidthAt(0f) == p.WidthAt(1f) && p.WidthAt(30f) == 4f, "constant-width mode");
            p.EmitterScale = 0f;
            h.Record(new float3(20f,0,0), Aft, 0.02f, p, 1f);
            Check(!h.HasTip, "disabled craft exhaust should stop emitting");
        }

        private static void CheckFreeDrift()
        {
            var trail = Emit();
            var slow = trail.Sections[0];
            var fine = slow;
            float3 previous = slow.Position;
            float3 initialDirection = slow.Pull;
            bool turnedAcrossInitialDirection = false;
            const float speed = 5f;
            for (int i = 0; i < 780; i++)
            {
                slow.Advance(1f/30f, speed, 0f);
                for (int j = 0; j < 4; j++)
                    fine.Advance(1f/120f, speed, 0f);
                float3 movement = slow.Position - previous;
                Check(math.length(movement) <= speed/30f + 0.001f, "turbulence exceeds velocity bound");
                turnedAcrossInitialDirection |= math.dot(movement, initialDirection) < -0.005f;
                previous = slow.Position;
            }
            Check(turnedAcrossInitialDirection, "eddies never changed direction");
            Check(math.distance(slow.Position, fine.Position) < 0.02f, "different frame rates change integrated drift");
            float3 before = slow.Position;
            slow.Advance(0.1f, 0f, 0f);
            Check(math.distance(before, slow.Position) < 0.0001f, "reducing speed pulled existing smoke back");
        }

        private static void CheckExhaustMotion()
        {
            var profile = Profile();
            profile.ExhaustBaseSpeed = 100f;
            profile.ExhaustDeceleration = 100f / 0.24f;
            var trail = new SmokeTrailHistory(29);
            float3 nozzle = new float3(100f, 50f, 20f);
            const float dt = 1f / 60f;
            trail.Record(nozzle, Aft, dt, profile, 0f);
            var marker = trail.Tip;
            Check(trail.HasTip && math.distance(marker.Position, nozzle) == 0f, "active tip must anchor at the nozzle");

            marker.Advance(0.12f, 0f, 0f);
            float firstStep = math.distance(nozzle, marker.Position);
            Check(math.abs(marker.ExhaustStopAge - 0.24f) < 0.0001f &&
                math.abs(firstStep - 9f) < 0.0001f, "constant-deceleration displacement");
            float3 firstPosition = marker.Position;
            marker.Advance(0.12f, 0f, 0f);
            Check(math.abs(math.distance(firstPosition, marker.Position) - 3f) < 0.0001f,
                "the second half of the jet must travel more slowly");
            var windy = marker;
            windy.Wind = new float3(0f, 4f, 0f);
            windy.Advance(2f, 0f, 1f);
            Check(windy.Position.y > nozzle.y + 7f && math.abs(windy.Position.x - (nozzle.x - 12f)) < 0.001f,
                "old smoke must settle into wind without further rearward movement");

            for (int i = 0; i < 30; i++)
            {
                trail.Advance(dt, 0f, 0f);
                trail.Record(nozzle, Aft, dt, profile, 0f);
            }
            Check(trail.Sections.Count > 8 && trail.Sections[0].Position.x < nozzle.x - 11f,
                "stationary nozzle did not lay down a rearward plume");
            var beforeTurn = trail.Sections[0];
            float3 turnDirection = new float3(0f, 0f, -1f);
            for (int i = 0; i < 8; i++)
            {
                trail.Advance(dt, 0f, 0f);
                trail.Record(nozzle, turnDirection, dt, profile, 0f);
            }
            Check(math.distance(trail.Sections[0].ExhaustVelocity, beforeTurn.ExhaustVelocity) == 0f &&
                trail.Sections[trail.Sections.Count - 1].Position.z < nozzle.z - 0.01f, "nozzle yaw rotated existing smoke");
            int count = trail.Sections.Count;
            trail.Break();
            trail.Advance(0.12f, 0f, 0f);
            Check(!trail.HasTip && trail.Sections.Count == count + 1 &&
                trail.Sections[count].Position.z < nozzle.z - 7f, "burnout must release its last smoke parcel");

            var moving = new SmokeTrailHistory(39);
            var nozzleVelocity = new float3(0f, 50f, 0f);
            moving.Record(nozzle, Aft, dt, profile, 0f, nozzleVelocity);
            moving.Record(nozzle + new float3(0f, 3f, 0f), Aft, 0.06f, profile, 0f, nozzleVelocity);
            Check(math.distance(moving.Tip.ExhaustVelocity, new float3(-100f, 50f, 0f)) < 0.0001f,
                "initial smoke motion must inherit nozzle movement");
            var slow = moving.Tip;
            var fast = moving.Tip;
            for (int i = 0; i < 30; i++) slow.Advance(1f/30f, 0f, 0f);
            for (int i = 0; i < 120; i++) fast.Advance(1f/120f, 0f, 0f);
            Check(math.distance(slow.Position, fast.Position) < 0.0001f, "jet displacement changed with frame rate");

            profile.ExhaustBaseSpeed = 0f;
            var disabled = new SmokeTrailHistory(29);
            disabled.Record(nozzle, Aft, dt, profile, 0f);
            disabled.Record(nozzle, Aft, dt, profile, 0f);
            Check(disabled.Sections.Count == 0 && math.lengthsq(disabled.Tip.ExhaustVelocity) == 0f,
                "zero exhaust distance must disable movement and stationary jet sampling");
        }

        private static void CheckViewportLimit()
        {
            // With a 90 degree vertical FOV, a 10 m radius at 20 m fills half the viewport.
            var perspective = new SmokePuffLayout.ViewportLimit(1f, 30f, false);
            Check(perspective.MaxRadius(50f, Profile().MaxParticleSize) == 10f, "perspective limit must use camera-relative depth");
            Check(perspective.MaxRadius(50f, 0.25f) == 5f, "source-specific particle limit lost");
            Check(perspective.MaxRadius(50f, 0f) == 0f && perspective.MaxRadius(25f, 0.5f) == 0f,
                "zero-size source or particle behind the perspective camera");
            var zoom = new SmokePuffLayout.ViewportLimit(4f, 30f, false);
            Check(zoom.MaxRadius(50f, 0.5f) == 2.5f, "zoom must reduce the world-space radius limit");
            var ortho = new SmokePuffLayout.ViewportLimit(-0.25f, 30f, true);
            Check(ortho.MaxRadius(10f, 0.5f) == 2f && ortho.MaxRadius(500f, 0.5f) == 2f,
                "orthographic limit depends on depth or projection sign");
            Check(perspective.DiameterFraction(0.1f, 50f) == 0.005f &&
                zoom.DiameterFraction(0.1f, 50f) == 0.02f, "zoom at fixed camera position changes viewport share");
            Check(ortho.DiameterFraction(0.1f, 10f) == ortho.DiameterFraction(0.1f, 500f),
                "orthographic puff share should ignore distance");
        }

        private static void CheckCameraBudget()
        {
            var budget = new SmokePuffBudget();
            var grid = new SmokePuffLayout.Grid(100.25f, 3500.25f, 1f);
            foreach (float eye in new[] { -5f, 1380.375f, 5200f })
            {
                budget.Clear();
                // A long span crosses the camera. A merged strip and a disconnected
                // puff compete for the same slots as the individual grid samples.
                budget.Grid(0, grid, 100.25f, 3500.25f, new float3(-eye, 0, 0), new float3(3400, 0, 0));
                budget.Point(-1, new float3(0, 0.1f, 0));
                budget.Point(1, new float3(0, 7.7f, 0));
                budget.Begin();
                var expected = new float[grid.End - grid.First + 2];
                for (int i = grid.First; i < grid.End; i++)
                    expected[i - grid.First] = math.abs(i * grid.Step - 100.25f - eye);
                expected[expected.Length - 2] = 0.1f;
                expected[expected.Length - 1] = 7.7f;
                Array.Sort(expected);
                for (int rank = 0; rank < SmokePuffLayout.SectionBudget; rank++)
                {
                    budget.TakeNearest(out int source, out int cell);
                    float distance = source == 0 ? math.abs(cell * grid.Step - 100.25f - eye) : source == -1 ? 0.1f : 7.7f;
                    Check(math.abs(distance - expected[rank]) < 0.001f, "budget did not select the nearest group");
                }
            }
            float previous = 1f;
            for (int rank = 0; rank < SmokePuffLayout.SectionBudget; rank++)
            {
                float weight = SmokePuffBudget.Opacity(rank);
                Check(rank > SmokePuffBudget.FadeStart || weight == 1f, "near puff lost density");
                Check(weight <= previous && previous - weight < 0.02f, "far budget fade jumped");
                previous = weight;
            }
            Check(previous == 0f, "last budget slot must already be transparent");
            budget.Clear();
            budget.Grid(5, grid, 100.25f, 3500.25f, new float3(30f, 0f, 0f), new float3(3400f, 0f, 0f),
                prioritizeLast: true);
            budget.Begin();
            budget.TakeNearest(out var tipSource, out var tipCell);
            Check(tipSource == 5 && tipCell == grid.End - 1, "active nozzle lost its adjoining cell");
            for (int i = grid.First; i < grid.End - 1; i++)
            {
                budget.TakeNearest(out var source, out var cell);
                Check(source == 5 && cell == i, "reserved cell duplicated or changed the order of the other cells");
            }
        }

        private static void CheckPausedRemoteNozzle()
        {
            var trail = Emit();
            var tip = trail.Tip;
            int count = trail.Sections.Count;
            trail.ObservePausedNozzle(tip.Position);
            Check(trail.HasTip && trail.Sections.Count == count, "An unchanged paused pose keeps the live tip");
            float3 corrected = tip.Position + new float3(18f, 0f, 0f);
            trail.ObservePausedNozzle(corrected);
            trail.ObservePausedNozzle(corrected);
            Check(!trail.HasTip && trail.Sections.Count == count + 1, "Pause correction closes the old strip once");
            trail.Record(corrected, Aft, 0.02f, Profile(), 0f);
            Check(trail.HasTip && trail.Tip.Strip != tip.Strip && trail.Sections.Count == count + 1 &&
                math.distance(trail.Tip.Position, corrected) < 0.001f, "Resume starts at the corrected nozzle without filling the gap");
        }

        private static void CheckSmokeDepthOrder()
        {
            var order = new SmokeDepthOrder();
            var random = new Unity.Mathematics.Random(329u);
            float[] edgeCases = { 0f, -0f, float.NaN, float.PositiveInfinity, float.NegativeInfinity,
                -12f, -1f, 8f, -12f, 8f, float.NaN };
            foreach (int count in new[] { 0, 1, 11, 4097, 17, 2048, 1023, 1024, 21034 })
            {
                var depths = new float[count];
                var expected = new int[count];
                for (int i = 0; i < count; i++)
                {
                    depths[i] = i < edgeCases.Length ? edgeCases[i] : random.NextInt(-90, 90);
                    expected[i] = i;
                    order.Add(i, depths[i]);
                }
                Array.Sort(expected, (a, b) => {
                    int depth = depths[b].CompareTo(depths[a]);
                    return depth != 0 ? depth : a.CompareTo(b);
                });
                order.Sort(count);
                for (int i = 0; i < count; i++)
                    Check(order[i] == expected[i], "smoke transparency order changed");
                for (int i = 0; i < count; i++) order.Add(i, depths[i]);
                order.SortSequential(count);
                for (int i = 0; i < count; i++)
                    Check(order[i] == expected[i], "volume sort changed depth or tie order");
            }
        }

        private static void CheckCrossingSmoke()
        {
            var merge = new SmokeDepthMerge();
            var random = new Unity.Mathematics.Random(7251u);
            void CheckOrder(float[][] depths, int direction)
            {
                var expected = new List<(float depth, int source, int index)>();
                var streams = new SmokeDepthOrder[depths.Length];
                for (int s = 0; s < depths.Length; s++)
                {
                    var order = streams[s] = new SmokeDepthOrder();
                    for (int i = 0; i < depths[s].Length; i++)
                    {
                        float depth = direction * depths[s][i];
                        expected.Add((depth, s, i));
                        order.Add(i, depth);
                    }
                    order.Sort(depths[s].Length);
                    merge.Add(order, depths[s].Length, s);
                }
                expected.Sort((a, b) => {
                    int depth = b.depth.CompareTo(a.depth);
                    if (depth != 0) return depth;
                    return a.source == b.source ? a.index.CompareTo(b.index) : a.source.CompareTo(b.source);
                });
                int seen = 0;
                while (merge.Next(out int s, out int rank))
                {
                    var item = expected[seen++];
                    Check(item.source == s && item.index == streams[s][rank], "Crossing trail or flame sorted out of order");
                }
                Check(seen == expected.Count, "Lost a puff or flame during the depth merge");
            }

            // A bent trail crosses two flames. The last stream represents flame centers.
            var crossing = new[] { new[] { 90f, 15f, 50f }, new[] { 55f, 70f, 20f }, new[] { 50f, 25f } };
            CheckOrder(crossing, 1);
            CheckOrder(crossing, -1);
            var many = new float[31][];
            for (int s = 0; s < many.Length; s++)
            {
                many[s] = new float[s == 30 ? 30 : s * 55];
                for (int i = 0; i < many[s].Length; i++) many[s][i] = random.NextInt(-3000, 3000);
            }
            CheckOrder(many, 1);
            CheckOrder(many, -1);
            var partial = new SmokeDepthOrder();
            partial.Add(0, 15f);
            merge.Add(partial, 1, 3);
            merge.Clear();
            CheckOrder(new[] { Array.Empty<float>() }, 1);
            Check(!SmokeLayerQuality.CanCompositeLast(120f, 50f) && !SmokeLayerQuality.CanCompositeLast(50f, 50f),
                "Deferred smoke would hide a foreground flame");
            Check(SmokeLayerQuality.CanCompositeLast(20f, 50f) &&
                SmokeLayerQuality.CanCompositeLast(120f, float.PositiveInfinity), "Lost foreground smoke optimization");
            for (int slot = 0; slot < SmokeLayerQuality.MaxFlameSlots; slot++)
            {
                int behind = SmokeLayerQuality.SmokeQueue(slot), flame = behind + 1;
                int front = SmokeLayerQuality.SmokeQueue(slot + 1);
                Check(3000 <= behind && flame < front && front < 4000, "Smoke and flame queues overlap");
            }
            Console.WriteLine("PASS crossing smoke, camera reversal, overlap with flame centers and late compositing");
        }

        private static void CheckCloseUpCoverage()
        {
            float high = SmokeLayerQuality.SampleScale(VolumeQuality.High);
            float balanced = SmokeLayerQuality.SampleScale(VolumeQuality.Balanced);
            float performance = SmokeLayerQuality.SampleScale(VolumeQuality.Performance);
            Check(high == 1f && high > balanced && balanced > performance && performance > 0f,
                "Volume quality must decrease depth sampling without disabling smoke");
            foreach (float divisor in new[] { 2f, 2.5f, 3f, 4f })
            {
                float mid = SmokeLayerQuality.LayerDivisor(VolumeQuality.Balanced, divisor);
                float low = SmokeLayerQuality.LayerDivisor(VolumeQuality.Performance, divisor);
                Check(SmokeLayerQuality.LayerDivisor(VolumeQuality.High, divisor) == divisor &&
                    divisor < mid && mid < low && low <= 6f, "Invalid smoke layer scaling");
            }
            Check(SmokeLayerQuality.LayerDivisor(VolumeQuality.Performance, 1f) == 1f,
                "Do not downsample direct layers");
            const int pixels = 2560 * 1600;
            Check(SmokeLayerQuality.NeedsTiles(3900, 1.1f, pixels, false) &&
                SmokeLayerQuality.NeedsTiles(3900, .8f, pixels, true) &&
                !SmokeLayerQuality.NeedsTiles(3900, .8f, pixels, false),
                "Whole trails must use local flame masks with hysteresis");
            Check(!SmokeLayerQuality.NeedsTiles(30000, 1.1f, pixels, false) &&
                !SmokeLayerQuality.NeedsTiles(3900, 1.1f, 800*600, false) &&
                !SmokeLayerQuality.NeedsTiles(320, 3.9f, pixels, false) &&
                SmokeLayerQuality.NeedsTiles(320, 3.1f, pixels, true),
                "Keep the normal tile threshold on small views, short trails and distant strands");
            bool Layer(float diameter, int count, bool wasActive)
            {
                float area = 0f;
                for (int i = 0; i < count; ++i)
                    if (SmokeLayerQuality.NeedsCloseUp(diameter, ref area, wasActive)) return true;
                return false;
            }
            Check(!Layer(30f, 2000, true), "Distant strands must stay at native resolution");
            Check(Layer(481f, 1, false), "A single large span must still trigger close-up mode");
            Check(Layer(65f, 90, false), "Overlapping medium spans did not trigger close-up mode");
            Check(!Layer(55f, 90, false) && Layer(55f, 90, true) && !Layer(45f, 90, true),
                "Zooming near the threshold should not toggle the layer every frame");
            Console.WriteLine("PASS projected smoke area, distant strands and zoom hysteresis");
        }

        private static void CheckSmokeFrustum()
        {
            var frustum = new SmokeFrustum();
            var normals = new[] { new float3(1,0,1), new float3(-1,0,1), new float3(0,2,1),
                new float3(0,-2,1), new float3(0,0,1), new float3(0,0,-1) };
            float[] distances = { 0f, 0f, 0f, 0f, -1f, 100f };
            for (int i = 0; i < normals.Length; i++)
                frustum.SetPlane(i, normals[i], distances[i]);
            Check(frustum.Intersects(float3.zero, new float3(1f)), "near plane tangent rejected");
            Check(!frustum.Intersects(new float3(0, 0, 102), new float3(1f)), "far plane ignored");
            var random = new Unity.Mathematics.Random(497u);
            for (int i = 0; i < 4096; i++)
            {
                float3 center = random.NextInt3(-120, 121);
                float3 extents = random.NextInt3(0, 25);
                bool visible = true;
                for (int plane = 0; plane < normals.Length; plane++)
                {
                    bool anyInside = false;
                    for (int corner = 0; corner < 8; corner++)
                    {
                        float3 sign = new float3((corner & 1) == 0 ? -1 : 1, (corner & 2) == 0 ? -1 : 1,
                            (corner & 4) == 0 ? -1 : 1);
                        anyInside |= math.dot(center + sign * extents, normals[plane]) + distances[plane] >= 0f;
                    }
                    visible &= anyInside;
                }
                Check(frustum.Intersects(center, extents) == visible, "smoke box visibility changed");
            }
        }

        private static void CheckLayeredSmoke()
        {
            Check(SmokeLoop.Columns == SmokeLoop.Frames + 1 && SmokeLoop.Rows == 4, "loop guard column lost");
            Check(SmokeLoop.OpeningDetail(0f) == 0f && SmokeLoop.OpeningDetail(.035f) == 0f &&
                SmokeLoop.OpeningDetail(.2f) == 1f && SmokeLoop.OpeningDetail(1f) == 1f,
                "initial sprites must align first and regain full variation by 0.2 s");
            foreach (float width in new[] { .16f, .447f, 1.5f })
            foreach (float scale in new[] { 1f, 8f, 32f })
            {
                float initial = SmokeLoop.OpeningRadius(0f, 0f, width, scale);
                float limit = SmokeLoop.OpeningRadius(.2f, 0f, width, scale);
                Check(initial > 0f && initial <= width && limit <= width * scale, "opening outside size profile");
                float previous = initial;
                for (int ms = 1; ms <= 200; ms++)
                {
                    float radius = SmokeLoop.OpeningRadius(.001f * ms, ms * width, width, scale);
                    Check(radius >= previous && radius <= limit, "opening shrank or overshot");
                    previous = radius;
                }
                Check(SmokeLoop.OpeningRadius(0f, 10f * width * scale, width, scale) == limit &&
                    SmokeLoop.OpeningRadius(.14f, 0f, width, scale) == limit, "time or distance ramp missing");
                Check(scale == 1f ? initial == limit :
                    SmokeLoop.OpeningRadius(.035f, 0f, width, scale) > .5f * (initial + limit),
                    "slow opening or expansion enabled at unit scale");
            }
            for (int i = 0; i < 256; ++i)
            {
                bool veil = (i & 1) != 0;
                var pattern = new SmokeLoop.Pattern(675u, i * .5f, veil, 10f);
                var again = new SmokeLoop.Pattern(675u, i * .5f, veil, 10f);
                Check(pattern.Variant == again.Variant && pattern.Phase == again.Phase &&
                    pattern.MirrorX == again.MirrorX && pattern.MirrorY == again.MirrorY &&
                    math.all(pattern.Scatter == again.Scatter), "loop appearance drifted across frames");
                Check(veil ? pattern.Life >= .7f && pattern.Life <= .8f && !pattern.MirrorY :
                    pattern.Life == 10f, "incorrect smoke layer lifetime or mirror");
                float last = pattern.Frame(veil, 0f);
                float travel = 0f, lastRadius = 0f;
                for (int step = 1; step <= 200; step++)
                {
                    float age = step / 200f;
                    float frame = pattern.Frame(veil, age);
                    float delta = frame - last;
                    if (delta < 0) delta += SmokeLoop.Frames;
                    Check(frame >= 0f && frame < SmokeLoop.Frames && delta < 1f, "loop jumped or crossed rows");
                    travel += delta;
                    last = frame;
                    float3 curve = SmokeLoop.Envelope(veil, age, age * pattern.Life);
                    Check(math.all(curve >= 0f) && math.all(curve <= 1f) && curve.y >= lastRadius, "invalid smoke envelope");
                    lastRadius = curve.y;
                    if (step == 200) Check(curve.z == 0f, "layer did not fade out");
                }
                Check(math.abs(travel - pattern.Rate * SmokeLoop.Frames) < .001f, "wrong sequence playback rate");
            }
            var location = new float3(235, 31, -792);
            float3 a = SmokeLoop.Offset(location, false, 1f, 3f);
            float3 b = SmokeLoop.Offset(location + .01f, false, 1f, 3f);
            Check(math.length(a) > .01f && math.length(a) < 3.001f && math.distance(a, b) < .1f,
                "shared smoke distortion is discontinuous or excessive");
            Check(math.all(SmokeLoop.Offset(location, true, 0f, 3f) == float3.zero), "zero turbulence moved smoke");
            Check(SmokeLoop.Envelope(false, .02f, .6f).z == 1f, "gap before the long layer reaches full density");

            foreach (int fps in new[] { 30, 60, 120 })
            {
                var history = Emit(fps, fps);
                int delayed = 0;
                foreach (var k in history.Sections)
                {
                    if (k.EmittedAt < SmokeLoop.LongStart) delayed++;
                    Check(math.abs(k.EmittedAt + k.Age - 1f) < .0001f, "layer birth drift across frames");
                }
                Check(delayed > 0 && delayed < history.Sections.Count, "long layer did not start after short layer");
                history.Record(new float3(9000f,0,0), Aft, 1f/fps, Profile(), 1f);
                Check(history.Tip.EmittedAt == 0f && history.Tip.TrailDistance == 0f, "new strip carried old layer phase");
            }
        }

        private static void CheckHistoryBatch(int workers)
        {
            const int count = 24;
            var batch = new SmokeHistoryBatch(workers);
            var serial = new SmokeTrailHistory[count];
            var parallel = new SmokeTrailHistory[count];
            for (int i = 0; i < count; i++)
            {
                serial[i] = Emit(240 + i);
                parallel[i] = Emit(240 + i);
            }
            var profile = Profile();
            var change = new SmokeAppearance(12f, 5f, 2.5f);
            for (int frame = 1; frame <= 88; frame++)
            {
                float dt = frame == 10 ? 0f : (frame % 3 == 0 ? .14f : .018f);
                if (frame == 25) change.Apply(ref profile);
                for (int i = 0; i < count; i++)
                {
                    var a = serial[i];
                    var b = parallel[i];
                    if (frame == 25) { a.ApplyAppearance(change); b.ApplyAppearance(change); }
                    if (frame == 33 && i % 2 == 0) { a.Break(); b.Break(); }
                    if (dt == 0f) continue;
                    if (a.Sections.Count != 0)
                    {
                        var wind = new float3(frame * .03f, i * .2f, -.7f);
                        a.SetWind(0, wind);
                        b.SetWind(0, wind);
                    }
                    a.Advance(dt, 12.01f, 1.01f);
                    if (frame == 1 || i != 0) batch.Add(b);
                }
                if (frame == 1)
                    Check(serial[0].Sections.Count * count >= 2048, "test requires a large batch");
                if (dt != 0f) batch.Run(frame, dt, 12.01f, 1.01f);
                for (int i = 0; i < count; i++)
                {
                    var a = serial[i];
                    var b = parallel[i];
                    if (dt != 0f)
                    {
                        // Also exercise a late arrival and a repeated update in the same frame.
                        b.Advance(dt, 12.01f, 1.01f, frame);
                        Check(b.AdvancedFrame == frame, "missing completion frame");
                        if (frame < 33 || i % 2 != 0)
                        {
                            var tip = new float3(3600f + 15f * (frame + i), 180f, i * .1f);
                            a.Record(tip, Aft, dt, profile, 12.01f);
                            b.Record(tip, Aft, dt, profile, 12.01f);
                        }
                    }
                    else Check(b.AdvancedFrame != frame, "history advanced during pause");
                    Check(a.RenderCount == b.RenderCount, "batch changed point count");
                    for (int j = 0; j < a.RenderCount; j++)
                    {
                        var x = a.RenderKnot(j);
                        var y = b.RenderKnot(j);
                        Check(x.Sequence == y.Sequence && x.Age == y.Age && x.Size == y.Size && x.Alpha == y.Alpha &&
                            math.all(x.Position == y.Position) && math.all(x.TurbulenceOffset == y.TurbulenceOffset),
                            "batch changed trail history");
                    }
                }
            }
            Check(parallel[0].Sections.Count == 0, "expired trail stayed in batch");
        }

        private static void CheckGradient(float3 point)
        {
            noise.snoise(point, out float3 expected);
            var actual = SmokeGradient.At(point);
            if (!math.all(math.asuint(expected) == math.asuint(actual)))
                throw new Exception($"Smoke gradient mismatch at {point}: {actual} vs {expected}");
        }

        private static void CheckGradientField()
        {
            var rng = new Unity.Mathematics.Random(71259u);
            for (int i = -600; i <= 600; i++)
            {
                CheckGradient(new float3(i, i, i));
                CheckGradient(new float3(-i, i, 0));
                CheckGradient(new float3(i / 6f, 0, i / 6f));
            }
            for (int i = 0; i < 100000; i++)
                CheckGradient(rng.NextFloat3(-1f, 1f) * (i % 2 == 0 ? 25000f : 12f));
        }

        public static void Main(string[] args)
        {
            CheckGradientField();
            Console.WriteLine("PASS smoke gradient bitwise equivalence at 103603 positions");
            CheckHistoryBatch(1);
            CheckHistoryBatch(8);
            Console.WriteLine("PASS serial and parallel histories, frame guards, pause, wind, live changes and expiry");
            CheckLayeredSmoke();
            Console.WriteLine("PASS layered smoke timing, loop interpolation, distortion and strip resets");
            CheckSmokeDepthOrder();
            CheckCrossingSmoke();
            CheckCloseUpCoverage();
            CheckSmokeFrustum();
            CheckHotExhaust();
            CheckNozzleLight();
            Console.WriteLine("PASS nozzle intensity, distance fade and smoke cutoff");
            CheckCameraBudget();
            CheckViewportLimit();
            CheckPuffDensity();
            CheckFarSmokeLod();
            CheckFormingSmokeLod();
            CheckPuffAgeThinning();
            CheckPlumeWidth();
            CheckFreeDrift();
            CheckExhaustMotion();
            CheckVectorNozzleSmoke();
            CheckNozzleStartTransition();
            CheckThrustLinkedExhaust();
            CheckImmediateAmbientMotion();
            CheckAsynchronousNozzleSamples();
            CheckPausedRemoteNozzle();
            CheckTwoStageExpansion();
            CheckExpansionUnits();
            CheckAppearanceChanges();
            Console.WriteLine("PASS doubled smoke expansion units, opening width, LOD and live appearance changes");
            CheckMachDiamondProfile();
            if (args.Length > 0) WriteNozzleTransitionCsv(args[0]);
            var sampleTrail = Emit();
            Check(sampleTrail.HasTip && sampleTrail.Sections.Count > 20, "missing distance samples");
            Check(sampleTrail.Tip.Position.x == 900f, "head detached from nozzle");
            var first = sampleTrail.Sections[0];
            var second = sampleTrail.Sections[1];
            Check(math.distance(first.Pull, second.Pull) < 0.4f, "neighboring smoke parcels disagree");

            var fresh = sampleTrail.Tip;
            float3 previous = fresh.Position;
            for (int i = 0; i < 48; i++)
            {
                fresh.Advance(1f/60f, 5f, 0f);
                float3 next = fresh.Position;
                Check(math.dot(fresh.Pull, next-previous) > 0f, "short-term stretch reversed in still air");
                previous = next;
            }
            var moving = Emit();
            var still = Emit();
            for (int i = 0; i < moving.Sections.Count; i++)
                moving.SetWind(i, new float3(0, 0, 5f));
            moving.Advance(1f, 5f, 1f);
            still.Advance(1f, 5f, 0f);
            Check(math.distance(moving.Sections[0].Position - still.Sections[0].Position, new float3(0,0,5f)) < 0.001f,
                "wind should advect the plume independently");
            float3 tipPosition = sampleTrail.Tip.Position;
            sampleTrail.Break();
            Check(math.distance(sampleTrail.Sections[sampleTrail.Sections.Count-1].Position, tipPosition) < 0.001f,
                "last emitted smoke must survive cutoff");
            Check(!sampleTrail.HasTip, "burnout still draws a nozzle");
            sampleTrail.Advance(14f, 5f, 0f);
            Check(sampleTrail.Sections.Count > 0 && sampleTrail.Sections[0].Alpha < first.Alpha, "old smoke lifetime or fade");
            sampleTrail.Advance(31f, 5f, 0f);
            Check(sampleTrail.Sections.Count == 0, "expired smoke kept alive");

            var h = Emit(3600);
            Check(h.Sections.Count <= SmokeTrailHistory.Capacity && h.Sections[0].Age > 29f, "capacity cuts off normal lifetime");
            int strip = h.Tip.Strip;
            var p = Profile();
            h.Record(new float3(-1000,0,0), Aft, 1f/60f, p, 5f);
            h.Record(new float3(-990,0,0), Aft, 1f/60f, p, 5f);
            Check(h.Tip.Strip != strip, "teleport bridged");
            strip = h.Tip.Strip;
            h.Break();
            h.Record(new float3(1,2,3), Aft, 1f/60f, p, 5f);
            h.Record(new float3(4,2,3), Aft, 1f/60f, p, 5f);
            Check(h.Tip.Strip != strip, "restart bridged two strips");
            p.Density = 0f;
            h.Record(new float3(8,2,3), Aft, 1f/60f, p, 5f);
            Check(!h.HasTip, "zero density still emits");
            var slow = Emit(30, 30);
            var fast = Emit(120, 120);
            Check(math.abs(slow.Sections.Count-fast.Sections.Count) <= 1 &&
                math.distance(slow.Sections[0].Position,fast.Sections[0].Position) < 0.02f, "frame rate changed path");
            Console.WriteLine("PASS smoke expansion, vector nozzle emission, ambient motion, strip LOD, burnout, capacity, paused remote pose corrections and Mach diamond profile");
        }

        private static void CheckHotExhaust()
        {
            Check(SmokeExhaustHeat.ResolveThrust(null) == 20000f &&
                SmokeExhaustHeat.ResolveThrust(float.NaN) == 20000f &&
                SmokeExhaustHeat.ResolveThrust(-1f) == 20000f &&
                SmokeExhaustHeat.ResolveThrust(0f) == 0f &&
                SmokeExhaustHeat.ResolveThrust(90427.82f) == 90427.82f,
                "visual thrust defaults must preserve provided forces and explicit zero");
            Check(SmokeExhaustHeat.ScaleLength(50f, 20000f, 0.12f) == 50f &&
                SmokeExhaustHeat.ScaleLength(50f, 40000f, 0.12f) == 100f &&
                SmokeExhaustHeat.ScaleLength(50f, 20000f, 0.24f) == 12.5f &&
                math.abs(SmokeExhaustHeat.ScaleLength(50f, 90427.82f, 0.27f) - 44.6557f) < 0.001f &&
                math.abs(SmokeExhaustHeat.ScaleLength(50f, 464353f, 0.47f) - 75.6755f) < 0.001f,
                "glow length did not scale from the reference dimensions");
            Check(math.abs(SmokeExhaustHeat.ScaleLength(50f, SmokeExhaustHeat.ResolveThrust(null), float.NaN) - 8f) < 0.001f &&
                math.abs(SmokeExhaustHeat.ScaleLength(50f, 20000f, 0f) - 8f) < 0.001f,
                "missing thrust or diameter must use the visual defaults");
            Check(SmokeExhaustHeat.ScaleLength(50f, 0f, 0.12f) == 0f &&
                SmokeExhaustHeat.ScaleLength(50f, -1f, 0.12f) == 0f &&
                SmokeExhaustHeat.ScaleLength(50f, float.NaN, 0.12f) == 0f &&
                SmokeExhaustHeat.ScaleLength(50f, float.PositiveInfinity, 0.12f) == 0f &&
                SmokeExhaustHeat.ScaleLength(0f, 40000f, 0.12f) == 0f,
                "zero thrust or disabled glow should leave only smoke");

            var history = new SmokeTrailHistory(194u);
            var profile = Profile();
            for (int i = 0; i < 40; i++)
            {
                history.Advance(0.02f, 0f, 0f);
                history.Record(new float3(2f * i, 0f, 0f), Aft, 0.02f, profile, 0f);
            }
            int head = history.Sections.Count;
            var heat = new SmokeExhaustHeat();
            heat.Update(history, 18f);
            Check(heat.At(head, head, 0f) == 1f && heat.At(0, 0, 0f) == 0f,
                "only the new exhaust should glow");
            int sample = head - 1;
            while (history.Tip.Position.x - history.Sections[sample].Position.x < 12f)
                sample--;
            Check(heat.At(sample, sample, 0f) > 0f, "18 m exhaust failed to cover its inner section");
            heat.Update(history, 10f);
            Check(heat.At(sample, sample, 0f) == 0f, "shorter exhaust did not shorten the glow");
            heat.Update(history, 0f);
            Check(heat.At(head, head, 0f) == 0f, "zero length must disable glow");
            history.Break();
            history.Advance(0.08f, 0f, 0f);
            heat.Update(history, 18f);
            float cooling = heat.At(head, head, 0f);
            Check(cooling > 0f && cooling < 1f, "burnout should cool remaining exhaust smoothly");
            history.Advance(0.12f, 0f, 0f);
            heat.Update(history, 18f);
            Check(heat.At(head, head, 0f) == 0f, "spent exhaust should no longer glow");
            history.Record(history.Sections[head].Position, Aft, 0.02f, profile, 0f);
            heat.Update(history, 18f);
            Check(heat.At(head, head, 0f) == 0f, "a second ignition heated up the previous trail");
        }

        private static void CheckTwoStageExpansion()
        {
            var profile = Profile();
            profile.ExhaustBaseSpeed = 80f;
            profile.ExhaustDeceleration = 200f;
            profile.FirstStageScale = 4f;
            var trail = new SmokeTrailHistory(81);
            trail.Record(float3.zero, Aft, 0.01f, profile, 5f);
            var knot = trail.Tip;
            float transition = knot.ExhaustStopAge;
            Check(math.abs(transition - 0.4f) < 0.0001f &&
                knot.Size == profile.NozzleWidth, "smoke must start at the nozzle width with an active jet phase");

            const float delta = 0.0001f;
            float Width(float age) => profile.WidthAt(age, transition);
            foreach (float scale in new[] { 1f, 4f, 16f })
            {
                profile.FirstStageScale = scale;
                float width = Width(transition);
                float slopeBefore = (width - Width(transition - delta)) / delta;
                float slopeAfter = (Width(transition + delta) - width) / delta;
                Check(width == profile.NozzleWidth * scale &&
                    math.abs(slopeBefore) < 0.06f && math.abs(slopeAfter) < 0.06f,
                    "the configured width and its growth rate must be continuous at the handoff");
                Check(math.abs((Width(transition + 2f) - width) -
                    (profile.WidthAt(1.94f) - profile.NozzleWidth)) < 0.0001f,
                    "after easing in, growth must follow the previous expansion curve");
            }
            profile.FirstStageScale = 4f;
            knot.Advance(transition + 0.1f, 5f, 0f);
            Check(math.abs(knot.Size - Width(knot.Age)) < 0.0001f && math.lengthsq(knot.TurbulenceOffset) > 0f,
                "the two-stage width must be applied to simulated smoke");
            profile.ExpansionRate = 0f;
            Check(profile.WidthAt(1f, transition) == profile.NozzleWidth * 4f,
                "zero ambient expansion must hold the configured first-stage width");
            Check(profile.WidthAt(1f, 0f) == profile.NozzleWidth, "disabled backwash must not add jet expansion");
        }


        private static void CheckExpansionUnits()
        {
            var profile = Profile();
            profile.Width = 2f;
            profile.EmitterScale = .75f;
            const float start = 1.5f, stop = .2f;
            SmokeAppearance.Default.Apply(ref profile);
            Check(profile.FirstStageScale == MissileSmokePreset.FirstStageScale * 2f &&
                profile.ExpansionRate == MissileSmokePreset.ExpansionRate * 2f, "default slider conversion missing");

            foreach (float first in new[] { 1f, 1.25f, 16f, 32f })
            foreach (float second in new[] { 0f, 1f, 16.25f, 40f })
            {
                var saved = new SmokeAppearance(first, second, 10f);
                saved.Apply(ref profile);
                saved.Apply(ref profile);
                float end = start * (2f * first);
                Check(saved.FirstStageScale == first && saved.ExpansionRate == second &&
                    profile.WidthAt(0f, stop) == start && profile.WidthAt(stop, stop) == end,
                    "stage 1 must double the end multiplier exactly once without scaling the initial width");
                float growth = start * (2f * second) * SmokeProfile.ExpansionTime(1.94f);
                Check(math.abs(profile.WidthAt(stop + 2f, stop) - (end + growth)) < .0001f &&
                    math.abs(profile.WidthAt(1.94f) - (start + growth)) < .0001f,
                    "stage 2 must double the growth rate with or without a first stage");
                float opening = SmokeLoop.OpeningRadius(.14f, 0f, profile.NozzleWidth, profile.FirstStageScale);
                Check(math.abs(opening - (.6f * start + .52f * (end - start))) < .0001f,
                    "short smoke opening used a different stage multiplier");
                var tip = new SmokeTrailHistory.Knot { Profile = profile, ExhaustStopAge = stop };
                float lod = end * SmokePuffLayout.PuffRadiusFraction(SmokePuffLayout.TextureAge(stop, 10f));
                Check(SmokePuffLayout.LodRadiusFloor(in tip, in tip) == lod,
                    "forming smoke LOD lost the effective stage 1 width");
            }
        }

        private static void CheckAppearanceChanges()
        {
            var trail = Emit(120);
            int originalCount = trail.Sections.Count;
            var last = trail.Sections[originalCount - 1];
            var tip = trail.Tip;
            trail.SetNozzleGuide(tip.Position, Aft, 1f);
            trail.ApplyAppearance(new SmokeAppearance(10f, 2.5f, 1f));

            Check(trail.Sections.Count > 0 && trail.Sections.Count < originalCount,
                "reducing lifetime did not remove only expired smoke");
            for (int i = 0; i < trail.RenderCount; i++)
            {
                var knot = trail.RenderKnot(i);
                Check(knot.Age < 1f && knot.Profile.Lifetime == 1f && knot.Profile.FirstStageScale == 20f &&
                    knot.Profile.ExpansionRate == 5f && knot.Size == knot.Profile.WidthAt(knot.Age, knot.ExhaustStopAge),
                    "live knots kept old appearance settings");
            }
            var updatedLast = trail.Sections[trail.Sections.Count - 1];
            Check(updatedLast.Sequence == last.Sequence && math.all(updatedLast.Position == last.Position) &&
                math.all(trail.Tip.Position == tip.Position) && trail.Tip.Profile.Lifetime == 1f,
                "changing the appearance moved or replaced the existing smoke trail");
            trail.ApplyAppearance(SmokeAppearance.Default);
            Check(trail.Sections.Count < originalCount, "raising lifetime restored expired smoke");
        }

        private static void CheckMachDiamondProfile()
        {
            for (int layer = 0; layer < 3; layer++)
            {
                var inlet = MachDiamondProfile.Sample(0f, layer, 4, out float startRadius);
                var exit = MachDiamondProfile.Sample(1f, layer, 4, out float endRadius);
                Check(startRadius > 0f && inlet.w > 0f && endRadius == 0f && exit.w == 0f,
                    "exhaust must start illuminated and taper to transparency");
            }
            for (int cell = 0; cell < 4; cell++)
            {
                float peakAt = CellPosition(4, cell + 0.5f);
                float gapAt = CellPosition(4, cell + 1f);
                var peak = MachDiamondProfile.Sample(peakAt, 1, 4, out float peakRadius);
                var gap = MachDiamondProfile.Sample(gapAt, 1, 4, out float gapRadius);
                Check(peakRadius > gapRadius && peak.w > 3f * gap.w, "a Mach diamond lost its distinct glow and dark gap");
            }
            Check(MachDiamondProfile.RadialOpacity(0f) == 1f && MachDiamondProfile.RadialOpacity(0.5f) == 1f &&
                MachDiamondProfile.RadialOpacity(0.125f) < 0.55f && MachDiamondProfile.RadialOpacity(0.25f) < 0.001f &&
                MachDiamondProfile.RadialOpacity(0.75f) < 0.001f, "the view-facing shell kept a hard visible rim");

            float standard = MachDiamondProfile.LengthPerDiameter(20000f, 1f, false);
            float stronger = MachDiamondProfile.LengthPerDiameter(120000f, 1f, false);
            float thinAir = MachDiamondProfile.LengthPerDiameter(20000f, 0.02f, false);
            float jet = MachDiamondProfile.LengthPerDiameter(20000f, 1f, true);
            Check(standard == 16f && stronger > standard && thinAir > standard && jet < standard,
                "thrust, air pressure or engine style is missing from the plume length");
            Check(MachDiamondProfile.LengthPerDiameter(float.NaN, float.NaN, false) == standard,
                "invalid game samples must return the standard plume");
            CheckMachDiamondBand();
            float low = MachDiamondProfile.Expansion(1f, false);
            float middle = MachDiamondProfile.Expansion(0.55f, false);
            float high = MachDiamondProfile.Expansion(0.02f, false);
            Check(low == 0f && low < middle && middle < high && high == 1f &&
                MachDiamondProfile.Expansion(float.NaN, false) == low && MachDiamondProfile.Expansion(0.02f, true) < high,
                "exhaust expansion must open continuously as pressure drops");
            MachDiamondProfile.Sample(0f, 0, 4, out float nozzleLow, low);
            MachDiamondProfile.Sample(0f, 0, 4, out float nozzleHigh, high);
            MachDiamondProfile.Sample(0.34f, 0, 4, out float bodyLow, low);
            MachDiamondProfile.Sample(0.34f, 0, 4, out float bodyMid, middle);
            MachDiamondProfile.Sample(0.34f, 0, 4, out float bodyHigh, high);
            Check(nozzleLow == nozzleHigh && bodyLow < bodyMid && bodyMid < bodyHigh && bodyHigh > 1.6f * bodyLow,
                "pressure should expand the outer plume without changing the nozzle attachment");
            var visibleBody = MachDiamondProfile.Sample(0.34f, 0, 4, out _, high);
            var diffuseTip = MachDiamondProfile.Sample(0.88f, 0, 4, out float tipRadius, high);
            Check(diffuseTip.w < 0.2f * visibleBody.w && tipRadius > 0.4f * bodyHigh,
                "the exhaust tip should turn translucent before the silhouette closes");
            Check(math.all(MachDiamondProfile.Waver(0f) == float2.zero) && math.length(MachDiamondProfile.Waver(0.72f)) > 0.05f,
                "the visual waver moved the nozzle attachment or failed to reach the tail");
            for (int i = 0; i <= 64; i++)
            {
                float distance = i / 64f;
                var sparse = MachDiamondProfile.Sample(distance, 0, 1, out float sparseRadius, high);
                var dense = MachDiamondProfile.Sample(distance, 0, MachDiamondProfile.MaxCells, out float denseRadius, high);
                Check(sparseRadius == denseRadius && math.all(sparse == dense), "ring count changed the outer exhaust");
            }
            var shortInlet = MachDiamondProfile.Sample(0.045f, 2, 1, out float shortCore);
            var longInlet = MachDiamondProfile.Sample(0.045f, 2, MachDiamondProfile.MaxCells, out float longCore);
            Check(shortCore == longCore && math.all(shortInlet == longInlet), "ring count changed the nozzle glow");
            for (int cells = 1; cells <= MachDiamondProfile.MaxCells; cells++)
            {
                for (int cell = 0; cell < cells; cell++)
                {
                    float wide = CellPosition(cells, cell + 0.5f);
                    float tight = CellPosition(cells, cell + 1f);
                    var peak = MachDiamondProfile.Sample(wide, 1, cells, out float wideRadius);
                    var neck = MachDiamondProfile.Sample(tight, 1, cells, out float tightRadius);
                    Check(wideRadius > tightRadius && peak.w > 2f * neck.w,
                        "the selected count lost a visible cell before the tail fade");
                }
                Check(math.abs(MachDiamondProfile.CellCoordinate(0f, cells)) < 0.00001f &&
                    math.abs(MachDiamondProfile.CellCoordinate(1f, cells) - cells) < 0.00001f,
                    "the plume extends the pattern past the selected count");
                int steps = MachDiamondProfile.MeshSteps(cells);
                int visiblePeaks = 0;
                var core = new float[steps + 1];
                for (int i = 0; i <= steps; i++)
                    core[i] = MachDiamondProfile.Sample((float)i / steps, 2, cells, out _).w;
                for (int i = 1; i < steps; i++)
                {
                    float coordinate = MachDiamondProfile.CellCoordinate((float)i / steps, cells);
                    if (coordinate > 0f && coordinate < cells && core[i] >= core[i - 1] && core[i] > core[i + 1])
                        visiblePeaks++;
                }
                Check(visiblePeaks == cells, "the rendered mesh sampling dropped or added a ring");
            }

            Check(MachDiamondProfile.WidthMultiplier == 1.5f && MachDiamondProfile.MaterialBrightness == 1.65f &&
                MachDiamondProfile.ResolveLength(0.25f, 16f) == 6f &&
                MachDiamondProfile.ResolveLength(0.001f, 16f) == MachDiamondProfile.MinLength &&
                MachDiamondProfile.ResolveLength(20f, 32f) == MachDiamondProfile.MaxLength,
                "the release plume preset differs from the saved appearance or lost its length limits");
            float firstSpacing = CellPosition(4, 1.5f) - CellPosition(4, 0.5f);
            float lastSpacing = CellPosition(4, 3.5f) - CellPosition(4, 2.5f);
            Check(lastSpacing > firstSpacing && lastSpacing < 1.7f * firstSpacing,
                "the cell spacing lost its gradual downstream transition");

            var forward = new float3(0f, 0f, 1f);
            var preTurn = math.normalize(new float3(-0.10f, 0f, 1f));
            var bend = MachDiamondProfile.TurnBend(preTurn, forward, 0.016f);
            Check(bend.x > 0.62f && math.dot(bend, forward) == 0f && math.length(bend) <= 0.7001f,
                "the visual plume bend has an unexpected direction or magnitude");
            Check(!MachDiamondProfile.NativeNozzleMoved(forward, forward) &&
                MachDiamondProfile.NativeNozzleMoved(forward, preTurn) &&
                SmokeProfile.OneMinusExp(0.016f / MachDiamondProfile.BendResponseSeconds) > 0.40f,
                "native nozzle motion or the faster fallback response was lost");
            Check(math.all(MachDiamondProfile.TurnBend(forward, forward, 0.016f) == float3.zero) &&
                math.all(MachDiamondProfile.TurnBend(-forward, forward, 0.016f) == float3.zero) &&
                math.all(MachDiamondProfile.TurnBend(preTurn, forward, 0f) == float3.zero),
                "stationary, paused or discontinuous poses produced a plume bend");
        }

        private static float3 NozzleAft(float degrees)
        {
            float radians = math.radians(degrees);
            return new float3(-math.cos(radians), math.sin(radians), 0f);
        }

        private static float NozzleDegrees(float3 aft) => math.degrees(math.atan2(aft.y, -aft.x));

        private static void CheckNozzleStartTransition()
        {
            float3 angled = NozzleAft(30f);
            foreach (int fps in new[] { 30, 60, 120 })
            {
                foreach (NozzleVisualSource source in Enum.GetValues(typeof(NozzleVisualSource)))
                {
                    var transition = new NozzleVisualTransition();
                    transition.Reset(Aft);
                    float previous = 0f;
                    for (int i = 1; i <= fps / 10; i++)
                    {
                        float3 shown = transition.Sample(angled, source, 1f / fps);
                        float degrees = NozzleDegrees(shown);
                        Check(degrees > previous && degrees - previous < 16f &&
                            math.abs(math.length(shown) - 1f) < 0.0001f,
                            "the first deflection still jumped or the blend lost its unit direction");
                        previous = degrees;
                    }
                    Check(math.abs(previous - 30f) < 0.01f,
                        "a held deflection lost strength or settled too late");
                    Check(math.all(transition.Sample(Aft, source, 1f / fps) == Aft),
                        "regular nozzle tracking kept unnecessary lag after the transition");
                }
            }

            var handoff = new NozzleVisualTransition();
            handoff.Reset(Aft);
            const float dt = 1f / 60f;
            for (int i = 0; i < 3; i++) handoff.Sample(angled, NozzleVisualSource.BodyEstimate, dt);
            float3 native = NozzleAft(-24f);
            float previousDisplay = NozzleDegrees(handoff.Sample(native, NozzleVisualSource.NativeNozzle, 0f));
            Check(previousDisplay > 10f && previousDisplay < 20f,
                "paused time consumed the in-progress blend or changed the source");
            float firstNative = NozzleDegrees(handoff.Sample(native, NozzleVisualSource.NativeNozzle, dt));
            Check(firstNative < previousDisplay && firstNative > previousDisplay - 4f,
                "source handoff did not begin from the last displayed angle");
            native = NozzleAft(-20f);
            for (int i = 0; i < 6; i++) handoff.Sample(native, NozzleVisualSource.NativeThrust, dt);
            Check(math.all(handoff.Sample(native, NozzleVisualSource.NativeThrust, dt) == native),
                "the native thrust source did not take over completely");
            handoff.Reset(Aft);
            Check(math.all(handoff.Sample(Aft, NozzleVisualSource.BodyEstimate, dt) == Aft),
                "new emission kept the previous motor's visual state");
        }

        private static void WriteNozzleTransitionCsv(string path)
        {
            var transition = new NozzleVisualTransition();
            transition.Reset(Aft);
            const float dt = 1f / 60f;
            var rows = new List<string> { "time_seconds,before_degrees,after_degrees,source" };
            for (int frame = 0; frame <= 24; frame++)
            {
                float degrees = frame < 4 ? 0f : frame < 14 ? 30f : 18f;
                NozzleVisualSource source = frame < 14 ? NozzleVisualSource.BodyEstimate : NozzleVisualSource.NativeNozzle;
                float3 shown = transition.Sample(NozzleAft(degrees), source, dt);
                rows.Add(FormattableString.Invariant($"{frame * dt:F5},{degrees:F2},{NozzleDegrees(shown):F2},{source}"));
            }
            File.WriteAllLines(path, rows);
        }

        private static void CheckMachDiamondBand()
        {
            var shortTail = MachDiamondProfile.RingBand(4f, 0.25f, 0.25f, 1f, false, -1);
            var longTail = MachDiamondProfile.RingBand(8f, 0.25f, 0.25f, 1f, false, shortTail.Cells);
            Check(shortTail.Cells > 0 && longTail.Cells == shortTail.Cells &&
                math.abs(4f * shortTail.Start - 8f * longTail.Start) < 0.0001f &&
                math.abs(4f * shortTail.End - 8f * longTail.End) < 0.0001f,
                "extra fixed tail length stretched or added automatic rings");
            Check(shortTail.End < 0.71f && longTail.End < 0.4f,
                "the automatic ring band runs into the diffuse tail");

            var narrower = MachDiamondProfile.RingBand(4f, 0.25f, 0.18f, 1f, false, -1);
            var jet = MachDiamondProfile.RingBand(4f, 0.25f, 0.25f, 1f, true, -1);
            var thin = MachDiamondProfile.RingBand(4f, 0.25f, 0.25f, 0.30f, false, -1);
            var vacuum = MachDiamondProfile.RingBand(4f, 0.25f, 0.25f, 0f, false, -1);
            var clipped = MachDiamondProfile.RingBand(1f, 0.25f, 0.25f, 1f, false, -1);
            Check(narrower.Cells > shortTail.Cells && jet.Cells < shortTail.Cells &&
                thin.Cells > 0 && thin.Cells < shortTail.Cells && vacuum.Cells == 0 && clipped.Cells < shortTail.Cells,
                "nozzle size, engine style, pressure or short exhaust length failed to affect automatic rings");
            float baseSpacing = (shortTail.End - shortTail.Start) / shortTail.Cells;
            float thinSpacing = (thin.End - thin.Start) / thin.Cells;
            Check(thinSpacing > baseSpacing && (narrower.End - narrower.Start) / narrower.Cells < baseSpacing,
                "automatic ring spacing did not respond to pressure and nozzle size");
            var stable = MachDiamondProfile.RingBand(4f, 0.25f, 0.273f, 1f, false, shortTail.Cells);
            var reduced = MachDiamondProfile.RingBand(4f, 0.25f, 0.29f, 1f, false, shortTail.Cells);
            Check(stable.Cells == shortTail.Cells && reduced.Cells < stable.Cells,
                "automatic ring hysteresis fails at a count boundary");

            float3 weights = new float3(1f, longTail.Start, longTail.End);
            float previous = 0f;
            for (int i = 0; i <= 128; i++)
            {
                float position = math.dot(MachDiamondProfile.CoreAxis(i / 128f), weights);
                Check(position >= previous && position <= 1f, "the core folds over after applying the axial blend shapes");
                previous = position;
            }
            Check(previous == 1f && math.dot(MachDiamondProfile.CoreAxis(0f), weights) == 0f,
                "the blended core moved the nozzle anchor or did not reach the tip");

            float first = MachDiamondProfile.Sample(CellPosition(6, 0.5f), 2, 6, out _).w -
                MachDiamondProfile.Sample(CellPosition(6, 1f), 2, 6, out _).w;
            float last = MachDiamondProfile.Sample(CellPosition(6, 5.5f), 2, 6, out _).w -
                MachDiamondProfile.Sample(CellPosition(6, 6f), 2, 6, out _).w;
            Check(last > 0f && last < 0.35f * first, "later rings do not fade into the diffuse tail");
        }

        private static float CellPosition(int cells, float phase)
        {
            float low = 0f, high = 1f;
            for (int i = 0; i < 24; i++)
            {
                float mid = (low + high) * 0.5f;
                if (MachDiamondProfile.CellCoordinate(mid, cells) < phase) low = mid;
                else high = mid;
            }
            return high;
        }

        private static void CheckImmediateAmbientMotion()
        {
            var profile = Profile();
            profile.ExhaustBaseSpeed = 50f;
            profile.ExhaustDeceleration = 100f;
            var trail = new SmokeTrailHistory(9127);
            trail.Record(float3.zero, Aft, 0.01f, profile, 5f);
            var smoke = trail.Tip;
            var jet = smoke;
            smoke.Wind = new float3(3f, 0f, 0f);
            smoke.Advance(0.01f, 5f, 1f);
            jet.Advance(0.01f, 0f, 0f);
            Check(math.length(smoke.TurbulenceOffset) > 0.005f && math.abs(smoke.WindOffset.x - 0.03f) < 0.0001f,
                "ambient motion must start in the first simulation interval");
            Check(math.distance(smoke.Position - jet.Position, smoke.WindOffset + smoke.TurbulenceOffset) < 0.0001f,
                "fresh exhaust must receive jet and ambient motion together");
            smoke.Advance(0.6f, 5f, 1f);
            float3 previous = smoke.Position;
            float3 wet = smoke.WindOffset + smoke.TurbulenceOffset;
            smoke.Advance(0.2f, 5f, 1f);
            Check(math.distance(smoke.Position - previous, smoke.WindOffset + smoke.TurbulenceOffset - wet) < 0.0001f &&
                math.distance(smoke.Position, previous) > 0.02f, "smoke must continue in the ambient flow after the jet stops");
        }

        private static void CheckVectorNozzleSmoke()
        {
            var profile = Profile();
            profile.ExhaustBaseSpeed = 100f;
            profile.ExhaustDeceleration = 400f;
            profile.AlignExhaustToNozzle = true;
            var trail = new SmokeTrailHistory(93);
            var velocity = new float3(300f, 55f, 0f);
            var turned = math.normalize(new float3(-1f, 0f, 0.45f));
            const float dt = 1f / 60f;
            trail.Record(float3.zero, Aft, dt, profile, 0f, velocity);
            trail.Record(new float3(5f, 0f, 0f), Aft, dt, profile, 0f, velocity);
            var previous = trail.Sections[0];
            trail.Record(new float3(5f, 0f, 0f), turned, dt, profile, 0f, velocity);
            Check(math.distance(math.normalize(trail.Tip.ExhaustVelocity), turned) < 0.0001f,
                "a deflected nozzle was ignored while the translational pose repeated");
            Check(math.distance(trail.Sections[0].ExhaustVelocity, previous.ExhaustVelocity) < 0.0001f,
                "changing the nozzle direction rotated a previously emitted parcel");
            var newSmoke = trail.Tip;
            newSmoke.Advance(0.08f, 0f, 0f);
            Check(math.distance(math.normalize(newSmoke.Position - newSmoke.Origin), turned) < 0.0001f,
                "new smoke did not move in the vector nozzle direction before ambient drift");

            var sharedNozzle = new float3(5.03f, 0.02f, 0.05f);
            int historyCount = trail.Sections.Count;
            var oldParcel = trail.Sections[0];
            trail.SetNozzleGuide(sharedNozzle, turned, 1.3f);
            var guide = trail.RenderKnot(trail.RenderCount - 2);
            var anchor = trail.RenderKnot(trail.RenderCount - 1);
            Check(trail.RenderCount == historyCount + 2 && math.all(anchor.Position == sharedNozzle) &&
                math.distance(guide.Position, sharedNozzle + turned * 1.3f) < 0.0001f &&
                math.distance(anchor.Tangent, -turned) < 0.0001f && guide.Sequence + 1u == anchor.Sequence &&
                guide.TrailDistance < anchor.TrailDistance,
                "the visible smoke segment does not leave the same nozzle along the flame axis");
            trail.SetNozzleGuide(sharedNozzle, Aft, 1.3f);
            Check(trail.Sections.Count == historyCount && math.all(trail.Sections[0].Position == oldParcel.Position) &&
                math.all(trail.Sections[0].ExhaustVelocity == oldParcel.ExhaustVelocity),
                "rotating the live smoke guide moved previously emitted smoke");
            trail.SetWind(0, new float3(0f, 0f, 10f));
            trail.Advance(0.04f, 3f, 1f);
            Check(math.length(trail.Sections[0].WindOffset - oldParcel.WindOffset) > 0.1f &&
                math.length(trail.Sections[0].TurbulenceOffset - oldParcel.TurbulenceOffset) > 0.05f,
                "the visible smoke guide stopped deposited smoke from moving in wind and turbulence");
            trail.Break();
            Check(!trail.HasTip && trail.RenderCount == historyCount + 1,
                "burnout baked the live smoke guide into the historical trail");
        }

        private static void CheckThrustLinkedExhaust()
        {
            const float dt = 0.01f;
            var profile = Profile();
            profile.ExhaustBaseSpeed = 12f / 0.49f;
            profile.ExhaustDeceleration = profile.ExhaustBaseSpeed / 0.98f;
            var velocity = new float3(1200f, 320f, 0f);
            var rearwardSpeed = 0f;
            var activeTime = 0f;
            foreach (float thrust in new[] { 0f, float.NaN, 100000f, 450000f })
            {
                profile.ExhaustThrust = thrust;
                var trail = new SmokeTrailHistory(31);
                trail.Record(float3.zero, Aft, dt, profile, 0f, velocity);
                var knot = trail.Tip;
                knot.Advance(dt, 0f, 0f);
                float speed = math.dot(knot.Position / dt, Aft);
                Check(speed > 20f && speed >= rearwardSpeed, "the jet is carried forward or does not respond to thrust");
                Check(math.dot(knot.Position, velocity) < 0f && math.abs(knot.Position.y) <= -0.5f * knot.Position.x + 0.0001f,
                    "lateral inheritance overwhelms the aft jet");
                if (thrust > 0f)
                    Check(speed > rearwardSpeed + 5f && knot.ExhaustStopAge > activeTime,
                        "higher initial speed should also take longer to reach ambient flow");
                rearwardSpeed = speed;
                activeTime = knot.ExhaustStopAge;
            }
            profile.ExhaustBaseSpeed = 0f;
            var disabled = new SmokeTrailHistory(31);
            disabled.Record(float3.zero, Aft, dt, profile, 0f, velocity);
            var tip = disabled.Tip;
            tip.Advance(dt, 0f, 0f);
            Check(math.lengthsq(tip.Position) == 0f, "higher thrust must not override disabled exhaust");
        }

        private static void CheckAsynchronousNozzleSamples()
        {
            const float speed = 550f;
            var profile = Profile();
            profile.ExhaustBaseSpeed = 60f / 0.49f;
            profile.ExhaustDeceleration = profile.ExhaustBaseSpeed / 0.98f;
            profile.ExhaustThrust = 450000f;
            foreach (int fps in new[] { 30, 60, 120 })
            {
                foreach (bool hasVelocity in new[] { true, false })
                {
                    var trail = new SmokeTrailHistory(19);
                    float3? velocity = hasVelocity ? new float3(speed, 0f, 0f) : (float3?)null;
                    float dt = 1f / fps;
                    for (int frame = 0; frame <= fps * 5; frame++)
                    {
                        trail.Advance(dt, 0f, 0f);
                        int physicsTick = frame * 50 / fps;
                        float x = physicsTick * (speed / 50f);
                        trail.Record(new float3(x, 0f, 0f), Aft, dt, profile, 0f, velocity);
                    }
                    trail.Break();
                    trail.Advance(2f, 0f, 0f);
                    Check(trail.Sections.Count > 100, "duplicate nozzle poses starved the trail");
                    float previous = trail.Sections[0].Position.x;
                    foreach (var knot in trail.Sections)
                    {
                        float span = knot.Position.x - previous;
                        Check(span >= -0.05f && span < 45f, "asynchronous pose sampling folded or tore the ribbon");
                        previous = knot.Position.x;
                    }
                }
            }
        }

        private static void CheckPuffDensity()
        {
            float previous = 0f;
            for (int i = 0; i <= 24; i++)
            {
                float density = math.lerp(SmokePuffLayout.MinDensity, SmokePuffLayout.MaxDensity, i / 24f);
                float spacing = SmokePuffLayout.Spacing(7f, 2f, 1f, density);
                var grid = new SmokePuffLayout.Grid(0f, 960f, spacing);
                float total = 0f;
                for (int cell = grid.First; cell < grid.End; cell++)
                    total += grid.OpacityAt(cell);
                Check(total >= previous - 0.01f, "raising puff density lowered the section coverage");
                previous = total;
            }
            var before = new SmokePuffLayout.Grid(3.75f, 400f, 1.3f);
            var after = new SmokePuffLayout.Grid(125.35f, 400f, 1.3f);
            Check(before.Step == after.Step && before.End == after.End &&
                before.OpacityAt(after.First) == after.OpacityAt(after.First),
                "retiring old smoke shifted the visible grid");
        }

        private static void CheckFormingSmokeLod()
        {
            var profile = Profile(20f);
            profile.FirstStageScale = 32f;
            profile.ExhaustBaseSpeed = 100f;
            profile.ExhaustDeceleration = 500f;
            var trail = new SmokeTrailHistory(18);
            trail.Record(float3.zero, Aft, 0.01f, profile, 0f);
            var tip = trail.Tip;
            float Radius(SmokeTrailHistory.Knot knot) => knot.Size * SmokePuffLayout.PuffRadiusFraction(
                SmokePuffLayout.TextureAge(knot.Age, knot.Profile.Lifetime));
            var grown = tip;
            grown.Advance(tip.ExhaustStopAge, 0f, 0f);
            float reference = Radius(grown);
            float lod = SmokePuffLayout.LodRadiusFloor(in tip, in tip);
            Check(lod == reference && tip.Size == profile.NozzleWidth, "LOD must anticipate expansion without enlarging the tip");

            const float threshold = 0.02f;
            var view = new SmokePuffLayout.ViewportLimit(1f, 0f, false);
            float depth = reference / (1.6f * threshold);
            float Far(float radius, float z) => SmokePuffLayout.FarWeight(view.DiameterFraction(radius, z), threshold);
            Check(Far(Radius(tip), depth) == 1f && Far(0.77f * lod, depth) == 0f,
                "even small newborn variants should stay detailed when the expanded puff is close");
            Check(Far(1.21f * lod, depth * 10f) == 1f, "genuinely distant newborn puffs should stay soft");
            Check(SmokePuffLayout.LodRadiusFloor(in grown, in tip) == reference,
                "a mixed-age span must retain its forming endpoint");
            var puff = tip;
            puff.Advance(tip.ExhaustStopAge - 0.0001f, 0f, 0f);
            Check(SmokePuffLayout.LodRadiusFloor(in puff, in puff) == reference &&
                SmokePuffLayout.LodRadiusFloor(in grown, in grown) == 0f,
                "switching to actual size must be continuous at the end of the first stage");
            puff.Advance(1f, 0f, 0f);
            Check(SmokePuffLayout.LodRadiusFloor(in puff, in puff) == 0f && Radius(puff) > reference,
                "mature smoke should follow its current size");
            tip.ExhaustStopAge = 0f;
            Check(SmokePuffLayout.LodRadiusFloor(in tip, in tip) == 0f,
                "a disabled first stage must not create a fictitious LOD radius");
        }

        private static void CheckFarSmokeLod()
        {
            float previous = 0f;
            foreach (float radiusPixels in new[] { 0.00001f, 0.025f, 0.05f, 0.10f, 0.24f, 0.5f, 0.75f })
            {
                float coverage = SmokePuffLayout.ScreenCoverage(radiusPixels);
                Check(coverage >= 0.8f && coverage > previous, "unresolved smoke lost its minimum contrast");
                previous = coverage;
            }
            Check(previous == 1f && SmokePuffLayout.ScreenCoverage(3f) == 1f &&
                SmokePuffLayout.ScreenCoverage(0f) == 0f, "resolved or zero-width smoke coverage changed");
            float threshold = 0.01f * SmokePuffLayout.DefaultLodPercent;
            Check(SmokePuffLayout.FarWeight(0.85f * threshold, threshold) == 1f &&
                SmokePuffLayout.FarWeight(1.15f * threshold, threshold) == 0f, "LOD band endpoints");
            float fromMain = SmokePuffLayout.FarWeight(6.48f / 1080f, threshold);
            float fromInset = SmokePuffLayout.FarWeight(1.62f / 270f, threshold);
            Check(math.abs(fromMain - fromInset) < 0.0001f && math.abs(fromMain - 0.5f) < 0.0001f,
                "same viewport share must give the same mix in full screen and PiP");
            previous = 1f;
            for (int i = 1; i <= 100; i++)
            {
                float far = SmokePuffLayout.FarWeight(threshold * (0.85f + 0.003f * i), threshold);
                Check(far <= previous && previous - far < 0.016f, "LOD must change smoothly as a puff grows");
                previous = far;
            }
            Check(SmokePuffLayout.FarWeight(threshold, threshold * 2f) == 1f &&
                SmokePuffLayout.FarWeight(threshold, threshold * 0.5f) == 0f, "configured threshold moves both representations");
            Check(SmokePuffLayout.DrawRadiusFloor(0.01f) >= 2.5f &&
                SmokePuffLayout.DrawRadiusFloor(3f) == SmokePuffLayout.MinDrawRadiusPixels,
                "wide-angle smoke footprint or resolved detail changed");
            // Calibrated against the visible cross-section of the detailed puffs at 3 px.
            float strip = SmokePuffLayout.StripDrawRadius(3f, 1f, SmokePuffLayout.DrawRadiusFloor(3f), 0.1f);
            Check(strip >= 5.3f && strip <= 6.5f, "blended strip no longer matches the puff silhouette");
            float floor = SmokePuffLayout.DrawRadiusFloor(0.05f);
            float distant = SmokePuffLayout.StripDrawRadius(0.05f, 1f, floor, 0.1f);
            Check(distant >= floor && distant <= floor * 1.2f, "unresolved smoke exceeded its narrow footprint");
            Check(SmokePuffLayout.StripMaterialWidth(2.2f, 0f) == 0.96f &&
                SmokePuffLayout.StripMaterialWidth(14f, 0f) > 1.28f &&
                SmokePuffLayout.StripMaterialWidth(14f, 0.2f) < SmokePuffLayout.StripMaterialWidth(14f, 1f) &&
                SmokePuffLayout.StripMaterialWidth(80f, 0f) == SmokePuffLayout.StripMaterialWidth(14f, 0f),
                "the material should spread wide strips without inflating unresolved trails");
            Check(SmokePuffLayout.StripMaterialOpacity(2.2f, 0f) == 1f &&
                SmokePuffLayout.StripMaterialOpacity(14f, 0f) < SmokePuffLayout.StripMaterialOpacity(14f, 1f),
                "the width correction must also reduce peak opacity in young, wide strips");
            float splitAlpha = SmokePuffLayout.SoftLayerOpacity(0.8f, 0.5f);
            float transmittance = 1f - 0.55f * splitAlpha;
            Check(math.abs(transmittance * transmittance - (1f - 0.55f * 0.8f)) < 0.0001f &&
                SmokePuffLayout.SoftLayerOpacity(0f, 10f) == 0f, "split soft layers changed their optical depth");
            float thinned = SmokePuffLayout.MeanThinnedPuffAlpha(0.35f, 0f, 0.7f, 25f, 0.5f);
            Check(math.abs(thinned - SmokePuffLayout.PuffOpacity(0.35f, 2f) * 0.5f) < 0.0001f &&
                SmokePuffLayout.MeanThinnedPuffAlpha(0.35f, 1f, 0.7f, 100f, 0.5f) == 0.35f,
                "far smoke did not track compensated puff retention");
            for (int i = 0; i < 4; i++)
            {
                var grid = new SmokePuffLayout.Grid(0.5f * i, 8.5f + i, 0.72f);
                double sum = 0d;
                for (int cell = grid.First; cell < grid.End; cell++)
                    sum += grid.OpacityAt(cell);
                Check(grid.TotalOpacity == sum, "budget replacement lost the partial grid cells' opacity");
            }
            var chord = new float2(16f, 0f);
            Check(SmokePuffLayout.ChordErrorPixels(new float2(4f, 0.6f), chord, 1f) <= 0.7f &&
                SmokePuffLayout.ChordErrorPixels(new float2(4f, 0.8f), chord, 1f) > 0.7f &&
                SmokePuffLayout.ChordErrorPixels(new float2(-1f, 0f), chord, 1f) == 1f &&
                SmokePuffLayout.ChordErrorPixels(new float2(0f, 1f), float2.zero, 2f) == 2f,
                "far segment must preserve the projected path");
        }

        private static void CheckPuffAgeThinning()
        {
            const float lifetime = 30f;
            const float opacity = 0.18f;
            int survivors = 0, fading = 0;
            const int sections = 4096;
            for (uint seed = 0; seed < sections; seed++)
            {
                float4 young = SmokePuffLayout.PuffSurvival(seed, 0.2f * lifetime, lifetime, 40f, 0.49f);
                float4 middle = SmokePuffLayout.PuffSurvival(seed, 0.46f * lifetime, lifetime, 40f, 0.49f);
                float4 late = SmokePuffLayout.PuffSurvival(seed, 0.93f * lifetime, lifetime, 40f, 0.49f);
                foreach (float configuredLife in new[] { 0.1f, 6f, lifetime })
                    foreach (float deadline in new[] { 0.05f, 0.49f, 0.75f, 1f })
                        Check(math.all(SmokePuffLayout.PuffSurvival(seed, deadline * configuredLife, configuredLife, 40f, deadline) == late),
                            "non-surviving puffs remained at the configured fade deadline");
                var min = SmokePuffLayout.PuffSurvival(seed, 0.49f * lifetime, lifetime, 25f, 0.49f);
                var higher = SmokePuffLayout.PuffSurvival(seed, 0.49f * lifetime, lifetime, 75f, 0.49f);
                var max = SmokePuffLayout.PuffSurvival(seed, 0.49f * lifetime, lifetime, 100f, 0.49f);
                Check(math.csum(min) == 1f && math.csum(higher) == 3f && math.csum(max) == 4f &&
                    math.all(min <= late) && math.all(late <= higher), "retention controls moved or lost survivors");
                Check(math.all(young == 1f) && math.all(late <= middle) &&
                    (late.x == 1f || late.z == 1f), "puffs reappeared or distant detail lost its survivors");
                float count = math.csum(late);
                Check(count >= 1f && count <= 2f, "late smoke exceeded the sample plan");
                survivors += (int)count;
                for (int i = 0; i < 4; i++)
                {
                    if (middle[i] > 0f && middle[i] < 1f)
                        fading++;
                }

                float exposure = SmokePuffLayout.PuffDensityGain(middle, 1f);
                float transmission = 1f;
                for (int i = 0; i < 4; i++)
                    transmission *= 1f - SmokePuffLayout.PuffOpacity(opacity, middle[i] * exposure);
                Check(math.abs(transmission - math.pow(1f - opacity, 4f)) < 0.0001f,
                    "early fade did not preserve accumulated transmission");
                exposure = SmokePuffLayout.PuffDensityGain(late, 1f);
                transmission = 1f;
                for (int i = 0; i < 4; i++)
                    transmission *= 1f - SmokePuffLayout.PuffOpacity(opacity, late[i] * exposure);
                Check(math.abs(transmission - math.pow(1f - opacity, 4f)) < 0.0001f,
                    "survivors did not compensate for the new lifetime ratio");
            }
            float retained = survivors / (4f * sections);
            Check(math.abs(retained - 0.4f) < 0.015f && fading > 100,
                "puff lifetime selection missed its target or lost its fade ramp");
        }
    }
}
