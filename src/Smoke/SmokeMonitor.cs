#if SP2_SMOKE_MONITOR
using System;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text;
using System.Threading.Tasks;
using BepInEx;
using UnityEngine;

namespace SP2MissileSmoke
{
    internal struct SmokeFrame
    {
        internal int Frame, Trails, Knots, Accepted, Requests, Spans, Segments, Draws, Puffs, Gc0;
        internal int Width, Height;
        internal float Fov, ProjectionScale;
        internal float? CameraTravel, Wheel;
        internal VolumeQuality? Quality;
        internal bool? Tiled;
        internal long History, Flush, Prepare, Submit, PuffPrepare, PuffSubmit;
        internal double Time, FrameMs, LatestGpuMs;
        internal ulong GpuTimestamp;

        internal const string Header = "frame,realtime_s,frame_ms,below_30fps,gc0_count,latest_gpu_ms," +
            "gpu_frame_timestamp,trails,knots,volume_accepted,volume_requests,spans,segments,volume_draws," +
            "puff_meshes,history_ms,volume_flush_ms,volume_prepare_ms,volume_submit_ms,puff_prepare_ms,puff_submit_ms," +
            "vertical_fov_deg,scaled_width,scaled_height,vertical_projection_scale,camera_forward_m,wheel_delta," +
            "volume_quality,volume_tiled";

        internal static double Ms(long ticks) => ticks * (1000.0 / Stopwatch.Frequency);
        internal const double SlowMs = 1000.0 / 30;
        internal static bool Valid(double ms) => ms > 0 && !double.IsInfinity(ms);

        internal string Csv()
        {
            var culture = CultureInfo.InvariantCulture;
            return string.Format(culture,
                "{0},{1:F6},{2},{3},{4},{5},{6},{7},{8},{9},{10},{11},{12},{13},{14},{15:F4},{16:F4},{17:F4},{18:F4},{19:F4},{20:F4},{21},{22},{23},{24},{25:F4},{26:F3},{27},{28}",
                Frame, Time, Valid(FrameMs) ? FrameMs.ToString("F4", culture) : "",
                Valid(FrameMs) ? (FrameMs > SlowMs ? "1" : "0") : "", Gc0,
                Valid(LatestGpuMs) ? LatestGpuMs.ToString("F4", culture) : "",
                GpuTimestamp > 0 ? GpuTimestamp.ToString(culture) : "",
                Trails, Knots, Accepted, Requests, Spans, Segments, Draws, Puffs,
                Ms(History), Ms(Flush), Ms(Prepare), Ms(Submit), Ms(PuffPrepare), Ms(PuffSubmit),
                Fov > 0 ? Fov.ToString("F3", culture) : "",
                Width > 0 ? Width.ToString(culture) : "", Height > 0 ? Height.ToString(culture) : "",
                ProjectionScale > 0 ? ProjectionScale.ToString("G9", culture) : "", CameraTravel, Wheel,
                Quality, Tiled.HasValue ? (Tiled.Value ? "1" : "0") : "");
        }
    }

    // Read the entire interval on each HUD refresh so a spike between updates remains visible.
    internal sealed class SmokeWindow
    {
        private readonly double[] _end = new double[2048], _ms = new double[2048];
        private int _next;

        internal void Add(double now, double ms)
        {
            if (!SmokeFrame.Valid(ms)) return;
            _end[_next] = now;
            _ms[_next] = ms;
            _next = (_next + 1) % _ms.Length;
        }

        internal double Peak(double now, out int slow)
        {
            double peak = 0;
            slow = 0;
            int index = _next;
            for (int i = 0; i < _ms.Length; ++i)
            {
                if (--index < 0) index = _ms.Length - 1;
                if (_ms[index] == 0 || now - _end[index] > 2) break;
                peak = Math.Max(peak, _ms[index]);
                if (_ms[index] > SmokeFrame.SlowMs) ++slow;
            }
            return peak;
        }
    }

    // Only the main thread touches this ring. The writer receives a chronological copy.
    internal sealed class SmokeSamples
    {
        private readonly SmokeFrame[] _frames;
        private int _first;
        internal int Count { get; private set; }

        internal SmokeSamples(int capacity = 32768) { _frames = new SmokeFrame[capacity]; }

        private void Drop()
        {
            _first = (_first + 1) % _frames.Length;
            --Count;
        }

        internal void Add(SmokeFrame sample)
        {
            if (sample.Knots == 0) return;
            while (Count > 0 && (Count == _frames.Length || sample.Time - _frames[_first].Time > 180))
                Drop();
            _frames[(_first + Count) % _frames.Length] = sample;
            ++Count;
        }

        internal SmokeFrame[] Snapshot()
        {
            var copy = new SmokeFrame[Count];
            int n = Math.Min(Count, _frames.Length - _first);
            Array.Copy(_frames, _first, copy, 0, n);
            Array.Copy(_frames, 0, copy, n, Count - n);
            return copy;
        }

