using BetterUnturnedMaps.Core;
using BetterUnturnedMaps.UI;
using UnityEngine;

namespace BetterUnturnedMaps.Features
{
    public sealed class HelpFeature : Feature
    {
        public override string Id => "help";
        public override string Title => "BetterUnturnedMaps " + Bum.Version;
        public override string Icon => "help";
        public override int Group => 3;
        public override string ToolbarLabel => "Help";
        public override bool AvailableInMenu => true;
        public override Vector2 DefaultWindowSize => new Vector2(460, 560);

        internal const string BarText = "<b>Toolbar</b> at the bottom of the screen: each button opens its own window. Drag the toolbar and windows to move them. F8 hides and shows everything. Ctrl+Space searches every command.";
        internal const string TabText = "<b>Tools</b> are in the game's own tabs, in the row under Unturned's buttons: Terrain, Environment, Spawns and Level. Co-op and the rest are in the BUM tab. Click the name of an open tool to move it to the other side of the screen. F8 hides and shows everything. Ctrl+Space searches every command.";

        internal const string Text =
@"<b>Co-op</b>: edit one map together. Open a map, press Start hosting and invite friends from Steam. Nobody forwards ports, and the map downloads for them by itself. New guests can only look at first; switch them to Edit to let them change things. If something looks wrong for a guest, the buttons at the bottom of their window get that part of the map from the host again.

<b>Browse</b>: pictures of every object, buildable and foliage. Click one, then place it with the key shown in the window. T opens foliage while the foliage brush is active.

<b>Transform</b>: exact numbers for selected objects, volumes and nodes.

<b>Clipboard</b>: Shift+C copies, Shift+V pastes, Shift+D duplicates. Works between maps too. R rotates a paste.

<b>Terrain</b>: copies a piece of land with its trees, roads and objects. You can move it after pasting.

<b>Spawns</b>: select with a box or a brush. G moves to the cursor, Del deletes, Ctrl+Z undoes.

<b>Lighting</b>: fog, light, sky and weather. Everyone sees changes right away.

<b>Search</b>: by name, asset id, #instanceId or type:Kill.

<b>Assets</b>: finds Workshop items you are missing and downloads them.

<b>Bookmarks</b>: Alt+Shift+1..9 stores a view, Alt+1..9 flies back.

<b>Backups</b>: timed zip backups of the map, with one-click restore.

<b>Stats</b>: what the map contains, and a finder for duplicates.

<b>Tools</b>: everything else, like foliage collections, replacing objects, roads, random land, playing the map from here, map settings and your own hotkeys.

Start the game without BattlEye: it blocks mods.";

        public override void DrawWindow()
        {
            GUILayout.BeginHorizontal();
            GUILayout.Label("Language / \u042F\u0437\u044B\u043A");
            GUILayout.FlexibleSpace();
            int now = Settings.Current.Language == "ru" ? 1 : 0;
            int picked = Gui.Segment(now, new[] { "English", "\u0420\u0443\u0441\u0441\u043A\u0438\u0439" }, 100);
            if (picked != now)
            {
                Settings.Current.Language = picked == 1 ? "ru" : "en";
                Settings.Save();
            }
            GUILayout.EndHorizontal();
            GUILayout.BeginHorizontal();
            GUILayout.Label(L.T("Style"));
            GUILayout.FlexibleSpace();
            int style = Settings.Current.Style == "unturned" ? 0 : 1;
            int pickedStyle = Gui.Segment(style, new[] { "Unturned", "BUM" }, 100);
            if (pickedStyle != style)
            {
                Settings.Current.Style = pickedStyle == 0 ? "unturned" : "bum";
                Settings.Save();
            }
            GUILayout.EndHorizontal();
            if (!NativeUi.On && Settings.Current.ToolbarFree && GUILayout.Button(L.T("Put the toolbar back at the bottom middle")))
            {
                Settings.Current.ToolbarFree = false;
                Settings.Save();
            }
            GUILayout.Label(L.T(NativeUi.On ? TabText : BarText), Gui.Wrap);
            GUILayout.Label(L.T(Text), Gui.Wrap);
        }
    }
}
