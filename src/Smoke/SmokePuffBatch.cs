using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using UnityEngine;

namespace SP2MissileSmoke
{
    // Trails gather camera and scene data at 1000. Finish this frame's smoke before rendering.
    [DefaultExecutionOrder(1001)]
    internal sealed class SmokePuffBatch : MonoBehaviour
    {
        private static SmokePuffBatch _active;
        internal static readonly int Workers = Math.Min(8, Math.Max(1, Environment.ProcessorCount / 2));
        private readonly List<SmokePuffMesh> _pending = new List<SmokePuffMesh>(32);
        private VolumeSmoke _volume;
        private readonly ParallelOptions _options = new ParallelOptions {
            TaskScheduler = TaskScheduler.Default,
            MaxDegreeOfParallelism = Workers
        };
        private int _work, _lastFlush = -1, _next;
        private bool _ready, _serial;
        private Action<int> _prepare;

        internal static void Ensure(GameObject scene)
        {
            if (_active == null)
                _active = scene.AddComponent<SmokePuffBatch>();
        }

        private void Start()
        {
            _prepare = Prepare;
            _ready = true;
        }

        private static bool CanSchedule => _active != null && _active._ready && _active.isActiveAndEnabled &&
            _active._lastFlush != Time.frameCount;

        internal static bool QueueVolume(MissileSmokeMesh mesh, SmokeTrailHistory history, Camera camera,
            Unity.Mathematics.float3 origin, float glowLength, int layer)
        {
            if (!CanSchedule || camera == null || !MissileVisualSettings.PreferBetaSmoke) return false;
            if (_active._volume == null) _active._volume = new VolumeSmoke();
            bool accepted = _active._volume.Queue(mesh, history, camera, origin, glowLength, layer);
#if SP2_SMOKE_MONITOR
            if (accepted) SmokeMonitor.VolumeAccepted();
#endif
            return accepted;
        }

        internal static void Schedule(SmokePuffMesh mesh, int work)
        {
            // A component added late in the frame may not receive LateUpdate until the next frame.
            if (!CanSchedule)
            {
#if SP2_SMOKE_MONITOR
                long start = SmokeMonitor.Stamp();
#endif
                mesh.PreparePuffs();
#if SP2_SMOKE_MONITOR
                long submit = SmokeMonitor.Stamp();
#endif
                SmokePuffMesh.SubmitFrame(null, mesh);
#if SP2_SMOKE_MONITOR
                SmokeMonitor.Puffs(start, submit, 1);
#endif
                return;
            }
            _active._work += work;
            _active._pending.Add(mesh);
        }

        private void Prepare(int lane)
        {
            // A visible trail may cost much more than an adjacent off-screen one.
            // Claim jobs individually while keeping submission in original order.
            int index;
            while ((index = Interlocked.Increment(ref _next)) < _pending.Count)
                _pending[index].PreparePuffs();
        }

        private void LateUpdate()
        {
            // The volume pass may requeue this frame through the release renderer.
#if SP2_SMOKE_MONITOR
            long start = SmokeMonitor.Stamp();
#endif
            _volume?.Flush(Assets.Scripts.GameWorld.Instance?.SeaLevel);
#if SP2_SMOKE_MONITOR
            if (_volume != null) SmokeMonitor.VolumeFlushed(start);
#endif
            _lastFlush = Time.frameCount;
            if (_pending.Count == 0)
                return;
#if SP2_SMOKE_MONITOR
            start = SmokeMonitor.Stamp();
#endif
            try
            {
                SmokePuffMesh.ShareLightRange(_pending);
                bool parallel = !_serial && _options.MaxDegreeOfParallelism > 1 && _pending.Count >= 4 && _work >= 1024;
                if (parallel)
                {
                    try
                    {
                        // Only immutable light samples and per-trail CPU buffers are accessed here.
                        _next = -1;
                        Parallel.For(0, Math.Min(_pending.Count, Workers), _options, _prepare);
                    }
                    catch (Exception)
                    {
                        // The loop has joined. Rebuild from the same inputs before any GPU submission.
                        _serial = true;
                    }
                }
                if (!parallel || _serial)
                {
                    foreach (SmokePuffMesh mesh in _pending)
                    {
                        try { mesh.PreparePuffs(); }
                        catch (Exception) { mesh.SkipFrame(); }
                    }
                }
#if SP2_SMOKE_MONITOR
                long submit = SmokeMonitor.Stamp();
#endif
                SmokePuffMesh.SubmitFrame(_pending);
#if SP2_SMOKE_MONITOR
                SmokeMonitor.Puffs(start, submit, _pending.Count);
#endif
            }
            finally
            {
                Clear();
            }
        }

        private void Clear()
        {
            _pending.Clear();
            _work = 0;
        }

        private void OnDisable()
        {
            Clear();
            _volume?.Dispose();
            _volume = null;
        }

        private void OnDestroy()
        {
            if (_active != this) return;
#if SP2_SMOKE_MONITOR
            SmokeMonitor.SceneEnded();
#endif
            _active = null;
            SmokePuffMesh.ReleaseDrawSlots();
        }

        internal static void Shutdown()
        {
            if (_active != null)
            {
                _active.Clear();
                Destroy(_active);
            }
            _active = null;
        }
    }
}
