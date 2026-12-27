using Assets.Scripts.Flight.Combat.Teams;
using UnityEngine;

namespace SP2MissileOptimization.Map
{
    internal sealed partial class TacticalChart
    {
        private static readonly Color PanelColor = new Color32(30, 31, 34, 255);
        private static readonly Color BarColor = new Color32(43, 45, 49, 255);
        private static readonly Color SeaColor = new Color32(144, 163, 182, 255);
        private static readonly Color GridColor = new Color32(81, 87, 96, 220);
        private static readonly Color Ink = new Color32(237, 240, 243, 255);
        private static readonly Color Muted = new Color32(173, 180, 189, 255);
        private static readonly Color Amber = new Color32(237, 181, 114, 255);
        private static readonly Color InfoColor = new Color32(82, 163, 220, 255);
        private static readonly Color HoverColor = new Color32(52, 67, 79, 255);
        private static readonly Color ChartBlack = new Color32(17, 24, 32, 255);
        private static readonly Color OwnBlue = new Color32(0, 20, 209, 255);
        private GUIStyle _label, _bold;
        private Font _font;
        private readonly GUIContent _measure = new GUIContent();
        private float _fontScale;

        private void EnsureStyles(float scale)
        {
            if (_label == null) CreateStyles();
            if (_fontScale == scale) return;
            _fontScale = scale;
            _label.fontSize = Mathf.RoundToInt(14f * scale);
            _bold.fontSize = Mathf.RoundToInt(15f * scale);
        }

        private void CreateStyles()
        {
            // The language buttons and player names can contain Chinese in either mode.
            _font = Font.CreateDynamicFontFromOSFont(
                new[] { "Microsoft YaHei", "Noto Sans CJK SC", "PingFang SC", "Arial" }, 14);
            _label = new GUIStyle(GUI.skin.label)
            {
                alignment = TextAnchor.MiddleLeft, richText = false, wordWrap = false,
                clipping = TextClipping.Clip, fontSize = 12, padding = new RectOffset(0, 0, 0, 0)
            };
            if (_font != null) _label.font = _font;
            _label.normal.textColor = Color.white;
            _bold = new GUIStyle(_label) { fontStyle = FontStyle.Bold, fontSize = 13 };
        }

        private static void Fill(Rect box, Color color)
        {
            if (Event.current.type != EventType.Repaint) return;
            Color saved = GUI.color;
            GUI.color = color;
            GUI.DrawTexture(box, Texture2D.whiteTexture);
            GUI.color = saved;
        }

        private static void Line(Vector2 a, Vector2 b, Color color, float width = 1f)
        {
            Vector2 delta = b - a;
            if (delta.sqrMagnitude < 0.01f) return;
            Matrix4x4 saved = GUI.matrix;
            GUIUtility.RotateAroundPivot(Mathf.Atan2(delta.y, delta.x) * Mathf.Rad2Deg, a);
            Fill(new Rect(a.x, a.y - width * 0.5f, delta.magnitude, width), color);
            GUI.matrix = saved;
        }

        private static void Outline(Rect r, Color c)
        {
            Fill(new Rect(r.x, r.y, r.width, 1), c);
            Fill(new Rect(r.x, r.yMax - 1, r.width, 1), c);
            Fill(new Rect(r.x, r.y, 1, r.height), c);
            Fill(new Rect(r.xMax - 1, r.y, 1, r.height), c);
        }

        private void Text(Rect r, string value, Color ink, bool bold = false)
        {
            if (Event.current.type != EventType.Repaint) return;
            GUIStyle style = bold ? _bold : _label;
            Color saved = style.normal.textColor;
            style.normal.textColor = ink;
            GUI.Label(ChartUiScale.Pixels(r, _panelScale), value, style);
            style.normal.textColor = saved;
        }

        private void LabelAligned(Rect r, string value, Color ink, TextAnchor alignment)
        {
            TextAnchor saved = _label.alignment;
            _label.alignment = alignment;
            Text(r, value, ink);
            _label.alignment = saved;
        }

        private bool Button(Rect r, string title, bool selected)
        {
            Rect pixels = ChartUiScale.Pixels(r, _panelScale);
            bool over = GUI.enabled && pixels.Contains(Event.current.mousePosition);
            if (!_toolbar || over) Fill(pixels, over ? new Color32(75,81,89,255) :
                selected ? new Color32(163,70,56,255) : new Color32(61,66,70,255));
            LabelAligned(r, title, _toolbar && selected ? Amber : over || selected || !_toolbar ? Ink : Muted,
                TextAnchor.MiddleCenter);
            return GUI.Button(pixels, GUIContent.none, GUIStyle.none);
        }

