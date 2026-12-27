using System.Collections.Generic;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;

namespace SP2MissileOptimization.Map
{
    // IMGUI normally paints over the whole flight UI. While a flyout is visible, composite
    // the full chart (including the flight inset) between the HUD and the first flyout instead.
    internal sealed class ChartLayer
    {
        private RawImage _image;
        private RenderTexture _surface, _previous;
        private bool _firstPaint;
        private EventSystem _events;
        private PointerEventData _pointer;
        private readonly List<RaycastResult> _hits = new List<RaycastResult>();

        internal bool Active => _surface != null && _image != null && _image.isActiveAndEnabled;

        internal void Sync(RectTransform menu)
        {
            var parent = menu != null ? menu.parent as RectTransform : null;
            if (parent == null || !parent.gameObject.activeInHierarchy || Screen.width < 1 || Screen.height < 1)
            {
                Hide();
                return;
            }
            if (_image == null)
            {
                // The flight UI can be rebuilt while the same chart is still alive.
                Hide();
                var host = new GameObject("SP2 tactical chart", typeof(RectTransform), typeof(RawImage));
                _image = host.GetComponent<RawImage>();
                _image.raycastTarget = true;
                _image.rectTransform.anchorMin = Vector2.zero;
                _image.rectTransform.anchorMax = Vector2.one;
            }
            var rect = _image.rectTransform;
            if (rect.parent != parent)
            {
                rect.gameObject.layer = parent.gameObject.layer;
                rect.SetParent(parent, false);
            }
            int index = rect.GetSiblingIndex(), anchor = menu.GetSiblingIndex();
            if (index + 1 != anchor) rect.SetSiblingIndex(index < anchor ? anchor - 1 : anchor);
            if (_surface == null || _surface.width != Screen.width || _surface.height != Screen.height || !_surface.IsCreated())
            {
                Hide();
                _surface = RenderTexture.GetTemporary(Screen.width, Screen.height, 0, RenderTextureFormat.Default);
                _surface.filterMode = FilterMode.Bilinear;
                _image.texture = _surface;
                _firstPaint = true;
            }
            if (!_image.gameObject.activeSelf) _image.gameObject.SetActive(true);

            // A safe-area or scaled parent need not cover all screen pixels.
            var canvas = _image.canvas;
            Camera camera = canvas != null && canvas.renderMode != RenderMode.ScreenSpaceOverlay ? canvas.worldCamera : null;
            var size = new Vector2(Screen.width, Screen.height);
            if (RectTransformUtility.ScreenPointToLocalPointInRectangle(parent, Vector2.zero, camera, out var min) &&
                RectTransformUtility.ScreenPointToLocalPointInRectangle(parent, size, camera, out var max))
            {
                var bounds = parent.rect;
                if (rect.offsetMin != min - bounds.min) rect.offsetMin = min - bounds.min;
                if (rect.offsetMax != max - bounds.max) rect.offsetMax = max - bounds.max;
            }
        }

        internal bool HitsMap(Vector2 screenPoint)
        {
            var events = EventSystem.current;
            if (events == null) return false;
            if (_events != events)
            {
                _events = events;
                _pointer = new PointerEventData(events);
            }
            _pointer.position = screenPoint;
            events.RaycastAll(_pointer, _hits);
            // A dropdown or a separate filter panel can extend well beyond its owner.
            foreach (var hit in _hits)
                if (hit.module is GraphicRaycaster) return hit.gameObject == _image.gameObject;
            return false;
        }

        internal void BeginPaint()
        {
            _previous = RenderTexture.active;
            RenderTexture.active = _surface;
            GL.PushMatrix();
            GL.LoadPixelMatrix(0, Screen.width, Screen.height, 0);
            GL.Clear(false, true, Color.black);
        }

        internal void EndPaint()
        {
            GL.PopMatrix();
            RenderTexture.active = _previous;
            _previous = null;
            // The canvas has already rendered when OnGUI runs. Cover the first frame
            // while the newly allocated surface is being populated for the next pass.
            if (!_firstPaint) return;
            _firstPaint = false;
            GUI.DrawTexture(new Rect(0, 0, Screen.width, Screen.height), _surface);
        }

        private void Hide()
        {
            if (_image != null && _image.gameObject.activeSelf)
            {
                _image.gameObject.SetActive(false);
                _image.texture = null;
            }
            if (_surface != null) RenderTexture.ReleaseTemporary(_surface);
            _surface = null;
            _hits.Clear();
        }

        internal void Dispose()
        {
            Hide();
            if (_image != null) Object.Destroy(_image.gameObject);
            _image = null;
            _events = null;
            _pointer = null;
        }
    }
}
