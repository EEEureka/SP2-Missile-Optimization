using System;
using System.IO;
using Assets.Scripts.Flight.UI;
using Assets.Scripts.UI;
using HarmonyLib;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;

namespace SP2MissileSmoke
{
    [DefaultExecutionOrder(-200)]
    internal sealed class MachDiamondMenu : MonoBehaviour
    {
        private const int WindowId = 918272;
        private static readonly string[] LengthModes = { "自动倍率", "固定米数" };
        private Rect _window = new Rect(24f, 82f, 428f, 328f);
        private MachDiamondSettings _settings;
        private RectTransform _blocker;
        private GameObject _canvas;
        private CursorLockMode _previousLock;
        private bool _previousCursorVisible, _open, _captured, _dirty;
        private float _saveAt;

        internal static MachDiamondMenu Instance { get; private set; }

        internal void Initialize(MachDiamondSettings settings)
        {
            _settings = settings;
            _canvas = new GameObject("Mach diamond menu input");
            _canvas.transform.SetParent(transform, false);
            var canvas = _canvas.AddComponent<Canvas>();
            canvas.renderMode = RenderMode.ScreenSpaceOverlay;
            canvas.sortingOrder = short.MaxValue;
            _canvas.AddComponent<GraphicRaycaster>();
            var blocker = new GameObject("Menu pointer blocker", typeof(RectTransform), typeof(Image));
            blocker.transform.SetParent(_canvas.transform, false);
            blocker.GetComponent<Image>().color = Color.clear;
            _blocker = (RectTransform)blocker.transform;
            _blocker.anchorMin = _blocker.anchorMax = _blocker.pivot = new Vector2(0f, 1f);
            _canvas.SetActive(false);
            Instance = this;
        }

        private void Update()
        {
            if (_settings == null) return;
            if (_settings.Shortcut.Value.IsDown())
            {
                if (_open) Close();
                else Open();
            }
            if (!_open) return;

            Cursor.lockState = CursorLockMode.None;
            Cursor.visible = true;
            if (Input.GetMouseButtonDown(0) || Input.GetMouseButtonDown(1) || Input.GetMouseButtonDown(2))
                _captured = Blocks(Input.mousePosition);
            if (!Input.GetMouseButton(0) && !Input.GetMouseButton(1) && !Input.GetMouseButton(2))
                _captured = false;
            RefreshBounds();
            if (_dirty && Time.unscaledTime >= _saveAt) Save();
        }

        private void Open()
        {
            _previousLock = Cursor.lockState;
            _previousCursorVisible = Cursor.visible;
            _open = true;
            RefreshBounds();
            _canvas.SetActive(true);
        }

        internal void Close()
        {
            if (!_open) return;
            _open = _captured = false;
            if (_canvas != null) _canvas.SetActive(false);
            Cursor.lockState = _previousLock;
            Cursor.visible = _previousCursorVisible;
            if (_dirty) Save();
        }

        private void RefreshBounds()
        {
            _window.x = Mathf.Clamp(_window.x, 0f, Mathf.Max(0f, Screen.width - _window.width));
            _window.y = Mathf.Clamp(_window.y, 0f, Mathf.Max(0f, Screen.height - _window.height));
            _blocker.anchoredPosition = new Vector2(_window.x, -_window.y);
            _blocker.sizeDelta = _window.size;
        }

        internal bool Blocks(Vector2 screenPoint) =>
            _open && (_captured || _window.Contains(new Vector2(screenPoint.x, Screen.height - screenPoint.y)));

        private void OnGUI()
        {
            if (!_open) return;
            _window = GUI.Window(WindowId, _window, DrawWindow, "导弹优化补丁 · 马赫环");
            RefreshBounds();
            Event current = Event.current;
            if ((current.isMouse || current.type == EventType.ScrollWheel) && (_captured || _window.Contains(current.mousePosition)))
                current.Use();
        }

