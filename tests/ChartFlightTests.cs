using System;
using System.Collections.Generic;
using Assets.Scripts.Multiplayer;
using UnityEngine;

// Replay header actions with the same scale, layout and config code as the map.
namespace Assets.Scripts.Multiplayer
{
    internal class ChatMessages
    {
        internal class ChatMessage { public string PlayerName, MessageText; public float TimeStamp; }
        internal readonly List<ChatMessage> Messages = new List<ChatMessage>();
    }
}

namespace Assets.Scripts
{
    internal class Game
    {
        internal static readonly Game Instance = new Game();
        public Game CurrentLevel => this;
        public bool IsSandbox = true;
        public Game Settings => this;
        public Game Gameplay => this;
        public Game Multiplayer => this;
        public Game DisableChat => this;
        public bool Value;
    }
}

namespace SP2MissileOptimization.Map
{
    internal static partial class GUI
    {
        internal static Color color = Color.white;
        internal static readonly Skin skin = new Skin();
        internal class Skin { public readonly GUIStyle textField = new GUIStyle(null); }
        internal static Rect Field, History;
        internal static string Typed, NextName;
        internal static int Limit, FieldId = 42;
        internal static void SetNextControlName(string name) => NextName = name;
        internal static void FocusControl(string name) => GUIUtility.keyboardControl = name == NextName ? FieldId : 0;
        internal static string GetNameOfFocusedControl() => GUIUtility.keyboardControl == FieldId ? NextName : "";
        internal static string TextField(Rect field, string text, int limit, GUIStyle style)
        {
            Field = field;
            Limit = limit;
            if (enabled && Event.current.type == EventType.MouseDown && field.Contains(Event.current.mousePosition))
            {
                FocusControl(NextName);
                Event.current.Use();
            }
            if (enabled && Typed != null && GUIUtility.keyboardControl == FieldId)
                text = Typed.Substring(0, Math.Min(Typed.Length, limit));
            Typed = null;
            return text;
        }
        internal static Vector2 BeginScrollView(Rect box, Vector2 scroll, Rect content) { History = box; return scroll; }
        internal static void EndScrollView() { }
        internal static void Label(Rect box, GUIContent label, GUIStyle style) { }
    }

    internal sealed class TextEditor
    {
        public int controlID, cursorIndex, selectIndex;
        public void DetectFocusChange() { cursorIndex = 0; selectIndex = 500; }
    }
    internal static class GUIUtility
    {
        internal static int keyboardControl, hotControl;
        internal static object GetStateObject(Type type, int id) => new TextEditor { controlID = id };
    }
    internal enum IMECompositionMode { Auto, On, Off }
    internal static class Input
    {
        internal static string compositionString;
        internal static IMECompositionMode imeCompositionMode;
    }
    internal enum TextAnchor { UpperLeft, MiddleCenter, MiddleLeft }
    internal class GUIContent { public string text; }
    internal class GUIStyle
    {
        public int fontSize;
        public TextAnchor alignment;
        public bool wordWrap, richText;
        public object font;
        public GUIStyle(GUIStyle from) { }
        public float CalcHeight(GUIContent content, float width) => 90;
    }
    internal enum EventType { Repaint, MouseDown, MouseUp, KeyDown, Used }
    internal enum KeyCode { None, Escape, Return, KeypadEnter }
    internal class Event
    {
        internal static readonly Event current = new Event();
        public EventType type, rawType;
        public KeyCode keyCode;
        public Vector2 mousePosition;
        public int button;
        public void Use() => type = EventType.Used;
    }
    internal class RectTransform
    {
        internal RectTransform gameObject => this;
        internal bool activeInHierarchy;
    }
    internal static class Time { public static float unscaledTime; public static int frameCount; }

