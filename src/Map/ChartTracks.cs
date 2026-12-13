using System;
using System.Collections.Generic;
using Assets.Scripts.Flight.Combat;
using UnityEngine;

namespace SP2MissileOptimization.Map
{
    internal sealed class ChartSalvoSize
    {
        private WeaponSystem _group;
        internal int Count = 1;

        internal void Sync(WeaponSystem current, bool nativeSelection = false)
        {
            if (nativeSelection || !ReferenceEquals(_group, current)) Count = 1;
            _group = current;
        }

        internal void ChosenOnMap(WeaponSystem current) { _group = current; }
    }

    // Last-known positions stay in absolute game coordinates across floating-origin shifts.
    internal sealed class ChartTrack
    {
        internal MapContact Contact;
        internal Vector3 Heading;
        internal Target LinkedTarget;
        internal Vector2 ChartPoint { get; private set; }
        internal int Sweep;
        internal float LostAt;
        internal bool Lost;
        internal int Rank;
        internal readonly int Number;
        private int _labelRank = -1, _labelDistance;
        private string _labelName, _label;

        internal ChartTrack(int number) { Number = number; }

        internal void Project(Vector3 center, Vector2 viewCenter, float metresPerPixel)
        {
            ChartPoint = ChartProjection.Point(Contact.WorldPosition, center, viewCenter, metresPerPixel);
        }

        private string _chartLabel;
        private bool _labelChinese;
        private int _height;
        internal string ChartLabel(bool chinese, float seaLevel)
        {
            string distance = LabelForDistance();
            int height = Mathf.RoundToInt(Contact.WorldPosition.y - seaLevel);
            if (_chartLabel == null || chinese != _labelChinese || height != _height)
            {
                _height = height;
                _labelChinese = chinese;
                string kind = Contact.Kind(chinese);
                string id = Rank > 0 ? "#" + Rank : (chinese ? "最后位置" : "Last position");
                _chartLabel = id + " (" + kind + ")\n" + _labelName + "\n" + distance;
                if (height != 0) _chartLabel += (chinese ? "\n高度 " : "\nAlt ") + height + " m";
            }
            return _chartLabel;
        }

        internal string LabelForDistance()
        {
            int metres = (int)Math.Round(Contact.Distance);
            if (metres >= 1000) metres = (int)Math.Round(metres / 10d) * 10;
            if (_labelRank != Rank || _labelDistance != metres || _labelName != Contact.Label)
            {
                _labelRank = Rank;
                _labelDistance = metres;
                _labelName = Contact.Label;
                _chartLabel = null;
                _label = metres < 1000 ? metres + " m" : (metres / 1000f).ToString("0.##") + " km";
            }
            return _label;
        }
    }

    internal sealed class ChartTracks
    {
        internal const float RetentionSeconds = 5f;
        private readonly Dictionary<Target, ChartTrack> _tracks = new Dictionary<Target, ChartTrack>();
        private readonly List<Target> _expired = new List<Target>();
        internal readonly List<ChartTrack> Ordered = new List<ChartTrack>();
        private int _sweep, _nextNumber;

        internal void Begin() { ++_sweep; }

        internal void See(MapContact contact, Vector3 heading, Target linkedTarget)
        {
            if (!_tracks.TryGetValue(contact.Instance, out var track))
            {
                track = new ChartTrack(++_nextNumber);
                _tracks.Add(contact.Instance, track);
            }
            track.Contact = contact;
            track.Heading = heading;
            track.LinkedTarget = linkedTarget;
            track.Sweep = _sweep;
            track.Lost = false;
        }

        internal void Lose(Target target, float now)
        {
            if (target != null && _tracks.TryGetValue(target, out var track) && !track.Lost)
            {
                track.Lost = true;
                track.LostAt = now;
                track.LinkedTarget = null;
            }
        }

        internal void Finish(float now, bool changedFilter)
        {
            Ordered.Clear();
            _expired.Clear();
            foreach (var pair in _tracks)
            {
                ChartTrack track = pair.Value;
                if (track.Sweep != _sweep && !track.Lost)
                {
                    if (changedFilter)
                    {
                        _expired.Add(pair.Key);
                        continue;
                    }
                    Lose(pair.Key, now);
                }
                if (track.Lost && now - track.LostAt >= RetentionSeconds)
                    _expired.Add(pair.Key);
                else
                    Ordered.Add(track);
            }
            foreach (Target target in _expired) _tracks.Remove(target);
            Ordered.Sort(CompareTracks);
            for (int i = 0; i < Ordered.Count; ++i) Ordered[i].Rank = Ordered[i].Lost ? 0 : i + 1;
        }

