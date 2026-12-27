using System;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using Unity.Mathematics;
using UnityEngine;
using Knot = SP2MissileSmoke.SmokeTrailHistory.Knot;

namespace SP2MissileSmoke
{
    internal static class VolumePathTests
    {
        private static readonly VolumePath Path = new VolumePath();

        private static void Check(bool condition, string message)
        {
            if (!condition) throw new Exception(message);
        }

        private static float Heat(VolumePath.Segment s, float u) =>
            s.Profile.z * (1f - math.smoothstep(.12f,1f,math.lerp(s.PlaneA.w, s.PlaneB.w, u)));

        private static void Add(SmokeTrailHistory history, uint id, float z, float age,
            int strip = 1, float x = 0f, float? distance = null)
        {
            history.Sections.Add(new Knot {
                Position = new float3(x, 0f, z), Tangent = new float3(0f, 0f, 1f), MaterialAxis = new float3(1f, 0f, 0f),
                Strip = strip, Sequence = id, TrailDistance = distance ?? z, Age = age, Size = 2f,
                Alpha = 1.5f * (1f - age / 30f), FlowSeed = 91u + (uint)strip
            });
        }

        private static void CheckLayout(int count)
        {
            Check(count > 0 && count <= Path.Segments.Length, "Unexpected segment count");
            for (int i = 0; i < count; ++i)
            {
                var s = Path.Segments[i];
                Check(math.all(math.isfinite(s.FlowA)) && math.all(math.isfinite(s.FlowB)) &&
                    math.all(math.isfinite(s.CloudA)) && math.all(math.isfinite(s.CloudB)) &&
                    math.all(math.isfinite(s.Profile)) && math.all(math.isfinite(s.Pattern)) &&
                    s.Pattern.w > 0f && s.Pattern.w <= 1f, "Invalid material coordinates");
                Check(math.abs(math.dot(s.AxisA.xyz,s.PlaneA.xyz)) < .001f &&
                    math.abs(math.dot(s.AxisB.xyz,s.PlaneB.xyz)) < .001f &&
                    math.abs(math.length(s.AxisA.xyz)-1f) < .001f &&
                    math.abs(math.length(s.AxisB.xyz)-1f) < .001f, "Invalid smoke frame");
                float3 d = s.B.xyz - s.A.xyz;
                Check(s.AxisA.w >= 0f && s.AxisB.w >= 0f && s.AxisA.w + s.AxisB.w <= .65f * math.length(d),
                    "Joint blending spilled into another span");
                Check(math.dot(s.PlaneA.xyz, d) > 0f && math.dot(s.PlaneB.xyz, d) > 0f, "Invalid clip plane");
                Check(math.abs(math.length(s.PlaneA.xyz) - 1f) < .0001f &&
                    math.abs(math.length(s.PlaneB.xyz) - 1f) < .0001f, "Invalid clip normal");
                if (i == 0 || s.Profile.w == 0f) continue;
                var prev = Path.Segments[i - 1];
                if (math.dot(math.normalize(prev.B.xyz - prev.A.xyz), math.normalize(d)) < -.9999f) continue;
                Check(math.all(prev.B == s.A) && math.all(prev.PlaneB == s.PlaneA) &&
                    math.all(prev.FlowB == s.FlowA) && math.all(prev.AxisB == s.AxisA) &&
                    math.all(prev.CloudB == s.CloudA) && prev.Pattern.y == s.Pattern.x,
                    "Adjacent segments must share geometry and material coordinates");
            }
        }

        private static void StripsAndBends()
        {
            var h = new SmokeTrailHistory(1);
            Add(h, 0, 0f, 1f);
            Add(h, 1, 5f, 0.9f);
            Add(h, 2, 5f, 0.8f, x: 10f, distance: 15f);
            Add(h, 3, 30f, 0.6f, 2);
            Add(h, 5, 40f, 0.4f, 2);
            Add(h, 6, 40f, 0.3f, 2, distance: 41f);
            Add(h, 7, 42f, 0.2f, 2, distance: 41f);
            Add(h, 8, 50f, 0f, 2);
            int count = Path.Build(h, new float3(0f, 1f, 0f), 0f);
            Check(count == 3, "Joined a strip break, sequence gap, coincident point or invalid distance");
            CheckLayout(count);
            var start = Path.Segments[0];
            Check(start.A.y == -1f && start.A.w == 0.72f && Heat(start, 0f) == 0f, "Incorrect position, radius or heat");
            Check(math.distance(start.PlaneB.xyz, math.normalize(new float3(1f, 0f, 1f))) < 0.0001f,
                "A corner must use the bisector of unit directions, regardless of span length");
            Check(Path.Segments[2].Profile.w == 0f &&
                !math.all(Path.Segments[1].FlowB.xyz == Path.Segments[2].FlowA.xyz), "Strip break lost");
            Check(Path.Build(h, float3.zero, 100f) > 0 && Heat(Path.Segments[1], 1f) == 0f,
                "Head glow crossed a strip break");
        }

