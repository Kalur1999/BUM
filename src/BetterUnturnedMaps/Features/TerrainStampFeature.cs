using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using BetterUnturnedMaps.Collab.Sync;
using BetterUnturnedMaps.Core;
using BetterUnturnedMaps.UI;
using HarmonyLib;
using SDG.Framework.Devkit;
using SDG.Framework.Devkit.Transactions;
using SDG.Framework.Foliage;
using SDG.Framework.Landscapes;
using SDG.Unturned;
using UnityEngine;
using UnityEngine.EventSystems;

namespace BetterUnturnedMaps.Features
{
    /// <summary>
    /// Copy any rectangle of terrain (heights, painted materials, holes, foliage, trees/rocks, roads and everything
    /// placed on it) and paste it elsewhere or into another map, rotated/mirrored, with edge blending. The last paste
    /// can be moved around (X/Z/height/rotation) and is re-applied at the new spot. Stamps are saved to disk.
    /// </summary>
    public sealed class TerrainStampFeature : Feature
    {
        public override string Id => "stamp";
        public override string Title => "Terrain stamp";
        public override string Icon => "terrain";
        public override int Group => 1;
        public override bool EditsMap => true;
        public override string ToolbarLabel => "Terrain";
        public override Vector2 DefaultWindowSize => new Vector2(400, 600);

        public enum HeightMode { Absolute, MatchEdges, Offset }
        public enum BlendMode { Replace, Raise, Lower }

        // Region
        public float MinX, MinZ, MaxX = 64, MaxZ = 64;
        public bool HasRegion;
        private bool picking, pickDragging;
        private Vector3 pickStart;

        // Copy options
        public bool CopyHeights = true, CopySplat = true, CopyHoles = true, CopyFoliage = true, CopyObjects = true, CopyDevkit = true, CopySpawns = true;
        public bool CopyTrees = true, CopyRoads = true;

        // Stamp + paste options
        public TerrainStamp Stamp;
        public int Rotation;           // 0..3 (×90°)
        public bool Mirror;
        public HeightMode Heights = HeightMode.MatchEdges;
        public BlendMode Blend = BlendMode.Replace;
        public float OffsetY;
        public float Falloff = 8f;
        public float Strength = 1f;
        public bool PasteHeights = true, PasteSplat = true, PasteHoles = true, PasteFoliage = true, ReplaceFoliage = true, PasteContent = true;
        public bool PasteTrees = true, ReplaceTrees = true, PasteRoads = true;
        public bool AddMissingMaterials = true;
        public bool Placing;
        private bool hasPreview;
        private Vector3 previewCenter;

        // Move last paste
        private PasteRecord last;
        public bool MovingPaste;
        private bool moveDragging;
        private Vector3 moveStart, moveCur;
        public float MoveStep = 4f, MoveStepY = 1f;

        // Library / RAW
        private string saveName = "";
        private string rawPath = "";
        private int rawW, rawH;
        private float rawMinY, rawMaxY = 100f, rawSizeX = 512f, rawSizeZ = 512f;

        private string StampDir => Path.Combine(Bum.DataDir, "Stamps");

        public override bool CapturesWorldMouse => (picking || Placing || MovingPaste) && !EditorApi.IsFlying;

        public override void OnEditorUnloaded()
        {
            picking = false;
            Placing = false;
            MovingPaste = false;
            moveDragging = false;
            last = null;
        }

        // ---- Region picking ---------------------------------------------------------------------------

        private static bool OverUI() => Gui.MouseOverOurWindows || (EventSystem.current != null && EventSystem.current.IsPointerOverGameObject());

        private static bool TerrainHit(out Vector3 p)
        {
            p = Vector3.zero;
            if (!Physics.Raycast(EditorApi.CursorRay, out var hit, 8192f, RayMasks.EDITOR_WORLD)) return false;
            p = hit.point;
            return true;
        }

        public void SetRegion(float x0, float z0, float x1, float z1)
        {
            MinX = Mathf.Floor(Mathf.Min(x0, x1) / 4f) * 4f;
            MinZ = Mathf.Floor(Mathf.Min(z0, z1) / 4f) * 4f;
            MaxX = Mathf.Ceil(Mathf.Max(x0, x1) / 4f) * 4f;
            MaxZ = Mathf.Ceil(Mathf.Max(z0, z1) / 4f) * 4f;
            if (MaxX - MinX < 4) MaxX = MinX + 4;
            if (MaxZ - MinZ < 4) MaxZ = MinZ + 4;
            HasRegion = true;
        }

        public override void OnUpdate()
        {
            if (EditorApi.IsFlying) return;
            if (picking)
            {
                if (Input.GetKeyDown(KeyCode.Escape) || Input.GetMouseButtonDown(1)) { picking = false; pickDragging = false; return; }
                if (Input.GetMouseButtonDown(0) && !OverUI() && TerrainHit(out pickStart)) pickDragging = true;
                if (pickDragging && TerrainHit(out var cur)) SetRegion(pickStart.x, pickStart.z, cur.x, cur.z);
                if (Input.GetMouseButtonUp(0) && pickDragging)
                {
                    pickDragging = false;
                    picking = false;
                    Gui.Toast(L.F("Region {0:0}×{1:0} m selected", MaxX - MinX, MaxZ - MinZ));
                }
                return;
            }
            if (MovingPaste)
            {
                UpdateMoving();
                return;
            }
            hasPreview = false;
            if (!Placing || Stamp == null) return;
            if (Input.GetKeyDown(KeyCode.Escape) || Input.GetMouseButtonDown(1)) { Placing = false; return; }
            if (EditorApi.KeysAllowed && Input.GetKeyDown(KeyCode.R)) Rotation = (Rotation + 1) % 4;
            if (!TerrainHit(out previewCenter)) return;
            hasPreview = true;
            if (Input.GetMouseButtonDown(0) && !OverUI())
            {
                Paste(previewCenter);
                if (!(Input.GetKey(KeyCode.LeftShift) || Input.GetKey(KeyCode.RightShift))) Placing = false;
            }
        }

