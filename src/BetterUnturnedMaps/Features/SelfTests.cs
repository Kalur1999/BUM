using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using BetterUnturnedMaps.Collab.Sync;
using BetterUnturnedMaps.Core;
using HarmonyLib;
using SDG.Framework.Devkit;
using SDG.Framework.Devkit.Transactions;
using SDG.Framework.Foliage;
using SDG.Framework.Landscapes;
using SDG.Unturned;
using UnityEngine;

namespace BetterUnturnedMaps.Features
{
    /// <summary>In-game self tests and helper commands used by the dev command runner.</summary>
    internal static partial class SelfTests
    {
        private static List<string> results;
        private static Collab.Net.SteamConnection steamA, steamB;
        private static float steamStart;
        private static readonly List<byte[]> steamExpected = new List<byte[]>();

        private static void Check(bool ok, string what)
        {
            results.Add((ok ? "PASS " : "FAIL ") + what);
        }

        public static List<string> Run(string name, DevCommandsFeature dev)
        {
            results = new List<string>();
            if (!Bum.IsEditorReady)
            {
                results.Add("FAIL not in editor");
                return results;
            }
            var all = name == "all";
            Try("spawns", all || name == "spawns", TestSpawns);
            Try("clipboard", all || name == "clipboard", TestClipboard);
            Try("search", all || name == "search", TestSearch);
            Try("stamp", all || name == "stamp", TestStamp);
            Try("serialize", all || name == "serialize", TestSerialize);
            Try("tables", all || name == "tables", TestTables);
            Try("undo", all || name == "undo", TestUndo);
            Try("lighting", all || name == "lighting", TestLighting);
            Try("limits", all || name == "limits", TestLimits);
            Try("files", all || name == "files", TestFiles);
            Try("plans", all || name == "plans", TestPlans);
            Try("collections", all || name == "collections", TestCollections);
            Try("roads", all || name == "roads", TestRoads);
            Try("objecttools", all || name == "objecttools", TestObjectsTools);
            Try("trees", all || name == "trees", TestTrees);
            Try("land", all || name == "land", TestLand);
            Try("mapsettings", all || name == "mapsettings", TestSettingsFile);
            Try("loot", all || name == "loot", TestLoot);
            int fail = results.Count(r => r.StartsWith("FAIL"));
            results.Add($"SUMMARY {name}: {results.Count - fail} passed, {fail} failed");
            return results;
        }

        private static void Try(string n, bool run, System.Action a)
        {
            if (!run) return;
            try { a(); }
            catch (Exception e)
            {
                results.Add("FAIL " + n + " threw " + e.GetType().Name + ": " + e.Message + " @ " + e.StackTrace?.Split('\n').FirstOrDefault()?.Trim());
                Log.Exception(e, "selftest " + n);
            }
        }

        public static Vector3 GroundAhead(float dist = 30f)
        {
            var cam = EditorApi.Camera.transform;
            var fwd = cam.forward;
            fwd.y = 0;
            if (fwd.sqrMagnitude < 0.01f) fwd = Vector3.forward;
            var p = cam.position + fwd.normalized * dist;
            p.y = EditorApi.GroundHeight(p, cam.position.y);
            return p;
        }

        // ---- Spawns ------------------------------------------------------------------------------------

        private static void TestSpawns()
        {
            var tool = Bum.Get<SpawnTool>();
            if (SpawnApi.TableCount(SpawnKind.Item) == 0)
            {
                LevelItems.addTable("BUM test table");
                SpawnTables.AfterTablesChanged(SpawnKind.Item);
            }
            int before = SpawnApi.Count(SpawnKind.Item);
            var c = GroundAhead();
            var list = new List<SpawnInfo>();
            for (int i = 0; i < 12; i++)
                list.Add(new SpawnInfo { Kind = SpawnKind.Item, Type = 0, Point = c + new Vector3((i % 4) * 2f, 0, (i / 4) * 2f) });
            tool.Kind = SpawnKind.Item;
            tool.AddSpawns(list, "test add");
            Check(SpawnApi.Count(SpawnKind.Item) == before + 12, "add 12 item spawns");
            tool.SelectInArea(c - new Vector3(0.5f, 0, 0.5f), c + new Vector3(6.5f, 0, 4.5f));
            Check(tool.Selection.Count == 12, "area select picks 12 (got " + tool.Selection.Count + ")");

            // Screen box select over the same spawns
            var cam = EditorApi.Camera;
            var pts = tool.Selection.Select(s => (Vector2)cam.WorldToScreenPoint(s.MarkerPosition)).ToList();
            tool.ClearSelection();
            var min = new Vector2(pts.Min(p => p.x) - 2, pts.Min(p => p.y) - 2);
            var max = new Vector2(pts.Max(p => p.x) + 2, pts.Max(p => p.y) + 2);
            tool.FinishBox(min, max, false, false);
            Check(tool.Selection.Count >= 12, "screen box select picks >= 12 (got " + tool.Selection.Count + ")");
            tool.SelectInArea(c - new Vector3(0.5f, 0, 0.5f), c + new Vector3(6.5f, 0, 4.5f));

            tool.MoveSelection(new Vector3(10, 0, 0));
            Check(tool.Selection.All(s => s.Point.x > c.x + 9.9f), "move selection +10x");
            Check(SpawnApi.Count(SpawnKind.Item) == before + 12, "count unchanged after move");

            if (SpawnApi.TableCount(SpawnKind.Item) > 1)
            {
                tool.Retype(1);
                Check(tool.Selection.All(s => s.Type == 1), "retype selection to table 1");
                tool.Undo();
                Check(tool.Selection.All(s => s.Type == 0), "undo retype");
            }
            tool.RotateSelection(90f);
            Check(tool.Selection.Count == 12, "rotate keeps 12");
            tool.Undo();
            tool.Undo();
            Check(tool.Selection.All(s => Mathf.Abs(s.Point.x - c.x) < 6.6f), "undo move");
            tool.DeleteSelected();
            Check(SpawnApi.Count(SpawnKind.Item) == before, "delete returns to original count");
            tool.Undo();
            Check(SpawnApi.Count(SpawnKind.Item) == before + 12, "undo delete");
            tool.DeleteSelected();
            Check(SpawnApi.Count(SpawnKind.Item) == before, "cleanup");
        }

