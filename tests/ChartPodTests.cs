using System;
using System.Collections.Generic;
using Assets.Scripts;
using Assets.Scripts.Craft.Parts.Modifiers;
using Assets.Scripts.Flight.Combat;
using UnityEngine;

// Scene, IMGUI and ray-query doubles. The production pod code still uses
// Unity's vectors, rays, rectangles and scalar math in this offline test.
namespace Assets.Scripts
{
    internal class GameWorld
    {
        internal static GameWorld Instance = new GameWorld();
        internal float? FloatingOriginSeaLevel = -30;
    }

    internal static class Utility
    {
        private static readonly Vector3 Shift = new Vector3(104000, 30, 80900);
        internal static Vector3 ConvertFloatingOriginToAbsolutePosition(Vector3 position) => position + Shift;
        internal static Vector3 ConvertAbsoluteToFloatingOriginPosition(Vector3 position) => position - Shift;
        internal static bool Blocked;
        internal static float Surface = -30;
        internal static Vector3? GetTerrainOrSeaIntersection(Ray ray, float sea, float range, int layers)
        {
            if (layers != 76558336 || sea != -30) throw new Exception("Wrong layer mask or floating origin");
            if (ray.direction.y >= 0) return null;
            float distance = (Surface - ray.origin.y) / ray.direction.y;
            if (distance >= range) return null;
            return ray.GetPoint(Blocked && ray.direction.x != 0 ? distance / 2 : distance);
        }
    }
}

namespace Assets.Scripts.Flight.Combat
{
    internal sealed class TargetingSystem
    {
        public enum TargetingSystemMode { Off, AirToGround }
        internal TargetingSystemMode Mode = TargetingSystemMode.AirToGround;
        internal bool Active = true;
        internal object Aircraft = new object(), CurrentTarget;
        internal readonly List<TrackedTarget> Targets = new List<TrackedTarget>();
    }

    internal sealed class TrackedTarget { internal object Target; }

    internal sealed class LaserTarget
    {
        internal bool IsDead = false, Visible = true, IsActive = true, IsUserInteracting = false;
        internal TargetingPodScript TargetingPod;
        internal Vector3 Position;
    }
}

namespace Assets.Scripts.Craft.Parts.Modifiers
{
    internal sealed class TargetingPodScript
    {
        internal TargetingPodScript PartScript => this;
        internal TargetingPodScript Data => this;
        internal TargetingPodScript Part => this;
        internal TargetingPodScript transform => this;
        internal Vector3 position = new Vector3(120, 30, 20);
        internal object Aircraft;
        internal bool ConnectedToMainCockpit = true, IsActive = true;
        internal int Id, Updates;
        internal float MaxDistance = 100;
        internal LaserTarget Target;
        internal void UpdateLaserTarget(Ray ray)
        {
            if (ray.origin != position) throw new Exception("Ray did not start at the pod");
            Target.Position = Utility.GetTerrainOrSeaIntersection(ray, -30, MaxDistance, 76558336).Value;
            Target.IsActive = true;
            Updates++;
        }
    }
}

namespace SP2MissileOptimization.Map
{
    internal enum EventType { Repaint, MouseDown, MouseDrag, MouseUp, ScrollWheel, KeyDown, Used }
    internal class Event
    {
        internal static Event current;
        internal EventType type, rawType;
        internal int button;
        internal Vector2 mousePosition;
        internal KeyCode keyCode;
        internal bool isMouse => type == EventType.MouseDown || type == EventType.MouseDrag || type == EventType.MouseUp;
        internal void Use() { type = EventType.Used; }
    }
    internal static class GUI { internal static bool enabled = true; }
    internal enum FocusType { Passive }
    internal enum TextAnchor { MiddleCenter }
    internal static class GUIUtility
    {
        internal static int hotControl;
        internal static int GetControlID(int hash, FocusType type) => 15;
    }
    internal static class ChartProjection
    {
        internal static Vector2 Point(Vector3 p, Vector3 center, Vector2 half, float mpp) =>
            half + new Vector2(p.x - center.x, center.z - p.z) / mpp;
    }

    internal sealed partial class TacticalChart
    {
        private readonly TargetingSystem _radar = new TargetingSystem();
        private TacticalChart _scene => this;
        private TacticalChart LocalPlayer => this;
        private object Aircraft => _radar.Aircraft;
        private object _selected = new object(), _previousClick = new object();
        private Vector3 _own;
        private TacticalChart _ui => this;
        private float UiScale = 1.5f;
        private TacticalChart _measure => this;
        private TacticalChart _label => this;
        private string text;
        private static Color Ink = Color.white, Muted = Color.gray, ChartBlack = Color.black;
        private float Radius(bool compact) => (compact ? 10 : 16) * UiScale;
        private Rect Label(Rect view, Vector2 pointer, float radius, float width, Vector2 direction, float height) => default;
        private static string FormatDistance(float distance) => distance.ToString();
        private static string Local(string cn, string en) => en;
        private Vector2 CalcSize(TacticalChart value) => new Vector2(value.text.Length * 9, 15);
        private object _overlappingContact;
        private object Hit(Vector2 mouse, Vector3 center, Vector2 half, float mpp, bool compact) => _overlappingContact;
        private static void Line(Vector2 a, Vector2 b, Color color, float width) { }
        private static void Fill(Rect rect, Color color) { }
        private static void Outline(Rect rect, Color color) { }
        private static void LabelAligned(Rect rect, string label, Color color, TextAnchor anchor) { }
        private float _radius;
        private Vector2 _origin;
        private void Circle(Vector2 center, float radius, Rect view) { _origin = center; _radius = radius; }