        private static void ShortGlow()
        {
            var h = new SmokeTrailHistory(1);
            Add(h, 0, 0f, 0.25f);
            Add(h, 1, 80f, 0.09f, distance: 5f);
            var expected = new SmokeExhaustHeat();
            expected.Update(h, 2f);
            int count = Path.Build(h, float3.zero, 2f);
            CheckLayout(count);
            var s = Path.Segments[0];
            Check(count == 1 && Heat(s, .975f) < .0001f, "A short glow was stretched over the entire trail");
            for (int i = 0; i <= 1000; ++i)
            {
                float u = i / 1000f;
                Check(math.abs(Heat(s,u) - expected.At(0,1,u)) < .0001f,
                    "Heat must use physical distance and the cooling of the newest knot");
            }
            Check(s.Profile.y == h.Sections[1].Alpha, "Faded density changed");
        }

        private static void Benchmark(SmokeTrailHistory history, float3 origin, float glowLength, int expected)
        {
            if (Environment.GetEnvironmentVariable("SP2_VOLUME_BENCHMARK") != "1") return;
            const int repeats = 160;
            var planes = new[] {
                new Plane(Vector3.right, 50000f), new Plane(Vector3.left, 50000f),
                new Plane(Vector3.up, 50000f), new Plane(Vector3.down, 50000f),
                new Plane(Vector3.forward, 50000f), new Plane(Vector3.back, 50000f)
            };
            var samples = new double[9];
            int count = 0;
            var timer = new System.Diagnostics.Stopwatch();
            for (int batch = -1; batch < samples.Length; batch++)
            {
                timer.Restart();
                for (int i = 0; i < repeats; i++)
                    count = Path.Build(history, origin, glowLength, planes, Vector4.zero);
                timer.Stop();
                if (batch >= 0) samples[batch] = timer.Elapsed.TotalMilliseconds / repeats;
            }
            Check(count == expected, "Benchmark frustum clipped the trail");
            Array.Sort(samples);
            var bytes = new byte[count * Marshal.SizeOf<VolumePath.Segment>()];
            var handle = GCHandle.Alloc(Path.Segments, GCHandleType.Pinned);
            try { Marshal.Copy(handle.AddrOfPinnedObject(), bytes, 0, bytes.Length); }
            finally { handle.Free(); }
            using (var digest = System.Security.Cryptography.SHA256.Create())
                Console.WriteLine("All visible, {0} segments, median {1:F4} ms/build, GPU records {2}",
                    count, samples[samples.Length/2], BitConverter.ToString(digest.ComputeHash(bytes)).Replace("-", ""));
        }

        private static void LongTrail()
        {
            var h = new SmokeTrailHistory(1);
            for (uint i = 0; i < 1024; ++i) Add(h, i, i * (30000f / 1023f), (1023u - i) * (30f / 1023f));
            int count = Path.Build(h, float3.zero, 15f);
            CheckLayout(count);
            Check(count == h.RenderCount - 1, "Lost geometry from a long path");
            Benchmark(h, float3.zero, 15f, count);
            var last = Path.Segments[count - 1];
            h.Sections.Retain(1, h.Sections.Count-1);
            count = Path.Build(h, new float3(0f, 0f, 30000f), 15f);
            Check(math.all(last.FlowB == Path.Segments[count - 1].FlowB),
                "Material coordinates shifted when old knots expired or the origin moved");
            var allocated = (Func<long>)Delegate.CreateDelegate(typeof(Func<long>),
                typeof(GC).GetMethod("GetAllocatedBytesForCurrentThread"));
            long before = allocated();
            for (int i = 0; i < 100; ++i) Path.Build(h, float3.zero, 15f);
            long bytes = allocated() - before;
            Check(bytes == 0, "Build allocated managed memory");
            Console.WriteLine("30 km in 30 seconds, {0} segments, {1} bytes in 100 builds.", count, bytes);
        }

