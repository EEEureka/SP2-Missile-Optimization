using System;
using System.Collections.Generic;
using System.Reflection;
using System.Reflection.Emit;
using Assets.Scripts.Flight;
using Assets.Scripts.Flight.Combat;
using Assets.Scripts.Flight.Combat.Events;
using UnityEngine;

// The game's Mono build of Harmony cannot initialize its native runtime in the desktop .NET test host.
// Resolve the production field and method names against the scene doubles with typed delegates.
namespace HarmonyLib
{
    internal static class AccessTools
    {
        internal delegate ref F FieldRef<T, F>(T owner);
        internal static MethodInfo Method(Type type, string name) => type.GetMethod(name, BindingFlags.Instance | BindingFlags.NonPublic);
        internal static T MethodDelegate<T>(MethodInfo method) where T : Delegate => (T)method.CreateDelegate(typeof(T));
        internal static FieldRef<T, F> FieldRefAccess<T, F>(string name)
        {
            var field = typeof(T).GetField(name, BindingFlags.Instance | BindingFlags.NonPublic);
            var accessor = new DynamicMethod(name, typeof(F).MakeByRefType(), new[] { typeof(T) }, typeof(T), true);
            var il = accessor.GetILGenerator();
            il.Emit(OpCodes.Ldarg_0);
            il.Emit(OpCodes.Ldflda, field);
            il.Emit(OpCodes.Ret);
            return (FieldRef<T, F>)accessor.CreateDelegate(typeof(FieldRef<T, F>));
        }
    }
}