        private void UpdateMoving()
        {
            if (last == null)
            {
                MovingPaste = false;
                return;
            }
            if (Input.GetKeyDown(KeyCode.Escape) || Input.GetMouseButtonDown(1))
            {
                MovingPaste = false;
                moveDragging = false;
                return;
            }
            if (EditorApi.KeysAllowed)
            {
                if (Input.GetKeyDown(KeyCode.LeftArrow)) MoveLast(-MoveStep, 0, 0, 0, false);
                if (Input.GetKeyDown(KeyCode.RightArrow)) MoveLast(MoveStep, 0, 0, 0, false);
                if (Input.GetKeyDown(KeyCode.DownArrow)) MoveLast(0, -MoveStep, 0, 0, false);
                if (Input.GetKeyDown(KeyCode.UpArrow)) MoveLast(0, MoveStep, 0, 0, false);
                if (Input.GetKeyDown(KeyCode.PageUp)) MoveLast(0, 0, MoveStepY, 0, false);
                if (Input.GetKeyDown(KeyCode.PageDown)) MoveLast(0, 0, -MoveStepY, 0, false);
                if (Input.GetKeyDown(KeyCode.R)) MoveLast(0, 0, 0, 1, false);
            }
            if (Input.GetMouseButtonDown(0) && !OverUI() && TerrainHit(out moveStart))
            {
                moveDragging = true;
                moveCur = moveStart;
            }
            if (moveDragging && TerrainHit(out var cur)) moveCur = cur;
            if (moveDragging && Input.GetMouseButtonUp(0))
            {
                moveDragging = false;
                var d = DragDelta();
                if (d.x != 0 || d.y != 0) MoveLast(d.x, d.y, 0, 0, false);
            }
        }

        private Vector2 DragDelta() => new Vector2(Mathf.Round((moveCur.x - moveStart.x) / 4f) * 4f, Mathf.Round((moveCur.z - moveStart.z) / 4f) * 4f);

        // ---- Copy -------------------------------------------------------------------------------------

        public bool CopyRegion()
        {
            if (!HasRegion)
            {
                Gui.Error(L.T("Pick a region first"));
                return false;
            }
            try
            {
                var t0 = Time.realtimeSinceStartup;
                Stamp = TerrainStamp.Capture(MinX, MinZ, MaxX, MaxZ, CopyHeights, CopySplat, CopyHoles, CopyFoliage, CopyObjects, CopyDevkit, CopySpawns, CopyTrees, CopyRoads);
                Stamp.Name = "Stamp " + DateTime.Now.ToString("HHmmss");
                Gui.Success(L.F("Copied {0} in {1:0} ms", Stamp.Summary, (Time.realtimeSinceStartup - t0) * 1000));
                return true;
            }
            catch (Exception e)
            {
                Log.Exception(e, "Stamp copy");
                Gui.Error(L.F("Copy failed: {0}", e.Message));
                return false;
            }
        }

        // ---- Placement --------------------------------------------------------------------------------

        private struct Placement
        {
            public float MinX, MinZ, FX, FZ, Lx, Lz, YOff, ExtraY;
            public int Rot;
            public bool Mirror;
            public float SrcX, SrcZ;

            public bool ToLocal(float x, float z, out float u, out float v)
            {
                float dx = x - MinX, dz = z - MinZ;
                u = v = 0;
                if (dx < -0.01f || dz < -0.01f || dx > FX + 0.01f || dz > FZ + 0.01f) return false;
                switch (Rot)
                {
                    case 0: u = dx; v = dz; break;
                    case 1: u = dz; v = Lz - dx; break;
                    case 2: u = Lx - dx; v = Lz - dz; break;
                    default: u = Lx - dz; v = dx; break;
                }
                if (Mirror) u = Lx - u;
                return true;
            }

            /// <summary>Source-world position (as captured) to target-world position.</summary>
            public Vector3 ToWorld(Vector3 p)
            {
                float u = p.x - SrcX, v = p.z - SrcZ;
                if (Mirror) u = Lx - u;
                float dx, dz;
                switch (Rot)
                {
                    case 0: dx = u; dz = v; break;
                    case 1: dz = u; dx = Lz - v; break;
                    case 2: dx = Lx - u; dz = Lz - v; break;
                    default: dz = Lx - u; dx = v; break;
                }
                return new Vector3(MinX + dx, p.y + YOff, MinZ + dz);
            }

            public float Yaw => -90f * Rot;

            public Quaternion MapRot(Quaternion q)
            {
                if (Mirror) q = new Quaternion(q.x, -q.y, -q.z, q.w);
                return Quaternion.Euler(0, Yaw, 0) * q;
            }

            /// <summary>Direction vector (road tangents).</summary>
            public Vector3 MapDir(Vector3 d)
            {
                if (Mirror) d.x = -d.x;
                return Quaternion.Euler(0, Yaw, 0) * d;
            }

            public float EdgeDistance(float x, float z)
            {
                float dx = x - MinX, dz = z - MinZ;
                return Mathf.Min(Mathf.Min(dx, FX - dx), Mathf.Min(dz, FZ - dz));
            }

            public Rect Rect => new Rect(MinX, MinZ, FX, FZ);
            public Bounds Bounds => new Bounds(new Vector3(MinX + FX / 2f, 0, MinZ + FZ / 2f), new Vector3(FX, 8192f, FZ));
        }

        private Placement MakePlacement(TerrainStamp st, float minX, float minZ, int rot, bool mirror, float extraY)
        {
            var p = new Placement
            {
                FX = rot % 2 == 1 ? st.SizeZ : st.SizeX, FZ = rot % 2 == 1 ? st.SizeX : st.SizeZ,
                Lx = st.SizeX, Lz = st.SizeZ, Rot = rot, Mirror = mirror,
                SrcX = st.OriginX, SrcZ = st.OriginZ, MinX = minX, MinZ = minZ, ExtraY = extraY,
            };
            p.YOff = ComputeYOffset(st, p) + extraY;
            return p;
        }

        private Placement MakePlacement(Vector3 center, bool atOrigin)
        {
            float fx = Rotation % 2 == 1 ? Stamp.SizeZ : Stamp.SizeX, fz = Rotation % 2 == 1 ? Stamp.SizeX : Stamp.SizeZ;
            float minX = atOrigin ? Stamp.OriginX : Mathf.Round((center.x - fx / 2f) / 4f) * 4f;
            float minZ = atOrigin ? Stamp.OriginZ : Mathf.Round((center.z - fz / 2f) / 4f) * 4f;
            return MakePlacement(Stamp, minX, minZ, Rotation, Mirror, 0f);
        }

        private float ComputeYOffset(TerrainStamp st, Placement p)
        {
            float off = OffsetY;
            if (Heights == HeightMode.Offset || Heights == HeightMode.Absolute || !st.HasHeights) return Heights == HeightMode.Absolute ? 0f : off;
            // Match the average height along the footprint border so the stamp blends in.
            double sum = 0;
            int n = 0;
            for (float t = 0; t <= 1.0001f; t += 0.05f)
            {
                Add(p.MinX + t * p.FX, p.MinZ);
                Add(p.MinX + t * p.FX, p.MinZ + p.FZ);
                Add(p.MinX, p.MinZ + t * p.FZ);
                Add(p.MinX + p.FX, p.MinZ + t * p.FZ);
            }
            void Add(float x, float z)
            {
                if (TerrainApi.SampleHeight01(x, z, out var h))
                {
                    sum += TerrainApi.ToWorldY(h);
                    n++;
                }
            }
            if (n == 0) return off;
            return (float)(sum / n) - st.BorderAverage() + off;
        }

