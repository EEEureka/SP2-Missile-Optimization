using Assets.Scripts.Flight.Combat.Teams;
using UnityEngine;

namespace SP2MissileOptimization.Map
{
    internal sealed partial class TacticalChart
    {
        internal void DrawInsetFrame(Rect frame, bool flight)
        {
            float s = ChartInset.HeaderScale(frame.width, UiScale);
            EnsureStyles(s);
            var content = ChartInset.Content(frame, UiScale);
            var button = ChartInset.SwitchButton(frame, UiScale);
            Fill(new Rect(frame.x, frame.y, frame.width, content.y - frame.y), PanelColor);
            Text(new Rect(frame.x + 9 * s, frame.y, button.x - frame.x - 12 * s, content.y - frame.y),
                flight ? FlightTitle : ChartTitle, Ink, true);
            Fill(button, GridColor);
            Text(new Rect(button.x + 5 * s, button.y, button.width - 5 * s, button.height), InsetSwapText, Ink, true);
            Outline(frame, Muted);
        }

        // The stock target boxes are on a screen-space canvas, outside the flight RenderTexture.
        internal void DrawInsetContacts(Rect view, Camera camera)
        {
            if (camera == null || _scene.FlightUI?.Visible != true) return;
            float s = UiScale;
            EnsureStyles(s);
            GUI.BeginGroup(view);
            try
            {
                foreach (var track in _tracks.Ordered)
                {
                    var target = track.Contact.Instance;
                    if (track.Lost || target == null || target.IsDead || !target.Visible) continue;
                    Vector3 p = camera.WorldToViewportPoint(target.Position);
                    if (!ChartProjection.TryInsetPoint(p, view.size, out var center)) continue;
                    // Preserve the brighter HUD colors over the 3D video.
                    var side = track.Contact.Reputation;
                    Color color = side == AggressionLevel.Friendly ? (Color)new Color32(0,147,255,255) :
                        side == AggressionLevel.Hostile ? (Color)new Color32(220,53,69,255) :
                        side == AggressionLevel.Neutral ? Color.green : Color.gray;
                    Outline(new Rect(center.x - 5 * s, center.y - 5 * s, 10 * s, 10 * s), color);
                    if (target == _radar?.CurrentTarget)
                        Text(_ui.Label(new Rect(Vector2.zero, view.size), center, 5 * s, 180 * s, Vector2.zero), track.Contact.Label, Ink);
                }
            }
            finally { GUI.EndGroup(); }
        }
    }
}
