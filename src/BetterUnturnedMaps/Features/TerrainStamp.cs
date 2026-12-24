using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using BetterUnturnedMaps.Collab.Net;
using BetterUnturnedMaps.Collab.Sync;
using BetterUnturnedMaps.Core;
using Newtonsoft.Json;
using SDG.Framework.Foliage;
using SDG.Framework.Landscapes;
using SDG.Unturned;
using UnityEngine;

namespace BetterUnturnedMaps.Features
{
    public struct StampFoliage
    {
        public Guid Asset;
        public Matrix4x4 Matrix;
        public bool ClearWhenBaked;
    }

    public struct StampJoint
    {
        public Vector3 V, T0, T1;
        public byte Mode;
        public float Offset;
        public bool IgnoreTerrain;
    }

    /// <summary>A road (or the part of one that was inside the copied region).</summary>
    public sealed class StampRoad
    {
        public byte Material;
        public Guid Asset;
        public bool Loop;
        public List<StampJoint> Joints = new List<StampJoint>();
    }

    /// <summary>
    /// A copied rectangle of terrain: heights (world Y on the 4m heightmap grid), splat weights per material GUID
    /// (4m texels), holes, foliage instances and the objects/volumes/spawns that stood on it.
    /// Coordinates are stored relative to the region's min corner so the stamp can be placed anywhere.
    /// </summary>
    public sealed class TerrainStamp
    {
        public const int FileVersion = 2;

        public string Name = "";
        public string SourceMap = "";
        public DateTime Created = DateTime.Now;
        public float OriginX, OriginZ;     // world min corner (multiple of 4)
        public int W, H;                   // height samples along X and Z
        public float[] Heights;            // world Y, [z * W + x], NaN where no tile
        public int SW => Math.Max(0, W - 1);
        public int SH => Math.Max(0, H - 1);
        public List<Guid> Materials = new List<Guid>();
        public byte[] Weights;             // [(z * SW + x) * Materials.Count + m]
        public byte[] Holes;               // [z * SW + x]
        public List<StampFoliage> Foliage = new List<StampFoliage>();
        public ClipData Content = new ClipData();
        public List<TreeData> Trees = new List<TreeData>();
        public List<StampRoad> Roads = new List<StampRoad>();

        public float SizeX => (W - 1) * TerrainApi.HStep;
        public float SizeZ => (H - 1) * TerrainApi.HStep;
        public bool HasHeights => Heights != null;
        public bool HasSplat => Weights != null && Materials.Count > 0;
        public bool HasHoles => Holes != null;

        public string Summary =>
            $"{SizeX:0}×{SizeZ:0} m · " + (HasHeights ? "heights " : "") + (HasSplat ? $"{Materials.Count} materials " : "") +
            (HasHoles ? "holes " : "") + (Foliage.Count > 0 ? $"{Foliage.Count} foliage " : "") + (Trees.Count > 0 ? $"{Trees.Count} trees/rocks " : "") +
            (Roads.Count > 0 ? $"{Roads.Count} roads " : "") + (Content.Count > 0 ? "· " + Content.Summary : "");

        // ---- Capture -----------------------------------------------------------------------------