        private float Weight(Placement p, float x, float z)
        {
            float d = p.EdgeDistance(x, z);
            if (d < -0.01f) return 0;
            float w = Falloff <= 0.01f ? 1f : Mathf.SmoothStep(0f, 1f, Mathf.Clamp01(d / Falloff));
            return w * Strength;
        }

        /// <summary>Keeps things at the same height above the ground they stood on, on the ground they land on.</summary>
        private static Vector3 OnGround(TerrainStamp st, Placement p, Vector3 src)
        {
            var dst = p.ToWorld(src);
            if (!st.HasHeights || !TerrainApi.SampleHeight01(dst.x, dst.z, out var h)) return dst;
            float srcGround = st.HeightAt(src.x - st.OriginX, src.z - st.OriginZ);
            if (float.IsNaN(srcGround)) return dst;
            dst.y = TerrainApi.ToWorldY(h) + (src.y - srcGround);
            return dst;
        }

        // ---- Paste ------------------------------------------------------------------------------------

        private sealed class TileSnap
        {
            public float[,] H;
            public float[,,] S;
            public bool[,] Holes;
            public AssetReference<LandscapeMaterialAsset>[] Mats;
        }

        /// <summary>Everything needed to take the last paste back and redo it somewhere else.</summary>
        private sealed class PasteRecord
        {
            public TerrainStamp Stamp;
            public string Map;
            public Placement P;
            public readonly Dictionary<LandscapeCoord, TileSnap> Tiles = new Dictionary<LandscapeCoord, TileSnap>();
            public bool Heights, Splat, Holes;
            public Dictionary<FoliageCoord, List<StampFoliage>> Foliage;
            public Dictionary<Vector2Int, List<TreeData>> Trees;
            public readonly List<Road> Roads = new List<Road>();
            public ClipboardFeature.PasteResult Content;
        }

        /// <summary>Paste heights exactly where the stamp says, whatever is set in this window. Can be undone and moved like any paste.</summary>
        public string PasteHeightsAt(TerrainStamp st, float edge)
        {
            var keep = (Heights, Blend, Falloff, Strength, PasteHeights);
            (Heights, Blend, Falloff, Strength, PasteHeights) = (HeightMode.Absolute, BlendMode.Replace, edge, 1f, true);
            try { return PasteAt(st, MakePlacement(st, st.OriginX, st.OriginZ, 0, false, 0f), quiet: false); }
            finally { (Heights, Blend, Falloff, Strength, PasteHeights) = keep; }
        }

        public string Paste(Vector3 center, bool atOrigin = false)
        {
            if (Stamp == null) return "no stamp";
            var p = MakePlacement(center, atOrigin);
            return PasteAt(Stamp, p, quiet: false);
        }

        private string PasteAt(TerrainStamp st, Placement p, bool quiet)
        {
            if (!TerrainApi.HasLandscape && (PasteHeights || PasteSplat))
            {
                Gui.Error(L.T("This map has no landscape tiles to paste onto"));
                return "no landscape";
            }
            var bounds = p.Bounds;
            var t0 = Time.realtimeSinceStartup;
            var parts = new List<string>();
            var rec = new PasteRecord { Stamp = st, Map = EditorApi.MapName, P = p };
            try
            {
                bool heights = PasteHeights && st.HasHeights, splat = PasteSplat && st.HasSplat, holes = PasteHoles && st.HasHoles;
                if (heights || splat || holes) SnapshotTerrain(rec, bounds);
                rec.Heights = heights;
                rec.Splat = splat;
                rec.Holes = holes;

                DevkitTransactionManager.beginTransaction("Terrain stamp");
                Landscape.clearHeightmapTransactions();
                Landscape.clearSplatmapTransactions();
                Landscape.clearHoleTransactions();
                try
                {
                    if (heights)
                    {
                        var blend = Blend;
                        Landscape.writeHeightmap(bounds, (tc, hc, wp, cur) =>
                        {
                            if (!p.ToLocal(wp.x, wp.z, out var u, out var v)) return cur;
                            float h = st.HeightAt(u, v);
                            if (float.IsNaN(h)) return cur;
                            float target = TerrainApi.To01(h + p.YOff);
                            if (blend == BlendMode.Raise) target = Mathf.Max(cur, target);
                            else if (blend == BlendMode.Lower) target = Mathf.Min(cur, target);
                            return Mathf.Lerp(cur, target, Weight(p, wp.x, wp.z));
                        });
                        parts.Add("heights");
                    }
                    if (splat)
                    {
                        PasteSplatmap(st, p, bounds);
                        parts.Add("materials");
                    }
                    if (holes)
                    {
                        Landscape.writeHoles(bounds, (wp, cur) =>
                        {
                            if (!p.ToLocal(wp.x, wp.z, out var u, out var v)) return cur;
                            int ti = st.TexelIndex(u, v);
                            if (ti < 0 || Weight(p, wp.x, wp.z) < 0.5f) return cur;
                            return st.Holes[ti] != 0;
                        });
                        parts.Add("holes");
                    }
                }
                finally
                {
                    DevkitTransactionManager.endTransaction();
                }
                Landscape.applyLOD();
                LevelHierarchy.MarkDirty();

                if (PasteFoliage && st.Foliage != null && st.Foliage.Count > 0)
                {
                    rec.Foliage = SnapshotFoliage(p.Rect);
                    int removed = ReplaceFoliage ? ClearFoliage(p) : 0;
                    int added = 0;
                    foreach (var f in st.Foliage)
                    {
                        var m = f.Matrix;
                        var pos = OnGround(st, p, m.GetPosition());
                        var rot = p.MapRot(m.rotation);
                        FoliageSystem.addInstance(new AssetReference<FoliageInstancedMeshInfoAsset>(f.Asset), pos, rot, m.lossyScale, f.ClearWhenBaked);
                        added++;
                    }
                    parts.Add($"foliage (+{added} −{removed})");
                }

                if (PasteTrees && st.Trees.Count > 0)
                {
                    rec.Trees = new Dictionary<Vector2Int, List<TreeData>>();
                    foreach (var c in TreeApi.RegionsIn(p.Rect)) rec.Trees[c] = TreeApi.InRegion(c);
                    int removed = ReplaceTrees ? TreeApi.RemoveIn(p.Rect) : 0;
                    foreach (var t in st.Trees)
                    {
                        var pos = OnGround(st, p, t.Pos);
                        var c = Regions.GetCoordinateVector2Int(pos);
                        if (!rec.Trees.ContainsKey(c)) rec.Trees[c] = TreeApi.InRegion(c); // edge rounding
                        LevelGround.addSpawn(pos, p.MapRot(t.Rot), t.Scale, t.Asset, t.Generated);
                    }
                    parts.Add($"trees (+{st.Trees.Count} −{removed})");
                }

                if (PasteRoads && st.Roads.Count > 0)
                {
                    int n = PasteRoadsAt(st, p, rec);
                    parts.Add(n + " roads");
                }

                if (PasteContent && st.Content != null && st.Content.Count > 0)
                {
                    rec.Content = new ClipboardFeature.PasteResult();
                    var msg = ClipboardFeature.PasteClip(st.Content, p.ToWorld, p.MapRot, p.Yaw, selectResult: false, result: rec.Content);
                    parts.Add(msg.Replace("Pasted ", ""));
                }
            }
            catch (Exception e)
            {
                Log.Exception(e, "Stamp paste");
                Gui.Error(L.F("Paste failed: {0}", e.Message));
                last = rec; // allow taking back whatever got placed
                return "error";
            }
            last = rec;
            string summary = $"Stamp pasted ({string.Join(", ", parts)}) in {(Time.realtimeSinceStartup - t0) * 1000:0} ms";
            if (!quiet) Gui.Success(summary + L.T(" · use \"Move last paste\" to adjust it"));
            return summary;
        }

