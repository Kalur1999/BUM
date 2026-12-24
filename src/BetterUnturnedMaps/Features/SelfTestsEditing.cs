using BetterUnturnedMaps.UI;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using BetterUnturnedMaps.Collab;
using BetterUnturnedMaps.Core;
using BetterUnturnedMaps.Core.Patches;
using SDG.Framework.Foliage;
using SDG.Unturned;
using UnityEngine;

namespace BetterUnturnedMaps.Features
{
    /// <summary>Tests and dev commands for undo, lighting, transform, browser, roles, bake and chart speed.</summary>
    internal static partial class SelfTests
    {
        private static System.Diagnostics.Stopwatch bakeWatch;

        private static void TestUndo()
        {
            var asset = AnyObjectAsset();
            int before = EditorApi.AllObjects().Count();
            var p = GroundAhead();
            const int n = 300; // more than the 256 steps vanilla keeps
            LevelObjects.step++;
            var made = new List<Transform>();
            for (int i = 0; i < n; i++)
                made.Add(LevelObjects.registerAddObject(p + new Vector3(i % 20 * 2f, 0f, i / 20 * 2f), Quaternion.Euler(-90f, 0f, 0f), Vector3.one, asset, null));
            Check(EditorApi.AllObjects().Count() == before + n, "add a group of " + n);
            EditorObjects.isBuilding = true;
            EditorApi.SelectObjects(made.Take(10), false);
            var from = made[0].position;
            TransformFeature.MoveTo(from + new Vector3(50f, 5f, 0f));
            Check((made[0].position - from).magnitude > 10f, "transform moves the group");
            var moved = made[0].position;
            LevelObjects.undo();
            Check((made[0].position - from).magnitude < 0.01f, "undo of a group move");
            LevelObjects.redo();
            Check((made[0].position - moved).magnitude < 0.01f, "redo of a group move");
            uint id = EditorApi.FindObject(made[0])?.instanceID ?? 0;
            LevelObjects.step++;
            foreach (var t in made) LevelObjects.registerRemoveObject(t);
            Check(EditorApi.AllObjects().Count() == before, "delete the group");
            LevelObjects.undo();
            Check(EditorApi.AllObjects().Count() == before + n, "one undo brings all " + n + " back");
            LevelObjects.undo();
            var back = EditorApi.AllObjects().Where(o => o.transform != null).Select(o => o.transform.position).ToList();
            Check(back.Any(x => (x - from).magnitude < 0.01f) && !back.Any(x => (x - moved).magnitude < 0.01f), "move undone on the objects that came back");
            LevelObjects.undo();
            Check(EditorApi.AllObjects().Count() == before, "undo the add");
            LevelObjects.redo();
            Check(EditorApi.AllObjects().Count() == before + n, "redo the add");
            LevelObjects.undo();
            EditorObjects.isBuilding = false;
        }

        private static void TestLighting()
        {
            var f = Bum.Get<LightingFeature>();
            var start = LightingApi.Read();
            LightingApi.Write(start);
            Check(LightingApi.Read().SequenceEqual(start), "lighting writes back unchanged");
            var v = (float[])start.Clone();
            int fog = LightingApi.SingleIndex(1, 1), sun = LightingApi.ColorIndex(0, 0);
            v[fog] = start[fog] > 0.5f ? 0.1f : 0.9f;
            v[sun] = 0.25f;
            f.Change(start, v);
            Check(LevelLighting.times[1].singles[1] == v[fog] && LevelLighting.times[0].colors[0].r == 0.25f, "lighting change applied");
            f.Undo();
            Check(LightingApi.Read().SequenceEqual(start), "lighting undo");
        }

        /// <summary>Data from other players that must be turned down.</summary>
        private static void TestLimits()
        {
            Check(Collab.Sync.TerrainSync.Fits(0, 0, 257, 257, 257), "whole terrain tile fits");
            Check(!Collab.Sync.TerrainSync.Fits(-1, 0, 4, 4, 257) && !Collab.Sync.TerrainSync.Fits(0, 254, 4, 4, 257) && !Collab.Sync.TerrainSync.Fits(0, 0, -2, -2, 257),
                "terrain outside the tile is refused");
            var packed = Collab.Net.Compression.Deflate(new byte[Collab.Net.Compression.MaxInflated + 1]);
            bool refused = false;
            try { Collab.Net.Compression.Inflate(packed); }
            catch (System.IO.InvalidDataException) { refused = true; }
            Check(refused, "data that unpacks too big is refused");
            Check(Gui.Plain("<size=99>hi") == "‹size=99›hi", "formatting tags in names and chat are harmless");
        }

