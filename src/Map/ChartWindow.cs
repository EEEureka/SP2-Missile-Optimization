using Assets.Scripts;
using Assets.Scripts.Flight;
using Assets.Scripts.Flight.Cameras;
using BepInEx.Configuration;
using UnityEngine;

namespace SP2MissileOptimization.Map
{
    [DefaultExecutionOrder(-20000)]
    internal sealed class ChartWindow : MonoBehaviour
    {
        private FlightSceneScript _scene;
        private TacticalChart _chart;
        private ChartManualSalvo _salvo;
        private readonly IslandChart _terrain = new IslandChart();
        internal static ChartOrbit CurrentOrbit { get; private set; }
        private ConfigFile _config;
        private ConfigEntry<KeyboardShortcut> _shortcut;
        private bool _mapPrimary;
        private readonly ChartLayer _layer = new ChartLayer();
        private bool _insetVisible = true;
        private readonly ChartInset _mapInset = new ChartInset(), _flightInset = new ChartInset(true);
        private readonly ChartInput _input = new ChartInput();
        private InsetHandle _grip;
        private Vector2 _press;
        private Rect _start;
        private int _control, _dragButton;
        private static ChartWindow _instance;
        // The in-flight designer keeps FlightSceneScript and its target registry alive.
        private static bool InFlightView
        {
            get
            {
                var scenes = Assets.Scripts.Game.Instance?.SceneManager;
                return scenes != null && scenes.InFlightScene && !scenes.InDesigner && !scenes.SceneTransitionInProgress;
            }
        }

        internal static bool ChatTyping => _instance != null && _instance._mapPrimary && _instance._chart?.ChatTyping == true &&
            Application.isFocused && InFlightView && Assets.Scripts.Game.Instance?.UserInterface?.ActiveDialog == null;
        internal static bool BlockGameMouse => _instance != null && _instance._chart != null && InFlightView &&
            Assets.Scripts.Game.Instance?.UserInterface?.ActiveDialog == null && Application.isFocused &&
            ((_instance.HasMapInput && _instance._input.Captures(_instance.InputArea, _instance._layer)) || (CurrentOrbit?.Active == true &&
            (Input.GetMouseButton(1) || Input.GetMouseButtonUp(1))));
        private RenderTexture _video, _previousTarget;
        private Camera _videoCamera;

        internal void Initialize(ConfigFile config)
        {
            _instance = this;
            _config = config;
            _shortcut = config.Bind("Map", "SwapViews", new KeyboardShortcut(KeyCode.M, KeyCode.LeftShift),
                "Swap the flight and tactical map views. The inset can also be double-clicked.");
        }

        private bool CheckFlightView()
        {
            if (InFlightView) return true;
            if (_chart != null) CloseChart();
            return false;
        }

        private void Update()
        {
            var scene = FlightSceneScript.Instance;
            if (scene == null || scene != _scene)
            {
                if (!ReferenceEquals(_scene, null)) CloseScene();
                if (scene == null || scene.TargetRegistry == null) return;
                _scene = scene;
            }
            if (!CheckFlightView()) return;
            if (_chart == null)
            {
                CurrentOrbit = new ChartOrbit();
                _chart = new TacticalChart(scene, _config);
                _salvo = new ChartManualSalvo(scene);
                _chart.ManualSalvo += _salvo.Request;
                _chart.ObserveTarget += CurrentOrbit.Observe;
                _chart.TargetRemoved += CurrentOrbit.Removed;
                _chart.DrawCoastline += _terrain.Draw;
                _chart.SwapViews += SwapViews;
            }
            var ui = Assets.Scripts.Game.Instance?.UserInterface;
            if (ui == null || ui.ActiveDialog != null || !Application.isFocused)
            {
                CancelGesture();
                _chart.CloseChat();
                _chart.CancelPan();
                _input.Suspend();
                _layer.Sync(null);
                ReleaseVideo();
                return;
            }
            _chart.Refresh();
            _salvo.Update();
            if (_mapPrimary && _insetVisible) SetVideo(ChartInset.Content(Inset(), UiScale));
            SyncLayer();
        }

        // Sample both shortcut edges after Rewired's Update, especially when both use the M key.
        private void LateUpdate()
        {
            // The editor can open after our early Update, before this frame's input and drawing.
            if (_chart == null || !CheckFlightView()) return;
            var ui = Assets.Scripts.Game.Instance?.UserInterface;
            if (ui == null || ui.ActiveDialog != null || _chart.ChatTyping || !ui.AllowKeyboardInputs || !Application.isFocused) return;
            if (_shortcut != null && _shortcut.Value.IsDown()) SwapViews();
            else if (ChartInsetBinding.Pressed)
            {
                _insetVisible = !_insetVisible;
                ApplyLayoutChange();
            }
        }

