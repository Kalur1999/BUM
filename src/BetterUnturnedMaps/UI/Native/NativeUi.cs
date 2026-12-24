using System;
using System.Collections.Generic;
using System.Linq;
using BetterUnturnedMaps.Core;
using BetterUnturnedMaps.Features;
using HarmonyLib;
using SDG.Unturned;
using UnityEngine;

namespace BetterUnturnedMaps.UI
{
    /// <summary>
    /// The Unturned style: each of the game's tabs gets a row with our tools for it, under the game's own buttons.
    /// What fits nowhere sits in a BUM tab next to them. One tool is open at a time, like the game's own screens.
    /// </summary>
    internal static class NativeUi
    {
        private const int PerRow = 8;

        /// <summary>The Unturned style is chosen.</summary>
        public static bool On => Settings.Current.Style == "unturned";

        private static SleekWindow window;
        private static NativePanel panel;
        private static Feature shown;
        private static bool rowOpen;
        private static SleekButtonIcon tab;
        private static ISleekButton menuButton;
        private static Row bumRow;
        private static readonly List<Row> rows = new List<Row>();
        private static readonly List<ISleekElement> lowered = new List<ISleekElement>();
        private static readonly List<ISleekBox> toasts = new List<ISleekBox>();
        private static string language;
        private static bool dark;

        private sealed class Tool
        {
            public Feature Feature;
            public SleekButtonIcon Button;
            public ISleekImage Glow;
            public int Badge;
        }

        private sealed class Row
        {
            public ISleekElement Parent, Frame;
            public readonly List<Tool> Tools = new List<Tool>();
        }

        /// <summary>Height of one row of buttons. The game's screens move down by this much.</summary>
        private const float RowStep = 40f;

        /// <summary>Which of our tools belong to which of the game's tabs, in order.</summary>
        internal static readonly Dictionary<Type, string[]> Homes = new Dictionary<Type, string[]>
        {
            [typeof(EditorTerrainUI)] = new[] { "stamp", "land", "collections" },
            [typeof(EditorEnvironmentUI)] = new[] { "lighting", "roads", "mapsettings" },
            [typeof(EditorSpawnsUI)] = new[] { "spawns", "loot" },
            [typeof(EditorLevelUI)] = new[] { "browse", "transform", "clipboard", "replace", "highlight", "search", "city", "view" },
        };

        private static readonly string[] BumOrder = { "collab", "chat", "play", "assets", "stats", "mods", "backup", "bookmarks", "camera", "files", "extras", "hotkeys", "help" };

        // The game has buttons called Lighting and Roads right above ours, so ours say what they add.
        private static readonly Dictionary<string, string> Names = new Dictionary<string, string>
        {
            ["land"] = "Random land", ["lighting"] = "Lighting details", ["roads"] = "Road arrows", ["view"] = "Show and select",
        };

        private static string NameOf(Feature f) => L.T(Names.TryGetValue(f.Id, out string name) ? name : f.Id == "chat" || f.About == null && !Homes.Values.Any(x => x.Contains(f.Id)) ? f.ToolbarLabel : f.Title);

        private static readonly string[] Tabs = { "terrainButton", "environmentButton", "spawnsButton", "levelButton" };

        private static T Dashboard<T>(string field) where T : class => AccessTools.Field(typeof(EditorDashboardUI), field)?.GetValue(null) as T;

        private static SleekFullscreenBox MenuContainer => AccessTools.Field(typeof(MenuWorkshopEditorUI), "container")?.GetValue(null) as SleekFullscreenBox;

        private static bool VanillaOpen => Level.isEditor && (EditorTerrainUI.active || EditorEnvironmentUI.active || EditorSpawnsUI.active || EditorLevelUI.active);

        /// <summary>Once per frame, from the drawing pass.</summary>
        public static void Draw(bool visible, bool inEditor, bool inMenu)
        {
            var now = Glazier.Get()?.Root;
            if (!On || now == null || now != window || language != Settings.Current.Language || dark != SleekCustomization.darkTheme)
            {
                Remove(now);
                if (!On || now == null) return;
                window = now;
                language = Settings.Current.Language;
                dark = SleekCustomization.darkTheme;
            }
            if (inEditor && tab == null && window == EditorUI.window) AddTab();
            if (inMenu && menuButton == null && window == MenuUI.window) AddMenuButton();

            foreach (var f in Bum.Features)
            {
                if (!f.WindowOpen || f == shown) continue;
                if (shown != null) shown.WindowOpen = false;
                shown = f;
                RemovePanel();
            }
            if (shown != null && !shown.WindowOpen)
            {
                shown = null;
                RemovePanel();
            }
            if (tab != null && inEditor) UpdateTab(visible);
            bool allowed = shown != null
                && ((visible && (inEditor || (inMenu && shown.AvailableInMenu))) || (shown is PlayFeature p && p.PanelVisible));
            if (allowed) DrawPanel(shown);
            else RemovePanel();
        }

