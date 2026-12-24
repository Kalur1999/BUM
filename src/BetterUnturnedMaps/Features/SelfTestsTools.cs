using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using BetterUnturnedMaps.Collab.Sync;
using BetterUnturnedMaps.Core;
using SDG.Framework.Devkit.Transactions;
using SDG.Framework.Foliage;
using SDG.Framework.Landscapes;
using SDG.Unturned;
using UnityEngine;

namespace BetterUnturnedMaps.Features
{
    /// <summary>Tests and dev commands for the Tools window.</summary>
    internal static partial class SelfTests
    {
        // 6x5 pixels, 16-bit grey, every row with another filter.
        private const string TestPng = "iVBORw0KGgoAAAANSUhEUgAAAAYAAAAFEAAAAAATox55AAAAQklEQVR4nGNgYJB7b3sv5mz1nlmrGf20FTRgkMlP2z8lcG7QtWD+UA/mOWFW9TvnWO+wDrX5yAKSUZmrck2ZX8UDALMVFS+aEah5AAAAAElFTkSuQmCC";

        private static string TempFile(string name) => Path.Combine(Bum.DataDir, "dev", name);

        private static void TestFiles()
        {
            Directory.CreateDirectory(Path.Combine(Bum.DataDir, "dev"));
            string png = TempFile("test.png");
            File.WriteAllBytes(png, Convert.FromBase64String(TestPng));
            var h = HeightImage.Load(png, out int w, out int rows);
            bool same = w == 6 && rows == 5;
            for (int y = 0; same && y < rows; y++)
                for (int x = 0; x < w; x++)
                    if (Mathf.Abs(h[y * w + x] * 65535f - (x * 7919 + y * 20011 + x * y * 313) % 65536) > 0.6f) same = false;
            Check(same, "16-bit PNG heights are exact");
            File.WriteAllBytes(png, new byte[60]);
            bool refused = false;
            try { HeightImage.Load(png, out _, out _); }
            catch (InvalidDataException) { refused = true; }
            Check(refused, "a broken PNG is refused");
            File.Delete(png);

            Check(MapFilesFeature.Line("a,b", "say \"hi\"", 1.5f, "=1+1", -2) == "\"a,b\",\"say \"\"hi\"\"\",1.5,'=1+1,-2", "CSV line");
            MapFilesFeature.Export();
            Check(File.ReadLines(Path.Combine(MapFilesFeature.ExportDir, "objects.csv")).Count() == EditorApi.AllObjects().Count(o => o.transform != null) + 1, "every object is in the list");

            var some = EditorApi.AllObjects().Where(o => o.transform != null && o.transform.GetComponentInChildren<MeshRenderer>(true) != null).Take(3).Select(o => o.transform).ToList();
            int triangles = ModelExport.Save(some, Path.Combine(MapFilesFeature.ExportDir, "test"), "test");
            var obj = File.ReadAllLines(Path.Combine(MapFilesFeature.ExportDir, "test", "test.obj"));
            int vertices = obj.Count(l => l.StartsWith("v "));
            Check(triangles > 0 && obj.Count(l => l.StartsWith("f ")) == triangles && obj.Where(l => l.StartsWith("f ")).All(l => l.Substring(2).Split(' ', '/').All(n => int.Parse(n) >= 1 && int.Parse(n) <= vertices)),
                "model export, " + triangles + " triangles");
        }

