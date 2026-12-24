using System;
using System.Collections.Generic;
using System.Linq;
using BetterUnturnedMaps.Collab.Sync;
using BetterUnturnedMaps.Core;
using BetterUnturnedMaps.UI;
using HarmonyLib;
using SDG.Framework.Devkit;
using SDG.Framework.Devkit.Transactions;
using SDG.Framework.Landscapes;
using SDG.Unturned;
using UnityEngine;

namespace BetterUnturnedMaps.Features
{
    /// <summary>Random land, painting between two heights, and cleaning doubled ground materials.</summary>
    public sealed class LandFeature : Feature
    {
        public override string Id => "land";
        public override string Title => "Land";
        public override string About => "Random terrain, and painting only at some heights";
        public override string Icon => "hills";
        public override bool EditsMap => true;
        public override Vector2 DefaultWindowSize => new Vector2(400, 660);

        private static readonly string[] Shapes = Enum.GetNames(typeof(TerrainShape));
        private const int PreviewSize = 128;

        public readonly TerrainRecipe Recipe = new TerrainRecipe();
        public float Low = -20f, High = 80f, Edge = 32f;
        private int area;
        private Texture2D preview;
        private string previewOf;

        /// <summary>Paint limits, read by the patch below.</summary>
        public static bool Limit;
        public static float MinY, MaxY = 100f;
        private float minSlope, maxSlope = 90f;

        public override void OnEditorUnloaded() => Limit = false;

        public static bool WholeMap(out Rect r)
        {
            r = default;
            if (!TerrainApi.HasLandscape) return false;
            var tiles = TerrainApi.Tiles.Keys;
            r = Rect.MinMaxRect(tiles.Min(c => c.x) * TerrainApi.TileSize, tiles.Min(c => c.y) * TerrainApi.TileSize,
                (tiles.Max(c => c.x) + 1) * TerrainApi.TileSize, (tiles.Max(c => c.y) + 1) * TerrainApi.TileSize);
            return true;
        }

        private bool Area(out Rect r)
        {
            if (area == 0) return WholeMap(out r);
            var t = Bum.Get<TerrainStampFeature>();
            r = Rect.MinMaxRect(t.MinX, t.MinZ, t.MaxX, t.MaxZ);
            return t.HasRegion && TerrainApi.HasLandscape;
        }

        public TerrainStamp Generate(Rect r)
        {
            int w = Mathf.RoundToInt(r.width / TerrainApi.HStep) + 1, h = Mathf.RoundToInt(r.height / TerrainApi.HStep) + 1;
            var heights = Recipe.Build(w, h, TerrainApi.HStep);
            for (int i = 0; i < heights.Length; i++) heights[i] = Mathf.Lerp(Low, High, heights[i]);
            Recipe.Erode(heights, w, h, TerrainApi.HStep);
            return new TerrainStamp { Name = "Random land " + Recipe.Seed, SourceMap = EditorApi.MapName, OriginX = r.xMin, OriginZ = r.yMin, W = w, H = h, Heights = heights };
        }

        private void DrawPreview()
        {
            if (Event.current.type == EventType.Layout)
            {
                string now = Recipe.Shape + "|" + Recipe.Seed + "|" + Recipe.Size + "|" + Recipe.Detail + "|" + area;
                if (now != previewOf)
                {
                    previewOf = now;
                    BuildPreview();
                }
            }
            var at = GUILayoutUtility.GetRect(150, 150, GUILayout.ExpandWidth(true));
            if (preview != null) GUI.DrawTexture(new Rect(at.center.x - 75, at.y, 150, 150), preview);
        }

        private void BuildPreview()
        {
            if (!Area(out var r)) r = new Rect(0, 0, 2048, 2048);
            var h = Recipe.Build(PreviewSize, PreviewSize, Mathf.Max(r.width, r.height) / PreviewSize);
            if (preview == null) preview = new Texture2D(PreviewSize, PreviewSize, TextureFormat.RGBA32, false) { hideFlags = HideFlags.HideAndDontSave, wrapMode = TextureWrapMode.Clamp };
            var px = new Color[h.Length];
            for (int i = 0; i < h.Length; i++)
            {
                float next = i % PreviewSize < PreviewSize - 1 ? h[i + 1] : h[i];
                px[i] = Color.Lerp(new Color(0.16f, 0.24f, 0.14f), new Color(0.9f, 0.92f, 0.85f), h[i]) * Mathf.Clamp(1f + (h[i] - next) * 6f, 0.5f, 1.4f);
                px[i].a = 1f;
            }
            preview.SetPixels(px);
            preview.Apply();
        }