        public static TerrainStamp Capture(float minX, float minZ, float maxX, float maxZ, bool heights, bool splat, bool holes, bool foliage, bool objects, bool devkit, bool spawns, bool trees = true, bool roads = true)
        {
            float step = TerrainApi.HStep;
            minX = Mathf.Floor(minX / step) * step;
            minZ = Mathf.Floor(minZ / step) * step;
            maxX = Mathf.Ceil(maxX / step) * step;
            maxZ = Mathf.Ceil(maxZ / step) * step;
            var s = new TerrainStamp
            {
                SourceMap = EditorApi.MapName,
                OriginX = minX,
                OriginZ = minZ,
                W = Mathf.RoundToInt((maxX - minX) / step) + 1,
                H = Mathf.RoundToInt((maxZ - minZ) / step) + 1,
            };
            if (s.W < 2 || s.H < 2) throw new InvalidOperationException("Region is too small (needs at least 4×4 m)");
            if ((long)s.W * s.H > 4_000_000) throw new InvalidOperationException("Region is too large (max ~8×8 km)");

            if (heights)
            {
                s.Heights = new float[s.W * s.H];
                for (int z = 0; z < s.H; z++)
                    for (int x = 0; x < s.W; x++)
                        s.Heights[z * s.W + x] = SampleHeightWorld(minX + x * step, minZ + z * step);
            }

            if (splat || holes)
            {
                int sw = s.SW, sh = s.SH;
                var matIndex = new Dictionary<Guid, int>();
                var temp = splat ? new float[sw * sh][] : null;
                if (holes) s.Holes = new byte[sw * sh];
                for (int z = 0; z < sh; z++)
                    for (int x = 0; x < sw; x++)
                    {
                        float wx = minX + x * step + step / 2f, wz = minZ + z * step + step / 2f;
                        if (!TexelAt(wx, wz, out var tile, out int i, out int j)) continue;
                        if (holes) s.Holes[z * sw + x] = (byte)(tile.holes[i, j] ? 1 : 0);
                        if (!splat) continue;
                        var weights = new float[TerrainApi.Layers];
                        for (int l = 0; l < TerrainApi.Layers; l++)
                        {
                            float wgt = tile.splatmap[i, j, l];
                            if (wgt <= 0f) continue;
                            var g = tile.materials[l].GUID;
                            if (g == Guid.Empty) continue;
                            if (!matIndex.TryGetValue(g, out int m))
                            {
                                m = matIndex.Count;
                                matIndex[g] = m;
                                s.Materials.Add(g);
                            }
                            if (m < weights.Length) weights[m] += wgt; // grown below if needed
                            else
                            {
                                Array.Resize(ref weights, m + 1);
                                weights[m] += wgt;
                            }
                        }
                        temp[z * sw + x] = weights;
                    }
                if (splat)
                {
                    int mc = s.Materials.Count;
                    s.Weights = new byte[sw * sh * Math.Max(1, mc)];
                    for (int t = 0; t < temp.Length; t++)
                    {
                        var w = temp[t];
                        if (w == null) continue;
                        for (int m = 0; m < mc && m < w.Length; m++)
                            s.Weights[t * mc + m] = (byte)Mathf.RoundToInt(Mathf.Clamp01(w[m]) * 255f);
                    }
                }
            }

            var rect = new Rect(minX, minZ, maxX - minX, maxZ - minZ);
            if (foliage) CaptureFoliage(s, rect);
            if (trees) CaptureTrees(s, rect);
            if (roads) CaptureRoads(s, rect);

            s.Content = CaptureContent(rect, objects, devkit, spawns);
            s.Content.Pivot = ClipData.A(new Vector3(minX, 0, minZ));
            return s;
        }

        private static float SampleHeightWorld(float x, float z)
        {
            int tx = Mathf.FloorToInt(x / TerrainApi.TileSize), tz = Mathf.FloorToInt(z / TerrainApi.TileSize);
            // Samples on a tile edge exist in both tiles; prefer the one that exists.
            for (int dx = 0; dx >= -1; dx--)
                for (int dz = 0; dz >= -1; dz--)
                {
                    var c = new LandscapeCoord(tx + dx, tz + dz);
                    var tile = Landscape.getTile(c);
                    if (tile == null) continue;
                    int j = Mathf.RoundToInt((x - c.x * TerrainApi.TileSize) / TerrainApi.HStep);
                    int i = Mathf.RoundToInt((z - c.y * TerrainApi.TileSize) / TerrainApi.HStep);
                    if (i < 0 || j < 0 || i >= TerrainApi.HRes || j >= TerrainApi.HRes) continue;
                    return TerrainApi.ToWorldY(tile.heightmap[i, j]);
                }
            return float.NaN;
        }