        private static void TestPlans()
        {
            var plan = new CityPlan(4, 3, 3, 0f, 7);
            bool fits = true;
            int streets = 0, start = -1;
            for (int z = 0; z < plan.Height; z++)
                for (int x = 0; x < plan.Width; x++)
                {
                    int l = plan.Links(x, z);
                    if (l == 0) continue;
                    streets++;
                    start = z * plan.Width + x;
                    if ((l & CityPlan.N) != 0 && (plan.Links(x, z + 1) & CityPlan.S) == 0) fits = false;
                    if ((l & CityPlan.E) != 0 && (plan.Links(x + 1, z) & CityPlan.W) == 0) fits = false;
                    if (plan.At(x, z, out _) == CityPlan.Piece.None) fits = false;
                }
            Check(fits, "every street piece joins the next one");
            var seen = new HashSet<int> { start };
            var todo = new Stack<int>(seen);
            while (todo.Count > 0)
            {
                int at = todo.Pop(), x = at % plan.Width, z = at / plan.Width, l = plan.Links(x, z);
                foreach (var (bit, step) in new[] { (CityPlan.N, plan.Width), (CityPlan.S, -plan.Width), (CityPlan.E, 1), (CityPlan.W, -1) })
                    if ((l & bit) != 0 && seen.Add(at + step)) todo.Push(at + step);
            }
            Check(seen.Count == streets, "all streets are connected");

            var recipe = new TerrainRecipe { Seed = 5, Shape = TerrainShape.Mountains };
            var a = recipe.Build(80, 60, 4f);
            Check(UI.Theme.Readable(Color.black, Color.black) == Color.white && UI.Theme.Readable(Color.white, Color.white) == Color.black && UI.Theme.Readable(Color.white, Color.black) == Color.white, "text never disappears into the window colour");
            NativePanelTest();
            Check(UI.NativeUi.Homes.Values.SelectMany(x => x).All(id => Bum.Features.Count(f => f.Id == id) == 1), "every button in the game's tabs has a tool");
            Check(a.SequenceEqual(recipe.Build(80, 60, 4f)) && a.Min() == 0f && a.Max() == 1f, "random land repeats for the same seed");
            for (int i = 0; i < a.Length; i++) a[i] *= 200f;
            float Steep(float[] r) => Enumerable.Range(0, r.Length - 1).Where(i => i % 80 != 79).Max(i => Mathf.Abs(r[i + 1] - r[i]));
            float before = Steep(a);
            recipe.Erode(a, 80, 60, 4f);
            Check(Steep(a) < before, "erosion makes steep land less steep");

            Check(KeyCombo.Parse("Ctrl+Shift+K").ToString() == "Ctrl+Shift+K" && !KeyCombo.Parse("").IsSet && KeyCombo.Parse("F8").Equals(new KeyCombo { Key = KeyCode.F8 }), "hotkey text");
            Check(Hotkeys.All.Select(c => c.Id).Distinct().Count() == Hotkeys.All.Count && Hotkeys.All.All(c => !Hotkeys.SharedWith(c).Any() || Settings.Current.Keys.Count > 0), "default hotkeys do not clash");
        }

        private static void TestCollections()
        {
            var infos = new List<FoliageInfoAsset>();
            Assets.find(infos);
            var c = CollectionStore.Create("Self test mix");
            c.elements.Add(CollectionStore.Make(infos[0].GUID, 0.6f));
            c.elements.Add(CollectionStore.Make(infos[1].GUID, 0.4f));
            CollectionStore.Save(c);
            var (guid, elements) = CollectionStore.Parse(CollectionStore.Format(c.GUID, c.elements));
            Check(guid == c.GUID && elements.Count == 2 && elements[0].asset.GUID == infos[0].GUID && Mathf.Abs(elements[1].weight - 0.4f) < 0.001f, "collection file reads back");
            Check(Assets.find<FoliageInfoCollectionAsset>(guid) == c, "the game knows the collection");
            CollectionStore.Delete(c);
            Check(!CollectionStore.Mine.Contains(c), "collection deleted");
        }

        private static void TestRoads()
        {
            var f = Bum.Get<RoadsFeature>();
            var p = GroundAhead(60f);
            RoadHistory.Reset();
            RoadHistory.Capture();
            int count = RoadSync.Roads.Count;
            LevelRoads.addRoad(p);
            var road = RoadSync.Roads[count];
            road.addVertex(1, p + new Vector3(40f, 0f, 0f));
            road.addVertex(2, p + new Vector3(80f, 0f, 20f));
            RoadHistory.Capture();
            var start = road.joints[1].vertex;
            f.PickForTest(road, 1);
            f.NudgeForTest(new Vector3(0f, 0f, 15f));
            RoadHistory.Capture();
            Check(Mathf.Abs(RoadSync.Roads[count].joints[1].vertex.z - start.z - 15f) < 0.01f, "road point moved");
            Check(RoadHistory.Undo() && Mathf.Abs(RoadSync.Roads[count].joints[1].vertex.z - start.z) < 0.01f, "road undo");
            Check(RoadHistory.Redo() && Mathf.Abs(RoadSync.Roads[count].joints[1].vertex.z - start.z - 15f) < 0.01f, "road redo");
            RoadHistory.Undo();
            Check(RoadHistory.Undo() && RoadSync.Roads.Count == count, "undo removes the new road");
            Check(RoadHistory.Redo() && RoadSync.Roads.Count == count + 1 && RoadSync.Roads[count].joints.Count == 3, "redo brings the road back");
            RoadHistory.Undo();
            Check(RoadSync.Roads.Count == count, "road cleanup");
        }