        private static SmokeProfile Profile() => new SmokeProfile {
            Width = 0.5f, EmitterScale = 1f, ExpansionRate = 16.25f, FirstStageScale = 16f, Density = 1f,
            Lifetime = 30f, SegmentLength = 301.96f, MaxParticleSize = 1f, ExhaustBaseSpeed = 300.78f,
            ExhaustDeceleration = 2513.08f, ExhaustThrust = 20000f, AlignExhaustToNozzle = true
        };

        private static void RecordedHistory()
        {
            var h = new SmokeTrailHistory(17);
            var profile = Profile();
            var aft = new float3(0f, 0f, -1f);
            float3 position = float3.zero;
            for (int i = 0; i <= 600; ++i)
            {
                position = new float3(0f, 0f, 50f * i);
                h.Advance(0.05f, MissileSmokePreset.Turbulence, MissileSmokePreset.WindInfluence);
                h.Record(position, aft, 0.05f, profile, MissileSmokePreset.Turbulence);
            }
            h.SetNozzleGuide(position, aft, 0.7f);
            int count = Path.Build(h, position, 40f);
            CheckLayout(count);
            Check(count == h.RenderCount - 1, "Lost a knot from the recorded trail");
            Benchmark(h, position, 40f, count);
            Console.WriteLine("With emission and drift, {0} input knots, {1} segments.", h.RenderCount, count);
        }

        private static void SlowJet()
        {
            var h = new SmokeTrailHistory(13);
            var profile = Profile();
            var aft = new float3(-1f, 0f, 0f);
            var nozzle = new float3(5000f, 42f, 5000f);
            for (int i = 0; i < 4; ++i)
            {
                h.Advance(.02f, 0f, 0f);
                h.Record(nozzle, aft, .02f, profile, 0f);
            }
            int n = Path.Build(h, nozzle, 20f);
            CheckLayout(n);
            for (int i = 0; i < n; ++i)
            {
                var s = Path.Segments[i];
                float stretch = math.distance(s.A.xyz, s.B.xyz) / math.distance(s.FlowA.xyz, s.FlowB.xyz);
                Check(stretch > .9f && stretch < 1.5f, "Slow nozzle stretched the texture along the jet");
                float foldStretch = math.distance(s.A.xyz, s.B.xyz) / (s.Pattern.y - s.Pattern.x);
                Check(foldStretch > .9f && foldStretch < 1.5f, "Slow nozzle stretched the main rolls");
            }
            var before = Path.Segments[0];
            var appearance = new SmokeAppearance(22f, 28f, 30f);
            h.ApplyAppearance(appearance);
            int m = Path.Build(h, float3.zero, 5f);
            Check(m == n && math.all(before.FlowA == Path.Segments[0].FlowA) &&
                math.all(before.FlowB == Path.Segments[0].FlowB) && math.all(before.Pattern == Path.Segments[0].Pattern)
                && before.A.w != Path.Segments[0].A.w,
                "Changing radius, heat or origin moved the texture");
        }

        private static void FullHistory()
        {
            var h = new SmokeTrailHistory(57);
            var aft = new float3(0f, 0f, -1f);
            var profile = Profile();
            float3 position = float3.zero;
            // Reversing the nozzle's lateral deflection forces a fresh sample each frame.
            for (int i = 0; i <= 1024; ++i)
            {
                position = new float3(0f, 0f, 10f * i);
                float3 nozzle = math.normalize(aft + new float3((i & 1) == 0 ? 0.10f : -0.10f, 0f, 0f));
                h.Record(position, nozzle, 0.01f, profile, 0f);
            }
            h.SetNozzleGuide(position, aft, 1.5f);
            Check(h.RenderCount == 1026, "The test needs a full history and both nozzle knots");
            int full = Path.Build(h, position, 1f);
            CheckLayout(full);
            Check(full == 1025 && Path.Segments[full - 1].A.z == -1.5f && Heat(Path.Segments[full - 1],0f) == 0f,
                "A full history must keep the guide and the full heat range");
            var knots = h.Sections;
            for (int i = 0; i < 4; ++i)
            {
                int index = 100 + 140 * i;
                var knot = knots[index];
                knot.Strip += 20;
                knots[index] = knot;
            }
            for (int i = 0; i < 20; ++i)
            {
                int count = Path.Build(h, position, (i & 1) == 0 ? 1f : 0f);
                CheckLayout(count);
                Check(math.all(Path.Segments[count - 1].B.xyz == float3.zero), "Truncated the nozzle anchor");
                Check(Heat(Path.Segments[count - 1],1f) == ((i & 1) == 0 ? 1f : 0f), "Stale heat");
            }
        }

