using UnityEngine;

namespace SP2MissileOptimization.Map
{
    internal sealed partial class TacticalChart
    {
        internal Rect FlightInset { get; set; }
        internal bool OverlayOpen => MenuOpen || _restartOpen;
        private bool _restartOpen;
        private static readonly Rect RestartButton = new Rect(29, 2, 24, 24);
        private static readonly Rect RestartMenu = new Rect(29, 30, 204, 127);

        private RectTransform _lastFlyout;

        // The game clears Selected at the start of a slide-out and deactivates the widget at its end.
        internal RectTransform FlightMenuAnchor
        {
            get
            {
                var ui = _scene.FlightUI;
                var flyouts = ui != null && ui.Visible ? ui.Flyouts : null;
                if (flyouts == null) return null;
                var selected = flyouts.Selected;
                if (selected != null) _lastFlyout = selected.Widget?.Rect;
                else if (_lastFlyout == null || !_lastFlyout.gameObject.activeInHierarchy) return null;
                return flyouts.Menu?.Widget?.Rect;
            }
        }

        private float DrawFlightButtons()
        {
            var ui = _scene.FlightUI;
            var flyouts = ui != null ? ui.Flyouts : null;
            if (Button(new Rect(3,2,24,24), "", flyouts?.Selected != null) && flyouts?.Menu != null)
            {
                if (!ui.Visible) ui.Visible = true;
                flyouts.ToggleFlyout(flyouts.Menu);
            }
            if (Button(RestartButton, "", _restartOpen) && ui != null)
            {
                ResetToolbar();
                _restartOpen = !_restartOpen;
            }
            var room = RoomChat;
            bool chat = room != null;
            if (chat && Button(new Rect(55,2,24,24), "", _chatOpen))
            {
                if (_chatOpen) CloseChat();
                else OpenChat(room);
            }
            if (Event.current.type == EventType.Repaint)
            {
                for (int y = 9; y <= 19; y += 5)
                    Fill(ChartUiScale.Pixels(new Rect(8, y-1, 14, 2), _panelScale), Ink);
                Vector2 previous = new Vector2(36, 19);
                for (int i = 1; i <= 20; ++i)
                {
                    float t = (135 - 14.5f * i) * Mathf.Deg2Rad;
                    var next = new Vector2(41 + 7 * Mathf.Cos(t), 14 + 7 * Mathf.Sin(t));
                    Line(previous * _panelScale, next * _panelScale, Ink, 2 * _panelScale);
                    previous = next;
                }
                Stroke(35, 6, 35, 12);
                Stroke(35, 11, 40, 11);
                if (chat)
                {
                    Stroke(60, 8, 74, 8);
                    Stroke(60, 7, 60, 18);
                    Stroke(74, 7, 74, 18);
                    Stroke(60, 17, 63, 17);
                    Stroke(63, 16, 63, 21);
                    Stroke(63, 21, 68, 17);
                    Stroke(68, 17, 74, 17);
                }
            }
            return chat ? 82 : 56;

            void Stroke(float x, float y, float x2, float y2) =>
                Line(new Vector2(x,y) * _panelScale, new Vector2(x2,y2) * _panelScale, Ink, 1.8f * _panelScale);
        }

        private void DismissRestartOutside(float scale)
        {
            if (!_restartOpen) return;
            var e = Event.current;
            if (e.type == EventType.KeyDown && e.keyCode == KeyCode.Escape ||
                e.type == EventType.MouseDown && (e.button != 0 ||
                    !ChartUiScale.Pixels(RestartMenu, scale).Contains(e.mousePosition) &&
                    !ChartUiScale.Pixels(RestartButton, scale).Contains(e.mousePosition)))
            {
                _restartOpen = false;
                e.Use();
            }
        }

        private void DrawRestart()
        {
            var ui = _scene.FlightUI;
            var player = _scene.LocalPlayer;
            if (ui == null || player == null) { _restartOpen = false; return; }
            var box = RestartMenu;
            Fill(ChartUiScale.Pixels(box, _panelScale), PanelColor);
            bool sandbox = Assets.Scripts.Game.Instance.CurrentLevel.IsSandbox;
            bool reload = ui.LoadCraftCooldown <= 0f;
            bool reposition = sandbox && player.CurrentOrPreviousAircraft != null;
            bool before = GUI.enabled;
            try
            {
                GUI.enabled = before && !player.IsLoadingCraft;
                if (Action(0, Local("在此重启载具", "Restart Craft Here"), sandbox && reload)) ui.RestartHere();
                else if (Action(1, Local("重启载具", "Restart Craft"), reload)) ui.Restart();
                else if (Action(2, Local("扶正载具", "Upright Craft"), reposition)) ui.RepositionAndUprightCraft();
                else if (Action(3, Local("移至出生点", "Reposition at Spawn"), reposition)) ui.RepositionAtSpawn();
            }
            finally { GUI.enabled = before; }

            bool Action(int row, string label, bool allowed)
            {
                var r = new Rect(box.x+5, box.y+5+30*row, box.width-10, 27);
                if (!allowed || !GUI.enabled)
                {
                    Fill(ChartUiScale.Pixels(r, _panelScale), BarColor);
                    LabelAligned(r, label, Muted, TextAnchor.MiddleCenter);
                    return false;
                }
                if (!Button(r, label, row < 2) || Event.current.button != 0) return false;
                _restartOpen = false;
                return true;
            }
        }
    }
}