        private static void TestObjectsTools()
        {
            var asset = AnyObjectAsset();
            var other = AssetPickerObjects().First(a => a != asset && a.type == asset.type);
            var p = GroundAhead(40f);
            int before = EditorApi.AllObjects().Count();
            LevelObjects.step++;
            var t = LevelObjects.registerAddObject(p, Quaternion.Euler(-90f, 30f, 0f), Vector3.one, asset, null);
            var size = EditorApi.LocalBounds(t, asset.GUID.ToString()).size;
            var next = TransformFeature.PlaceNextTo(t, 1, 0f, null);
            var gap = Quaternion.Inverse(t.rotation) * (next.position - t.position);
            Check(Mathf.Min(Mathf.Abs(Mathf.Abs(gap.x) - size.x), Mathf.Abs(Mathf.Abs(gap.y) - size.y)) < 0.02f && Mathf.Abs(gap.z) < 0.02f, "placed right against the side, " + gap);
            LevelObjects.undo();
            Check(EditorApi.AllObjects().Count() == before + 1, "one undo removes it");

            int same = EditorApi.AllObjects().Count(o => o.GUID == asset.GUID);
            Check(Bum.Get<HighlightFeature>().Show("test", o => o.GUID == asset.GUID) == same, "highlight finds all " + same);
            Bum.Get<HighlightFeature>().Clear();

            var r = Bum.Get<ReplaceFeature>();
            r.Kind = 0;
            r.From = asset;
            r.To = other;
            r.WholeMap = true;
            int was = EditorApi.AllObjects().Count(o => o.GUID == other.GUID);
            r.Run();
            while (r.Busy) r.OnUpdate();
            Check(!EditorApi.AllObjects().Any(o => o.GUID == asset.GUID) && EditorApi.AllObjects().Count(o => o.GUID == other.GUID) == was + same, "replaced all " + same);
            r.Undo();
            Check(EditorApi.AllObjects().Count(o => o.GUID == asset.GUID) == same && EditorApi.AllObjects().Count(o => o.GUID == other.GUID) == was, "replace undone");

            ViewFeature.Pick[(int)asset.type] = false;
            var first = EditorApi.AllObjects().First(o => o.GUID == asset.GUID).transform;
            EditorApi.SelectObjects(new Transform[0], false);
            EditorObjects.addSelection(first);
            Check(!EditorObjects.containsSelection(first), "a switched-off kind is not selected");
            ViewFeature.Pick[(int)asset.type] = true;
            EditorObjects.addSelection(first);
            Check(EditorObjects.containsSelection(first), "and selected again when switched on");
            EditorApi.SelectObjects(new Transform[0], false);

            var city = Bum.Get<CityFeature>();
            for (int i = 0; i < 5; i++) city.Pieces[i] = asset;
            city.Buildings.Add(other);
            city.Tile = 20f;
            city.BlocksX = city.BlocksZ = 2;
            int now = EditorApi.AllObjects().Count(), planned = city.Build(p);
            while (city.Busy) city.OnUpdate();
            Check(planned > 20 && EditorApi.AllObjects().Count() == now + planned, "city placed " + planned);
            LevelObjects.undo();
            Check(EditorApi.AllObjects().Count() == now, "one undo removes the city");
            city.Buildings.Clear();
            for (int i = 0; i < 5; i++) city.Pieces[i] = null;
            city.Tile = 0f;
            LevelObjects.step++;
            LevelObjects.registerRemoveObject(EditorApi.AllObjects().First(o => o.transform != null && (o.transform.position - p).sqrMagnitude < 0.0001f && o.GUID == asset.GUID).transform);
        }

        private static IEnumerable<ObjectAsset> AssetPickerObjects() => UI.AssetPicker.Of<ObjectAsset>().Cast<ObjectAsset>();

