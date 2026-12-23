using System;
using System.Collections.Generic;
using System.Linq;
using BetterUnturnedMaps.Collab;
using BetterUnturnedMaps.Core;
using BetterUnturnedMaps.UI;
using SDG.Framework.Foliage;
using SDG.Unturned;
using UnityEngine;

namespace BetterUnturnedMaps.Features
{
    /// <summary>Picture browser for everything you can place: objects, barricades/structures and foliage. T opens it for the foliage brush.</summary>
    public sealed class BrowseFeature : Feature
    {
        public override string Id => "browse";
        public override string Title => "Browse";
        public override string Icon => "browse";
        public override int Group => 1;
        public override bool EditsMap => true;
        public override Vector2 DefaultWindowSize => new Vector2(500, 620);

        private static readonly string[] Tabs = { "Objects", "Buildables", "Foliage", "Favourites" };
        private static readonly string[] Sizes = { "Any size", "Small", "Medium", "Large" };

        private int tab;
        private int size;
        private string query = "", source = "";
        private readonly List<Asset> all = new List<Asset>();
        private readonly List<Asset> shown = new List<Asset>();
        private List<string> sources = new List<string>();
        private bool sourceListOpen;
        private Vector2 gridScroll, sourceScroll;
        private int assetCount = -1;
        private float lastAssetCheck;
        private bool dirty = true;
        public Asset Selected { get; private set; }

        public override void OnEditorUnloaded()
        {
            Thumbnails.Clear();
            Selected = null;
            assetCount = -1;
        }

        public override void OnUpdate()
        {
            Thumbnails.Tick();
            if (VanillaUi.FoliageToolActive && Input.GetKeyDown(KeyCode.T) && EditorApi.KeysAllowed)
            {
                if (WindowOpen && tab == 2) WindowOpen = false;
                else ShowTab(2);
            }
        }

        public void ShowTab(int index, string search = "")
        {
            tab = index;
            query = search;
            dirty = true;
            WindowOpen = true;
        }

        public int Count
        {
            get { Refresh(); return shown.Count; }
        }

        public void Select(int index)
        {
            Refresh();
            if (index < shown.Count) Pick(shown[index]);
        }

        private static string NameOf(Asset a)
        {
            if (a is FoliageInfoAsset) return a.name.Replace('_', ' ');
            string n = a is ObjectAsset o ? o.objectName : (a as ItemAsset)?.itemName;
            return string.IsNullOrEmpty(n) ? a.name : n;
        }

        private void LoadAssets()
        {
            var objects = new List<ObjectAsset>();
            var items = new List<ItemAsset>();
            var foliage = new List<FoliageInfoAsset>();
            Assets.find(objects);
            Assets.find(items);
            Assets.find(foliage);
            items.RemoveAll(i => !(i is ItemBarricadeAsset || i is ItemStructureAsset));
            int count = objects.Count + items.Count + foliage.Count;
            if (count == assetCount) return;
            assetCount = count;
            all.Clear();
            all.AddRange(objects);
            all.AddRange(items);
            all.AddRange(foliage);
            sources = all.Select(a => AssetScanner.OriginOf(a)?.name ?? "").Where(n => n.Length > 0).Distinct().OrderBy(n => n).ToList();
            dirty = true;
        }

        private void Refresh()
        {
            // Workshop items can arrive while the editor is open.
            if (assetCount < 0 || Time.realtimeSinceStartup - lastAssetCheck > 5f)
            {
                lastAssetCheck = Time.realtimeSinceStartup;
                LoadAssets();
            }
            if (!dirty) return;
            dirty = false;
            shown.Clear();
            var favourites = new HashSet<string>(Settings.Current.Favourites);
            var words = query.Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);
            foreach (var a in all)
            {
                bool inTab = tab == 0 ? a is ObjectAsset : tab == 1 ? a is ItemAsset : tab == 2 ? a is FoliageInfoAsset : favourites.Contains(a.GUID.ToString("N"));
                if (!inTab || (source.Length > 0 && AssetScanner.OriginOf(a)?.name != source)) continue;
                if (size > 0 && a is ObjectAsset o && SizeOf(o) != size) continue;
                string name = NameOf(a);
                if (words.All(w => name.IndexOf(w, StringComparison.OrdinalIgnoreCase) >= 0 || a.name.IndexOf(w, StringComparison.OrdinalIgnoreCase) >= 0 || a.id.ToString() == w)) shown.Add(a);
            }
            shown.Sort((x, y) => string.Compare(NameOf(x), NameOf(y), StringComparison.OrdinalIgnoreCase));
            gridScroll = Vector2.zero;
        }