        private static int PasteRoadsAt(TerrainStamp st, Placement p, PasteRecord rec)
        {
            var roads = RoadSync.Roads;
            if (roads == null) return 0;
            int n = 0;
            foreach (var sr in st.Roads)
            {
                if (sr.Joints.Count < 2) continue;
                var joints = new List<RoadJoint>(sr.Joints.Count);
                foreach (var j in sr.Joints)
                    joints.Add(new RoadJoint(p.ToWorld(j.V), new[] { p.MapDir(j.T0), p.MapDir(j.T1) }, (ERoadMode)j.Mode, j.Offset, j.IgnoreTerrain));
                byte mat = sr.Material;
                if (LevelRoads.materials == null || mat >= LevelRoads.materials.Length) mat = 0;
                var road = new Road(mat, (CachingAssetRef)sr.Asset, (ushort)roads.Count, sr.Loop, joints);
                roads.Add(road);
                road.updatePoints();
                road.buildMesh();
                rec.Roads.Add(road);
                n++;
            }
            return n;
        }

        private static void SnapshotTerrain(PasteRecord rec, Bounds bounds)
        {
            foreach (var c in TerrainApi.TilesIn(bounds))
            {
                var tile = Landscape.getTile(c);
                if (tile == null) continue;
                rec.Tiles[c] = new TileSnap
                {
                    H = (float[,])tile.heightmap.Clone(),
                    S = (float[,,])tile.splatmap.Clone(),
                    Holes = (bool[,])tile.holes.Clone(),
                    Mats = Enumerable.Range(0, TerrainApi.Layers).Select(l => tile.materials[l]).ToArray(),
                };
            }
        }

        private static IEnumerable<FoliageCoord> FoliageTilesIn(Rect rect)
        {
            float ts = FoliageSystem.TILE_SIZE;
            for (int cx = Mathf.FloorToInt(rect.xMin / ts); cx <= Mathf.FloorToInt(rect.xMax / ts); cx++)
                for (int cz = Mathf.FloorToInt(rect.yMin / ts); cz <= Mathf.FloorToInt(rect.yMax / ts); cz++)
                    yield return new FoliageCoord(cx, cz);
        }

        private static Dictionary<FoliageCoord, List<StampFoliage>> SnapshotFoliage(Rect rect)
        {
            var d = new Dictionary<FoliageCoord, List<StampFoliage>>();
            foreach (var c in FoliageTilesIn(rect))
            {
                var list = new List<StampFoliage>();
                var tile = FoliageSystem.getTile(c);
                if (tile?.instances != null)
                    foreach (var kv in tile.instances)
                        for (int a = 0; a < kv.Value.matrices.Count; a++)
                            for (int b = 0; b < kv.Value.matrices[a].Count; b++)
                                list.Add(new StampFoliage { Asset = kv.Key.GUID, Matrix = kv.Value.matrices[a][b], ClearWhenBaked = kv.Value.clearWhenBaked[a][b] });
                d[c] = list;
            }
            return d;
        }

        private static void RestoreFoliage(Dictionary<FoliageCoord, List<StampFoliage>> snap)
        {
            foreach (var kv in snap)
            {
                var tile = kv.Value.Count == 0 ? FoliageSystem.getTile(kv.Key) : FoliageSystem.getOrAddTile(kv.Key);
                if (tile == null) continue;
                tile.clearAndReleaseInstances();
                foreach (var f in kv.Value)
                {
                    var aref = new AssetReference<FoliageInstancedMeshInfoAsset>(f.Asset);
                    tile.getOrAddList(aref).addInstanceAppend(new FoliageInstanceGroup(aref, f.Matrix, f.ClearWhenBaked));
                }
                tile.updateBounds();
                tile.hasUnsavedChanges = true;
            }
        }