        private static void TestTrees()
        {
            var tree = TreeRegions().SelectMany(TreeApi.InRegion).First();
            var kinds = new List<ResourceAsset>();
            Assets.find(kinds);
            var to = kinds.First(k => k.GUID != tree.Asset);
            int Count(Guid g) => TreeRegions().Sum(c => TreeApi.InRegion(c).Count(x => x.Asset == g));
            int from = Count(tree.Asset), had = Count(to.GUID);
            var r = Bum.Get<ReplaceFeature>();
            r.Kind = 1;
            r.From = Assets.find(tree.Asset);
            r.To = to;
            r.WholeMap = true;
            r.Run();
            Check(Count(tree.Asset) == 0 && Count(to.GUID) == from + had, "replaced " + from + " trees");
            r.Undo();
            Check(Count(tree.Asset) == from && Count(to.GUID) == had, "trees put back");
            r.Kind = 0;
            r.From = r.To = null;
        }

        private static IEnumerable<Vector2Int> TreeRegions()
        {
            for (int x = 0; x < Regions.WORLD_SIZE; x++)
                for (int y = 0; y < Regions.WORLD_SIZE; y++)
                    if (LevelGround.trees[x, y].Count > 0) yield return new Vector2Int(x, y);
        }

        private static void TestLand()
        {
            if (!TerrainApi.HasLandscape)
            {
                results.Add("SKIP land: old terrain");
                return;
            }
            var f = Bum.Get<LandFeature>();
            var c = GroundAhead(50f);
            float x = Mathf.Round(c.x / 4f) * 4f, z = Mathf.Round(c.z / 4f) * 4f;
            var area = Rect.MinMaxRect(x - 100f, z - 100f, x + 100f, z + 100f);
            var middle = new Vector3(x, 0f, z);
            Landscape.getWorldHeight(middle, out float was);
            f.Low = 300f;
            f.High = 340f;
            var stamp = f.Generate(area);
            Bum.Get<TerrainStampFeature>().PasteHeightsAt(stamp, 0f);
            Landscape.getWorldHeight(middle, out float now);
            Check(now > 299f && now < 341f, "random land pasted at " + now);
            DevkitTransactionManager.undo();
            Landscape.getWorldHeight(middle, out now);
            Check(Mathf.Abs(now - was) < 0.1f, "random land undone");
            f.Low = -20f;
            f.High = 80f;

            var tile = Landscape.getTile(new LandscapeCoord(middle));
            var material = tile.materials[0];
            int all = LandFeature.Fill(area, material, -2000f, 2000f, 0f, 90f);
            DevkitTransactionManager.undo();
            int none = LandFeature.Fill(area, material, 1500f, 2000f, 0f, 90f);
            DevkitTransactionManager.undo();
            Check(all >= 50 * 50 && none == 0, "fill only between heights, " + all);
            Check(PaintAllowed(5f, false) && !PaintAllowed(5f, true), "brush height limit");
        }

        private static bool PaintAllowed(float y, bool limit)
        {
            LandFeature.Limit = limit;
            LandFeature.MinY = 10f;
            LandFeature.MaxY = 20f;
            bool ok = PaintLimitPatch.Prefix(new Vector3(0f, y, 0f));
            LandFeature.Limit = false;
            LandFeature.MinY = 0f;
            LandFeature.MaxY = 100f;
            return ok;
        }

        private static void TestSettingsFile()
        {
            string file = Path.Combine(Level.info.path, "Config.json");
            string before = File.Exists(file) ? File.ReadAllText(file) : null;
            var f = Bum.Get<MapSettingsFeature>();
            f.Load();
            f.Set("Gravity", -5.5f);
            Check(f.Save() && Mathf.Abs(Level.info.configData.Gravity + 5.5f) < 0.001f, "map setting saved");
            f.Load();
            Check((float)f.Get("Gravity") == -5.5f && Newtonsoft.Json.Linq.JObject.Parse(File.ReadAllText(file)).Count <= (before == null ? 1 : Newtonsoft.Json.Linq.JObject.Parse(before).Count + 1), "only the changed setting is written");
            f.Set("Gravity", -9.81f);
            f.Save();
            if (before != null) File.WriteAllText(file, before);
            else File.Delete(file);
            f.OnEditorLoaded();
        }

        private static void TestLoot()
        {
            int t = SpawnApi.TableCount(SpawnKind.Item) - 1;
            var tiers = LevelItems.tables[t].tiers;
            if (tiers.Count == 0) LevelItems.tables[t].addTier("test");
            int had = tiers[0].table.Count;
            LootFeature.Add(SpawnKind.Item, t, 0, 363);
            Check(tiers[0].table.Count == had + 1 && tiers[0].table[had].item == 363, "item added to a spawn table");
            LootFeature.Remove(SpawnKind.Item, t, 0, had);
            Check(tiers[0].table.Count == had, "and removed");
        }