        private static int SizeOf(ObjectAsset o) => o.type == EObjectType.LARGE ? 3 : o.type == EObjectType.MEDIUM ? 2 : 1;

        private void Pick(Asset a)
        {
            Selected = a;
            if (a is FoliageInfoAsset f) VanillaUi.PickFoliage(f);
            else VanillaUi.PickObject(a);
        }

        /// <summary>Put the picked thing on whatever is in the middle of the screen, and select it.</summary>
        public Transform PlaceAhead()
        {
            if (Selected == null || Selected is FoliageInfoAsset || CollabSession.ViewOnly) return null;
            var ray = new Ray(EditorApi.CameraPosition, EditorApi.CameraRotation * Vector3.forward);
            var pos = Physics.Raycast(ray, out var hit, 400f, RayMasks.EDITOR_WORLD) ? hit.point : ray.GetPoint(15f);
            VanillaUi.OpenObjects();
            LevelObjects.step++;
            var t = LevelObjects.registerAddObject(pos, Quaternion.Euler(-90f, 0f, 0f), Vector3.one, Selected as ObjectAsset, Selected as ItemAsset);
            if (t != null) EditorApi.SelectObjects(new[] { t }, false);
            return t;
        }

        public override void DrawWindow()
        {
            // Lists may only change between frames, or the layout and drawing passes disagree.
            if (Event.current.type == EventType.Layout) Refresh();
            int newTab = Gui.Segment(tab, Tabs);
            GUILayout.BeginHorizontal();
            string newQuery = Gui.TextField("browse_search", query);
            if (GUILayout.Button(L.T("Clear"), GUILayout.Width(80))) newQuery = "";
            GUILayout.EndHorizontal();
            GUILayout.BeginHorizontal();
            int newSize = tab == 0 ? Gui.Segment(size, Sizes) : size;
            GUILayout.FlexibleSpace();
            string label = source.Length == 0 ? L.T("All sources") : source.Length > 18 ? source.Substring(0, 17) + "\u2026" : source;
            if (GUILayout.Button(label, GUILayout.MaxWidth(170))) sourceListOpen = !sourceListOpen;
            GUILayout.EndHorizontal();
            if (newTab != tab || newQuery != query || newSize != size)
            {
                tab = newTab;
                query = newQuery;
                size = newSize;
                dirty = true;
            }

            float height = Mathf.Max(120f, WindowRect.height - Theme.TitleHeight - (Selected == null ? 145f : 200f));
            if (sourceListOpen) DrawSources(height);
            else DrawGrid(height);
            DrawFooter();
        }

        private void DrawSources(float height)
        {
            sourceScroll = GUILayout.BeginScrollView(sourceScroll, GUILayout.Height(height));
            foreach (var s in new[] { "" }.Concat(sources))
                if (Gui.ToggleButton(source == s, s.Length == 0 ? L.T("All sources") : s))
                {
                    source = s;
                    sourceListOpen = false;
                    dirty = true;
                }
            GUILayout.EndScrollView();
        }

