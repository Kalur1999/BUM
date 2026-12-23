using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using BetterUnturnedMaps.Core;
using BetterUnturnedMaps.UI;
using SDG.Framework.Devkit;
using SDG.Unturned;
using UnityEngine;

namespace BetterUnturnedMaps.Features
{
    /// <summary>
    /// Find anything placed in the map: objects / barricades by name, asset id or GUID, volumes and nodes by type
    /// or name, spawns by table, and which item spawn tables contain a given item. Results can be flown to,
    /// selected (all at once) or shown as beacons in the world.
    /// </summary>
    public sealed class SearchFeature : Feature
    {
        public override string Id => "search";
        public override string Title => "Search";
        public override string Icon => "search";
        public override int Group => 2;
        public override Vector2 DefaultWindowSize => new Vector2(420, 560);

        public enum ResultKind { Object, Buildable, Devkit, Spawn }

        public sealed class Result
        {
            public ResultKind Kind;
            public string Name;
            public string Detail;
            public Vector3 Position;
            public Transform Transform;
            public GameObject DevkitGo;
            public SpawnInfo Spawn;
            public float Distance;
        }

        public string Query = "";
        public bool InObjects = true, InBuildables = true, InDevkit = true, InSpawns = true;
        public bool OnlyMissingAssets;
        public float MaxDistance;
        public bool ShowBeacons = true;
        public readonly List<Result> Results = new List<Result>();
        private string lastSummary = "";
        private string itemTableReport = "";
        private Vector2 resultScroll;

        public override void OnEditorUnloaded()
        {
            Results.Clear();
            itemTableReport = "";
        }

        private static bool TryParseNumber(string q, out ushort id)
        {
            id = 0;
            q = q.Trim();
            if (q.StartsWith("#")) return false;
            return ushort.TryParse(q, NumberStyles.Integer, CultureInfo.InvariantCulture, out id);
        }

        /// <summary>Run a search. Query syntax: plain text (name contains), a number (asset id), a GUID, #123 (instance id), type:Kill (devkit type).</summary>
        public int Run(string query)
        {
            Query = query ?? "";
            Results.Clear();
            string q = Query.Trim();
            string ql = q.ToLowerInvariant();
            bool hasNumber = TryParseNumber(q, out ushort numId);
            bool hasGuid = Guid.TryParse(q, out var guid);
            uint instanceId = 0;
            bool hasInstance = q.StartsWith("#") && uint.TryParse(q.Substring(1), out instanceId);
            string typeFilter = ql.StartsWith("type:") ? ql.Substring(5).Trim() : null;
            var cam = EditorApi.CameraPosition;

            bool Match(string name, ushort id, Guid g)
            {
                if (q.Length == 0) return true;
                if (hasGuid) return g == guid;
                if (hasNumber && id == numId) return true;
                return name != null && name.ToLowerInvariant().Contains(ql);
            }

            if (InObjects && typeFilter == null)
            {
                foreach (var lo in EditorApi.AllObjects())
                {
                    if (OnlyMissingAssets && lo.asset != null) continue;
                    if (hasInstance)
                    {
                        if (lo.instanceID != instanceId) continue;
                    }
                    else if (!Match(EditorApi.ObjectName(lo), lo.id, lo.GUID) && !(lo.asset != null && Match(lo.asset.name, 0, Guid.Empty)))
                    {
                        continue;
                    }
                    var t = lo.transform ?? lo.placeholderTransform;
                    var pos = EditorApi.ObjectPosition(lo);
                    Results.Add(new Result
                    {
                        Kind = ResultKind.Object,
                        Name = EditorApi.ObjectName(lo),
                        Detail = $"id {lo.id} · #{lo.instanceID}" + (lo.asset == null ? " · MISSING ASSET" : ""),
                        Position = pos, Transform = lo.transform,
                    });
                }
            }

            if (InBuildables && typeFilter == null && !OnlyMissingAssets && !hasInstance)
            {
                foreach (var b in EditorApi.AllBuildables())
                {
                    if (b.transform == null) continue;
                    string n = b.asset?.itemName ?? ("Item " + b.id);
                    if (!Match(n, b.id, b.asset?.GUID ?? Guid.Empty)) continue;
                    Results.Add(new Result { Kind = ResultKind.Buildable, Name = n, Detail = "barricade/structure id " + b.id, Position = b.transform.position, Transform = b.transform });
                }
            }

            if (InDevkit && !OnlyMissingAssets)
            {
                foreach (var item in EditorApi.DevkitItems())
                {
                    if (DevkitSerializer.IsExcluded(item)) continue;
                    string n = EditorApi.DevkitItemName(item);
                    if (hasInstance)
                    {
                        if (item.instanceID != instanceId) continue;
                    }
                    else if (typeFilter != null)
                    {
                        if (!item.GetType().Name.ToLowerInvariant().Contains(typeFilter)) continue;
                    }
                    else if (q.Length > 0 && !n.ToLowerInvariant().Contains(ql))
                    {
                        continue;
                    }
                    var go = DevkitSerializer.GetGameObject(item);
                    Results.Add(new Result { Kind = ResultKind.Devkit, Name = n, Detail = "#" + item.instanceID, Position = EditorApi.DevkitPosition(item), DevkitGo = go });
                }
            }

            if (InSpawns && typeFilter == null && !OnlyMissingAssets && !hasInstance && !hasGuid)
            {
                foreach (var k in SpawnApi.AllKinds)
                {
                    string kn = k.ToString().ToLowerInvariant();
                    foreach (var s in SpawnApi.Enumerate(k))
                    {
                        string table = SpawnApi.HasTables(k) ? SpawnApi.TableName(k, s.Type) : "player" + (s.Alt ? " (alt)" : "");
                        bool ok = q.Length > 0 && (table.ToLowerInvariant().Contains(ql) || (kn + " spawn").Contains(ql));
                        if (!ok) continue;
                        Results.Add(new Result { Kind = ResultKind.Spawn, Name = k + " spawn · " + table, Detail = "table " + s.Type, Position = s.Point, Spawn = s });
                    }
                }
            }

            foreach (var r in Results) r.Distance = Vector3.Distance(cam, r.Position);
            if (MaxDistance > 0) Results.RemoveAll(r => r.Distance > MaxDistance);
            Results.Sort((a, b) => a.Distance.CompareTo(b.Distance));
            lastSummary = $"{Results.Count} result(s)";
            BuildItemTableReport(q, hasNumber ? numId : (ushort)0);
            return Results.Count;
        }