        private static bool TryToolCommand(string c, string[] parts, string rest, DevCommandsFeature dev)
        {
            switch (c)
            {
                case "playtest":
                    Bum.Get<PlayFeature>().Play();
                    return true;
                case "playinfo":
                {
                    var p = Player.LocalPlayer;
                    dev.Out("PLAY in game " + Bum.Get<PlayFeature>().InGame + ", player at " + (p == null ? "-" : p.transform.position.ToString()) + ", save folder " + Provider.serverID
                            + (p == null ? "" : ", health " + p.life.health + " bleeding " + p.life.isBleeding + " broken " + p.life.isBroken + " underwater " + p.stance.isSubmerged + " ground " + EditorApi.GroundHeight(p.transform.position, -1f) + " zombies near " + ZombieManager.regions.SelectMany(r => r.zombies).Count(z => z != null && !z.isDead && (z.transform.position - p.transform.position).sqrMagnitude < 900f)));
                    return true;
                }
                case "playpause":
                    PlayerPauseUI.open();
                    return true;
                case "playfly":
                    Bum.Get<PlayFeature>().SetFly(rest == "on");
                    return true;
                case "playback":
                    Bum.Get<PlayFeature>().BackToEditor();
                    return true;
                case "caminfo":
                    dev.Out("CAM " + EditorApi.CameraPosition + " yaw " + EditorApi.Yaw);
                    return true;
                case "tab":
                    VanillaUi.OpenTab(VanillaUi.Tabs.First(t => t.Id == rest));
                    return true;
                case "command":
                    dev.Out("command " + rest + " " + Hotkeys.Run(Hotkeys.All.First(x => x.Id == rest)));
                    return true;
                case "camfx":
                {
                    var f = Bum.Get<CameraFeature>();
                    f.Fov = float.Parse(parts[1]);
                    f.Roll = float.Parse(parts[2]);
                    f.Saturation = float.Parse(parts[3]);
                    f.Switch(parts[4] == "on");
                    return true;
                }
                case "picture": // picture <scale>
                {
                    MapFilesFeature.Scale = int.Parse(rest);
                    var sw = System.Diagnostics.Stopwatch.StartNew();
                    Level.CaptureSatelliteImage();
                    dev.Out("PICTURE satellite " + sw.ElapsedMilliseconds + " ms " + PngSize("Map.png"));
                    sw.Restart();
                    Level.CaptureChartImage();
                    dev.Out("PICTURE chart " + sw.ElapsedMilliseconds + " ms " + PngSize("Chart.png"));
                    MapFilesFeature.Scale = 1;
                    return true;
                }
                case "newcollection":
                {
                    var infos = new List<FoliageInfoAsset>();
                    Assets.find(infos);
                    var col = Bum.Get<CollectionsFeature>().New("Shared mix");
                    for (int i = 0; i < 4; i++) Bum.Get<CollectionsFeature>().Add(infos[i * 3]);
                    return true;
                }
                case "collections":
                    dev.Out("COLLECTIONS " + string.Join("; ", CollectionStore.Mine.Select(m => m.name + " " + m.GUID.ToString("N").Substring(0, 8) + " x" + m.elements.Count)));
                    return true;
                case "view":
                {
                    var v = Bum.Get<ViewFeature>();
                    v.Names = v.Borders = v.Nav = rest == "on";
                    return true;
                }
                case "highlightall":
                    dev.Out("HIGHLIGHT " + Bum.Get<HighlightFeature>().Show("all", o => true));
                    return true;
                case "replacemost": // swap the most used object (0) or tree (1) on the whole map
                {
                    var r = Bum.Get<ReplaceFeature>();
                    r.Kind = int.Parse(rest);
                    var ids = r.Kind == 0 ? EditorApi.AllObjects().Select(o => o.GUID) : TreeRegions().SelectMany(TreeApi.InRegion).Select(x => x.Asset);
                    var most = ids.GroupBy(g => g).OrderByDescending(g => g.Count()).First();
                    r.From = Assets.find(most.Key);
                    r.To = r.Kind == 0 ? AssetPickerObjects().First(a => a != r.From) : (Asset)UI.AssetPicker.Of<ResourceAsset>().First(a => a != r.From);
                    r.WholeMap = true;
                    var sw = System.Diagnostics.Stopwatch.StartNew();
                    r.Run();
                    dev.Out("REPLACE " + most.Count() + " started in " + sw.ElapsedMilliseconds + " ms");
                    return true;
                }
                case "mix": // edits with the new tools, to compare two games afterwards
                {
                    var asset = AnyObjectAsset();
                    var p = GroundAhead(80f);
                    var roads = Bum.Get<RoadsFeature>();
                    roads.PickForTest(RoadSync.Roads[1], 0);
                    roads.NudgeForTest(new Vector3(3f, 0f, 4f));
                    var city = Bum.Get<CityFeature>();
                    for (int i = 0; i < 5; i++) city.Pieces[i] = asset;
                    city.Tile = 20f;
                    dev.Out("MIX city " + city.Build(p));
                    LootFeature.Add(SpawnKind.Item, 0, 0, 363);
                    Bum.Get<LandFeature>().Low = 20f;
                    Bum.Get<LandFeature>().High = 60f;
                    var at = new Vector2(Mathf.Round(p.x / 4f) * 4f + 200f, Mathf.Round(p.z / 4f) * 4f);
                    Bum.Get<TerrainStampFeature>().PasteHeightsAt(Bum.Get<LandFeature>().Generate(new Rect(at, new Vector2(240f, 240f))), 16f);
                    LandFeature.Fill(new Rect(at, new Vector2(240f, 240f)), Landscape.getTile(new LandscapeCoord(p)).materials[0], 30f, 50f, 0f, 90f);
                    return true;
                }
                case "roadpick": // roadpick <road> <joint>: pick a point and fly there, for screenshots
                {
                    var road = RoadSync.Roads[int.Parse(parts[1])];
                    HarmonyLib.Traverse.Create(typeof(EditorRoads)).Method("select", new[] { typeof(Transform) }).GetValue(road.paths[int.Parse(parts[2])].vertex);
                    EditorApi.FocusOn(road.joints[int.Parse(parts[2])].vertex, 45f);
                    return true;
                }
                case "highlightnear": // the most common object near the camera
                {
                    var cam = EditorApi.CameraPosition;
                    var id = EditorApi.AllObjects().Where(o => o.transform != null && (o.transform.position - cam).sqrMagnitude < 40000f).GroupBy(o => o.GUID).OrderByDescending(g => g.Count()).First().Key;
                    Bum.Get<HighlightFeature>().Show(EditorApi.ObjectName(EditorApi.AllObjects().First(o => o.GUID == id)), o => o.GUID == id);
                    return true;
                }
                case "landhere": // make random land in front of the camera and keep it
                {
                    var p = GroundAhead(300f);
                    var land = Bum.Get<LandFeature>();
                    land.Recipe.Shape = TerrainShape.Mountains;
                    land.Low = 10f;
                    land.High = 160f;
                    var size = new Vector2(640f, 640f);
                    Bum.Get<TerrainStampFeature>().PasteHeightsAt(land.Generate(new Rect(new Vector2(Mathf.Round(p.x / 4f) * 4f, Mathf.Round(p.z / 4f) * 4f) - size / 2f, size)), 64f);
                    return true;
                }
                case "replaceundo":
                    Bum.Get<ReplaceFeature>().Undo();
                    return true;
                case "landall":
                {
                    var sw = System.Diagnostics.Stopwatch.StartNew();
                    var stamp = Bum.Get<LandFeature>().Generate(LandFeature.WholeMap(out var whole) ? whole : default);
                    dev.Out("LAND made in " + sw.ElapsedMilliseconds + " ms");
                    sw.Restart();
                    Bum.Get<TerrainStampFeature>().PasteHeightsAt(stamp, 0f);
                    dev.Out("LAND pasted in " + sw.ElapsedMilliseconds + " ms");
                    sw.Restart();
                    DevkitTransactionManager.undo();
                    dev.Out("LAND undone in " + sw.ElapsedMilliseconds + " ms");
                    return true;
                }
                case "exportall":
                {
                    var sw = System.Diagnostics.Stopwatch.StartNew();
                    MapFilesFeature.Export();
                    dev.Out("EXPORT " + sw.ElapsedMilliseconds + " ms");
                    return true;
                }
                case "hierarchy":
                    foreach (var go in UnityEngine.SceneManagement.SceneManager.GetActiveScene().GetRootGameObjects()) dev.Out("ROOT " + go.name + " " + go.transform.position + " renderers " + go.GetComponentsInChildren<Renderer>().Length);
                    if (MainCamera.instance != null) dev.Out("MENUCAM " + MainCamera.instance.transform.position + " " + MainCamera.instance.transform.eulerAngles);
                    return true;
                case "menuprefab": // menuprefab <name> x y z yaw
                    Settings.Current.MenuPrefab = parts[1];
                    for (int i = 0; i < 4; i++) Settings.Current.MenuPlace[i] = float.Parse(parts[2 + i], System.Globalization.CultureInfo.InvariantCulture);
                    return true;
                case "modobjects": // place one object from each of the first mods that have one
                    foreach (var a in AssetPickerObjects().Where(o => AssetScanner.WorkshopOf(o) != 0).GroupBy(AssetScanner.WorkshopOf).Take(4).Select(g => g.First()))
                    {
                        LevelObjects.registerAddObject(GroundAhead(30f), Quaternion.Euler(-90f, 0f, 0f), Vector3.one, a, null);
                        dev.Out("MODOBJECT " + a.GUID.ToString("N") + " " + a.name + " from " + AssetScanner.WorkshopOf(a) + " " + a.absoluteOriginFilePath);
                    }
                    return true;
                case "modcheck": // modcheck <folder>: do the packed objects work without the mod?
                {
                    var origin = HarmonyLib.Traverse.Create(typeof(Assets)).Method("FindOrAddLevelOrigin", new[] { typeof(LevelInfo) }).GetValue<AssetOrigin>(Level.info);
                    foreach (var a in origin.GetAssets().OfType<ObjectAsset>().Where(a => a.absoluteOriginFilePath.Contains("BUM_Mod_")))
                        dev.Out("MODCHECK " + a.GUID.ToString("N") + " " + a.name + " used " + (Assets.find(a.GUID) == a) + " model " + (a.GetOrLoadModel(true) != null) + " " + a.absoluteOriginFilePath);
                    return true;
                }
                case "mods":
                    foreach (var m in ModUsage.Scan())
                    {
                        var files = m.Scenery.Count > 0 ? ModUsage.FilesFor(m) : null;
                        dev.Out($"MOD {m.Id} {m.Name}: scenery {m.Scenery.Count}, gameplay {m.Gameplay.Count} of {m.Total}, files {files?.Count}, {files?.Keys.Sum(x => new FileInfo(x).Length) / 1024} KB");
                        if (rest == "pack" && files != null) ModUsage.Copy(files, ModUsage.FolderFor(m));
                    }
                    return true;
            }
            return false;
        }

