using System;
using System.Collections.Generic;
using System.Globalization;
using BetterUnturnedMaps.Core;
using SDG.Unturned;
using UnityEngine;

namespace BetterUnturnedMaps.UI
{
    /// <summary>IMGUI helpers, shared styles, toasts and window-rect bookkeeping used for input blocking.</summary>
    public static class Gui
    {
        public static GUIStyle Header, Small, Wrap, BoxStyle, Pill, RichLabel, ToastStyle, WindowStyle, SelectedButton;

        /// <summary>Screen rects (GUI space, unscaled by UiScale) of every window drawn last frame.</summary>
        internal static readonly List<Rect> FrameRects = new List<Rect>();
        internal static readonly List<Rect> LastFrameRects = new List<Rect>();

        public static float Scale => Mathf.Clamp(Settings.Current.UiScale, 0.5f, 3f);

        /// <summary>Mouse position in (scaled) GUI coordinates.</summary>
        public static Vector2 MouseGui
        {
            get
            {
                var m = Input.mousePosition;
                return new Vector2(m.x / Scale, (Screen.height - m.y) / Scale);
            }
        }

        public static bool MouseOverOurWindows
        {
            get
            {
                if (!Bum.Root || !Bum.Root.UiVisible) return false;
                var p = MouseGui;
                foreach (var r in LastFrameRects)
                    if (r.Contains(p)) return true;
                return false;
            }
        }

        /// <summary>True while one of our text fields has keyboard focus.</summary>
        public static bool TypingInOurField;

        private static Theme.GameLook? built;

        /// <summary>The game's skin and the player's colours, or null for our own style.</summary>
        private static Theme.GameLook? GameLook()
        {
            if (Settings.Current.Style != "unturned") return null;
            var skin = OptionsSettings.proUI ? darkSkin : lightSkin;
            if (skin == null)
            {
                skin = Resources.Load<GUISkin>("UI/Glazier_IMGUI/" + (OptionsSettings.proUI ? "DarkTheme" : "LightTheme"));
                if (OptionsSettings.proUI) darkSkin = skin; else lightSkin = skin;
                if (skin == null)
                {
                    Log.Warn("The game's interface skin is missing, using the BUM style.");
                    Settings.Current.Style = "bum";
                    return null;
                }
            }
            return new Theme.GameLook
            {
                Skin = skin,
                Dark = OptionsSettings.proUI,
                Back = OptionsSettings.backgroundColor,
                Fore = OptionsSettings.foregroundColor,
                Font = OptionsSettings.fontColor,
            };
        }

        private static GUISkin darkSkin, lightSkin;

        private static bool SameLook(Theme.GameLook? a, Theme.GameLook? b)
        {
            if (a == null || b == null) return a == null && b == null;
            return a.Value.Skin == b.Value.Skin && a.Value.Back == b.Value.Back && a.Value.Fore == b.Value.Fore && a.Value.Font == b.Value.Font;
        }

        /// <summary>Build the theme (fonts, textures, GUISkin) and map our shared style names onto it.</summary>
        public static void EnsureStyles()
        {
            var look = GameLook();
            if (Theme.Ready && WindowStyle != null && SameLook(look, built)) return;
            Theme.Reset();
            Theme.Build(look);
            built = look;
            Thumbnails.Clear(); // their background is the tile colour
            WindowStyle = Theme.Window;
            Header = Theme.Header;
            Small = Theme.Small;
            Wrap = Theme.Wrap;
            RichLabel = Theme.Rich;
            BoxStyle = Theme.Card;
            Pill = Theme.Pill;
            ToastStyle = Theme.Toast;
            SelectedButton = Theme.ButtonOn;
        }

        public static bool ToggleButton(bool on, string label, params GUILayoutOption[] opts)
        {
            return GUILayout.Button(label, on ? SelectedButton : GUI.skin.button, opts);
        }

        /// <summary>Primary (accent) button.</summary>
        public static bool PrimaryButton(string label, params GUILayoutOption[] opts) => GUILayout.Button(label, NativePanel.Now != null ? GUI.skin.button : SelectedButton, opts);

        /// <summary>Button that turns red on hover, for destructive actions.</summary>
        public static bool DangerButton(string label, params GUILayoutOption[] opts)
        {
            var prev = GUI.contentColor;
            GUI.contentColor = Theme.Danger;
            bool r = GUILayout.Button(label, opts);
            GUI.contentColor = prev;
            return r;
        }

