using UnityEngine;

namespace BetterUnturnedMaps.UI
{
    /// <summary>
    /// Visual theme: palette, procedurally generated (anti-aliased, rounded) textures and a GUISkin that restyles
    /// every IMGUI control BUM draws. Depends only on UnityEngine so it can also run in a standalone preview.
    /// </summary>
    public static class Theme
    {
        // ---- Palette ----------------------------------------------------------------------------------
        public static readonly Color Bg = Hex("191B17");
        public static readonly Color TitleBg = Hex("21241E");
        public static readonly Color Surface = Hex("2C3028");
        public static readonly Color SurfaceHover = Hex("3A4034");
        public static readonly Color SurfaceActive = Hex("454C3E");
        public static readonly Color CardBg = Hex("21241E", 0.85f);
        public static readonly Color Border = Hex("383D32");
        public static readonly Color BorderStrong = Hex("4A5143");
        public static readonly Color FieldBg = Hex("10120E");
        public static readonly Color Text = Hex("F1F3EA");
        public static readonly Color TextMuted = Hex("ADB3A2");
        public static readonly Color TextDim = Hex("8A917F");
        public static readonly Color Accent = Hex("B8EF0B");
        public static readonly Color AccentHover = Hex("D0FB35");
        public static readonly Color AccentDim = Hex("8DB80A");
        public static readonly Color Ink = Hex("161C02");          // text on the accent colour
        public static readonly Color AxisX = Hex("F08D80"), AxisY = Hex("A3D977"), AxisZ = Hex("86B8F2");
        public static readonly Color Danger = Hex("EF7A68");
        public static readonly Color Success = Hex("7FD85A");
        public static readonly Color Warning = Hex("FFC24D");

        public const int Radius = 4;
        public const float TitleHeight = 38f;
        public const int BaseFontSize = 13;

        public static GUISkin Skin { get; private set; }
        public static Font Font { get; private set; }

        public static GUIStyle Window, TitleBar, Title, Close, Card, Header, Small, Wrap, Rich, Pill, PillMuted, Toast,
            ButtonOn, Segment, SegmentOn, Badge, TileName, Tile, TileOn, Center, ToolbarBar, ToolbarButton, ToolbarButtonOn, Brand, Kbd, WorldLabel, Muted;

        public static Texture2D White, Line, Dot, Grip, Clear;

        private static bool built;

        public static bool Ready => built && White != null && Skin != null;

        public static Color Hex(string hex, float alpha = 1f)
        {
            ColorUtility.TryParseHtmlString("#" + hex, out var c);
            c.a = alpha;
            return c;
        }

        // ---- Texture generation -----------------------------------------------------------------------

        private static Texture2D NewTex(int w, int h)
        {
            return new Texture2D(w, h, TextureFormat.RGBA32, false)
            {
                hideFlags = HideFlags.HideAndDontSave,
                wrapMode = TextureWrapMode.Clamp,
                filterMode = FilterMode.Bilinear,
            };
        }

        private static Texture2D Solid(Color c)
        {
            var t = NewTex(1, 1);
            t.filterMode = FilterMode.Point;
            t.SetPixel(0, 0, c);
            t.Apply();
            return t;
        }

        /// <summary>Signed distance from point (relative to box centre) to a rounded box.</summary>
        private static float SdRoundBox(float px, float py, float halfW, float halfH, float r)
        {
            float qx = Mathf.Abs(px) - (halfW - r), qy = Mathf.Abs(py) - (halfH - r);
            float ox = Mathf.Max(qx, 0f), oy = Mathf.Max(qy, 0f);
            return Mathf.Sqrt(ox * ox + oy * oy) + Mathf.Min(Mathf.Max(qx, qy), 0f) - r;
        }

