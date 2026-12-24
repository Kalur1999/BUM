using System.Collections.Generic;
using BetterUnturnedMaps.UI;
using UnityEngine;

// Our tools are written with Unity's GUI calls. These classes stand in front of Unity's: while a tool is shown in the
// Unturned style the calls make the game's own controls, otherwise they go straight on to Unity.
namespace BetterUnturnedMaps
{
    /// <summary>Remembers what each layout option means, because Unity does not let anyone read them.</summary>
    internal static class LayoutOptions
    {
        private static readonly Dictionary<GUILayoutOption, KeyValuePair<char, float>> known = new Dictionary<GUILayoutOption, KeyValuePair<char, float>>();
        private static readonly Dictionary<KeyValuePair<char, float>, GUILayoutOption> made = new Dictionary<KeyValuePair<char, float>, GUILayoutOption>();

        public static GUILayoutOption Make(char kind, float value)
        {
            var key = new KeyValuePair<char, float>(kind, value);
            if (made.TryGetValue(key, out var option)) return option;
            if (made.Count > 2000)
            {
                made.Clear();
                known.Clear();
            }
            switch (kind)
            {
                case 'w': option = UnityEngine.GUILayout.Width(value); break;
                case 'h': option = UnityEngine.GUILayout.Height(value); break;
                case 'm': option = UnityEngine.GUILayout.MinWidth(value); break;
                case 'M': option = UnityEngine.GUILayout.MaxWidth(value); break;
                default: option = UnityEngine.GUILayout.ExpandWidth(value > 0f); break;
            }
            known[option] = key;
            return made[key] = option;
        }

        public static void Read(GUILayoutOption option, ref float width, ref float height, ref float min, ref float max, ref bool? expand)
        {
            if (!known.TryGetValue(option, out var o)) return;
            switch (o.Key)
            {
                case 'w': width = o.Value; break;
                case 'h': height = o.Value; break;
                case 'm': min = o.Value; break;
                case 'M': max = o.Value; break;
                default: expand = o.Value > 0f; break;
            }
        }
    }

    internal class GUILayout : UnityEngine.GUILayout
    {
        private static NativePanel P => NativePanel.Now;

        public new static GUILayoutOption Width(float v) => LayoutOptions.Make('w', v);
        public new static GUILayoutOption Height(float v) => LayoutOptions.Make('h', v);
        public new static GUILayoutOption MinWidth(float v) => LayoutOptions.Make('m', v);
        public new static GUILayoutOption MaxWidth(float v) => LayoutOptions.Make('M', v);
        public new static GUILayoutOption ExpandWidth(bool v) => LayoutOptions.Make('e', v ? 1f : 0f);

        public new static bool Button(string text, params GUILayoutOption[] o) => P != null ? P.Button(text, null, o) : UnityEngine.GUILayout.Button(text, o);
        public new static bool Button(string text, GUIStyle s, params GUILayoutOption[] o) => P != null ? P.Button(text, s, o) : UnityEngine.GUILayout.Button(text, s, o);

        public new static void Label(string text, params GUILayoutOption[] o)
        {
            if (P != null) P.Label(text, null, o); else UnityEngine.GUILayout.Label(text, o);
        }

        public new static void Label(string text, GUIStyle s, params GUILayoutOption[] o)
        {
            if (P != null) P.Label(text, s, o); else UnityEngine.GUILayout.Label(text, s, o);
        }

        public new static bool Toggle(bool on, string text, params GUILayoutOption[] o) => P != null ? P.Toggle(on, text, o) : UnityEngine.GUILayout.Toggle(on, text, o);
        public new static float HorizontalSlider(float v, float min, float max, params GUILayoutOption[] o) => P != null ? P.Slider(v, min, max, o) : UnityEngine.GUILayout.HorizontalSlider(v, min, max, o);
        public new static string TextField(string text, params GUILayoutOption[] o) => P != null ? P.Field(text, false, o) : UnityEngine.GUILayout.TextField(text, o);
        public new static string TextArea(string text, params GUILayoutOption[] o) => P != null ? P.Field(text, true, o) : UnityEngine.GUILayout.TextArea(text, o);

        public new static void Space(float pixels)
        {
            if (P != null) P.Space(pixels); else UnityEngine.GUILayout.Space(pixels);
        }

        public new static void FlexibleSpace()
        {
            if (P != null) P.Flexible(); else UnityEngine.GUILayout.FlexibleSpace();
        }

        public new static void BeginHorizontal(params GUILayoutOption[] o)
        {
            if (P != null) P.BeginGroup(true, null, o); else UnityEngine.GUILayout.BeginHorizontal(o);
        }

        public new static void BeginHorizontal(GUIStyle s, params GUILayoutOption[] o)
        {
            if (P != null) P.BeginGroup(true, s, o); else UnityEngine.GUILayout.BeginHorizontal(s, o);
        }

        public new static void EndHorizontal()
        {
            if (P != null) P.EndGroup(); else UnityEngine.GUILayout.EndHorizontal();
        }

