using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using BetterUnturnedMaps.Collab.Sync;
using BetterUnturnedMaps.Core;
using BetterUnturnedMaps.UI;
using SDG.Framework.Foliage;
using SDG.Unturned;
using UnityEngine;

namespace BetterUnturnedMaps.Features
{
    /// <summary>Swap every copy of one object, tree or grass for another, around the camera or on the whole map.</summary>
    public sealed class ReplaceFeature : Feature
    {
        public override string Id => "replace";
        public override string Title => "Replace";
        public override string About => "Swap one object, tree or grass for another everywhere";
        public override string Icon => "swap";
        public override bool EditsMap => true;
        public override Vector2 DefaultWindowSize => new Vector2(420, 640);

        private static readonly string[] Kinds = { "Objects", "Trees", "Grass" };
        private readonly AssetPicker[] pickers =
        {
            new AssetPicker("rep0", AssetPicker.Of<ObjectAsset>),
            new AssetPicker("rep1", AssetPicker.Of<ResourceAsset>),
            new AssetPicker("rep2", AssetPicker.Of<FoliageInstancedMeshInfoAsset>),
        };

        public int Kind;
        public Asset From, To;
        public bool WholeMap = true;
        public float Radius = 100f;
        private int choosing; // 0 nothing, 1 what to replace, 2 what to put there
        private int count = -1;

        // Objects are swapped a few milliseconds per frame, so thousands of them do not freeze the editor.
        private readonly Queue<LevelObject> work = new Queue<LevelObject>();
        private ObjectAsset workTo;
        private int workStep, workTotal;

        private Dictionary<Vector2Int, List<TreeData>> treeUndo;
        private Dictionary<FoliageTile, List<FoliageInstanceGroup>> grassUndo;

        public bool Busy => work.Count > 0;

        public override void OnEditorUnloaded()
        {
            work.Clear();
            treeUndo = null;
            grassUndo = null;
            count = -1;
        }

        private bool InArea(Vector3 p)
        {
            if (WholeMap) return true;
            var c = EditorApi.CameraPosition;
            return (p.x - c.x) * (p.x - c.x) + (p.z - c.z) * (p.z - c.z) <= Radius * Radius;
        }

        private IEnumerable<Vector2Int> TreeRegions()
        {
            var c = EditorApi.CameraPosition;
            return WholeMap ? AllTreeRegions() : TreeApi.RegionsIn(new Rect(c.x - Radius, c.z - Radius, Radius * 2f, Radius * 2f));
        }

        private static IEnumerable<Vector2Int> AllTreeRegions()
        {
            var trees = new List<ResourceSpawnpoint>();
            LevelGround.GatherAllTrees(trees);
            return trees.Select(t => Regions.GetCoordinateVector2Int(t.point)).Distinct().ToList();
        }

        private IEnumerable<FoliageTile> GrassTiles()
        {
            var tiles = EditorApi.FoliageTiles;
            if (tiles == null) yield break;
            float half = FoliageSystem.TILE_SIZE / 2f, reach = Radius + half * 1.5f;
            var c = EditorApi.CameraPosition;
            foreach (var kv in tiles.ToArray())
            {
                float dx = kv.Key.x * FoliageSystem.TILE_SIZE + half - c.x, dz = kv.Key.y * FoliageSystem.TILE_SIZE + half - c.z;
                if (WholeMap || dx * dx + dz * dz <= reach * reach) yield return kv.Value;
            }
        }

        private static AssetReference<FoliageInstancedMeshInfoAsset> GrassRef(Asset a) => new AssetReference<FoliageInstancedMeshInfoAsset>(a.GUID);

        private static Vector3 At(Matrix4x4 m) => new Vector3(m.m03, m.m13, m.m23);

        public int Count()
        {
            if (From == null) return 0;
            if (Kind == 0) return EditorApi.AllObjects().Count(o => o.GUID == From.GUID && InArea(EditorApi.ObjectPosition(o)));
            if (Kind == 1) return TreeRegions().Sum(c => TreeApi.InRegion(c).Count(t => t.Asset == From.GUID && InArea(t.Pos)));
            int n = 0;
            foreach (var tile in GrassTiles())
                if (tile.instances.TryGetValue(GrassRef(From), out var list))
                    foreach (var group in list.matrices)
                        foreach (var m in group)
                            if (InArea(At(m))) n++;
            return n;
        }