        private readonly Rect _view = new Rect(0, 0, 1024, 640);
        private Vector3 _center;
        private const float Mpp = .5f;
        private bool Input(EventType type, Vector2 point, bool covered = false, int button = 0, bool compact = false)
        {
            Event.current = new Event { type = type, rawType = type, button = button, mousePosition = point, keyCode = KeyCode.Escape };
            bool consumed = HandlePodInput(_view, _center, Mpp, compact, covered);
            if (type == EventType.Repaint) DrawPods(_view, _center, Mpp, compact);
            return consumed;
        }

        private TargetingPodScript Pod(int id)
        {
            var pod = new TargetingPodScript { Id = id, Aircraft = Aircraft };
            pod.Target = new LaserTarget { TargetingPod = pod, Position = pod.position + new Vector3(0, -60, 40) };
            _radar.Targets.Add(new TrackedTarget { Target = pod.Target });
            return pod;
        }

        private static void Check(bool ok, string why) { if (!ok) throw new Exception(why); }

        public static void Main() => new TacticalChart().Run();

        private void Run()
        {
            var a = Pod(42);
            var b = Pod(20);
            Pod(21).Aircraft = new object();
            Pod(22).IsActive = false;
            Pod(23).ConnectedToMainCockpit = false;
            Pod(24).Target.IsDead = true;
            _own = Utility.ConvertFloatingOriginToAbsolutePosition(a.position);
            _center = _own + new Vector3(11, 0, -6);
            var own = ChartProjection.Point(_own, _center, _view.center, Mpp);
            Input(EventType.Repaint, own);
            Check(_podMarks.Count == 2 && !_podMarks[0].Badge.Overlaps(_podMarks[1].Badge), "Independent laser handles");
            Vector2 handle = _podMarks[1].Badge.center;
            _overlappingContact = new object();
            Check(!Input(EventType.MouseDown, _podMarks[1].Point), "A laser swallowed a player click");
            Check(!Input(EventType.MouseDown, handle, true) && !Input(EventType.MouseDown, handle, compact:true), "Input behind UI");
            Check(Input(EventType.MouseDown, handle) && _pressedPod == b.Target, "Overlapping pod selection");
            var aim = own + new Vector2(60, -80);
            Input(EventType.MouseDrag, aim);
            Input(EventType.Repaint, aim);
            Check(_origin == own && Math.Abs(_radius - 160) < .001f && b.Updates == 0, "Projected radius or preview");
            Input(EventType.MouseUp, aim);
            Check(b.Target.Position == b.position + new Vector3(30, -60, 40) && b.Updates == 1 && a.Updates == 0 &&
                  GUIUtility.hotControl == 0 && _radar.CurrentTarget == b.Target && _selected == null && _previousClick == null,
                  "Native retarget of one local pod");
            _overlappingContact = null;
            var start = _podMarks[0].Point;
            foreach (string reason in new[] { "range", "blocked", "panel", "escape", "right", "stale", "lost capture" })
            {
                Check(Input(EventType.MouseDown, start), "Capture for " + reason);
                var end = reason == "range" ? own + new Vector2(165, 0) : aim;
                Utility.Blocked = reason == "blocked";
                Input(EventType.MouseDrag, end);
                if (reason == "escape") Input(EventType.KeyDown, end);
                if (reason == "right") Input(EventType.MouseDown, end, button:1);
                if (reason == "stale") a.IsActive = false;
                if (reason == "lost capture") GUIUtility.hotControl = 97;
                Input(EventType.MouseUp, end, reason == "panel");
                Check(a.Updates == 0 && b.Updates == 1 && _pressedPod == null &&
                    GUIUtility.hotControl == (reason == "lost capture" ? 97 : 0), "Unsafe drop on " + reason);
                GUIUtility.hotControl = 0;
                Utility.Blocked = false;
                a.IsActive = true;
            }
            a.Target.IsActive = false;
            Utility.Surface = 20;
            Input(EventType.Repaint, own);
            Check(_podMarks[0].Point == own && _podMarks[0].Name == "L1", "Missing unlocated laser handle");
            Check(Input(EventType.MouseDown, _podMarks[0].Badge.center), "Unlocated laser");
            var high = own + new Vector2(180, 0);
            Input(EventType.MouseDrag, high);
            Input(EventType.Repaint, high);
            Input(EventType.MouseUp, high);
            Check(a.Updates == 1 && a.Target.Position == a.position + new Vector3(90, -10, 0) &&
                Math.Abs(_radius - 2*Math.Sqrt(9900)) < .001f, "Elevated terrain ignored");
            _radar.Mode = TargetingSystem.TargetingSystemMode.Off;
            Input(EventType.Repaint, own);
            Check(_podMarks.Count == 0, "Inactive mode retained laser markers");
            Console.WriteLine("PASS per-pod chart selection, floating-origin aim, range ring, occlusion, cancellation and elevated terrain");
        }
    }
}