        internal void SavedThrough(int frame)
        {
            while (Count > 0 && _frames[_first].Frame <= frame) Drop();
        }

        internal static void Write(string directory, SmokeFrame[] rows)
        {
            Directory.CreateDirectory(directory);
            using (var stream = new FileStream(Path.Combine(directory, "frames.csv"), FileMode.CreateNew, FileAccess.Write))
            using (var writer = new StreamWriter(stream, new UTF8Encoding(false), 65536))
            {
                writer.WriteLine(SmokeFrame.Header);
                foreach (var row in rows) writer.WriteLine(row.Csv());
            }
        }
    }

    [DefaultExecutionOrder(1002)]
    internal sealed class SmokeMonitor : MonoBehaviour
    {
        private static SmokeMonitor _instance;
        private static SmokeFrame _current;
        private readonly SmokeSamples _samples = new SmokeSamples();
        private readonly SmokeWindow _recent = new SmokeWindow();
        private readonly FrameTiming[] _gpu = new FrameTiming[1];
        private bool _timing, _captured, _show, _noKeys;
        private ulong _lastGpu;
        private int _gc0, _lastWritten;
        private Camera _previousCamera;
        private Vector3 _previousEye;
        private int _viewFrame;
        private Task _writer;
        private string _folder, _hud, _notice;
        private double _nextDisplay, _noticeUntil;
        private GUIStyle _style;

        internal static long Stamp() => Stopwatch.GetTimestamp();

        internal static void History(long start, int knots)
        {
            _current.History += Stamp() - start;
            if (knots == 0) return;
            ++_current.Trails;
            _current.Knots += knots;
        }

        internal static void VolumeAccepted() => ++_current.Accepted;
        internal static void VolumeFlushed(long start) => _current.Flush += Stamp() - start;

        internal static void View(Camera camera, Vector3 origin)
        {
            if (_current.Width > 0 || _current.Knots == 0 || camera == null) return;
            _current.Width = camera.scaledPixelWidth;
            _current.Height = camera.scaledPixelHeight;
            if (!camera.orthographic) _current.Fov = camera.fieldOfView;
            // A custom lens may keep fieldOfView constant. Orbit zoom moves the eye instead.
            _current.ProjectionScale = Math.Abs(camera.projectionMatrix.m11);
            var monitor = _instance;
            if (monitor == null) return;
            var transform = camera.transform;
            Vector3 eye = transform.position + origin;
            if (monitor._previousCamera == camera && monitor._viewFrame + 1 == _current.Frame)
                _current.CameraTravel = Vector3.Dot(eye - monitor._previousEye, transform.forward);
            monitor._previousEye = eye;
            monitor._previousCamera = camera;
            monitor._viewFrame = _current.Frame;
            if (!monitor._noKeys) _current.Wheel = Input.mouseScrollDelta.y;
        }

        internal static long VolumePrepared(long start, int requests, int spans, int segments)
        {
            long now = Stamp();
            _current.Prepare += now - start;
            _current.Requests += requests;
            _current.Spans += spans;
            _current.Segments += segments;
            return now;
        }

        internal static void VolumeSubmitted(long start, int draws, VolumeQuality quality, bool tiled)
        {
            _current.Submit += Stamp() - start;
            _current.Draws += draws;
            _current.Quality = quality;
            _current.Tiled = tiled;
        }

        internal static void Puffs(long start, long submit, int count)
        {
            _current.PuffPrepare += submit - start;
            _current.PuffSubmit += Stamp() - submit;
            _current.Puffs += count;
        }

        private void Awake()
        {
            useGUILayout = false;
            _instance = this;
            _current = default;
            _gc0 = GC.CollectionCount(0);
            try { _timing = FrameTimingManager.IsFeatureEnabled(); }
            catch (Exception) { _timing = false; }
        }

        private void LateUpdate()
        {
            if (!_timing || (!_show && _current.Knots == 0)) return;
            try
            {
                FrameTimingManager.CaptureFrameTimings();
                _captured = true;
            }
            catch (Exception) { _timing = false; }
        }

        // Unity returns the latest completed GPU frame asynchronously. Its timestamp
        // identifies the GPU sample independently of the CPU frame being recorded.
        private void ReadGpu()
        {
            if (!_captured) return;
            _captured = false;
            try
            {
                if (FrameTimingManager.GetLatestTimings(1, _gpu) == 0) return;
                var t = _gpu[0];
                if (t.frameStartTimestamp == _lastGpu || t.frameStartTimestamp == 0 ||
                    !SmokeFrame.Valid(t.gpuFrameTime)) return;
                _current.GpuTimestamp = _lastGpu = t.frameStartTimestamp;
                _current.LatestGpuMs = t.gpuFrameTime;
            }
            catch (Exception) { _timing = false; }
        }

