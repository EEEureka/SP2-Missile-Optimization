using System;
using System.Collections.Generic;
using Jundroo.Juicy.Widgets;
using UnityEngine;
using UnityEngine.UI;

namespace SP2MissileOptimization.Hud
{
    // Use the existing Image's mesh, tint and visibility. Expanding the mesh leaves
    // the native RectTransform, click bounds, labels and lock diamond untouched.
    internal sealed class MissileHudFrame : BaseMeshEffect
    {
        internal const float Aspect = 1.25f;
        private const int Height = 128;
        private const int Width = 160;
        private static readonly HashSet<MissileHudFrame> Frames = new HashSet<MissileHudFrame>();
        private static Texture2D _texture;
        private static Sprite _brackets;
        private Image _image;
        private Image _hiddenShadow;
        private Sprite _original;

        internal static void Bind(ImageWidget widget, bool useBrackets)
        {
            Image image = widget.Image;
            if (image == null) return;
            var frame = image.GetComponent<MissileHudFrame>();
            if (frame != null) frame.Release();
            // Respect an existing skin or animation that owns this override.
            if (!useBrackets || image.overrideSprite != image.sprite) return;
            if (_brackets == null) CreateSprite();
            if (frame == null) frame = image.gameObject.AddComponent<MissileHudFrame>();
            frame._image = image;
            frame._original = image.sprite;
            image.overrideSprite = _brackets;
            // Other listeners can claim the sprite during the assignment itself.
            if (image.overrideSprite != _brackets || image.sprite != frame._original)
            {
                frame.Release();
                return;
            }
            image.RegisterDirtyVerticesCallback(frame.CheckOwner);
            Frames.Add(frame);
            frame.HideStockShadow(widget);
        }

        private void HideStockShadow(ImageWidget box)
        {
            // FlightUI places an unnamed copy of IconTargetBox immediately before
            // "box". The clickable parent and the separate lock image stay intact.
            if (box.Id != "box" || box.Parent == null || _original == null) return;
            int index = box.Index;
            if (index <= 0) return;
            var sibling = box.Parent.Widgets[index - 1] as ImageWidget;
            if (sibling == null || !string.IsNullOrEmpty(sibling.Id)) return;
            Image shadow = sibling.Image;
            if (shadow == null || !shadow.enabled || shadow.sprite != _original ||
                shadow.overrideSprite != _original) return;
            _hiddenShadow = shadow;
            shadow.enabled = false;
        }

        private void CheckOwner()
        {
            if (_image != null && (_image.sprite != _original || _image.overrideSprite != _brackets))
                Release();
        }

        private void Release()
        {
            if (_hiddenShadow != null) _hiddenShadow.enabled = true;
            _hiddenShadow = null;
            if (_image != null)
            {
                _image.UnregisterDirtyVerticesCallback(CheckOwner);
                if (_image.overrideSprite == _brackets) _image.overrideSprite = null;
            }
            _image = null;
            _original = null;
        }

        protected override void OnDestroy()
        {
            Release();
            Frames.Remove(this);
            base.OnDestroy();
        }

        internal static void Shutdown()
        {
            foreach (var frame in Frames)
            {
                if (frame == null) continue;
                frame.Release();
                Destroy(frame);
            }
            Frames.Clear();
            if (_brackets != null) Destroy(_brackets);
            if (_texture != null) Destroy(_texture);
            _brackets = null;
            _texture = null;
        }

        public override void ModifyMesh(VertexHelper vertices)
        {
            if (!IsActive() || _image == null || _image.overrideSprite != _brackets) return;
            Rect rect = _image.GetPixelAdjustedRect();
            float side = Math.Min(rect.width, rect.height);
            var center = rect.center;
            UIVertex vertex = default;
            for (int i = 0; i < vertices.currentVertCount; ++i)
            {
                vertices.PopulateUIVertex(ref vertex, i);
                vertex.position.x = center.x + (vertex.uv0.x - 0.5f) * side * Aspect;
                vertex.position.y = center.y + (vertex.uv0.y - 0.5f) * side;
                vertices.SetUIVertex(vertex, i);
            }
        }

        // Coordinates are relative to the center in units of the native box side.
        // Fold both axes to get four identical 45-degree strokes with square ends.
        internal static byte Coverage(float x, float y)
        {
            x = Math.Abs(x);
            y = Math.Abs(y);
            const float normal = 0.70710678f;
            float stroke = Math.Abs(x + y - 0.55f) * normal - 0.035f;
            float end = (y - x + 0.05f) * normal;
            float alpha = 0.5f - Math.Max(stroke, end) * Height;
            return (byte)(255f * Math.Max(0f, Math.Min(1f, alpha)));
        }

        private static void CreateSprite()
        {
            var pixels = new Color32[Width * Height];
            for (int y = 0; y < Height; ++y)
            for (int x = 0; x < Width; ++x)
            {
                byte a = Coverage((x + 0.5f - Width / 2) / Height, (y + 0.5f - Height / 2) / Height);
                pixels[y * Width + x] = new Color32(255, 255, 255, a);
            }
            _texture = new Texture2D(Width, Height, TextureFormat.RGBA32, true)
            {
                name = "SP2 HUD brackets", wrapMode = TextureWrapMode.Clamp, filterMode = FilterMode.Trilinear,
                hideFlags = HideFlags.HideAndDontSave
            };
            _texture.SetPixels32(pixels);
            _texture.Apply(true, true);
            _brackets = Sprite.Create(_texture, new Rect(0, 0, Width, Height), new Vector2(0.5f, 0.5f),
                100f, 0, SpriteMeshType.FullRect);
            _brackets.hideFlags = HideFlags.HideAndDontSave;
        }
    }
}
