using System;
using System.Collections.Generic;
using Assets.Scripts.Environment;
using Assets.Scripts.Flight;
using Assets.Scripts.Flight.UI;
using UnityEngine;

// Exercise the production clock against recorded GUI calls without a Unity player.
namespace Assets.Scripts.Environment
{
    internal interface IEnvironment { float TimeOfDay { get; } }
    internal sealed class SceneEnvironment : IEnvironment
    {
        public float TimeOfDay { get; set; }
    }
}

namespace Assets.Scripts.Flight.UI
{
    internal sealed class FlightUIScript
    {
        internal enum MultiplayerStateType { SinglePlayer, Server, Client }
        internal MultiplayerStateType MultiplayerState;
        internal FlightUIScript Flyouts, Menu, Widget;
        private string _id;
        internal string Selected;
        internal FlightUIScript FindWidget(string id) { _id = id; return this; }
        internal void EnableClass(string name, bool enabled) { if (enabled && name == "btn-primary") Selected = _id; }
    }
}

namespace Assets.Scripts.Flight
{
    internal sealed class FlightSceneScript
    {
        internal readonly FlightUIScript FlightUI = new FlightUIScript();
        internal IEnvironment Environment;
    }
    internal static class PauseManager
    {
        internal const float SlowMotionSpeed = .125f, FastForwardSpeed = 2.5f;
        internal static bool AllowTimeScaleChanges = true, Paused, FastForwardEnabled, SlowMotionEnabled;
        internal static void RequestPauseChange(bool pause, bool userInitiated)
        {
            if (!userInitiated) throw new Exception("Expected a user pause request");
            Paused = pause;
        }
        internal static void SetSlowMotion(bool on) { SlowMotionEnabled = on; FastForwardEnabled = false; }
        internal static void SetFastForward(bool on) { FastForwardEnabled = on; SlowMotionEnabled = false; }
    }
}

namespace UnityEngine
{
    internal class Object { internal static void Destroy(Object value) { } }
}

namespace SP2MissileOptimization.Map
{
    internal sealed class Texture2D : UnityEngine.Object
    {
        internal string name;
        internal TextureWrapMode wrapMode;
        internal HideFlags hideFlags;
        internal Texture2D(int w, int h, TextureFormat format, bool mipmap) { }
        internal void SetPixels32(Color32[] pixels) { }
        internal void Apply(bool mipmap, bool discard) { }
    }
    internal enum EventType { Repaint, MouseUp }
    internal enum TextAnchor { MiddleCenter }
    internal sealed class Event
    {
        internal static readonly Event current = new Event();
        internal int button;
        internal EventType type;
        internal Vector2 mousePosition;
    }
    internal sealed class GUIStyle
    {
        internal static readonly GUIStyle none = new GUIStyle(null);
        internal GUIStyle(GUIStyle source) { }
        internal GUIStyle normal => this;
        internal Color textColor;
        internal int fontSize;
        internal TextAnchor alignment;
    }
    internal static class GUIContent { internal static object none => null; }
    internal static class GUI
    {
        internal static Color color;
        internal static readonly List<string> Labels = new List<string>();
        internal static readonly List<Rect> Buttons = new List<Rect>();
        internal static void Label(Rect r, string text, GUIStyle style) => Labels.Add(text);
        internal static void DrawTextureWithTexCoords(Rect r, Texture2D t, Rect uv) { }
        internal static bool Button(Rect r, object text, GUIStyle style)
        {
            Buttons.Add(r);
            return Event.current.type == EventType.MouseUp && r.Contains(Event.current.mousePosition);
        }
    }

    internal sealed partial class TacticalChart
    {
        private readonly FlightSceneScript _scene = new FlightSceneScript();
        private readonly GUIStyle _label = GUIStyle.none;
        private readonly TacticalChart _ui;
        private readonly Rect _view = new Rect(0, 0, 2560, 1510);
        private bool _chinese = true;
        private float _scale = 1.25f;
        private TacticalChart() { _ui = this; }
        private float PanelScale(Rect view) => _scale;
        private string Local(string chinese, string english) => _chinese ? chinese : english;
        private static void Fill(Rect r, Color c) { }
        private static void Check(bool ok, string message) { if (!ok) throw new Exception(message); }

        private void Frame(int click = -1)
        {
            Event.current.type = click < 0 ? EventType.Repaint : EventType.MouseUp;
            if (click >= 0) Event.current.mousePosition = GUI.Buttons[click].center;
            GUI.Buttons.Clear();
            GUI.Labels.Clear();
            DrawClock(_view);
        }

