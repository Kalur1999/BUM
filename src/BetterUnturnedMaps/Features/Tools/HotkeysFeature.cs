using System;
using System.Collections.Generic;
using System.Linq;
using BetterUnturnedMaps.Core;
using BetterUnturnedMaps.UI;
using SDG.Unturned;
using UnityEngine;

namespace BetterUnturnedMaps.Features
{
    /// <summary>List of all commands with their keys, and changing them.</summary>
    public sealed class HotkeysFeature : Feature
    {
        public override string Id => "hotkeys";
        public override string Title => "Hotkeys";
        public override string About => "Pick your own keys for tools and editor tabs";
        public override string Icon => "keys";
        public override bool AvailableInMenu => true;
        public override Vector2 DefaultWindowSize => new Vector2(440, 600);

        private string filter = "";

        public override void OnInit()
        {
            Hotkeys.Add("ui", () => L.T("Hide or show the BUM windows"), () => Bum.Root.UiHidden = !Bum.Root.UiHidden, "F8", always: true);
            Hotkeys.Add("find", () => L.T("Search all commands"), () => Bum.Get<PaletteFeature>().Toggle(), "Ctrl+Space");
            var clip = Bum.Get<ClipboardFeature>();
            Hotkeys.Add("copy", () => L.T("Copy the selection"), () => clip.Copy(), "Shift+C");
            Hotkeys.Add("paste", () => L.T("Paste"), () => clip.BeginPlacing(), "Shift+V", editsMap: true);
            Hotkeys.Add("duplicate", () => L.T("Duplicate the selection"), () => { if (clip.Copy()) clip.BeginPlacing(); }, "Shift+D", editsMap: true);
            Hotkeys.Add("foliage", () => L.T("Pick foliage for the brush"), () => Bum.Get<BrowseFeature>().ToggleFoliage(), "T", when: () => VanillaUi.FoliageToolActive);
            Hotkeys.Add("same", () => L.T("Highlight all the same"), () =>
            {
                Bum.Get<HighlightFeature>().SameAsSelected();
                Bum.Get<HighlightFeature>().Show();
            });
            string[] sides = { "Left side", "Right side", "Behind", "In front", "Below", "On top" };
            for (int i = 0; i < sides.Length; i++)
            {
                int side = i;
                Hotkeys.Add("next" + i, () => L.F("Place a copy next to it: {0}", L.T(sides[side])), () => PlaceNext(side), editsMap: true);
            }
            foreach (var f in Bum.Features.Where(f => f.ToolbarLabel != null))
            {
                var tool = f;
                Hotkeys.Add("window." + f.Id, () => L.F("Window: {0}", L.T(tool.ToolbarLabel)), () =>
                {
                    if (tool.WindowOpen) tool.WindowOpen = false;
                    else tool.Show();
                });
            }
            foreach (var tab in VanillaUi.Tabs)
            {
                var t = tab;
                Hotkeys.Add("tab." + t.Id, () => L.F("Editor tab: {0}", L.T(t.Name)), () => VanillaUi.OpenTab(t));
            }
            Toggle("roads", "roads", () => LevelVisibility.roadsVisible, v => LevelVisibility.roadsVisible = v);
            Toggle("navigation", "navigation", () => LevelVisibility.navigationVisible, v => LevelVisibility.navigationVisible = v);
            Toggle("nodes", "nodes", () => LevelVisibility.nodesVisible, v => LevelVisibility.nodesVisible = v);
            Toggle("items", "item spawns", () => LevelVisibility.itemsVisible, v => LevelVisibility.itemsVisible = v);
            Toggle("players", "player spawns", () => LevelVisibility.playersVisible, v => LevelVisibility.playersVisible = v);
            Toggle("zombies", "zombie spawns", () => LevelVisibility.zombiesVisible, v => LevelVisibility.zombiesVisible = v);
            Toggle("vehicles", "vehicle spawns", () => LevelVisibility.vehiclesVisible, v => LevelVisibility.vehiclesVisible = v);
            Toggle("animals", "animal spawns", () => LevelVisibility.animalsVisible, v => LevelVisibility.animalsVisible = v);
            Toggle("border", "map border", () => LevelVisibility.borderVisible, v => LevelVisibility.borderVisible = v);
            var view = Bum.Get<ViewFeature>();
            Toggle("names", "place names", () => view.Names, v => view.Names = v);
            Toggle("regions", "region borders", () => view.Borders, v => view.Borders = v);
            Toggle("nav", "navigation shapes", () => view.Nav, v => view.Nav = v);
            Hotkeys.Add("play", () => L.T("Play from here"), () => Bum.Get<PlayFeature>().Play());
            Hotkeys.Refresh();
        }

        private static void Toggle(string id, string what, Func<bool> get, Action<bool> set) =>
            Hotkeys.Add("show." + id, () => L.F("Show or hide {0}", L.T(what)), () => set(!get()));

        private static void PlaceNext(int side)
        {
            var sel = EditorApi.ObjectSelection;
            if (sel?.Count == 1 && TransformFeature.PlaceNextTo(sel[0].transform, side, 0f, null) != null) return;
            Gui.Toast(L.T("Select one object first"));
        }

        public override void OnAlwaysUpdate() => Hotkeys.Update();