        /// <summary>
        /// Anti-aliased rounded rectangle. The shape (boxW×boxH) is centred in a w×h texture so transparent
        /// margins can be used for things like thin slider tracks. topOnly rounds only the upper corners.
        /// </summary>
        private static Texture2D RoundRect(int w, int h, float r, Color fill, Color border, float borderWidth = 1f,
            float boxW = -1, float boxH = -1, bool topOnly = false)
        {
            if (boxW < 0) boxW = w;
            if (boxH < 0) boxH = h;
            var t = NewTex(w, h);
            var px = new Color[w * h];
            for (int y = 0; y < h; y++)
                for (int x = 0; x < w; x++)
                {
                    float cx = x + 0.5f - w / 2f, cy = y + 0.5f - h / 2f; // texture y is up
                    float rr = (topOnly && cy < 0f) ? 0f : r;
                    float d = SdRoundBox(cx, cy, boxW / 2f, boxH / 2f, rr);
                    float cov = Mathf.Clamp01(0.5f - d);
                    if (cov <= 0f)
                    {
                        px[y * w + x] = new Color(fill.r, fill.g, fill.b, 0f);
                        continue;
                    }
                    var c = fill;
                    if (borderWidth > 0f && border.a > 0f)
                    {
                        float inner = Mathf.Clamp01(0.5f - (d + borderWidth));
                        c = Color.Lerp(border, fill, inner);
                    }
                    c.a *= cov;
                    px[y * w + x] = c;
                }
            t.SetPixels(px);
            t.Apply();
            return t;
        }

        private static float DistToSegment(float px, float py, float ax, float ay, float bx, float by)
        {
            float vx = bx - ax, vy = by - ay;
            float t = Mathf.Clamp01(((px - ax) * vx + (py - ay) * vy) / (vx * vx + vy * vy));
            float dx = px - (ax + t * vx), dy = py - (ay + t * vy);
            return Mathf.Sqrt(dx * dx + dy * dy);
        }

        /// <summary>
        /// Checkbox texture: a 16×16 rounded box in the top-left of a 20×20 texture whose right/bottom 4px are
        /// transparent. The toggle style 9-slices it with border (16,2,16,2) so the stretched centre is empty
        /// and only the box is visible, at the left of the control.
        /// </summary>
        private static Texture2D CheckBox(Color fill, Color border, bool check)
        {
            const int s = 16, size = 20, wide = 24; // empty columns next to the box, or it smears into the label
            var box = RoundRect(s, s, 4f, fill, border, 1f);
            var src = box.GetPixels();
            UnityEngine.Object.Destroy(box);
            var t = NewTex(wide, size);
            var px = new Color[wide * size];
            for (int y = 0; y < s; y++)
                for (int x = 0; x < s; x++)
                {
                    var c = src[y * s + x];
                    if (check)
                    {
                        float fx = x + 0.5f, fy = y + 0.5f;
                        float d = Mathf.Min(DistToSegment(fx, fy, 4f, 8.3f, 6.8f, 5.3f), DistToSegment(fx, fy, 6.8f, 5.3f, 12f, 11f));
                        float cov = Mathf.Clamp01(1.35f - d);
                        if (cov > 0f) c = Color.Lerp(c, new Color(Ink.r, Ink.g, Ink.b, c.a), cov);
                    }
                    px[(y + (size - s)) * wide + x] = c; // texture y is up: put the box at the top
                }
            t.SetPixels(px);
            t.Apply();
            return t;
        }

        private static Texture2D GripTex()
        {
            const int s = 12;
            var t = NewTex(s, s);
            var px = new Color[s * s];
            var c = TextDim;
            // three dots along the bottom-right diagonal (texture y up)
            Vector2[] dots = { new Vector2(9.5f, 2.5f), new Vector2(5.5f, 2.5f), new Vector2(9.5f, 6.5f), new Vector2(1.5f, 2.5f), new Vector2(5.5f, 6.5f), new Vector2(9.5f, 10.5f) };
            for (int y = 0; y < s; y++)
                for (int x = 0; x < s; x++)
                {
                    float a = 0f;
                    foreach (var d in dots)
                    {
                        float dist = Vector2.Distance(new Vector2(x + 0.5f, y + 0.5f), d);
                        a = Mathf.Max(a, Mathf.Clamp01(1.4f - dist));
                    }
                    px[y * s + x] = new Color(c.r, c.g, c.b, a * 0.9f);
                }
            t.SetPixels(px);
            t.Apply();
            return t;
        }

