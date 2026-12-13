using System;
using System.Collections.Generic;
using Assets.Scripts.Environment.Water;
using UnityEngine;

namespace Assets.Scripts.Environment.Water
{
    internal class WaterQueryManager
    {
        internal List<Action<float>> Callbacks = new List<Action<float>>();
        internal void QueryHeightDisplacement(Vector3 position, Action<float> callback) => Callbacks.Add(callback);
    }
}
namespace Assets.Scripts
{
    internal class GameWorld
    {
        internal static readonly GameWorld Instance = new GameWorld();
        internal Vector3 FloatingOriginOffset { get; set; }
        internal float? SeaLevel { get; set; } = 0f;
    }
}
namespace SP2MissileOptimization.Water
{
    internal static class MissileSplashHost
    {
        internal sealed class Track { internal bool Done; internal int WaitFrame = -1; }
        internal static bool AwaitingWaveResults => true;
    }

    // Count observed callbacks and query budgets only in the replay harness.
    internal sealed class ReplayQueue
    {
        private readonly SplashQueue _inner;
        internal int Queries, Retries, Columns, Submitted;
        internal int LastFrameQueries => _inner.LastFrameQueries;
        internal int LastFrameRetries => _inner.LastFrameRetries;
        internal bool Active => _inner.Active;

        internal ReplayQueue(Action<Vector3> onColumn = null)
        {
            _inner = new SplashQueue(_ => true, (segment, hit, speed) =>
            {
                Columns++;
                onColumn?.Invoke(hit);
            });
        }

        internal void Clear()
        {
            _inner.Clear();
            Queries = Retries = Columns = Submitted = 0;
        }

        internal void Enqueue(SurfaceSegment segment)
        {
            _inner.Enqueue(segment);
            Submitted++;
        }

        internal void Advance(int frame, WaterQueryManager manager, float? sea, bool flat, Vector3 origin)
        {
            _inner.Advance(frame, manager, sea, flat, origin);
            Queries += LastFrameQueries;
            Retries += LastFrameRetries;
        }
    }

    internal static class SplashReplayTests
    {
        private static int _checks;
        private static void Check(bool result, string label)
        {
            if (!result) throw new Exception(label);
            _checks++;
        }
        private static bool Close(float a, float b) => Math.Abs(a - b) < 0.001f;
        private static SurfaceNode Node(float x, float y, float time) =>
            new SurfaceNode(new Vector3(x, y + 0.25f, 0f), new Vector3(x, y, 0f), time);

        private static void Supply(SurfaceSegment segment, Func<Vector3, float> height)
        {
            var manager = new WaterQueryManager();
            foreach (var node in segment.Nodes)
            {
                foreach (var point in new[] { node.Tip, node.Bottom })
                {
                    point.Submit(manager, 0f, false, Vector3.zero);
                    point.Accept(height(point.Position), Vector3.zero, 0f);
                }
            }
        }