        private static bool TexelAt(float wx, float wz, out LandscapeTile tile, out int i, out int j)
        {
            var c = new LandscapeCoord(Mathf.FloorToInt(wx / TerrainApi.TileSize), Mathf.FloorToInt(wz / TerrainApi.TileSize));
            tile = Landscape.getTile(c);
            i = j = 0;
            if (tile == null) return false;
            j = Mathf.Clamp(Mathf.FloorToInt((wx - c.x * TerrainApi.TileSize) / TerrainApi.SStep), 0, TerrainApi.SRes - 1);
            i = Mathf.Clamp(Mathf.FloorToInt((wz - c.y * TerrainApi.TileSize) / TerrainApi.SStep), 0, TerrainApi.SRes - 1);
            return true;
        }

        private static void CaptureFoliage(TerrainStamp s, Rect rect)
        {
            float ts = FoliageSystem.TILE_SIZE;
            for (int cx = Mathf.FloorToInt(rect.xMin / ts); cx <= Mathf.FloorToInt(rect.xMax / ts); cx++)
                for (int cz = Mathf.FloorToInt(rect.yMin / ts); cz <= Mathf.FloorToInt(rect.yMax / ts); cz++)
                {
                    var tile = FoliageSystem.getTile(new FoliageCoord(cx, cz));
                    if (tile?.instances == null) continue;
                    foreach (var kv in tile.instances)
                    {
                        var list = kv.Value;
                        for (int a = 0; a < list.matrices.Count; a++)
                            for (int b = 0; b < list.matrices[a].Count; b++)
                            {
                                var m = list.matrices[a][b];
                                if (!rect.Contains(new Vector2(m.m03, m.m23))) continue;
                                s.Foliage.Add(new StampFoliage { Asset = kv.Key.GUID, Matrix = m, ClearWhenBaked = list.clearWhenBaked[a][b] });
                            }
                    }
                }
        }

        private static void CaptureTrees(TerrainStamp s, Rect rect)
        {
            foreach (var c in TreeApi.RegionsIn(rect))
                foreach (var t in TreeApi.InRegion(c))
                    if (rect.Contains(new Vector2(t.Pos.x, t.Pos.z))) s.Trees.Add(t);
        }

        /// <summary>
        /// Roads crossing the region: every joint inside it, plus the joints at both ends of any segment that touches it,
        /// so a road keeps going to its next point outside. Each unbroken run becomes its own road.
        /// </summary>
        private static void CaptureRoads(TerrainStamp s, Rect rect)
        {
            var roads = RoadSync.Roads;
            if (roads == null) return;
            foreach (var road in roads)
            {
                var js = road?.joints;
                if (js == null || js.Count < 2) continue;
                int n = js.Count;
                var inc = new bool[n];
                for (int i = 0; i < n; i++) inc[i] = rect.Contains(new Vector2(js[i].vertex.x, js[i].vertex.z));
                int segs = road.isLoop ? n : n - 1;
                for (int i = 0; i < segs; i++)
                {
                    int b = (i + 1) % n;
                    if (SegmentHitsRect(js[i].vertex, js[b].vertex, rect)) inc[i] = inc[b] = true;
                }
                bool all = inc.All(x => x);
                if (all)
                {
                    s.Roads.Add(MakeRoad(road, Enumerable.Range(0, n), road.isLoop));
                    continue;
                }
                // Start right after an excluded joint so a loop's run across index 0 stays in one piece.
                int first = 0;
                if (road.isLoop)
                    for (int i = 0; i < n; i++)
                        if (!inc[i]) { first = (i + 1) % n; break; }
                var run = new List<int>();
                for (int k = 0; k < n; k++)
                {
                    int i = road.isLoop ? (first + k) % n : k;
                    if (inc[i])
                    {
                        run.Add(i);
                        continue;
                    }
                    if (run.Count >= 2) s.Roads.Add(MakeRoad(road, run, false));
                    run = new List<int>();
                }
                if (run.Count >= 2) s.Roads.Add(MakeRoad(road, run, false));
            }
        }