        // ---- Clipboard ---------------------------------------------------------------------------------

        public static ObjectAsset AnyObjectAsset()
        {
            foreach (var lo in EditorApi.AllObjects())
                if (lo.asset != null && lo.transform != null) return lo.asset;
            var list = new List<ObjectAsset>();
            Assets.find(list);
            return list.FirstOrDefault(a => a != null && a.type != EObjectType.NPC);
        }

        private static void TestClipboard()
        {
            var clip = Bum.Get<ClipboardFeature>();
            var c = GroundAhead(40f);
            // A kill volume and an object
            var vol = DevkitSerializer.Create(typeof(KillVolume), 0, null) as KillVolume;
            vol.transform.position = c + Vector3.up * 2f;
            vol.transform.localScale = new Vector3(6, 3, 4);
            vol.transform.rotation = Quaternion.Euler(0, 30, 0);
            int volumesBefore = EditorApi.DevkitItems().Count(i => i is KillVolume);

            var asset = AnyObjectAsset();
            Check(asset != null, "found an object asset (" + asset?.objectName + ")");
            LevelObjects.step++;
            var objT = asset != null ? LevelObjects.registerAddObject(c + new Vector3(3, 0, 0), Quaternion.Euler(-90, 0, 0), Vector3.one, asset, null) : null;
            int objectsBefore = EditorApi.AllObjects().Count();

            DevkitSelectionManager.clear();
            DevkitSelectionManager.add(new DevkitSelection(vol.gameObject, null));
            if (objT != null) EditorApi.SelectObjects(new[] { objT }, false);
            Bum.Get<SpawnTool>().ClearSelection();
            Check(clip.Copy(), "copy selection");
            Check(clip.Clip.Devkit.Count == 1, "clip has 1 volume");
            Check(clip.Clip.Objects.Count == (objT != null ? 1 : 0), "clip has object");

            clip.PasteYaw = 90f;
            clip.PasteAt(c + new Vector3(0, 0, 25));
            int volumesAfter = EditorApi.DevkitItems().Count(i => i is KillVolume);
            Check(volumesAfter == volumesBefore + 1, $"paste created a volume ({volumesBefore}->{volumesAfter})");
            Check(EditorApi.AllObjects().Count() == objectsBefore + (objT != null ? 1 : 0), "paste created object");
            var pasted = EditorApi.DevkitItems().OfType<KillVolume>().OrderByDescending(v => v.instanceID).First();
            Check((pasted.transform.localScale - vol.transform.localScale).sqrMagnitude < 1e-4f, "pasted volume keeps scale " + pasted.transform.localScale);
            Check(Mathf.Abs(Mathf.DeltaAngle(pasted.transform.eulerAngles.y, 120f)) < 0.5f, "pasted volume rotated by 90 (yaw " + pasted.transform.eulerAngles.y + ")");
            Check(pasted.instanceID != vol.instanceID && pasted.instanceID != 0, "pasted volume got new id " + pasted.instanceID);

            // Clipboard survives a reload (file)
            var reread = Newtonsoft.Json.JsonConvert.DeserializeObject<ClipData>(System.IO.File.ReadAllText(System.IO.Path.Combine(Bum.DataDir, "clipboard.json")));
            Check(reread != null && reread.Devkit.Count == 1, "clipboard persisted to disk");

            // Cleanup
            clip.PasteYaw = 0;
            foreach (var go in new[] { vol.gameObject, pasted.gameObject })
            {
                DevkitSelectionManager.remove(new DevkitSelection(go, null));
                go.SetActive(false);
                UnityEngine.Object.Destroy(go);
            }
            EditorApi.SelectObjects(new Transform[0], false);
            if (objT != null)
            {
                LevelObjects.removeObject(objT);
                var last = EditorApi.AllObjects().OrderByDescending(o => o.instanceID).FirstOrDefault();
                if (last?.transform != null && last.asset == asset) LevelObjects.removeObject(last.transform);
            }
            Check(EditorApi.AllObjects().Count() == objectsBefore - (objT != null ? 1 : 0), "cleanup objects");
        }

        // ---- Search ------------------------------------------------------------------------------------

        private static void TestSearch()
        {
            var s = Bum.Get<SearchFeature>();
            var anyObj = EditorApi.AllObjects().FirstOrDefault(o => o.asset != null && o.transform != null);
            if (anyObj != null)
            {
                int n = s.Run(anyObj.asset.objectName);
                Check(n > 0, "search by name finds '" + anyObj.asset.objectName + "' (" + n + ")");
                n = s.Run(anyObj.id.ToString());
                Check(n > 0, "search by asset id " + anyObj.id + " (" + n + ")");
                n = s.Run("#" + anyObj.instanceID);
                Check(n >= 1 && s.Results[0].Kind == SearchFeature.ResultKind.Object, "search by #instanceId");
            }
            else results.Add("SKIP search objects (map has no objects)");
            int dk = s.Run("type:volume");
            Check(dk >= 0, "type: search ran (" + dk + ")");
            s.Results.Clear();
        }

        // ---- Terrain stamp -------------------------------------------------------------------------------