        private static void SweptSurface()
        {
            var remote = new SurfaceSegment(null, Node(0, 4, 5), Node(9, -2, 5.25f), 1, 10);
            Check(remote.FreshPointCount() == 4, "Two body probes at two positions");
            Supply(remote, p => 0f);
            Check(remote.AllReady && remote.FindCrossing(out _, out _), "Network snapshots enclose the surface");
            remote.FindCrossing(out var hit, out float speed);
            Check(Close(hit.x, 6f) && Close(hit.y, 0f), "First contact between ticks");
            Check(Close(speed, 24f), "Speed uses the snapshot timestamps");
            var delayed = new SurfaceSegment(null, remote.Nodes[0], remote.Nodes[1], 1, 40);
            delayed.FindCrossing(out var delayedHit, out float delayedSpeed);
            Check(hit == delayedHit && Close(speed, delayedSpeed), "Packet arrival frames do not change width or height");
            bool emitted = false;
            Check(!remote.TryEmit(ref emitted, _ => false, out _, out _, out _) && !emitted, "Subsurface terrain rejects a column");
            Check(remote.TryEmit(ref emitted, _ => true, out _, out _, out _) && emitted, "Confirmed exposed crossing emits");
            Check(!delayed.TryEmit(ref emitted, _ => true, out _, out _, out _), "Late callback or duplicate segment cannot emit twice");
            Check(delayed.FreshPointCount() == 0, "Already submitted endpoints use no point budget");

            var crest = new SurfaceSegment(null, Node(0, 0.5f, 0), Node(12, 0.5f, 1), SplashSweep.Intervals(Vector3.right * 12), 0);
            Supply(crest, p => p.x == 3 ? 1f : 0f);
            Check(crest.FindCrossing(out hit, out _) && Close(hit.x, 1.5f) && Close(hit.y, 0.5f), "Crest between two above-water endpoints");
            var trough = new SurfaceSegment(null, Node(0, -0.25f, 0), Node(4, -0.5f, 0.2f), 2, 0);
            Supply(trough, p => -1f);
            Check(!trough.FindCrossing(out _, out _), "Below the mean level but above the trough");
            var airborneEnd = new SurfaceSegment(null, Node(0, 1, 0), Node(2, 0.1f, 1), 1, 0);
            Supply(airborneEnd, p => 0f);
            Check(!airborneEnd.FindCrossing(out _, out _), "A track ending above water cannot produce spray");
            Check(!SplashSweep.Cross(2, -1, 0, out _, out _) && !SplashSweep.Cross(2, -1, -1, out _, out _), "Duplicate or old timestamps");
            Check(!SplashSweep.Cross(float.NaN, -1, 1, out _, out _), "Invalid input");
            Check(!SplashSweep.NearSurface(100, 200, 0, 8) && !SplashSweep.NearSurface(-100, -50, 0, 8), "High and submerged segments skip queries");
            Check(SplashSweep.NearSurface(-90, 100, 0, 8), "Fast surface crossing remains eligible");
            Check(SplashSweep.Intervals(Vector3.right * 900f) == SplashSweep.MaxIntervals, "Bounded sweep subdivision");
        }

        private static void PausedSnapshotReplay()
        {
            SurfaceNode previous = null;
            bool emitted = false;
            Vector3 hit = Vector3.zero;
            void Receive(float x, float y, float time, bool paused, SplashPoseStep expected)
            {
                var step = SplashSweep.ClassifyPose(previous != null, previous?.Time ?? 0f, time, paused);
                Check(step == expected, "Unexpected snapshot handling at " + time);
                if (step == SplashPoseStep.Ignore) return;
                var node = Node(x, y, time);
                if (step == SplashPoseStep.Sweep)
                {
                    var segment = new SurfaceSegment(null, previous, node, 1, 0);
                    Supply(segment, p => 0f);
                    if (segment.TryEmit(ref emitted, _ => true, out var point, out _, out _)) hit = point;
                }
                previous = node;
            }
            Receive(0, 3, 10, false, SplashPoseStep.Baseline);
            Receive(10, -1, 11, true, SplashPoseStep.Baseline);
            Receive(20, 3, 11, true, SplashPoseStep.Baseline);
            Receive(30, -2, 9, true, SplashPoseStep.Baseline);
            Receive(40, -1, 9.5f, false, SplashPoseStep.Sweep);
            Check(!emitted, "A pause correction across the surface must not cause spray after resume");
            Receive(50, 2, 10, false, SplashPoseStep.Sweep);
            Receive(60, -2, 10, false, SplashPoseStep.Ignore);
            Receive(60, -2, 9.75f, false, SplashPoseStep.Ignore);
            Receive(60, -2, float.NaN, true, SplashPoseStep.Ignore);
            Receive(70, -2, 10.5f, false, SplashPoseStep.Sweep);
            Check(emitted && Close(hit.x, 60), "A real crossing after resume uses the latest accepted pose");
            previous = null;
            emitted = false;
            Receive(0, -2, 15, false, SplashPoseStep.Baseline);
            Receive(10, 2, 15, true, SplashPoseStep.Baseline);
            Receive(30, -2, 15.5f, false, SplashPoseStep.Sweep);
            Check(emitted && Close(hit.x, 20), "The first moving frame after pause can still cross the surface");
        }

        private static void WaterValidity()
        {
            var q = new WaterQueryManager();
            var p = new WavePoint(new Vector3(0, 120, 0));
            p.Submit(q, 110f, true, Vector3.up * 100);
            Check(p.Valid && Close(p.Gap, 10), "Explicitly flat water honors the floating origin");
            p = new WavePoint(Vector3.up);
            p.Submit(q, 0f, false, Vector3.zero);
            q.Callbacks[0](0f);
            Check(!p.Valid, "Unqualified native zero is not a water sample");
            p.Accept(0f, Vector3.right, 0f);
            p.Accept(0f, Vector3.zero, 2f);
            Check(!p.Valid, "Reject shifted coordinate systems and sea-level changes");
            p.Accept(0f, Vector3.zero, 0f);
            Check(p.Valid && Close(p.Gap, 1f), "A confirmed zero result is valid");
            p.Submit(q, 0f, false, Vector3.zero);
            Check(q.Callbacks.Count == 1, "Neighbouring sweeps share their endpoint request");
        }

