// Run the HUD callbacks without a Unity player. The target classes, Harmony
// instructions, vector math and UI vertex layout are from the installed game.
using System;
using System.Collections.Generic;
using Assets.Scripts.Flight.Combat;
using UnityEngine.UI;

namespace Assets.Scripts.Flight.UI.Targeting
{
    internal sealed class TargetBoxScriptJuicy
    {
        internal sealed class Entry { internal Target Target; }
        internal readonly Entry TrackedTarget = new Entry();
        internal void Initialize() { }
        internal void Destroy() { }
    }
}

namespace Jundroo.Juicy.Widgets
{
    internal class Widget
    {
        private readonly List<Widget> _widgets = new List<Widget>();
        internal readonly string Id;
        internal readonly Widget Parent;
        internal IReadOnlyList<Widget> Widgets => _widgets;
        internal int Index => Parent._widgets.IndexOf(this);

        internal Widget(Widget parent = null, string id = null)
        {
            Parent = parent;
            Id = id;
            parent?._widgets.Add(this);
        }
    }

    internal sealed class ImageWidget : Widget
    {
        internal readonly Image Image = new Image();
        internal ImageWidget(Widget parent = null, string id = null) : base(parent, id) { }
    }
}

namespace UnityEngine
{
    internal sealed class Texture2D
    {
        internal string name;
        internal TextureWrapMode wrapMode;
        internal FilterMode filterMode;
        internal HideFlags hideFlags;
        internal Color32[] Pixels;
        internal Texture2D(int w, int h, TextureFormat format, bool mipmaps) { }
        internal void SetPixels32(Color32[] pixels) => Pixels = pixels;
        internal void Apply(bool mipmaps, bool release) { }
    }

    internal sealed class Sprite
    {
        internal Texture2D Texture;
        internal HideFlags hideFlags;
        internal static Sprite Create(Texture2D texture, Rect rect, Vector2 pivot, float ppu,
            uint extrude, SpriteMeshType mesh) => new Sprite { Texture = texture };
    }
}

namespace UnityEngine.UI
{
    internal abstract class BaseMeshEffect
    {
        protected bool IsActive() => true;
        public abstract void ModifyMesh(VertexHelper vertices);
        protected static void Destroy(object item) { }
        protected virtual void OnDestroy() { }
        internal void DestroyForTest() => OnDestroy();
    }

    internal sealed class VertexHelper
    {
        internal UIVertex[] Vertices;
        internal int currentVertCount => Vertices.Length;
        internal void PopulateUIVertex(ref UIVertex vertex, int i) => vertex = Vertices[i];
        internal void SetUIVertex(UIVertex vertex, int i) => Vertices[i] = vertex;
    }

    internal sealed class Image
    {
        internal bool enabled = true;
        private Action _dirty;
        private Sprite _native = new Sprite();
        private Sprite _override;
        private BaseMeshEffect _component;
        internal Image gameObject => this;
        internal T AddComponent<T>() where T : BaseMeshEffect, new()
        {
            if (_component != null) throw new InvalidOperationException("Duplicated HUD effect");
            var item = new T();
            _component = item;
            return item;
        }
        internal T GetComponent<T>() where T : BaseMeshEffect => _component as T;
        internal Rect GetPixelAdjustedRect() => new Rect(-27, -27, 54, 54);
        internal void RegisterDirtyVerticesCallback(Action action) => _dirty += action;
        internal void UnregisterDirtyVerticesCallback(Action action) => _dirty -= action;
        internal Sprite sprite
        {
            get => _native;
            set { _native = value; _dirty?.Invoke(); }
        }
        internal Sprite overrideSprite
        {
            get => _override ?? _native;
            set { _override = value; _dirty?.Invoke(); }
        }
    }
}