        public void Run()
        {
            if (From == null || To == null || From == To || Busy || Collab.CollabSession.ViewOnly) return;
            int n;
            if (Kind == 0)
            {
                foreach (var o in EditorApi.AllObjects())
                    if (o.GUID == From.GUID && o.transform != null && InArea(o.transform.position)) work.Enqueue(o);
                if (work.Count == 0) return;
                EditorApi.SelectObjects(new Transform[0], false);
                workTo = (ObjectAsset)To;
                workStep = ++LevelObjects.step;
                workTotal = work.Count;
                return;
            }
            n = Kind == 1 ? ReplaceTrees(t => t.Asset == From.GUID && InArea(t.Pos), To.GUID) : ReplaceGrass();
            Gui.Success(L.F("Replaced {0}", n));
            count = -1;
        }

        /// <summary>Change matching trees to another kind, or remove them when that is empty.</summary>
        private int ReplaceTrees(Predicate<TreeData> match, Guid to)
        {
            int n = 0;
            treeUndo = new Dictionary<Vector2Int, List<TreeData>>();
            foreach (var c in TreeRegions().ToArray())
            {
                var before = TreeApi.InRegion(c);
                var after = new List<TreeData>(before.Count);
                int hits = 0;
                foreach (var t in before)
                {
                    var tree = t;
                    if (match(t))
                    {
                        hits++;
                        if (to == Guid.Empty) continue;
                        tree.Asset = to;
                    }
                    after.Add(tree);
                }
                if (hits == 0) continue;
                n += hits;
                treeUndo[c] = before;
                TreeApi.ReplaceRegion(c, after);
            }
            if (n > 0) MarkTreesChanged();
            return n;
        }

        // Trees and grass are saved by their own systems; the map only has to know something changed.
        private static void MarkTreesChanged() => SDG.Framework.Devkit.LevelHierarchy.MarkDirty();

        private int ReplaceGrass()
        {
            int n = 0;
            grassUndo = new Dictionary<FoliageTile, List<FoliageInstanceGroup>>();
            foreach (var tile in GrassTiles())
            {
                if (!tile.instances.TryGetValue(GrassRef(From), out var list)) continue;
                var moved = new List<FoliageInstanceGroup>();
                for (int a = list.matrices.Count - 1; a >= 0; a--)
                    for (int b = list.matrices[a].Count - 1; b >= 0; b--)
                    {
                        var m = list.matrices[a][b];
                        if (!InArea(At(m))) continue;
                        moved.Add(new FoliageInstanceGroup(GrassRef(From), m, list.clearWhenBaked[a][b]));
                        tile.removeInstance(list, a, b);
                    }
                if (moved.Count == 0) continue;
                grassUndo[tile] = moved;
                foreach (var g in moved) tile.addInstance(new FoliageInstanceGroup(GrassRef(To), g.matrix, g.clearWhenBaked));
                n += moved.Count;
            }
            grassTo = To;
            return n;
        }

        private Asset grassTo;

        public bool CanUndo => Kind == 0 ? workTotal > 0 && !Busy : Kind == 1 ? treeUndo?.Count > 0 : grassUndo?.Count > 0;

        public void Undo()
        {
            if (Kind == 0)
            {
                EditorApi.SelectObjects(new Transform[0], false);
                LevelObjects.undo();
                workTotal = 0;
            }
            else if (Kind == 1)
            {
                foreach (var kv in treeUndo) TreeApi.ReplaceRegion(kv.Key, kv.Value);
                MarkTreesChanged();
                treeUndo = null;
            }
            else
            {
                foreach (var kv in grassUndo)
                {
                    if (kv.Key.instances.TryGetValue(GrassRef(grassTo), out var list))
                    {
                        var spots = new HashSet<Vector3>(kv.Value.Select(g => At(g.matrix)));
                        for (int a = list.matrices.Count - 1; a >= 0; a--)
                            for (int b = list.matrices[a].Count - 1; b >= 0; b--)
                                if (spots.Contains(At(list.matrices[a][b]))) kv.Key.removeInstance(list, a, b);
                    }
                    foreach (var g in kv.Value) kv.Key.addInstance(g);
                }
                grassUndo = null;
            }
            count = -1;
        }

        /// <summary>Trees whose mod is gone: invisible, but still in the map file.</summary>
        public int RemoveMissingTrees()
        {
            bool whole = WholeMap;
            WholeMap = true;
            var known = new Dictionary<Guid, bool>();
            int n = ReplaceTrees(t =>
            {
                if (!known.TryGetValue(t.Asset, out bool ok)) known[t.Asset] = ok = Assets.find(t.Asset) is ResourceAsset;
                return !ok;
            }, Guid.Empty);
            WholeMap = whole;
            return n;
        }

        public override void OnUpdate()
        {
            if (work.Count == 0) return;
            var sw = Stopwatch.StartNew();
            int now = LevelObjects.step;
            LevelObjects.step = workStep; // one undo step, however many frames it takes
            while (work.Count > 0 && sw.ElapsedMilliseconds < 8)
            {
                var o = work.Dequeue();
                var t = o.transform;
                if (t == null) continue;
                Vector3 p = t.position, s = t.localScale;
                var r = t.rotation;
                LevelObjects.registerRemoveObject(t);
                LevelObjects.registerAddObject(p, r, s, workTo, null);
            }
            LevelObjects.step = Mathf.Max(now, workStep);
            if (work.Count > 0) return;
            count = -1;
            Gui.Success(L.F("Replaced {0}", workTotal));
        }