        private static void GrowingTrail()
        {
            var history = new SmokeTrailHistory(13);
            for (uint i = 0; i < 8; ++i) Add(history, i, i * 9f, 1.3f);
            CheckLayout(Path.Build(history, float3.zero, 12f));
            var previous = Path.Segments[2];
            for (uint i = 8; i < 610; ++i)
            {
                Add(history, i, i * 9f, 0f, x: math.sin(i * .1f) * 15f);
                if (i % 24 != 0 && i != 609) continue;
                Check(Path.Build(history, float3.zero, 12f) == i, "Missing span as the trail grew");
                var current = Path.Segments[2];
                Check(math.all(current.FlowA == previous.FlowA) && math.all(current.FlowB == previous.FlowB)
                    && math.all(current.Profile.xyw == previous.Profile.xyw) && Heat(current, .5f) == 0f
                    && math.all(current.Pattern == previous.Pattern) && math.all(current.AxisA == previous.AxisA),
                    "New smoke changed the texture or density of an existing cold span");
            }
        }

        private static void DriftAfterJet()
        {
            // A nearly stationary nozzle can deposit two parcels at the same
            // position. After the jet stops only turbulent drift separates them.
            var history = new SmokeTrailHistory(2);
            var knots = history.Sections;
            for (uint i = 0; i < 2; ++i)
            {
                float age = .5f - i * .1f;
                var k = new Knot {
                    Strip = 1, Sequence = i, TrailDistance = i, Profile = Profile(),
                    ExhaustVelocity = new float3(-300f,0f,0f), ExhaustStopAge = .12f,
                    Pull = new float3(0f,1f,0f), Wind = new float3(0f,0f,4f)
                };
                k.Advance(age,10f,1f);
                knots.Add(k);
            }
            CheckLayout(Path.Build(history,float3.zero,0f));
            var span = Path.Segments[0];
            Check(math.abs(span.FlowA.y - span.FlowB.y) > .4f && span.FlowA.z == span.FlowB.z,
                "Drifting parcels lost texture separation or slid through the wind");
        }

        private static void TinyGlowAndReversal()
        {
            var h = new SmokeTrailHistory(9);
            Add(h, 0, 0f, 1f);
            Add(h, 1, 80f, 0f);
            CheckLayout(Path.Build(h, new float3(0f, 0f, -30000f), 0.002f));
            Check(Heat(Path.Segments[0],.9999f) == 0f, "A sub-texel glow leaked into a long cold span");
            Add(h, 2, 79f, 0f, distance: 81f);
            CheckLayout(Path.Build(h, float3.zero, 0f));
        }

        private static void JetOpening()
        {
            var p = Profile();
            p.Width = .27f * MissileSmokePreset.WidthScale;
            p.ExhaustThrust = 90427.82f;
            new SmokeAppearance(16f,16f,20f).Apply(ref p);
            foreach (var mode in new[] { "powered", "zero thrust", "no expansion", "no jet" })
            {
                var profile = p;
                if (mode == "zero thrust") profile.ExhaustThrust = 0f;
                if (mode == "no expansion") profile.FirstStageScale = 1f;
                float stop = mode == "no jet" ? 0f : profile.PoweredExhaustSpeed / profile.ExhaustDeceleration;
                var h = new SmokeTrailHistory(13);
                Add(h,0,0f,.4f);
                Add(h,1,1f,0f);
                ref Knot k = ref h.Sections[0];
                k.Profile = profile;
                k.ExhaustStopAge = stop;
                float previous = 0f;
                for (int i = 0; i <= 300; i++)
                {
                    k.Age = .001f*i;
                    k.RefreshAppearance();
                    float size = k.Size;
                    Check(Path.Build(h,float3.zero,45.10227f) == 1, "Missing opening span");
                    float radius = Path.Segments[0].A.w;
                    Check(k.Size == size && radius >= previous-.00001f, "Jet shrank or changed shared history");
                    if (mode != "powered" || i == 0 || k.Age >= stop)
                        Check(math.abs(radius - .36f*size) < .00001f, "Opening changed the nozzle or mature smoke");
                    else
                    {
                        Check(radius <= .36f*profile.WidthAt(stop,stop) + .00001f, "Opening overshot its end radius");
                        if (i == 20) Check(radius > 1.8f*.36f*size, "Fresh plume opened too slowly");
                    }
                    previous = radius;
                }
            }
        }