        private void Update()
        {
            Poll(false);
            bool save = false;
            try
            {
                if (!_noKeys && (Input.GetKey(KeyCode.LeftControl) || Input.GetKey(KeyCode.RightControl)))
                {
                    if (Input.GetKeyDown(KeyCode.F8))
                    {
                        _show = !_show;
                        _nextDisplay = 0;
                    }
                    save = Input.GetKeyDown(KeyCode.F9);
                }
            }
            catch (InvalidOperationException) { _noKeys = true; }
            FinishFrame();
            if (save) Save(false);
        }

        private void FinishFrame()
        {
            int frame = Time.frameCount;
            double now = Time.realtimeSinceStartupAsDouble;
            int gc = GC.CollectionCount(0);
            // This Update knows the previous frame's duration. A partial frame on shutdown has none.
            if (frame == _current.Frame + 1) _current.FrameMs = Time.unscaledDeltaTime * 1000.0;
            _recent.Add(now, _current.FrameMs);
            ReadGpu();
            if (_show || _current.Knots > 0)
            {
                _current.Gc0 = gc - _gc0;
                _samples.Add(_current);
                if (_show && now >= _nextDisplay)
                {
                    _nextDisplay = now + 0.25;
                    double peak = _recent.Peak(now, out int slow);
                    _hud = Hud(_current, _samples.Count, peak, slow);
                }
            }
            _gc0 = gc;
            _current = new SmokeFrame { Frame = frame, Time = now };
        }

        private static string Hud(SmokeFrame s, int count, double peak, int slow)
        {
            string fps = SmokeFrame.Valid(s.FrameMs) ? $"{1000 / s.FrameMs:F0} fps   {s.FrameMs:F1} ms" : "fps n/a";
            string gpu = SmokeFrame.Valid(s.LatestGpuMs) ? $"{s.LatestGpuMs:F1} ms" : "n/a";
            string recent = peak > 0 ? $"Peak {peak:F1} ms   Frames > 33.33 ms   {slow}" : "n/a";
            return $"Smoke {s.Quality}   {fps}   GPU latest {gpu}   GC0 {s.Gc0}\n" +
                $"Last 2 s   {recent}\n" +
                $"Trails {s.Trails}   Knots {s.Knots}   Volume draws {s.Draws}   Puff meshes {s.Puffs}\n" +
                $"CPU ms   History {SmokeFrame.Ms(s.History):F2}   Volume {SmokeFrame.Ms(s.Flush):F2}   " +
                $"Puffs {SmokeFrame.Ms(s.PuffPrepare+s.PuffSubmit):F2}\n" +
                $"Ctrl+F8 hide    Ctrl+F9 save    {count} smoke frames";
        }

        private void Notice(string text)
        {
            _notice = text;
            _noticeUntil = Time.realtimeSinceStartupAsDouble + 4;
        }

        private void OnGUI()
        {
            bool message = _notice != null && Time.realtimeSinceStartupAsDouble < _noticeUntil;
            if ((!message && !_show) || Event.current.type != EventType.Repaint) return;
            if (_style == null)
                _style = new GUIStyle(GUI.skin.box) { alignment = TextAnchor.MiddleLeft, fontSize = 14 };
            float y = 110;
            if (_show)
            {
                GUI.Box(new Rect(12, y, 465, 105), _hud, _style);
                y += 107;
            }
            if (message) GUI.Box(new Rect(12, y, 465, 31), _notice, _style);
        }

        private void Save(bool automatic)
        {
            Poll(automatic);
            if (_writer != null) { Notice("Saving smoke frames..."); return; }
            if (_samples.Count == 0)
            {
                if (!automatic) Notice("No new smoke frames");
                return;
            }
            var snapshot = _samples.Snapshot();
            _lastWritten = snapshot[snapshot.Length - 1].Frame;
            _folder = "smoke-" + DateTime.UtcNow.ToString("yyyyMMdd-HHmmss-fff", CultureInfo.InvariantCulture) + "-" + _lastWritten;
            string path = Path.Combine(Paths.BepInExRootPath, "diagnostics", _folder);
            _writer = Task.Run(() => SmokeSamples.Write(path, snapshot));
            if (!automatic) Notice("Saving smoke frames...");
        }

        private void Poll(bool wait)
        {
            if (_writer == null || (!wait && !_writer.IsCompleted)) return;
            try
            {
                _writer.GetAwaiter().GetResult();
                _samples.SavedThrough(_lastWritten);
                Notice("Saved diagnostics/" + _folder + "/frames.csv");
            }
            catch (Exception error)
            {
                Notice("Smoke save failed. Press Ctrl+F9 to retry. " + error.GetType().Name);
            }
            _writer = null;
        }

        internal static void SceneEnded()
        {
            if (_instance == null) return;
            _instance._previousCamera = null;
            _instance.FinishFrame();
            _instance.Save(true);
        }

        internal static void Shutdown()
        {
            if (_instance == null) return;
            SceneEnded();
            _instance.Poll(true);
            _instance.enabled = false;
            _instance = null;
        }

        private void OnApplicationQuit() => Shutdown();
        private void OnDestroy() { if (_instance == this) Shutdown(); }
    }
}
#endif
