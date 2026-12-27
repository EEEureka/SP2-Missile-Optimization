using System.Text;
using Assets.Scripts.Multiplayer;
using Jundroo.Common.Utils;
using UnityEngine;

namespace SP2MissileOptimization.Map
{
    internal sealed partial class TacticalChart
    {
        private const int ChatLimit = 500;
        private const string ChatField = "SP2MissileOptimization.RoomChat";
        private ChatMessages _chatRoom;
        private bool _chatOpen => _chatRoom != null;
        private int _chatOwner, _compositionFrame = -2, _escapeFrame = -1;
        private TextEditor _chatEditor;
        private int _chatControl => _chatEditor?.controlID ?? 0;
        private static int _releasedChatControl;
        private bool _focusChat;
        private IMECompositionMode _previousIme;
        private string _draft = "";
        private Rect _chatView, _chatBox;
        internal bool ChatUnderPointer { get; private set; }
        // IMGUI can deliver Escape before FlightUIScript.Update reads that same key.
        internal bool ChatTyping => _focusChat || _chatControl != 0 || _escapeFrame == Time.frameCount;
        private int _chatLines;
        private Vector2 _chatScroll;
        private ChatMessages.ChatMessage _latest;
        private readonly string[] _chatPreview = new string[2];
        private GUIStyle _chatStyle, _inputStyle;
        private readonly GUIContent _chatText = new GUIContent();
        private ChatMessages RoomChat
        {
            get
            {
                if (_scene.FlightUI == null || ClockSinglePlayer ||
                    Assets.Scripts.Game.Instance.Settings.Gameplay.Multiplayer.DisableChat.Value) return null;
                var network = _scene.FlightSceneNetwork;
                var player = _scene.LocalPlayer?.NetworkPlayer;
                return network == null || !network.IsClientInitialized || player == null || player.OwnerId < 0 ||
                    player.ChatDisabledLocally ? null : network.ChatMessages;
            }
        }

        private void OpenChat(ChatMessages room)
        {
            _chatRoom = room;
            _chatOwner = _scene.LocalPlayer.NetworkPlayer.OwnerId;
            _chatScroll = Vector2.zero;
            _chatBox = default;
            _focusChat = true;
        }

        internal void BlurChat()
        {
            _focusChat = false;
            if (_chatControl == 0) return;
            _releasedChatControl = _chatControl;
            if (Input.imeCompositionMode == IMECompositionMode.On) Input.imeCompositionMode = _previousIme;
            _chatEditor = null;
        }

        // Suspension and scene teardown can run outside IMGUI. Release only our own control during OnGUI.
        internal static void ReleaseChatControl()
        {
            if (_releasedChatControl == 0) return;
            if (GUIUtility.keyboardControl == _releasedChatControl) GUIUtility.keyboardControl = 0;
            if (GUIUtility.hotControl == _releasedChatControl) GUIUtility.hotControl = 0;
            _releasedChatControl = 0;
        }

        internal void CloseChat()
        {
            if (!_chatOpen) return;
            BlurChat();
            _chatRoom = null;
            _draft = "";
            _compositionFrame = -2;
            _chatBox = default;
            ChatUnderPointer = false;
        }

        private bool SameRoom(ChatMessages room) => _chatOpen && _chatRoom == room &&
            _scene.LocalPlayer.NetworkPlayer.OwnerId == _chatOwner;

        private void SendChat()
        {
            // Recheck the room at submission. The host applies its own filters and sends the echo.
            if (!SameRoom(RoomChat)) { CloseChat(); return; }
            if (string.IsNullOrWhiteSpace(_draft)) return;
            string text = StringUtility.ClampString(_draft, ChatLimit);
            if (char.IsHighSurrogate(text[text.Length - 1])) text = text.Substring(0, text.Length - 1);
            text = StringUtility.StripRichText(text);
            if (string.IsNullOrWhiteSpace(text)) return;
            _scene.FlightSceneNetwork.SendChatMessageToAllClients(_chatOwner, text);
            _draft = "";
            _chatScroll = Vector2.zero;
            _focusChat = true;
        }