        private void DrawBearing(float width)
        {
            if (Event.current.type != EventType.Repaint || width < 910) return;
            var camera = Assets.Scripts.Flight.Cameras.CameraManagerScript.Instance?.MainCamera;
            if (camera == null) return;
            float yaw = camera.transform.eulerAngles.y;
            float mid = width / 2, half = Mathf.Min(294, mid - 325);
            Fill(ChartUiScale.Pixels(new Rect(mid-half, 9, 2*half, 1), _panelScale), Ink);
            int first = Mathf.CeilToInt((yaw-half/1.8f)/5f)*5;
            for (int tick = first; tick <= yaw + half/1.8f; tick += 5)
            {
                float x = mid + (tick - yaw) * 1.8f;
                bool major = tick % 30 == 0;
                Fill(ChartUiScale.Pixels(new Rect(x, 10, major ? 1.5f : 1, major ? 13 : 7), _panelScale), Ink);
                if (major && Mathf.Abs(x-mid) < half-16)
                    LabelAligned(new Rect(x-18, 24, 36, 18), ((tick+360)%360).ToString(), Color.white, TextAnchor.MiddleCenter);
            }
            for (int i=0; i<8; i++)
                Fill(ChartUiScale.Pixels(new Rect(mid-7+i, i, 15-2*i, 1.5f), _panelScale), Color.white);
        }

        private static Color ContactColor(ChartTrack track)
        {
            if (track.Lost) return Color.black;
            switch (track.Contact.Reputation)
            {
                case AggressionLevel.Friendly: return OwnBlue;
                case AggressionLevel.Hostile: return new Color32(182, 10, 18, 255);
                case AggressionLevel.Neutral: return new Color32(0, 104, 24, 255);
                default: return ChartBlack;
            }
        }

        private static readonly Vector2[] AirArc = MakeAirArc();
        private static Vector2[] MakeAirArc()
        {
            var points = new Vector2[17];
            for (int i = 0; i < points.Length; i++)
            {
                float angle = Mathf.PI * i / (points.Length - 1);
                points[i] = new Vector2(-Mathf.Cos(angle), -Mathf.Sin(angle));
            }
            return points;
        }

        // Keep the type letter upright inside the open air contact frame.
        private static readonly Vector2[] HostileAir = { Vector2.left, Vector2.down, Vector2.right };
        private static readonly Vector2[] UnknownAir = {
            Vector2.left, new Vector2(-1, -1), new Vector2(1, -1), Vector2.right
        };
        private static readonly Vector2[] NeutralAir = {
            Vector2.left, new Vector2(-1, -.36f), new Vector2(-.36f, -.36f), new Vector2(-.36f, -1),
            new Vector2(.36f, -1), new Vector2(.36f, -.36f), new Vector2(1, -.36f), Vector2.right
        };
        private static readonly Vector2[] MissileMark = {
            new Vector2(-.31f, .32f), new Vector2(-.31f, -.30f), new Vector2(0, .04f),
            new Vector2(.31f, -.30f), new Vector2(.31f, .32f)
        };

        // A pixel-aligned B keeps both counters open even in the 75% inset.
        private static void DrawBombMark(Vector2 p, float radius, Color ink)
        {
            int stroke = Mathf.Max(1, Mathf.RoundToInt(radius * .115f));
            int step = Mathf.Max(3, Mathf.RoundToInt(radius * .34f));
            int width = step * 2 - stroke;
            int corner = Mathf.Max(1, stroke - 1);
            int x = Mathf.RoundToInt(p.x - width * .5f);
            int y = Mathf.RoundToInt(p.y + radius * .08f) - step;
            Fill(new Rect(x, y, stroke, 2 * step + stroke), ink);
            for (int i = 0; i <= 2; i++)
                Fill(new Rect(x + stroke, y + i * step, width - stroke - corner, stroke), ink);
            for (int i = 0; i < 2; i++)
                Fill(new Rect(x + width - stroke, y + i * step + corner, stroke, step + stroke - 2 * corner), ink);
        }

        private static void SymbolStroke(Vector2[] points, Vector2 p, float radius, Color ink, float width)
        {
            for (int i = 1; i < points.Length; i++)
                Line(p + points[i - 1] * radius, p + points[i] * radius, ink, width);
        }