        public static string TextField(string id, string value, params GUILayoutOption[] opts)
        {
            GUI.SetNextControlName("BUM_" + id);
            return GUILayout.TextField(value ?? "", opts);
        }

        public static string LabeledText(string label, string id, string value, float labelWidth = 110)
        {
            GUILayout.BeginHorizontal();
            GUILayout.Label(L.T(label), GUILayout.Width(labelWidth));
            value = TextField(id, value);
            GUILayout.EndHorizontal();
            return value;
        }

        private static readonly Dictionary<string, string> numericBuffers = new Dictionary<string, string>();

        public static float FloatField(string label, string id, float value, float labelWidth = 110)
        {
            GUILayout.BeginHorizontal();
            if (!string.IsNullOrEmpty(label)) GUILayout.Label(L.T(label), GUILayout.Width(labelWidth));
            string key = "BUM_" + id;
            bool focused = GUI.GetNameOfFocusedControl() == key;
            if (!focused || !numericBuffers.TryGetValue(key, out var buf))
                buf = value.ToString("0.###", CultureInfo.InvariantCulture);
            GUI.SetNextControlName(key);
            buf = GUILayout.TextField(buf);
            numericBuffers[key] = buf;
            if (float.TryParse(buf, NumberStyles.Float, CultureInfo.InvariantCulture, out var parsed)) value = parsed;
            GUILayout.EndHorizontal();
            return value;
        }

        public static int IntField(string label, string id, int value, float labelWidth = 110)
        {
            GUILayout.BeginHorizontal();
            if (!string.IsNullOrEmpty(label)) GUILayout.Label(L.T(label), GUILayout.Width(labelWidth));
            string key = "BUM_" + id;
            bool focused = GUI.GetNameOfFocusedControl() == key;
            if (!focused || !numericBuffers.TryGetValue(key, out var buf))
                buf = value.ToString(CultureInfo.InvariantCulture);
            GUI.SetNextControlName(key);
            buf = GUILayout.TextField(buf);
            numericBuffers[key] = buf;
            if (int.TryParse(buf, NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed)) value = parsed;
            GUILayout.EndHorizontal();
            return value;
        }

        public static float Slider(string label, float value, float min, float max, string fmt = "0.##", float labelWidth = 110)
        {
            GUILayout.BeginHorizontal();
            GUILayout.Label(L.T(label), GUILayout.Width(labelWidth));
            value = GUILayout.HorizontalSlider(value, min, max, GUILayout.MinWidth(80));
            GUILayout.Label(value.ToString(fmt, CultureInfo.InvariantCulture), GUILayout.Width(48));
            GUILayout.EndHorizontal();
            return value;
        }

        /// <summary>Enter was pressed in this field. Ask before drawing the field.</summary>
        public static bool Enter(string id)
        {
            if (NativePanel.Now != null) return NativePanel.Now.TakeSubmitted("BUM_" + id);
            var e = Event.current;
            if (e.type != EventType.KeyDown || (e.keyCode != KeyCode.Return && e.keyCode != KeyCode.KeypadEnter) || GUI.GetNameOfFocusedControl() != "BUM_" + id) return false;
            e.Use();
            return true;
        }

        /// <summary>True once per frame, before anything is drawn. Lists may only change then.</summary>
        public static bool NewFrame => NativePanel.Now != null || Event.current.type == EventType.Layout;

        /// <summary>Joined buttons where one is on. Returns the chosen index.</summary>
        public static int Segment(int selected, string[] labels, float width = 0)
        {
            if (NativePanel.Now != null) width = 0; // the row fills the panel
            GUILayout.BeginHorizontal(GUILayout.ExpandWidth(NativePanel.Now != null));
            for (int i = 0; i < labels.Length; i++)
            {
                var style = i == selected ? Theme.SegmentOn : Theme.Segment;
                if (width > 0 ? GUILayout.Button(L.T(labels[i]), style, GUILayout.Width(width)) : GUILayout.Button(L.T(labels[i]), style)) selected = i;
            }
            GUILayout.EndHorizontal();
            return selected;
        }

