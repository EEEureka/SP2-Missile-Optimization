using System;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using SP2MissileSmoke;
using UnityEngine;

// Keep these tests independent of a Unity process and the installed plugin.
namespace BepInEx { internal static class Paths { internal static string BepInExRootPath; } }
namespace UnityEngine
{
    internal sealed class DefaultExecutionOrder : Attribute { public DefaultExecutionOrder(int order) { } }
    internal class MonoBehaviour { public bool enabled = true, useGUILayout = true; }
    internal enum KeyCode { LeftControl, RightControl, F8, F9 }
    internal enum TextAnchor { MiddleLeft }
    internal enum EventType { Repaint }
    internal class Event { public static Event current = new Event(); public EventType type = EventType.Repaint; }
    internal struct Rect { public Rect(float x, float y, float w, float h) { } }
    internal class GUIStyle
    {
        public TextAnchor alignment;
        public int fontSize;
        public GUIStyle(object style) { }
    }
    internal static class GUI
    {
        public static readonly Skin skin = new Skin();
        internal class Skin { public object box = new object(); }
        public static string Text;
        public static void Box(Rect rect, string label, GUIStyle style) { Text += label; }
    }
    internal struct Vector3
    {
        public float z;
        public static Vector3 operator +(Vector3 a, Vector3 b) => new Vector3 { z = a.z + b.z };
        public static Vector3 operator -(Vector3 a, Vector3 b) => new Vector3 { z = a.z - b.z };
        public static float Dot(Vector3 a, Vector3 b) => a.z * b.z;
    }
    internal class Camera
    {
        public Camera transform => this;
        public Camera projectionMatrix => this;
        public float m11 = 31.25f;
        public Vector3 position, forward = new Vector3 { z = 1 };
        public int scaledPixelWidth = 1440, scaledPixelHeight = 900;
        public bool orthographic = false;
        public float fieldOfView = 3.5f;
    }
    internal static class Time
    {
        public static int frameCount = 10;
        public static double realtimeSinceStartupAsDouble = 1;
        public static float unscaledDeltaTime = .01f;
    }
    internal static class Input
    {
        internal static readonly Scroll mouseScrollDelta = new Scroll();
        internal class Scroll { public float y = -1f; }
        public static KeyCode? Key, Ctrl;
        public static bool GetKey(KeyCode key) => key == Ctrl;
        public static bool GetKeyDown(KeyCode key) => key == Key;
    }
    internal struct FrameTiming { public ulong frameStartTimestamp; public double gpuFrameTime; }
    internal static class FrameTimingManager
    {
        public static bool Fail;
        public static bool IsFeatureEnabled() => true;
        public static void CaptureFrameTimings() { }
        public static uint GetLatestTimings(uint count, FrameTiming[] timings)
        {
            if (Fail) throw new InvalidOperationException();
            timings[0] = new FrameTiming { frameStartTimestamp = 25, gpuFrameTime = 2.5 };
            return 1;
        }
    }
}

internal static class SmokeMonitorTests
{
    private static void Check(bool ok, string what)
    {
        if (!ok) throw new Exception(what);
    }

    private static void Buffer()
    {
        var ring = new SmokeSamples(3);
        ring.Add(default);
        Check(ring.Count == 0, "Empty frame recorded");
        for (int i = 1; i <= 4; i++)
            ring.Add(new SmokeFrame { Frame = i, Time = i, Knots = 1 });
        var copy = ring.Snapshot();
        ring.Add(new SmokeFrame { Frame = 5, Time = 5, Knots = 1 });
        Check(copy.Select(f => f.Frame).SequenceEqual(new[] { 2, 3, 4 }), "Snapshot changed during save");
        ring.SavedThrough(4);
        Check(ring.Snapshot().Single().Frame == 5, "Save discarded newer data");
        ring.Add(new SmokeFrame { Frame = 6, Time = 186, Knots = 2 });
        Check(ring.Snapshot().Single().Frame == 6, "Expired samples retained");
        var unavailable = new SmokeFrame { FrameMs = double.NaN, LatestGpuMs = double.PositiveInfinity }.Csv().Split(',');
        Check(unavailable[2] == "" && unavailable[3] == "" && unavailable[5] == "", "Missing data misreported");
    }