// Scene and GPU boundaries for the map-host tests. Vectors, rectangles and scalar math come from Unity.
namespace UnityEngine
{
    internal class Object
    {
        internal int DestroyCount;
        internal static void Destroy(Object value) { if (value != null) value.DestroyCount++; }
    }
    internal class MonoBehaviour : Object { }
    internal struct Quaternion
    {
        internal Vector3 eulerAngles;
        internal static Quaternion Euler(float x, float y, float z) => new Quaternion { eulerAngles = new Vector3(x, y, z) };
        // The fixture moves and rotates the reference ship about its vertical axis.
        internal static Quaternion Inverse(Quaternion q) => new Quaternion { eulerAngles = -q.eulerAngles };
        public static Quaternion operator *(Quaternion a, Quaternion b) => new Quaternion { eulerAngles = a.eulerAngles + b.eulerAngles };
        public static Vector3 operator *(Quaternion rotation, Vector3 vector)
        {
            const float rad = (float)Math.PI / 180f;
            var angles = rotation.eulerAngles;
            var q = System.Numerics.Quaternion.CreateFromYawPitchRoll(angles.y * rad, angles.x * rad, angles.z * rad);
            var v = System.Numerics.Vector3.Transform(new System.Numerics.Vector3(vector.x, vector.y, vector.z), q);
            return new Vector3(v.X, v.Y, v.Z);
        }
    }
    internal class Transform
    {
        internal Vector3 position;
        internal Quaternion rotation;
        internal Vector3 TransformPoint(Vector3 p) => position + rotation * p;
        internal Vector3 InverseTransformPoint(Vector3 p) => Quaternion.Euler(0,-rotation.eulerAngles.y,0) * (p - position);
        internal void SetPositionAndRotation(Vector3 p, Quaternion r) { position = p; rotation = r; }
    }
    internal class Camera : Object
    {
        internal readonly Transform transform = new Transform();
        internal RenderTexture targetTexture;
    }
    internal class Texture : Object
    {
        internal string name;
        internal FilterMode filterMode;
        internal int width, height;
    }
    internal class RenderTexture : Texture
    {
        internal static bool CreationSucceeds = true;
        internal static RenderTexture LastNew;
        internal int ReleaseCount;
        internal RenderTexture(int w, int h, int depth, RenderTextureFormat format) { width = w; height = h; LastNew = this; }
        internal bool Create() => CreationSucceeds;
        internal void Release() { ReleaseCount++; }
    }
    internal class Texture2D : Texture
    {
        internal TextureWrapMode wrapMode;
        internal Color32[] Pixels;
        internal Texture2D(int w, int h, TextureFormat format, bool mipmap) { width = w; height = h; }
        internal void SetPixels32(Color32[] pixels) { Pixels = pixels; }
        internal void Apply(bool mipmap, bool discard) { }
    }
    internal class TerrainData : Object
    {
        internal Vector3 size;
        internal float GetInterpolatedHeight(float x, float z) => 100f * z;
    }
    internal class Terrain : Object
    {
        internal TerrainData terrainData;
        internal readonly Transform transform = new Transform();
    }
    internal enum EventType { Repaint, Layout, MouseDown, MouseDrag, MouseUp, ScrollWheel, Used }
    internal sealed class Event
    {
        internal static readonly Event current = new Event();
        internal EventType type, rawType;
        internal bool isMouse;
        internal int button, clickCount;
        internal Vector2 mousePosition, delta;
        internal void Use() { type = EventType.Used; }
    }
    internal enum ScaleMode { StretchToFill }
    internal enum FocusType { Passive }
    internal static class GUI
    {
        internal static int depth;
        internal static void BeginGroup(Rect bounds) { }
        internal static void EndGroup() { }
        internal static Texture LastDraw;
        internal static void DrawTexture(Rect bounds, Texture texture, ScaleMode mode = default) { LastDraw = texture; }
        internal static void Box(Rect bounds, string label) { }
    }
    internal static class GUIUtility
    {
        internal static int hotControl;
        internal static int GetControlID(int hint, FocusType focus) => hint;
    }
    internal static class Screen { internal static int width = 1280, height = 720; }
    internal class GameObject : Object
    {
        internal readonly Transform transform = new Transform();
        internal bool activeSelf = true;
        private readonly Dictionary<Type, object> _components = new Dictionary<Type, object>();
        internal GameObject(string name, params Type[] types)
        {
            foreach (var type in types) _components.Add(type, Activator.CreateInstance(type, true));
        }
        internal T GetComponent<T>() => (T)_components[typeof(T)];
        internal void SetActive(bool on) { activeSelf = on; }
    }
    internal class RectTransform : Transform
    {
        internal Vector2 pivot, anchorMin, anchorMax, anchoredPosition, sizeDelta;
        internal void SetParent(Transform parent, bool worldPositionStays) { }
    }
    internal enum RenderMode { ScreenSpaceOverlay }
    internal class Canvas { internal RenderMode renderMode; internal int sortingOrder; }
    internal static class Application { internal static bool isFocused = true; }
    internal static class Cursor { internal static CursorLockMode lockState; internal static bool visible; }
    internal static class Time { internal static int frameCount; }
    internal static class Input
    {
        internal static Vector3 mousePosition;
        internal static int Held, Released;
        internal static bool GetMouseButton(int b) => (Held & (1 << b)) != 0;
        internal static bool GetMouseButtonUp(int b) => (Released & (1 << b)) != 0;
    }
}
namespace UnityEngine.UI { internal class GraphicRaycaster { } internal class Image { internal Color color; } }
namespace Assets.Scripts.UI { internal class UserInterface { public bool IsTextInputFocused { get; set; } } }
namespace Rewired { internal enum ControllerType { Mouse, Keyboard, Joystick, Custom } }
namespace Assets.Scripts.Input
{
    internal static class InputWrapper
    {
        internal static readonly SourcePlayer Player = new SourcePlayer();
        internal class SourcePlayer
        {
            internal readonly HashSet<Rewired.ControllerType> Sources = new HashSet<Rewired.ControllerType>();
            internal bool IsCurrentInputSource(int action, Rewired.ControllerType type) => Sources.Contains(type);
        }
        internal static bool GetButtonDown(int id) => false;
        internal static bool GetButtonUp(int id) => false;
        internal static bool GetButton(int id) => false;
        internal static float GetAxis(int id) => 0;
    }
}
namespace Assets.Scripts.Craft { internal class AircraftControls { internal Vector2 MouseAxis; } }
namespace Assets.Scripts.Flight.UI
{
    internal class FlightUIScript { }
    internal class MouseAsJoystickWidget { internal bool Visible; internal void SetVisibility(bool visible) { Visible = visible; } }
}
namespace BepInEx.Configuration
{
    internal class ConfigEntry<T> { internal T Value; }
    internal class ConfigFile
    {
        internal ConfigEntry<T> Bind<T>(string section, string key, T initial, string help) => new ConfigEntry<T> { Value = initial };
    }
    internal struct KeyboardShortcut
    {
        internal static bool Down;
        internal KeyboardShortcut(KeyCode main, params KeyCode[] modifiers) { }
        internal bool IsDown() => Down;
    }
}
namespace Assets.Scripts
{
    internal static class Utility
    {
        internal static Vector3 Offset;
        internal static Vector3 ConvertFloatingOriginToAbsolutePosition(Vector3 local) => local + Offset;
        internal static Vector3 ConvertAbsoluteToFloatingOriginPosition(Vector3 world) => world - Offset;
    }
    internal sealed class GameWorld { internal static GameWorld Instance = new GameWorld(); internal float? SeaLevel; }
    internal sealed class Game
    {
        internal static Game Instance = new Game();
        internal readonly Interface UserInterface = new Interface();
        internal readonly Scenes SceneManager = new Scenes();
        internal sealed class Scenes
        {
            internal bool InFlightScene = true;
            internal bool InDesigner, SceneTransitionInProgress;
        }
        internal sealed class Interface { internal object ActiveDialog; internal bool AllowKeyboardInputs = true; }
    }
}
namespace Assets.Scripts.Environment.Wind
{
    internal sealed class Values<T>
    {
        internal T[] Items;
        internal bool IsCreated => Items != null;
        internal int Length => Items.Length;
        internal T this[int index] => Items[index];
    }
    internal struct Mip { internal int Width, Height, Offset; }
    internal sealed class WindHeightmapSource
    {
        internal static WindHeightmapSource Instance;
        internal readonly Values<float> HeightmapData = new Values<float>();
        internal readonly Values<Mip> MipLevels = new Values<Mip>();
        internal Vector2 WorldOrigin, WorldSize;
    }
}
namespace Assets.Scripts.Flight.Proximity
{
    internal sealed class ProximityLoader
    {
        internal static ProximityLoader Instance;
        internal Terrain[] Terrains;
    }
}
namespace Assets.Scripts.Flight.Cameras
{
    internal class CameraController
    {
        public bool IsActive = true;
        public string Name;
        public CameraManagerScript CameraManager;
        public Transform CameraTransform => CameraManager.CameraTransform;
        public virtual void OnSelected() { }
        public virtual void OnDeselected() { }
        public virtual void Update(int frameCount) { }
        public virtual void UpdateCursor() { }
    }
    internal class InteractiveCameraController : CameraController { }
    internal class TargetingPodCameraController : CameraController { }
    internal class OrbitCameraController : InteractiveCameraController
    {
        private readonly Func<Transform> _focus;
        private Vector2 _angles;
        protected float _targetDistance = 20;
        public OrbitCameraController(CameraManagerScript manager, bool center, Func<Transform> target, Func<object> body)
        { CameraManager = manager; _focus = target; }
        public void Rotate(Vector2 angles, bool additive) { _angles = additive ? _angles + angles : angles; }
        public void Zoom(float delta) { _targetDistance *= 1 - delta * .1f; }
        public override void Update(int frameCount)
        {
            CameraManager.SharedCameraDistance = _targetDistance;
            CameraManager.SharedCameraRotation = Quaternion.Euler(_angles.x, _angles.y, 0);
            CameraManager.CameraFocalPosition.position = _focus().position;
            CameraTransform.SetPositionAndRotation(_focus().position - CameraManager.SharedCameraRotation * Vector3.forward * _targetDistance, CameraManager.SharedCameraRotation);
        }
    }
    internal sealed class CameraManagerScript
    {
        internal static CameraManagerScript Instance = new CameraManagerScript();
        internal Camera MainCamera = new Camera();
        internal readonly Transform CameraTransform = new Transform();
        internal Transform CameraFocalPosition = new Transform();
        internal float SharedCameraDistance = 20f;
        internal Quaternion SharedCameraRotation;
        internal readonly CameraController Default = new CameraController();
        internal CameraController Controller;
        internal CameraManagerScript() { Controller = Default; Default.CameraManager = this; }
        internal void SwitchToCamera(CameraController next)
        {
            Controller?.OnDeselected();
            Controller = next;
            Controller.OnSelected();
        }
        internal void SwitchToDefaultCamera() => SwitchToCamera(Default);
        internal void HandleInput() { }
        internal void HandleScroll() { }
    }
}
namespace Assets.Scripts.Flight
{
    internal static class PauseManager { internal static bool Paused; }
    internal sealed class FlightSceneScript
    {
        internal static FlightSceneScript Instance;
        internal readonly object TargetRegistry = new object();
        internal Player LocalPlayer = new Player();
        internal sealed class Player { internal Craft Aircraft = new Craft(); }
        internal sealed class Craft { internal TargetingSystem TargetingSystem = new TargetingSystem(); internal Transform transform = new Transform(); }
    }
}
namespace Assets.Scripts.Multiplayer { internal sealed class PlayerTarget : Target { } }
namespace Assets.Scripts.Flight.Combat.Events { internal sealed class MissileFiredEventArgs : EventArgs { } }
namespace Assets.Scripts.Flight.Combat
{
    internal class Target { internal bool IsDead, Visible = true; internal Vector3 Position; }
    internal sealed class TrackedTarget { internal bool IsTracking = true; internal Target Target; }
    internal class WeaponSystem { protected float _time; internal void Tick(float t) { _time = t; } }
    internal sealed class MissileWeaponSystem : WeaponSystem
    {
        private float _fireTime;
        internal int Ammo;
        internal bool Ready = true, EmitReceipt = true;
        internal void NextReady(float at) { _fireTime = at; }
        internal bool CanFire(TrackedTarget track) => track != null && Ready;
    }
    internal sealed class TargetingSystem
    {
        internal bool Active = true;
        internal Target CurrentTarget;
        internal readonly List<TrackedTarget> Targets = new List<TrackedTarget>();
        internal TrackedTarget CurrentTrackedTarget => Targets.Find(track => track.Target == CurrentTarget);
        internal MissileWeaponSystem SelectedWeaponSystem;
        internal bool CanFire => SelectedWeaponSystem.CanFire(CurrentTrackedTarget);
        internal int Calls;
        internal event EventHandler<MissileFiredEventArgs> MissileFired;
        private void FireWeapon()
        {
            Calls++;
            if (SelectedWeaponSystem.EmitReceipt && CanFire && SelectedWeaponSystem.Ammo > 0)
            {
                SelectedWeaponSystem.Ammo--;
                MissileFired?.Invoke(this, new MissileFiredEventArgs());
            }
        }
    }
}
namespace SP2MissileOptimization.Map
{
    internal static class ChartInsetBinding { internal static bool Pressed; }
    // The Unity canvas reports hits in bottom-left screen coordinates.
    internal sealed class ChartLayer
    {
        internal Rect Panel, Popup;
        internal bool Active { get; private set; }
        internal int Paints, Finishes;
        internal void Sync(RectTransform anchor) => Active = anchor != null;
        internal bool HitsMap(Vector2 point) => !Active || (!Panel.Contains(point) && !Popup.Contains(point));
        internal void BeginPaint() { if (Active) Paints++; }
        internal void EndPaint() { if (Active) Finishes++; }
        internal void Dispose() => Active = false;
    }
    internal sealed class TacticalChart : IDisposable
    {
        internal float UiScale { get; set; } = 1f;
        internal static int Maps, Frames;
        internal event Action<Target, MissileWeaponSystem, int> ManualSalvo;
        internal event Action<Target> ObserveTarget, TargetRemoved;
        internal event Action<Rect, Vector3, float> DrawCoastline;
        internal event Action SwapViews;
        internal TacticalChart(FlightSceneScript scene, BepInEx.Configuration.ConfigFile config)
        {
            if (config == null) throw new ArgumentNullException(nameof(config));
        }
        internal void Refresh() { }
        internal void CancelPan() { }
        internal bool InsetUnderPointer, OverlayOpen, ChatTyping, ChatUnderPointer;
        internal void CloseChat() => ChatTyping = ChatUnderPointer = false;
        internal void BlurChat() => ChatTyping = false;
        internal static void ReleaseChatControl() { }
        internal void LayoutChat(Rect area) { }
        internal void DrawChatOverlay() { }
        internal Rect FlightInset, LastMap;
        internal RectTransform FlightMenuAnchor;
        internal Rect MapArea(Vector2 screen) => new Rect(0, 28, screen.x, screen.y - 74);
        internal void DrawOverlay() { }
        internal void Draw(Rect area, bool compact) { Maps++; LastMap = area; }
        internal void DrawInsetContacts(Rect area, Camera camera) { }
        internal void DrawInsetFrame(Rect area, bool flight) { Frames++; }
        public void Dispose() { }
    }
}
