using System;
using System.Collections.Generic;
using Assets.Scripts;
using Assets.Scripts.Environment.Water;
using HarmonyLib;
using UnityEngine;

namespace SP2MissileOptimization.Water
{
    // Grid slots are shared with the stock queries. Its public callback alone cannot
    // distinguish a successful zero from an over-budget request or a missing provider.
    internal sealed class WavePoint
    {
        internal readonly Vector3 Position;
        internal bool Valid { get; private set; }
        internal float Gap { get; private set; }
        private byte _attempts;
        private Action<float> _callback;
        internal bool NeedsQuery => _attempts == 0;
        internal bool CanRetry => !Valid && _attempts == 1;
        private Vector3 _origin;
        private float _sea;

        internal WavePoint(Vector3 position) { Position = position; }

        internal void Submit(WaterQueryManager manager, float sea, bool flat, Vector3 origin, bool retry = false)
        {
            if (retry ? !CanRetry || _sea != sea : !NeedsQuery) return;
            _attempts++;
            _sea = sea;
            _origin = origin;
            if (flat) Accept(sea - origin.y, origin, sea);
            else
            {
                // A new delegate identifies each attempt, even if the floating origin changed.
                _callback = new Action<float>(OnNativeCallback);
                manager.QueryHeightDisplacement(Position - origin, _callback);
            }
        }

        private void OnNativeCallback(float ignored) { }

        internal void Accept(float floatingHeight, Vector3 currentOrigin, float? currentSea, Action<float> callback = null)
        {
            if (Valid || (callback != null && !ReferenceEquals(callback, _callback)) ||
                _origin != currentOrigin || !SplashSweep.Finite(floatingHeight) || currentSea != _sea) return;
            Gap = Position.y - (floatingHeight + currentOrigin.y);
            Valid = true;
            _callback = null;
        }
    }

    [HarmonyPatch]
    internal static class WaterResultsPatch
    {
        private static System.Reflection.MethodBase TargetMethod() =>
            AccessTools.Method(AccessTools.Inner(typeof(WaterQueryManager), "WaterHeightQueryFrame"), "ApplyQueryResults");

        internal static void Prefix(List<ValueTuple<int, Action<float>>> ____queries, float[] ____queryResults)
        {
            if (!MissileSplashHost.AwaitingWaveResults) return;
            Vector3 origin = GameWorld.Instance.FloatingOriginOffset;
            float? sea = GameWorld.Instance.SeaLevel;
            foreach (var slot in ____queries)
                if (slot.Item2.Target is WavePoint point) point.Accept(____queryResults[slot.Item1], origin, sea, slot.Item2);
        }
    }

    internal sealed class SurfaceNode
    {
        internal readonly WavePoint Tip, Bottom;
        internal readonly float Time;
        internal SurfaceNode(Vector3 tip, Vector3 bottom, float time)
        {
            Tip = new WavePoint(tip);
            Bottom = new WavePoint(bottom);
            Time = time;
        }

        // A native entry is a single collider contact. Both references share one wave request.
        internal SurfaceNode(Vector3 contact)
        {
            Tip = Bottom = new WavePoint(contact);
        }
    }

    // Display positions use local animation time. Never mix them with the network clock.
    internal struct SplashDisplayHistory
    {
        private const float MaxGap = 0.25f;
        private struct Pose
        {
            internal Vector3 Tip, Bottom;
            internal float Time;
            internal SurfaceNode Node() => new SurfaceNode(Tip, Bottom, Time);
        }
        private Pose _last, _start, _recent, _end;
        private bool _hasPose, _hasSpan;

        internal void Record(Vector3 tip, Vector3 bottom, float time, float sea, float amplitude)
        {
            if (!SplashSweep.Finite(tip) || !SplashSweep.Finite(bottom) || !SplashSweep.Finite(time))
            {
                this = default;
                return;
            }
            var next = new Pose { Tip = tip, Bottom = bottom, Time = time };
            float dt = time - _last.Time;
            if (!_hasPose || dt < 0f || dt > MaxGap || (tip - _last.Tip).sqrMagnitude > 10000f)
                _hasSpan = false;
            else if (dt > 0f && (bottom.y < _last.Bottom.y || tip.y < _last.Tip.y) &&
                SplashSweep.NearSurface(Mathf.Min(tip.y, bottom.y), Mathf.Max(_last.Tip.y, _last.Bottom.y), sea, amplitude))
            {
                if (!_hasSpan || _end.Time != _last.Time) _start = _recent = _last;
                // Overlap short spans so rolling the window forward retains the last descent.
                if (time - _start.Time > MaxGap) _start = time - _recent.Time <= MaxGap ? _recent : _last;
                if (time - _recent.Time > MaxGap * 0.5f) _recent = _last;
                _end = next;
                _hasSpan = true;
            }
            _last = next;
            _hasPose = true;
        }

        internal SurfaceSegment TakeSegment(MissileSplashHost.Track owner, int frame, float time,
            float sea, bool final, bool networkSampled)
        {
            if (!_hasSpan || time < _end.Time || time - _end.Time > MaxGap) return null;
            // A remote visual can move between snapshots, or disappear without a final one.
            // Use the mean level only to prioritize a request. Actual wave samples decide playback.
            bool urgent = (_start.Bottom.y > sea && _end.Bottom.y <= sea) ||
                (_start.Tip.y > sea && _end.Tip.y <= sea);
            if (!final && !urgent && (networkSampled || time - _start.Time < 1f / 30f)) return null;
            _hasSpan = false;
            return new SurfaceSegment(owner, _start.Node(), _end.Node(),
                SplashSweep.Intervals(_end.Tip - _start.Tip), frame);
        }
    }