        private static (bool dark, Color back, Color fore, Color font)? keptColors;

        private static bool TryEditingCommand(string c, string[] parts, string rest, DevCommandsFeature dev)
        {
            float N(int i) => float.Parse(parts[i], CultureInfo.InvariantCulture);
            var session = CollabSession.Instance;
            switch (c)
            {
                case "role": // role <peer> view|edit
                    session.SetCanEdit((short)N(1), parts[2] == "edit");
                    return true;
                case "cheat": // a guest that ignores its view-only role: the host must refuse it
                    session.Self.CanEdit = true;
                    return true;
                case "moveroad": // move the first joint of the first road
                {
                    var road = Collab.Sync.RoadSync.Roads[0];
                    road.moveVertex(0, road.joints[0].vertex + new Vector3(N(1), 0f, 0f));
                    dev.Out("moved road joint to " + road.joints[0].vertex);
                    return true;
                }
                case "roadinfo":
                    dev.Out("ROAD0 " + Collab.Sync.RoadSync.Roads[0].joints[0].vertex);
                    return true;
                case "guests":
                    Settings.Current.GuestsCanEdit = rest == "edit";
                    return true;
                case "limit":
                    Settings.Current.PlayerLimit = (int)N(1);
                    return true;
                case "press": // click where this text is on screen, whatever control lies there gets the click
                    var events = UnityEngine.EventSystems.EventSystem.current;
                    foreach (var t in UnityEngine.Object.FindObjectsOfType<UnityEngine.UI.Graphic>())
                    {
                        if (HarmonyLib.AccessTools.Property(t.GetType(), "text")?.GetValue(t) as string != rest) continue;
                        var corners = new Vector3[4];
                        t.rectTransform.GetWorldCorners(corners);
                        var pointer = new UnityEngine.EventSystems.PointerEventData(events) { position = (corners[0] + corners[2]) / 2f, button = UnityEngine.EventSystems.PointerEventData.InputButton.Left };
                        var hits = new List<UnityEngine.EventSystems.RaycastResult>();
                        events.RaycastAll(pointer, hits);
                        var hit = hits.Count == 0 ? null : UnityEngine.EventSystems.ExecuteEvents.ExecuteHierarchy(hits[0].gameObject, pointer, UnityEngine.EventSystems.ExecuteEvents.pointerClickHandler);
                        if (hit == null) continue;
                        dev.Out("press " + rest + ": " + hit.name);
                        return true;
                    }
                    dev.Out("press " + rest + ": NOT FOUND");
                    return true;
                case "type": // type <field number> <text>: into a real text field, then Enter
                    var fieldType = System.Type.GetType("TMPro.TMP_InputField, Unity.TextMeshPro");
                    var fields = UnityEngine.Object.FindObjectsOfType(fieldType).Cast<MonoBehaviour>().OrderBy(x => -x.transform.position.y).ToList();
                    var target = fields[int.Parse(parts[1])];
                    HarmonyLib.AccessTools.Property(fieldType, "text").SetValue(target, rest.Substring(parts[1].Length).Trim());
                    ((UnityEngine.Events.UnityEvent<string>)HarmonyLib.AccessTools.Property(fieldType, "onSubmit").GetValue(target)).Invoke("");
                    dev.Out("type into " + parts[1] + " of " + fields.Count);
                    return true;
                case "roadhash": // one line per road, to compare two games
                    foreach (var road in Collab.Sync.RoadSync.Roads)
                        dev.Out("ROAD " + road.joints.Count + " " + road.isLoop + " " + road.material + " " + System.BitConverter.ToString(System.Security.Cryptography.MD5.Create().ComputeHash(Collab.Sync.RoadSync.SerializeRoad(road))).Substring(0, 11) + " " + string.Join(" ", road.joints.Select(j => j.vertex.ToString("R") + j.getTangent(0).ToString("R") + j.getTangent(1).ToString("R") + j.mode + j.offset + j.ignoreTerrain)));
                    return true;
                case "row": UI.NativeUi.OpenRow(parts[1] == "on"); return true;
                case "style": // style unturned|bum
                    Settings.Current.Style = rest;
                    return true;
                case "uicolors": // uicolors keep|grey|light: the game's interface colours, until "uicolors keep"
                    if (keptColors == null) keptColors = (OptionsSettings.proUI, OptionsSettings.backgroundColor, OptionsSettings.foregroundColor, OptionsSettings.fontColor);
                    var kept = keptColors.Value;
                    var grey = new Color(0.9f, 0.9f, 0.9f);
                    bool keep = rest == "keep";
                    OptionsSettings.proUI = keep ? kept.dark : rest != "light";
                    OptionsSettings.backgroundColor = keep ? kept.back : grey;
                    OptionsSettings.foregroundColor = keep ? kept.fore : grey;
                    OptionsSettings.fontColor = keep ? kept.font : grey;
                    return true;
                case "lang":
                    Settings.Current.Language = rest;
                    return true;
                case "light": // light <index> <value>
                {
                    var before = LightingApi.Read();
                    var v = (float[])before.Clone();
                    v[(int)N(1)] = N(2);
                    Bum.Get<LightingFeature>().Change(before, v);
                    return true;
                }
                case "lighthash":
                {
                    var f = new Fnv();
                    foreach (var x in LightingApi.Read()) f.Add(x.ToString("R", CultureInfo.InvariantCulture));
                    dev.Out("LIGHT " + f.Hex);
                    return true;
                }
                case "undo":
                    LevelObjects.undo();
                    return true;
                case "redo":
                    LevelObjects.redo();
                    return true;
                case "browse": // browse <tab> [search]
                {
                    var b = Bum.Get<BrowseFeature>();
                    b.ShowTab((int)N(1), string.Join(" ", parts.Skip(2)));
                    dev.Out("browse shows " + b.Count);
                    return true;
                }
                case "browsepick":
                    Bum.Get<BrowseFeature>().Select((int)N(1));
                    dev.Out("picked " + Bum.Get<BrowseFeature>().Selected?.name + ", foliage tool " + VanillaUi.FoliageToolActive + ", object tool " + EditorObjects.isBuilding);
                    return true;
                case "browseplace":
                    dev.Out("placed " + Bum.Get<BrowseFeature>().PlaceAhead());
                    return true;
                case "scroll": // scroll <feature> <y>
                    Bum.Features.First(x => x.Id == parts[1]).Scroll = new Vector2(0f, N(2));
                    return true;
                case "win": // win <feature> x y [w h]
                {
                    var f = Bum.Features.First(x => x.Id == parts[1]);
                    f.WindowRect = new Rect(N(2), N(3), parts.Length > 5 ? N(4) : f.WindowRect.width, parts.Length > 5 ? N(5) : f.WindowRect.height);
                    return true;
                }
                case "fakebrush": // fakebrush <radius>: show the other people here with a brush, for screenshots
                    foreach (var p in session.Peers.Values.Where(p => !p.IsSelf)) p.BrushRadius = N(1);
                    return true;
                case "chart": // chart 0|1: time the chart with vanilla lookups or ours
                {
                    ChartPatch.Enabled = rest != "0";
                    var sw = System.Diagnostics.Stopwatch.StartNew();
                    Level.CaptureChartImage();
                    var bytes = File.ReadAllBytes(Path.Combine(Level.info.path, "Chart.png"));
                    var h = new Fnv();
                    h.Add(System.Convert.ToBase64String(bytes));
                    dev.Out($"CHART fast={ChartPatch.Enabled} {sw.ElapsedMilliseconds} ms, {bytes.Length} bytes {h.Hex}");
                    ChartPatch.Enabled = true;
                    return true;
                }
                case "bake": // bake 0|1: vanilla speed or ours
                    FoliageBakePatch.Enabled = rest != "0";
                    FoliageSystem.bakeGlobal(new FoliageBakeSettings { bakeInstancesMeshes = true, bakeResources = false, bakeObjects = false, bakeClear = false, bakeApplyScale = false });
                    bakeWatch = System.Diagnostics.Stopwatch.StartNew();
                    dev.Out("BAKE started, tiles " + FoliageSystem.bakeQueueTotal);
                    return true;
                case "bakestat":
                    dev.Out($"BAKE fast={FoliageBakePatch.Enabled} {FoliageSystem.bakeQueueProgress}/{FoliageSystem.bakeQueueTotal} after {bakeWatch?.ElapsedMilliseconds} ms");
                    return true;
                case "bakestop":
                    FoliageSystem.bakeCancel();
                    FoliageBakePatch.Enabled = true;
                    return true;
            }
            return false;
        }
    }
}