        private static string ChatLine(ChatMessages.ChatMessage message)
        {
            string line = ChartChat.Plain(message.MessageText);
            return string.IsNullOrEmpty(message.PlayerName) ? line : ChartChat.Plain(message.PlayerName) + "  ·  " + line;
        }

        private Rect ChatBounds(Rect view, Vector2 origin)
        {
            var room = RoomChat;
            if (_chatOpen && !SameRoom(room)) CloseChat();
            var messages = room?.Messages;
            if (messages == null)
            {
                _latest = null;
                _chatText.text = "";
                return default;
            }
            int count = messages.Count;
            var last = count > 0 ? messages[count - 1] : null;
            if (_latest != last)
            {
                _latest = last;
                _chatText.text = "";
                for (int i = 0; i < _chatPreview.Length && i < count; ++i)
                    _chatPreview[i] = ChatLine(messages[count - 1 - i]);
            }
            _chatLines = 0;
            while (_chatLines < _chatPreview.Length && _chatLines < count &&
                Time.unscaledTime - messages[count - 1 - _chatLines].TimeStamp < 5f) ++_chatLines;
            var inset = FlightInset;
            inset.position -= origin;
            return ChartChat.Bounds(view, ClockBounds(view), _selected != null ? SelectionRect(view) : default,
                inset, _ui.PanelScale(view), _chatOpen, _chatLines);
        }

        // Calculate hit bounds before the inset handles mouse events. Paint after the video.
        internal void LayoutChat(Rect area)
        {
            _chatView = new Rect(Vector2.zero, area.size);
            _chatBox = ChatBounds(_chatView, area.position);
            _chatBox.position += area.position;
            ChatUnderPointer = _chatOpen && _chatBox.Contains(Event.current.mousePosition);
            if (_chatOpen && (_chatBox.width <= 0 || OverlayOpen ||
                Event.current.rawType == EventType.MouseDown && !ChatUnderPointer)) BlurChat();
        }

        internal void DrawChatOverlay()
        {
            if (_chatBox.width <= 0f) return;
            bool enabled = GUI.enabled;
            Color color = GUI.color;
            try
            {
                GUI.enabled = enabled && !OverlayOpen;
                GUI.color = Color.white;
                DrawChat(_chatView, _chatBox);
            }
            finally { ReleaseChatControl(); GUI.enabled = enabled; GUI.color = color; }
        }

        private void DrawChat(Rect view, Rect box)
        {
            if (box.width <= 0f) return;
            float s = _ui.PanelScale(view);
            EnsureStyles(s);
            if (!_chatOpen)
            {
                if (Event.current.type != EventType.Repaint) return;
                Fill(box, new Color32(25, 31, 39, 175));
                for (int i = 0; i < _chatLines; ++i)
                    Text(new Rect(box.x + 7*s, box.yMax - (24 + 20*i)*s, box.width - 14*s, 20*s), _chatPreview[i], Ink);
                return;
            }
            Fill(box, BarColor);
            Fill(new Rect(box.x,box.y,box.width,26*s), PanelColor);
            Text(new Rect(box.x+7*s,box.y,box.width-38*s,26*s), Local("房间聊天", "Room chat"), Ink, true);
            if (Button(new Rect(box.xMax-25*s,box.y+2*s,22*s,22*s), "×", false)) { CloseChat(); return; }
            DrawChatInput(box, s);
            if (!_chatOpen) return;
            if (_latest == null)
            {
                Text(new Rect(box.x+7*s,box.y+29*s,box.width-14*s,22*s), Local("暂无消息", "No messages"), Muted);
                return;
            }
            if (string.IsNullOrEmpty(_chatText.text))
            {
                var messages = _chatRoom.Messages;
                var history = new StringBuilder();
                for (int i = messages.Count - 1; i >= 0 && i >= messages.Count - 60; --i)
                {
                    if (history.Length > 0) history.AppendLine();
                    history.Append(ChatLine(messages[i]));
                }
                _chatText.text = history.ToString();
            }
            if (_chatStyle == null) _chatStyle = new GUIStyle(_label) { wordWrap = true, alignment = TextAnchor.UpperLeft };
            _chatStyle.fontSize = _label.fontSize;
            var area = new Rect(box.x + 7*s, box.y + 30*s, box.width - 11*s, box.height - 65*s);
            float width = area.width - 20;
            var content = new Rect(0,0,width,_chatStyle.CalcHeight(_chatText,width));
            _chatScroll = GUI.BeginScrollView(area, _chatScroll, content);
            try { GUI.Label(content, _chatText, _chatStyle); }
            finally { GUI.EndScrollView(); }
        }

