using System;
using System.Collections.Generic;

namespace UnityEngine
{
    public class Object
    {
        private bool _destroyed;
        public static void Destroy(Object item) { item._destroyed = true; }
        public static bool operator ==(Object left, Object right)
        {
            bool emptyLeft = ReferenceEquals(left, null) || left._destroyed;
            bool emptyRight = ReferenceEquals(right, null) || right._destroyed;
            return emptyLeft || emptyRight ? emptyLeft == emptyRight : ReferenceEquals(left, right);
        }
        public static bool operator !=(Object left, Object right) => !(left == right);
        public override bool Equals(object item) => ReferenceEquals(this, item);
        public override int GetHashCode() => base.GetHashCode();
    }
    public class MonoBehaviour : Object
    {
        public GameObject gameObject = new GameObject();
        public T GetComponent<T>() where T : class =>
            this == null ? throw new InvalidOperationException("Menu already destroyed") : gameObject.Component as T;
    }

    public class GameObject
    {
        public object Component;
        public T AddComponent<T>() where T : new()
        {
            var result = new T();
            Component = result;
            return result;
        }
    }
}

namespace Jundroo.Juicy.Widgets
{
    public class Widget
    {
        public Widget Root, Flyout, Button;
        public int Opens;
        private readonly HashSet<string> _classes = new HashSet<string>();
        public Widget FindParentWidget(string id) => id == "main-ui" ? Root : Flyout;
        public Widget FindWidget(string id) => id == "news-button" ? Button : null;
        public bool AddClass(string name) => _classes.Add(name);
        public bool RemoveClass(string name) => _classes.Remove(name);
        public bool HasClass(string name) => _classes.Contains(name);
        public void Show() => Opens++;
    }

    public class TextWidget : Widget { public string Text { get; set; } }
}

namespace Assets.Scripts.Menu.MainMenu
{
    public class NewsScript : UnityEngine.MonoBehaviour
    {
        public Jundroo.Juicy.Widgets.Widget Widget;
        public static string CurrentNotificationKey;
        public void OnWidgetInitialized() { }
    }
}

namespace Assets.Scripts.Scenes.MainMenu { public class MainMenuUIScript { } }

namespace BepInEx.Configuration { public class ConfigFile { } }

namespace HarmonyLib
{
    public class HarmonyPatch : Attribute
    {
        public HarmonyPatch() { }
        public HarmonyPatch(Type type, string name) { }
    }
    public class HarmonyPostfix : Attribute { }
    public class Harmony
    {
        public static readonly HashSet<string> Owners = new HashSet<string>();
        public static Type MissingHook;
        private readonly string _owner;
        private Type _type;
        public Harmony(string owner) { _owner = owner; }
        public Harmony CreateClassProcessor(Type type) { _type = type; return this; }
        public void Patch()
        {
            if (_type == MissingHook) throw new MissingMethodException();
            Owners.Add(_owner);
        }
        public void UnpatchSelf() => Owners.Remove(_owner);
    }
}

namespace Assets.Scripts
{
    public class Game
    {
        public static Game Instance = new Game();
        public Settings Settings = new Settings();
    }
    public class Settings { public App App = new App(); }
    public class App { public List<string> SeenNotifications = new List<string>(); }
}

namespace SP2MissileOptimization
{
    internal static class Plugin
    {
        public const string PluginGuid = "test.plugin", PluginVersion = "1.0.0", ReleaseVersion = "dev";
    }

    internal class UpdateSettings
    {
        internal UpdateSettings(BepInEx.Configuration.ConfigFile config) { }
        internal static UpdateSettings Instance = new UpdateSettings(null);
        internal bool NoticesEnabled { get; set; }
        internal class Entry { public string Value; }
        internal readonly Entry LastRead = new Entry();
    }
}
