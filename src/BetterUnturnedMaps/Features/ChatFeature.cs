using BetterUnturnedMaps.Collab;
using BetterUnturnedMaps.Core;
using BetterUnturnedMaps.UI;
using UnityEngine;

namespace BetterUnturnedMaps.Features
{
    /// <summary>Co-op chat in its own small window, so the Co-op window can stay closed.</summary>
    public sealed class ChatFeature : Feature
    {
        public override string Id => "chat";
        public override string Title => "Chat";
        public override string Icon => "chat";
        public override int Group => 0;
        public override bool AvailableInMenu => true;
        public override Vector2 DefaultWindowSize => new Vector2(320, 240);

        // Only on the toolbar while in a session; shows unread count when closed.
        public override string ToolbarLabel =>
            CollabSession.Instance == null || !CollabSession.Instance.IsActive ? null
            : "Chat";
        public override int Badge => WindowOpen ? 0 : unread;

        private string chatInput = "";
        private Vector2 chatScroll;
        private int lastChatCount;
        private int unread;

        public override void OnAlwaysUpdate()
        {
            var s = CollabSession.Instance;
            if (s == null) return;
            if (WindowOpen) unread = 0;
            if (s.Chat.Count == lastChatCount) return;
            if (s.Chat.Count > lastChatCount && !WindowOpen)
            {
                var line = s.Chat[s.Chat.Count - 1];
                if (line.From != "*")
                {
                    unread++;
                    Gui.Toast("<b>" + Gui.Plain(line.From) + ":</b> " + Gui.Plain(line.Text), line.Color, 5f);
                }
            }
            lastChatCount = s.Chat.Count;
            chatScroll.y = float.MaxValue;
        }

        public override void DrawWindow()
        {
            var s = CollabSession.GetOrCreate();
            chatScroll = GUILayout.BeginScrollView(chatScroll, Gui.BoxStyle, GUILayout.Height(Mathf.Max(60f, WindowRect.height - 90f)));
            foreach (var line in s.Chat)
            {
                string hex = Gui.ColorHex(line.Color);
                if (line.From == "*") GUILayout.Label("<color=#" + hex + "><i>" + Gui.Plain(line.Text) + "</i></color>", Gui.Wrap);
                else GUILayout.Label("<color=#" + hex + "><b>" + Gui.Plain(line.From) + ":</b></color> " + Gui.Plain(line.Text), Gui.Wrap);
            }
            GUILayout.EndScrollView();
            GUILayout.BeginHorizontal();
            bool enter = Event.current.type == EventType.KeyDown && (Event.current.keyCode == KeyCode.Return || Event.current.keyCode == KeyCode.KeypadEnter)
                         && GUI.GetNameOfFocusedControl() == "BUM_chat";
            chatInput = Gui.TextField("chat", chatInput);
            if ((GUILayout.Button(L.T("Send"), GUILayout.Width(50)) || enter) && chatInput.Trim().Length > 0)
            {
                s.SendChat(chatInput.Trim());
                chatInput = "";
                if (enter) Event.current.Use();
            }
            GUILayout.EndHorizontal();
        }
    }
}