        public override void OnDrawGizmos()
        {
            if (!WindowOpen || WholeMap) return;
            var c = EditorApi.CameraPosition;
            c.y = EditorApi.GroundHeight(c, c.y) + 1f;
            RuntimeGizmos.Get().Circle(c, Vector3.right, Vector3.forward, Radius, Theme.Accent, 0f, 64);
        }

        private static Asset FromSelection()
        {
            var sel = EditorApi.ObjectSelection;
            return sel != null && sel.Count > 0 ? EditorApi.FindObject(sel[0].transform)?.asset : null;
        }

        private Asset Nearest()
        {
            var c = EditorApi.CameraPosition;
            if (Kind == 0) return EditorApi.AllObjects().Where(o => o.asset != null).OrderBy(o => (EditorApi.ObjectPosition(o) - c).sqrMagnitude).FirstOrDefault()?.asset;
            if (Kind == 1)
            {
                var trees = new List<ResourceSpawnpoint>();
                LevelGround.GatherAllTrees(trees);
                return trees.Where(t => t.asset != null).OrderBy(t => (t.point - c).sqrMagnitude).FirstOrDefault()?.asset;
            }
            var tile = FoliageSystem.getTile(new FoliageCoord(Mathf.FloorToInt(c.x / FoliageSystem.TILE_SIZE), Mathf.FloorToInt(c.z / FoliageSystem.TILE_SIZE)));
            return tile == null || tile.instances.Count == 0 ? null
                : Assets.find(tile.instances.OrderBy(kv => kv.Value.matrices.SelectMany(g => g).Select(m => (At(m) - c).sqrMagnitude).DefaultIfEmpty(float.MaxValue).Min()).First().Key);
        }

        public override void DrawWindow()
        {
            int kind = Gui.Segment(Kind, Kinds, 100);
            if (kind != Kind && !Busy)
            {
                Kind = kind;
                From = To = null;
                choosing = 0;
                count = -1;
            }
            Slot("Replace", 1, From);
            Slot("With", 2, To);
            if (choosing > 0)
            {
                GUILayout.BeginHorizontal();
                if (Kind == 0 && GUILayout.Button(L.T("Use selected"))) Choose(FromSelection());
                if (GUILayout.Button(L.T("Use nearest"))) Choose(Nearest());
                GUILayout.EndHorizontal();
                var picked = pickers[Kind].Draw(230f);
                if (picked != null) Choose(picked);
            }

            Gui.Section("Where");
            int where = Gui.Segment(WholeMap ? 0 : 1, new[] { "Whole map", "Around the camera" });
            if ((where == 0) != WholeMap)
            {
                WholeMap = where == 0;
                count = -1;
            }
            if (!WholeMap) Radius = Gui.Slider("Radius", Radius, 5f, 1000f, "0 m");

            GUILayout.BeginHorizontal();
            GUI.enabled = From != null;
            if (GUILayout.Button(L.T("Count"))) count = Count();
            GUI.enabled = From != null && To != null && From != To && !Busy;
            if (Gui.PrimaryButton(L.T("Replace"))) Run();
            GUI.enabled = CanUndo;
            if (GUILayout.Button(L.T("Undo"))) Undo();
            GUI.enabled = true;
            GUILayout.EndHorizontal();
            if (Busy) GUILayout.Label(L.F("Replacing: {0} left", work.Count));
            else if (count >= 0) GUILayout.Label(L.F("{0} found", count));

            if (Kind != 1) return;
            Gui.Separator();
            if (GUILayout.Button(L.T("Remove trees from missing mods"))) Gui.Toast(L.F("Removed {0}", RemoveMissingTrees()));
        }

        private void Choose(Asset a)
        {
            if (a == null) return;
            if (choosing == 1) From = a;
            else To = a;
            choosing = choosing == 1 && To == null ? 2 : 0;
            count = -1;
        }

        private void Slot(string label, int which, Asset a)
        {
            GUILayout.BeginHorizontal();
            GUILayout.Label(L.T(label), GUILayout.Width(64));
            var r = GUILayoutUtility.GetRect(150, 40, GUILayout.ExpandWidth(true));
            bool clicked = a != null ? AssetPicker.Row(r, a, choosing == which) : GUI.Button(r, L.T("Click to choose"));
            if (clicked) choosing = choosing == which ? 0 : which;
            GUILayout.EndHorizontal();
        }
    }
}