        // Replay the actual Harmony slot mapping, including missing slots and superseded requests.
        private static void Reply(WaterQueryManager manager, int start, int count, float height = 0f)
        {
            var slots = new List<(int, Action<float>)>();
            for (int i = start; i < start + count; i++) slots.Add((0, manager.Callbacks[i]));
            WaterResultsPatch.Prefix(slots, new float[] { height });
            foreach (var entry in slots) entry.Item2(height);
        }

        private static SurfaceSegment Segment(int frame, int intervals = 2) =>
            new SurfaceSegment(new MissileSplashHost.Track(), Node(0, 2, 0), Node(6, -1, 1), intervals, frame);

        private static void PartialResults()
        {
            var manager = new WaterQueryManager();
            Vector3 hit = default;
            var queue = new ReplayQueue(p => hit = p);
            var first = Segment(0);
            queue.Enqueue(first);
            queue.Advance(0, manager, 0, false, default);
            Reply(manager, 0, 2);
            Reply(manager, 4, 2);
            queue.Advance(1, manager, 0, false, default);
            Check(first.Owner.Done && Close(hit.x, 4) && Close(hit.y, 0), "Missing middle uses the two valid bounds");
            Check(!first.AllReady && queue.Columns == 1 && queue.Retries == 0, "No query needed for a bounded gap");
            Reply(manager, 2, 2);
            queue.Advance(2, manager, 0, false, default);
            Check(queue.Columns == 1 && !queue.Active, "Late middle must not duplicate a column");

            var mixed = Segment(0);
            mixed.Nodes[0].Tip.Accept(0, default, 0);
            mixed.Nodes[2].Bottom.Accept(0, default, 0);
            Check(!mixed.FindCrossing(out _, out _), "Never join disjoint sample series");
            mixed.Nodes[0].Bottom.Accept(0, default, 0);
            mixed.Nodes[1].Tip.Accept(0, default, 0);
            Check(mixed.FindCrossing(out hit, out float speed) && Close(hit.x, 4) && Close(speed, 3),
                "Compare contact times across different gap lengths");

            queue.Clear();
            manager.Callbacks.Clear();
            var missing = Segment(0, 1);
            var intact = Segment(0, 1);
            queue.Enqueue(missing);
            queue.Enqueue(intact);
            queue.Advance(0, manager, 0, false, default);
            Reply(manager, 0, 2);
            Reply(manager, 4, 4);
            queue.Advance(1, manager, 0, false, default);
            Check(!missing.Owner.Done && intact.Owner.Done, "Missing end cannot stall an unrelated splash");
            queue.Advance(SplashQueue.ResultFrames, manager, 0, false, default);
            Check(queue.LastFrameRetries == 2 && manager.Callbacks.Count == 10, "Only unanswered end probes retried");
            Reply(manager, 2, 2, -10);
            Check(!missing.AllReady, "Stale callback cannot replace a retry result");
            Reply(manager, 8, 2);
            queue.Advance(9, manager, 0, false, default);
            Check(missing.Owner.Done && queue.Columns == 2, "Recovered end confirms one crossing");

            queue.Clear();
            manager.Callbacks.Clear();
            var shared = Node(1, 1, 1);
            var track = new MissileSplashHost.Track();
            queue.Enqueue(new SurfaceSegment(track, Node(0, 2, 0), shared, 1, 0));
            queue.Enqueue(new SurfaceSegment(track, shared, Node(2, -1, 2), 1, 0));
            queue.Advance(0, manager, 0, false, default);
            queue.Advance(8, manager, 0, false, default);
            Check(queue.LastFrameRetries == 6 && manager.Callbacks.Count == 12, "Two spans retry the shared end only once");
            Reply(manager, 8, 4);
            queue.Advance(9, manager, 0, false, default);
            Check(!track.Done, "Earlier incomplete span retains playback priority");
            queue.Advance(16, manager, 0, false, default);
            Check(track.Done && queue.Columns == 1 && !queue.Active, "Later span keeps its own retry window");

            queue.Clear();
            manager.Callbacks.Clear();
            queue.Enqueue(Segment(0));
            queue.Advance(0, manager, 0, false, default);
            queue.Advance(8, manager, 0, false, default);
            Reply(manager, 6, 4);
            queue.Advance(9, manager, 0, false, default);
            Check(queue.Columns == 1 && queue.Retries == 4, "A dropped batch recovers its bounds first");

            queue.Clear();
            queue.Enqueue(Segment(0));
            queue.Advance(0, null, 0, true, default);
            queue.Advance(1, null, 0, true, default);
            Check(queue.Columns == 1 && queue.Queries == 0, "Explicit flat water bypasses the query manager");
            queue.Clear();
            queue.Enqueue(Segment(0));
            queue.Advance(0, manager, 0, false, default);
            queue.Advance(1, manager, 2, false, default);
            Check(!queue.Active && queue.Columns == 0, "Sea changes discard old queries");
        }