        private static StampRoad MakeRoad(Road road, IEnumerable<int> idx, bool loop)
        {
            var r = new StampRoad { Material = road.material, Asset = road.RoadAssetRef.Guid, Loop = loop };
            foreach (int i in idx)
            {
                var j = road.joints[i];
                r.Joints.Add(new StampJoint { V = j.vertex, T0 = j.getTangent(0), T1 = j.getTangent(1), Mode = (byte)j.mode, Offset = j.offset, IgnoreTerrain = j.ignoreTerrain });
            }
            return r;
        }

        private static bool SegmentHitsRect(Vector3 a3, Vector3 b3, Rect r)
        {
            var a = new Vector2(a3.x, a3.z);
            var b = new Vector2(b3.x, b3.z);
            if (r.Contains(a) || r.Contains(b)) return true;
            var c0 = new Vector2(r.xMin, r.yMin);
            var c1 = new Vector2(r.xMax, r.yMin);
            var c2 = new Vector2(r.xMax, r.yMax);
            var c3 = new Vector2(r.xMin, r.yMax);
            return Cross(a, b, c0, c1) || Cross(a, b, c1, c2) || Cross(a, b, c2, c3) || Cross(a, b, c3, c0);
        }

        private static bool Cross(Vector2 p1, Vector2 p2, Vector2 q1, Vector2 q2)
        {
            float d1 = Side(q1, q2, p1), d2 = Side(q1, q2, p2), d3 = Side(p1, p2, q1), d4 = Side(p1, p2, q2);
            return ((d1 > 0 && d2 < 0) || (d1 < 0 && d2 > 0)) && ((d3 > 0 && d4 < 0) || (d3 < 0 && d4 > 0));
        }

        private static float Side(Vector2 a, Vector2 b, Vector2 p) => (b.x - a.x) * (p.y - a.y) - (b.y - a.y) * (p.x - a.x);

        private static ClipData CaptureContent(Rect rect, bool objects, bool devkit, bool spawns)
        {
            var clip = new ClipData { SourceMap = EditorApi.MapName };
            bool In(Vector3 p) => rect.Contains(new Vector2(p.x, p.z));
            if (objects)
            {
                foreach (var lo in EditorApi.AllObjects())
                {
                    var t = lo.transform;
                    if (t == null || !In(t.position)) continue;
                    clip.Objects.Add(new ClipObject
                    {
                        Guid = lo.GUID.ToString("N"), Id = lo.id, Name = EditorApi.ObjectName(lo),
                        P = ClipData.A(t.position), R = ClipData.A(t.rotation), S = ClipData.A(t.localScale),
                        MatGuid = EditorApi.CustomMaterialRef(lo).GUID.ToString("N"), MatIndex = EditorApi.MaterialIndexRef(lo), Culling = EditorApi.OwnedCullingAllowedRef(lo),
                    });
                }
                foreach (var b in EditorApi.AllBuildables())
                {
                    if (b.transform == null || !In(b.transform.position)) continue;
                    clip.Objects.Add(new ClipObject { Buildable = true, Id = b.id, Name = b.asset?.itemName, P = ClipData.A(b.transform.position), R = ClipData.A(b.transform.rotation), S = ClipData.A(Vector3.one) });
                }
            }
            if (devkit)
            {
                foreach (var item in EditorApi.DevkitItems())
                {
                    if (DevkitSerializer.IsExcluded(item)) continue;
                    var go = DevkitSerializer.GetGameObject(item);
                    if (go == null || !In(go.transform.position)) continue;
                    clip.Devkit.Add(new ClipDevkit { Type = DevkitSerializer.TypeName(item), Text = DevkitSerializer.Serialize(item), P = ClipData.A(go.transform.position), R = ClipData.A(go.transform.rotation) });
                }
            }
            if (spawns)
            {
                foreach (var k in SpawnApi.AllKinds)
                    foreach (var s in SpawnApi.Enumerate(k))
                    {
                        if (!In(s.Point)) continue;
                        clip.Spawns.Add(new ClipSpawn { Kind = k, Type = s.Type, Table = SpawnApi.HasTables(k) ? SpawnApi.TableName(k, s.Type) : null, P = ClipData.A(s.Point), Angle = s.Angle, Alt = s.Alt });
                    }
            }
            return clip;
        }

