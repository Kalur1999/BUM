using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using BetterUnturnedMaps.Collab;
using BetterUnturnedMaps.Collab.Sync;
using BetterUnturnedMaps.Core;
using BetterUnturnedMaps.UI;
using HarmonyLib;
using SDG.Framework.Foliage;
using SDG.Framework.Landscapes;
using SDG.Unturned;
using UnityEngine;

namespace BetterUnturnedMaps.Features
{
    /// <summary>
    /// Shows which assets the map uses that you don't have, which Workshop items provide them (learned from your
    /// co-op partners or the map's Workshop page), and downloads them with one click. When they finish loading,
    /// invisible placeholder objects are swapped for the real ones without reloading the map.
    /// </summary>
    public sealed class AssetsFeature : Feature
    {
        public override string Id => "assets";
        public override string Title => "Assets & Workshop";
        public override string Icon => "assets";
        public override int Group => 2;
        public override string ToolbarLabel => "Assets";
        public override Vector2 DefaultWindowSize => new Vector2(460, 520);

        private Dictionary<string, AssetScanner.Ref> refs = new Dictionary<string, AssetScanner.Ref>();
        private float lastScan = -100f;
        private readonly HashSet<ulong> waiting = new HashSet<ulong>();
        private float lastWaitCheck;
        private bool showAllSources;

        private static readonly AccessTools.FieldRef<int> totalRef =
            AccessTools.StaticFieldRefAccess<int>(AccessTools.Field(typeof(LevelObjects), "_total"));
        private static readonly MethodInfo setFoliageLoaded = AccessTools.PropertySetter(typeof(FoliageInstanceList), "isAssetLoaded");

        public override void OnEditorUnloaded()
        {
            refs.Clear();
            waiting.Clear();
        }

        public override void OnAlwaysUpdate() => WorkshopApi.Pump();

        public void Scan()
        {
            refs = AssetScanner.ScanMap();
            lastScan = Time.realtimeSinceStartup;
        }

        private IEnumerable<AssetScanner.Ref> Missing => refs.Values.Where(r => r.Missing);

        private ulong MapWorkshopId
        {
            get
            {
                ulong own = Level.info?.publishedFileId ?? 0;
                if (own != 0) return own;
                return AssetSync.Instance?.MapWorkshopId ?? 0;
            }
        }

        /// <summary>Workshop items that would fix missing assets here, with the number of missing assets each fixes.</summary>
        private List<(ulong id, int fixes, int uses)> Fixable()
        {
            var sync = AssetSync.Instance;
            var map = new Dictionary<ulong, (int fixes, int uses)>();
            if (sync != null)
                foreach (var r in Missing)
                    if (sync.KeyToWorkshop.TryGetValue(r.Key, out var ws))
                    {
                        map.TryGetValue(ws, out var v);
                        map[ws] = (v.fixes + 1, v.uses + r.Uses);
                    }
            return map.Select(kv => (kv.Key, kv.Value.fixes, kv.Value.uses)).OrderByDescending(x => x.uses).ToList();
        }

        /// <summary>Required items listed on the map's Workshop page that you aren't subscribed to.</summary>
        private List<ulong> MapRequirements()
        {
            ulong ws = MapWorkshopId;
            if (ws == 0) return new List<ulong>();
            var kids = WorkshopApi.Children(ws);
            if (kids == null) return new List<ulong>();
            return kids.Where(k => WorkshopApi.GetStatus(k) != WorkshopApi.Status.Loaded).ToList();
        }

        public void Download(ulong id)
        {
            var st = WorkshopApi.GetStatus(id);
            if (st == WorkshopApi.Status.Loaded) return;
            if (st == WorkshopApi.Status.NotSubscribed || st == WorkshopApi.Status.Unknown || st == WorkshopApi.Status.Installed)
                WorkshopApi.Subscribe(id);
            waiting.Add(id);
        }

        public override void OnUpdate()
        {
            if (WindowOpen && Time.realtimeSinceStartup - lastScan > 4f) Scan();
            if (waiting.Count == 0 || Time.realtimeSinceStartup - lastWaitCheck < 1f) return;
            lastWaitCheck = Time.realtimeSinceStartup;
            if (Assets.isLoading) return;
            var done = waiting.Where(id => WorkshopApi.GetStatus(id) == WorkshopApi.Status.Loaded).ToList();
            if (done.Count == 0) return;
            foreach (var id in done) waiting.Remove(id);
            var result = RefreshPlaceholders();
            Gui.Success(L.F("Loaded {0} Workshop item(s): {1}", done.Count, result));
            AssetSync.Instance?.Announce();
            Scan();
        }