        private static void Budget()
        {
            var manager = new WaterQueryManager();
            var queue = new ReplayQueue();
            for (int i = 0; i < 30; i++) queue.Enqueue(Segment(0, 8));
            int peak = 0, retries = 0;
            for (int f = 0; f < 24; f++)
            {
                int start = manager.Callbacks.Count;
                queue.Advance(f, manager, 0, false, default);
                int sent = manager.Callbacks.Count - start;
                peak = Math.Max(peak, sent);
                retries = Math.Max(retries, queue.LastFrameRetries);
                Check(sent == queue.LastFrameQueries && sent <= 192 && queue.LastFrameRetries <= 32, "Global sample budget");
                // Drop every initial batch. Only the retried endpoints arrive.
                if (f >= 8 && sent > 0) Reply(manager, start, sent);
            }
            Check(queue.Columns == 30 && queue.Retries == 120 && !queue.Active, "30 concurrent columns recovered");
            Console.WriteLine($"PASS 30 simultaneous crossings, lost initial replies, peak {peak} points/frame including up to {retries} retries");

            queue.Clear();
            manager.Callbacks.Clear();
            for (int i = 0; i < 30; i++) queue.Enqueue(Segment(0, 8));
            // The last wave arrives on frame 8. Each attempt has up to 3 queued frames and 8 result frames.
            for (int f = 0; f <= 8 + 2 * (3 + SplashQueue.ResultFrames); f++)
            {
                if (f == 8) for (int i = 0; i < 30; i++) queue.Enqueue(Segment(f, 8));
                queue.Advance(f, manager, 0, false, default);
                Check(queue.LastFrameQueries <= 192 && queue.LastFrameRetries <= 32, "Concurrent retries and fresh submissions");
            }
            Check(!queue.Active && queue.Columns == 0 && queue.Retries <= 240 &&
                queue.Submitted == 60, "Permanent outage drains without invented splashes");
        }

        private static void DisplaySamples()
        {
            var history = new SplashDisplayHistory();
            void Add(float y, float time, float x = 0) =>
                history.Record(new Vector3(x, y + 0.25f, 0), new Vector3(x, y, 0), time, 0, 2);
            Add(1f, 0);
            Add(0.5f, 0.1f);
            Add(-0.4f, 0.2f);
            Add(-0.6f, 0.3f);
            var track = new MissileSplashHost.Track();
            var last = history.TakeSegment(track, 10, 0.3f, 0, true, false);
            Check(last != null && history.TakeSegment(track, 10, 0.3f, 0, true, false) == null, "One final display segment");
            Supply(last, _ => 0);
            Check(last.FindCrossing(out _, out _), "Overlapping display window preserves an earlier crossing");
            var queue = new ReplayQueue();
            queue.Enqueue(new SurfaceSegment(track, Node(0, 2, 0), Node(1, -1, 1), 1, 10));
            queue.Enqueue(last);
            queue.Advance(10, null, 0, true, default);
            queue.Advance(11, null, 0, true, default);
            Check(queue.Columns == 1 && !queue.Active, "Remote and display samples share one column");
            history = default;
            Add(1, 0);
            Add(0.5f, 0.1f);
            last = history.TakeSegment(track, 10, 0.1f, 0, true, false);
            Supply(last, _ => 0);
            Check(!last.FindCrossing(out _, out _), "A disappearing airborne object produces no water column");
            history = default;
            Add(1, 0);
            Add(-1, 0.1f, 110);
            Check(history.TakeSegment(track, 10, 0.1f, 0, true, false) == null, "Discard display jumps");
            history = default;
            Add(1, 0);
            Add(-1, 0.1f);
            Check(history.TakeSegment(track, 10, 0.5f, 0, true, false) == null, "Do not reuse stale display poses");
        }