        private void Run()
        {
            var environment = new SceneEnvironment { TimeOfDay = 7f + 25f / 3600f };
            var ui = _scene.FlightUI;
            Frame();
            Check(GUI.Labels.Contains("--:--"), "No environment");
            _scene.Environment = environment;
            Frame();
            Check(GUI.Labels.Count == 7 && GUI.Labels.Contains("场景时间") && GUI.Labels.Contains("07:00"),
                "Time of Day without the scene calendar or seconds");
            Check(GUI.Buttons.Count == 4 && ClockBounds(_view).width == 388, "Single-player size");
            var label = _clockTime;
            environment.TimeOfDay = 7f + 59.9f / 3600f;
            Frame();
            Check(ReferenceEquals(label, _clockTime), "Do not round into the next minute or rebuild the label");
            environment.TimeOfDay = 23f + 3599f / 3600f;
            Frame();
            Check(GUI.Labels.Contains("23:59"), "Last minute");
            environment.TimeOfDay = 24f;
            Frame();
            Check(GUI.Labels.Contains("24:00"), "Environment slider endpoint");
            environment.TimeOfDay = 0;
            Frame();
            Check(GUI.Labels.Contains("00:00"), "Midnight");
            Frame(0); Frame(1); Frame();
            Check(PauseManager.Paused && PauseManager.SlowMotionEnabled && GUI.Labels.Contains("继续"), "Paused speed selection");
            environment.TimeOfDay = 18.75f;
            Frame();
            Check(GUI.Labels.Contains("18:45"), "Environment edit while paused");
            Frame(0); Frame();
            Check(!PauseManager.Paused && GUI.Labels.Contains("0.125×"), "Resume");
            Frame(3); Frame();
            Check(GUI.Labels.Contains("2.5×"), "Fast");
            Frame(2); Frame();
            Check(GUI.Labels.Contains("1×"), "Normal");
            PauseManager.AllowTimeScaleChanges = false;
            Frame(0); Frame(3);
            Check(!PauseManager.Paused && !PauseManager.FastForwardEnabled, "Restricted state");
            PauseManager.AllowTimeScaleChanges = true;
            ui.Flyouts = ui.Menu = ui.Widget = ui;
            Frame(1); Check(ui.Selected == "time-slow-button", "Slow control");
            Frame(2); Check(ui.Selected == "time-normal-button", "Normal control");
            Frame(3); Check(ui.Selected == "time-fast-button", "Fast control");
            Event.current.button = 1;
            Frame(0); Frame(1);
            Check(!PauseManager.Paused && ui.Selected == "time-fast-button", "Secondary click");
            _chinese = false;
            foreach (var mode in new[] { FlightUIScript.MultiplayerStateType.Server, FlightUIScript.MultiplayerStateType.Client })
            {
                ui.MultiplayerState = mode;
                Frame();
                Check(GUI.Buttons.Count == 0 && GUI.Labels.Count == 2 && ClockBounds(_view).width == 255, "Network mode");
                Check(GUI.Labels[0] == "Time of Day" && GUI.Labels[1] == "18:45", "Network scene clock");
            }
            foreach (float invalid in new[] { -1f, float.NaN, float.PositiveInfinity, 25f })
            {
                environment.TimeOfDay = invalid;
                Frame();
                Check(GUI.Labels.Contains("--:--"), "Invalid scene time");
            }
            _scene.Environment = new SceneEnvironment { TimeOfDay = 9.5f };
            Frame();
            Check(GUI.Labels.Contains("09:30"), "Environment replaced");
            _scene.Environment = null;
            Frame();
            Check(GUI.Labels.Contains("--:--"), "Stale time after environment removal");
            ui.MultiplayerState = FlightUIScript.MultiplayerStateType.SinglePlayer;
            foreach (float scale in new[] { .75f, 1f, 1.25f, 1.5f, 1.75f, 2f })
            {
                _scale = scale;
                Frame();
                var bounds = ClockBounds(_view);
                float last = bounds.x;
                foreach (var button in GUI.Buttons)
                {
                    Check(button.x >= last && button.xMax <= bounds.xMax && button.yMax <= bounds.yMax, "Button layout");
                    last = button.xMax;
                }
                var small = new Rect(3, 6, 150, 40);
                Check(ClockBounds(small).xMin >= 2.99f && ClockBounds(small).yMax <= small.yMax + .01f, "Small viewport");
            }
            DisposeClock();
            Check(_clockArrow == null, "Icon released");
        }

        public static void Main()
        {
            new TacticalChart().Run();
            Console.WriteLine("Chart clock offline checks passed.");
        }
    }
}