        /// <summary>"Search for an item": which item spawn tables (and how many spawns) can drop it.</summary>
        private void BuildItemTableReport(string q, ushort numId)
        {
            itemTableReport = "";
            if (q.Length == 0 || LevelItems.tables == null) return;
            var matchingIds = new HashSet<ushort>();
            if (numId != 0) matchingIds.Add(numId);
            else if (q.Length >= 3)
            {
                string ql = q.ToLowerInvariant();
                foreach (var t in LevelItems.tables)
                    foreach (var tier in t.tiers)
                        foreach (var sp in tier.table)
                        {
                            if (Assets.find(EAssetType.ITEM, sp.item) is ItemAsset ia && ia.itemName != null && ia.itemName.ToLowerInvariant().Contains(ql))
                                matchingIds.Add(sp.item);
                        }
            }
            if (matchingIds.Count == 0) return;
            var counts = new int[LevelItems.tables.Count];
            foreach (var s in SpawnApi.Enumerate(SpawnKind.Item))
                if (s.Type < counts.Length) counts[s.Type]++;
            var lines = new List<string>();
            for (int i = 0; i < LevelItems.tables.Count; i++)
            {
                var t = LevelItems.tables[i];
                foreach (var tier in t.tiers)
                {
                    var hits = tier.table.Where(sp => matchingIds.Contains(sp.item)).ToList();
                    if (hits.Count == 0) continue;
                    var names = hits.Select(h => (Assets.find(EAssetType.ITEM, h.item) as ItemAsset)?.itemName ?? h.item.ToString()).Distinct();
                    lines.Add($"• table {i} \"{t.name}\" tier \"{tier.name}\" ({tier.chance:P0}) → {string.Join(", ", names)} · {counts[i]} spawns");
                }
            }
            if (lines.Count > 0) itemTableReport = "Item found in spawn tables:\n" + string.Join("\n", lines.Take(30));
        }

        public void SelectResults(IEnumerable<Result> results)
        {
            var list = results.ToList();
            var objs = list.Where(r => (r.Kind == ResultKind.Object || r.Kind == ResultKind.Buildable) && r.Transform != null).Select(r => r.Transform).ToList();
            var dks = list.Where(r => r.Kind == ResultKind.Devkit && r.DevkitGo != null).Select(r => r.DevkitGo).ToList();
            var sps = list.Where(r => r.Kind == ResultKind.Spawn && r.Spawn != null && r.Spawn.StillExists).Select(r => r.Spawn).ToList();
            if (objs.Count > 0) EditorApi.SelectObjects(objs, additive: false);
            if (dks.Count > 0) EditorApi.SelectDevkit(dks, additive: false);
            if (sps.Count > 0)
            {
                var tool = Bum.Get<SpawnTool>();
                tool.SetSelection(sps);
                tool.Active = true;
            }
            string hint = "";
            if (objs.Count > 0 && !EditorObjects.isBuilding) hint += " Open Level → Objects to move the selected objects.";
            if (dks.Count > 0) hint += " Open the matching volume/node tool to move volumes.";
            Gui.Toast(L.F("Selected {0} objects, {1} volumes/nodes, {2} spawns.{3}", objs.Count, dks.Count, sps.Count, hint), 5f);
        }