        private static void NativeEntries()
        {
            var manager = new WaterQueryManager();
            Vector3 hit = default;
            var queue = new ReplayQueue(p => hit = p);
            for (int i = 0; i < 30; i++)
                queue.Enqueue(new SurfaceSegment(new MissileSplashHost.Track(), new Vector3(i, -1f, 3f), 40f, 0));
            queue.Advance(0, manager, 0, false, default);
            Check(queue.LastFrameQueries == 30 && manager.Callbacks.Count == 30, "One query per native contact");
            queue.Advance(SplashQueue.ResultFrames, manager, 0, false, default);
            Check(queue.LastFrameRetries == 30 && queue.Columns == 0,
                "A lost contact batch must retry once and stay within budget");
            Reply(manager, 0, 30);
            queue.Advance(SplashQueue.ResultFrames + 1, manager, 0, false, default);
            Check(queue.Columns == 0, "Superseded contact callback was accepted");
            Reply(manager, 30, 30, 0.8f);
            queue.Advance(SplashQueue.ResultFrames + 2, manager, 0, false, default);
            Check(queue.Columns == 30 && Close(hit.y, 0.8f) && !queue.Active,
                "High wave not restored after retry");
            queue.Clear();
            queue.Enqueue(new SurfaceSegment(new MissileSplashHost.Track(), new Vector3(7, 4, 1), 0f, 0));
            Vector3 origin = new Vector3(5000, 300, 1000);
            queue.Advance(0, null, 5, true, origin);
            queue.Advance(1, null, 5, true, origin);
            Check(queue.Queries == 0 && queue.Columns == 1 && Close(hit.y, 5),
                "Flat water contact after a floating origin shift");
        }

        private static void CloseView()
        {
            const int size = 64;
            var mask = SplashBillboards.FoamPixels(size);
            int coverage = 0;
            for (int i = 0; i < mask.Length; i++)
            {
                if (mask[i].r != 255 || mask[i].g != 255 || mask[i].b != 255)
                    throw new Exception("Transparent texels may darken filtered spray");
                if ((i < size || i >= mask.Length - size || i % size == 0 || i % size == size - 1) && mask[i].a != 0)
                    throw new Exception("Foam edge is not transparent");
                coverage += mask[i].a;
            }
            float alpha = coverage / (255f * mask.Length);
            Check(alpha > 0.24f && alpha < 0.55f && mask[size / 2 + size * size / 2].a > 190,
                "Water spray needs a visible core and soft edges at small mip levels");
            var mesh = new SplashBillboards();
            var drops = new ParticleSystem.Particle[48];
            var profile = new SplashProfile(3f, 0.25f, 40f);
            Vector3 hit = new Vector3(16300, 0.5f, -2100);
            foreach (float range in new[] { 16f, 55f })
            {
                var v = SplashVisibility.Evaluate(profile, range, 1200, 1.73205f, false);
                foreach (float age in new[] { 0.02f, profile.RiseTime, profile.RiseTime + 0.2f })
                {
                    int count = SplashDroplets.Append(drops, 0, hit, Vector2.right, profile, age, v);
                    mesh.Begin();
                    mesh.AppendClassic(drops, count, Vector3.right, Vector3.up, 1f);
                    Check(count > 0 && mesh.Vertices.Count == 4 * count && mesh.Colors.Count == 4 * count &&
                        mesh.Indices.Count >= 6 * count && mesh.UV.Count >= 4 * count, "Incomplete geometry for follow view");
                    for (int i = 0; i < 6 * count; i++)
                        if (mesh.Indices[i] < 0 || mesh.Indices[i] >= 4 * count) throw new Exception("Stale index");
                    float halfWidth = 0.5f * (mesh.Vertices[2] - mesh.Vertices[1]).magnitude;
                    Check((0.5f * (mesh.Vertices[0] + mesh.Vertices[2]) - drops[0].position).sqrMagnitude < 0.0001f &&
                        halfWidth * 1200 * 1.73205f / range > 5f && mesh.Colors[0].a > 0,
                        "Spray lost at the water surface away from world origin");
                    mesh.Begin();
                    mesh.AppendClassic(drops, count, Vector3.right, Vector3.forward, 1f);
                    Check(Close(mesh.Vertices[0].y, drops[0].position.y) && Close(mesh.Vertices[2].y, drops[0].position.y)
                        && (mesh.Vertices[2] - mesh.Vertices[1]).sqrMagnitude > 0.01f,
                        "Top-down camera flattened the spray into a line");
                }
            }
            mesh.Begin();
            mesh.AppendClassic(drops, 0, Vector3.right, Vector3.up, 1f);
            Check(mesh.Vertices.Count == 0 && mesh.Colors.Count == 0, "Old spray remained after the last drop");
            Console.WriteLine($"PASS close view at 16 m and 55 m, rise, peak, fall and top-down view. Mean mask alpha {alpha:F3}");
        }

