using System;
using System.Collections.Generic;
using System.Linq;
using SDG.Unturned;
using UnityEngine;
using Kind = BetterUnturnedMaps.UI.NativeControl.Kind;

namespace BetterUnturnedMaps.UI
{
    /// <summary>
    /// Shows a tool's window with the game's own buttons, fields and lists. The tool draws itself with the same calls
    /// as in the BUM style (see NativeCalls.cs). They are collected here, laid out, and turned into game controls.
    /// </summary>
    internal sealed class NativePanel
    {
        private const float RowHeight = 30f, Gap = 5f, BarWidth = 30f, Padding = 5f;

        /// <summary>The panel that is collecting calls right now, or null when the calls should go to Unity.</summary>
        public static NativePanel Now;
        internal static NativeControl LastTyped;

        private enum What { Vertical, Horizontal, Scroll, Control, Space, Flexible, Reserved }

        private sealed class Item
        {
            public What What;
            public NativeControl Control, Extra; // Extra: label of a toggle, highlight of a button, card of a group
            public Area Area;
            public string Text;
            public GUIStyle Measure;
            public float Width, Height, MinWidth, MaxWidth; // 0 = free
            public bool? Expand;
            public bool Card;
            public Rect Rect;
            public float Given;
            public readonly List<Item> Children = new List<Item>();
            // Text sizes are remembered, measuring is the slow part.
            public string MeasuredText;
            public GUIStyle MeasuredWith;
            public float MeasuredFor = -1f, MeasuredHeight, TextWidth;

            public bool Is(Kind k) => What == What.Control && Control.Type == k;
        }

        /// <summary>A place controls live in: the panel itself or a list inside it.</summary>
        private sealed class Area
        {
            public ISleekScrollView View;
            public NativeControl Control;
            public readonly ISleekElement[] Layers = new ISleekElement[4];
            public readonly List<NativeControl>[] Controls = new List<NativeControl>[9];
            public readonly int[] Next = new int[9];
            public readonly Dictionary<string, NativeControl> Fields = new Dictionary<string, NativeControl>();
            public int UnnamedFields;
            public readonly List<Area> Lists = new List<Area>();
            public int NextList;
            public Vector2 Size, Position;
            public bool ToTop, ToBottom;
        }

        private readonly ISleekElement root;
        private readonly ISleekButton title;
        private readonly Area main;
        private readonly List<Item> items = new List<Item>();
        private readonly Stack<Item> open = new Stack<Item>();
        private readonly Stack<Area> areas = new Stack<Area>();
        private int next, lastCount;
        private Item last;
        private string nextName, focused = "", wantFocus;
        private Rect bounds;
        private float limit;
        private static GUIStyle normal, boldStyle;

        public bool Enabled = true;
        public Color Color = Color.white, Content = Color.white;
        public bool CloseClicked, SideClicked;
        public Rect Bounds => bounds;

        private Area Here => areas.Peek();

        public NativePanel(SleekWindow window)
        {
            root = Glazier.Get().CreateFrame();
            window.AddChild(root);
            // Like the game's own screens there is no sheet behind the controls. In the editor this one can't be seen,
            // it only stops a click between two buttons from reaching the map.
            var back = Glazier.Get().CreateBox();
            back.SizeScale_X = 1f;
            back.SizeScale_Y = 1f;
            if (Level.isEditor) back.BackgroundColor = new SleekColor(ESleekTint.BACKGROUND, 0f);
            root.AddChild(back);
            title = Glazier.Get().CreateButton();
            title.SizeScale_X = 1f;
            title.SizeOffset_X = -RowHeight;
            title.SizeOffset_Y = RowHeight;
            title.FontSize = ESleekFontSize.Medium;
            title.OnClicked += _ => SideClicked = true;
            root.AddChild(title);
            var close = Glazier.Get().CreateButton();
            close.PositionScale_X = 1f;
            close.PositionOffset_X = -RowHeight;
            close.SizeOffset_X = RowHeight;
            close.SizeOffset_Y = RowHeight;
            close.Text = "X";
            close.OnClicked += _ => CloseClicked = true;
            root.AddChild(close);
            main = NewArea();
            root.AddChild(main.Control.Element);
        }

