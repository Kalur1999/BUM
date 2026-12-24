using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using HarmonyLib;
using SDG.Framework.Foliage;
using SDG.Framework.Water;
using SDG.Unturned;
using Unity.Collections;
using UnityEngine;

namespace BetterUnturnedMaps.Core.Patches
{
    /// <summary>Vanilla bakes one foliage tile per frame. Keep going for part of the frame instead.</summary>
    [HarmonyPatch(typeof(FoliageSystem), "Update")]
    internal static class FoliageBakePatch
    {
        public static bool Enabled = true;
        private const int BudgetMs = 25;
        private static readonly Action<FoliageSystem> tick =
            (Action<FoliageSystem>)Delegate.CreateDelegate(typeof(Action<FoliageSystem>), AccessTools.Method(typeof(FoliageSystem), "tickBakeQueue"));
        private static readonly System.Reflection.FieldInfo queue = AccessTools.Field(typeof(FoliageSystem), "bakeQueue");

        static void Postfix(FoliageSystem __instance)
        {
            if (!Enabled || !Level.isEditor || __instance != FoliageSystem.instance || !(queue.GetValue(null) is ICollection q) || q.Count == 0) return;
            var sw = Stopwatch.StartNew();
            while (q.Count > 0 && sw.ElapsedMilliseconds < BudgetMs) tick(__instance);
        }
    }

    /// <summary>
    /// Same chart picture as vanilla, much faster: rays are shot in batches on all CPU cores, and what a collider looks like
    /// is worked out once instead of for every pixel. If anything goes wrong the vanilla version runs instead.
    /// </summary>
    [HarmonyPatch(typeof(Level), nameof(Level.CaptureChartImage))]
    internal static class ChartPatch
    {
        public static bool Enabled = true;
        private const int Columns = 16;
        private static readonly AccessTools.FieldRef<Transform> captureTransform =
            AccessTools.StaticFieldRefAccess<Transform>(AccessTools.Field(typeof(Level), "satelliteCaptureTransform"));

        private static readonly Func<Transform, ResourceSpawnpoint> treeOf = (Func<Transform, ResourceSpawnpoint>)Delegate.CreateDelegate(
            typeof(Func<Transform, ResourceSpawnpoint>), AccessTools.Method(typeof(LevelGround), "FindResourceSpawnpointByTransform"));

        private struct Look
        {
            public bool Ground, Ignore;
            public Color Color;
        }

        static bool Prefix()
        {
            if (!Enabled) return true;
            try
            {
                return !Capture();
            }
            catch (Exception e)
            {
                Log.Exception(e, "Chart, trying the vanilla way");
                return true;
            }
        }