    private static void Window()
    {
        var recent = new SmokeWindow();
        for (int i = 0; i < 2300; i++) recent.Add(i / 100.0, 10);
        recent.Add(23, double.NaN);
        recent.Add(23.01, 68);
        recent.Add(23.05, 34);
        recent.Add(23.15, 33);
        Check(recent.Peak(23.25, out int n) == 68 && n == 2, "Missed short spikes");
        Check(recent.Peak(25.03, out n) == 34 && n == 1, "Stale spike retained");
        Check(recent.Peak(25.3, out n) == 0 && n == 0, "Expired window");
    }

    private static readonly SmokeMonitor Monitor = new SmokeMonitor();
    private static void Call(string method) =>
        typeof(SmokeMonitor).GetMethod(method, BindingFlags.Instance | BindingFlags.NonPublic).Invoke(Monitor, null);

    private static void Tick(float dt, KeyCode? key = null, KeyCode? ctrl = null)
    {
        Call("LateUpdate");
        Input.Key = key;
        Input.Ctrl = ctrl;
        ++Time.frameCount;
        Time.unscaledDeltaTime = dt;
        Time.realtimeSinceStartupAsDouble += dt;
        Call("Update");
    }

    private static void Lifecycle(string folder)
    {
        BepInEx.Paths.BepInExRootPath = folder;
        Call("Awake");
        Tick(.01f, KeyCode.F8);
        Call("OnGUI");
        Check(GUI.Text == null, "F8 without Ctrl opened HUD");
        Tick(.01f, KeyCode.F8, KeyCode.RightControl);
        SmokeMonitor.History(SmokeMonitor.Stamp(), 25);
        var camera = new Camera();
        SmokeMonitor.View(camera, default);
        SmokeMonitor.VolumeAccepted();
        SmokeMonitor.VolumeSubmitted(SmokeMonitor.VolumePrepared(SmokeMonitor.Stamp(), 1, 20, 14), 3,
            VolumeQuality.Balanced, true);
        Tick(.07f);
        SmokeMonitor.History(SmokeMonitor.Stamp(), 30);
        camera.position.z = -998f;
        camera.m11 = 64f;
        SmokeMonitor.View(camera, new Vector3 { z = 1000f });
        SmokeMonitor.View(camera, default);
        Tick(.1f);
        FrameTimingManager.Fail = true;
        Tick(.1f);
        Call("OnGUI");
        Check(GUI.Text.Contains("Peak 100") && GUI.Text.Contains("33.33 ms   3") &&
            GUI.Text.Contains("GPU latest n/a"), "HUD lost a spike or showed stale GPU timing");
        Check(!Directory.Exists(folder), "Wrote to disk during sampling");
        Tick(.01f, KeyCode.F9, KeyCode.LeftControl);
        SmokeMonitor.History(SmokeMonitor.Stamp(), 31);
        SmokeMonitor.SceneEnded();
        Call("OnApplicationQuit");
        Call("OnDestroy");
        var files = Directory.GetFiles(folder, "frames.csv", SearchOption.AllDirectories);
        var rows = files.SelectMany(f => File.ReadAllLines(f).Skip(1)).Select(row => row.Split(','))
            .OrderBy(row => int.Parse(row[0])).ToArray();
        Check(files.Length == 2 && rows.Length == 3, "Duplicate or missing exports");
        Check(rows.All(r => r.Length == SmokeFrame.Header.Split(',').Length), "CSV structure changed");
        Check(rows[0][27] == "Balanced" && rows[0][28] == "1" && rows[1][27] == "" && rows[1][28] == "",
            "Volume quality should only be recorded on frames with volume submissions");
        Check(rows[0][0] == "12" && rows[0][2] == "70.0000" && rows[0][5] == "2.5000" &&
            rows[0][13] == "3" && rows[0][21] == "3.500" && rows[0][22] == "1440", "Incorrect CPU frame or camera data");
        Check(rows[1][5] == "" && rows[2][2] == "" && rows[2][8] == "31", "Stale GPU or incomplete frame timing");
        Check(rows[0][24] == "31.25" && rows[0][25] == "" && rows[1][24] == "64" &&
            rows[1][25] == "2.0000" && rows[1][26] == "-1.000" && rows[2][24] == "",
            "Custom zoom, floating origin compensation, or single view sample per frame");
    }

    public static void Main(string[] args)
    {
        CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("de-DE");
        Buffer();
        Window();
        Lifecycle(args[0]);
        Console.WriteLine("PASS smoke monitor ring, spike window, shortcuts, GPU gaps and non-overlapping exports");
    }
}