        private static void RemovePanel()
        {
            panel?.Remove(window);
            panel = null;
        }

        /// <summary>Take our controls out. When the game already threw its window away they are gone with it.</summary>
        private static void Remove(SleekWindow now)
        {
            if (window != null && window == now)
            {
                RemovePanel();
                foreach (var t in toasts) window.RemoveChild(t);
                foreach (var r in rows) r.Parent.RemoveChild(r.Frame);
                foreach (var screen in lowered) Lower(screen, -RowStep);
                if (tab != null)
                {
                    Dashboard<SleekFullscreenBox>("container")?.RemoveChild(tab);
                    SizeTabs(4);
                }
                if (menuButton != null) MenuContainer?.RemoveChild(menuButton);
            }
            panel = null;
            bumRow = null;
            tab = null;
            menuButton = null;
            rowOpen = false;
            rows.Clear();
            lowered.Clear();
            toasts.Clear();
            window = null;
        }

        // ---- The panel -----------------------------------------------------------------------

        private static void DrawPanel(Feature f)
        {
            if (panel == null) panel = new NativePanel(window);
            float scale = GraphicsSettings.userInterfaceScale;
            float sw = Screen.width / scale, sh = Screen.height / scale;
            float top = Level.isEditor ? 130f : 80f;
            // The game keeps its brush settings at the bottom left and its lists on the right, so leave those free.
            float height = sh - top - (VanillaOpen ? 400f : 10f);
            float width = Mathf.Clamp(f.DefaultWindowSize.x + 60f, 420f, Mathf.Max(420f, sw * 0.4f));
            var bounds = new Rect(Settings.Current.PanelRight ? sw - width - (VanillaOpen ? 500f : 10f) : 10f, top, width, Mathf.Max(200f, height));
            panel.SetTitle(Names.ContainsKey(f.Id) ? NameOf(f) : L.T(f.Title), L.T("Click to move this to the other side"));

            // The tools size their lists from the window, which here is the panel.
            var own = f.WindowRect;
            f.WindowRect = new Rect(bounds.x, bounds.y, bounds.width - 24f, bounds.height); // room for the scroll bars
            long t = Perf.Begin();
            try
            {
                panel.Draw(bounds, () =>
                {
                    if (f.EditsMap && Collab.CollabSession.ViewOnly) GUILayout.Label(L.T("You can only look around in this session. Ask the host to let you edit."), Gui.Wrap);
                    else f.DrawWindow();
                });
            }
            finally
            {
                f.WindowRect = own;
                Perf.End(t, f.Id + ".window");
            }
            bounds = panel.Bounds;
            float k = scale / Gui.Scale;
            Gui.FrameRects.Add(new Rect(bounds.x * k, bounds.y * k, bounds.width * k, bounds.height * k));
            if (panel.SideClicked)
            {
                panel.SideClicked = false;
                Settings.Current.PanelRight = !Settings.Current.PanelRight;
                Settings.Save();
            }
            if (panel.CloseClicked) f.WindowOpen = false;
        }

        // ---- The BUM tab ---------------------------------------------------------------------

        private static void SizeTabs(int count)
        {
            for (int i = 0; i < Tabs.Length; i++)
            {
                var b = Dashboard<SleekButtonIcon>(Tabs[i]);
                if (b == null) continue;
                b.PositionScale_X = (float)i / count;
                b.SizeScale_X = 1f / count;
                if (i == 3) b.SizeOffset_X = count == 4 ? -5f : -10f;
            }
        }

        private static void AddTab()
        {
            var container = Dashboard<SleekFullscreenBox>("container");
            if (container == null) return;
            SizeTabs(5);
            tab = new SleekButtonIcon(Icons.Get("tools"), 20)
            {
                PositionOffset_X = 5f, PositionScale_X = 0.8f, SizeOffset_X = -5f, SizeOffset_Y = 30f, SizeScale_X = 0.2f,
                text = "BUM", tooltip = "BetterUnturnedMaps", iconColor = ESleekTint.FOREGROUND,
            };
            tab.onClickedButton += _ => OpenRow(!rowOpen);
            container.AddChild(tab);
            bumRow = AddRow(window, 10f, 50f, BumTools());
            bumRow.Frame.IsVisible = rowOpen;
            foreach (var home in Homes)
            {
                var parent = AccessTools.Field(home.Key, "container")?.GetValue(null) as ISleekElement;
                if (parent == null) continue;
                AddRow(parent, 0f, 80f, home.Value.Select(id => Bum.Features.FirstOrDefault(f => f.Id == id)).Where(f => f != null).ToList());
            }
            LowerScreens();
        }