    internal sealed partial class TacticalChart
    {
        private class Flyout
        {
            public Flyout Widget => this;
            public readonly RectTransform Rect = new RectTransform();
        }
        private class Flight
        {
            public Flight FlightUI => this;
            public Flight Flyouts => this;
            public Flight LocalPlayer => this;
            public Flight NetworkPlayer => NoPlayer ? null : this;
            public Flight FlightSceneNetwork => this;
            public ChatMessages ChatMessages = new ChatMessages();
            public bool IsClientInitialized = true, NoPlayer;
            public int OwnerId = 23, SentBy = -1, Sends;
            public string LastSent;
            public void SendChatMessageToAllClients(int ownerId, string message)
            {
                SentBy = ownerId;
                LastSent = message;
                Sends++;
            }
            public Flyout Menu = new Flyout(), Selected;
            public void ToggleFlyout(Flyout flyout)
            {
                Selected = Selected == flyout ? null : flyout;
                if (Selected != null) Selected.Rect.activeInHierarchy = true;
            }
            public bool Visible, IsLoadingCraft, ChatDisabledLocally;
            public object CurrentOrPreviousAircraft = new object();
            public float LoadCraftCooldown;
            public int Command;
            public void RestartHere() => Command = 1;
            public void Restart() => Command = 2;
            public void RepositionAndUprightCraft() => Command = 3;
            public void RepositionAtSpawn() => Command = 4;
        }
        private readonly Flight _scene = new Flight();
        private readonly GUIStyle _label = new GUIStyle(null);
        private static readonly Color PanelColor = Color.black, BarColor = Color.black;
        private bool ClockSinglePlayer, MenuOpen;
        private readonly object _selected = new object();
        private void ResetToolbar() => MenuOpen = false;
        private void EnsureStyles(float scale) { }
        private Rect SelectionRect(Rect area) => new Rect(8,6,270,81);
        private Rect ClockBounds(Rect area) => new Rect(area.width-204,0,204,40);
        private void LabelAligned(Rect rect, string text, Color ink, TextAnchor anchor) { }
        private void Line(Vector2 a, Vector2 b, Color ink, float width) { }
        private void Fill(Rect rect, Color ink) { }

        private void CheckFlightControls(Vector2 screen)
        {
            _ui.Percent = 150;
            Frame(screen);
            Check(FlightMenuAnchor == null, "closed menu activated the chart layer");
            Frame(screen, "menu");
            var anchor = _scene.Menu.Rect;
            Check(_scene.Visible && FlightMenuAnchor == anchor, "opening the native menu must place the chart below it");
            Frame(screen, "menu");
            Check(_scene.Selected == null && FlightMenuAnchor == anchor, "menu lost its layer while sliding out");
            anchor.activeInHierarchy = false;
            Check(FlightMenuAnchor == null, "closed menu retained its chart layer");
            var other = new Flyout();
            _scene.ToggleFlyout(other);
            Check(FlightMenuAnchor == anchor, "submenu must use the same layer as the native menu");
            _scene.ToggleFlyout(other);
            Check(FlightMenuAnchor == anchor, "submenu lost its layer while sliding out");
            _scene.Visible = false;
            Check(FlightMenuAnchor == null, "hidden flight UI retained its chart layer");
            other.Rect.activeInHierarchy = false;
            _scene.Visible = true;
            Frame(screen, "restart");
            Check(OverlayOpen && _scene.Command == 0, "restart icon must only open the popup");
            Event.current.type = EventType.MouseDown;
            Event.current.mousePosition = new Vector2(630,350);
            DismissRestartOutside(_panelScale);
            Check(!OverlayOpen && Event.current.type == EventType.Used, "outside click leaked through restart menu");

            void Choose(int index, bool allowed)
            {
                _restartOpen = true;
                _controls.Clear();
                _scene.Command = 0;
                _click = new Vector2(RestartMenu.center.x, RestartMenu.y + 16 + 30 * (index-1)) * _panelScale;
                DrawRestart();
                Check(GUI.enabled && _scene.Command == (allowed ? index : 0) && _restartOpen != allowed,
                    "unexpected action from restart menu " + index);
            }
            for (int i = 1; i <= 4; i++) Choose(i, true);
            _scene.IsLoadingCraft = true;
            Choose(1, false);
            _scene.IsLoadingCraft = false;
            _scene.LoadCraftCooldown = 1;
            Choose(2, false);
            _scene.LoadCraftCooldown = 0;
            Assets.Scripts.Game.Instance.IsSandbox = false;
            Choose(3, false);
            Choose(2, true);
            _scene.CurrentOrPreviousAircraft = null;
            Assets.Scripts.Game.Instance.IsSandbox = true;
            Choose(4, false);
            _restartOpen = false;

            var view = new Rect(0,0,1280,600);
            var origin = new Vector2(40,30);
            FlightInset = new Rect(840,30,480,300);
            CheckChatInput(screen, new Rect(origin, view.size));
            for (int i = 0; i <= 64; i++)
                _scene.ChatMessages.Messages.Add(new ChatMessages.ChatMessage {
                    MessageText = "line" + i, TimeStamp = i, PlayerName = "Pilot"
                });
            Time.unscaledTime = 64;
            var preview = ChatBounds(view,origin);
            Check(_chatLines == 2 && _chatPreview[0].EndsWith("line64") &&
                preview.yMin + origin.y >= FlightInset.yMax, "chat preview format or moved inset");
            Time.unscaledTime = 69;
            Check(ChatBounds(view,origin).height == 0, "preview should expire in real time");
            Frame(screen);
            Frame(screen,"chat");
            _panelScale = 1;
            _controls.Clear();
            DrawChat(view, ChatBounds(view,origin));
            Check(_chatOpen && _chatText.text.Split('\n').Length == 60 && _chatText.text.EndsWith("line5"),
                "history must be bounded and newest first");
            Check(GUI.History.yMax < GUI.Field.y && GUI.History.height > 0, "message history covered the composer");
            _scene.ChatDisabledLocally = true;
            Check(ChatBounds(view,origin).height == 0 && !_chatOpen && !ChatTyping, "local chat mute");
            _scene.ChatDisabledLocally = false;
            Assets.Scripts.Game.Instance.Value = true;
            Check(RoomChat == null, "disabled multiplayer chat");
            Assets.Scripts.Game.Instance.Value = false;
            ClockSinglePlayer = true;
            Frame(screen);
            Check(!_controls.ContainsKey("chat"), "chat visible in single player");
            Console.WriteLine("PASS flight menu, four restart commands, sandbox and cooldown, chat preview, history and mute");
        }