        /// <summary>Undo a paste: put back the terrain, foliage and trees under it and delete what it added.</summary>
        private void Revert(PasteRecord rec)
        {
            if (rec.Content != null)
            {
                if (rec.Content.Objects.Count > 0)
                {
                    LevelObjects.step++;
                    foreach (var t in rec.Content.Objects)
                        if (t != null) LevelObjects.registerRemoveObject(t);
                }
                if (rec.Content.Devkit.Count > 0)
                {
                    DevkitTransactionManager.beginTransaction("Move stamp");
                    try
                    {
                        foreach (var go in rec.Content.Devkit)
                            if (go != null) DevkitTransactionUtility.recordDestruction(go);
                    }
                    finally
                    {
                        DevkitTransactionManager.endTransaction();
                    }
                    LevelHierarchy.MarkDirty();
                }
                if (rec.Content.Spawns.Count > 0) Bum.Get<SpawnTool>().RemoveExact(rec.Content.Spawns);
            }
            if (rec.Roads.Count > 0)
            {
                EditorApi.DeselectRoad();
                foreach (var r in rec.Roads) LevelRoads.removeRoad(r);
            }
            if (rec.Trees != null)
                foreach (var kv in rec.Trees) TreeApi.ReplaceRegion(kv.Key, kv.Value);
            if (rec.Foliage != null) RestoreFoliage(rec.Foliage);

            if (rec.Tiles.Count > 0)
            {
                var b = rec.P.Bounds;
                DevkitTransactionManager.beginTransaction("Move stamp");
                Landscape.clearHeightmapTransactions();
                Landscape.clearSplatmapTransactions();
                Landscape.clearHoleTransactions();
                try
                {
                    if (rec.Heights)
                        Landscape.writeHeightmap(b, (tc, hc, wp, cur) => rec.Tiles.TryGetValue(tc, out var sn) ? sn.H[hc.x, hc.y] : cur);
                    if (rec.Splat)
                        Landscape.writeSplatmap(b, (tc, sc, wp, w) =>
                        {
                            if (!rec.Tiles.TryGetValue(tc, out var sn)) return;
                            for (int l = 0; l < w.Length && l < TerrainApi.Layers; l++) w[l] = sn.S[sc.x, sc.y, l];
                        });
                    if (rec.Holes)
                        Landscape.writeHoles(b, (wp, cur) =>
                        {
                            var c = new LandscapeCoord(Mathf.FloorToInt(wp.x / TerrainApi.TileSize), Mathf.FloorToInt(wp.z / TerrainApi.TileSize));
                            if (!rec.Tiles.TryGetValue(c, out var sn)) return cur;
                            int j = Mathf.Clamp(Mathf.FloorToInt((wp.x - c.x * TerrainApi.TileSize + 0.5f) / TerrainApi.SStep), 0, TerrainApi.SRes - 1);
                            int i = Mathf.Clamp(Mathf.FloorToInt((wp.z - c.y * TerrainApi.TileSize + 0.5f) / TerrainApi.SStep), 0, TerrainApi.SRes - 1);
                            return sn.Holes[i, j];
                        });
                }
                finally
                {
                    DevkitTransactionManager.endTransaction();
                }
                foreach (var kv in rec.Tiles)
                {
                    var tile = Landscape.getTile(kv.Key);
                    if (tile == null) continue;
                    bool changed = false;
                    for (int l = 0; l < TerrainApi.Layers; l++)
                        if (tile.materials[l].GUID != kv.Value.Mats[l].GUID)
                        {
                            tile.materials[l] = kv.Value.Mats[l];
                            changed = true;
                        }
                    if (changed) tile.updatePrototypes();
                }
                Landscape.applyLOD();
                LevelHierarchy.MarkDirty();
            }
        }

        /// <summary>Take back the last paste and paste it again shifted/rotated (also picks up changed paste settings).</summary>
        public string MoveLast(float dx, float dz, float dy, int addRot, bool flipMirror)
        {
            var r = last;
            if (r == null) return "nothing to move";
            if (r.Map != EditorApi.MapName)
            {
                last = null;
                return "map changed";
            }
            var t0 = Time.realtimeSinceStartup;
            last = null;
            try
            {
                Revert(r);
            }
            catch (Exception e)
            {
                Log.Exception(e, "Taking back stamp");
                Gui.Error(L.F("Could not take back the last paste: {0}", e.Message));
                return "error";
            }
            var st = r.Stamp;
            int rot = (r.P.Rot + addRot) % 4;
            bool mirror = r.P.Mirror ^ flipMirror;
            float minX = r.P.MinX, minZ = r.P.MinZ;
            if (addRot != 0)
            {
                // Keep the center where it was.
                float cx = r.P.MinX + r.P.FX / 2f, cz = r.P.MinZ + r.P.FZ / 2f;
                float fx = rot % 2 == 1 ? st.SizeZ : st.SizeX, fz = rot % 2 == 1 ? st.SizeX : st.SizeZ;
                minX = Mathf.Round((cx - fx / 2f) / 4f) * 4f;
                minZ = Mathf.Round((cz - fz / 2f) / 4f) * 4f;
            }
            Rotation = rot;
            Mirror = mirror;
            var p = MakePlacement(st, minX + dx, minZ + dz, rot, mirror, r.P.ExtraY + dy);
            string res = PasteAt(st, p, quiet: true);
            Gui.Toast(L.F("Paste moved to X {0:0} Z {1:0}, rot {2}°, height {3}{4:0.##} m ({5:0} ms)", p.MinX, p.MinZ, rot * 90, (p.ExtraY >= 0 ? "+" : ""), p.ExtraY, (Time.realtimeSinceStartup - t0) * 1000));
            return res;
        }

        /// <summary>Take back the last paste completely.</summary>
        public void RemoveLast()
        {
            var r = last;
            last = null;
            MovingPaste = false;
            if (r == null) return;
            try
            {
                Revert(r);
                Gui.Toast(L.T("Paste removed"));
            }
            catch (Exception e)
            {
                Log.Exception(e, "Removing stamp");
                Gui.Error(L.F("Could not remove the paste: {0}", e.Message));
            }
        }

        private void PasteSplatmap(TerrainStamp stamp, Placement p, Bounds bounds)
        {
            int mc = stamp.Materials.Count;
            var layerMaps = new Dictionary<LandscapeCoord, int[]>();
            int[] MapFor(LandscapeCoord c)
            {
                if (layerMaps.TryGetValue(c, out var map)) return map;
                var tile = Landscape.getTile(c);
                map = new int[mc];
                for (int m = 0; m < mc; m++) map[m] = -1;
                if (tile == null) return layerMaps[c] = map;
                for (int m = 0; m < mc; m++)
                    for (int l = 0; l < TerrainApi.Layers; l++)
                        if (tile.materials[l].GUID == stamp.Materials[m]) { map[m] = l; break; }
                if (AddMissingMaterials && map.Any(x => x < 0))
                {
                    // Free layers: no material, or never painted in this tile.
                    var used = new float[TerrainApi.Layers];
                    for (int i = 0; i < TerrainApi.SRes; i += 2)
                        for (int j = 0; j < TerrainApi.SRes; j += 2)
                            for (int l = 0; l < TerrainApi.Layers; l++) used[l] += tile.splatmap[i, j, l];
                    bool changed = false;
                    for (int m = 0; m < mc; m++)
                    {
                        if (map[m] >= 0) continue;
                        int free = -1;
                        for (int l = 0; l < TerrainApi.Layers; l++)
                        {
                            if (map.Contains(l)) continue;
                            if (!tile.materials[l].isValid || used[l] < 0.5f) { free = l; break; }
                        }
                        if (free < 0) continue;
                        tile.materials[free] = new AssetReference<LandscapeMaterialAsset>(stamp.Materials[m]);
                        map[m] = free;
                        changed = true;
                    }
                    if (changed) tile.updatePrototypes();
                }
                return layerMaps[c] = map;
            }

            var target = new float[TerrainApi.Layers];
            Landscape.writeSplatmap(bounds, (tc, sc, wp, weights) =>
            {
                if (!p.ToLocal(wp.x, wp.z, out var u, out var v)) return;
                int ti = stamp.TexelIndex(u, v);
                if (ti < 0) return;
                float w = Weight(p, wp.x, wp.z);
                if (w <= 0f) return;
                var map = MapFor(tc);
                Array.Clear(target, 0, target.Length);
                float sum = 0;
                for (int m = 0; m < mc; m++)
                {
                    int l = map[m];
                    if (l < 0) continue;
                    float b = stamp.Weights[ti * mc + m] / 255f;
                    target[l] += b;
                    sum += b;
                }
                if (sum < 0.01f) return;
                for (int l = 0; l < TerrainApi.Layers; l++) weights[l] = Mathf.Lerp(weights[l], target[l] / sum, w);
            });
        }