        private static void TestStamp()
        {
            if (!TerrainApi.HasLandscape)
            {
                results.Add("SKIP stamp (no landscape)");
                return;
            }
            var st = Bum.Get<TerrainStampFeature>();
            var c = GroundAhead(60f);
            float x0 = Mathf.Floor(c.x / 4f) * 4f, z0 = Mathf.Floor(c.z / 4f) * 4f;
            st.SetRegion(x0, z0, x0 + 32, z0 + 48);
            bool[] prev = { st.CopyObjects, st.CopyDevkit, st.CopySpawns, st.CopyFoliage };
            st.CopyObjects = st.CopyDevkit = st.CopySpawns = st.CopyFoliage = false;
            Check(st.CopyRegion(), "copy 32x48 region");
            st.CopyObjects = prev[0]; st.CopyDevkit = prev[1]; st.CopySpawns = prev[2]; st.CopyFoliage = prev[3];
            var stamp = st.Stamp;
            Check(stamp.W == 9 && stamp.H == 13, $"stamp grid 9x13 (got {stamp.W}x{stamp.H})");
            Check(stamp.HasHeights && !float.IsNaN(stamp.Heights[0]), "heights captured");

            // Save/load round trip
            var bytes = stamp.ToBytes();
            var back = TerrainStamp.FromBytes(bytes);
            Check(back.W == stamp.W && back.Heights.SequenceEqual(stamp.Heights) && back.Materials.Count == stamp.Materials.Count, "stamp file round trip");

            // Paste 200m away, rotated 90, absolute heights, no falloff; then verify and undo.
            var target = new Vector3(x0 + 200f + 24f, 0, z0 + 16f);
            var oldRot = st.Rotation; var oldFall = st.Falloff; var oldMode = st.Heights; var oldContent = st.PasteContent; var oldFol = st.PasteFoliage;
            st.Rotation = 1; st.Falloff = 0; st.Heights = TerrainStampFeature.HeightMode.Absolute; st.PasteContent = false; st.PasteFoliage = false;
            float beforeAt = Sample(target.x, target.z);
            st.Paste(target);
            // With rot=1 footprint is 48 (X) x 32 (Z). Sample stamp local (u,v)=(8,4) → world dx = Lz - v = 44, dz = u = 8
            float minX = Mathf.Round((target.x - 48f / 2f) / 4f) * 4f, minZ = Mathf.Round((target.z - 32f / 2f) / 4f) * 4f;
            float expected = stamp.HeightAt(8, 4);
            float got = Sample(minX + (48 - 4), minZ + 8);
            Check(Mathf.Abs(expected - got) < 0.05f, $"rotated paste height matches ({expected:0.###} vs {got:0.###})");
            var undone = DevkitTransactionManager.undo();
            Landscape.applyLOD();
            float afterUndo = Sample(target.x, target.z);
            Check(undone != null && Mathf.Abs(afterUndo - beforeAt) < 0.01f, $"undo restores terrain ({beforeAt:0.###} vs {afterUndo:0.###})");
            st.Rotation = oldRot; st.Falloff = oldFall; st.Heights = oldMode; st.PasteContent = oldContent; st.PasteFoliage = oldFol;
        }

        private static float Sample(float x, float z) => TerrainApi.SampleHeight01(x, z, out var h) ? TerrainApi.ToWorldY(h) : float.NaN;

        // ---- Serialization fidelity ---------------------------------------------------------------------

        private static void TestSerialize()
        {
            int n = 0, bad = 0;
            foreach (var item in EditorApi.DevkitItems().ToList())
            {
                if (DevkitSerializer.IsExcluded(item)) continue;
                if (n >= 60) break;
                n++;
                var text = DevkitSerializer.Serialize(item);
                var copy = DevkitSerializer.Create(item.GetType(), 0, text);
                var text2 = DevkitSerializer.Serialize(copy);
                if (text != text2)
                {
                    bad++;
                    if (bad <= 3) results.Add("DIFF " + item.GetType().Name + ":\n" + text + "\n---\n" + text2);
                }
                var go = DevkitSerializer.GetGameObject(copy);
                go.SetActive(false);
                UnityEngine.Object.Destroy(go);
            }
            Check(bad == 0, $"devkit serialize round-trip for {n} items ({bad} differ)");
        }

        private static void TestTables()
        {
            foreach (var k in SpawnApi.AllKinds)
            {
                if (!SpawnApi.HasTables(k)) continue;
                var a = SpawnTables.Serialize(k);
                SpawnTables.Apply(a);
                var b = SpawnTables.Serialize(k);
                Check(a.SequenceEqual(b), $"{k} tables round trip ({SpawnApi.TableCount(k)} tables, {a.Length} bytes)");
            }
        }

        // ---- Fingerprint (compare two collab peers) ------------------------------------------------------

        private sealed class Fnv
        {
            private ulong h = 14695981039346656037UL;
            public void Add(byte b) { h ^= b; h *= 1099511628211UL; }
            public void Add(int v) { for (int i = 0; i < 4; i++) Add((byte)(v >> (i * 8))); }
            public void Add(uint v) => Add((int)v);
            public void Add(float f) => Add(BitConverter.ToInt32(BitConverter.GetBytes(f), 0));
            public void AddRounded(float f, float q) => Add(Mathf.RoundToInt(f / q));
            public void Add(string s) { foreach (var c in s ?? "") { Add((byte)c); Add((byte)(c >> 8)); } }
            public void Add(Vector3 v, float q) { AddRounded(v.x, q); AddRounded(v.y, q); AddRounded(v.z, q); }
            public string Hex => h.ToString("x16");
        }

