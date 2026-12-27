using Assets.Scripts;
using Assets.Scripts.Craft;
using Assets.Scripts.Flight.Cameras;
using Assets.Scripts.Flight.UI;
using Assets.Scripts.Input;
using HarmonyLib;
using Rewired;
using UnityEngine;
using UnityEngine.UI;

namespace SP2MissileOptimization.Map
{
    // The stock flight UI uses the EventSystem; a consumed IMGUI event cannot stop its raycasts.
    internal sealed class ChartInput
    {
        private GameObject _canvas;
        private RectTransform _hit;
        private Rect _area;
        private bool _ownsCursor;
        private CursorLockMode _lock;
        private bool _visible;
        private int _lastFrame = -1;
        private bool _held, _chartPress;
        private bool _captured;

        internal bool Captures(Rect area, ChartLayer layer)
        {
            if (_lastFrame == Time.frameCount) return _captured;
            _lastFrame = Time.frameCount;
            var mouse = UnityEngine.Input.mousePosition;
            bool inside = area.Contains(new Vector2(mouse.x, Screen.height - mouse.y)) &&
                (!layer.Active || layer.HitsMap(new Vector2(mouse.x, mouse.y)));
            bool held = UnityEngine.Input.GetMouseButton(0) || UnityEngine.Input.GetMouseButton(1) || UnityEngine.Input.GetMouseButton(2);
            if (!_held && held) _chartPress = inside;
            bool released = _held && !held;
            _held = held;
            _captured = (held || released) ? _chartPress : inside;
            return _captured;
        }

        internal void Update(Rect area, bool fullMap, ChartLayer layer)
        {
            if (_canvas == null)
            {
                _canvas = new GameObject("Chart pointer shield", typeof(RectTransform), typeof(Canvas), typeof(GraphicRaycaster));
                var canvas = _canvas.GetComponent<Canvas>();
                canvas.renderMode = RenderMode.ScreenSpaceOverlay;
                canvas.sortingOrder = short.MaxValue;
                var hit = new GameObject("Chart hit area", typeof(RectTransform), typeof(Image));
                _hit = hit.GetComponent<RectTransform>();
                _hit.SetParent(_canvas.transform, false);
                _hit.pivot = _hit.anchorMin = _hit.anchorMax = Vector2.up;
                hit.GetComponent<Image>().color = Color.clear;
                _area = default;
            }
            // The chart image itself shields the HUD when it shares the native menu's canvas.
            bool shield = !layer.Active;
            if (_canvas.activeSelf != shield) _canvas.SetActive(shield);
            if (shield && _area != area)
            {
                _hit.anchoredPosition = new Vector2(area.x, -area.y);
                _hit.sizeDelta = area.size;
                _area = area;
            }
            Captures(area, layer);
            if (fullMap && !_ownsCursor)
            {
                _lock = Cursor.lockState;
                _visible = Cursor.visible;
                _ownsCursor = true;
            }
            if (fullMap) { Cursor.lockState = CursorLockMode.None; Cursor.visible = true; }
            else RestoreCursor();
        }

        private void RestoreCursor()
        {
            if (!_ownsCursor) return;
            _ownsCursor = false;
            Cursor.lockState = _lock;
            Cursor.visible = _visible;
            CameraManagerScript.Instance?.Controller?.UpdateCursor();
        }

        internal void Suspend()
        {
            if (_canvas != null && _canvas.activeSelf) _canvas.SetActive(false);
            _captured = _held = false;
            _lastFrame = -1;
            RestoreCursor();
        }

        internal void Dispose()
        {
            Suspend();
            if (_canvas != null) Object.Destroy(_canvas);
            _canvas = null;
        }
    }

    [HarmonyPatch]
    internal static class ChartPointerHooks
    {
        // The game's focus check only sees uGUI and TMP fields. Give IMGUI chat the same shortcut guard.
        [HarmonyPostfix, HarmonyPatch(typeof(Assets.Scripts.UI.UserInterface), nameof(Assets.Scripts.UI.UserInterface.IsTextInputFocused), MethodType.Getter)]
        private static void ChatFocus(ref bool __result)
        {
            if (!__result && ChartWindow.ChatTyping) __result = true;
        }

        // First-person mouse look reads Escape even when AllowKeyboardInputs is false.
        [HarmonyPrefix, HarmonyPatch(typeof(FlightUIScript), "UpdateMouseLook")]
        private static bool BeforeMouseLook() => !ChartWindow.ChatTyping;

        [HarmonyPrefix, HarmonyPatch(typeof(CameraManagerScript), nameof(CameraManagerScript.HandleInput))]
        private static bool BeforePointer() => !ChartWindow.BlockGameMouse;

        [HarmonyPrefix, HarmonyPatch(typeof(CameraManagerScript), nameof(CameraManagerScript.HandleScroll))]
        private static bool BeforeScroll() => !ChartWindow.BlockGameMouse;

        [HarmonyPrefix, HarmonyPatch(typeof(FlightUIScript), "UpdateMouseAsJoystick")]
        private static bool BeforeJoystick(AircraftControls ____controls, MouseAsJoystickWidget ____mouseAsJoystickWidget)
        {
            if (!ChartWindow.BlockGameMouse) return true;
            if (____controls != null) ____controls.MouseAxis = Vector2.zero;
            ____mouseAsJoystickWidget?.SetVisibility(false);
            return false;
        }

        // This base implementation reads wheel/relative mouse input directly. Derived controllers
        // still update their camera pose, including the chart orbit and its native HUD projection.
        [HarmonyPrefix, HarmonyPatch(typeof(InteractiveCameraController), nameof(InteractiveCameraController.Update))]
        private static bool BeforeCameraInput() => !ChartWindow.BlockGameMouse;

        // The pod reads mouseScrollDelta directly, without using the interactive camera.
        [HarmonyPrefix, HarmonyPatch(typeof(TargetingPodCameraController), nameof(TargetingPodCameraController.Update))]
        private static bool BeforePodZoom() => !ChartWindow.BlockGameMouse;

        private static bool MouseOnly(int action)
        {
            if (!ChartWindow.BlockGameMouse) return false;
            var player = InputWrapper.Player;
            return player.IsCurrentInputSource(action, ControllerType.Mouse) &&
                !player.IsCurrentInputSource(action, ControllerType.Keyboard) &&
                !player.IsCurrentInputSource(action, ControllerType.Joystick) &&
                !player.IsCurrentInputSource(action, ControllerType.Custom);
        }

        [HarmonyPostfix, HarmonyPatch(typeof(InputWrapper), nameof(InputWrapper.GetButtonDown), new[] { typeof(int) })]
        private static void ButtonDown(int button, ref bool __result) { if (__result && MouseOnly(button)) __result = false; }

        [HarmonyPostfix, HarmonyPatch(typeof(InputWrapper), nameof(InputWrapper.GetButton), new[] { typeof(int) })]
        private static void ButtonHeld(int button, ref bool __result) { if (__result && MouseOnly(button)) __result = false; }

        [HarmonyPostfix, HarmonyPatch(typeof(InputWrapper), nameof(InputWrapper.GetButtonUp), new[] { typeof(int) })]
        private static void ButtonUp(int button, ref bool __result) { if (__result && MouseOnly(button)) __result = false; }

        [HarmonyPostfix, HarmonyPatch(typeof(InputWrapper), nameof(InputWrapper.GetAxis), new[] { typeof(int) })]
        private static void Axis(int axis, ref float __result) { if (__result != 0 && MouseOnly(axis)) __result = 0; }
    }
}
