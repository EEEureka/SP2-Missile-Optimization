using System;
using UnityEngine;

namespace SP2MissileOptimization.Map
{
    [Flags]
    internal enum InsetHandle { None = 0, Left = 1, Right = 2, Top = 4, Bottom = 8, Move = 16, Switch = 32, Orbit = 64 }

    internal sealed class ChartInset
    {
        private const float Border = 6f, Title = 25f, Aspect = 16f / 9f;
        private float _width = .32f;
        private Vector2 _position = new Vector2(1f, 0f);

        internal ChartInset(bool flight = false)
        {
            if (flight)
            {
                _width = .4f;
                _position = new Vector2(0f, 1f);
            }
        }

        internal static float HeaderScale(float width, float scale) => Mathf.Min(scale, width / 170f);

        // Content keeps a 16:9 aspect. The title scales until a narrow frame limits its width.
        private static float WidthForHeight(float height, float scale) =>
            Mathf.Max((height - Title * scale) * Aspect, height / (1f / Aspect + Title / 170f));

        internal Rect Bounds(Vector2 screen, float scale = 1f)
        {
            float width = Mathf.Min(screen.x * _width, Mathf.Min(screen.x - 16, WidthForHeight(screen.y - 16, scale)));
            width = Mathf.Max(1, width);
            float height = Mathf.Round(width / Aspect) + Title * HeaderScale(width, scale);
            return new Rect(8 + _position.x * Mathf.Max(0, screen.x - width - 16),
                8 + _position.y * Mathf.Max(0, screen.y - height - 16), width, height);
        }

        internal static Rect Content(Rect r, float scale = 1f)
        {
            float title = Title * HeaderScale(r.width, scale);
            return new Rect(r.x, r.y + title, r.width, r.height - title);
        }

        internal static Rect SwitchButton(Rect r, float scale = 1f)
        {
            float s = HeaderScale(r.width, scale);
            return new Rect(r.xMax - 7 - 60 * s, r.y + Border, 60 * s, Title * s - Border);
        }

        internal static InsetHandle Hit(Rect r, Vector2 p, float scale = 1f)
        {
            if (!r.Contains(p)) return InsetHandle.None;
            InsetHandle edges = InsetHandle.None;
            if (p.x < r.x + Border) edges |= InsetHandle.Left;
            else if (p.x >= r.xMax - Border) edges |= InsetHandle.Right;
            if (p.y < r.y + Border) edges |= InsetHandle.Top;
            else if (p.y >= r.yMax - Border) edges |= InsetHandle.Bottom;
            if (edges != InsetHandle.None) return edges;
            if (SwitchButton(r, scale).Contains(p)) return InsetHandle.Switch;
            return p.y < Content(r, scale).y ? InsetHandle.Move : InsetHandle.None;
        }

        internal void Drag(Rect start, InsetHandle grip, Vector2 delta, Vector2 screen, float scale = 1f)
        {
            var next = start;
            if (grip == InsetHandle.Move) next.position += delta;
            else
            {
                int x = (grip & InsetHandle.Left) != 0 ? -1 : (grip & InsetHandle.Right) != 0 ? 1 : 0;
                int y = (grip & InsetHandle.Top) != 0 ? -1 : (grip & InsetHandle.Bottom) != 0 ? 1 : 0;
                float initialHeight = start.width / Aspect + Title * HeaderScale(start.width, scale);
                float dx = x * delta.x;
                float dy = WidthForHeight(initialHeight + y * delta.y, scale) - start.width;
                float change = x == 0 || (y != 0 && Mathf.Abs(dy) > Mathf.Abs(dx)) ? dy : dx;
                float availableX = x < 0 ? start.xMax - 8 : x > 0 ? screen.x - 8 - start.x : screen.x - 16;
                float availableY = y < 0 ? start.yMax - 8 : y > 0 ? screen.y - 8 - start.y : screen.y - 16;
                float max = Mathf.Max(1, Mathf.Min(availableX, WidthForHeight(availableY, scale)));
                next.width = Mathf.Clamp(start.width + change, Mathf.Min(170f, max), max);
                next.height = Mathf.Round(next.width / Aspect) + Title * HeaderScale(next.width, scale);
                next.x += (start.width - next.width) * (1 - x) * .5f;
                next.y += (start.height - next.height) * (1 - y) * .5f;
            }
            _width = next.width / Mathf.Max(1, screen.x);
            _position = new Vector2(Mathf.InverseLerp(8, Mathf.Max(8, screen.x - next.width - 8), next.x),
                Mathf.InverseLerp(8, Mathf.Max(8, screen.y - next.height - 8), next.y));
        }
    }
}