        private void DrawWindow(int id)
        {
            if (GUI.Button(new Rect(_window.width - 54f, 3f, 49f, 20f), "关闭"))
            {
                Close();
                return;
            }
            bool changed = Slider(34f, "粗细倍率", ref _settings.Width, 0.25f, 3f, 0.01f, "×");
            GUI.Label(new Rect(15f, 64f, 88f, 24f), "尾焰长度");
            bool fixedLength = GUI.Toolbar(new Rect(108f, 65f, 180f, 22f), _settings.UseFixedLength ? 1 : 0, LengthModes) == 1;
            if (fixedLength != _settings.UseFixedLength)
            {
                _settings.UseFixedLength = fixedLength;
                changed = true;
            }
            if (fixedLength)
            {
                changed |= Slider(94f, "固定长度", ref _settings.FixedLength, MachDiamondProfile.MinLength,
                    MachDiamondProfile.MaxLength, 0.05f, " 米", fineControl: true, logarithmic: true);
            }
            else
            {
                changed |= Slider(94f, "长度倍率", ref _settings.Length, MachDiamondProfile.MinLengthMultiplier,
                    MachDiamondProfile.MaxLengthMultiplier, 0.01f, "×", fineControl: true, logarithmic: true);
            }
            float cells = _settings.Cells;
            if (Slider(125f, "马赫环数", ref cells, 0f, MachDiamondProfile.MaxCells, 1f, "",
                cells == 0f ? "自动" : null, fineControl: true))
            {
                _settings.Cells = (int)cells;
                changed = true;
            }
            changed |= Slider(167f, "色相偏移", ref _settings.Hue, 0f, 360f, 1f, "°");
            changed |= Slider(198f, "饱和度", ref _settings.Saturation, 0f, 1f, 0.01f, "×");
            changed |= Slider(229f, "亮度倍率", ref _settings.Brightness, 0.25f, 2.5f, 0.01f, "×");

            Color previous = GUI.color;
            GUI.color = MachDiamondFlame.Tint(new Color(1f, 0.25f, 0.048f), _settings.Hue, _settings.Saturation);
            GUI.DrawTexture(new Rect(15f, 275f, 34f, 20f), Texture2D.whiteTexture);
            GUI.color = previous;
            if (GUI.Button(new Rect(60f, 272f, 55f, 25f), "蓝")) { _settings.Hue = 195f; _settings.Saturation = 1f; changed = true; }
            if (GUI.Button(new Rect(120f, 272f, 55f, 25f), "紫")) { _settings.Hue = 262f; _settings.Saturation = 1f; changed = true; }
            if (GUI.Button(new Rect(180f, 272f, 55f, 25f), "白")) { _settings.Hue = 0f; _settings.Saturation = 0f; changed = true; }
            if (GUI.Button(new Rect(255f, 272f, 99f, 25f), "恢复默认")) { _settings.Reset(); changed = true; }
            if (changed)
            {
                _dirty = true;
                _saveAt = Time.unscaledTime + 0.30f;
                MachDiamondFlame.UpdateStyle();
            }
            GUI.DragWindow(new Rect(0f, 0f, _window.width - 57f, 24f));
        }

        private static bool Slider(float y, string label, ref float value, float min, float max, float step,
            string unit, string display = null, bool fineControl = false, bool logarithmic = false)
        {
            GUI.Label(new Rect(15f, y, 88f, 24f), label);
            GUI.Label(new Rect(300f, y, 67f, 24f), display ?? $"{value:0.##}{unit}");
            float position = logarithmic ? Mathf.Log(value) : value;
            float raw = GUI.HorizontalSlider(new Rect(108f, y + 6f, 181f, 18f), position,
                logarithmic ? Mathf.Log(min) : min, logarithmic ? Mathf.Log(max) : max);
            raw = raw == position ? value : logarithmic ? Mathf.Exp(raw) : raw;
            if (fineControl)
            {
                if (GUI.Button(new Rect(365f, y, 20f, 22f), "−")) raw = value - step;
                if (GUI.Button(new Rect(389f, y, 20f, 22f), "+")) raw = value + step;
            }
            if (raw == value) return false;
            float next = Mathf.Clamp(Mathf.Round(raw / step) * step, min, max);
            if (next == value) return false;
            value = next;
            return true;
        }

        private void Save()
        {
            _dirty = false;
            try { _settings.Save(); }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
            {
                Debug.LogWarning($"导弹优化补丁无法保存马赫环设置。{ex.Message}");
            }
        }

        private void OnApplicationFocus(bool focused)
        {
            if (!focused) _captured = false;
        }

        private void OnDestroy()
        {
            Close();
            if (Instance == this) Instance = null;
            if (_canvas != null) Destroy(_canvas);
        }
    }

    [HarmonyPatch]
    internal static class MachDiamondMenuInputPatch
    {
        [HarmonyPrefix]
        [HarmonyPatch(typeof(ScreenInputScript), "OnPointerDown")]
        private static bool AllowPointerDown(PointerEventData eventData) => AllowPointer(eventData);

        [HarmonyPrefix]
        [HarmonyPatch(typeof(ScreenInputScript), "OnDrag")]
        private static bool AllowDrag(PointerEventData eventData) => AllowPointer(eventData);

        [HarmonyPrefix]
        [HarmonyPatch(typeof(ScreenInputScript), "OnScroll")]
        private static bool AllowScroll(PointerEventData eventData) => AllowPointer(eventData);

        [HarmonyPrefix]
        [HarmonyPatch(typeof(FlightUIScript), "UpdateMouseAsJoystick")]
        private static bool AllowMouseJoystick() => MachDiamondMenu.Instance?.Blocks(Input.mousePosition) != true;

        private static bool AllowPointer(PointerEventData eventData) =>
            eventData == null || MachDiamondMenu.Instance?.Blocks(eventData.position) != true;
    }
}