        public void Remove(SleekWindow window) => window.RemoveChild(root);

        private static Area NewArea()
        {
            var a = new Area { Control = new NativeControl(Kind.Scroll) };
            a.View = (ISleekScrollView)a.Control.Element;
            for (int i = 0; i < a.Layers.Length; i++)
            {
                var f = a.Layers[i] = Glazier.Get().CreateFrame();
                f.SizeScale_X = 1f;
                f.SizeScale_Y = 1f;
                a.View.AddChild(f);
            }
            return a;
        }

        public void SetTitle(string text, string tooltip)
        {
            if (title.Text != text) title.Text = text;
            if (title.TooltipText != tooltip) title.TooltipText = tooltip;
        }

        /// <summary>Collect the calls, lay them out and update the controls.</summary>
        public void Draw(Rect where, Action content)
        {
            limit = where.height - RowHeight - Gap - Padding;
            Resize(new Rect(where.x, where.y, where.width, bounds.height > 0f ? Mathf.Min(bounds.height, where.height) : where.height));
            Pass(content);
            // Rects handed out come from the pass before, so a changed page gets a second one.
            if (next != lastCount) Pass(content);
            lastCount = next;
            Resize(new Rect(where.x, where.y, where.width, Mathf.Min(where.height, RowHeight + Gap + Padding + main.Size.y)));
        }

        /// <summary>Only as tall as what is in it.</summary>
        private void Resize(Rect r)
        {
            if (r == bounds) return;
            bounds = r;
            root.PositionOffset_X = r.x;
            root.PositionOffset_Y = r.y;
            root.SizeOffset_X = r.width;
            root.SizeOffset_Y = r.height;
            main.Control.Place(new Rect(Padding, RowHeight + Gap, r.width - Padding * 2f, r.height - RowHeight - Gap - Padding));
        }

        private void Pass(Action content)
        {
            next = 0;
            open.Clear();
            areas.Clear();
            Enabled = true;
            Color = Content = Color.white;
            nextName = null;
            last = null;
            focused = FocusedName(main) ?? "";
            Begin(main);
            areas.Push(main);
            var page = Add(What.Vertical);
            open.Push(page);
            Now = this;
            try { content(); }
            finally { Now = null; }
            float width = Mathf.Floor(main.Control.Rect.width - BarWidth);
            float height = Arrange(page, 0f, 0f, width);
            // A long list gives up height before the whole page has to scroll.
            float spare = limit - height;
            if (spare < 0f)
            {
                Item list = null;
                foreach (var c in page.Children)
                    if (c.What == What.Scroll && (list == null || c.Height > list.Height)) list = c;
                if (list != null && list.Height > 150f)
                {
                    list.Height = Mathf.Max(150f, list.Height + spare);
                    height = Arrange(page, 0f, 0f, width);
                }
            }
            End(main, new Vector2(width, height));
            if (wantFocus == null) return;
            if (Find(main, wantFocus) is NativeControl f) ((ISleekField)f.Element).FocusControl();
            wantFocus = null;
        }

        private static string FocusedName(Area a)
        {
            foreach (var f in a.Fields)
                if (f.Value.Used && f.Value.Focused) return f.Key;
            foreach (var l in a.Lists)
                if (FocusedName(l) is string s) return s;
            return null;
        }

        private static NativeControl Find(Area a, string name)
        {
            if (a.Fields.TryGetValue(name, out var f)) return f;
            foreach (var l in a.Lists)
                if (Find(l, name) is NativeControl c) return c;
            return null;
        }