        public static string Fingerprint()
        {
            var sb = new StringBuilder();
            var f = new Fnv();
            var objs = EditorApi.AllObjects().Where(o => o.transform != null).OrderBy(o => o.instanceID).ToList();
            foreach (var o in objs)
            {
                f.Add(o.instanceID);
                f.Add(o.GUID.ToString());
                f.Add(o.transform.position, 0.01f);
                // Unturned snaps near-axis-aligned rotations when loading, so peers differ by ~0.01 deg: hash 1 deg buckets.
                f.Add(o.transform.rotation.eulerAngles, 1f);
                f.Add(o.transform.localScale, 0.001f);
                f.Add(EditorApi.MaterialIndexRef(o).ToString());
            }
            sb.Append($"obj={objs.Count}:{f.Hex} ");

            f = new Fnv();
            var dks = EditorApi.DevkitItems().Where(i => !DevkitSerializer.IsExcluded(i)).OrderBy(i => i.instanceID).ToList();
            foreach (var i in dks)
            {
                f.Add(i.instanceID);
                f.Add(DevkitSerializer.Serialize(i));
            }
            sb.Append($"devkit={dks.Count}:{f.Hex} ");

            foreach (var k in SpawnApi.AllKinds)
            {
                f = new Fnv();
                var sp = SpawnApi.Enumerate(k).OrderBy(s => s.Point.x).ThenBy(s => s.Point.z).ThenBy(s => s.Point.y).ToList();
                foreach (var s in sp)
                {
                    f.Add(s.Type);
                    f.Add(s.Point, 0.001f);
                }
                if (SpawnApi.HasTables(k)) foreach (var b in SpawnTables.Serialize(k)) f.Add(b);
                sb.Append($"{k}={sp.Count}:{f.Hex.Substring(0, 8)} ");
            }

            f = new Fnv();
            int tiles = 0;
            if (TerrainApi.Tiles != null)
                foreach (var kv in TerrainApi.Tiles.OrderBy(t => t.Key.x).ThenBy(t => t.Key.y))
                {
                    tiles++;
                    var t = kv.Value;
                    f.Add(kv.Key.x); f.Add(kv.Key.y);
                    for (int i = 0; i < TerrainApi.HRes; i++)
                        for (int j = 0; j < TerrainApi.HRes; j++) f.Add(Mathf.RoundToInt(t.heightmap[i, j] * 65535f));
                    for (int i = 0; i < TerrainApi.SRes; i++)
                        for (int j = 0; j < TerrainApi.SRes; j++)
                        {
                            for (int l = 0; l < TerrainApi.Layers; l++) f.Add((byte)Mathf.RoundToInt(t.splatmap[i, j, l] * 255f));
                            f.Add((byte)(t.holes[i, j] ? 1 : 0));
                        }
                    for (int l = 0; l < TerrainApi.Layers; l++) f.Add(t.materials[l].GUID.ToString());
                }
            sb.Append($"terrain={tiles}:{f.Hex} ");

            f = new Fnv();
            var roads = RoadSync.Roads;
            if (roads != null) foreach (var r in roads) foreach (var b in RoadSync.SerializeRoad(r)) f.Add(b);
            sb.Append($"roads={roads?.Count ?? 0}:{f.Hex.Substring(0, 8)} ");

            f = new Fnv();
            var trees = new List<ResourceSpawnpoint>();
            LevelGround.GatherAllTrees(trees);
            var tl = trees.Where(t => t != null).OrderBy(t => t.point.x).ThenBy(t => t.point.z).ThenBy(t => t.point.y).ToList();
            foreach (var t in tl)
            {
                f.Add(t.guid.ToString());
                f.Add(t.point, 0.01f);
                f.Add(t.angle.eulerAngles, 1f);
                f.Add(t.scale, 0.001f);
            }
            sb.Append($"trees={tl.Count}:{f.Hex.Substring(0, 8)}");
            return sb.ToString();
        }

        // ---- Helper commands for multi-instance tests ---------------------------------------------------