        // The PNG starts at the upper left. Unity UVs start at the lower left.
        private static int AtlasTile(Vector2 uv) => (1 - (int)(uv.y * 2)) * 4 + (int)(uv.x * 4);

        private static int InspectLayers(SplashBillboards mesh, float waterY, bool checkMirror)
        {
            int n = mesh.Vertices.Count;
            Check(n > 0 && n % 4 == 0 && mesh.Colors.Count == n && mesh.UV.Count == n &&
                mesh.Indices.Count >= n / 4 * 6, "Incomplete layered spray mesh");
            int tiles = 0;
            bool normal = false, mirrored = false;
            for (int i = 0; i < n; i += 4)
            {
                int tile = AtlasTile(mesh.UV[i]);
                if (tile < 0 || tile >= 8) throw new Exception("Unknown spray tile");
                tiles |= 1 << tile;
                var p = mesh.Vertices[i];
                var area = Vector3.Cross(mesh.Vertices[i + 1] - p, mesh.Vertices[i + 3] - p);
                if (!(area.sqrMagnitude > 0f)) throw new Exception("Degenerate spray quad");
                for (int j = i; j < i + 4; j++)
                {
                    Vector2 uv = mesh.UV[j];
                    float u = uv.x * 4 - tile % 4, v = uv.y * 2 - (1 - tile / 4);
                    if (!(u > 0 && u < 1 && v > 0 && v < 1)) throw new Exception("UV touched a neighbouring spray tile");
                    Vector3 point = mesh.Vertices[j];
                    if (!SplashSweep.Finite(point)) throw new Exception("Invalid V2 vertex");
                    if (tile >= 6 && (!Close(point.y, p.y) || Math.Abs(point.y - waterY) > 0.25f))
                        throw new Exception("Surface foam left the water plane");
                }
                if (tile < 4)
                {
                    normal |= mesh.UV[i].x < mesh.UV[i + 3].x;
                    mirrored |= mesh.UV[i].x > mesh.UV[i + 3].x;
                    if (mesh.UV[i].y >= mesh.UV[i + 1].y) throw new Exception("Water jet is upside down");
                }
                int offset = i / 4 * 6;
                for (int j = offset; j < offset + 6; j++)
                    if (mesh.Indices[j] < i || mesh.Indices[j] >= i + 4) throw new Exception("Index crosses spray quads");
            }
            if (checkMirror) Check(normal && mirrored, "Missing mirrored jet variants");
            return tiles;
        }