        private static int ClearFoliage(Placement p)
        {
            var rect = p.Rect;
            int removed = 0;
            foreach (var c in FoliageTilesIn(rect))
            {
                var tile = FoliageSystem.getTile(c);
                if (tile?.instances == null) continue;
                foreach (var kv in tile.instances.ToList())
                {
                    var list = kv.Value;
                    for (int a = list.matrices.Count - 1; a >= 0; a--)
                        for (int b = list.matrices[a].Count - 1; b >= 0; b--)
                        {
                            var m = list.matrices[a][b];
                            if (!rect.Contains(new Vector2(m.m03, m.m23))) continue;
                            tile.removeInstance(list, a, b);
                            removed++;
                        }
                }
            }
            return removed;
        }

        // ---- Library ----------------------------------------------------------------------------------

        public void SaveStamp(string name)
        {
            if (Stamp == null) return;
            string n = string.IsNullOrWhiteSpace(name) ? Stamp.Name : name.Trim();
            foreach (var c in Path.GetInvalidFileNameChars()) n = n.Replace(c, '_');
            Stamp.Name = n;
            Directory.CreateDirectory(StampDir);
            var path = Path.Combine(StampDir, n + ".bumstamp");
            File.WriteAllBytes(path, Stamp.ToBytes());
            Gui.Success(L.F("Saved stamp \"{0}\" ({1} KB)", n, new FileInfo(path).Length / 1024));
        }

        public bool LoadStamp(string path)
        {
            try
            {
                Stamp = TerrainStamp.FromBytes(File.ReadAllBytes(path));
                Gui.Success(L.F("Loaded stamp {0}: {1}", Stamp.Name, Stamp.Summary));
                return true;
            }
            catch (Exception e)
            {
                Gui.Error(L.F("Could not load stamp: {0}", e.Message));
                return false;
            }
        }

        // ---- UI ---------------------------------------------------------------------------------------