        private static RectOffset Off(int all) => new RectOffset(all, all, all, all);

        private static void States(GUIStyle s, Texture2D normal, Texture2D hover, Texture2D active, Color text, Color hoverText, Color activeText)
        {
            s.normal.background = normal;
            s.hover.background = hover;
            s.active.background = active;
            s.focused.background = normal;
            s.onNormal.background = normal;
            s.onHover.background = hover;
            s.onActive.background = active;
            s.onFocused.background = normal;
            s.normal.textColor = text;
            s.focused.textColor = text;
            s.onNormal.textColor = text;
            s.onFocused.textColor = text;
            s.hover.textColor = hoverText;
            s.onHover.textColor = hoverText;
            s.active.textColor = activeText;
            s.onActive.textColor = activeText;
        }

        private static void TextColor(GUIStyle s, Color c)
        {
            s.normal.textColor = s.hover.textColor = s.active.textColor = s.focused.textColor = c;
            s.onNormal.textColor = s.onHover.textColor = s.onActive.textColor = s.onFocused.textColor = c;
        }

        // ---- Build ------------------------------------------------------------------------------------

        /// <summary>Create textures and styles. Must be called from OnGUI (needs GUI.skin).</summary>
        public static void Build()
        {
            if (Ready) return;
            built = true;

            try
            {
                Font = Font.CreateDynamicFontFromOSFont(new[] { "Segoe UI", "Segoe UI Symbol", "Arial" }, BaseFontSize);
            }
            catch
            {
                Font = null;
            }

            White = Solid(Color.white);
            Clear = Solid(new Color(0, 0, 0, 0));
            Line = Solid(Border);
            Dot = RoundRect(8, 8, 4f, Color.white, Color.clear, 0f);
            Grip = GripTex();

            int r = Radius;
            int sz = r * 2 + 4;
            var panel = RoundRect(sz + 4, sz + 4, r + 2, Bg, BorderStrong);
            var panelFocused = RoundRect(sz + 4, sz + 4, r + 2, Bg, BorderStrong);
            var titleBar = RoundRect(sz + 4, sz + 4, r + 1, TitleBg, Color.clear, 0f, topOnly: true);
            var card = RoundRect(sz, sz, r, CardBg, Border);
            var btn = RoundRect(sz, sz, r, Surface, Border);
            var btnHover = RoundRect(sz, sz, r, SurfaceHover, BorderStrong);
            var btnActive = RoundRect(sz, sz, r, SurfaceActive, Accent);
            var btnOn = RoundRect(sz, sz, r, Accent, AccentHover);
            var btnOnHover = RoundRect(sz, sz, r, AccentHover, AccentHover);
            var btnOnActive = RoundRect(sz, sz, r, AccentDim, Accent);
            var field = RoundRect(sz, sz, r - 1, FieldBg, Border);
            var fieldHover = RoundRect(sz, sz, r - 1, FieldBg, BorderStrong);
            var tileOn = RoundRect(sz, sz, r - 1, Surface, Accent, 1.6f);
            var fieldFocus = RoundRect(sz, sz, r - 1, FieldBg, Accent);
            var flatHover = RoundRect(sz, sz, r, SurfaceHover, Color.clear, 0f);
            var flatActive = RoundRect(sz, sz, r, SurfaceActive, Color.clear, 0f);
            var flatOn = RoundRect(sz, sz, r, Surface, Color.clear, 0f);
            var closeHover = RoundRect(sz, sz, r, Hex("B5402F"), Color.clear, 0f);
            var pill = RoundRect(20, 20, 10f, Accent, Color.clear, 0f);
            var pillMuted = RoundRect(20, 20, 10f, Hex("10120E", 0.88f), BorderStrong);
            var toast = RoundRect(sz + 4, sz + 4, r + 2, Bg, BorderStrong);
            var kbd = RoundRect(12, 12, 3f, Surface, BorderStrong);
            var sliderTrack = RoundRect(16, 14, 2f, SurfaceActive, Color.clear, 0f, boxW: 14, boxH: 4);
            var thumb = RoundRect(14, 14, 7f, Accent, AccentHover, 1.5f);
            var thumbHover = RoundRect(14, 14, 7f, AccentHover, Color.white, 1.5f);
            var scrollThumb = RoundRect(10, 16, 3f, SurfaceActive, Color.clear, 0f, boxW: 6, boxH: 16);
            var scrollThumbHover = RoundRect(10, 16, 3f, Hex("5C6452"), Color.clear, 0f, boxW: 6, boxH: 16);
            var hScrollThumb = RoundRect(16, 10, 3f, SurfaceActive, Color.clear, 0f, boxW: 16, boxH: 6);
            var toggleOff = CheckBox(FieldBg, BorderStrong, false);
            var toggleOffHover = CheckBox(FieldBg, Accent, false);
            var toggleOn = CheckBox(Accent, Accent, true);
            var toggleOnHover = CheckBox(AccentHover, AccentHover, true);

            var baseSkin = GUI.skin;
            var skin = ScriptableObject.Instantiate(baseSkin);
            skin.hideFlags = HideFlags.HideAndDontSave;
            skin.name = "BUM Theme";
            if (Font != null) skin.font = Font;
            skin.settings.cursorColor = Accent;
            skin.settings.selectionColor = new Color(Accent.r, Accent.g, Accent.b, 0.35f);
            skin.settings.doubleClickSelectsWord = true;

            // Labels
            // Overflow clipping: the content rect excludes padding, and Segoe UI descenders (g, p, y) would be cut.
            var label = new GUIStyle(baseSkin.label) { fontSize = BaseFontSize, padding = new RectOffset(2, 2, 3, 3), margin = new RectOffset(4, 4, 2, 2), wordWrap = false, clipping = TextClipping.Overflow };
            TextColor(label, Text);
            skin.label = label;

            // Buttons
            var button = new GUIStyle(baseSkin.button)
            {
                fontSize = 12, alignment = TextAnchor.MiddleCenter, border = Off(r + 1), clipping = TextClipping.Overflow, wordWrap = false,
                padding = new RectOffset(10, 10, 5, 6), margin = new RectOffset(3, 3, 3, 3), overflow = Off(0),
            };
            States(button, btn, btnHover, btnActive, Text, Color.white, Color.white);
            skin.button = button;

            ButtonOn = new GUIStyle(button) { fontStyle = FontStyle.Bold };
            States(ButtonOn, btnOn, btnOnHover, btnOnActive, Ink, Ink, Ink);

            // Joined switch: off part is recessed, on part is accent.
            Segment = new GUIStyle(button) { margin = new RectOffset(0, 0, 3, 3) };
            States(Segment, field, fieldHover, btnActive, TextMuted, Text, Text);
            SegmentOn = new GUIStyle(ButtonOn) { margin = new RectOffset(0, 0, 3, 3) };
            Tile = new GUIStyle(button) { padding = Off(4), margin = Off(3), alignment = TextAnchor.LowerCenter };
            States(Tile, field, fieldHover, btnActive, Text, Text, Text);
            TileOn = new GUIStyle(Tile);
            States(TileOn, tileOn, tileOn, tileOn, Text, Text, Text);

            // Toggles (checkbox drawn in the top-left 16×16 of the background via 9-slice trick)
            var toggle = new GUIStyle(baseSkin.toggle)
            {
                fontSize = BaseFontSize, border = new RectOffset(19, 2, 16, 2), padding = new RectOffset(23, 4, 2, 3),
                margin = new RectOffset(4, 8, 3, 3), overflow = new RectOffset(0, 0, -3, 0), imagePosition = ImagePosition.ImageLeft,
                clipping = TextClipping.Overflow, wordWrap = false, stretchWidth = false,
            };
            toggle.normal.background = toggleOff;
            toggle.hover.background = toggleOffHover;
            toggle.active.background = toggleOffHover;
            toggle.focused.background = toggleOff;
            toggle.onNormal.background = toggleOn;
            toggle.onHover.background = toggleOnHover;
            toggle.onActive.background = toggleOnHover;
            toggle.onFocused.background = toggleOn;
            TextColor(toggle, Text);
            toggle.hover.textColor = Color.white;
            toggle.onHover.textColor = Color.white;
            skin.toggle = toggle;

            // Text fields
            var textField = new GUIStyle(baseSkin.textField)
            {
                fontSize = BaseFontSize, border = Off(r), padding = new RectOffset(7, 7, 4, 5), margin = new RectOffset(3, 3, 3, 3),
                alignment = TextAnchor.MiddleLeft, overflow = Off(0), clipping = TextClipping.Clip,
            };
            textField.normal.background = field;
            textField.hover.background = fieldHover;
            textField.active.background = fieldFocus;
            textField.focused.background = fieldFocus;
            textField.onNormal.background = field;
            textField.onHover.background = fieldHover;
            textField.onActive.background = fieldFocus;
            textField.onFocused.background = fieldFocus;
            TextColor(textField, Text);
            skin.textField = textField;
            skin.textArea = new GUIStyle(textField) { wordWrap = true, alignment = TextAnchor.UpperLeft };

            // Box / card
            Card = new GUIStyle(baseSkin.box) { border = Off(r + 1), padding = new RectOffset(9, 9, 7, 7), margin = new RectOffset(0, 0, 4, 4), alignment = TextAnchor.UpperLeft };
            Card.normal.background = card;
            TextColor(Card, Text);
            skin.box = Card;

            // Window
            Window = new GUIStyle(baseSkin.window)
            {
                border = Off(r + 3), padding = new RectOffset(10, 10, (int)TitleHeight + 6, 10), overflow = Off(0),
                contentOffset = Vector2.zero, alignment = TextAnchor.UpperLeft, fontSize = BaseFontSize,
            };
            Window.normal.background = panel;
            Window.onNormal.background = panelFocused;
            Window.hover.background = panel;
            Window.onHover.background = panelFocused;
            Window.focused.background = panel;
            Window.onFocused.background = panelFocused;
            Window.active.background = panel;
            Window.onActive.background = panelFocused;
            TextColor(Window, Text);
            skin.window = Window;

            TitleBar = new GUIStyle { border = Off(r + 2) };
            TitleBar.normal.background = titleBar;
            Title = new GUIStyle(label) { fontStyle = FontStyle.Bold, fontSize = 14, alignment = TextAnchor.MiddleLeft, clipping = TextClipping.Clip, padding = Off(0), margin = Off(0) };
            TextColor(Title, Text);
            Close = new GUIStyle(button) { fontSize = 17, padding = new RectOffset(0, 0, 0, 2), margin = Off(0), alignment = TextAnchor.MiddleCenter };
            States(Close, null, closeHover, closeHover, TextMuted, Color.white, Color.white);

            // Sliders
            var slider = new GUIStyle(baseSkin.horizontalSlider) { border = new RectOffset(7, 7, 0, 0), fixedHeight = 14, padding = Off(0), margin = new RectOffset(6, 6, 6, 4), overflow = Off(0) };
            slider.normal.background = sliderTrack;
            slider.hover.background = sliderTrack;
            slider.active.background = sliderTrack;
            slider.focused.background = sliderTrack;
            skin.horizontalSlider = slider;
            var sliderThumb = new GUIStyle(baseSkin.horizontalSliderThumb) { fixedWidth = 14, fixedHeight = 14, border = Off(0), padding = Off(0), margin = Off(0), overflow = Off(0) };
            sliderThumb.normal.background = thumb;
            sliderThumb.hover.background = thumbHover;
            sliderThumb.active.background = thumbHover;
            sliderThumb.focused.background = thumb;
            skin.horizontalSliderThumb = sliderThumb;

            // Scrollbars (thin, rounded thumb, invisible track)
            var vbar = new GUIStyle(baseSkin.verticalScrollbar) { fixedWidth = 10, border = Off(0), padding = Off(0), margin = new RectOffset(3, 0, 0, 0), overflow = Off(0) };
            vbar.normal.background = Clear;
            skin.verticalScrollbar = vbar;
            var vthumb = new GUIStyle(baseSkin.verticalScrollbarThumb) { fixedWidth = 10, border = new RectOffset(5, 5, 6, 6), padding = Off(0), margin = Off(0), overflow = Off(0) };
            vthumb.normal.background = scrollThumb;
            vthumb.hover.background = scrollThumbHover;
            vthumb.active.background = scrollThumbHover;
            skin.verticalScrollbarThumb = vthumb;
            var hbar = new GUIStyle(baseSkin.horizontalScrollbar) { fixedHeight = 10, border = Off(0), padding = Off(0), margin = new RectOffset(0, 0, 3, 0), overflow = Off(0) };
            hbar.normal.background = Clear;
            skin.horizontalScrollbar = hbar;
            var hthumb = new GUIStyle(baseSkin.horizontalScrollbarThumb) { fixedHeight = 10, border = new RectOffset(6, 6, 5, 5), padding = Off(0), margin = Off(0), overflow = Off(0) };
            hthumb.normal.background = hScrollThumb;
            hthumb.hover.background = hScrollThumb;
            skin.horizontalScrollbarThumb = hthumb;
            var sv = new GUIStyle(baseSkin.scrollView) { padding = Off(0), margin = Off(0) };
            sv.normal.background = null;
            skin.scrollView = sv;

            // Custom styles
            Header = new GUIStyle(label) { fontStyle = FontStyle.Bold, fontSize = 13, padding = new RectOffset(2, 2, 2, 1), margin = new RectOffset(4, 4, 6, 1) };
            TextColor(Header, Text);
            Small = new GUIStyle(label) { fontSize = 11, wordWrap = true, richText = true, padding = new RectOffset(2, 2, 1, 2) };
            TextColor(Small, TextMuted);
            Center = new GUIStyle(Small) { alignment = TextAnchor.MiddleCenter, wordWrap = false, clipping = TextClipping.Clip };
            TileName = new GUIStyle(Center) { fontSize = 12 };
            TextColor(TileName, Text);
            Muted = new GUIStyle(Small) { wordWrap = false, alignment = TextAnchor.MiddleLeft, padding = new RectOffset(2, 4, 6, 6) };
            Wrap = new GUIStyle(label) { wordWrap = true, richText = true };
            Rich = new GUIStyle(label) { richText = true };
            Pill = new GUIStyle(label) { fontSize = 11, fontStyle = FontStyle.Bold, alignment = TextAnchor.MiddleCenter, border = Off(9), padding = new RectOffset(10, 10, 2, 3), margin = Off(2) };
            Pill.normal.background = pill;
            TextColor(Pill, Ink);
            Badge = new GUIStyle(Pill) { padding = new RectOffset(3, 3, 1, 2), fontSize = 10 };
            PillMuted = new GUIStyle(Pill) { fontStyle = FontStyle.Normal };
            PillMuted.normal.background = pillMuted;
            TextColor(PillMuted, Text);
            Toast = new GUIStyle(label) { alignment = TextAnchor.MiddleLeft, wordWrap = true, richText = true, fontSize = 13, border = Off(r + 3), padding = new RectOffset(18, 14, 9, 10) };
            Toast.normal.background = toast;
            TextColor(Toast, Text);

            ToolbarBar = new GUIStyle(Window) { padding = new RectOffset(6, 6, 5, 5), border = Off(r + 3) };
            ToolbarBar.normal.background = panel;
            ToolbarBar.onNormal.background = panel;
            ToolbarBar.focused.background = panel;
            ToolbarBar.onFocused.background = panel;
            ToolbarButton = new GUIStyle(button) { margin = new RectOffset(1, 1, 0, 0), padding = new RectOffset(2, 2, 30, 5), fontSize = 12, alignment = TextAnchor.LowerCenter, fixedHeight = 54 };
            States(ToolbarButton, null, flatHover, flatActive, TextMuted, Text, Text);
            ToolbarButtonOn = new GUIStyle(ToolbarButton);
            States(ToolbarButtonOn, flatOn, flatHover, flatActive, Text, Text, Text);
            Brand = new GUIStyle(ToolbarButton) { fontStyle = FontStyle.Bold, fontSize = 13, padding = new RectOffset(8, 10, 5, 6) };
            States(Brand, null, flatHover, flatActive, Accent, AccentHover, AccentHover);
            Kbd = new GUIStyle(label) { fontSize = 10, alignment = TextAnchor.MiddleCenter, border = Off(4), padding = new RectOffset(5, 5, 1, 2), margin = new RectOffset(4, 4, 6, 4) };
            Kbd.normal.background = kbd;
            TextColor(Kbd, TextMuted);
            WorldLabel = new GUIStyle(label) { richText = true, fontStyle = FontStyle.Bold, alignment = TextAnchor.MiddleCenter, border = Off(9), padding = new RectOffset(8, 8, 2, 3) };
            WorldLabel.normal.background = pillMuted;

            Skin = skin;
        }