        private void DrawHeading(ChartTrack track, bool compact)
        {
            Vector2 direction = new Vector2(track.Heading.x, -track.Heading.z);
            if (direction.sqrMagnitude <= 0.001f) return;
            Vector2 p = track.ChartPoint;
            Vector2 unit = direction.normalized;
            float radius = _ui.Radius(compact);
            float clearance = track.Contact.IsBomb ? .76f : track.Contact.IsMissile ? .47f : 0f;
            var start = p + unit * (radius * clearance);
            Line(start, p + unit * (radius * 2.6f), ContactColor(track), (compact ? 1.5f : 2f) * UiScale);
        }

        private void DrawSymbol(Rect view, ChartTrack track, Vector2 p, bool compact)
        {
            Color c = ContactColor(track);
            float scale = UiScale;
            float radius = _ui.Radius(compact);
            Vector2 direction = new Vector2(track.Heading.x, -track.Heading.z);
            if (track.Contact.IsMissile || track.Contact.IsBomb)
            {
                var side = track.Contact.Reputation;
                var frame = side == AggressionLevel.Friendly ? AirArc : side == AggressionLevel.Hostile ? HostileAir :
                    side == AggressionLevel.Neutral ? NeutralAir : UnknownAir;
                SymbolStroke(frame, p, radius, c, (compact ? 1.6f : 2.3f) * scale);
                if (track.Contact.IsBomb) DrawBombMark(p, radius, c);
                else SymbolStroke(MissileMark, p, radius, c, (compact ? 1.3f : 1.8f) * scale);
            }
            else
            {
                var side = track.Contact.Reputation;
                var frame = side == AggressionLevel.Hostile ? HostileAir : side == AggressionLevel.Neutral ? NeutralAir :
                    side == AggressionLevel.Friendly ? AirArc : UnknownAir;
                SymbolStroke(frame, p, radius, c, 2 * scale);
                Fill(new Rect(p.x - 1.7f*scale, p.y - 1.7f*scale, 3.4f*scale, 3.4f*scale),c);
            }
            if (track.Contact.Instance == _selected) Corners(p, radius + 5 * scale, scale);
            if (compact) return;
            var tag = track.ChartLabel(_chinese, Assets.Scripts.GameWorld.Instance.SeaLevel.GetValueOrDefault());
            _measure.text = tag;
            Vector2 dimensions = _label.CalcSize(_measure);
            float width = Mathf.Min(260 * scale, dimensions.x + 5 * scale);
            var box = _ui.Label(view, p, radius, width, track.Lost ? Vector2.zero : direction, dimensions.y + 3*scale);
            Text(box, tag, c);
        }

        private static void Corners(Vector2 point, float r, float s)
        {
            for (int x = -1; x <= 1; x += 2)
            for (int y = -1; y <= 1; y += 2)
            {
                Vector2 a = point + new Vector2(x*r,y*r);
                Line(a, a-new Vector2(x*9*s,0), ChartBlack, 1.8f*s);
                Line(a, a-new Vector2(0,y*9*s), ChartBlack, 1.8f*s);
            }
        }

        private void DrawOwn(Rect view, Vector2 point, bool compact)
        {
            float s = UiScale;
            float r = _ui.Radius(compact);
            var forward = new Vector2(Mathf.Sin(_yaw * Mathf.Deg2Rad), -Mathf.Cos(_yaw * Mathf.Deg2Rad));
            Line(point, point + forward * (2.1f*r), OwnBlue, 1.5f*s);
            SymbolStroke(AirArc, point, r, OwnBlue, 1.8f*s);
            SymbolStroke(AirArc, point, -r, OwnBlue, 1.8f*s);
            Fill(new Rect(point.x-2*s,point.y-2*s,4*s,4*s),OwnBlue);
            if (compact) return;
            Corners(point, r + 5*s, s);
            var area = _ui.Label(view, point, r+5*s, 165*s, forward, 41*s);
            Text(area, Local("[1] 本机", "[1] Own aircraft") + "\n" + VesselName, OwnBlue);
        }

        private void DrawLinks(Rect view, Vector2 origin)
        {
            var stroke = new ChartLinkStroke(view, origin, UiScale);
            Matrix4x4 saved = GUI.matrix;
            Color savedColor = GUI.color;
            try
            {
                GUI.color = new Color32(32, 135, 55, 255);
                foreach (ChartTrack track in _tracks.Ordered)
                {
                    if (!_tracks.TryLink(track, out var end) ||
                        !stroke.TryTransform(track.ChartPoint, end, out var transform)) continue;
                    GUI.matrix = saved * transform;
                    GUI.DrawTexture(stroke.Source, Texture2D.whiteTexture);
                }
            }
            finally { GUI.matrix = saved; GUI.color = savedColor; }
        }