        public override void DrawWindow()
        {
            Gui.Section("Random land");
            DrawPreview();
            Recipe.Shape = (TerrainShape)Gui.Segment((int)Recipe.Shape, Shapes);
            GUILayout.BeginHorizontal();
            Recipe.Seed = Gui.IntField("Seed", "land_seed", Recipe.Seed, 60);
            if (GUILayout.Button(L.T("Another one"), GUILayout.Width(120))) Recipe.Seed = UnityEngine.Random.Range(1, 1000000);
            GUILayout.EndHorizontal();
            Recipe.Size = Gui.Slider("Hill size, m", Recipe.Size, 50f, 2000f, "0");
            Recipe.Detail = Gui.Slider("Roughness", Recipe.Detail, 0.1f, 0.7f);
            GUILayout.BeginHorizontal();
            Low = Gui.FloatField("Lowest, m", "land_low", Low, 76);
            High = Gui.FloatField("Highest, m", "land_high", High, 76);
            GUILayout.EndHorizontal();
            Recipe.Erosion = Mathf.RoundToInt(Gui.Slider("Erosion", Recipe.Erosion, 0f, 200f, "0"));
            if (Recipe.Erosion > 0) Recipe.Steepest = Gui.Slider("Steepest slope", Recipe.Steepest, 10f, 70f, "0\u00B0");
            Edge = Gui.Slider("Soft edge, m", Edge, 0f, 256f, "0");
            area = Gui.Segment(area, new[] { "Whole map", "Region from Terrain window" });
            bool ready = Area(out var rect);
            if (!ready) Gui.Hint(area == 0 ? "This map has no landscape tiles to paste onto" : "Pick a region first");
            GUI.enabled = ready;
            if (Gui.PrimaryButton(L.T("Make the land"))) Bum.Get<TerrainStampFeature>().PasteHeightsAt(Generate(rect), Edge);
            GUI.enabled = true;
            Gui.Hint("Replaces the heights there. Ctrl+Z in the terrain tool takes it back.");

            Gui.Section("Paint between heights");
            Limit = GUILayout.Toggle(Limit, L.T("Brush only paints between these heights"));
            GUILayout.BeginHorizontal();
            MinY = Gui.FloatField("From, m", "land_min", MinY, 60);
            MaxY = Gui.FloatField("To, m", "land_max", MaxY, 60);
            GUILayout.EndHorizontal();
            GUILayout.BeginHorizontal();
            if (GUILayout.Button(L.T("From = ground here"))) MinY = Mathf.Round(EditorApi.GroundHeight(EditorApi.CameraPosition, MinY));
            if (GUILayout.Button(L.T("To = ground here"))) MaxY = Mathf.Round(EditorApi.GroundHeight(EditorApi.CameraPosition, MaxY));
            GUILayout.EndHorizontal();
            minSlope = Gui.Slider("Slope from", minSlope, 0f, 90f, "0\u00B0");
            maxSlope = Gui.Slider("Slope to", maxSlope, 0f, 90f, "0\u00B0");
            var material = Assets.find(TerrainEditor.splatmapMaterialTarget);
            GUI.enabled = material != null && ready;
            if (GUILayout.Button(material == null ? L.T("Pick a material in the terrain tool to fill with it") : L.F("Fill the area with {0}", material.FriendlyName)))
                Gui.Success(L.F("Painted {0} spots", Fill(rect, TerrainEditor.splatmapMaterialTarget, MinY, MaxY, minSlope, maxSlope)));
            GUI.enabled = true;

            Gui.Section("Clean up");
            if (GUILayout.Button(L.T("Merge doubled ground materials"))) Gui.Toast(L.F("Merged {0}", MergeLayers()));
        }