        private static void LayeredSpray()
        {
            var mesh = new SplashBillboards();
            var drops = new ParticleSystem.Particle[SplashVisibility.FullCount];
            var profile = new SplashProfile(3f, 0.25f, 40f);
            var near = SplashVisibility.Evaluate(profile, 16f, 1200f, 1.73f, false);
            var hit = new Vector3(12, 2.4f, -7);
            void Add(Vector3 at, float age, Vector3 right, Vector3 up, float detail = 1f)
            {
                int count = SplashDroplets.Append(drops, 0, at, Vector2.right, profile, age, near);
                mesh.AppendLayers(drops, count, at, Vector2.right, profile, age, right, up, 1f, detail);
            }
            Check(SplashLayers.Weight(16f) == 0 && SplashLayers.Weight(40f) == 1 &&
                SplashLayers.Weight(28f) > 0 && SplashLayers.Weight(28f) < 1, "Missing blend into V2");
            Check(SplashLayers.Detail(40f) == 0 && SplashLayers.Detail(100f) == 1 &&
                SplashLayers.Detail(70f) > 0 && SplashLayers.Detail(70f) < 1, "Missing fine spray transition");
            mesh.Begin();
            Add(hit, profile.RiseTime, Vector3.right, Vector3.up);
            Check(InspectLayers(mesh, hit.y, true) == 0xff, "Expected four jets, two spray layers and two foam tiles");
            float ringDiameter = (mesh.Vertices[3] - mesh.Vertices[0]).magnitude;
            Check(AtlasTile(mesh.UV[0]) == 7 && Close(ringDiameter, 2.5f * (0.85f + Mathf.Sqrt(0.45f) * 6.1f)),
                "Foam ring expands around the same contact by 2.5x");
            int full = mesh.Vertices.Count;
            mesh.Begin();
            Add(hit, profile.RiseTime, Vector3.right, Vector3.up, 0f);
            Check(mesh.Vertices.Count < full && (InspectLayers(mesh, hit.y, false) & 15) == 15,
                "Lower detail should retain the jets with fewer quads");
            mesh.Begin();
            Add(hit, profile.RiseTime, Vector3.right, Vector3.forward);
            Check((InspectLayers(mesh, hit.y, false) & 15) == 15, "Vertical view lost water jets");
            mesh.Begin();
            Add(hit, profile.RiseTime, Vector3.up, Vector3.left);
            Check((InspectLayers(mesh, hit.y, false) & 15) == 15, "Rolled view lost water jets");
            mesh.Begin();
            for (int i = 0; i < 30; i++) Add(hit + Vector3.right * (12f * i), profile.RiseTime, Vector3.right, Vector3.up);
            Check(mesh.Vertices.Count == 30 * full && mesh.Vertices.Count < 65536 &&
                InspectLayers(mesh, hit.y, false) == 0xff, "Thirty V2 columns must append without stale or missing geometry");
            float end = SplashLayers.Duration(profile);
            Check(Close(end, profile.Duration + 0.42f), "Unexpected residual foam lifetime");
            mesh.Begin();
            Add(hit, end - 0.18f, Vector3.right, Vector3.up);
            int foam = InspectLayers(mesh, hit.y, false);
            Check((foam & 0xc0) != 0 && (foam & 0x3f) == 0, "Only surface foam should remain after the spray lands");
            mesh.Begin();
            Add(hit, end + 0.01f, Vector3.right, Vector3.up);
            Check(mesh.Vertices.Count == 0 && mesh.UV.Count == 0 && mesh.Colors.Count == 0, "Expired foam survived reset");
            Console.WriteLine($"PASS V2 tiles, foam, roll, overhead and detail transitions. 30 near columns use {30 * full} vertices at peak");
        }