        private static void MovingNozzle()
        {
            var h = new SmokeTrailHistory(13);
            var p = Profile();
            p.Width = .27f * MissileSmokePreset.WidthScale;
            p.ExhaustThrust = 90427.82f;
            p.FirstStageScale = 32f;
            p.ExpansionRate = 16f;
            float3 position = new float3(0f,0f,115f);
            const float dt = .02f;
            for (int i = 0; i < 80; ++i)
            {
                float t = i * dt;
                float speed = 8f + 42f * math.saturate(t);
                float theta = .73f * math.smoothstep(.31f,.88f,t);
                float3 direction = new float3(math.cos(theta),math.sin(theta),0);
                if (i > 0) position += direction * (speed*dt);
                h.Advance(dt,18.03f,1.01f);
                h.Record(position,-direction,dt,p,18.03f,direction*speed,1.01f);
                h.SetNozzleGuide(position,-direction,1.404f);
                int n = Path.Build(h,float3.zero,45.10227f);
                CheckLayout(n);
                Check(Path.Segments[n-1].AxisB.w == 0f, "Smoke extended past the live nozzle");
                if (n >= 2 && h.HasNozzleGuide && n == h.RenderCount-1)
                {
                    var baseSpan = Path.Segments[n-1];
                    var next = Path.Segments[n-2];
                    float a = math.distance(baseSpan.A.xyz,baseSpan.B.xyz);
                    float b = math.distance(next.A.xyz,next.B.xyz);
                    Check(math.abs(baseSpan.A.w - math.lerp(baseSpan.B.w,next.A.w,a/(a+b))) < .00001f,
                        "Shortening the nozzle guide pinched the jet");
                }
                for (int j = math.max(0,n-3); j < n; ++j)
                {
                    var s = Path.Segments[j];
                    float advance = math.dot(s.B.xyz - s.A.xyz, direction);
                    Check(advance > 0f, "Reversed nozzle span at frame " + i + ", distance " + advance);
                }
            }
            h.Break();
            h.Advance(.04f,18.03f,1.01f);
            int detached = Path.Build(h,float3.zero,45.10227f);
            CheckLayout(detached);
            var cap = Path.Segments[detached-1];
            Check(cap.AxisB.w > 0f && Heat(cap,1f) > 0f && Heat(cap,1f) < 1f,
                "Detached smoke needs a soft end while cooling");
            h.Advance(.15f,18.03f,1.01f);
            int cold = Path.Build(h,float3.zero,45.10227f);
            Check(Heat(Path.Segments[cold-1],1f) == 0f, "Stopped plume remained hot");
        }