        public override void DrawWindow()
        {
            GUILayout.BeginHorizontal();
            bool enter = Event.current.type == EventType.KeyDown && (Event.current.keyCode == KeyCode.Return || Event.current.keyCode == KeyCode.KeypadEnter)
                         && GUI.GetNameOfFocusedControl() == "BUM_search_q";
            Query = Gui.TextField("search_q", Query);
            if (GUILayout.Button(L.T("Search"), GUILayout.Width(70)) || enter)
            {
                Run(Query);
                if (enter) Event.current.Use();
            }
            GUILayout.EndHorizontal();
            Gui.Hint(L.T("Name text, asset id (e.g. 1234), GUID, #instanceId, or type:Kill / type:Culling for volumes. Searching an item name also lists which spawn tables drop it."));
            GUILayout.BeginHorizontal();
            InObjects = GUILayout.Toggle(InObjects, L.T("Objects"));
            InBuildables = GUILayout.Toggle(InBuildables, L.T("Barricades"));
            InDevkit = GUILayout.Toggle(InDevkit, L.T("Volumes/nodes"));
            InSpawns = GUILayout.Toggle(InSpawns, L.T("Spawns"));
            GUILayout.EndHorizontal();
            GUILayout.BeginHorizontal();
            OnlyMissingAssets = GUILayout.Toggle(OnlyMissingAssets, L.T("Only missing assets"));
            ShowBeacons = GUILayout.Toggle(ShowBeacons, L.T("Beacons"));
            GUILayout.EndHorizontal();
            MaxDistance = Gui.FloatField("Max distance (0=any)", "search_dist", MaxDistance, 140);

            GUILayout.BeginHorizontal();
            GUILayout.Label(lastSummary, Gui.Header);
            GUILayout.FlexibleSpace();
            if (Results.Count > 0 && GUILayout.Button(L.T("Select all"), GUILayout.Width(80))) SelectResults(Results);
            if (Results.Count > 0 && GUILayout.Button(L.T("Clear"), GUILayout.Width(50))) Results.Clear();
            GUILayout.EndHorizontal();

            if (!string.IsNullOrEmpty(itemTableReport)) GUILayout.Label(itemTableReport, Gui.Small);

            resultScroll = GUILayout.BeginScrollView(resultScroll, GUILayout.Height(Mathf.Max(200f, WindowRect.height - 345f)));
            // Only the rows on screen are drawn, so a long list stays fast.
            const float row = 44f;
            var area = GUILayoutUtility.GetRect(100f, Results.Count * row, GUILayout.ExpandWidth(true));
            int first = Mathf.Max(0, (int)(resultScroll.y / row)), last = Mathf.Min(Results.Count, first + (int)(WindowRect.height / row) + 2);
            for (int i = first; i < last; i++)
            {
                var r = Results[i];
                var card = new Rect(area.x, area.y + i * row, area.width, row - 4f);
                GUI.Box(card, GUIContent.none, Gui.BoxStyle);
                GUI.Label(new Rect(card.x + 8f, card.y + 3f, card.width - 100f, card.height - 4f),
                    $"<b>{r.Name}</b>\n<size=10>{r.Detail} · {r.Distance:0}m · {Gui.FormatVec(r.Position)}</size>", Gui.RichLabel);
                if (GUI.Button(new Rect(card.xMax - 86f, card.y + 8f, 38f, 24f), "Go")) EditorApi.FocusOn(r.Position, 18f);
                if (GUI.Button(new Rect(card.xMax - 44f, card.y + 8f, 38f, 24f), L.T("Sel"))) SelectResults(new[] { r });
            }
            GUILayout.EndScrollView();
        }

        public override void OnDrawGizmos()
        {
            if (!ShowBeacons || Results.Count == 0) return;
            var g = RuntimeGizmos.Get();
            int n = 0;
            var c = new Color(1f, 0.3f, 1f);
            foreach (var r in Results)
            {
                if (n++ > 400) break;
                g.Line(r.Position, r.Position + Vector3.up * 40f, c);
                g.Cube(r.Position, 1.2f, c);
            }
        }

        public override void OnOverlayGUI()
        {
            if (!ShowBeacons || Results.Count == 0 || Results.Count > 60) return;
            foreach (var r in Results)
                Gui.WorldLabel(r.Position + Vector3.up * 41f, r.Name, new Color(1f, 0.5f, 1f), 3000f);
        }
    }
}
