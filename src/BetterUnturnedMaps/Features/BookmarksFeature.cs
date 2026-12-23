using System.Globalization;
using System.Linq;
using BetterUnturnedMaps.Core;
using BetterUnturnedMaps.UI;
using UnityEngine;

namespace BetterUnturnedMaps.Features
{
    /// <summary>Per-map camera bookmarks (Alt+1..9 to fly, Alt+Shift+1..9 to store) and go-to-coordinates.</summary>
    public sealed class BookmarksFeature : Feature
    {
        public override string Id => "bookmarks";
        public override string Title => "Camera Bookmarks";
        public override string Icon => "mark";
        public override int Group => 2;
        public override string ToolbarLabel => "Bookmarks";
        public override Vector2 DefaultWindowSize => new Vector2(330, 400);

        private string newName = "";
        private string gotoText = "";

        private System.Collections.Generic.List<Bookmark> MapBookmarks =>
            Settings.Current.Bookmarks.Where(b => b.Map == EditorApi.MapName).ToList();

        public void Add(string name)
        {
            var p = EditorApi.Rig != null ? EditorApi.Rig.position : EditorApi.CameraPosition;
            var list = MapBookmarks;
            Settings.Current.Bookmarks.Add(new Bookmark
            {
                Map = EditorApi.MapName,
                Name = string.IsNullOrWhiteSpace(name) ? "Bookmark " + (list.Count + 1) : name.Trim(),
                X = p.x, Y = p.y, Z = p.z, Yaw = EditorApi.Yaw, Pitch = EditorApi.Pitch,
            });
            Settings.Save();
        }

        public void Go(Bookmark b) => EditorApi.Teleport(new Vector3(b.X, b.Y, b.Z), b.Yaw, b.Pitch);

        public override void OnUpdate()
        {
            if (!EditorApi.KeysAllowed || EditorApi.IsFlying) return;
            bool alt = Input.GetKey(KeyCode.LeftAlt) || Input.GetKey(KeyCode.RightAlt);
            if (!alt) return;
            bool shift = Input.GetKey(KeyCode.LeftShift) || Input.GetKey(KeyCode.RightShift);
            for (int i = 0; i < 9; i++)
            {
                if (!Input.GetKeyDown(KeyCode.Alpha1 + i)) continue;
                var list = MapBookmarks;
                if (shift)
                {
                    string name = "Slot " + (i + 1);
                    Settings.Current.Bookmarks.RemoveAll(b => b.Map == EditorApi.MapName && b.Name == name);
                    Add(name);
                    Gui.Toast(L.F("Stored camera in {0}", name));
                }
                else
                {
                    var slot = list.FirstOrDefault(b => b.Name == "Slot " + (i + 1)) ?? (i < list.Count ? list[i] : null);
                    if (slot != null) Go(slot);
                }
            }
        }

        public override void DrawWindow()
        {
            var p = EditorApi.CameraPosition;
            GUILayout.Label(L.F("Camera: {0} · yaw {1:0} · pitch {2:0}", Gui.FormatVec(p), EditorApi.Yaw, EditorApi.Pitch), Gui.Small);
            GUILayout.BeginHorizontal();
            newName = Gui.TextField("bm_name", newName);
            if (GUILayout.Button(L.T("Add here"), GUILayout.Width(80)))
            {
                Add(newName);
                newName = "";
            }
            GUILayout.EndHorizontal();
            foreach (var b in MapBookmarks)
            {
                GUILayout.BeginHorizontal();
                GUILayout.Label(b.Name);
                GUILayout.FlexibleSpace();
                if (GUILayout.Button("Go", GUILayout.Width(36))) Go(b);
                if (GUILayout.Button(L.T("Del"), GUILayout.Width(36)))
                {
                    Settings.Current.Bookmarks.Remove(b);
                    Settings.Save();
                }
                GUILayout.EndHorizontal();
            }
            Gui.Hint(L.T("Alt+1..9 fly to bookmark · Alt+Shift+1..9 store current view in slot"));

            Gui.Section("Go to coordinates");
            GUILayout.BeginHorizontal();
            gotoText = Gui.TextField("bm_goto", gotoText);
            if (GUILayout.Button("Go", GUILayout.Width(40)))
            {
                var parts = gotoText.Replace(",", " ").Split(new[] { ' ' }, System.StringSplitOptions.RemoveEmptyEntries);
                var v = new float[3];
                int n = 0;
                foreach (var s in parts)
                    if (n < 3 && float.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out var f)) v[n++] = f;
                if (n == 2) EditorApi.Teleport(new Vector3(v[0], EditorApi.GroundHeight(new Vector3(v[0], 0, v[1]), 0) + 40f, v[1]));
                else if (n == 3) EditorApi.Teleport(new Vector3(v[0], v[1], v[2]));
                else Gui.Error(L.T("Type \"x z\" or \"x y z\""));
            }
            GUILayout.EndHorizontal();
        }
    }
}