        private Rect SelectionRect(Rect view)
        {
            float scale = _ui.PanelScale(view);
            float space = ClockBounds(view).xMin - 16 * scale;
            float width = Mathf.Min(270 * scale, space);
            return space < 150 * scale ? default : new Rect(8 * scale, 6 * scale, width, SelectionHeight(view, scale));
        }

        private void DrawSelection(Rect view)
        {
            var track = _tracks.Find(_selected);
            var box = SelectionRect(view);
            if (track == null || box.width <= 0) return;
            float s = _ui.PanelScale(view);
            EnsureStyles(s);
            Fill(box, PanelColor);
            Fill(new Rect(box.x, box.y, 3 * s, box.height), ContactColor(track));
            float titleRoom = box.width - (box.height > 50 * s ? StandingHintWidth + 20 : 15) * s;
            Text(new Rect(box.x + 8*s, box.y + 2*s, titleRoom, 21*s), track.Contact.Label ?? "", Ink, true);
            string kind = track.Contact.Kind(_chinese);
            string status = track.Lost ? Local("最后位置", "Last position") :
                track.Contact.Reputation == AggressionLevel.Friendly ? Local("友方", "Friendly") :
                track.Contact.Reputation == AggressionLevel.Hostile ? Local("敌对", "Hostile") :
                track.Contact.Reputation == AggressionLevel.Neutral ? Local("中立", "Neutral") : Local("未知", "Unknown");
            Text(new Rect(box.x + 8*s, box.y + 24*s, box.width - 14*s, 21*s), kind + " · " + status + " · " +
                FormatDistance(track.Contact.Distance), Muted);
            DrawStanding(track, box, s);
        }

        private static string FormatDistance(float metres) => metres < 1000f
            ? Mathf.RoundToInt(metres) + " m" : (metres / 1000f).ToString("0.##") + " km";

        private void DrawScale(Rect view, float mpp, bool compact)
        {
            float s = Mathf.Min(UiScale, view.width / 112f);
            EnsureStyles(s);
            float step = ChartProjection.ScaleBar(Mathf.Min((compact ? 68 : 128) * s, view.width * 0.3f) * mpp);
            float y = view.height - 8*s, w = step/mpp, x = view.width - w - 39*s;
            Fill(new Rect(x,y,w,1.6f*s),ChartBlack);
            Fill(new Rect(x,y-8*s,s,9*s),ChartBlack);
            Fill(new Rect(x+w-s,y-8*s,s,9*s),ChartBlack);
            LabelAligned(new Rect(x+w*.5f-40*s,y-25*s,80*s,20*s), FormatDistance(step), ChartBlack, TextAnchor.MiddleCenter);
            float northX = view.width - 15f * s;
            var tip = new Vector2(northX, y - 12 * s);
            Line(new Vector2(northX, y), tip, ChartBlack, s);
            Line(new Vector2(northX - 3 * s, y - 8 * s), tip, ChartBlack, s);
            Line(new Vector2(northX + 3 * s, y - 8 * s), tip, ChartBlack, s);
            Text(new Rect(northX - 4 * s, y - 28 * s, 15 * s, 16 * s), "N", ChartBlack);
        }

        private static void DrawGrid(Rect view, Vector3 center, float mpp)
        {
            float step = ChartProjection.ScaleBar(300 * mpp) / mpp;
            if (step < 3) return;
            float x = Mathf.Repeat(view.center.x - center.x / mpp, step);
            float y = Mathf.Repeat(view.center.y + center.z / mpp, step);
            var grid = new Color32(66, 78, 85, 55);
            for (; x < view.width; x += step) Fill(new Rect(x, 0, 1, view.height), grid);
            for (; y < view.height; y += step) Fill(new Rect(0, y, view.width, 1), grid);
        }

        private static void Circle(Vector2 origin, float radius, Rect view)
        {
            if (radius < 1 || radius > (origin - view.center).magnitude + view.size.magnitude) return;
            const int steps = 96;
            var c = new Color32(198, 38, 31, 235);
            Vector2 last = origin + new Vector2(radius, 0);
            for (int i = 1; i <= steps; i++)
            {
                float angle = (2 * Mathf.PI / steps) * i;
                Vector2 next = origin + new Vector2(Mathf.Cos(angle) * radius, Mathf.Sin(angle) * radius);
                Line(last, next, c, 1.5f);
                last = next;
            }
        }
    }
}
