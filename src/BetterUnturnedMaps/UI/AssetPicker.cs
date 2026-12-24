using System;
using System.Collections.Generic;
using System.Linq;
using BetterUnturnedMaps.Core;
using SDG.Unturned;
using UnityEngine;

namespace BetterUnturnedMaps.UI
{
    /// <summary>Search box with a list of matching assets and their pictures.</summary>
    public sealed class AssetPicker
    {
        private const float RowHeight = 38f;
        private readonly string id;
        private readonly Func<IEnumerable<Asset>> source;
        private List<Asset> all;
        private readonly List<Asset> shown = new List<Asset>();
        private string query = "";
        private Vector2 scroll;
        private bool dirty = true;

        public AssetPicker(string id, Func<IEnumerable<Asset>> source)
        {
            this.id = id;
            this.source = source;
        }

        /// <summary>Every loaded asset of a type.</summary>
        public static IEnumerable<Asset> Of<T>() where T : Asset
        {
            var list = new List<T>();
            Assets.find(list);
            return list;
        }

        public void Reload()
        {
            all = null;
            dirty = true;
        }

        /// <summary>Returns the asset that was clicked, or null.</summary>
        public Asset Draw(float height)
        {
            string typed = Gui.TextField("pick_" + id, query);
            if (typed != query)
            {
                query = typed;
                dirty = true;
            }
            if (dirty && Event.current.type == EventType.Layout) Filter();
            Asset picked = null;
            scroll = GUILayout.BeginScrollView(scroll, GUILayout.Height(height));
            var area = GUILayoutUtility.GetRect(100, Mathf.Max(1, shown.Count) * RowHeight, GUILayout.ExpandWidth(true));
            if (shown.Count == 0) GUI.Label(area, L.T("Nothing found."), Gui.Small);
            int first = Mathf.Max(0, (int)(scroll.y / RowHeight)), last = Mathf.Min(shown.Count - 1, (int)((scroll.y + height) / RowHeight));
            for (int i = first; i <= last; i++)
                if (Row(new Rect(area.x, area.y + i * RowHeight, area.width - 4, RowHeight - 3), shown[i], false)) picked = shown[i];
            GUILayout.EndScrollView();
            return picked;
        }

        /// <summary>One clickable line: picture, name, where it comes from.</summary>
        public static bool Row(Rect r, Asset a, bool on)
        {
            bool clicked = GUI.Button(r, GUIContent.none, on ? Theme.TileOn : Theme.Tile);
            if (Event.current.type != EventType.Repaint) return clicked;
            var picture = a == null ? null : Thumbnails.Get(a)?.Picture;
            if (picture != null) GUI.DrawTexture(new Rect(r.x + 2, r.y + 2, r.height - 4, r.height - 4), picture, ScaleMode.StretchToFill, false);
            GUI.Label(new Rect(r.x + r.height + 6, r.y + 1, r.width - r.height - 8, 18), a == null ? L.T("Missing") : NameOf(a), Gui.RichLabel);
            GUI.Label(new Rect(r.x + r.height + 6, r.y + 17, r.width - r.height - 8, 17), AssetScanner.OriginOf(a)?.name ?? "", Gui.Small);
            return clicked;
        }

        public static string NameOf(Asset a)
        {
            if (a == null) return "?";
            string n = a is ObjectAsset || a is ItemAsset || a is VehicleAsset || a is ResourceAsset ? AssetScanner.NameOf(a) : null;
            return string.IsNullOrEmpty(n) ? a.name.Replace('_', ' ') : n;
        }

        private void Filter()
        {
            dirty = false;
            if (all == null) all = source().OrderBy(NameOf, StringComparer.OrdinalIgnoreCase).ToList();
            var words = query.Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);
            shown.Clear();
            foreach (var a in all)
            {
                bool match = true;
                foreach (var w in words)
                    if (NameOf(a).IndexOf(w, StringComparison.OrdinalIgnoreCase) < 0 && a.name.IndexOf(w, StringComparison.OrdinalIgnoreCase) < 0 && a.id.ToString() != w) match = false;
                if (match) shown.Add(a);
            }
            scroll = Vector2.zero;
        }
    }
}