        /// <summary>Number field that only reports a new value on Enter or when you click away.</summary>
        public static bool CommitFloat(string id, ref float value, params GUILayoutOption[] opts)
        {
            string key = "BUM_" + id;
            bool focused = GUI.GetNameOfFocusedControl() == key;
            bool enter = Enter(id);
            string shown = value.ToString("0.###", CultureInfo.InvariantCulture);
            bool editing = numericBuffers.TryGetValue(key, out var buf);
            if (!editing) buf = shown;
            GUI.SetNextControlName(key);
            string text = GUILayout.TextField(buf, opts);
            if (text != buf) { numericBuffers[key] = text; return false; }
            if (!editing || (focused && !enter) || (!enter && Event.current.type != EventType.Repaint)) return false;
            numericBuffers.Remove(key);
            if (enter) GUIUtility.keyboardControl = 0;
            if (buf == shown || !float.TryParse(buf.Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out var v) || float.IsInfinity(v) || float.IsNaN(v)) return false;
            value = v;
            return true;
        }

        public static void Section(string title) => Theme.SectionHeader(L.T(title));

        public static void Hint(string text) => GUILayout.Label(L.T(text), Small);

        public static void Separator()
        {
            GUILayout.Space(3);
            var r = GUILayoutUtility.GetRect(1, 1, GUILayout.ExpandWidth(true));
            if (Event.current.type == EventType.Repaint) GUI.DrawTexture(r, Theme.Line);
            GUILayout.Space(3);
        }

        // ---- Toasts --------------------------------------------------------------------------

        private struct ToastEntry
        {
            public string Text;
            public Color Color;
            public float Until;
        }

        private static readonly List<ToastEntry> toasts = new List<ToastEntry>();

        public static void Toast(string text, float seconds = 3f) => Toast(text, Theme.Accent, seconds);

        public static void Toast(string text, Color color, float seconds = 3f)
        {
            Bum.RunOnMainThread(() =>
            {
                toasts.Add(new ToastEntry { Text = text, Color = color, Until = Time.realtimeSinceStartup + seconds });
                if (toasts.Count > 6) toasts.RemoveAt(0);
            });
            Log.Info("Toast: " + text);
        }

        public static void Error(string text) => Toast(text, Theme.Danger, 5f);
        public static void Success(string text) => Toast(text, Theme.Success, 3f);

        internal static void DrawToasts()
        {
            float now = Time.realtimeSinceStartup;
            toasts.RemoveAll(t => t.Until < now);
            if (NativeUi.On)
            {
                if (Event.current.type != EventType.Repaint) return;
                for (int i = 0; i < toasts.Count; i++) NativeUi.Toast(i, toasts[toasts.Count - 1 - i].Text, toasts[toasts.Count - 1 - i].Color);
                NativeUi.HideToasts(toasts.Count);
                return;
            }
            float y = Screen.height / Scale - 90;
            for (int i = toasts.Count - 1; i >= 0; i--)
            {
                var t = toasts[i];
                var content = new GUIContent(t.Text);
                float w = Mathf.Min(520, ToastStyle.CalcSize(content).x + 8);
                float h = ToastStyle.CalcHeight(content, w);
                y -= h + 6;
                float alpha = Mathf.Clamp01((t.Until - now) / 0.4f);
                Theme.DrawToast(new Rect(14, y, w, h), content, t.Color, alpha);
            }
        }

        /// <summary>World-space label drawn via IMGUI (call from OnOverlayGUI).</summary>
        public static bool WorldLabel(Vector3 world, string text, Color color, float maxDistance = 2000f)
        {
            var cam = SDG.Unturned.MainCamera.instance;
            if (cam == null) return false;
            var sp = cam.WorldToScreenPoint(world);
            if (sp.z <= 0 || sp.z > maxDistance) return false;
            var p = new Vector2(sp.x / Scale, (Screen.height - sp.y) / Scale);
            var content = new GUIContent(text);
            var style = Theme.WorldLabel;
            var size = style.CalcSize(content);
            var r = new Rect(p.x - size.x / 2, p.y - size.y, size.x, size.y);
            // Don't draw world labels over our own windows.
            foreach (var w in LastFrameRects)
                if (w.Overlaps(r)) return false;
            var prevColor = GUI.contentColor;
            GUI.contentColor = color;
            GUI.Label(r, content, style);
            GUI.contentColor = prevColor;
            return true;
        }

        public static string FormatVec(Vector3 v) => $"{v.x:0.#}, {v.y:0.#}, {v.z:0.#}";

        /// <summary>Text typed by someone else, with formatting tags made harmless.</summary>
        public static string Plain(string t) => t?.Replace("<", "‹").Replace(">", "›") ?? "";

        public static string ColorHex(Color c) => ColorUtility.ToHtmlStringRGB(c);
    }
}
