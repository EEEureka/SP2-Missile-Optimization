using System.Globalization;
using Assets.Scripts.Flight;
using Assets.Scripts.Flight.UI;
using UnityEngine;

namespace SP2MissileOptimization.Map
{
    internal sealed partial class TacticalChart
    {
        private enum ClockKey { Pause, Slow, Normal, Fast }

        private static readonly Color32 ClockAmber = new Color32(237, 181, 114, 255);
        private static readonly string ClockSlow = PauseManager.SlowMotionSpeed.ToString("0.###", CultureInfo.InvariantCulture) + "×";
        private static readonly string ClockFast = PauseManager.FastForwardSpeed.ToString("0.###", CultureInfo.InvariantCulture) + "×";
        private Texture2D _clockArrow;
        private GUIStyle _clockLabel;
        private int _clockMinute = -1;
        private string _clockTime = "--:--";

        private void ReadClock()
        {
            float hours = _scene.Environment?.TimeOfDay ?? -1f;
            // Match WindSettingsDialogScript.ConvertTimeOfDayToString, including the 24:00 endpoint.
            int minute = hours >= 0 && hours <= 24 ? (int)(hours * 60f) : -1;
            if (_clockMinute == minute) return;
            _clockMinute = minute;
            _clockTime = minute < 0 ? "--:--" :
                string.Format(CultureInfo.InvariantCulture, "{0:D2}:{1:D2}", minute / 60, minute % 60);
        }

        private bool ClockSinglePlayer => _scene.FlightUI != null &&
            _scene.FlightUI.MultiplayerState == FlightUIScript.MultiplayerStateType.SinglePlayer;

        private Rect ClockBounds(Rect view) => ClockFrame(view, ClockSinglePlayer);

        private Rect ClockFrame(Rect view, bool controls)
        {
            // The visual reference uses 125% UI scale. Keep this group in map pixels.
            float width = controls ? 388 : 255, height = controls ? 99 : 50;
            float s = Mathf.Min(_ui.PanelScale(view) / 1.25f, Mathf.Min(view.width / width, view.height / height));
            return new Rect(view.xMax - width * s, view.yMin, width * s, height * s);
        }

        private void DrawClock(Rect view)
        {
            bool controls = ClockSinglePlayer;
            Rect box = ClockFrame(view, controls);
            float s = box.width / (controls ? 388f : 255f);
            bool paused = PauseManager.Paused;
            ClockKey rate = PauseManager.SlowMotionEnabled ? ClockKey.Slow :
                PauseManager.FastForwardEnabled ? ClockKey.Fast : ClockKey.Normal;
            Rect strip = new Rect(box.x + 8 * s, box.y + 7 * s, box.width - 15 * s, 35 * s);
            if (Event.current.type == EventType.Repaint)
            {
                ReadClock();
                Fill(box, new Color32(37, 40, 44, 255));
                Fill(new Rect(box.x + s, box.y, box.width - s, box.height - s), new Color32(48, 51, 56, 255));
                Fill(strip, new Color32(37, 39, 43, 255));
                Rect time = strip;
                if (controls)
                {
                    time.xMax -= 91 * s;
                    Fill(new Rect(time.xMax, strip.y + 6 * s, Mathf.Max(s, 1), 23 * s), new Color32(73, 77, 83, 255));
                    string speed = paused ? Local("已暂停", "Paused") :
                        rate == ClockKey.Slow ? ClockSlow : rate == ClockKey.Fast ? ClockFast : "1×";
                    ClockText(new Rect(time.xMax, strip.y, 91 * s, strip.height), speed,
                        paused ? new Color32(241, 170, 153, 255) : ClockAmber, (paused ? 17 : 19) * s);
                }
                ClockText(new Rect(strip.x, strip.y, 128 * s, strip.height), Local("场景时间", "Time of Day"),
                    new Color32(173, 180, 189, 255), 18 * s);
                time.xMin += 128 * s;
                ClockText(time, _clockTime, new Color32(237, 240, 243, 255), 21 * s);
            }
            if (!controls) return;
            for (int i = 0; i < 4; ++i)
            {
                var key = (ClockKey)i;
                Rect button = new Rect(strip.x + i * 94.5f * s, strip.yMax + 6 * s, 89.5f * s, 42 * s);
                if (Event.current.type == EventType.Repaint) DrawClockKey(button, key, key == rate, paused, s);
                if (GUI.Button(button, GUIContent.none, GUIStyle.none) && Event.current.button == 0 &&
                    PauseManager.AllowTimeScaleChanges) PressClockKey(key);
            }
        }