        public override void DrawWindow()
        {
            Gui.Section("1 · Region");
            GUILayout.BeginHorizontal();
            if (Gui.ToggleButton(picking, L.T(picking ? "Drag on the terrain..." : "Pick region (drag)")))
            {
                picking = !picking;
                Placing = false;
                MovingPaste = false;
            }
            if (GUILayout.Button(L.T("Whole tile under cursor")) && TerrainHit(out var h))
            {
                float tx = Mathf.Floor(h.x / 1024f) * 1024f, tz = Mathf.Floor(h.z / 1024f) * 1024f;
                SetRegion(tx, tz, tx + 1024f, tz + 1024f);
            }
            GUILayout.EndHorizontal();
            GUILayout.BeginHorizontal();
            float x0 = Gui.FloatField("Min X/Z", "st_x0", MinX, 60);
            float z0 = Gui.FloatField(null, "st_z0", MinZ);
            GUILayout.EndHorizontal();
            GUILayout.BeginHorizontal();
            float x1 = Gui.FloatField("Max X/Z", "st_x1", MaxX, 60);
            float z1 = Gui.FloatField(null, "st_z1", MaxZ);
            GUILayout.EndHorizontal();
            if (x0 != MinX || z0 != MinZ || x1 != MaxX || z1 != MaxZ) SetRegion(x0, z0, x1, z1);
            if (HasRegion) GUILayout.Label(L.F("Region {0:0} × {1:0} m", MaxX - MinX, MaxZ - MinZ), Gui.Small);

            Gui.Section("2 · Copy");
            GUILayout.BeginHorizontal();
            CopyHeights = GUILayout.Toggle(CopyHeights, L.T("Heights"));
            CopySplat = GUILayout.Toggle(CopySplat, L.T("Materials"));
            CopyHoles = GUILayout.Toggle(CopyHoles, L.T("Holes"));
            CopyFoliage = GUILayout.Toggle(CopyFoliage, L.T("Foliage"));
            GUILayout.EndHorizontal();
            GUILayout.BeginHorizontal();
            CopyTrees = GUILayout.Toggle(CopyTrees, L.T("Trees/rocks"));
            CopyRoads = GUILayout.Toggle(CopyRoads, L.T("Roads"));
            CopyObjects = GUILayout.Toggle(CopyObjects, L.T("Objects"));
            GUILayout.EndHorizontal();
            GUILayout.BeginHorizontal();
            CopyDevkit = GUILayout.Toggle(CopyDevkit, L.T("Volumes/nodes"));
            CopySpawns = GUILayout.Toggle(CopySpawns, L.T("Spawns"));
            GUILayout.EndHorizontal();
            if (GUILayout.Button(L.T("Copy region"))) CopyRegion();

            Gui.Section("3 · Stamp");
            GUILayout.Label(Stamp == null ? L.T("No stamp copied yet") : L.F("<b>{0}</b> from \"{1}\"\n{2}", Stamp.Name, Stamp.SourceMap, Stamp.Summary), Gui.Wrap);
            if (Stamp != null)
            {
                GUILayout.BeginHorizontal();
                GUILayout.Label(L.T("Rotate"), GUILayout.Width(50));
                for (int r = 0; r < 4; r++)
                    if (Gui.ToggleButton(Rotation == r, (r * 90) + "°")) Rotation = r;
                Mirror = GUILayout.Toggle(Mirror, L.T("Mirror"));
                GUILayout.EndHorizontal();
                GUILayout.BeginHorizontal();
                GUILayout.Label(L.T("Height"), GUILayout.Width(50));
                if (Gui.ToggleButton(Heights == HeightMode.MatchEdges, L.T("Match edges"))) Heights = HeightMode.MatchEdges;
                if (Gui.ToggleButton(Heights == HeightMode.Absolute, L.T("Absolute"))) Heights = HeightMode.Absolute;
                if (Gui.ToggleButton(Heights == HeightMode.Offset, L.T("Offset only"))) Heights = HeightMode.Offset;
                GUILayout.EndHorizontal();
                OffsetY = Gui.FloatField("Extra Y offset", "st_off", OffsetY);
                GUILayout.BeginHorizontal();
                GUILayout.Label(L.T("Blend"), GUILayout.Width(50));
                if (Gui.ToggleButton(Blend == BlendMode.Replace, L.T("Replace"))) Blend = BlendMode.Replace;
                if (Gui.ToggleButton(Blend == BlendMode.Raise, L.T("Only raise"))) Blend = BlendMode.Raise;
                if (Gui.ToggleButton(Blend == BlendMode.Lower, L.T("Only lower"))) Blend = BlendMode.Lower;
                GUILayout.EndHorizontal();
                Falloff = Gui.Slider("Edge falloff (m)", Falloff, 0f, 128f, "0");
                Strength = Gui.Slider("Strength", Strength, 0f, 1f);
                GUILayout.BeginHorizontal();
                PasteHeights = GUILayout.Toggle(PasteHeights, L.T("Heights"));
                PasteSplat = GUILayout.Toggle(PasteSplat, L.T("Materials"));
                PasteHoles = GUILayout.Toggle(PasteHoles, L.T("Holes"));
                PasteFoliage = GUILayout.Toggle(PasteFoliage, L.T("Foliage"));
                GUILayout.EndHorizontal();
                GUILayout.BeginHorizontal();
                PasteTrees = GUILayout.Toggle(PasteTrees, L.T("Trees/rocks"));
                PasteRoads = GUILayout.Toggle(PasteRoads, L.T("Roads"));
                PasteContent = GUILayout.Toggle(PasteContent, L.T("Objects etc."));
                GUILayout.EndHorizontal();
                ReplaceFoliage = GUILayout.Toggle(ReplaceFoliage, L.T("Remove existing foliage under the stamp"));
                ReplaceTrees = GUILayout.Toggle(ReplaceTrees, L.T("Remove existing trees/rocks under the stamp"));
                AddMissingMaterials = GUILayout.Toggle(AddMissingMaterials, L.T("Add missing materials to tile layers"));
                GUILayout.BeginHorizontal();
                if (Gui.ToggleButton(Placing, L.T(Placing ? "Placing... (LMB / R / RMB)" : "Place at cursor")))
                {
                    Placing = !Placing;
                    picking = false;
                    MovingPaste = false;
                }
                if (GUILayout.Button(L.T("Paste at original spot"))) Paste(Vector3.zero, atOrigin: true);
                GUILayout.EndHorizontal();
                Gui.Hint(L.T("Terrain changes go into the devkit undo history (Ctrl+Z with a terrain tool open). Objects pasted with the stamp undo with Ctrl+Z in the object tool."));

                GUILayout.BeginHorizontal();
                saveName = Gui.TextField("st_name", saveName);
                if (GUILayout.Button(L.T("Save stamp"), GUILayout.Width(90))) SaveStamp(saveName);
                GUILayout.EndHorizontal();
                if (Stamp.HasHeights && GUILayout.Button(L.T("Export heights as RAW16")))
                {
                    Directory.CreateDirectory(StampDir);
                    var path = Path.Combine(StampDir, (string.IsNullOrWhiteSpace(saveName) ? Stamp.Name : saveName) + ".r16");
                    Stamp.ExportRaw16(path, out var mn, out var mx);
                    Gui.Success(L.F("Exported {0}×{1} RAW16 ({2:0.#}..{3:0.#} m) to {4}", Stamp.W, Stamp.H, mn, mx, path));
                }
            }

            if (last != null) DrawMoveSection();

            Gui.Section("Saved stamps");
            if (Directory.Exists(StampDir))
                foreach (var f in Directory.GetFiles(StampDir, "*.bumstamp").OrderBy(x => x))
                {
                    GUILayout.BeginHorizontal();
                    GUILayout.Label(Path.GetFileNameWithoutExtension(f) + $" <size=10>({new FileInfo(f).Length / 1024} KB)</size>", Gui.RichLabel);
                    GUILayout.FlexibleSpace();
                    if (GUILayout.Button(L.T("Load"), GUILayout.Width(44))) LoadStamp(f);
                    if (GUILayout.Button(L.T("Del"), GUILayout.Width(36)))
                    {
                        try { File.Delete(f); }
                        catch (Exception e) { Gui.Error(L.F("Could not delete the file: {0}", e.Message)); }
                    }
                    GUILayout.EndHorizontal();
                }
            Gui.Hint(L.F("Stamps are saved in {0}. Copy terrain in one map and load it in another.", StampDir));

            Gui.Section("Import heightmap (PNG or RAW16)");
            rawPath = Gui.LabeledText("File", "st_raw", rawPath, 50);
            GUILayout.BeginHorizontal();
            rawW = Gui.IntField("W/H px", "st_rw", rawW, 60);
            rawH = Gui.IntField(null, "st_rh", rawH);
            GUILayout.EndHorizontal();
            GUILayout.BeginHorizontal();
            rawMinY = Gui.FloatField("Min/Max Y", "st_rmin", rawMinY, 70);
            rawMaxY = Gui.FloatField(null, "st_rmax", rawMaxY);
            GUILayout.EndHorizontal();
            GUILayout.BeginHorizontal();
            rawSizeX = Gui.FloatField("Size X/Z m", "st_rsx", rawSizeX, 70);
            rawSizeZ = Gui.FloatField(null, "st_rsz", rawSizeZ);
            GUILayout.EndHorizontal();
            if (GUILayout.Button(L.T("Load as stamp")))
            {
                try
                {
                    Stamp = TerrainStamp.FromRaw16(rawPath.Trim('"', ' '), rawW, rawH, rawMinY, rawMaxY, rawSizeX, rawSizeZ);
                    Heights = HeightMode.Absolute;
                    Gui.Success(L.F("Loaded as a stamp: {0}. Press Place at cursor", Stamp.Summary));
                }
                catch (Exception e)
                {
                    Gui.Error(L.F("Import failed: {0}", e.Message));
                }
            }
            Gui.Hint(L.T("For RAW files, W/H 0 means square. PNG files know their own size; 16-bit PNG gives the smoothest ground."));
        }