        // ---- Sampling -----------------------------------------------------------------------------

        /// <summary>Bilinear height (world Y) at stamp-local meters (u along X, v along Z). NaN outside or missing.</summary>
        public float HeightAt(float u, float v)
        {
            if (Heights == null) return float.NaN;
            float fx = u / TerrainApi.HStep, fz = v / TerrainApi.HStep;
            if (fx < -0.001f || fz < -0.001f || fx > W - 1 + 0.001f || fz > H - 1 + 0.001f) return float.NaN;
            int x0 = Mathf.Clamp(Mathf.FloorToInt(fx), 0, W - 1), z0 = Mathf.Clamp(Mathf.FloorToInt(fz), 0, H - 1);
            int x1 = Mathf.Min(x0 + 1, W - 1), z1 = Mathf.Min(z0 + 1, H - 1);
            float tx = Mathf.Clamp01(fx - x0), tz = Mathf.Clamp01(fz - z0);
            float a = Heights[z0 * W + x0], b = Heights[z0 * W + x1], c = Heights[z1 * W + x0], d = Heights[z1 * W + x1];
            if (float.IsNaN(a) || float.IsNaN(b) || float.IsNaN(c) || float.IsNaN(d))
            {
                // Nearest valid sample fallback
                float n = Heights[Mathf.Clamp(Mathf.RoundToInt(fz), 0, H - 1) * W + Mathf.Clamp(Mathf.RoundToInt(fx), 0, W - 1)];
                return n;
            }
            return Mathf.Lerp(Mathf.Lerp(a, b, tx), Mathf.Lerp(c, d, tx), tz);
        }

        public int TexelIndex(float u, float v)
        {
            int x = Mathf.FloorToInt(u / TerrainApi.SStep), z = Mathf.FloorToInt(v / TerrainApi.SStep);
            if (x < 0 || z < 0 || x >= SW || z >= SH) return -1;
            return z * SW + x;
        }

        public float BorderAverage()
        {
            if (Heights == null) return 0;
            double sum = 0;
            int n = 0;
            for (int x = 0; x < W; x++)
            {
                Acc(Heights[x], ref sum, ref n);
                Acc(Heights[(H - 1) * W + x], ref sum, ref n);
            }
            for (int z = 1; z < H - 1; z++)
            {
                Acc(Heights[z * W], ref sum, ref n);
                Acc(Heights[z * W + W - 1], ref sum, ref n);
            }
            return n > 0 ? (float)(sum / n) : 0f;
        }

        private static void Acc(float v, ref double sum, ref int n)
        {
            if (float.IsNaN(v)) return;
            sum += v;
            n++;
        }

        // ---- IO -----------------------------------------------------------------------------------

        public byte[] ToBytes()
        {
            using (var ms = new MemoryStream())
            {
                using (var w = new BinaryWriter(ms))
                {
                    w.Write(FileVersion);
                    w.Write(Name ?? "");
                    w.Write(SourceMap ?? "");
                    w.Write(Created.Ticks);
                    w.Write(OriginX); w.Write(OriginZ); w.Write(W); w.Write(H);
                    w.Write(Heights != null);
                    if (Heights != null) foreach (var h in Heights) w.Write(h);
                    w.Write(Materials.Count);
                    foreach (var g in Materials) w.Write(g.ToByteArray());
                    w.Write(Weights != null);
                    if (Weights != null) { w.Write(Weights.Length); w.Write(Weights); }
                    w.Write(Holes != null);
                    if (Holes != null) { w.Write(Holes.Length); w.Write(Holes); }
                    w.Write(Foliage.Count);
                    foreach (var f in Foliage)
                    {
                        w.Write(f.Asset.ToByteArray());
                        for (int k = 0; k < 16; k++) w.Write(f.Matrix[k]);
                        w.Write(f.ClearWhenBaked);
                    }
                    w.Write(JsonConvert.SerializeObject(Content));
                    // v2
                    w.Write(Trees.Count);
                    foreach (var t in Trees) t.Write(w);
                    w.Write(Roads.Count);
                    foreach (var rd in Roads)
                    {
                        w.Write(rd.Material);
                        w.Write(rd.Asset.ToByteArray());
                        w.Write(rd.Loop);
                        w.Write(rd.Joints.Count);
                        foreach (var j in rd.Joints)
                        {
                            W3(w, j.V); W3(w, j.T0); W3(w, j.T1);
                            w.Write(j.Mode); w.Write(j.Offset); w.Write(j.IgnoreTerrain);
                        }
                    }
                }
                return Compression.Deflate(ms.ToArray());
            }
        }