        private static void DispersingCloud()
        {
            var h = new SmokeTrailHistory(13);
            var knots = h.Sections;
            var p = Profile();
            p.Width = .27f * MissileSmokePreset.WidthScale;
            p.FirstStageScale = 64f;
            p.ExpansionRate = 16f;
            var wind = new float3(20f,-3f,-8f);
            for (uint i = 0; i < 3; ++i)
            {
                Add(h,i,2f*i,23f);
                var k = knots[(int)i];
                k.Profile = p;
                k.Origin = k.Position;
                k.WindOffset = wind;
                k.TurbulenceOffset = new float3(i==1 ? 48f : 0f,3f*i,18f*i);
                k.Position += wind+k.TurbulenceOffset;
                k.RefreshAppearance();
                knots[(int)i] = k;
            }
            int n = Path.Build(h,float3.zero,0f);
            Check(n == 2, "Missing old smoke in a tight bend");
            CheckLayout(n);
            for (int i = 0; i < n; ++i)
            {
                var s = Path.Segments[i];
                Check(s.CloudA.w == 1f && s.CloudB.w == 1f, "Old smoke retained the young texture");
                Check(math.distance(s.CloudB.xyz-s.CloudA.xyz,s.B.xyz-s.A.xyz)<.0001f,
                    "Turbulent drift stretched the dispersed texture");
            }
            var before = Path.Segments[0].CloudA;
            for (int i = 0; i < 3; ++i)
            {
                var k = knots[i];
                k.WindOffset += wind;
                k.Position += wind;
                k.Size *= 2f;
                knots[i] = k;
            }
            Path.Build(h,new float3(0f,800f,5000f),0f);
            Check(math.distance(before,Path.Segments[0].CloudA)<.0001f,
                "Wind, width or a floating origin shift displaced the old texture");
            float last = 0f;
            for (int step = 0; step <= 700; ++step)
            {
                var k = knots[0];
                k.Age = step*.02f;
                knots[0] = k;
                Path.Build(h,float3.zero,0f);
                float blend = Path.Segments[0].CloudA.w;
                Check(blend >= last && blend-last < .004f && (step > 250 || blend==0f),
                    "Dispersal jumped or changed the fresh plume");
                last = blend;
            }
            Check(last == 1f, "Material never finished dispersing");
        }

        private static void WideRolls()
        {
            var p = Profile();
            p.Width = .27f * MissileSmokePreset.WidthScale;
            p.ExhaustThrust = 90427.82f;
            p.FirstStageScale = 32f;
            p.ExpansionRate = 16f;
            Check(p.VolumeRollScale() == 1f, "Normal emission changed the original roll spacing");
            p.FirstStageScale = 64f;
            p.ExpansionRate = 80f;
            p.EmitterScale = 2f;
            var h = new SmokeTrailHistory(13);
            var aft = new float3(-1f,0f,0f);
            for (int i = 0; i < 80; i++)
            {
                h.Advance(.02f,18.03f,1.01f);
                h.Record(new float3(.3f*i,0,0),aft,.02f,p,18.03f,-aft * 15f,1.01f);
            }
            CheckLayout(Path.Build(h,float3.zero,45f));
            var a = Path.Segments[0];
            Check(a.Pattern.w < .25f, "Oversized plumes should have wider folds");
            h.Advance(3f,18.03f,1.01f);
            CheckLayout(Path.Build(h,float3.zero,45f));
            var b = Path.Segments[0];
            Check(math.all(a.Pattern == b.Pattern) && b.A.w > a.A.w, "Expansion shifted the axial texture phase");
        }

        private static void PagedHistory()
        {
            var h = new SmokeTrailHistory(17);
            var knots = h.Sections;
            var k = new Knot { Profile = Profile() };
            var allocated = (Func<long>)Delegate.CreateDelegate(typeof(Func<long>),
                typeof(GC).GetMethod("GetAllocatedBytesForCurrentThread"));
            const int capacity = SmokeTrailHistory.Capacity;
            long peak = 0;
            for (uint i = 0; i < capacity; ++i)
            {
                k.Sequence = i;
                long before = allocated();
                knots.Add(in k);
                peak = Math.Max(peak, allocated()-before);
            }
            Check(peak < 8192, "History growth allocated an oversized block");
            long start = allocated();
            for (uint i = capacity; i < capacity+97; ++i)
            {
                k.Sequence = i;
                knots.Add(in k);
            }
            Check(allocated() == start && knots.Count == capacity && knots[0].Sequence == 97u,
                "Full history failed to reuse its oldest pages");

            // Expire a prefix and an interior span on each side of the physical wrap.
            knots[0].Age = knots[1].Age = knots[120].Age = knots[950].Age = 29.99f;
            h.Advance(.02f, 0f, 0f);
            Check(knots.Count == capacity-4, "Mixed lifetime expiry retained stale knots");
            for (int i = 0; i < knots.Count; ++i)
            {
                uint id = 99u+(uint)i+(i >= 118 ? 1u : 0u)+(i >= 947 ? 1u : 0u);
                Check(knots[i].Sequence == id && knots[i].Age == .02f, "History wrap changed age or order");
            }
            h.Advance(30f, 0f, 0f);
            Check(knots.Count == 0, "Empty page range retained old knots");
            knots.Add(in k);
            Check(knots.Count == 1 && knots[0].Sequence == k.Sequence, "Cannot reuse a drained history");
            Console.WriteLine("History page peak {0} bytes, no allocation on wrap.", peak);
        }

