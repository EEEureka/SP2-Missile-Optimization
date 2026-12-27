using System;
using Assets.Scripts.Environment.Wind;
using Assets.Scripts.Flight;
using Unity.Collections;
using Unity.Mathematics;

// CPU doubles keep the production sampler and history independent of Unity's native runtime.
namespace Unity.Collections
{
    internal enum Allocator { Persistent }

    internal struct NativeArray<T>
    {
        private T[] _items;
        internal static int Live, FailAfter = -1;
        internal int Length;
        internal bool IsCreated => _items != null;
        internal T this[int i] { get => _items[i]; set => _items[i] = value; }

        internal NativeArray(int length, Allocator allocator)
        {
            if (FailAfter == 0) throw new InvalidOperationException();
            if (FailAfter > 0) --FailAfter;
            _items = new T[length];
            Length = length;
            ++Live;
        }

        internal NativeArray<T> GetSubArray(int offset, int length)
        {
            if (offset != 0 || length > Length) throw new ArgumentOutOfRangeException();
            var slice = this;
            slice.Length = length;
            return slice;
        }

        internal void Dispose() { _items = null; --Live; }
    }
}

namespace Assets.Scripts.Flight
{
    internal sealed class FlightSceneScript
    {
        internal static FlightSceneScript Instance = new FlightSceneScript();
        internal object WindManager = new object();
    }
}

namespace Assets.Scripts.Environment.Wind
{
    internal sealed class WindQueryManager
    {
        internal static WindQueryManager Instance = new WindQueryManager();
        internal bool Fail;
        internal int Calls, Points;
        internal static float3 At(float3 p) => new float3(p.z+p.y, p.x*p.x, p.z*p.x);

        internal void QueryWindVelocity(NativeArray<float3> positions, NativeArray<float3> velocities)
        {
            ++Calls;
            Points = positions.Length;
            if (Points != velocities.Length) throw new ArgumentException();
            for (int i = 0; i < Points; ++i)
            {
                velocities[i] = At(positions[i]);
                if (Fail) throw new InvalidOperationException();
            }
        }
    }
}

namespace SP2MissileSmoke
{
    internal static class SmokeWindBatchTests
    {
        private static readonly float3 Origin = new float3(1500f, 230f, 710f);

        private static void Check(bool ok, string message)
        {
            if (!ok) throw new Exception(message);
        }

        private static SmokeTrailHistory Make(int id, int count)
        {
            var h = new SmokeTrailHistory((uint)id);
            for (int i = 0; i < count; ++i)
                h.Sections.Add(new SmokeTrailHistory.Knot { Position = Origin + new float3(i, id, i*id+1) });
            return h;
        }

        private static void Verify(SmokeTrailHistory history, bool zero = false)
        {
            var points = history.Sections;
            int n = Math.Min(points.Count, 9);
            int left = 0;
            for (int s = 0; s < n; ++s)
            {
                int right = s == 0 ? 0 : s*(points.Count-1)/(n-1);
                float3 a = WindQueryManager.At(points[left].Position-Origin);
                float3 b = WindQueryManager.At(points[right].Position-Origin);
                for (int i = s == 0 ? 0 : left+1; i <= right; ++i)
                {
                    float3 expected = s == 0 ? a : math.lerp(a, b, (float)(i-left)/(right-left));
                    Check(math.all(points[i].Wind == (zero ? float3.zero : expected)), "Wind values differ");
                }
                left = right;
            }
        }

        public static void Main()
        {
            var manager = WindQueryManager.Instance;
            var wind = new MissileSmokeWind[40];
            var trails = new SmokeTrailHistory[wind.Length];
            for (int i = 0; i < wind.Length; ++i)
            {
                wind[i] = new MissileSmokeWind();
                trails[i] = Make(i, 9+i);
            }
            void Run(float dt)
            {
                for (int i = 0; i < wind.Length; ++i) wind[i].Queue(trails[i], dt, 1f);
                MissileSmokeWind.Flush(Origin);
            }

            Run(.02f);
            Check(manager.Calls == 1 && manager.Points == 360, "Expected one 360-point synchronous query");
            foreach (var h in trails) Verify(h);
            using (var late = new MissileSmokeWind())
            {
                var one = Make(77, 1);
                late.Queue(one, .01f, 1f);
                Run(.0625f);
                Check(manager.Calls == 2 && manager.Points == 1, "New trail changed existing timers");
                Verify(one);
                late.Queue(one, .0625f, 1f);
                Run(.0625f);
                Check(manager.Calls == 3 && manager.Points == 360, "Independent sample period changed");
                late.Sample(one, .5f*Origin, .0625f, 1f);
                Check(math.all(one.Sections[0].Wind == WindQueryManager.At(one.Sections[0].Position-.5f*Origin)),
                    "Single sampler ignored the current floating origin");
                late.Sample(one, Origin, .01f, 0f);
                Verify(one, true);
                late.Sample(one, Origin, .01f, 1f);
                Verify(one);
            }
            for (int i = 0; i < 9; ++i) trails[i] = Make(i, i);
            Run(.125f);
            Check(manager.Points == 315, "Short trail offsets changed");
            foreach (var h in trails) Verify(h);
            FlightSceneScript.Instance.WindManager = null;
            Run(.125f);
            foreach (var h in trails) Verify(h, true);
            FlightSceneScript.Instance.WindManager = new object();
            Run(.125f);
            manager.Fail = true;
            Run(.125f);
            foreach (var h in trails) Verify(h, true);
            manager.Fail = false;
            MissileSmokeWind.Shutdown();
            NativeArray<float3>.FailAfter = 1;
            Run(.125f);
            Check(NativeArray<float3>.Live == 0, "Failed allocation leaked a position buffer");
            NativeArray<float3>.FailAfter = -1;
            Run(.125f);
            foreach (var h in trails) Verify(h);
            var allocated = (Func<long>)Delegate.CreateDelegate(typeof(Func<long>),
                typeof(GC).GetMethod("GetAllocatedBytesForCurrentThread"));
            long before = allocated();
            for (int i = 0; i < 100; ++i) Run(.125f);
            Check(allocated() == before && NativeArray<float3>.Live == 2, "Steady query allocated");
            foreach (var w in wind) { w.Dispose(); w.Dispose(); }
            Check(NativeArray<float3>.Live == 0, "Last owner did not release buffers");
            Console.WriteLine("Wind batch passed for 40 trails, independent timing, interpolation, recovery and cleanup.");
        }
    }
}