        public static TerrainStamp FromBytes(byte[] data)
        {
            using (var r = new BinaryReader(new MemoryStream(Compression.Inflate(data))))
            {
                int version = r.ReadInt32();
                if (version > FileVersion) throw new InvalidDataException("Stamp made by a newer BetterUnturnedMaps (v" + version + ")");
                var s = new TerrainStamp
                {
                    Name = r.ReadString(),
                    SourceMap = r.ReadString(),
                    Created = new DateTime(r.ReadInt64()),
                    OriginX = r.ReadSingle(), OriginZ = r.ReadSingle(), W = r.ReadInt32(), H = r.ReadInt32(),
                };
                if (r.ReadBoolean())
                {
                    s.Heights = new float[s.W * s.H];
                    for (int i = 0; i < s.Heights.Length; i++) s.Heights[i] = r.ReadSingle();
                }
                int mc = r.ReadInt32();
                for (int i = 0; i < mc; i++) s.Materials.Add(new Guid(r.ReadBytes(16)));
                if (r.ReadBoolean()) s.Weights = r.ReadBytes(r.ReadInt32());
                if (r.ReadBoolean()) s.Holes = r.ReadBytes(r.ReadInt32());
                int fc = r.ReadInt32();
                for (int i = 0; i < fc; i++)
                {
                    var f = new StampFoliage { Asset = new Guid(r.ReadBytes(16)) };
                    var m = new Matrix4x4();
                    for (int k = 0; k < 16; k++) m[k] = r.ReadSingle();
                    f.Matrix = m;
                    f.ClearWhenBaked = r.ReadBoolean();
                    s.Foliage.Add(f);
                }
                s.Content = JsonConvert.DeserializeObject<ClipData>(r.ReadString()) ?? new ClipData();
                if (version >= 2)
                {
                    int tc = r.ReadInt32();
                    for (int i = 0; i < tc; i++) s.Trees.Add(TreeData.Read(r));
                    int rc = r.ReadInt32();
                    for (int i = 0; i < rc; i++)
                    {
                        var rd = new StampRoad { Material = r.ReadByte(), Asset = new Guid(r.ReadBytes(16)), Loop = r.ReadBoolean() };
                        int jc = r.ReadInt32();
                        for (int k = 0; k < jc; k++)
                            rd.Joints.Add(new StampJoint { V = R3(r), T0 = R3(r), T1 = R3(r), Mode = r.ReadByte(), Offset = r.ReadSingle(), IgnoreTerrain = r.ReadBoolean() });
                        s.Roads.Add(rd);
                    }
                }
                return s;
            }
        }

        private static void W3(BinaryWriter w, Vector3 v) { w.Write(v.x); w.Write(v.y); w.Write(v.z); }
        private static Vector3 R3(BinaryReader r) => new Vector3(r.ReadSingle(), r.ReadSingle(), r.ReadSingle());

