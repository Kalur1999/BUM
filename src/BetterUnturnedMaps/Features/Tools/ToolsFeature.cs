using System.Linq;
using BetterUnturnedMaps.Core;
using BetterUnturnedMaps.UI;
using UnityEngine;

namespace BetterUnturnedMaps.Features
{
    /// <summary>Launcher for the tools that have no toolbar button of their own.</summary>
    public sealed class ToolsFeature : Feature
    {
        public override string Id => "tools";
        public override string Title => "Tools";
        public override string Icon => "tools";
        public override int Group => 2;
        public override bool AvailableInMenu => true;
        public override Vector2 DefaultWindowSize => new Vector2(400, 620);

        public override void DrawWindow()
        {
            foreach (var f in Bum.Features)
            {
                if (f.About == null || (!Bum.IsEditorReady && !f.AvailableInMenu)) continue;
                var r = GUILayoutUtility.GetRect(100, 50, GUILayout.ExpandWidth(true));
                if (GUI.Button(new Rect(r.x, r.y, r.width - 6, 46), GUIContent.none, f.WindowOpen ? Theme.TileOn : Theme.Tile))
                {
                    if (f.WindowOpen) f.WindowOpen = false;
                    else f.Show();
                }
                Icons.Draw(new Rect(r.x + 12, r.y + 12, 22, 22), f.Icon, f.WindowOpen ? Theme.Accent : Theme.Text);
                GUI.Label(new Rect(r.x + 46, r.y + 4, r.width - 56, 20), "<b>" + L.T(f.ToolbarLabel) + "</b>", Gui.RichLabel);
                GUI.Label(new Rect(r.x + 46, r.y + 23, r.width - 56, 20), L.T(f.About), Gui.Small);
            }
        }
    }
}