        private static List<Feature> BumTools()
        {
            int Place(Feature f) => Array.IndexOf(BumOrder, f.Id) is int i && i >= 0 ? i : BumOrder.Length;
            // Chat only has a button during a session. The Tools list isn't needed here, everything has its own button.
            return Bum.Features.Where(f => (f.ToolbarLabel != null || f.About != null) && f.Id != "tools" && !Homes.Values.Any(x => x.Contains(f.Id))).OrderBy(Place).ToList();
        }

        /// <summary>Make room for our row: every screen of the game's four tabs starts one row lower.</summary>
        private static void LowerScreens()
        {
            var ui = AccessTools.Field(typeof(EditorUI), "instance")?.GetValue(null);
            var dashboard = ui == null ? null : AccessTools.Field(typeof(EditorUI), "dashboardUI")?.GetValue(ui);
            var terrain = dashboard == null ? null : AccessTools.Field(typeof(EditorDashboardUI), "terrainMenu")?.GetValue(dashboard);
            if (terrain != null)
                foreach (string name in new[] { "heightV2", "materialsV2", "detailsV2", "tiles" })
                    AddScreen(AccessTools.Field(typeof(EditorTerrainUI), name)?.GetValue(terrain));
            AddScreen(AccessTools.Field(typeof(EditorEnvironmentUI), "nodesUI")?.GetValue(null));
            AddScreen(AccessTools.Field(typeof(EditorLevelUI), "volumesUI")?.GetValue(null));
            foreach (var type in new[]
            {
                typeof(EditorEnvironmentLightingUI), typeof(EditorEnvironmentRoadsUI), typeof(EditorEnvironmentNavigationUI),
                typeof(EditorSpawnsAnimalsUI), typeof(EditorSpawnsItemsUI), typeof(EditorSpawnsZombiesUI), typeof(EditorSpawnsVehiclesUI),
                typeof(EditorLevelObjectsUI), typeof(EditorLevelVisibilityUI), typeof(EditorLevelPlayersUI),
            }) AddScreen(AccessTools.Field(type, "container")?.GetValue(null));
        }

        private static void AddScreen(object screen)
        {
            if (!(screen is ISleekElement e)) return;
            Lower(e, RowStep);
            lowered.Add(e);
        }

        private static void Lower(ISleekElement screen, float by)
        {
            screen.PositionOffset_Y += by;
            screen.SizeOffset_Y -= by;
        }

        private static Row AddRow(ISleekElement parent, float x, float y, List<Feature> features)
        {
            // Never fewer than four columns, so ours line up with the game's buttons above.
            int perRow = Mathf.Clamp(features.Count, 4, PerRow);
            var row = new Row { Parent = parent, Frame = Glazier.Get().CreateFrame() };
            row.Frame.PositionOffset_X = x;
            row.Frame.PositionOffset_Y = y;
            row.Frame.SizeOffset_X = -2f * x;
            row.Frame.SizeOffset_Y = ((features.Count - 1) / perRow + 1) * RowStep - 10f;
            row.Frame.SizeScale_X = 1f;
            parent.AddChild(row.Frame);
            rows.Add(row);
            foreach (var f in features)
            {
                int col = row.Tools.Count % perRow, line = row.Tools.Count / perRow;
                var b = new SleekButtonIcon(Icons.Get(f.Icon ?? "help"), 20)
                {
                    PositionOffset_X = col == 0 ? 0f : 5f, PositionOffset_Y = line * RowStep, PositionScale_X = (float)col / perRow,
                    SizeOffset_X = col == 0 || col == perRow - 1 ? -5f : -10f, SizeOffset_Y = 30f, SizeScale_X = 1f / perRow,
                    text = NameOf(f), tooltip = L.T(f.About ?? f.Title), iconColor = ESleekTint.FOREGROUND,
                };
                var glow = Glazier.Get().CreateImage(Theme.White);
                glow.PositionScale_X = b.PositionScale_X;
                glow.PositionOffset_X = b.PositionOffset_X + 2f;
                glow.PositionOffset_Y = b.PositionOffset_Y + 2f;
                glow.SizeScale_X = b.SizeScale_X;
                glow.SizeOffset_X = b.SizeOffset_X - 4f;
                glow.SizeOffset_Y = b.SizeOffset_Y - 4f;
                glow.TintColor = SleekCustomization.darkTheme ? new Color(1f, 1f, 1f, 0.4f) : new Color(0f, 0f, 0f, 0.2f);
                glow.IsVisible = false;
                b.onClickedButton += _ => Click(f);
                if (SleekCustomization.darkTheme) row.Frame.AddChild(glow);
                row.Frame.AddChild(b);
                if (!SleekCustomization.darkTheme) row.Frame.AddChild(glow);
                row.Tools.Add(new Tool { Feature = f, Button = b, Glow = glow });
            }
            return row;
        }