        // ---- Chrome helpers (used by BumRoot and the preview harness) -------------------------------

        /// <summary>Title bar with icon, title text and a close button. Call first inside the window function.
        /// Returns true when the close button was clicked.</summary>
        public static bool WindowChrome(Rect windowRect, string title, string icon = null, string subtitle = null)
        {
            float w = windowRect.width;
            GUI.Box(new Rect(1, 1, w - 2, TitleHeight), GUIContent.none, TitleBar);
            Icons.Draw(new Rect(12, TitleHeight / 2f - 8f, 18, 18), icon, Accent);
            GUI.Label(new Rect(38, 1, w - 80, TitleHeight), title, Title);
            if (!string.IsNullOrEmpty(subtitle))
            {
                var ts = Title.CalcSize(new GUIContent(title));
                GUI.Label(new Rect(38 + ts.x + 10, 1, w - 125 - ts.x, TitleHeight), subtitle, Muted);
            }
            GUI.DrawTexture(new Rect(1, TitleHeight + 1, w - 2, 1), Line);
            return GUI.Button(new Rect(w - 34, (TitleHeight - 26f) / 2f + 1f, 26, 26), "\u00D7", Close);
        }

        public static void DrawGrip(Rect windowRect)
        {
            GUI.DrawTexture(new Rect(windowRect.width - 15, windowRect.height - 15, 12, 12), Grip);
        }

        /// <summary>Section header: bold title with a hairline running to the right edge.</summary>
        public static void SectionHeader(string title)
        {
            GUILayout.Space(6);
            GUILayout.BeginHorizontal();
            GUILayout.Label(title, Header, GUILayout.ExpandWidth(false));
            var r = GUILayoutUtility.GetRect(10, 18, GUILayout.ExpandWidth(true));
            if (Event.current.type == EventType.Repaint) GUI.DrawTexture(new Rect(r.x + 4, r.y + r.height / 2f + 1f, r.width - 4, 1), Line);
            GUILayout.EndHorizontal();
            GUILayout.Space(3);
        }

        /// <summary>Toast card with a coloured accent bar on the left. alpha fades it out.</summary>
        public static void DrawToast(Rect r, GUIContent content, Color accent, float alpha)
        {
            var prev = GUI.color;
            GUI.color = new Color(1, 1, 1, alpha);
            GUI.Box(r, content, Toast);
            GUI.color = new Color(accent.r, accent.g, accent.b, alpha);
            GUI.DrawTexture(new Rect(r.x + 7, r.y + 8, 3, r.height - 16), White);
            GUI.color = prev;
        }
    }
}