        private void DrawChatInput(Rect box, float s)
        {
            var send = new Rect(box.xMax - 63*s, box.yMax - 30*s, 58*s, 25*s);
            var field = new Rect(box.x + 5*s, send.y, box.width - 73*s, send.height);
            var e = Event.current;
            if (!GUI.enabled || _chatControl != 0 && GUIUtility.keyboardControl != _chatControl ||
                e.rawType == EventType.MouseDown && !field.Contains(e.mousePosition) && !send.Contains(e.mousePosition))
                BlurChat();
            ReleaseChatControl();
            if (!GUI.enabled)
            {
                Text(field, _draft, Muted);
                LabelAligned(send, Local("发送", "Send"), Muted, TextAnchor.MiddleCenter);
                return;
            }

            // The same Return that selects an IME candidate can arrive after compositionString clears.
            if (ChatTyping && !string.IsNullOrEmpty(Input.compositionString)) _compositionFrame = Time.frameCount;
            bool composing = Time.frameCount - _compositionFrame <= 1;
            if (_chatControl != 0 && e.type == EventType.KeyDown &&
                (e.keyCode == KeyCode.Return || e.keyCode == KeyCode.KeypadEnter || e.keyCode == KeyCode.Escape))
            {
                bool cancel = e.keyCode == KeyCode.Escape;
                e.Use();
                // A consumed key has no named IMGUI control. Leave focus intact
                // while confirming an IME candidate or ignoring an empty message.
                if (composing) return;
                if (cancel)
                {
                    _escapeFrame = Time.frameCount;
                    CloseChat();
                }
                else SendChat();
                return;
            }

            if (_inputStyle == null)
                _inputStyle = new GUIStyle(GUI.skin.textField) {
                    font = _label.font, richText = false, wordWrap = false, alignment = TextAnchor.MiddleLeft
                };
            _inputStyle.fontSize = _label.fontSize;
            GUI.SetNextControlName(ChatField);
            _draft = GUI.TextField(field, _draft, ChatLimit, _inputStyle);
            // A change in weapon count can renumber the field. Move the caret
            // with the focus so Unity doesn't select and overwrite the draft.
            if (_focusChat || (_chatControl != 0 && GUIUtility.keyboardControl == _chatControl &&
                GUI.GetNameOfFocusedControl() != ChatField))
                GUI.FocusControl(ChatField);
            if (GUIUtility.keyboardControl != 0 && GUI.GetNameOfFocusedControl() == ChatField)
            {
                if (_chatControl == 0)
                {
                    _previousIme = Input.imeCompositionMode;
                    Input.imeCompositionMode = IMECompositionMode.On;
                }
                int id = GUIUtility.keyboardControl;
                if (_chatControl != id)
                {
                    var editor = (TextEditor)GUIUtility.GetStateObject(typeof(TextEditor), id);
                    if (_chatEditor != null)
                    {
                        editor.DetectFocusChange();
                        editor.cursorIndex = _chatEditor.cursorIndex;
                        editor.selectIndex = _chatEditor.selectIndex;
                        if (GUIUtility.hotControl == _chatControl) GUIUtility.hotControl = id;
                    }
                    _chatEditor = editor;
                }
                _focusChat = false;
            }
            else if (_chatControl != 0) BlurChat();
            bool enabled = GUI.enabled;
            try
            {
                GUI.enabled = enabled && !composing && !string.IsNullOrWhiteSpace(_draft);
                bool primaryRelease = e.type == EventType.MouseUp && e.button == 0;
                bool clicked = Button(send, Local("发送", "Send"), GUI.enabled);
                if (GUI.enabled && clicked && primaryRelease) SendChat();
            }
            finally { GUI.enabled = enabled; }
        }
    }
}