        private static string PngSize(string name)
        {
            var b = File.ReadAllBytes(Path.Combine(Level.info.path, name));
            return (b[18] << 8 | b[19]) + "x" + (b[22] << 8 | b[23]) + ", " + b.Length / 1024 + " KB";
        }

        /// <summary>A small page in the game's own controls: does everything get a place, and does nothing overlap?</summary>
        private static void NativePanelTest()
        {
            var window = SDG.Unturned.Glazier.Get()?.Root;
            if (window == null) return;
            var panel = new UI.NativePanel(window);
            Rect wide = default, narrow = default, below = default;
            Vector2 at = default;
            void Page()
            {
                GUILayout.BeginHorizontal();
                GUILayout.Button("a", GUILayout.Width(80));
                narrow = GUILayoutUtility.GetLastRect();
                GUILayout.Button("b");
                wide = GUILayoutUtility.GetLastRect();
                GUILayout.EndHorizontal();
                at = GUILayout.BeginScrollView(at, GUILayout.Height(100));
                GUILayoutUtility.GetRect(10, 5000);
                GUILayout.EndScrollView();
                GUILayout.Label("c");
                below = GUILayoutUtility.GetLastRect();
            }
            try
            {
                panel.Draw(new Rect(0, 0, 400, 600), Page);
                Check(narrow.width == 80f && wide.xMin >= narrow.xMax && wide.width > 200f && below.yMin >= wide.yMax + 100f, "the Unturned style lays a page out without overlaps");
                Check(panel.Bounds.height < 250f, "a tool is only as tall as what is in it");
                Check(UI.NativePanel.Now == null, "drawing goes back to Unity afterwards");
            }
            finally { panel.Remove(window); }
        }
    }
}
