using System.Collections.Generic;
using System.Linq;
using System.Text;
using BetterUnturnedMaps.Core;
using BetterUnturnedMaps.UI;
using SDG.Framework.Foliage;
using SDG.Unturned;
using UnityEngine;

namespace BetterUnturnedMaps.Features
{
    /// <summary>Map overview (counts per system/asset/table) and a finder for stacked duplicate objects.</summary>
    public sealed class MapStatsFeature : Feature
    {
        public override string Id => "stats";
        public override string Title => "Map Stats & Cleanup";
        public override string Icon => "stats";
        public override int Group => 2;
        public override bool EditsMap => true;
        public override string ToolbarLabel => "Stats";
        public override Vector2 DefaultWindowSize => new Vector2(380, 520);

        private string report = "Press Refresh.";
        private readonly List<LevelObject> duplicates = new List<LevelObject>();
        private float dupTolerance = 0.05f;

        public string BuildReport()
        {
            var sb = new StringBuilder();
            var objects = EditorApi.AllObjects().ToList();
            int missing = objects.Count(o => o.asset == null);
            sb.AppendLine($"<b>Objects:</b> {objects.Count} ({missing} missing assets) · barricades/structures: {EditorApi.AllBuildables().Count()}");
            foreach (var g in objects.GroupBy(EditorApi.ObjectName).OrderByDescending(g => g.Count()).Take(15))
                sb.AppendLine($"   {g.Count(),6} × {g.Key}");
            var dk = EditorApi.DevkitItems().Where(i => !DevkitSerializer.IsExcluded(i)).GroupBy(i => i.GetType().Name).OrderByDescending(g => g.Count());
            sb.AppendLine("<b>Volumes & nodes:</b>");
            foreach (var g in dk) sb.AppendLine($"   {g.Count(),6} × {g.Key}");
            sb.AppendLine("<b>Spawns:</b>");
            foreach (var k in SpawnApi.AllKinds)
            {
                sb.AppendLine($"   {k}: {SpawnApi.Count(k)}" + (SpawnApi.HasTables(k) ? $" in {SpawnApi.TableCount(k)} tables" : ""));
                if (!SpawnApi.HasTables(k)) continue;
                var counts = new int[SpawnApi.TableCount(k)];
                int invalid = 0;
                foreach (var s in SpawnApi.Enumerate(k))
                {
                    if (s.Type < counts.Length) counts[s.Type]++;
                    else invalid++;
                }
                for (int i = 0; i < counts.Length; i++)
                    if (counts[i] == 0) sb.AppendLine($"      table {i} \"{SpawnApi.TableName(k, i)}\" has no spawns");
                if (invalid > 0) sb.AppendLine($"      {UI.Theme.Tag(UI.Theme.Danger)}{invalid} spawns point at a missing table!</color>");
            }
            sb.AppendLine($"<b>Landscape tiles:</b> {TerrainApi.Tiles?.Count ?? 0} · <b>Roads:</b> {Collab.Sync.RoadSync.Roads?.Count ?? 0}");
            return sb.ToString();
        }

        public int FindDuplicates()
        {
            duplicates.Clear();
            var seen = new Dictionary<(System.Guid, int, int, int), LevelObject>();
            float inv = 1f / Mathf.Max(0.001f, dupTolerance);
            foreach (var o in EditorApi.AllObjects())
            {
                var t = o.transform;
                if (t == null) continue;
                var p = t.position;
                var key = (o.GUID, Mathf.RoundToInt(p.x * inv), Mathf.RoundToInt(p.y * inv), Mathf.RoundToInt(p.z * inv));
                if (seen.TryGetValue(key, out var first))
                {
                    if (Quaternion.Angle(first.transform.rotation, t.rotation) < 1f && (first.transform.localScale - t.localScale).sqrMagnitude < 0.0001f)
                        duplicates.Add(o);
                }
                else
                {
                    seen[key] = o;
                }
            }
            return duplicates.Count;
        }

        public void DeleteDuplicates()
        {
            LevelObjects.step++;
            int n = 0;
            foreach (var o in duplicates)
            {
                if (o.transform == null) continue;
                if (EditorObjects.containsSelection(o.transform)) EditorObjects.removeSelection(o.transform);
                LevelObjects.registerRemoveObject(o.transform);
                n++;
            }
            duplicates.Clear();
            Gui.Success(L.F("Removed {0} duplicate objects (Ctrl+Z in the object tool restores them)", n));
        }

        public override void DrawWindow()
        {
            if (GUILayout.Button(L.T("Refresh"))) report = BuildReport();
            GUILayout.Label(report, Gui.Wrap);

            Gui.Section("Stacked duplicate objects");
            Gui.Hint(L.T("The same object twice in the same spot, usually from pasting twice. You can't see it in game, but it costs performance."));
            dupTolerance = Gui.FloatField("Position tolerance", "dup_tol", dupTolerance, 120);
            GUILayout.BeginHorizontal();
            if (GUILayout.Button(L.T("Find"))) Gui.Toast(L.F("Found {0} duplicate objects", FindDuplicates()));
            if (duplicates.Count > 0 && GUILayout.Button(L.T("Select"))) EditorApi.SelectObjects(duplicates.Where(d => d.transform != null).Select(d => d.transform), false);
            if (duplicates.Count > 0 && GUILayout.Button(L.F("Delete {0}", duplicates.Count))) DeleteDuplicates();
            GUILayout.EndHorizontal();
        }

        public override void OnDrawGizmos()
        {
            if (duplicates.Count == 0 || !WindowOpen) return;
            var g = RuntimeGizmos.Get();
            int n = 0;
            foreach (var d in duplicates)
            {
                if (d.transform == null || n++ > 500) continue;
                g.Line(d.transform.position, d.transform.position + Vector3.up * 25f, Color.red);
            }
        }
    }
}