        private static void Visibility()
        {
            var a = new SplashProfile(3, 0.25f, 40);
            var near = SplashVisibility.Evaluate(a, 100, 1080, 1.73f, false);
            var far = SplashVisibility.Evaluate(a, 3000, 1080, 1.73f, false);
            Check(near.HeightScale == 1 && near.WidthScale == 1 && near.DropletScale == 1 && near.DropletCount == 48,
                "Full detail and original size nearby");
            Check(far.HeightScale > 1 && far.WidthScale > 1 && far.DropletScale > 1 && far.DropletCount == 24,
                "Distant columns expand without extra particles");
            var small = SplashVisibility.Evaluate(a, 3000, 360, 1.73f, false);
            Check(small.HeightScale >= far.HeightScale && small.WidthScale >= far.WidthScale, "Small flight inset projection");
            var buffer = new ParticleSystem.Particle[30 * 48];
            Vector3 water = new Vector3(4f, -1f, 100f);
            int total = SplashDroplets.Append(buffer, 0, water, Vector2.right, a, a.RiseTime, near);
            Check(total == 48 && Close(buffer[47].position.y, water.y + 9f * 2.5f),
                "2.5x peak measured from the water surface with the original particle count");
            Vector3 offset = buffer[47].position - water;
            Check(Close(Mathf.Sqrt(offset.x * offset.x + offset.z * offset.z), 2.6f * 0.1f * 2.5f) &&
                Close(buffer[47].startSize, 2.6f * 0.25f * 2.5f), "Spray radius and droplet diameter both scale by 2.5x");
            Check(Close(a.RiseTime, 0.45f) && Close(a.Duration, 1.2f) && Close(SplashLayers.Duration(a), 1.62f),
                "Visual sizing must not retime the rise, fall or residual foam");
            Check(SplashDroplets.Append(buffer, 0, water, Vector2.right, a, a.Duration + 0.1f, far) == 0,
                "Distant spray ends at the same age");
            total = 0;
            for (int i = 0; i < 30; i++)
                total = SplashDroplets.Append(buffer, total, water, Vector2.right, a, a.RiseTime, far);
            Check(total == 720 && Close(buffer[total - 1].position.y, water.y + 2.5f * a.Height * far.HeightScale),
                "Thirty distant columns retain their peaks using half the buffer");
            for (int i = 0; i < total; i++)
                if (buffer[i].position.y <= water.y || buffer[i].startColor.a == 0 || !(buffer[i].startSize > 0f))
                    throw new Exception("Particle below water or invisible");
            int falling = SplashDroplets.Append(buffer, 0, water, Vector2.right, a, a.RiseTime + 0.2f, far);
            Check(falling > 0 && falling < 24 && Close(buffer[falling - 1].position.y,
                water.y + (9f - 12f * 0.2f) * 2.5f * far.HeightScale),
                "Distant spray falls and loses droplets");
            Console.WriteLine("PASS Unity particle buffer, 30 distant peaks use 720 particles instead of 1440");
            var ortho = SplashVisibility.Evaluate(a, 50, 1080, 0.001f, true);
            Check(ortho.HeightScale == SplashVisibility.Evaluate(a, 5000, 1080, -0.001f, true).HeightScale,
                "Orthographic size is independent of depth");
            Check(SplashVisibility.Evaluate(a, 3000, 0, 1, false).HeightScale == 1 &&
                SplashVisibility.Evaluate(a, -10, 1080, 1, false).DropletScale == 1, "Invalid projection fallback");
            var extreme = SplashVisibility.Evaluate(a, 1e7f, 240, 1, false);
            Check(extreme.HeightScale <= SplashVisibility.MaxHeightScale && extreme.WidthScale <= SplashVisibility.MaxWidthScale &&
                extreme.DropletScale <= SplashVisibility.MaxDropletScale, "Visibility compensation is bounded");
            foreach (float distance in new[] { 100f, 1000f, 3000f, 5000f, 10000f })
            {
                var v = SplashVisibility.Evaluate(a, distance, 1200, 1.73205f, false);
                float px = a.VisualHeight * 600 * 1.73205f / distance;
                Check(px * v.HeightScale >= 27.5f && a.VisualWidth * 0.25f * 600 * 1.73205f / distance * v.DropletScale >= 5f,
                    "Reference splash should stay legible within the tested view");
                Console.WriteLine($"1200 px, 60 deg, {distance} m, peak {px:F2} -> {px*v.HeightScale:F2} px, {v.DropletCount} droplets");
            }
        }

        private static void Animation()
        {
            var a = new SplashProfile(3, 0.25f, 40);
            var fast = new SplashProfile(3, 0.25f, 120);
            var big = new SplashProfile(6, 0.5f, 40);
            Check(a.Height < fast.Height && a.Width < fast.Width && a.RiseTime > fast.RiseTime, "Faster entry increases spray");
            Check(a.Height < big.Height && a.Width < big.Width && a.RiseTime < big.RiseTime, "Larger body increases spray");
            Check(Close(a.DropletHeight(1, a.RiseTime + 0.2f), a.Height - 0.2f * SplashProfile.FallSpeed), "Fall uses metres per second");
            Check(Close(a.Height - a.DropletHeight(1, a.RiseTime + 0.2f), big.Height - big.DropletHeight(1, big.RiseTime + 0.2f)), "Different peaks fall equally far over equal time");
            Check(big.Duration - big.RiseTime > a.Duration - a.RiseTime && Close(a.DropletHeight(1, a.Duration), 0f), "A higher peak takes longer to return");
        }

        public static void Main()
        {
            SweptSurface();
            PausedSnapshotReplay();
            WaterValidity();
            PartialResults();
            Budget();
            DisplaySamples();
            Visibility();
            CloseView();
            LayeredSpray();
            NativeEntries();
            Animation();
            Console.WriteLine("PASS splash crossing, query validity and animation (" + _checks + " checks)");
        }
    }
}