        private void PressClockKey(ClockKey key)
        {
            if (key == ClockKey.Pause)
            {
                PauseManager.RequestPauseChange(!PauseManager.Paused, userInitiated: true);
                return;
            }
            // Both native setters clear the opposite speed and preserve the pause state.
            if (key == ClockKey.Slow) PauseManager.SetSlowMotion(true);
            else PauseManager.SetFastForward(key == ClockKey.Fast);

            // Mirror MenuPanelScript.UpdateTimeButtons without synthesizing a pointer event.
            var menu = _scene.FlightUI.Flyouts?.Menu?.Widget;
            if (menu == null) return;
            menu.FindWidget("time-slow-button")?.EnableClass("btn-primary", PauseManager.SlowMotionEnabled);
            menu.FindWidget("time-fast-button")?.EnableClass("btn-primary", PauseManager.FastForwardEnabled);
            menu.FindWidget("time-normal-button")?.EnableClass("btn-primary",
                !PauseManager.SlowMotionEnabled && !PauseManager.FastForwardEnabled);
        }

        private void ClockText(Rect box, string text, Color color, float size)
        {
            if (_clockLabel == null) _clockLabel = new GUIStyle(_label) { alignment = TextAnchor.MiddleCenter };
            _clockLabel.fontSize = Mathf.Max(1, Mathf.RoundToInt(size));
            _clockLabel.normal.textColor = color;
            GUI.Label(box, text, _clockLabel);
        }

        private void DrawClockKey(Rect box, ClockKey key, bool selected, bool paused, float s)
        {
            bool resume = key == ClockKey.Pause && paused;
            bool hover = box.Contains(Event.current.mousePosition);
            Color bg = resume ? new Color32(163, 70, 56, 255) :
                selected && !paused ? new Color32(84, 75, 64, 255) :
                hover ? new Color32(80, 86, 93, 255) : new Color32(61, 66, 70, 255);
            Color ink = selected ? (paused ? new Color32(224, 192, 154, 255) : ClockAmber) :
                resume || hover ? new Color32(255, 255, 255, 255) : new Color32(195, 200, 206, 255);
            if (!PauseManager.AllowTimeScaleChanges) ink = new Color32(125, 131, 137, 255);
            Fill(box, bg);
            if (selected)
            {
                float underline = (paused ? 2 : 3) * s;
                Fill(new Rect(box.x, box.yMax - underline, box.width, underline), paused ? new Color32(193, 151, 99, 255) : ClockAmber);
            }
            string title = key == ClockKey.Pause ? (paused ? Local("继续", "Resume") : Local("暂停", "Pause")) :
                key == ClockKey.Slow ? Local("慢速", "Slow") : key == ClockKey.Fast ? Local("快速", "Fast") : Local("正常", "Normal");
            float inset = (_chinese ? 13 : 5) * s;
            var icon = new Rect(box.x + inset, box.center.y - 8 * s, 19 * s, 16 * s);
            if (key == ClockKey.Pause && !paused)
            {
                Fill(new Rect(icon.x + 3 * s, icon.y, 5 * s, icon.height), ink);
                Fill(new Rect(icon.x + 12 * s, icon.y, 5 * s, icon.height), ink);
            }
            else if (key == ClockKey.Fast)
            {
                ClockTriangle(new Rect(icon.x, icon.y, 9.5f * s, icon.height), ink, false);
                ClockTriangle(new Rect(icon.center.x, icon.y, 9.5f * s, icon.height), ink, false);
            }
            else ClockTriangle(new Rect(icon.x + 3 * s, icon.y - s, 14 * s, 18 * s), ink, key == ClockKey.Slow);
            box.xMin = icon.xMax;
            box.xMax -= inset * .5f;
            ClockText(box, title, ink, (_chinese ? 18 : 14) * s);
        }

        private void ClockTriangle(Rect r, Color ink, bool left)
        {
            if (_clockArrow == null)
            {
                const int n = 32;
                _clockArrow = new Texture2D(n, n, TextureFormat.RGBA32, false)
                { name = "Chart play icon", wrapMode = TextureWrapMode.Clamp, hideFlags = HideFlags.HideAndDontSave };
                var pixels = new Color32[n * n];
                for (int y = 0; y < n; ++y)
                for (int x = 0; x < n; ++x)
                {
                    int coverage = n - Mathf.Abs(2 * y + 1 - n) - x;
                    pixels[y * n + x] = new Color32(255, 255, 255, (byte)Mathf.Clamp(128 * coverage, 0, 255));
                }
                _clockArrow.SetPixels32(pixels);
                _clockArrow.Apply(false, true);
            }
            Color previous = GUI.color;
            GUI.color = ink;
            GUI.DrawTextureWithTexCoords(r, _clockArrow, left ? new Rect(1, 0, -1, 1) : new Rect(0, 0, 1, 1));
            GUI.color = previous;
        }

        private void DisposeClock()
        {
            if (_clockArrow != null) UnityEngine.Object.Destroy(_clockArrow);
            _clockArrow = null;
        }
    }
}