        public new static void BeginVertical(params GUILayoutOption[] o)
        {
            if (P != null) P.BeginGroup(false, null, o); else UnityEngine.GUILayout.BeginVertical(o);
        }

        public new static void BeginVertical(GUIStyle s, params GUILayoutOption[] o)
        {
            if (P != null) P.BeginGroup(false, s, o); else UnityEngine.GUILayout.BeginVertical(s, o);
        }

        public new static void EndVertical()
        {
            if (P != null) P.EndGroup(); else UnityEngine.GUILayout.EndVertical();
        }

        public new static Vector2 BeginScrollView(Vector2 at, params GUILayoutOption[] o) => P != null ? P.BeginScroll(at, o) : UnityEngine.GUILayout.BeginScrollView(at, o);
        public new static Vector2 BeginScrollView(Vector2 at, GUIStyle s, params GUILayoutOption[] o) => P != null ? P.BeginScroll(at, o) : UnityEngine.GUILayout.BeginScrollView(at, s, o);

        public new static void EndScrollView()
        {
            if (P != null) P.EndScroll(); else UnityEngine.GUILayout.EndScrollView();
        }
    }

    internal class GUILayoutUtility : UnityEngine.GUILayoutUtility
    {
        public new static Rect GetRect(float w, float h, params GUILayoutOption[] o) => NativePanel.Now != null ? NativePanel.Now.Reserve(w, h, o) : UnityEngine.GUILayoutUtility.GetRect(w, h, o);
        public new static Rect GetLastRect() => NativePanel.Now != null ? NativePanel.Now.LastRect : UnityEngine.GUILayoutUtility.GetLastRect();
    }

    internal class GUI : UnityEngine.GUI
    {
        private static NativePanel P => NativePanel.Now;

        public new static bool enabled
        {
            get => P != null ? P.Enabled : UnityEngine.GUI.enabled;
            set { if (P != null) P.Enabled = value; else UnityEngine.GUI.enabled = value; }
        }

        public new static Color color
        {
            get => P != null ? P.Color : UnityEngine.GUI.color;
            set { if (P != null) P.Color = value; else UnityEngine.GUI.color = value; }
        }

        public new static Color contentColor
        {
            get => P != null ? P.Content : UnityEngine.GUI.contentColor;
            set { if (P != null) P.Content = value; else UnityEngine.GUI.contentColor = value; }
        }

        public new static bool Button(Rect r, string text) => P != null ? P.Button(r, text, null) : UnityEngine.GUI.Button(r, text);
        public new static bool Button(Rect r, string text, GUIStyle s) => P != null ? P.Button(r, text, s) : UnityEngine.GUI.Button(r, text, s);
        public new static bool Button(Rect r, GUIContent c) => P != null ? P.Button(r, c.text, null) : UnityEngine.GUI.Button(r, c);
        public new static bool Button(Rect r, GUIContent c, GUIStyle s) => P != null ? P.Button(r, c.text, s) : UnityEngine.GUI.Button(r, c, s);

        public new static void Label(Rect r, string text)
        {
            if (P != null) P.Label(r, text, null); else UnityEngine.GUI.Label(r, text);
        }

        public new static void Label(Rect r, string text, GUIStyle s)
        {
            if (P != null) P.Label(r, text, s); else UnityEngine.GUI.Label(r, text, s);
        }

        public new static void Label(Rect r, GUIContent c, GUIStyle s)
        {
            if (P != null) P.Label(r, c.text, s); else UnityEngine.GUI.Label(r, c, s);
        }

        public new static void Box(Rect r, string text)
        {
            if (P != null) P.Box(r, text); else UnityEngine.GUI.Box(r, text);
        }

        public new static void Box(Rect r, string text, GUIStyle s)
        {
            if (P == null) UnityEngine.GUI.Box(r, text, s);
            else if (s == Theme.Pill) P.Image(r, Theme.White, Theme.Accent); // a progress bar
            else P.Box(r, text);
        }

        public new static void Box(Rect r, GUIContent c, GUIStyle s)
        {
            if (P != null) P.Box(r, c.text); else UnityEngine.GUI.Box(r, c, s);
        }

        public new static void DrawTexture(Rect r, Texture t)
        {
            if (P != null) P.Image(r, t); else UnityEngine.GUI.DrawTexture(r, t);
        }

        public new static void DrawTexture(Rect r, Texture t, ScaleMode mode, bool blend)
        {
            if (P != null) P.Image(r, t); else UnityEngine.GUI.DrawTexture(r, t, mode, blend);
        }

        public new static void SetNextControlName(string name)
        {
            if (P != null) P.Name(name); else UnityEngine.GUI.SetNextControlName(name);
        }

        public new static string GetNameOfFocusedControl() => P != null ? P.FocusedField : UnityEngine.GUI.GetNameOfFocusedControl();

        public new static void FocusControl(string name)
        {
            if (P != null) P.Focus(name); else UnityEngine.GUI.FocusControl(name);
        }
    }
}