        private static bool Capture()
        {
            var bundle = Bundles.getBundle(Level.info.path + "/Charts.unity3d", false);
            if (bundle == null) return false;
            var heightStrip = bundle.load<Texture2D>("Height_Strip");
            var layerStrip = bundle.load<Texture2D>("Layer_Strip");
            bundle.unload();
            if (heightStrip == null || layerStrip == null) return false;

            var view = captureTransform();
            int width, height;
            float viewWidth, viewHeight, low, high;
            var volume = VolumeManager<CartographyVolume, CartographyVolumeManager>.Get().GetMainVolume();
            if (volume != null)
            {
                volume.GetSatelliteCaptureTransform(out var position, out var rotation);
                view.SetPositionAndRotation(position, rotation);
                var bounds = volume.CalculateWorldBounds();
                low = bounds.min.y;
                high = bounds.max.y;
                var size = volume.CalculateLocalBounds().size;
                width = Mathf.CeilToInt(size.x);
                height = Mathf.CeilToInt(size.z);
                viewWidth = size.x;
                viewHeight = size.z;
            }
            else
            {
                view.SetPositionAndRotation(new Vector3(0f, 1028f, 0f), Quaternion.Euler(90f, 0f, 0f));
                width = height = Level.size;
                viewWidth = viewHeight = Level.size - Level.border * 2f;
                low = WaterVolumeManager.worldSeaLevel;
                high = Level.TERRAIN;
            }

            int scale = Features.PictureSizePatch.For(width, height);
            width *= scale;
            height *= scale;

            var heights = new Color[heightStrip.width + 1];
            for (int i = 0; i < heights.Length; i++) heights[i] = heightStrip.GetPixel(i, 0);
            var looks = new Dictionary<int, Look>();
            var pixels = new Color[width * height];
            var rays = new NativeArray<RaycastCommand>(Columns * height * 4, Allocator.TempJob);
            var hits = new NativeArray<RaycastHit>(rays.Length, Allocator.TempJob);
            var query = new QueryParameters(RayMasks.CHART, false, QueryTriggerInteraction.UseGlobal, Physics.queriesHitBackfaces);
            AccessTools.Method(typeof(Level), "SetAllObjectsAndTreesActiveForSatelliteCapture").Invoke(null, null);
            try
            {
                Physics.SyncTransforms();
                for (int start = 0; start < width; start += Columns)
                {
                    int columns = Mathf.Min(Columns, width - start);
                    for (int c = 0; c < Columns; c++)
                        for (int y = 0; y < height; y++)
                            for (int k = 0; k < 4; k++)
                            {
                                float u = (start + c + (k < 2 ? 0.25f : 0.75f)) / width, v = (y + ((k & 1) == 0 ? 0.25f : 0.75f)) / height;
                                var from = view.TransformPoint(new Vector3((u - 0.5f) * viewWidth, (v - 0.5f) * viewHeight, 0f));
                                rays[(c * height + y) * 4 + k] = new RaycastCommand(from, Vector3.down, query, Level.HEIGHT);
                            }
                    RaycastCommand.ScheduleBatch(rays, hits, 256).Complete();
                    for (int c = 0; c < columns; c++)
                        for (int y = 0; y < height; y++)
                        {
                            int at = (c * height + y) * 4;
                            Color sum = Sample(at) * 0.25f + Sample(at + 1) * 0.25f + Sample(at + 2) * 0.25f + Sample(at + 3) * 0.25f;
                            sum.a = 1f;
                            pixels[y * width + start + c] = sum;
                        }
                }
            }
            finally
            {
                rays.Dispose();
                hits.Dispose();
                AccessTools.Method(typeof(Level), "RestorePreCaptureState").Invoke(null, null);
            }

            var picture = new Texture2D(width, height) { hideFlags = HideFlags.HideAndDontSave };
            picture.SetPixels(pixels);
            picture.Apply();
            ReadWrite.writeBytes(Level.info.path + "/Chart.png", false, false, picture.EncodeToPNG());
            UnityEngine.Object.DestroyImmediate(picture);
            return true;

            Color Sample(int at)
            {
                var hit = hits[at];
                Look look;
                while (true)
                {
                    int id = hit.colliderInstanceID;
                    if (id == 0)
                    {
                        var p = rays[at].from;
                        p.y = LevelGround.getHeight(p);
                        return GroundColor(p);
                    }
                    if (!looks.TryGetValue(id, out look)) looks[id] = look = LookOf(hit.transform, heights[0], layerStrip);
                    if (!look.Ignore) break;
                    Physics.Raycast(hit.point + new Vector3(0f, -0.01f, 0f), Vector3.down, out hit, Level.HEIGHT, RayMasks.CHART);
                }
                return look.Ground ? GroundColor(hit.point) : look.Color;
            }

            Color GroundColor(Vector3 p) =>
                WaterUtility.isPointUnderwater(p) ? heights[0] : heights[(int)(Mathf.InverseLerp(low, high, p.y) * (heightStrip.width - 1)) + 1];
        }

        private static Look LookOf(Transform t, Color water, Texture2D layerStrip)
        {
            var chart = EObjectChart.NONE;
            var obj = LevelObjects.getAsset(t);
            var tree = obj != null ? null : treeOf(t)?.asset;
            if (obj != null) chart = obj.chart;
            else if (tree != null) chart = tree.chart;
            else if (t.gameObject.layer == 19) chart = LevelRoads.FindRoadByRootTransform(t.root)?.GetChartMode() ?? chart;
            int layer = t.gameObject.layer;
            switch (chart)
            {
                case EObjectChart.IGNORE: return new Look { Ignore = true };
                case EObjectChart.WATER: return new Look { Color = water };
                case EObjectChart.GROUND: layer = 20; break;
                case EObjectChart.HIGHWAY: layer = 0; break;
                case EObjectChart.ROAD: layer = 1; break;
                case EObjectChart.STREET: layer = 2; break;
                case EObjectChart.PATH: layer = 3; break;
                case EObjectChart.LARGE: layer = 15; break;
                case EObjectChart.MEDIUM: layer = 16; break;
                case EObjectChart.CLIFF: layer = 4; break;
            }
            return layer == 20 ? new Look { Ground = true } : new Look { Color = layerStrip.GetPixel(layer, 0) };
        }
    }
}
