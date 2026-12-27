using System;
using System.Collections.Generic;
using Assets.Scripts.Multiplayer;
using UnityEditor;
using UnityEngine;

// Drive Unity's actual text field and buttons. The room records sends in memory only.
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
        public Game Settings => this;
        public Game Gameplay => this;
        public Game Multiplayer => this;
        public Game DisableChat => this;
        public bool Value => false;
    }
}

namespace Jundroo.Common.Utils
{
    internal static class StringUtility
    {
        internal static string StripRichText(string text) => text;
        internal static string ClampString(string text, int limit) => text.Substring(0, Math.Min(limit, text.Length));
    }
}

namespace SP2MissileOptimization.Map
{
    internal sealed partial class TacticalChart
    {
        internal class Room
        {
            public Room FlightUI => this;
            public Room LocalPlayer => this;
            public Room NetworkPlayer => this;
            public Room FlightSceneNetwork => this;
            public readonly ChatMessages ChatMessages = new ChatMessages();
            public bool ChatDisabledLocally => false;
            public bool IsClientInitialized => true;
            public int OwnerId => 45;
            public readonly List<string> Sent = new List<string>();
            public void SendChatMessageToAllClients(int owner, string message)
            {
                if (owner != OwnerId) throw new Exception("Wrong local player.");
                Sent.Add(message);
                ChatMessages.Messages.Add(new ChatMessages.ChatMessage {
                    PlayerName = "Local", MessageText = message, TimeStamp = Time.unscaledTime
                });
            }
            public float PanelScale(Rect view) => 1;
        }

        internal readonly Room _scene = new Room();
        private Room _ui => _scene;
        private bool ClockSinglePlayer => false;
        private object _selected => null;
        private Rect SelectionRect(Rect view) => default;
        private Rect ClockBounds(Rect view) => new Rect(550, 0, 200, 30);
        private Rect FlightInset => default;
        private bool OverlayOpen => false;
        private GUIStyle _label;
        private Color BarColor => Color.gray;
        private Color Ink => Color.white;
        private Color Muted => Color.gray;
        private Color PanelColor => Color.gray;
        private void EnsureStyles(float scale)
        {
            if (_label == null) _label = new GUIStyle(GUI.skin.label) { fontSize = 14 };
        }
        private void Fill(Rect rect, Color color) { }
        private string Local(string zh, string en) => en;
        private bool Button(Rect rect, string title, bool selected) => GUI.Button(rect, GUIContent.none, GUIStyle.none);
        private void Text(Rect rect, string text, Color color, bool bold = false)
        {
            if (Event.current.type == EventType.Repaint) GUI.Label(rect, text);
        }
        private void LabelAligned(Rect rect, string text, Color color, TextAnchor align) { }

        internal void Begin() => OpenChat(RoomChat);
        internal void SelectLastCharacter() => _chatEditor.selectIndex = _draft.Length - 1;
        internal void Composing(bool active) => _compositionFrame = active ? Time.frameCount : -2;
        internal string Draft => _draft;
        internal bool IsOpen => _chatOpen;
        internal Rect Box => _chatBox;
        internal int ExtraButtons;
        internal void Draw()
        {
            ReleaseChatControl();
            LayoutChat(new Rect(0, 30, 800, 420));
            GUI.BeginGroup(new Rect(0, 0, 800, 480));
            try
            {
                GUI.Button(new Rect(0, 0, 30, 20), "Menu");
                for (int i = 0; i < ExtraButtons; ++i)
                    GUI.Button(new Rect(0, 25 + i * 24, 80, 20), "Weapon");
                DrawChatOverlay();
            }
            finally { GUI.EndGroup(); }
        }
    }

    public sealed class ChartChatProbe : EditorWindow
    {
        private TacticalChart _chart;
        private void OnGUI() => _chart?.Draw();
        private static void Check(bool ok, string message) { if (!ok) throw new Exception(message); }

        public static void Run()
        {
            var window = CreateInstance<ChartChatProbe>();
            window.position = new Rect(50, 50, 800, 480);
            var chat = window._chart = new TacticalChart();
            var sent = chat._scene.Sent;
            void Dispatch(Event e) => window.SendEvent(e);
            void Type(string value)
            {
                foreach (char c in value) Dispatch(new Event { type = EventType.KeyDown, character = c });
            }
            void Click(Vector2 p)
            {
                Dispatch(new Event { type = EventType.MouseDown, button = 0, mousePosition = p, clickCount = 1 });
                Dispatch(new Event { type = EventType.MouseUp, button = 0, mousePosition = p, clickCount = 1 });
            }
            try
            {
                window.ShowUtility();
                window.Focus();
                chat.Begin();
                Dispatch(new Event { type = EventType.Layout });
                Dispatch(new Event { type = EventType.Repaint });
                Dispatch(new Event { type = EventType.KeyDown, keyCode = KeyCode.Return, character = '\n' });
                Check(sent.Count == 0 && chat.ChatTyping, "An empty Return dropped focus or sent text.");
                Type("max");
                chat.SelectLastCharacter();
                chat.ExtraButtons = 4;
                Dispatch(new Event { type = EventType.Repaint });
                Type("p");
                Check(chat.ChatTyping && chat.Draft == "map", "Focus or selection lost after toolbar growth.");
                chat.Composing(true);
                Dispatch(new Event { type = EventType.KeyDown, keyCode = KeyCode.Return, character = '\n' });
                Check(sent.Count == 0 && chat.ChatTyping && chat.Draft == "map", "IME confirmation lost the draft.");
                chat.Composing(false);
                Dispatch(new Event { type = EventType.KeyDown, keyCode = KeyCode.Return, character = '\n' });
                Check(sent.Count == 1 && sent[0] == "map" && chat.Draft == "", "First Return failed.");
                Type("round");
                chat.ExtraButtons = 0;
                Dispatch(new Event { type = EventType.Repaint });
                Type("2");
                Check(chat.Draft == "round2", "Caret lost after toolbar shrink.");
                var send = new Vector2(chat.Box.xMax - 25, chat.Box.yMax - 18);
                Click(send);
                Check(sent.Count == 2 && sent[1] == "round2" && chat.Draft == "", "Send click failed.");
                Type("draft");
                Click(new Vector2(40, 40));
                Dispatch(new Event { type = EventType.KeyDown, keyCode = KeyCode.Return });
                Check(!chat.ChatTyping && sent.Count == 2 && chat.Draft == "draft", "Focus leaked after outside click.");
                Click(new Vector2(chat.Box.x + 55, send.y));
                Dispatch(new Event { type = EventType.KeyDown, keyCode = KeyCode.KeypadEnter });
                Check(sent.Count == 3 && sent[2] == "draft", "Keypad Enter failed after focus change.");
                Type("cancel");
                Dispatch(new Event { type = EventType.KeyDown, keyCode = KeyCode.Escape });
                Check(!chat.IsOpen && sent.Count == 3 && chat.Draft == "", "Escape unexpectedly submitted.");
                Debug.Log("CHART_IMGUI_PASS");
            }
            finally { chat.CloseChat(); window.Close(); }
        }
    }
}