        /// <summary>Export heights as 16-bit little-endian RAW (W×H) normalized to [minY, maxY], plus a .json sidecar.</summary>
        public void ExportRaw16(string path, out float minY, out float maxY)
        {
            minY = float.MaxValue;
            maxY = float.MinValue;
            foreach (var h in Heights)
            {
                if (float.IsNaN(h)) continue;
                minY = Mathf.Min(minY, h);
                maxY = Mathf.Max(maxY, h);
            }
            if (minY > maxY) { minY = 0; maxY = 1; }
            float range = Mathf.Max(0.001f, maxY - minY);
            using (var fs = File.Create(path))
            using (var w = new BinaryWriter(fs))
            {
                // RAW files are usually top row first (north = +Z at the top).
                for (int z = H - 1; z >= 0; z--)
                    for (int x = 0; x < W; x++)
                    {
                        float h = Heights[z * W + x];
                        if (float.IsNaN(h)) h = minY;
                        w.Write((ushort)Mathf.RoundToInt(Mathf.Clamp01((h - minY) / range) * 65535f));
                    }
            }
            File.WriteAllText(Path.ChangeExtension(path, ".json"), JsonConvert.SerializeObject(new { Width = W, Height = H, MinY = minY, MaxY = maxY, MetersPerPixel = TerrainApi.HStep, Note = "16-bit little-endian, top row = +Z" }, Formatting.Indented));
        }

        /// <summary>Build a heights-only stamp from a RAW16 or PNG file, resampled to the requested size in meters.</summary>
        public static TerrainStamp FromRaw16(string path, int rawW, int rawH, float minY, float maxY, float sizeX, float sizeZ)
        {
            if (path.EndsWith(".png", StringComparison.OrdinalIgnoreCase))
            {
                var picture = HeightImage.Load(path, out rawW, out rawH);
                return FromHeights(path, picture, rawW, rawH, minY, maxY, sizeX, sizeZ);
            }
            var bytes = File.ReadAllBytes(path);
            if (rawW <= 1 || rawH <= 1)
            {
                int side = (int)Math.Round(Math.Sqrt(bytes.Length / 2.0));
                rawW = rawH = side;
            }
            if (bytes.Length < rawW * rawH * 2) throw new InvalidDataException($"RAW file is {bytes.Length} bytes, expected {rawW}×{rawH}×2");
            var values = new float[rawW * rawH];
            for (int i = 0; i < values.Length; i++) values[i] = (bytes[i * 2] | (bytes[i * 2 + 1] << 8)) / 65535f;
            return FromHeights(path, values, rawW, rawH, minY, maxY, sizeX, sizeZ);
        }

        private static TerrainStamp FromHeights(string path, float[] values, int rawW, int rawH, float minY, float maxY, float sizeX, float sizeZ)
        {
            var s = new TerrainStamp
            {
                Name = Path.GetFileNameWithoutExtension(path),
                SourceMap = "Heightmap import",
                W = Mathf.Max(2, Mathf.RoundToInt(sizeX / TerrainApi.HStep) + 1),
                H = Mathf.Max(2, Mathf.RoundToInt(sizeZ / TerrainApi.HStep) + 1),
            };
            s.Heights = new float[s.W * s.H];
            float Raw(int x, int y)
            {
                x = Mathf.Clamp(x, 0, rawW - 1);
                y = Mathf.Clamp(y, 0, rawH - 1);
                return values[y * rawW + x];
            }
            for (int z = 0; z < s.H; z++)
                for (int x = 0; x < s.W; x++)
                {
                    float fx = x / (float)(s.W - 1) * (rawW - 1);
                    float fy = (1f - z / (float)(s.H - 1)) * (rawH - 1); // top row = +Z
                    int x0 = Mathf.FloorToInt(fx), y0 = Mathf.FloorToInt(fy);
                    float tx = fx - x0, ty = fy - y0;
                    float v = Mathf.Lerp(Mathf.Lerp(Raw(x0, y0), Raw(x0 + 1, y0), tx), Mathf.Lerp(Raw(x0, y0 + 1), Raw(x0 + 1, y0 + 1), tx), ty);
                    s.Heights[z * s.W + x] = Mathf.Lerp(minY, maxY, v);
                }
            return s;
        }
    }
}