        private void CheckChatInput(Vector2 screen, Rect view)
        {
            void Draw(EventType type = EventType.Repaint, KeyCode key = KeyCode.None, Vector2 mouse = default, string text = null)
            {
                ++Time.frameCount;
                ReleaseChatControl();
                Event.current.type = Event.current.rawType = type;
                Event.current.keyCode = key;
                Event.current.mousePosition = mouse;
                _panelScale = 1;
                _controls.Clear();
                _click = type == EventType.MouseUp ? (Vector2?)mouse : null;
                GUI.Typed = text;
                LayoutChat(view);
                DrawChatOverlay();
                Check(GUI.enabled && GUI.color == Color.white, "chat leaked GUI state");
            }
            void Open()
            {
                Frame(screen);
                Frame(screen,"chat");
                Draw();
                Check(ChatTyping && GUIUtility.keyboardControl == GUI.FieldId && GUI.Limit == 500 &&
                    Input.imeCompositionMode == IMECompositionMode.On, "missing chat focus, IME or native length limit");
            }
            Input.imeCompositionMode = IMECompositionMode.Off;
            Open();
            Check(_controls.ContainsKey("No messages") && _controls.ContainsKey("Send") &&
                _chatBox.Contains(GUI.Field.center) && !_controls["Send"].Overlaps(GUI.Field),
                "no composer available before the first message");
            Draw(text: "<b>一号</b> ready");
            _chatEditor.cursorIndex = 5;
            _chatEditor.selectIndex = 3;
            GUIUtility.hotControl = GUI.FieldId;
            GUI.FieldId += 4;
            Draw();
            Check(GUIUtility.keyboardControl == GUI.FieldId && GUIUtility.hotControl == GUI.FieldId &&
                _chatEditor.cursorIndex == 5 && _chatEditor.selectIndex == 3 && ChatTyping,
                "a change in the number of toolbar buttons lost the draft selection");
            GUIUtility.hotControl = 0;
            Draw(EventType.KeyDown, KeyCode.Return);
            Check(_scene.Sends == 1 && _scene.SentBy == 23 && _scene.LastSent == "一号 ready" &&
                _draft == "" && ChatTyping && _scene.ChatMessages.Messages.Count == 0,
                "first message must use the local owner and native stripping with no fabricated echo");
            Draw(EventType.KeyDown, KeyCode.Return);
            Draw(text: "   ");
            Draw(EventType.KeyDown, KeyCode.KeypadEnter);
            Draw(text: "<b></b>");
            Draw(EventType.KeyDown, KeyCode.Return);
            Check(_scene.Sends == 1, "empty, repeat, whitespace or tags-only input was sent");

            Draw(text: "等待");
            Input.compositionString = "que";
            Draw(EventType.KeyDown, KeyCode.Return);
            Draw(EventType.KeyDown, KeyCode.Escape);
            Input.compositionString = "";
            Draw(EventType.KeyDown, KeyCode.Return);
            Check(_scene.Sends == 1 && _draft == "等待" && Event.current.type == EventType.Used && ChatTyping,
                "IME candidate confirmation sent a draft or closed the chat");
            Draw(text: "等待确认");
            Draw(EventType.KeyDown, KeyCode.KeypadEnter);
            Check(_scene.Sends == 2 && _scene.LastSent == "等待确认", "keypad submit");

            Draw(text: new string('x', 530));
            Check(_draft.Length == 500, "input length not limited");
            var send = _controls["Send"].center;
            Event.current.button = 1;
            Draw(EventType.MouseUp, mouse: send);
            Check(_scene.Sends == 2, "secondary click sent a draft");
            Event.current.button = 0;
            Draw(EventType.MouseDown, mouse: send);
            Draw(EventType.MouseUp, mouse: send);
            Check(_scene.Sends == 3 && _scene.LastSent.Length == 500 && _draft == "" && ChatTyping &&
                ChatUnderPointer, "send click or length limit failed");
            Draw(text: "draft");
            Draw(EventType.MouseDown, mouse: new Vector2(100,150));
            Draw(EventType.KeyDown, KeyCode.Return);
            Check(!ChatTyping && _draft == "draft" && _scene.Sends == 3 && Input.imeCompositionMode == IMECompositionMode.Off,
                "clicking away did not release keyboard or IME");
            Draw(EventType.MouseDown, mouse: GUI.Field.center);
            Check(ChatTyping && ChatUnderPointer, "clicking the input did not refocus it");
            Draw(EventType.KeyDown, KeyCode.Escape);
            Check(!_chatOpen && ChatTyping && GUIUtility.keyboardControl == 0 && _draft == "" && _scene.Sends == 3 &&
                Event.current.type == EventType.Used, "Escape failed to cancel or could also open the flight menu");
            Draw();
            Check(!ChatTyping, "Escape suppressed keyboard controls beyond the dismissal frame");

            Open();
            Draw(text: "menu");
            _restartOpen = true;
            Draw(EventType.KeyDown, KeyCode.Return);
            Check(!ChatTyping && _scene.Sends == 3 && _draft == "menu" && GUIUtility.keyboardControl == 0,
                "restart menu did not suspend the composer");
            _restartOpen = false;
            Draw(EventType.MouseDown, mouse: GUI.Field.center);
            GUIUtility.keyboardControl = 8;
            Draw(EventType.KeyDown, KeyCode.Return);
            Check(!ChatTyping && _scene.Sends == 3 && GUIUtility.keyboardControl == 8,
                "chat sent or cleared another control's focus");
            Draw(EventType.MouseDown, mouse: GUI.Field.center);
            GUIUtility.hotControl = GUIUtility.keyboardControl;
            CloseChat();
            Check(!ChatTyping && Input.imeCompositionMode == IMECompositionMode.Off,
                "suspension outside OnGUI should release the flight keyboard guard and restore the IME");
            Draw();
            Check(GUIUtility.keyboardControl == 0 && GUIUtility.hotControl == 0, "pending keyboard or selection grab leaked");

            Open();
            Draw(text: "wrong room");
            _scene.ChatMessages = new ChatMessages();
            Draw(EventType.KeyDown, KeyCode.Return);
            Check(_scene.Sends == 3 && !_chatOpen && _draft == "" && !ChatTyping, "draft leaked across rooms");
            Open();
            Draw(text: "old owner");
            ++_scene.OwnerId;
            SendChat();
            Check(_scene.Sends == 3 && !_chatOpen, "owner change between layout and submit");
            Open();
            Draw(text: "muted");
            Assets.Scripts.Game.Instance.Value = true;
            SendChat();
            Check(_scene.Sends == 3 && !_chatOpen && _draft == "", "mute between layout and submit");
            Assets.Scripts.Game.Instance.Value = false;
            Open();
            Draw(text: "disconnected");
            _scene.IsClientInitialized = false;
            Draw(EventType.KeyDown, KeyCode.Return);
            Check(_scene.Sends == 3 && !_chatOpen && RoomChat == null && !ChatTyping, "inactive client dispatched chat");
            _scene.IsClientInitialized = true;
            _scene.NoPlayer = true;
            Check(RoomChat == null, "no local player");
            _scene.NoPlayer = false;
            var inset = FlightInset;
            FlightInset = view;
            _language.Value = ChartLanguage.Chinese;
            Open();
            Draw(text: "ok");
            Check(_controls.ContainsKey("房间聊天") && _controls.ContainsKey("暂无消息"), "Chinese chat labels");
            Draw(EventType.MouseUp, mouse: _controls["发送"].center);
            Check(_scene.Sends == 4 && _scene.LastSent == "ok" && ChatUnderPointer && _chatBox.Overlaps(FlightInset),
                "large inset hid or stole input from the chat");
            Draw(text: new string('a', 499) + "\U0001F680");
            Draw(EventType.KeyDown, KeyCode.Return);
            Check(_scene.Sends == 5 && _scene.LastSent == new string('a', 499), "a truncated surrogate reached the network");
            Draw(EventType.MouseUp, mouse: _controls["×"].center);
            Check(!_chatOpen && !ChatTyping && Input.imeCompositionMode == IMECompositionMode.Off,
                "close button retained keyboard or changed IME");
            FlightInset = inset;
            _language.Value = ChartLanguage.English;
            Console.WriteLine("PASS chat first send, button, Enter, IME, native 500-character filter, focus, disconnect and room changes");
        }
    }
}