        private bool HasMapInput => _mapPrimary || _insetVisible;
        private static Rect ChartBounds => new Rect(Vector2.zero, ScreenSize);
        private ChartInset Layout => _mapPrimary ? _flightInset : _mapInset;
        private static Vector2 ScreenSize => new Vector2(Screen.width, Screen.height);
        private float UiScale => _chart?.UiScale ?? 1f;
        private Rect InsetArea => _mapPrimary ? _chart.MapArea(ScreenSize) : ChartBounds;
        private Rect Inset()
        {
            var area = InsetArea;
            Rect inset = Layout.Bounds(area.size, UiScale);
            inset.position += area.position;
            return inset;
        }
        private Rect InputArea => _mapPrimary ? ChartBounds : Inset();

        private void SwapViews()
        {
            _mapPrimary = !_mapPrimary;
            ApplyLayoutChange();
        }

        private void ApplyLayoutChange()
        {
            CancelGesture();
            _chart?.CancelPan();
            _input.Suspend();
            if (_mapPrimary && _insetVisible) SetVideo(ChartInset.Content(Inset(), UiScale));
            else ReleaseVideo();
            SyncLayer();
        }

        private void SyncLayer()
        {
            if (!_mapPrimary) _chart.CloseChat();
            bool wasActive = _layer.Active;
            _layer.Sync(_mapPrimary ? _chart.FlightMenuAnchor : null);
            if (!wasActive && _layer.Active)
            {
                CancelGesture();
                _chart.CancelPan();
            }
            if (HasMapInput) _input.Update(InputArea, _mapPrimary, _layer);
        }

        private void SetVideo(Rect size)
        {
            var camera = CameraManagerScript.Instance?.MainCamera;
            if (camera == null) { ReleaseVideo(); return; }
            int width = Mathf.Max(8, Mathf.RoundToInt(size.width));
            int height = Mathf.Max(8, Mathf.RoundToInt(size.height));
            if (_videoCamera == camera && _video != null && camera.targetTexture != _video)
            {
                // Another camera owner took over. Keep its surface and return to the game view.
                ReleaseVideo();
                _mapPrimary = false;
                return;
            }
            // Keep the existing surface during a drag. Reallocate once at the final size.
            const InsetHandle edges = InsetHandle.Left | InsetHandle.Right | InsetHandle.Top | InsetHandle.Bottom;
            if (_videoCamera == camera && _video != null && ((_grip & edges) != 0 || (_video.width == width && _video.height == height))) return;
            ReleaseVideo();
            _video = new RenderTexture(width, height, 24, RenderTextureFormat.Default)
            { name = "SP2 chart flight inset", filterMode = FilterMode.Bilinear };
            if (!_video.Create())
            {
                ReleaseVideo();
                _mapPrimary = false;
                return;
            }
            _videoCamera = camera;
            _previousTarget = camera.targetTexture;
            camera.targetTexture = _video;
        }

        private void ReleaseVideo()
        {
            if (_videoCamera != null && _videoCamera.targetTexture == _video) _videoCamera.targetTexture = _previousTarget;
            _videoCamera = null;
            _previousTarget = null;
            if (_video == null) return;
            _video.Release();
            Destroy(_video);
            _video = null;
        }