        private static void Begin(Area a)
        {
            Array.Clear(a.Next, 0, a.Next.Length);
            a.NextList = 0;
            a.UnnamedFields = 0;
            float hidden = a.Size.y - a.Control.Rect.height;
            a.Position.y = hidden > 0f ? a.View.NormalizedVerticalPosition * hidden : 0f;
            foreach (var f in a.Fields.Values) f.Used = false;
        }

        private static void End(Area a, Vector2 size)
        {
            if (a.Size != size)
            {
                a.Size = size;
                a.View.ContentSizeOffset = size;
            }
            for (int k = 0; k < a.Controls.Length; k++)
                if (a.Controls[k] != null)
                    for (int i = a.Next[k]; i < a.Controls[k].Count; i++) a.Controls[k][i].Show(false);
            foreach (var f in a.Fields.Values) f.Show(f.Used);
            for (int i = a.NextList; i < a.Lists.Count; i++) a.Lists[i].Control.Show(false);
            if (a.ToBottom) a.View.ScrollToBottom();
            else if (a.ToTop) a.View.ScrollToTop();
            a.ToBottom = a.ToTop = false;
        }

        // ---- Collecting ----------------------------------------------------------------------

        private Item Add(What what, GUILayoutOption[] options = null)
        {
            if (next == items.Count) items.Add(new Item());
            var i = items[next++];
            i.What = what;
            i.Control = i.Extra = null;
            i.Area = null;
            i.Text = null;
            i.Measure = null;
            i.Width = i.Height = i.MinWidth = i.MaxWidth = 0f;
            i.Expand = null;
            i.Card = false;
            i.Children.Clear();
            if (options != null)
                foreach (var o in options) LayoutOptions.Read(o, ref i.Width, ref i.Height, ref i.MinWidth, ref i.MaxWidth, ref i.Expand);
            if (open.Count > 0) open.Peek().Children.Add(i);
            return last = i;
        }

        private NativeControl Get(Kind kind)
        {
            int k = (int)kind;
            var list = Here.Controls[k] ?? (Here.Controls[k] = new List<NativeControl>());
            if (Here.Next[k] == list.Count) list.Add(Attach(new NativeControl(kind)));
            var c = list[Here.Next[k]++];
            c.Show(true);
            c.SetEnabled(Enabled);
            return c;
        }

        // Boxes lie at the back, then buttons, then pictures, then text, however late each was made.
        private NativeControl Attach(NativeControl c)
        {
            Here.Layers[c.Type == Kind.Box || c.Type == Kind.Glow ? 0 : c.Type == Kind.Image ? 2 : c.Type == Kind.Label ? 3 : 1].AddChild(c.Element);
            return c;
        }

        private Color? TextTint(GUIStyle style)
        {
            if (Content != Color.white) return Content;
            bool faint = style != null && (style == Theme.Small || style == Theme.Muted || style == Theme.Center);
            if (!faint && Color == Color.white) return null;
            Color font = new SleekColor(ESleekTint.FONT);
            if (faint && !Level.isEditor) font.a = 0.7f; // too weak on top of the world
            return font * Color;
        }

