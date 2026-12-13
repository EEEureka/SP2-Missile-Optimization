using System;
using System.Collections.Generic;
using Assets.Scripts.Environment.Water;
using UnityEngine;

namespace SP2MissileOptimization.Water
{
    // Only near-surface visual samples enter these queues. Retries share the original point budget.
    internal sealed class SplashQueue
    {
        internal const int PointsPerFrame = 192;
        internal const int RetryPointsPerFrame = 32;
        internal const int ResultFrames = 8;
        private const int QueueFrames = 3;
        private const int RetryPointsPerSegment = 4;
        private readonly Queue<SurfaceSegment> _pending = new Queue<SurfaceSegment>();
        private readonly Queue<SurfaceSegment> _waiting = new Queue<SurfaceSegment>();
        private readonly Func<Vector3, bool> _waterAt;
        private readonly Action<SurfaceSegment, Vector3, float> _emit;
        internal bool AwaitingResults => _waiting.Count != 0;
        internal bool Active => AwaitingResults || _pending.Count != 0;
        internal int LastFrameQueries { get; private set; }
        internal int LastFrameRetries { get; private set; }

        internal SplashQueue(Func<Vector3, bool> waterAt, Action<SurfaceSegment, Vector3, float> emit)
        {
            _waterAt = waterAt;
            _emit = emit;
        }

        internal void Clear()
        {
            _pending.Clear();
            _waiting.Clear();
            LastFrameQueries = LastFrameRetries = 0;
        }

        internal void Enqueue(SurfaceSegment segment)
        {
            _pending.Enqueue(segment);
        }

        internal void Advance(int frame, WaterQueryManager manager, float? sea, bool flat, Vector3 origin)
        {
            LastFrameQueries = LastFrameRetries = 0;
            // One pass. An unanswered height delays only later segments of the same water effect.
            for (int left = _waiting.Count; left > 0; left--)
            {
                var s = _waiting.Dequeue();
                if (s.Owner.Done) continue;
                if (s.Sea != sea) continue;
                if (!Finish(s, frame, manager, flat, origin))
                {
                    s.Owner.WaitFrame = frame;
                    _waiting.Enqueue(s);
                }
            }

            LastFrameQueries = LastFrameRetries;
            while (_pending.Count > 0)
            {
                var s = _pending.Peek();
                if (s.Owner.Done || frame - s.Frame > QueueFrames)
                {
                    _pending.Dequeue();
                    continue;
                }
                if (!sea.HasValue || (!flat && manager == null)) break;
                int cost = flat ? 0 : s.FreshPointCount();
                if (LastFrameQueries + cost > PointsPerFrame) break;
                _pending.Dequeue();
                LastFrameQueries += cost;
                s.Sea = sea.Value;
                s.SubmittedFrame = frame;
                _waiting.Enqueue(s);
                foreach (var n in s.Nodes)
                {
                    n.Tip.Submit(manager, s.Sea, flat, origin);
                    n.Bottom.Submit(manager, s.Sea, flat, origin);
                }
            }
        }

        private bool Finish(SurfaceSegment s, int frame, WaterQueryManager manager, bool flat, Vector3 origin)
        {
            bool ready = s.AllReady;
            int age = frame - (s.RetryFrame < 0 ? s.SubmittedFrame : s.RetryFrame);
            // Preserve playback order without letting a previous timeout consume a later retry window.
            if (s.Owner.WaitFrame == frame)
            {
                if (ready || age < ResultFrames || s.FindCrossing(out _, out _)) return false;
            }
            else
            {
                if (!ready && age < ResultFrames && !s.HasEndpoints) return false;
                if (s.TryEmit(ref s.Owner.Done, _waterAt, out var hit, out float speed, out bool crossing))
                {
                    _emit(s, hit, speed);
                    return true;
                }
                if (ready || crossing) return true;
            }
            if (age < ResultFrames) return false;
            if (s.RetryFrame < 0 && !flat && age <= ResultFrames + QueueFrames)
            {
                int limit = s.NativeEntry ? 1 : RetryPointsPerSegment;
                if (manager == null || RetryPointsPerFrame - LastFrameRetries < limit) return false;
                LastFrameRetries += s.RetryMissing(manager, origin, limit);
                s.RetryFrame = frame;
                return false;
            }
            return true;
        }
    }
}
