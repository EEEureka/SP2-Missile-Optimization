using System;
using System.Collections.Generic;
using UnityEngine;

namespace SP2MissileOptimization.Map
{
    // All measurements here are logical UI units. Projection and pointer input stay in pixels.
    internal readonly struct ChartBarLayout
    {
        internal const float Header = 28f;
        internal readonly Rect Strip, Inventory, Salvo, Radar, Rules;
        internal readonly int Columns;
        internal int Capacity => Columns * 2;

        internal static float Height(float width, bool editing) => editing ? 84 : width < 1040 ? 80 : 46;

        internal static Rect MapArea(Vector2 screen, float scale, bool editing) =>
            new Rect(0, Header * scale, screen.x, screen.y - (Header + Height(screen.x / scale, editing)) * scale);

        internal ChartBarLayout(Rect strip)
        {
            Strip = strip;
            bool stacked = strip.width < 1040;
            float ruleWidth = Mathf.Min(255, strip.width * .47f);
            float radarWidth = strip.width < 600 ? 141 : strip.width < 820 ? 171 : 238;
            float buttonWidth = strip.width < 600 ? 69 : 87;
            float rowY = stacked ? strip.yMax - 17 : strip.center.y;
            Rules = new Rect(strip.xMax - ruleWidth, rowY - 13, ruleWidth, 26);
            Radar = new Rect(Rules.x - radarWidth, rowY - 13, radarWidth, 26);
            Salvo = new Rect(Radar.x - buttonWidth, rowY - 13, buttonWidth, 26);
            float end = (stacked ? strip.xMax : Salvo.x) - 6;
            float available = end - strip.x - 8;
            Columns = Mathf.Clamp((int)(available / 142), 1, 3);
            float width = Mathf.Min(Columns * 174, available);
            float start = Mathf.Clamp(strip.center.x - width * .5f - 50, strip.x + 8, end - width);
            Inventory = new Rect(start, strip.y + 1, width, 44);
        }

        internal Rect Slot(int i, bool paged)
        {
            float gap = paged ? 20 : 0;
            float pitch = (Inventory.width - gap * 2) / Columns;
            return new Rect(Inventory.x + gap + (i / 2) * pitch, Inventory.y + (i % 2) * 22, pitch - 4, 22);
        }

        internal static Rect Above(Rect anchor, float width, float height, float screenWidth, float top)
        {
            width = Mathf.Min(width, screenWidth - 12);
            float x = Mathf.Clamp(anchor.center.x - width * .5f, 6, screenWidth - width - 6);
            return new Rect(x, Mathf.Max(Header, top - height - 6), width, height);
        }
    }

    internal sealed class ChartHover
    {
        private object _key;
        private float _since;

        internal bool Ready(object key, float now)
        {
            if (!ReferenceEquals(_key, key))
            {
                _key = key;
                _since = now;
            }
            return key != null && now >= _since + .2f;
        }
    }

    // Compare only properties that the game exposes on the mounted entries. No trajectory model.
    internal sealed class ChartItemStats
    {
        private readonly HashSet<(float, float, float)> _variants = new HashSet<(float, float, float)>();
        private float _near, _far, _low, _high;
        internal int Variants => _variants.Count;
        internal string Range => Format(_near, _far, "0.##", " km");
        internal string Speed => Format(_low, _high, "#,0", " km/h");

        internal void Clear()
        {
            _variants.Clear();
            _near = _low = float.PositiveInfinity;
            _far = _high = 0;
        }

        internal void Include(float range, float speed, float interval)
        {
            if (!_variants.Add((range, speed, interval))) return;
            if (range > 0 && !float.IsInfinity(range))
            {
                _near = Math.Min(_near, range / 1000f);
                _far = Math.Max(_far, range / 1000f);
            }
            if (speed > 0 && !float.IsInfinity(speed))
            {
                _low = Math.Min(_low, speed * 3.6f);
                _high = Math.Max(_high, speed * 3.6f);
            }
        }

        private static string Format(float min, float max, string format, string unit)
        {
            if (max <= 0) return "—";
            string lo = min.ToString(format), hi = max.ToString(format);
            return (lo == hi ? lo : lo + " – " + hi) + unit;
        }
    }
}