        /// <summary>Swap invisible missing-asset placeholders for real objects now that their assets exist.</summary>
        public string RefreshPlaceholders()
        {
            int objects = 0, tiles = 0, foliage = 0, roads = 0;

            var toFix = new List<LevelObject>();
            foreach (var lo in EditorApi.AllObjects())
                if (lo.asset == null && lo.placeholderTransform != null && Assets.find(lo.GUID) is ObjectAsset) toFix.Add(lo);
            bool prev = CollabSession.ApplyingRemote;
            CollabSession.ApplyingRemote = true; // local display fix only: everyone else already has these objects
            try
            {
                foreach (var lo in toFix)
                {
                    var ph = lo.placeholderTransform;
                    var pos = ph.position;
                    var rot = ph.rotation;
                    var scale = ph.localScale;
                    var mat = EditorApi.CustomMaterialRef(lo);
                    int matIndex = EditorApi.MaterialIndexRef(lo);
                    bool culling = EditorApi.OwnedCullingAllowedRef(lo);
                    if (!Regions.tryGetCoordinate(pos, out var x, out var y)) continue;
                    if (!LevelObjects.objects[x, y].Remove(lo)) continue;
                    lo.destroy();
                    UnityEngine.Object.Destroy(ph.gameObject);
                    totalRef()--;
                    IdAllocator.ForcedObjectId = lo.instanceID;
                    Transform t;
                    try
                    {
#pragma warning disable CS0618
                        t = LevelObjects.addObject(pos, rot, scale, lo.id, null, lo.GUID, lo.placementOrigin);
#pragma warning restore CS0618
                    }
                    finally
                    {
                        IdAllocator.ForcedObjectId = 0;
                    }
                    var fresh = t != null ? EditorApi.FindObject(t) : null;
                    if (fresh != null && (matIndex != -1 || mat.GUID != Guid.Empty || !culling))
                    {
                        EditorApi.CustomMaterialRef(fresh) = mat;
                        EditorApi.MaterialIndexRef(fresh) = matIndex;
                        EditorApi.OwnedCullingAllowedRef(fresh) = culling;
                        EditorApi.ReapplyMaterials(fresh);
                    }
                    objects++;
                }
            }
            finally
            {
                CollabSession.ApplyingRemote = prev;
            }

            if (TerrainApi.Tiles != null)
                foreach (var tile in TerrainApi.Tiles.Values)
                {
                    tile.updatePrototypes();
                    tiles++;
                }

            try
            {
                var ftiles = EditorApi.FoliageTiles;
                if (ftiles != null && setFoliageLoaded != null)
                    foreach (var ft in ftiles.Values)
                    {
                        if (ft?.instances == null) continue;
                        foreach (var list in ft.instances.Values)
                        {
                            if (!refs.TryGetValue(AssetScanner.GuidKey(list.assetReference.GUID), out var r) || !r.Missing) continue;
                            if (list.assetReference.Find() == null) continue;
                            setFoliageLoaded.Invoke(list, new object[] { false });
                            list.loadAsset();
                            foliage++;
                        }
                    }
            }
            catch (Exception e)
            {
                Log.Warn("Foliage refresh: " + e.Message);
            }

            var rs = RoadSync.Roads;
            if (rs != null)
                foreach (var road in rs)
                {
                    var g = road.RoadAssetRef.Guid;
                    if (g == Guid.Empty || !refs.TryGetValue(AssetScanner.GuidKey(g), out var r) || !r.Missing || Assets.find(g) == null) continue;
                    road.buildMesh();
                    roads++;
                }

            return L.F("{0} objects restored, {1} foliage types reloaded, {2} roads rebuilt", objects, foliage, roads);
        }

        // ---- UI ----------------------------------------------------------------------------------

        private static string StatusText(ulong id)
        {
            switch (WorkshopApi.GetStatus(id))
            {
                case WorkshopApi.Status.Loaded: return Theme.Tag(Theme.Success) + L.T("loaded") + "</color>";
                case WorkshopApi.Status.Installed: return Theme.Tag(Theme.Warning) + L.T("installed, loading…") + "</color>";
                case WorkshopApi.Status.Downloading:
                    float p = WorkshopApi.Progress(id);
                    return Theme.Tag(Theme.AxisZ) + L.T("downloading") + (p >= 0 ? $" {p * 100:0}%" : "") + "</color>";
                case WorkshopApi.Status.Queued: return Theme.Tag(Theme.AxisZ) + L.T("queued") + "</color>";
                case WorkshopApi.Status.NotSubscribed: return Theme.Tag(Theme.Danger) + L.T("not subscribed") + "</color>";
                default: return "?";
            }
        }