        private void DrawMoveSection()
        {
            var p = last.P;
            Gui.Section("4 · Move last paste");
            GUILayout.Label(L.F("At X {0:0} Z {1:0} · {2:0}×{3:0} m · rot {4}°{5} · height {6}{7:0.##} m", p.MinX, p.MinZ, p.FX, p.FZ, p.Rot * 90, (p.Mirror ? L.T(" mirrored") : ""), (p.ExtraY >= 0 ? "+" : ""), p.ExtraY), Gui.Small);
            GUILayout.BeginHorizontal();
            MoveStep = Mathf.Max(4f, Mathf.Round(Gui.FloatField("Step m", "st_mstep", MoveStep, 50) / 4f) * 4f);
            if (GUILayout.Button("◄ X")) MoveLast(-MoveStep, 0, 0, 0, false);
            if (GUILayout.Button("X ►")) MoveLast(MoveStep, 0, 0, 0, false);
            if (GUILayout.Button("▼ Z")) MoveLast(0, -MoveStep, 0, 0, false);
            if (GUILayout.Button("Z ▲")) MoveLast(0, MoveStep, 0, 0, false);
            GUILayout.EndHorizontal();
            GUILayout.BeginHorizontal();
            MoveStepY = Mathf.Max(0.05f, Gui.FloatField("Y step", "st_mstepy", MoveStepY, 50));
            if (GUILayout.Button(L.T("Down"))) MoveLast(0, 0, -MoveStepY, 0, false);
            if (GUILayout.Button("Up")) MoveLast(0, 0, MoveStepY, 0, false);
            if (GUILayout.Button(L.T("Rotate 90°"))) MoveLast(0, 0, 0, 1, false);
            if (GUILayout.Button(L.T("Mirror"))) MoveLast(0, 0, 0, 0, true);
            GUILayout.EndHorizontal();
            GUILayout.BeginHorizontal();
            if (Gui.ToggleButton(MovingPaste, L.T(MovingPaste ? "Moving... (drag / arrows / PgUp/PgDn)" : "Drag to move")))
            {
                MovingPaste = !MovingPaste;
                Placing = false;
                picking = false;
            }
            if (GUILayout.Button(L.T("Re-apply"))) MoveLast(0, 0, 0, 0, false);
            if (GUILayout.Button(L.T("Remove"))) RemoveLast();
            if (GUILayout.Button(L.T("Done"))) { last = null; MovingPaste = false; }
            GUILayout.EndHorizontal();
            Gui.Hint(L.T("Moving takes the paste back (terrain, foliage, trees, roads, objects) and pastes it again at the new spot with the current settings. Edits you made inside the pasted area after pasting are lost when you move it. Press Done first to keep them."));
        }

        // ---- Drawing ----------------------------------------------------------------------------------

        private static void DrawRect(RuntimeGizmos g, float x0, float z0, float x1, float z1, Color c)
        {
            void Edge(float ax, float az, float bx, float bz)
            {
                float len = Mathf.Max(Mathf.Abs(bx - ax), Mathf.Abs(bz - az));
                int steps = Mathf.Clamp(Mathf.CeilToInt(len / 8f), 1, 256);
                Vector3 prev = Ground(ax, az);
                for (int i = 1; i <= steps; i++)
                {
                    float t = i / (float)steps;
                    var cur = Ground(Mathf.Lerp(ax, bx, t), Mathf.Lerp(az, bz, t));
                    g.Line(prev, cur, c);
                    prev = cur;
                }
            }
            Edge(x0, z0, x1, z0);
            Edge(x1, z0, x1, z1);
            Edge(x1, z1, x0, z1);
            Edge(x0, z1, x0, z0);
        }

        private static Vector3 Ground(float x, float z)
        {
            float y = TerrainApi.SampleHeight01(x, z, out var h) ? TerrainApi.ToWorldY(h) : 0f;
            return new Vector3(x, y + 0.6f, z);
        }

        public override void OnDrawGizmos()
        {
            var g = RuntimeGizmos.Get();
            if (HasRegion && (WindowOpen || picking)) DrawRect(g, MinX, MinZ, MaxX, MaxZ, new Color(1f, 0.8f, 0.2f));
            if (last != null && (WindowOpen || MovingPaste))
            {
                var p = last.P;
                DrawRect(g, p.MinX, p.MinZ, p.MinX + p.FX, p.MinZ + p.FZ, new Color(0.4f, 1f, 0.4f));
                if (MovingPaste && moveDragging)
                {
                    var d = DragDelta();
                    DrawRect(g, p.MinX + d.x, p.MinZ + d.y, p.MinX + d.x + p.FX, p.MinZ + d.y + p.FZ, new Color(0.3f, 0.9f, 1f));
                }
            }
            if (Placing && hasPreview && Stamp != null)
            {
                var p = MakePlacement(previewCenter, false);
                DrawRect(g, p.MinX, p.MinZ, p.MinX + p.FX, p.MinZ + p.FZ, new Color(0.3f, 0.9f, 1f));
                if (Falloff > 0.5f && Falloff * 2 < Mathf.Min(p.FX, p.FZ))
                    DrawRect(g, p.MinX + Falloff, p.MinZ + Falloff, p.MinX + p.FX - Falloff, p.MinZ + p.FZ - Falloff, new Color(0.3f, 0.9f, 1f, 0.4f));
                // Orientation arrow: stamp's local +Z
                var c = new Vector3(p.MinX + p.FX / 2f, 0, p.MinZ + p.FZ / 2f);
                c = Ground(c.x, c.z);
                g.Arrow(c, Quaternion.Euler(0, p.Yaw, 0) * Vector3.forward, Mathf.Min(p.FX, p.FZ) * 0.3f, Color.white);
            }
        }

        public override void OnOverlayGUI()
        {
            string label = null;
            if (picking) label = "TERRAIN STAMP · drag on the terrain to select the region · RMB cancel";
            else if (MovingPaste) label = "MOVE PASTE · drag on the terrain to move it · arrows move · PgUp/PgDn height · R rotate · RMB stop";
            else if (Placing && Stamp != null) label = $"PLACING STAMP {Stamp.SizeX:0}×{Stamp.SizeZ:0}m · rot {Rotation * 90}° · LMB paste (Shift = keep placing) · R rotate · RMB cancel";
            if (label == null) return;
            var size = Gui.Pill.CalcSize(new GUIContent(label));
            GUI.Label(new Rect(Screen.width / Gui.Scale / 2 - size.x / 2, NativeUi.On ? 130 : 56, size.x + 8, 18), label, Gui.Pill);
        }
    }
}