    internal sealed class SurfaceSegment
    {
        private readonly SurfaceNode _first, _last;
        private readonly int _intervals;
        private SurfaceNode[] _nodes;
        internal SurfaceNode[] Nodes => _nodes ?? (_nodes = BuildNodes());
        internal readonly MissileSplashHost.Track Owner;
        internal readonly int Frame;
        internal int SubmittedFrame = -1;
        internal float Sea;
        internal int RetryFrame = -1;
        private readonly float _entrySpeed;
        internal bool NativeEntry => _intervals == 0;

        internal SurfaceSegment(MissileSplashHost.Track track, Vector3 contact, float speed, int frame)
        {
            Owner = track;
            Frame = frame;
            _first = _last = new SurfaceNode(contact);
            _entrySpeed = speed;
        }

        internal SurfaceSegment(MissileSplashHost.Track track, SurfaceNode first, SurfaceNode last, int intervals, int frame)
        {
            Owner = track;
            Frame = frame;
            _first = first;
            _last = last;
            _intervals = intervals;
        }

        // Materialize intermediate points only once the queue has room to submit them.
        private SurfaceNode[] BuildNodes()
        {
            var nodes = new SurfaceNode[_intervals + 1];
            nodes[0] = _first;
            for (int n = 1; n < _intervals; n++)
            {
                float t = (float)n / _intervals;
                nodes[n] = new SurfaceNode(Vector3.Lerp(_first.Tip.Position, _last.Tip.Position, t),
                    Vector3.Lerp(_first.Bottom.Position, _last.Bottom.Position, t), Mathf.Lerp(_first.Time, _last.Time, t));
            }
            nodes[_intervals] = _last;
            return nodes;
        }

        internal bool AllReady
        {
            get
            {
                foreach (SurfaceNode n in Nodes) if (!n.Tip.Valid || !n.Bottom.Valid) return false;
                return true;
            }
        }

        internal bool HasEndpoints
        {
            get
            {
                return (_first.Bottom.Valid && _last.Bottom.Valid) || (_first.Tip.Valid && _last.Tip.Valid);
            }
        }

        internal int FreshPointCount()
        {
            if (NativeEntry) return _first.Bottom.NeedsQuery ? 1 : 0;
            if (_nodes == null)
                return (_intervals - 1) * 2 + (_first.Tip.NeedsQuery ? 1 : 0) + (_first.Bottom.NeedsQuery ? 1 : 0)
                    + (_last.Tip.NeedsQuery ? 1 : 0) + (_last.Bottom.NeedsQuery ? 1 : 0);
            int cost = 0;
            foreach (var node in Nodes)
            {
                if (node.Tip.NeedsQuery) cost++;
                if (node.Bottom.NeedsQuery) cost++;
            }
            return cost;
        }

        // Reuse a neighbour's retry. Prefer the boundaries over extra samples inside the segment.
        internal int RetryMissing(WaterQueryManager manager, Vector3 origin, int limit)
        {
            int count = 0;
            for (int i = 0; i < Nodes.Length && count < limit; i++)
            {
                var node = Nodes[i == 0 ? 0 : i == 1 ? Nodes.Length - 1 : i - 1];
                if (node.Bottom.CanRetry)
                {
                    node.Bottom.Submit(manager, Sea, false, origin, true);
                    count++;
                }
                if (count < limit && node.Tip.CanRetry)
                {
                    node.Tip.Submit(manager, Sea, false, origin, true);
                    count++;
                }
            }
            return count;
        }

        internal bool TryEmit(ref bool played, Func<Vector3, bool> waterAt, out Vector3 point, out float speed,
            out bool crossing)
        {
            point = Vector3.zero;
            speed = 0f;
            crossing = !played && FindCrossing(out point, out speed);
            if (!crossing || !waterAt(point)) return false;
            played = true;
            return true;
        }

        internal bool FindCrossing(out Vector3 point, out float speed)
        {
            point = Vector3.zero;
            speed = 0f;
            // The game has reported a transition into water. Recheck against the current
            // surface, since the native callback uses a displacement from an earlier frame.
            if (NativeEntry)
            {
                WavePoint contact = _first.Bottom;
                if (!contact.Valid || !SplashSweep.Finite(contact.Gap) || contact.Gap > 0f) return false;
                point = contact.Position - Vector3.up * contact.Gap;
                speed = _entrySpeed;
                return true;
            }
            // Keep both series separate. A missing intermediate result does not erase
            // a crossing bounded by two valid heights from the same series.
            int tip = -1, bottom = -1;
            float first = float.PositiveInfinity;
            for (int i = 0; i < Nodes.Length; i++)
            {
                if (Nodes[i].Tip.Valid)
                {
                    Check(tip, i, true, ref first, ref point, ref speed);
                    tip = i;
                }
                if (Nodes[i].Bottom.Valid)
                {
                    Check(bottom, i, false, ref first, ref point, ref speed);
                    bottom = i;
                }
                if (tip >= first && bottom >= first) break;
            }
            return first < float.PositiveInfinity;
        }

        private void Check(int from, int to, bool tip, ref float first, ref Vector3 point, ref float speed)
        {
            if (from < 0 || from >= first) return;
            var a = tip ? Nodes[from].Tip : Nodes[from].Bottom;
            var b = tip ? Nodes[to].Tip : Nodes[to].Bottom;
            if (!SplashSweep.Cross(a.Gap, b.Gap, Nodes[to].Time - Nodes[from].Time, out float t, out float approach)) return;
            float index = from + (to - from) * t;
            if (index >= first) return;
            first = index;
            point = Vector3.Lerp(a.Position, b.Position, t);
            speed = approach;
        }
    }
}