        public override void DrawWindow()
        {
            filter = Gui.TextField("hk_filter", filter);
            Gui.Hint("Click a key to change it, then press the new one. Esc cancels, Backspace clears it.");
            foreach (var c in Hotkeys.All)
            {
                string name = c.Name();
                if (filter.Length > 0 && name.IndexOf(filter, StringComparison.OrdinalIgnoreCase) < 0) continue;
                GUILayout.BeginHorizontal();
                GUILayout.Label(name);
                GUILayout.FlexibleSpace();
                bool waiting = Hotkeys.Listening == c;
                if (Gui.ToggleButton(waiting, waiting ? L.T("Press a key") : c.Keys.IsSet ? c.Keys.ToString() : "-", GUILayout.Width(130))) Hotkeys.Listening = waiting ? null : c;
                GUILayout.EndHorizontal();
                if (!c.Keys.IsSet) continue;
                foreach (var other in Hotkeys.SharedWith(c)) GUILayout.Label(L.F("Same key as: {0}", other.Name()), Gui.Small);
            }
            if (Settings.Current.Keys.Count > 0 && Gui.DangerButton(L.T("Reset all keys")))
            {
                Settings.Current.Keys.Clear();
                Settings.Save();
                Hotkeys.Refresh();
            }
        }

        public override void OnOverlayGUI() => Listen();

        private void Listen()
        {
            var e = Event.current;
            if (Hotkeys.Listening == null || e.type != EventType.KeyDown || e.keyCode == KeyCode.None) return;
            if (e.keyCode >= KeyCode.RightShift && e.keyCode <= KeyCode.AltGr) return; // wait for the real key
            var c = Hotkeys.Listening;
            Hotkeys.Listening = null;
            e.Use();
            if (e.keyCode == KeyCode.Escape) return;
            Hotkeys.Bind(c, e.keyCode == KeyCode.Backspace ? default : new KeyCombo { Key = e.keyCode, Ctrl = e.control, Shift = e.shift, Alt = e.alt });
        }

        public override void OnUpdate()
        {
            if (!WindowOpen) Hotkeys.Listening = null;
        }
    }

    /// <summary>Type a few letters to run any command or fly to a place.</summary>
    public sealed class PaletteFeature : Feature
    {
        public override string Id => "palette";
        public override string Title => "Search commands";
        public override string ToolbarLabel => null;
        public override string Icon => "search";
        public override Vector2 DefaultWindowSize => new Vector2(460, 420);

        private const int MaxShown = 40;
        private struct Entry { public string Name, Keys; public Action Run; }

        private string query = "";
        private readonly List<Entry> found = new List<Entry>();
        private int at;
        private bool focus, entered;

        public void Toggle()
        {
            if (WindowOpen)
            {
                Close();
                return;
            }
            query = "";
            Find();
            focus = true;
            WindowRect = new Rect(Screen.width / Gui.Scale / 2f - 230f, 90f, 460f, 420f);
            Show();
        }

        private void Close()
        {
            WindowOpen = false;
            GUI.FocusControl(null);
            GUIUtility.keyboardControl = 0;
        }

        private void Find()
        {
            at = 0;
            found.Clear();
            var words = query.Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);
            bool Match(string s) => Array.TrueForAll(words, w => s.IndexOf(w, StringComparison.OrdinalIgnoreCase) >= 0);
            foreach (var c in Hotkeys.All)
            {
                string name = c.Name();
                if (c.Id != "find" && Match(name)) found.Add(new Entry { Name = name, Keys = c.Keys.ToString(), Run = () => Hotkeys.Run(c) });
            }
            if (words.Length == 0) return;
            var places = LocationDevkitNodeSystem.Get()?.GetAllNodes();
            if (places != null)
                foreach (var n in places)
                {
                    string name = L.F("Go to {0}", Gui.Plain(n.locationName));
                    if (Match(name)) found.Add(new Entry { Name = name, Run = () => { if (n != null) EditorApi.FocusOn(n.transform.position, 80f); } });
                }
            foreach (var b in Settings.Current.Bookmarks.Where(b => b.Map == EditorApi.MapName))
            {
                string name = L.F("Go to {0}", b.Name);
                if (Match(name)) found.Add(new Entry { Name = name, Run = () => Bum.Get<BookmarksFeature>().Go(b) });
            }
        }

        // The keys come before the window, so the text field does not swallow them.
        public override void OnOverlayGUI()
        {
            var e = Event.current;
            if (!WindowOpen || e.type != EventType.KeyDown) return;
            if (e.keyCode == KeyCode.Escape) { e.Use(); Close(); }
            else if (e.keyCode == KeyCode.DownArrow) { at++; e.Use(); }
            else if (e.keyCode == KeyCode.UpArrow) { at--; e.Use(); }
            else if (e.keyCode == KeyCode.Return || e.keyCode == KeyCode.KeypadEnter) { entered = true; e.Use(); }
        }

        public override void DrawWindow()
        {
            bool run = entered;
            entered = false;
            string now = Gui.TextField("palette", query);
            if (focus && Event.current.type == EventType.Repaint)
            {
                GUI.FocusControl("BUM_palette");
                focus = false;
            }
            if (now != query)
            {
                query = now;
                Find();
            }
            int count = Mathf.Min(found.Count, MaxShown);
            at = Mathf.Clamp(at, 0, Mathf.Max(0, count - 1));
            for (int i = 0; i < count; i++)
            {
                GUILayout.BeginHorizontal();
                if (GUILayout.Button(found[i].Name, i == at ? Theme.SegmentOn : Theme.Segment)) { at = i; run = true; }
                if (!string.IsNullOrEmpty(found[i].Keys)) GUILayout.Label(found[i].Keys, Gui.Small, GUILayout.Width(100));
                GUILayout.EndHorizontal();
            }
            if (count == 0) Gui.Hint("Nothing found");
            if (!run || count == 0) return;
            var pick = found[at];
            Close();
            pick.Run();
        }
    }
}