        /// <summary>Paint a material on all ground between two heights and slopes.</summary>
        public static int Fill(Rect r, AssetReference<LandscapeMaterialAsset> material, float low, float high, float slopeFrom, float slopeTo)
        {
            int n = 0;
            bool slopes = slopeFrom > 0f || slopeTo < 90f;
            var layers = new Dictionary<LandscapeCoord, int>();
            DevkitTransactionManager.beginTransaction("Fill");
            Landscape.clearSplatmapTransactions();
            try
            {
                Landscape.writeSplatmap(new Bounds(new Vector3(r.center.x, 0f, r.center.y), new Vector3(r.width - 0.1f, 1f, r.height - 0.1f)), (coord, at, world, weights) =>
                {
                    if (world.y < low || world.y > high) return;
                    if (slopes)
                    {
                        if (!Landscape.getNormal(world, out var normal)) return;
                        float angle = Vector3.Angle(Vector3.up, normal);
                        if (angle < slopeFrom || angle > slopeTo) return;
                    }
                    if (!layers.TryGetValue(coord, out int layer)) layers[coord] = layer = LayerFor(Landscape.getTile(coord), material);
                    if (layer < 0) return;
                    for (int i = 0; i < weights.Length; i++) weights[i] = i == layer ? 1f : 0f;
                    n++;
                });
            }
            finally { DevkitTransactionManager.endTransaction(); }
            if (layers.ContainsValue(-1)) Gui.Error(L.T("Some tiles already use 8 materials, so they were skipped."));
            return n;
        }

        private static int LayerFor(LandscapeTile tile, AssetReference<LandscapeMaterialAsset> material)
        {
            int free = -1;
            for (int i = 0; i < TerrainApi.Layers; i++)
            {
                if (tile.materials[i] == material) return i;
                if (free < 0 && !tile.materials[i].isValid) free = i;
            }
            if (free < 0) return -1;
            tile.materials[free] = material;
            tile.updatePrototypes();
            return free;
        }

        /// <summary>A tile can list the same material twice, which wastes one of its 8 slots.</summary>
        public static int MergeLayers()
        {
            int n = 0;
            if (!TerrainApi.HasLandscape) return 0;
            foreach (var tile in TerrainApi.Tiles.Values)
            {
                bool changed = false;
                for (int b = 1; b < TerrainApi.Layers; b++)
                {
                    if (!tile.materials[b].isValid) continue;
                    int a = 0;
                    while (a < b && tile.materials[a] != tile.materials[b]) a++;
                    if (a == b) continue;
                    for (int i = 0; i < TerrainApi.SRes; i++)
                        for (int j = 0; j < TerrainApi.SRes; j++)
                        {
                            tile.splatmap[i, j, a] = Mathf.Clamp01(tile.splatmap[i, j, a] + tile.splatmap[i, j, b]);
                            tile.splatmap[i, j, b] = 0f;
                        }
                    tile.materials[b] = AssetReference<LandscapeMaterialAsset>.invalid;
                    changed = true;
                    n++;
                }
                if (!changed) continue;
                tile.updatePrototypes();
                tile.data.SetAlphamaps(0, 0, tile.splatmap);
                if (TerrainSync.ShouldSend) TerrainSync.Instance.MarkWholeTile(tile, false, true, false);
            }
            if (n > 0)
            {
                // Older paint steps point at the slots that are gone now.
                DevkitTransactionManager.resetTransactions();
                LevelHierarchy.MarkDirty();
            }
            return n;
        }
    }

    /// <summary>Keeps the vanilla paint brushes between the two heights.</summary>
    [HarmonyPatch]
    internal static class PaintLimitPatch
    {
        private static IEnumerable<System.Reflection.MethodBase> TargetMethods()
        {
            yield return AccessTools.Method(typeof(TerrainEditor), "handleSplatmapWritePaint");
            yield return AccessTools.Method(typeof(TerrainEditor), "handleSplatmapWriteAuto");
            yield return AccessTools.Method(typeof(TerrainEditor), "handleSplatmapWriteSmooth");
        }

        internal static bool Prefix(Vector3 worldPosition) => !LandFeature.Limit || (worldPosition.y >= LandFeature.MinY && worldPosition.y <= LandFeature.MaxY);
    }
}