        private static int CompareTracks(ChartTrack a, ChartTrack b)
        {
            if (a.Lost != b.Lost) return a.Lost ? 1 : -1;
            int cmp = a.Contact.Distance.CompareTo(b.Contact.Distance);
            return cmp != 0 ? cmp : a.Number.CompareTo(b.Number);
        }

        internal ChartTrack Find(Target target) =>
            target != null && _tracks.TryGetValue(target, out var track) ? track : null;

        internal bool TryLink(ChartTrack source, out Vector2 end)
        {
            var target = source.Lost ? null : Find(source.LinkedTarget);
            end = target != null ? target.ChartPoint : default;
            return target != null && !target.Lost;
        }
    }

    // Map an in-bounds white quad directly onto the stroke. A horizontal texture as long
    // as the link can be clipped at the right edge before IMGUI applies its matrix.
    internal readonly struct ChartLinkStroke
    {
        private readonly Rect _view;
        private readonly Vector2 _origin;
        private readonly float _width;
        internal readonly Rect Source;

        internal ChartLinkStroke(Rect view, Vector2 origin, float uiScale)
        {
            _view = view;
            _origin = origin;
            _width = Mathf.Max(1.5f, uiScale * (4f / 3f));
            Source = new Rect(4, 4, Mathf.Floor(view.width) - 8, 8);
        }

        internal bool TryTransform(Vector2 a, Vector2 b, out Matrix4x4 matrix)
        {
            matrix = Matrix4x4.identity;
            if (Source.width <= 0 || Source.yMax > _view.height ||
                !ChartProjection.ClipLine(_view, _width, ref a, ref b)) return false;
            Vector2 delta = b - a;
            float length = delta.magnitude;
            if (!(length > .001f)) return false;

            // The left and right edge centres land on a and b. GUI.matrix uses
            // window coordinates, including both enclosing group offsets.
            Vector2 along = delta / Source.width;
            Vector2 across = new Vector2(-delta.y, delta.x) * (_width / (length * Source.height));
            Vector2 anchor = _origin + new Vector2(Source.x, Source.center.y);
            Vector2 offset = _origin + a - anchor.x * along - anchor.y * across;
            matrix.m00 = along.x;
            matrix.m10 = along.y;
            matrix.m01 = across.x;
            matrix.m11 = across.y;
            matrix.m03 = offset.x;
            matrix.m13 = offset.y;
            return true;
        }
    }

    internal static class ChartProjection
    {
        internal static Vector2 Point(Vector3 world, Vector3 center, Vector2 halfSize, float metresPerPixel) =>
            new Vector2(halfSize.x + (world.x - center.x) / metresPerPixel,
                halfSize.y - (world.z - center.z) / metresPerPixel);

        // Both visible endpoints can be intersections when the original ends are off the chart.
        internal static bool ClipLine(Rect view, float width, ref Vector2 start, ref Vector2 end)
        {
            if (view.width <= width || view.height <= width) return false;
            double dx = (double)end.x - start.x, dy = (double)end.y - start.y;
            if (dx == 0 && dy == 0) return false;
            double inset = width * 0.5;
            double enter = 0, exit = 1;
            if (!ClipAxis(start.x, dx, view.xMin + inset, view.xMax - inset, ref enter, ref exit) ||
                !ClipAxis(start.y, dy, view.yMin + inset, view.yMax - inset, ref enter, ref exit))
                return false;

            if (exit < 1) end = new Vector2((float)(start.x + exit * dx), (float)(start.y + exit * dy));
            if (enter > 0) start = new Vector2((float)(start.x + enter * dx), (float)(start.y + enter * dy));
            return true;
        }

        private static bool ClipAxis(double origin, double delta, double min, double max, ref double enter, ref double exit)
        {
            if (delta == 0) return origin >= min && origin <= max;
            double a = (min - origin) / delta;
            double b = (max - origin) / delta;
            enter = Math.Max(enter, Math.Min(a, b));
            exit = Math.Min(exit, Math.Max(a, b));
            return enter < exit;
        }

        internal static float HorizontalRange(float range, Vector3 offset)
        {
            float distance = offset.magnitude;
            return distance > 0f ? range * new Vector2(offset.x, offset.z).magnitude / distance : range;
        }

        internal static bool TryInsetPoint(Vector3 viewport, Vector2 size, out Vector2 point)
        {
            point = new Vector2(viewport.x * size.x, (1f - viewport.y) * size.y);
            return viewport.z > 0 && viewport.x >= 0 && viewport.x <= 1 && viewport.y >= 0 && viewport.y <= 1;
        }

        internal static float ScaleBar(float preferredMetres)
        {
            if (preferredMetres <= 0f) return 0f;
            double unit = Math.Pow(10d, Math.Floor(Math.Log10(preferredMetres)));
            double value = preferredMetres / unit;
            return (float)(unit * (value >= 5d ? 5d : value >= 2d ? 2d : 1d));
        }
    }
}