        private void DrawGrid(float height)
        {
            float width = WindowRect.width - 48f;
            int columns = Mathf.Max(2, Mathf.FloorToInt(width / 108f));
            float w = width / columns, h = w + 34f;
            gridScroll = GUILayout.BeginScrollView(gridScroll, GUILayout.Height(height));
            if (shown.Count == 0) GUILayout.Label(L.T(tab == 3 ? "Nothing here yet. Pick something, then press Add to favourites." : "Nothing found. Try another word or source."), Gui.Wrap);
            int rows = (shown.Count + columns - 1) / columns;
            var area = GUILayoutUtility.GetRect(width, rows * h);
            // Only the rows on screen are drawn, so thousands of items stay fast.
            int first = Mathf.Max(0, Mathf.FloorToInt(gridScroll.y / h)), last = Mathf.Min(rows - 1, Mathf.FloorToInt((gridScroll.y + height) / h));
            for (int row = first; row <= last; row++)
                for (int c = 0; c < columns; c++)
                {
                    int i = row * columns + c;
                    if (i >= shown.Count) break;
                    DrawTile(new Rect(area.x + c * w + 2, area.y + row * h + 2, w - 5, h - 5), shown[i]);
                }
            GUILayout.EndScrollView();
        }

        private void DrawTile(Rect r, Asset a)
        {
            if (GUI.Button(r, GUIContent.none, a == Selected ? Theme.TileOn : Theme.Tile)) Pick(a);
            if (Event.current.type != EventType.Repaint) return;
            var thumb = Thumbnails.Get(a);
            float s = r.width - 14f;
            if (thumb?.Picture != null) GUI.DrawTexture(new Rect(r.x + 7, r.y + 1, s, s), thumb.Picture, ScaleMode.StretchToFill, false);
            else if (thumb != null) Icons.Draw(new Rect(r.center.x - 14, r.y + s / 2f - 10, 28, 28), "browse", Theme.TextDim);
            GUI.Label(new Rect(r.x + 3, r.yMax - 37, r.width - 6, 18), Short(NameOf(a), (int)(r.width / 7.3f)), Theme.TileName);
            GUI.Label(new Rect(r.x + 3, r.yMax - 20, r.width - 6, 17), SizeText(thumb), Theme.Center);
            if (IsFavourite(a)) Icons.Draw(new Rect(r.xMax - 20, r.y + 4, 15, 15), "star", Theme.Accent);
        }

        private static string Short(string s, int max) => s.Length <= max ? s : s.Substring(0, max - 1).TrimEnd() + "\u2026";

        private static string SizeText(Thumbnails.Thumb t) =>
            t == null || t.Size == Vector3.zero ? "" : string.Format(System.Globalization.CultureInfo.InvariantCulture, "{0:0.#} \u00D7 {1:0.#} \u00D7 {2:0.#} m", t.Size.x, t.Size.z, t.Size.y);

        private static bool IsFavourite(Asset a) => Settings.Current.Favourites.Contains(a.GUID.ToString("N"));

        private void DrawFooter()
        {
            Gui.Separator();
            if (Selected == null)
            {
                GUILayout.Label(L.F("{0} items. Click one to pick it.", shown.Count), Gui.Small);
                return;
            }
            GUILayout.Label("<b>" + NameOf(Selected) + "</b>  <color=#ADB3A2>" + (AssetScanner.OriginOf(Selected)?.name ?? "") + "</color>", Gui.RichLabel);
            bool foliage = Selected is FoliageInfoAsset;
            GUILayout.Label(foliage ? L.T("On the foliage brush. Hold the left mouse button on the ground to paint.")
                : L.F("Press {0} in the world to place it at the cursor.", ControlsSettings.tool_2), Gui.Small);
            GUILayout.BeginHorizontal();
            bool favourite = IsFavourite(Selected);
            if (GUILayout.Button(L.T(favourite ? "Remove from favourites" : "Add to favourites")))
            {
                string id = Selected.GUID.ToString("N");
                if (favourite) Settings.Current.Favourites.Remove(id);
                else Settings.Current.Favourites.Add(id);
                Settings.Save();
                if (tab == 3) dirty = true;
            }
            if (!foliage)
            {
                if (GUILayout.Button(L.T("Find on map")))
                {
                    var search = Bum.Get<SearchFeature>();
                    search.WindowOpen = true;
                    search.Run(Selected.GUID.ToString("N"));
                }
                if (Gui.PrimaryButton(L.T("Place here"))) PlaceAhead();
            }
            GUILayout.EndHorizontal();
        }
    }
}