        private static void Click(Feature f)
        {
            Toggle(f);
            // The arrows only exist while the game's road tool is on.
            if (f.Id == "roads" && f.WindowOpen && !EditorRoads.isPaving) VanillaUi.OpenTab(VanillaUi.Tabs.First(t => t.Id == "roads"));
        }

        private static void Toggle(Feature f)
        {
            if (f.WindowOpen) f.WindowOpen = false;
            else f.Show();
        }

        /// <summary>Open or close our row of tools. Like the game's tabs, opening it closes the others.</summary>
        public static void OpenRow(bool open)
        {
            rowOpen = open;
            if (bumRow != null) bumRow.Frame.IsVisible = open;
            if (!open) return;
            var ui = AccessTools.Field(typeof(EditorUI), "instance")?.GetValue(null);
            var dashboard = ui == null ? null : AccessTools.Field(typeof(EditorUI), "dashboardUI")?.GetValue(ui);
            if (dashboard != null) (AccessTools.Field(typeof(EditorDashboardUI), "terrainMenu")?.GetValue(dashboard) as EditorTerrainUI)?.close();
            EditorEnvironmentUI.close();
            EditorSpawnsUI.close();
            EditorLevelUI.close();
        }

        private static void UpdateTab(bool visible)
        {
            if (tab.IsVisible != visible) tab.IsVisible = visible;
            foreach (var r in rows)
            {
                bool show = visible && (r != bumRow || rowOpen);
                if (r.Frame.IsVisible != show) r.Frame.IsVisible = show;
            }
            if (rowOpen && VanillaOpen) OpenRow(false);
            string text = Bum.Get<CollabFeature>().Status ?? "BUM";
            if (tab.text != text) tab.text = text;
            if (rowOpen && (Bum.Get<ChatFeature>().ToolbarLabel != null) != bumRow.Tools.Any(t => t.Feature is ChatFeature))
            {
                rows.Remove(bumRow);
                window.RemoveChild(bumRow.Frame);
                bumRow = AddRow(window, 10f, 50f, BumTools());
            }
            foreach (var r in rows)
                foreach (var t in r.Tools)
                {
                    bool on = t.Feature == shown;
                    if (t.Glow.IsVisible != on) t.Glow.IsVisible = on;
                    int badge = t.Feature.Badge;
                    if (badge == t.Badge) continue;
                    t.Badge = badge;
                    t.Button.text = NameOf(t.Feature) + (badge > 0 ? " (" + badge + ")" : "");
                }
        }

        // ---- Main menu -----------------------------------------------------------------------

        private static void AddMenuButton()
        {
            var container = MenuContainer;
            if (container == null) return;
            menuButton = Glazier.Get().CreateButton();
            menuButton.PositionOffset_X = -305f;
            menuButton.PositionOffset_Y = 570f;
            menuButton.PositionScale_X = 0.5f;
            menuButton.SizeOffset_X = 200f;
            menuButton.SizeOffset_Y = 30f;
            menuButton.Text = L.T("Edit together (BUM)");
            menuButton.TooltipText = L.T("Host a map or join a friend");
            menuButton.OnClicked += _ => Toggle(Bum.Get<CollabFeature>());
            container.AddChild(menuButton);
        }

        // ---- Messages ------------------------------------------------------------------------

        public static void Toast(int index, string text, Color color)
        {
            if (window == null || window != Glazier.Get()?.Root) return;
            while (toasts.Count <= index)
            {
                var made = Glazier.Get().CreateBox();
                made.PositionOffset_X = -260f;
                made.PositionOffset_Y = -60f - toasts.Count * 45f;
                made.PositionScale_X = 0.5f;
                made.PositionScale_Y = 1f;
                made.SizeOffset_X = 520f;
                made.SizeOffset_Y = 40f;
                made.AllowRichText = true;
                window.AddChild(made);
                toasts.Add(made);
            }
            var b = toasts[index];
            if (!b.IsVisible) b.IsVisible = true;
            if (b.Text == text) return;
            b.Text = text;
            b.TextColor = color;
        }

        public static void HideToasts(int from)
        {
            for (int i = from; i < toasts.Count; i++)
                if (toasts[i].IsVisible) toasts[i].IsVisible = false;
        }
    }
}