        private void OnGUI()
        {
            TacticalChart.ReleaseChatControl();
            if (_chart == null || _scene == null || _scene != FlightSceneScript.Instance || !InFlightView ||
                !Application.isFocused || Assets.Scripts.Game.Instance?.UserInterface?.ActiveDialog != null) return;
            Rect inset = Inset();
            var e = Event.current;
            bool layered = _layer.Active;
            bool overMenu = layered && !_input.Captures(InputArea, _layer);
            if (overMenu && (e.isMouse || e.type == EventType.ScrollWheel))
            {
                if (e.type == EventType.MouseDown) _chart.BlurChat();
                return;
            }
            bool paintLayer = layered && e.type == EventType.Repaint;
            var pointer = e.mousePosition;
            int depth = GUI.depth;
            if (paintLayer) _layer.BeginPaint();
            GUI.depth = -80;
            try
            {
                // Suppress hover hints on controls below a native menu.
                if (overMenu && paintLayer) e.mousePosition = new Vector2(-1, -1);
                _chart.FlightInset = _mapPrimary && _insetVisible ? inset : default;
                if (_mapPrimary) _chart.LayoutChat(InsetArea);
                bool overChat = _mapPrimary && _chart.ChatUnderPointer;
                _chart.InsetUnderPointer = _mapPrimary && _insetVisible && !overChat && inset.Contains(e.mousePosition);
                if (!_mapPrimary || !_chart.OverlayOpen || _grip != InsetHandle.None)
                    HandleFrame(e, _insetVisible && !overChat ? inset : default);
                var chartBounds = ChartBounds;
                if (!_insetVisible)
                {
                    if (_mapPrimary)
                    {
                        _chart.Draw(chartBounds, false);
                        DrawOverlay(chartBounds);
                    }
                    return;
                }
                inset = Inset();
                Rect content = ChartInset.Content(inset, UiScale);
                if (_mapPrimary)
                {
                    if (!_chart.OverlayOpen && !overChat && GUIUtility.hotControl == 0 && inset.Contains(e.mousePosition) && (e.isMouse || e.type == EventType.ScrollWheel)) e.Use();
                    _chart.Draw(chartBounds, false);
                    if (_video != null && e.type == EventType.Repaint)
                    {
                        GUI.DrawTexture(content, _video, ScaleMode.StretchToFill);
                        _chart.DrawInsetContacts(content, _videoCamera);
                    }
                }
                else _chart.Draw(content, true);
                if (e.type == EventType.Repaint) _chart.DrawInsetFrame(inset, _mapPrimary);
                if (_mapPrimary) DrawOverlay(chartBounds);
            }
            finally
            {
                if (overMenu && paintLayer) e.mousePosition = pointer;
                GUI.depth = depth;
                if (paintLayer) _layer.EndPaint();
            }
        }

        private void DrawOverlay(Rect bounds)
        {
            GUI.BeginGroup(bounds);
            try
            {
                _chart.DrawChatOverlay();
                _chart.DrawOverlay();
            }
            finally { GUI.EndGroup(); }
        }

        private void HandleFrame(Event e, Rect inset)
        {
            int id = GUIUtility.GetControlID("SP2 chart frame".GetHashCode(), FocusType.Passive);
            bool overVideo = _mapPrimary && ChartInset.Content(inset, UiScale).Contains(e.mousePosition);
            if (_grip != InsetHandle.None)
            {
                if (GUIUtility.hotControl != _control) { CancelGesture(); return; }
                if (e.type == EventType.MouseDrag && e.button == _dragButton)
                {
                    if (_grip == InsetHandle.Orbit) CurrentOrbit?.Drag(e.delta);
                    else if (_grip != InsetHandle.Switch)
                    {
                        var local = _start;
                        var area = InsetArea;
                        local.position -= area.position;
                        Layout.Drag(local, _grip, e.mousePosition - _press, area.size, UiScale);
                    }
                    e.Use();
                }
                else if (e.rawType == EventType.MouseUp && e.button == _dragButton)
                {
                    bool swap = _grip == InsetHandle.Switch && ChartInset.SwitchButton(inset, UiScale).Contains(e.mousePosition);
                    CancelGesture();
                    if (swap) SwapViews();
                    e.Use();
                }
                return;
            }
            if (GUIUtility.hotControl != 0) return;
            if (e.type == EventType.ScrollWheel && overVideo && CurrentOrbit?.Active == true)
            {
                CurrentOrbit.Zoom(e.delta.y);
                e.Use();
                return;
            }
            if (e.type != EventType.MouseDown) return;
            var hit = e.button == 0 ? ChartInset.Hit(inset, e.mousePosition, UiScale) : InsetHandle.None;
            if (hit == InsetHandle.None)
            {
                if (overVideo && e.button == 0 && e.clickCount == 2) { SwapViews(); e.Use(); return; }
                bool nativeRight = !_mapPrimary && !inset.Contains(e.mousePosition) && e.button == 1;
                if (CurrentOrbit?.Active != true || (!overVideo && !nativeRight) || e.button > 1) return;
                hit = InsetHandle.Orbit;
            }
            _press = e.mousePosition;
            _start = inset;
            _dragButton = e.button;
            _grip = hit;
            _control = GUIUtility.hotControl = id;
            e.Use();
        }

        private void CancelGesture()
        {
            if (_control != 0 && GUIUtility.hotControl == _control) GUIUtility.hotControl = 0;
            _grip = InsetHandle.None;
            _control = 0;
        }
        private void OnDisable() => CloseScene();

        private void CloseScene()
        {
            CloseChart();
            _scene = null;
            _mapPrimary = false;
        }

        // Keep the player's view choice and inset bounds when editing within the same scene.
        private void CloseChart()
        {
            _layer.Dispose();
            CancelGesture();
            _input.Dispose();
            CurrentOrbit?.End();
            CurrentOrbit = null;
            ReleaseVideo();
            _chart?.Dispose();
            _chart = null;
            _salvo = null;
            _terrain.Dispose();
        }
    }
}