        public static bool TryCommand(string c, string[] parts, string rest, DevCommandsFeature dev)
        {
            float F(int i, float d) => parts.Length > i ? float.Parse(parts[i], CultureInfo.InvariantCulture) : d;
            switch (c)
            {
                case "addobj":
                {
                    var asset = AnyObjectAsset();
                    var p = GroundAhead(F(1, 30f));
                    LevelObjects.step++;
                    var t = LevelObjects.registerAddObject(p, Quaternion.Euler(-90, F(2, 0f), 0), Vector3.one, asset, null);
                    var lo = EditorApi.FindObject(t);
                    dev.Out("addobj " + asset?.objectName + " id #" + lo?.instanceID + " at " + p);
                    return true;
                }
                case "moveobj":
                {
                    var lo = EditorApi.AllObjects().Where(o => o.transform != null).OrderByDescending(o => o.instanceID).FirstOrDefault();
                    if (lo == null) return true;
                    var t = lo.transform;
                    var to = t.position + new Vector3(F(1, 5f), 0, F(2, 0f));
                    LevelObjects.registerTransformObject(t, to, t.rotation, t.localScale, t.position, t.rotation, t.localScale);
                    dev.Out("moved #" + lo.instanceID + " to " + to);
                    return true;
                }
                case "delobj":
                {
                    var lo = EditorApi.AllObjects().Where(o => o.transform != null).OrderByDescending(o => o.instanceID).FirstOrDefault();
                    if (lo == null) return true;
                    LevelObjects.step++;
                    LevelObjects.registerRemoveObject(lo.transform);
                    dev.Out("removed #" + lo.instanceID);
                    return true;
                }
                case "addvol":
                {
                    var p = GroundAhead(F(1, 35f));
                    DevkitTransactionManager.beginTransaction("test");
                    var vol = DevkitSerializer.Create(typeof(KillVolume), 0, null) as KillVolume;
                    vol.transform.position = p + Vector3.up * 2;
                    vol.transform.localScale = new Vector3(5, 4, 5);
                    DevkitTransactionUtility.recordInstantiation(vol.gameObject);
                    DevkitTransactionManager.endTransaction();
                    dev.Out("addvol #" + vol.instanceID + " at " + p);
                    return true;
                }
                case "scalevol":
                {
                    var v = EditorApi.DevkitItems().OfType<KillVolume>().OrderByDescending(x => x.instanceID).FirstOrDefault();
                    if (v != null)
                    {
                        v.transform.localScale *= F(1, 2f);
                        dev.Out("scaled #" + v.instanceID + " to " + v.transform.localScale);
                    }
                    return true;
                }
                case "delvol":
                {
                    var v = EditorApi.DevkitItems().OfType<KillVolume>().OrderByDescending(x => x.instanceID).FirstOrDefault();
                    if (v != null)
                    {
                        DevkitTransactionManager.beginTransaction("test delete");
                        DevkitTransactionUtility.recordDestruction(v.gameObject);
                        DevkitTransactionManager.endTransaction();
                        dev.Out("deleted volume #" + v.instanceID);
                    }
                    return true;
                }
                case "addspawns":
                {
                    int n = (int)F(1, 5);
                    if (SpawnApi.TableCount(SpawnKind.Item) == 0) return true;
                    var p = GroundAhead(25f);
                    var list = new List<SpawnInfo>();
                    for (int i = 0; i < n; i++) list.Add(new SpawnInfo { Kind = SpawnKind.Item, Type = 0, Point = p + new Vector3(i * 1.5f, 0, 0) });
                    Bum.Get<SpawnTool>().AddSpawns(list, "dev");
                    dev.Out("added " + n + " item spawns at " + p);
                    return true;
                }
                case "vanillaspawn":
                {
                    if (SpawnApi.TableCount(SpawnKind.Item) == 0) return true;
                    EditorSpawns.selectedItem = 0;
                    var p = GroundAhead(F(1, 20f));
                    LevelItems.addSpawn(p);
                    dev.Out("vanilla item spawn at " + p);
                    return true;
                }
                case "raise":
                {
                    var p = GroundAhead(F(1, 50f));
                    float r = F(2, 12f), amount = F(3, 6f);
                    var b = new Bounds(p, new Vector3(r * 2, 4096, r * 2));
                    DevkitTransactionManager.beginTransaction("test raise");
                    Landscape.clearHeightmapTransactions();
                    Landscape.writeHeightmap(b, (tc, hc, wp, cur) =>
                    {
                        float d = new Vector2(wp.x - p.x, wp.z - p.z).magnitude;
                        if (d > r) return cur;
                        return cur + amount / TerrainApi.TileHeight * (1f - d / r);
                    });
                    DevkitTransactionManager.endTransaction();
                    Landscape.applyLOD();
                    dev.Out("raised terrain at " + p);
                    return true;
                }
                case "paint":
                {
                    var p = GroundAhead(F(1, 50f));
                    float r = F(2, 10f);
                    int layer = (int)F(3, 1);
                    var b = new Bounds(p, new Vector3(r * 2, 4096, r * 2));
                    Landscape.clearSplatmapTransactions();
                    Landscape.writeSplatmap(b, (tc, sc, wp, w) =>
                    {
                        if (new Vector2(wp.x - p.x, wp.z - p.z).magnitude > r) return;
                        for (int l = 0; l < w.Length; l++) w[l] = l == layer ? 1f : 0f;
                    });
                    dev.Out("painted layer " + layer + " at " + p);
                    return true;
                }
                case "stampcopy":
                {
                    var st = Bum.Get<TerrainStampFeature>();
                    var p = GroundAhead(F(1, 60f));
                    st.SetRegion(p.x - 32, p.z - 32, p.x + 32, p.z + 32);
                    st.CopyRegion();
                    dev.Out("stamp " + st.Stamp?.Summary);
                    return true;
                }
                case "stamppaste":
                {
                    var st = Bum.Get<TerrainStampFeature>();
                    var p = GroundAhead(F(1, 160f));
                    st.Rotation = (int)F(2, 0) % 4;
                    dev.Out(st.Paste(p));
                    return true;
                }
                case "stampat":
                {
                    var st = Bum.Get<TerrainStampFeature>();
                    st.SetRegion(F(1, 0), F(2, 0), F(3, 64), F(4, 64));
                    st.CopyRegion();
                    dev.Out("stamp " + st.Stamp?.Summary);
                    return true;
                }
                case "stampnearroad":
                {
                    // Region around the middle joint of the first road with 3+ joints.
                    float half = F(1, 96f) / 2f;
                    var road = RoadSync.Roads?.FirstOrDefault(r => r.joints.Count >= 3);
                    if (road == null) { dev.Out("no road"); return true; }
                    var mid = road.joints[road.joints.Count / 2].vertex;
                    var st = Bum.Get<TerrainStampFeature>();
                    st.SetRegion(mid.x - half, mid.z - half, mid.x + half, mid.z + half);
                    st.CopyRegion();
                    dev.Out($"stamp region {st.MinX} {st.MinZ} {st.MaxX} {st.MaxZ}: {st.Stamp?.Summary}");
                    return true;
                }
                case "stamppasteat":
                {
                    var st = Bum.Get<TerrainStampFeature>();
                    st.Rotation = (int)F(3, 0) % 4;
                    dev.Out(st.Paste(new Vector3(F(1, 0), 0, F(2, 0))));
                    return true;
                }
                case "stampmove":
                    dev.Out(Bum.Get<TerrainStampFeature>().MoveLast(F(1, 0), F(2, 0), F(3, 0), (int)F(4, 0), F(5, 0) > 0.5f));
                    return true;
                case "stampremove":
                    Bum.Get<TerrainStampFeature>().RemoveLast();
                    dev.Out("stamp removed");
                    return true;
                case "areainfo":
                {
                    var rect = Rect.MinMaxRect(F(1, 0), F(2, 0), F(3, 64), F(4, 64));
                    var all = new List<ResourceSpawnpoint>();
                    LevelGround.GatherAllTrees(all);
                    int trees = all.Count(t => t != null && rect.Contains(new Vector2(t.point.x, t.point.z)));
                    int joints = RoadSync.Roads?.Sum(r => r.joints.Count(j => rect.Contains(new Vector2(j.vertex.x, j.vertex.z)))) ?? 0;
                    int objs = EditorApi.AllObjects().Count(o => o.transform != null && rect.Contains(new Vector2(o.transform.position.x, o.transform.position.z)));
                    double hs = 0;
                    int hn = 0;
                    for (float x = rect.xMin; x <= rect.xMax; x += 4)
                        for (float z = rect.yMin; z <= rect.yMax; z += 4)
                            if (TerrainApi.SampleHeight01(x, z, out var h)) { hs += TerrainApi.ToWorldY(h); hn++; }
                    dev.Out($"area trees={trees} roadJoints={joints} objects={objs} avgHeight={(hn > 0 ? hs / hn : 0):0.000}");
                    return true;
                }
                case "open-all":
                    foreach (var f in Bum.Features) f.WindowOpen = f.Id == rest || rest == "";
                    return true;
                case "spawnselect":
                {
                    var tool = Bum.Get<SpawnTool>();
                    tool.Active = true;
                    tool.AllKinds = true;
                    var p = GroundAhead(25f);
                    tool.SelectInArea(p - new Vector3(F(1, 30f), 0, F(1, 30f)), p + new Vector3(F(1, 30f), 0, F(1, 30f)));
                    dev.Out("selected " + tool.Selection.Count + " spawns");
                    return true;
                }
                case "steamloop":
                {
                    if (!Collab.Net.SteamNet.CreateLoopbackPair(out var a, out var b)) { dev.Out("FAIL steam loopback pair"); return true; }
                    steamA = a;
                    steamB = b;
                    steamExpected.Clear();
                    var rnd = new System.Random(1234);
                    var sizes = new[] { 10, 300, 70000, 300000, 3 * 1024 * 1024, 5, 1024 * 1024 };
                    foreach (var size in sizes)
                    {
                        var payload = new byte[size];
                        rnd.NextBytes(payload);
                        var w = new Collab.Net.PacketWriter(Collab.Net.Msg.Chat, 7, size + 16).Bytes(payload);
                        steamExpected.Add(payload);
                        a.Send(w);
                    }
                    steamStart = Time.realtimeSinceStartup;
                    dev.Out("steam loopback: queued " + sizes.Length + " frames, " + sizes.Sum() / 1024 + " KB");
                    return true;
                }
                case "steamcheck":
                {
                    if (steamB == null) { dev.Out("FAIL no loopback"); return true; }
                    int got = 0, ok = 0;
                    while (steamB.Incoming.TryDequeue(out var p))
                    {
                        var r = new Collab.Net.PacketReader(p);
                        var data = r.Bytes();
                        if (got < steamExpected.Count && r.Origin == 7 && data.SequenceEqual(steamExpected[got])) ok++;
                        got++;
                    }
                    dev.Out("sender: " + steamA.RateInfo() + " | receiver: " + steamB.RateInfo());
                    float secs = Time.realtimeSinceStartup - steamStart;
                    dev.Out((ok == steamExpected.Count && got == ok ? "PASS" : "FAIL") + $" steam loopback: {ok}/{steamExpected.Count} frames intact (received {got}), received {steamB.BytesReceived / 1024} KB, queued left {steamA.QueuedBytes}, ~{steamB.BytesReceived / 1024f / Mathf.Max(0.01f, secs):0} KB/s incl. wait");
                    steamA.Close("test done");
                    steamB.Close("test done");
                    return true;
                }
                case "addwsobj":
                {
                    ulong ws = ulong.Parse(parts[1]);
                    int n = parts.Length > 2 ? int.Parse(parts[2]) : 5;
                    var all = new List<ObjectAsset>();
                    Assets.find(all);
                    var pick = all.Where(a => a != null && AssetScanner.WorkshopOf(a) == ws && a.type != EObjectType.NPC).Take(n).ToList();
                    var p0 = GroundAhead(30f);
                    LevelObjects.step++;
                    for (int i = 0; i < pick.Count; i++)
                        LevelObjects.registerAddObject(p0 + new Vector3(i * 8f, 0, 0), Quaternion.Euler(-90, 0, 0), Vector3.one, pick[i], null);
                    dev.Out("placed " + pick.Count + " objects from workshop " + ws + ": " + string.Join(", ", pick.Select(a => a.objectName)));
                    return true;
                }
                case "wsorigins":
                {
                    var all = new List<ObjectAsset>();
                    Assets.find(all);
                    var groups = all.Where(a => a != null).GroupBy(a => AssetScanner.OriginName(a)).OrderByDescending(g => g.Count()).Take(12);
                    dev.Out("object asset origins: " + string.Join(" | ", groups.Select(g => g.Key + " = " + g.Count())));
                    return true;
                }
                case "assetsinfo":
                {
                    var refs = AssetScanner.ScanMap();
                    var missing = refs.Values.Where(r => r.Missing).ToList();
                    var sync = Collab.Sync.AssetSync.Instance;
                    var fix = missing.Where(m => sync != null && sync.KeyToWorkshop.ContainsKey(m.Key)).GroupBy(m => sync.KeyToWorkshop[m.Key]).Select(g => g.Key + " fixes " + g.Count());
                    int placeholders = EditorApi.AllObjects().Count(o => o.asset == null && o.placeholderTransform != null);
                    dev.Out($"assets: refs={refs.Count} missing={missing.Count} placeholders={placeholders} knownSources={sync?.Known.Count} fixable=[{string.Join("; ", fix)}] unknown={missing.Count(m => sync == null || !sync.KeyToWorkshop.ContainsKey(m.Key))}");
                    return true;
                }
                case "simoff":
                    Core.Patches.SimulateMissingPatch.HiddenWorkshopId = 0;
                    dev.Out("simulation off");
                    return true;
                case "refreshph":
                {
                    var f = Bum.Get<AssetsFeature>();
                    f.Scan();
                    dev.Out("refresh: " + f.RefreshPlaceholders());
                    return true;
                }
                case "cursortest":
                    dev.Out(UI.CursorOverlay.DebugDump(System.IO.Path.Combine(Bum.DataDir, "dev", "cursor.png")));
                    return true;
                case "inputstate":
                {
                    // Spawn tool select mode on: vanilla mouse should be blocked unless flying; report the gate.
                    var tool = Bum.Get<SpawnTool>();
                    bool prev = tool.Active;
                    tool.Active = true;
                    bool blockedWithTool = Core.Patches.InputPatches.BlockVanillaMouse;
                    tool.Active = prev;
                    dev.Out($"blockVanillaMouse(tool active, no RMB)={blockedWithTool} overWindows={UI.Gui.MouseOverOurWindows} typing={UI.Gui.TypingInOurField} flying={EditorApi.IsFlying}");
                    return true;
                }
                case "steaminfo":
                    dev.Out($"steam available={Collab.Net.SteamNet.Available} id={Collab.Net.SteamNet.MySteamId} relay={Collab.Net.SteamNet.RelayStatus()} friendsHosting={Collab.Net.SteamNet.Friends.Count}");
                    return true;
                case "hoststeam":
                    Collab.CollabSession.GetOrCreate().StartHost(0, "", tcp: false, steam: true);
                    if (parts.Length > 1) Collab.Net.SteamNet.ListenIP(ushort.Parse(parts[1]));
                    return true;
                case "joinsteamip":
                {
                    ushort port = ushort.Parse(parts[1]);
                    Collab.CollabSession.GetOrCreate().JoinWith(() => Collab.Net.SteamNet.ConnectIP(0x7F000001, port), "Connecting via Steam sockets (IP, dev)...", "");
                    return true;
                }
                case "ratetune":
                    dev.Out(Collab.Net.SteamNet.SetRateTuning(F(1, 1) > 0.5f));
                    return true;
                case "netsim":
                    dev.Out(Collab.Net.SteamNet.Simulate((int)F(1, 0), F(2, 0), (int)(F(3, 0) * 1024)));
                    return true;
                case "rateinfo":
                {
                    var s = Collab.CollabSession.Instance;
                    foreach (var p in s.Peers.Values)
                        if (p.Conn is Collab.Net.SteamConnection sc) dev.Out("peer " + p.Name + ": " + sc.RateInfo());
                    return true;
                }
                case "joinsteamself":
                    Collab.Net.SteamNet.AllowSelfConnect = true;
                    Collab.CollabSession.GetOrCreate().JoinSteam(ulong.Parse(string.IsNullOrEmpty(rest) ? Collab.Net.SteamNet.MySteamId.ToString() : rest), "");
                    return true;
                case "addtable":
                    LevelItems.addTable(string.IsNullOrEmpty(rest) ? "Test table" : rest);
                    SpawnTables.AfterTablesChanged(SpawnKind.Item);
                    dev.Out("item tables now " + SpawnApi.TableCount(SpawnKind.Item));
                    return true;
                case "renametable":
                    if (LevelItems.tables.Count > 0) LevelItems.tables[LevelItems.tables.Count - 1].name = rest;
                    return true;
                case "removetable":
                    EditorSpawns.selectedItem = (byte)Mathf.Max(0, LevelItems.tables.Count - 1);
                    LevelItems.removeTable();
                    dev.Out("removed last item table, now " + SpawnApi.TableCount(SpawnKind.Item));
                    return true;
                case "retype":
                {
                    var tool = Bum.Get<SpawnTool>();
                    tool.Kind = SpawnKind.Item;
                    tool.AllKinds = false;
                    var p = GroundAhead(25f);
                    tool.SelectInArea(p - new Vector3(15, 0, 15), p + new Vector3(15, 0, 15));
                    int n = tool.Selection.Count;
                    tool.Retype((byte)F(1, 1));
                    dev.Out("retyped " + n + " spawns");
                    return true;
                }
                case "movespawns":
                {
                    var tool = Bum.Get<SpawnTool>();
                    tool.AllKinds = true;
                    var p = GroundAhead(25f);
                    tool.SelectInArea(p - new Vector3(15, 0, 15), p + new Vector3(15, 0, 15));
                    tool.MoveSelection(new Vector3(F(1, 3f), 0, F(2, 3f)));
                    dev.Out("moved " + tool.Selection.Count + " spawns");
                    return true;
                }
                case "addroad":
                {
                    var p = GroundAhead(F(1, 40f));
                    EditorRoads.selected = 0;
                    LevelRoads.addRoad(p);
                    var road = RoadSync.Roads[RoadSync.Roads.Count - 1];
                    road.addVertex(1, p + new Vector3(30, 0, 10));
                    road.addVertex(2, p + new Vector3(60, 0, 0));
                    road.buildMesh();
                    dev.Out("added road with " + road.joints.Count + " joints at " + p);
                    return true;
                }
                case "addfoliage":
                {
                    AssetReference<FoliageInstancedMeshInfoAsset> aref = default;
                    bool found = false;
                    for (int x = 0; x < 64 && !found; x++)
                        for (int y = 0; y < 64 && !found; y++)
                        {
                            var t = FoliageSystem.getTile(new FoliageCoord(x, y));
                            if (t?.instances == null || t.instances.Count == 0) continue;
                            foreach (var k in t.instances.Keys) { aref = k; found = true; break; }
                        }
                    if (!found) { dev.Out("no foliage asset found"); return true; }
                    var p = GroundAhead(F(1, 30f));
                    int n = (int)F(2, 10);
                    for (int i = 0; i < n; i++)
                        FoliageSystem.addInstance(aref, p + new Vector3(i * 2f, 0, 0), Quaternion.identity, Vector3.one, false);
                    dev.Out("added " + n + " foliage instances");
                    return true;
                }
                case "clippaste":
                {
                    var v = EditorApi.DevkitItems().OfType<KillVolume>().OrderByDescending(x => x.instanceID).FirstOrDefault();
                    var clip = Bum.Get<ClipboardFeature>();
                    if (v != null)
                    {
                        DevkitSelectionManager.clear();
                        DevkitSelectionManager.add(new DevkitSelection(v.gameObject, null));
                    }
                    Bum.Get<SpawnTool>().ClearSelection();
                    EditorApi.SelectObjects(new Transform[0], false);
                    clip.Copy();
                    dev.Out(clip.PasteAt(GroundAhead(F(1, 45f))));
                    return true;
                }
                case "undoobj":
                    LevelObjects.undo();
                    dev.Out("vanilla object undo");
                    return true;
                case "undodevkit":
                    dev.Out("devkit undo: " + DevkitTransactionManager.undo()?.name);
                    return true;
                case "matobj":
                {
                    var lo = EditorApi.AllObjects().Where(o => o.transform != null).OrderByDescending(o => o.instanceID).FirstOrDefault();
                    if (lo == null) return true;
                    EditorApi.MaterialIndexRef(lo) = (int)F(1, 1);
                    AccessTools.Method(typeof(LevelObject), "ReapplyMaterialOverrides").Invoke(lo, null);
                    dev.Out("material index of #" + lo.instanceID + " = " + EditorApi.MaterialIndexRef(lo));
                    return true;
                }
                case "clashobj":
                {
                    // Replace the newest object with a different asset under the SAME instance id (resync clash test).
                    var lo = EditorApi.AllObjects().Where(o => o.transform != null && o.asset != null).OrderByDescending(o => o.instanceID).FirstOrDefault();
                    if (lo == null) return true;
                    var list = new List<ObjectAsset>();
                    Assets.find(list);
                    var other = list.FirstOrDefault(a => a != null && a.type != EObjectType.NPC && a.GUID != lo.GUID);
                    if (other == null) return true;
                    uint id = lo.instanceID;
                    var t = lo.transform;
                    var (pos, rot, scale) = (t.position, t.rotation, t.localScale);
                    LevelObjects.removeObject(t);
                    Collab.IdAllocator.ForcedObjectId = id;
                    try
                    {
#pragma warning disable CS0618
                        LevelObjects.addObject(pos, rot, scale, other.id, null, other.GUID, ELevelObjectPlacementOrigin.MANUAL);
#pragma warning restore CS0618
                    }
                    finally { Collab.IdAllocator.ForcedObjectId = 0; }
                    dev.Out("clashobj #" + id + " " + lo.asset.objectName + " -> " + EditorApi.FindObject(id)?.asset?.objectName);
                    return true;
                }
                case "localonly":
                {
                    // Run a command WITHOUT replicating it (simulates divergence for resync tests).
                    Collab.CollabSession.ApplyingRemote = true;
                    try { TryCommand(parts[1], parts.Skip(1).ToArray(), string.Join(" ", parts.Skip(2)), dev); }
                    finally { Collab.CollabSession.ApplyingRemote = false; }
                    return true;
                }
                case "search":
                    dev.Out("search '" + rest + "' -> " + Bum.Get<SearchFeature>().Run(rest));
                    return true;
                case "dumpdevkit":
                {
                    var sb = new StringBuilder();
                    foreach (var i in EditorApi.DevkitItems().Where(i => !DevkitSerializer.IsExcluded(i)).OrderBy(i => i.instanceID))
                        sb.AppendLine("#" + i.instanceID + " " + i.GetType().Name + " " + string.Join(" ", DevkitSerializer.Serialize(i).Split(new[] { (char)13, (char)10, (char)9 }, StringSplitOptions.RemoveEmptyEntries)));
                    var path = System.IO.Path.Combine(Bum.DataDir, "dev", "devkit_" + DevCommandsFeature.InstanceId + ".txt");
                    System.IO.File.WriteAllText(path, sb.ToString());
                    dev.Out("dumped devkit to " + path);
                    return true;
                }
                case "dumpobjs":
                {
                    var sb = new StringBuilder();
                    foreach (var o in EditorApi.AllObjects().Where(o => o.transform != null).OrderBy(o => o.instanceID))
                    {
                        var t = o.transform;
                        sb.AppendLine($"{o.instanceID} {o.GUID:N} {t.position.x:R} {t.position.y:R} {t.position.z:R} {t.rotation.x:R} {t.rotation.y:R} {t.rotation.z:R} {t.rotation.w:R} {t.localScale.x:R} {t.localScale.y:R} {t.localScale.z:R}");
                    }
                    var path = System.IO.Path.Combine(Bum.DataDir, "dev", "objs_" + DevCommandsFeature.InstanceId + ".txt");
                    System.IO.File.WriteAllText(path, sb.ToString());
                    dev.Out("dumped objects to " + path);
                    return true;
                }
                case "objtool":
                    EditorObjects.isBuilding = parts.Length < 2 || parts[1] != "0";
                    return true;
            }
            return TryEditingCommand(c, parts, rest, dev) || TryToolCommand(c, parts, rest, dev);
        }
    }
}