        private static GUIStyle MeasureWith(bool isBold)
        {
            if (normal == null)
            {
                normal = new GUIStyle { font = Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf"), fontSize = 12, wordWrap = true, richText = true };
                boldStyle = new GUIStyle(normal) { fontStyle = FontStyle.Bold };
            }
            return isBold ? boldStyle : normal;
        }

        private bool ButtonIn(string text, GUIStyle style, out NativeControl c, out NativeControl glow)
        {
            c = Get(Kind.Button);
            // The list may have changed since the click, so the button has to be the same one still.
            bool hit = c.Clicked && c.ClickedText == text;
            c.Clicked = false;
            c.SetText(text);
            c.SetTextStyle(TextAnchor.MiddleCenter, false, TextTint(null));
            glow = null;
            if (style != null && (style == Theme.ButtonOn || style == Theme.SegmentOn || style == Theme.TileOn))
            {
                // The dark buttons are see-through, so light them from behind. The light ones are not.
                glow = Get(SleekCustomization.darkTheme ? Kind.Glow : Kind.Image);
                glow.SetImage(Theme.White, SleekCustomization.darkTheme ? new Color(1f, 1f, 1f, 0.4f) : new Color(0f, 0f, 0f, 0.2f));
            }
            return hit && Enabled;
        }

        public bool Button(string text, GUIStyle style, GUILayoutOption[] options)
        {
            var i = Add(What.Control, options);
            i.Text = text ?? "";
            i.Measure = MeasureWith(false);
            return ButtonIn(i.Text, style, out i.Control, out i.Extra);
        }

        public bool Button(Rect r, string text, GUIStyle style)
        {
            bool hit = ButtonIn(text ?? "", style, out var c, out var glow);
            c.Place(r);
            glow?.Place(Inside(r));
            return hit;
        }

        public void Label(string text, GUIStyle style, GUILayoutOption[] options)
        {
            bool strong = style != null && (style.fontStyle == FontStyle.Bold || style == Theme.Header);
            var i = Add(What.Control, options);
            i.Text = text ?? "";
            i.Measure = MeasureWith(strong);
            // Long text gets a box behind it, like the map description in the game's menu.
            i.Control = Get(Level.isEditor && !strong && i.Text.Length > 60 && !open.Any(x => x.Card) ? Kind.Box : Kind.Label);
            if (i.Is(Kind.Label)) i.Control.SetOutlined(Level.isEditor);
            i.Control.SetText(i.Text);
            i.Control.SetTextStyle(style != null && style == Theme.Center ? TextAnchor.MiddleCenter : TextAnchor.MiddleLeft, strong, TextTint(style));
        }

        public void Label(Rect r, string text, GUIStyle style)
        {
            var c = Get(Kind.Label);
            c.SetOutlined(false);
            c.SetText(text);
            c.SetTextStyle(style != null && (style == Theme.TileName || style == Theme.Center) ? TextAnchor.MiddleCenter : TextAnchor.MiddleLeft, false, TextTint(style));
            // The game leaves room around text, so give it back here.
            c.Place(new Rect(r.x - 5f, r.y - 4f, r.width + 10f, r.height + 8f));
        }

        public void Heading(string text)
        {
            if (open.Peek().Children.Count > 0) Space(6f);
            Label(text, Theme.Header, null);
        }

        public void Box(Rect r, string text)
        {
            var c = Get(Kind.Box);
            c.SetText(text ?? "");
            c.SetTextStyle(TextAnchor.MiddleCenter, false, null);
            c.Place(r);
        }

        public void Image(Rect r, Texture t, Color? tint = null)
        {
            var c = Get(Kind.Image);
            c.SetImage(t, tint ?? Color);
            c.Place(r);
        }

        public bool Toggle(bool value, string text, GUILayoutOption[] options)
        {
            var i = Add(What.Control, options);
            i.Text = text ?? "";
            i.Measure = MeasureWith(false);
            var c = i.Control = Get(Kind.Toggle);
            if (c.Switched.HasValue)
            {
                c.Remember(c.Switched.Value);
                if (Enabled) value = c.Switched.Value;
                c.Switched = null;
            }
            c.SetOn(value);
            i.Extra = Get(Kind.Label);
            i.Extra.SetOutlined(Level.isEditor);
            i.Extra.SetText(i.Text);
            i.Extra.SetTextStyle(TextAnchor.MiddleLeft, false, TextTint(null));
            return value;
        }

        public float Slider(float value, float min, float max, GUILayoutOption[] options)
        {
            var i = Add(What.Control, options);
            var c = i.Control = Get(Kind.Slider);
            if (c.Dragged.HasValue && Enabled)
            {
                value = Mathf.Lerp(min, max, c.Dragged.Value);
                c.Remember(c.Dragged.Value);
            }
            else c.SetValue(Mathf.InverseLerp(min, max, value));
            c.Dragged = null;
            return value;
        }

        public string Field(string value, bool lines, GUILayoutOption[] options)
        {
            var i = Add(What.Control, options);
            string name = nextName ?? "#" + Here.UnnamedFields++;
            nextName = null;
            if (!Here.Fields.TryGetValue(name, out var c))
            {
                Here.Fields[name] = c = Attach(new NativeControl(Kind.Field));
                if (lines) ((ISleekField)c.Element).IsMultiline = true;
            }
            i.Control = c;
            c.Used = true;
            c.Show(true);
            c.SetEnabled(Enabled);
            if (c.Typed != null)
            {
                value = c.Typed;
                c.Remember(value);
                c.Typed = null;
            }
            else c.SetText(value ?? "");
            c.SetTextStyle(lines ? TextAnchor.UpperLeft : TextAnchor.MiddleLeft, false, null);
            if (lines)
            {
                i.Text = value ?? "";
                i.Measure = MeasureWith(false);
            }
            return value;
        }

        public void Name(string name) => nextName = name;
        public string FocusedField => focused;

        public void Focus(string name)
        {
            if (name != null) wantFocus = name;
            else if (focused.Length > 0 && Find(main, focused) is NativeControl f) ((ISleekField)f.Element).ClearFocus();
        }

        /// <summary>Enter was pressed in this field.</summary>
        public bool TakeSubmitted(string name)
        {
            var f = Find(main, name);
            if (f == null || !f.Submitted) return false;
            f.Submitted = false;
            return true;
        }

        public void Space(float pixels) => Add(What.Space).Width = pixels;
        public void Flexible() => Add(What.Flexible);

        public void BeginGroup(bool horizontal, GUIStyle style, GUILayoutOption[] options)
        {
            var i = Add(horizontal ? What.Horizontal : What.Vertical, options);
            if (style != null && style == Theme.Card)
            {
                i.Card = true;
                i.Extra = Get(Kind.Box);
                i.Extra.SetText("");
            }
            open.Push(i);
        }

        public void EndGroup() => last = open.Pop();

        public Vector2 BeginScroll(Vector2 wanted, GUILayoutOption[] options)
        {
            var i = Add(What.Scroll, options);
            if (Here.NextList == Here.Lists.Count)
            {
                var made = NewArea();
                Attach(made.Control);
                Here.Lists.Add(made);
            }
            var a = Here.Lists[Here.NextList++];
            a.Control.Show(true);
            float before = a.Position.y;
            Begin(a);
            if (wanted.y > 1e6f) a.ToBottom = true;
            else if (wanted.y <= 0f && before > 0f)
            {
                a.ToTop = true;
                a.Position.y = 0f;
            }
            i.Area = a;
            i.Control = a.Control;
            open.Push(i);
            areas.Push(a);
            return a.Position;
        }

        public void EndScroll()
        {
            last = open.Pop();
            areas.Pop();
        }

        public Rect Reserve(float width, float height, GUILayoutOption[] options)
        {
            var i = Add(What.Reserved, options);
            i.MinWidth = width;
            i.Height = height;
            return i.Rect;
        }

        public Rect LastRect => last?.Rect ?? default;

        // ---- Layout --------------------------------------------------------------------------

        private static float TextWidth(Item i)
        {
            if (i.Measure == null || string.IsNullOrEmpty(i.Text)) return 0f;
            if (i.MeasuredText != i.Text || i.MeasuredWith != i.Measure)
            {
                i.MeasuredText = i.Text;
                i.MeasuredWith = i.Measure;
                i.MeasuredFor = -1f;
                i.Measure.CalcMinMaxWidth(new GUIContent(i.Text), out _, out float w);
                // Outlined letters stand further apart.
                bool outlined = Level.isEditor && (i.Is(Kind.Label) || i.Is(Kind.Toggle));
                i.TextWidth = Mathf.Ceil(w * 1.04f + (outlined ? i.Text.Length * 1.25f : 0f)) + 12f;
            }
            return i.TextWidth;
        }

        private static float TextHeight(Item i, float width)
        {
            if (TextWidth(i) <= width + 8f && (i.Text == null || i.Text.IndexOf('\n') < 0)) return 0f;
            if (i.MeasuredFor != width)
            {
                i.MeasuredFor = width;
                i.MeasuredHeight = Mathf.Ceil(i.Measure.CalcHeight(new GUIContent(i.Text), Mathf.Max(10f, (width - 12f) / 1.04f)) * 1.08f) + 12f;
            }
            return i.MeasuredHeight;
        }

        private static float Wanted(Item i)
        {
            // Our widths were made for a smaller font, so never cut the text of a button or a checkbox.
            if (i.Width > 0f) return i.Is(Kind.Toggle) ? Mathf.Max(i.Width, RowHeight + TextWidth(i)) : i.Is(Kind.Button) || (i.Is(Kind.Label) && TextWidth(i) < i.Width * 1.4f) ? Mathf.Max(i.Width, TextWidth(i)) : i.Width;
            float w = 0f;
            switch (i.What)
            {
                case What.Space:
                case What.Flexible: return 0f;
                case What.Reserved: return i.MinWidth;
                case What.Scroll: return 150f;
                case What.Vertical:
                    foreach (var c in i.Children) w = Mathf.Max(w, Wanted(c));
                    break;
                case What.Horizontal:
                    foreach (var c in i.Children) w += Wanted(c) + Gap;
                    break;
                default:
                    w = i.Is(Kind.Toggle) ? RowHeight + TextWidth(i) : i.Is(Kind.Field) ? 60f : i.Is(Kind.Slider) ? 80f : TextWidth(i);
                    break;
            }
            if (i.Card) w += Padding * 2f;
            if (i.MinWidth > 0f) w = Mathf.Max(w, i.MinWidth);
            if (i.MaxWidth > 0f) w = Mathf.Min(w, i.MaxWidth);
            return w;
        }

        /// <summary>Place an item and everything in it. Returns its height.</summary>
        private static float Arrange(Item i, float x, float y, float width)
        {
            float h = 0f, pad = i.Card ? Padding : 0f;
            switch (i.What)
            {
                case What.Space:
                case What.Flexible: break;
                case What.Reserved: h = i.Height; break;
                case What.Vertical: h = Column(i, x + pad, y + pad, width - pad * 2f) + pad * 2f; break;
                case What.Horizontal: h = Row(i, x + pad, y + pad, width - pad * 2f) + pad * 2f; break;
                case What.Scroll:
                    float inner = Mathf.Floor(width - BarWidth);
                    float content = Column(i, 0f, 0f, inner);
                    h = i.Height > 0f ? i.Height : Mathf.Min(content, 200f);
                    End(i.Area, new Vector2(inner, content));
                    break;
                default:
                    if (i.Is(Kind.Slider)) h = RowHeight;
                    else if (i.Is(Kind.Toggle)) h = Mathf.Max(RowHeight, TextHeight(i, width - RowHeight));
                    else if (i.Is(Kind.Field)) h = i.Measure == null ? RowHeight : Mathf.Max(70f, TextHeight(i, width) + 10f);
                    else h = Mathf.Max(i.Is(Kind.Label) ? 24f : RowHeight, TextHeight(i, width));
                    h = Mathf.Max(h, i.Height);
                    break;
            }
            Put(i, new Rect(x, y, width, h));
            return h;
        }

        private static Rect Inside(Rect r) => new Rect(r.x + 2f, r.y + 2f, r.width - 4f, r.height - 4f);

        private static void Put(Item i, Rect r)
        {
            i.Rect = r;
            if (i.Is(Kind.Toggle))
            {
                i.Control.Place(new Rect(r.x, r.y + Mathf.Floor((r.height - RowHeight) / 2f), RowHeight, RowHeight));
                i.Extra.Place(new Rect(r.x + RowHeight, r.y, r.width - RowHeight, r.height));
                return;
            }
            i.Control?.Place(i.Is(Kind.Slider) ? new Rect(r.x, r.y + Mathf.Floor((r.height - 20f) / 2f), r.width, 20f) : r);
            i.Extra?.Place(i.Is(Kind.Button) ? Inside(r) : r);
        }

        private static float Column(Item parent, float x, float y, float width)
        {
            float at = y;
            bool first = true;
            foreach (var c in parent.Children)
            {
                if (c.What == What.Space) { at += c.Width; continue; }
                if (!first) at += Gap;
                first = false;
                bool own = c.Width > 0f || c.Expand == false || c.MaxWidth > 0f;
                at += Arrange(c, x, at, own ? Mathf.Min(Wanted(c), width) : width);
            }
            return at - y;
        }

        private static float Row(Item parent, float x, float y, float width)
        {
            var all = parent.Children;
            float at = y;
            for (int from = 0; from < all.Count;)
            {
                // Whatever does not fit goes on the next line.
                float sum = 0f;
                int to = from, flexible = 0, growing = 0;
                for (; to < all.Count; to++)
                {
                    var c = all[to];
                    float w = c.Given = Wanted(c);
                    bool text = c.What == What.Vertical || c.Is(Kind.Label);
                    if (to > from && sum + Gap + (text ? Mathf.Min(w, 90f) : w) > width) break;
                    sum += w + (to > from ? Gap : 0f);
                    if (c.What == What.Flexible) flexible++;
                    else if (Grows(c)) growing++;
                }
                float spare = width - sum;
                if (spare < 0f)
                {
                    float soft = 0f;
                    for (int k = from; k < to; k++)
                        if (Grows(all[k]) && all[k].Given > 60f) soft += all[k].Given - 60f;
                    float cut = soft > 0f ? Mathf.Min(1f, -spare / soft) : 0f;
                    for (int k = from; k < to; k++)
                        if (Grows(all[k]) && all[k].Given > 60f) all[k].Given -= (all[k].Given - 60f) * cut;
                }
                else if (flexible + growing > 0)
                {
                    float share = spare / (flexible > 0 ? flexible : growing);
                    for (int k = from; k < to; k++)
                        if (flexible > 0 ? all[k].What == What.Flexible : Grows(all[k])) all[k].Given += share;
                }
                float left = x, tall = 0f;
                for (int k = from; k < to; k++)
                {
                    tall = Mathf.Max(tall, Arrange(all[k], left, at, Mathf.Floor(all[k].Given)));
                    left += all[k].Given + Gap;
                }
                for (int k = from; k < to; k++)
                {
                    var c = all[k];
                    if (c.Rect.height >= tall) continue;
                    if (c.What == What.Horizontal) Lower(c, Mathf.Floor((tall - c.Rect.height) / 2f));
                    if (c.What != What.Control) continue;
                    bool stretch = c.Is(Kind.Label) || c.Is(Kind.Toggle) || c.Is(Kind.Slider);
                    Put(c, stretch ? new Rect(c.Rect.x, at, c.Rect.width, tall) : new Rect(c.Rect.x, at + Mathf.Floor((tall - c.Rect.height) / 2f), c.Rect.width, c.Rect.height));
                }
                at += tall;
                from = to;
                if (from < all.Count) at += Gap;
            }
            return at - y;
        }

        private static void Lower(Item i, float by)
        {
            var r = i.Rect;
            Put(i, new Rect(r.x, r.y + by, r.width, r.height));
            if (i.What == What.Horizontal || i.What == What.Vertical)
                foreach (var c in i.Children) Lower(c, by);
        }

        private static bool Grows(Item c) => c.What != What.Space && c.What != What.Flexible && c.Width <= 0f && c.Expand != false && c.MaxWidth <= 0f;
    }
}