        // Independent reference using the farthest box corner in each normal direction.
        private static bool BoxVisible(Plane[] planes, float3 lo, float3 hi)
        {
            foreach (var plane in planes)
            {
                float3 normal = plane.normal;
                float3 corner = math.select(lo, hi, normal >= 0f);
                if (math.dot(corner, normal) + plane.distance < 0f) return false;
            }
            return true;
        }

        private static void FilteredPath()
        {
            var h = new SmokeTrailHistory(13);
            var knots = h.Sections;
            float3 origin = new float3(3300f, -455f, 12980f);
            for (int i = 0; i < 1024; ++i)
            {
                Add(h, (uint)i, i, (1023-i)*.02f, strip: i/233);
                var k = knots[i];
                k.Position += origin + new float3(32f*math.sin(i*.02f), 15f*math.sin(i*.05f), 0f);
                k.Size = 4f+math.sin(i*.015f)*2f;
                knots[i] = k;
            }
            var all = new VolumePath();
            int n = all.Build(h, origin, 28f);
            Benchmark(h, origin, 28f, n);
            var planes = new[] {
                new Plane(Vector3.right, 5f), new Plane(Vector3.left, 8f),
                new Plane(Vector3.up, 40f), new Plane(Vector3.down, 40f),
                new Plane(Vector3.forward, -90f), new Plane(Vector3.back, 970f)
            };
            foreach (var water in new[] { new Vector4(0f,1f,0f,-3f), new Vector4(0f,-1f,0f,3f),
                Vector4.zero, new Vector4(0f,1f,0f,-40f) })
            {
                int count = Path.Build(h, origin, 28f, planes, water);
                int expected = 0;
                for (int i = 0; i < n; ++i)
                {
                    var s = all.Segments[i];
                    float r = 2.22f * math.max(s.A.w, s.B.w);
                    float3 lo = math.min(s.A.xyz, s.B.xyz) - r;
                    float3 hi = math.max(s.A.xyz, s.B.xyz) + r;
                    if (math.any(lo > new float3(8f,40f,970f)) || math.any(hi < new float3(-5f,-40f,90f))) continue;
                    if (water.y > 0f && hi.y <= -water.w || water.y < 0f && lo.y >= water.w) continue;
                    Check(expected < count && s.Equals(Path.Segments[expected]),
                        "Culling changed the material, arc, glow or joint of a visible span");
                    ++expected;
                }
                Check(count == expected && count < n && (water.w == -40f || count > 0), "Unexpected filtered span count");
            }
            // Move a narrow, angled frustum across block boundaries and compare
            // the retained records with independent per-span clipping.
            for (int frame = 0; frame <= 24; ++frame)
            {
                float dx = frame - 12f;
                planes[0] = new Plane(new Vector3(1f, .35f, .013f), 2f+dx);
                planes[1] = new Plane(new Vector3(-1f, -.35f, .013f), 2f-dx);
                int count = Path.Build(h, origin, 28f, planes, Vector4.zero);
                int expected = 0;
                for (int i = 0; i < n; ++i)
                {
                    var s = all.Segments[i];
                    float pad = 2.22f * math.max(s.A.w, s.B.w);
                    float3 lo = math.min(s.A.xyz, s.B.xyz) - pad;
                    float3 hi = math.max(s.A.xyz, s.B.xyz) + pad;
                    if (!BoxVisible(planes, lo, hi)) continue;
                    Check(expected < count && s.Equals(Path.Segments[expected]),
                        "Angled frustum lost a visible endpoint or changed its material");
                    ++expected;
                }
                Check(count == expected && count > 0 && count < n, "Unexpected block visibility");
            }
            var allocated = (Func<long>)Delegate.CreateDelegate(typeof(Func<long>),
                typeof(GC).GetMethod("GetAllocatedBytesForCurrentThread"));
            var surface = Vector4.zero;
            long before = allocated();
            for (int i = 0; i < 100; ++i) Path.Build(h, origin, 28f, planes, surface);
            long bytes = allocated()-before;
            Check(bytes == 0, "Filtered path allocated managed memory");
            int expectedCount = Path.Build(h, origin, 28f, planes, surface);
            Parallel.For(0, 64, new ParallelOptions { MaxDegreeOfParallelism = 4 },
                () => new VolumePath(), (index, state, worker) =>
                {
                    int count = worker.Build(h, origin, 28f, planes, surface);
                    Check(count == expectedCount, "Parallel culling changed the visible span count");
                    for (int i = 0; i < count; ++i)
                        Check(worker.Segments[i].Equals(Path.Segments[i]), "Parallel culling changed a smoke span");
                    return worker;
                }, worker => { });
            Console.WriteLine("Filtered path matches full strip, {0} bytes in 100 builds.", bytes);
        }