        private void ItemRow(ulong id, string detail)
        {
            GUILayout.BeginHorizontal(Gui.BoxStyle);
            GUILayout.Label("<b>" + Esc(WorkshopApi.Title(id)) + "</b>  " + StatusText(id) + "\n<size=10>" + Esc(detail) + "</size>", Gui.RichLabel, GUILayout.MinWidth(200));
            GUILayout.FlexibleSpace();
            var st = WorkshopApi.GetStatus(id);
            if (st != WorkshopApi.Status.Loaded && GUILayout.Button(L.T(st == WorkshopApi.Status.NotSubscribed ? "Get" : "Retry"), GUILayout.Width(50))) Download(id);
            if (GUILayout.Button(L.T("Page"), GUILayout.Width(46))) WorkshopApi.OpenPage(id);
            GUILayout.EndHorizontal();
        }

        private static string Esc(string s) => (s ?? "").Replace("<", "‹").Replace(">", "›");

        public override void DrawWindow()
        {
            if (refs.Count == 0 && Time.realtimeSinceStartup - lastScan > 1f) Scan();
            var missing = Missing.ToList();
            int missingUses = missing.Sum(m => m.Uses);

            Gui.Section("This map");
            GUILayout.Label(L.F("{0} different assets used · <b>{1}</b> missing on your PC ({2} uses)", refs.Count, missing.Count, missingUses), Gui.RichLabel);
            foreach (var g in missing.GroupBy(m => m.What).OrderByDescending(g => g.Sum(x => x.Uses)))
                GUILayout.Label(L.F("   {0}: {1} missing ({2} uses)", g.Key, g.Count(), g.Sum(x => x.Uses)), Gui.Small);
            if (missing.Any(m => m.What == "object")) Gui.Hint(L.T("Missing objects are invisible but kept and saved."));

            var fixable = Fixable();
            var mapReq = MapRequirements();
            var toGet = fixable.Select(f => f.id).Concat(mapReq).Distinct().Where(id => WorkshopApi.GetStatus(id) != WorkshopApi.Status.Loaded).ToList();

            if (toGet.Count > 0)
            {
                if (Gui.PrimaryButton(L.F("Download all (Workshop items: {0})", toGet.Count)))
                {
                    foreach (var id in toGet) Download(id);
                    Gui.Toast(L.T("Subscribing… Steam downloads them; placeholders turn into real objects when each item loads."), 6f);
                }
            }

            if (fixable.Count > 0)
            {
                Gui.Section("Workshop items that fix missing assets");
                foreach (var f in fixable)
                {
                    var src = AssetSync.Instance?.Known.TryGetValue(f.id, out var s) == true ? s : null;
                    string who = src != null ? L.F("from {0}", string.Join(", ", src.ReportedBy)) : "";
                    ItemRow(f.id, L.F("fixes {0} assets ({1} uses) · e.g. {2} · {3}", f.fixes, f.uses, src?.Sample, who));
                }
            }

            if (mapReq.Count > 0)
            {
                Gui.Section("Required by the map's Workshop page");
                foreach (var id in mapReq) ItemRow(id, L.F("listed as a required item of Workshop map {0}", MapWorkshopId));
            }

            var unknown = missing.Where(m => AssetSync.Instance == null || !AssetSync.Instance.KeyToWorkshop.ContainsKey(m.Key)).ToList();
            if (unknown.Count > 0)
            {
                Gui.Section("Missing with unknown source");
                Gui.Hint(CollabSession.Instance?.IsLive == true
                    ? L.F("{0} missing assets that nobody in this session has installed from the Workshop (local mods, deleted items, or official content from another game version).", unknown.Count)
                    : L.F("{0} missing assets. Join or host a Co-op session with someone who has them, and their Workshop items show up here.", unknown.Count));
                foreach (var m in unknown.Take(8)) GUILayout.Label("   " + m.What + " " + m.Key + $" ×{m.Uses}", Gui.Small);
            }

            var sync = AssetSync.Instance;
            if (sync != null && sync.Known.Count > 0)
            {
                Gui.Section("Workshop items your co-op partners use");
                showAllSources = GUILayout.Toggle(showAllSources, L.F("Show all ({0}), not only ones you're missing", sync.Known.Count));
                if (showAllSources)
                    foreach (var src in sync.Known.Values.OrderBy(s => WorkshopApi.Title(s.Id)))
                        ItemRow(src.Id, L.F("{0} assets in this map · e.g. {1} · from {2}", src.Keys.Count, src.Sample, string.Join(", ", src.ReportedBy)));
                if (GUILayout.Button(L.T("Subscribe to all of them")))
                    foreach (var src in sync.Known.Values) Download(src.Id);
            }

            Gui.Section("After downloading");
            GUILayout.BeginHorizontal();
            if (GUILayout.Button(L.T("Rescan"))) Scan();
            if (GUILayout.Button(L.T("Refresh placeholders now"))) Gui.Success(RefreshPlaceholders());
            GUILayout.EndHorizontal();
            Gui.Hint(L.T("Downloads run through Steam (same as subscribing on the Workshop page). Loaded items are swapped in automatically; foliage and terrain textures may need a map reload to look perfect."));
        }
    }
}