        private static void NozzleLighting()
        {
            var field = new NozzleLightField();
            float range = math.sqrt(MissileSmokePreset.NozzleLightRangeSquared);
            var lamp = new float3(-3f,0f,0f);
            field.Add(lamp,MissileSmokePreset.NozzleLightIntensity,range);
            foreach (float x in new[] { 0f, 1f, 20f, 80f, 160f, 230f, 260f })
            {
                var p = lamp + new float3(x,0,0);
                float energy = MissileSmokePreset.NozzleSmokeEnergy(x*x);
                var probe = field.Probe(p);
                Check(math.abs(probe.w-energy/(1f+energy))<.00001f &&
                    math.abs(probe.w-field.Sample(p))<.00001f, "Volume and puff illumination differ");
                var dx = new float3(.05f,0,0);
                float slope = (field.Sample(p+dx)-field.Sample(p-dx))/.1f;
                Check(math.abs(probe.x-slope)<.00001f && probe.y==0 && probe.z==0,
                    "Light should brighten the side facing the nozzle");
            }
            var history = new SmokeTrailHistory(1);
            Add(history,0,10,9,x:1000);
            Add(history,1,20,9,x:1000);
            Add(history,2,30,9,x:1000);
            var origin = new float3(1000,0,0);
            int n = Path.Build(history,origin,0,null,default,field);
            var a = Path.Segments[0];
            Check(n==2 && a.Profile.z==0 && a.LightA.w>a.LightB.w && a.LightB.w>0 &&
                math.all(a.LightB==Path.Segments[1].LightA) && a.LightA.x<0,
                "Cold smoke must catch another engine's light across a floating origin shift");
            field.Add(new float3(3,0,0),MissileSmokePreset.NozzleLightIntensity,range);
            var both = field.Probe(new float3(0,0,10));
            Check(both.w>a.LightA.w && both.w<1 && math.abs(both.x)<.00001f,
                "Overlapping nozzle lamps should add without clipping or a directional seam");
            Parallel.For(0,64,i => Check(math.all(field.Probe(new float3(0,0,10))==both),
                "Nozzle snapshot changed during parallel sampling"));
            field.Clear();
            field.Add(lamp,0f,range);
            field.Add(lamp,1000f,float.NaN);
            Check(field.Empty, "Inactive lamps left entries in the light grid");
            Path.Build(history,origin,0);
            Check(math.all(Path.Segments[0].LightA==0) && math.all(Path.Segments[1].LightB==0),
                "Reused smoke records retained light after shutdown");
            field.Add(lamp,50f,5f);
            Check(field.Sample(lamp)>0 && field.Sample(lamp+new float3(0,0,5))==0,
                "Short-range lamp reached beyond its configured range");
        }

        public static void Main()
        {
            Check(Marshal.SizeOf<VolumePath.Segment>() == 224, "GPU layout");
            NozzleLighting();
            Check(Path.Build(new SmokeTrailHistory(1), float3.zero, 0f) == 0, "Empty trail");
            StripsAndBends();
            ShortGlow();
            JetOpening();
            SlowJet();
            GrowingTrail();
            DriftAfterJet();
            MovingNozzle();
            DispersingCloud();
            WideRolls();
            PagedHistory();
            FilteredPath();
            LongTrail();
            RecordedHistory();
            FullHistory();
            TinyGlowAndReversal();
            Console.WriteLine("Volume path tests passed.");
        }
    }
}
