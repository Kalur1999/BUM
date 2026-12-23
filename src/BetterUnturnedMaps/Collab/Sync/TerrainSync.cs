using System;
using System.Collections.Generic;
using System.IO;
using BetterUnturnedMaps.Collab.Net;
using BetterUnturnedMaps.Core;
using HarmonyLib;
using SDG.Framework.Devkit;
using SDG.Framework.Landscapes;
using SDG.Unturned;
using UnityEngine;

namespace BetterUnturnedMaps.Collab.Sync
{
    /// <summary>
    /// Replicates landscape edits. Every vanilla brush ends in Landscape.writeHeightmap / writeSplatmap /
    /// writeHoles, so those mark dirty rectangles per tile; dirty data is streamed ~8 times a second as exact
    /// floats. Undo/redo and tile-wide operations mark whole tiles dirty.
    /// </summary>
    public sealed class TerrainSync : ISyncModule, IResyncable
    {
        public string Name => "Terrain";
        public string ResyncKey => "terrain";
        internal static TerrainSync Instance;
        private CollabSession session;

        private sealed class DirtyRect
        {
            public int MinI = int.MaxValue, MinJ = int.MaxValue, MaxI = -1, MaxJ = -1;
            public bool Any => MaxI >= MinI && MaxJ >= MinJ;

            public void Add(int i0, int j0, int i1, int j1, int limit)
            {
                MinI = Mathf.Max(0, Mathf.Min(MinI, i0));
                MinJ = Mathf.Max(0, Mathf.Min(MinJ, j0));
                MaxI = Mathf.Min(limit, Mathf.Max(MaxI, i1));
                MaxJ = Mathf.Min(limit, Mathf.Max(MaxJ, j1));
            }
        }

        private readonly Dictionary<LandscapeCoord, DirtyRect> heightDirty = new Dictionary<LandscapeCoord, DirtyRect>();
        private readonly Dictionary<LandscapeCoord, DirtyRect> splatDirty = new Dictionary<LandscapeCoord, DirtyRect>();
        private readonly Dictionary<LandscapeCoord, DirtyRect> holeDirty = new Dictionary<LandscapeCoord, DirtyRect>();
        private readonly HashSet<LandscapeCoord> newTiles = new HashSet<LandscapeCoord>();
        private readonly Dictionary<LandscapeCoord, Guid[]> materialCache = new Dictionary<LandscapeCoord, Guid[]>();

        // Remote application batching
        /// <summary>A tile whose ground is easing towards new heights. Shown = what is on screen; the rect is what still moves.</summary>
        private sealed class Easing
        {
            public float[,] Shown;
            public DirtyRect Rect = new DirtyRect();
            public float LastData;
        }

        private readonly Dictionary<LandscapeTile, Easing> easing = new Dictionary<LandscapeTile, Easing>();
        private readonly HashSet<LandscapeTile> pendingSplat = new HashSet<LandscapeTile>();
        private readonly HashSet<LandscapeTile> pendingHoles = new HashSet<LandscapeTile>();
        private readonly HashSet<LandscapeTile> pendingLod = new HashSet<LandscapeTile>();
        private float lastRemoteTerrain, lastFlush, lastMaterialCheck;

        public void Register(CollabSession s)
        {
            Instance = this;
            session = s;
            s.Handle(Msg.HeightRect, OnHeightRect);
            s.Handle(Msg.SplatRect, OnSplatRect);
            s.Handle(Msg.HoleRect, OnHoleRect);
            s.Handle(Msg.TileAdd, OnTileAdd);
            s.Handle(Msg.TileRemove, OnTileRemove);
            s.Handle(Msg.TileMaterials, OnTileMaterials);
        }

        public void OnLiveStart()
        {
            heightDirty.Clear();
            splatDirty.Clear();
            holeDirty.Clear();
            newTiles.Clear();
            RebuildMaterialCache();
        }

        public void OnLiveStop()
        {
            ApplyPending(force: true);
        }

        internal static bool ShouldSend => Instance != null && Instance.session.IsLive && !CollabSession.ApplyingRemote;

        // ---- Dirty marking (called from patches) ------------------------------------------------

        internal void MarkHeights(Bounds b)
        {
            foreach (var c in TerrainApi.TilesIn(b))
            {
                var hb = new HeightmapBounds(c, b);
                Get(heightDirty, c).Add(hb.min.x - 1, hb.min.y - 1, hb.max.x + 1, hb.max.y + 1, TerrainApi.HRes - 1);
            }
        }

        internal void MarkSplat(Bounds b)
        {
            foreach (var c in TerrainApi.TilesIn(b))
            {
                var sb = new SplatmapBounds(c, b);
                Get(splatDirty, c).Add(sb.min.x, sb.min.y, sb.max.x, sb.max.y, TerrainApi.SRes - 1);
            }
        }

        internal void MarkHoles(Bounds b)
        {
            foreach (var c in TerrainApi.TilesIn(b))
            {
                var sb = new SplatmapBounds(c, b);
                Get(holeDirty, c).Add(sb.min.x, sb.min.y, sb.max.x, sb.max.y, TerrainApi.SRes - 1);
            }
        }

        internal void MarkWholeTile(LandscapeTile tile, bool heights, bool splat, bool holes)
        {
            if (tile == null) return;
            if (heights) Get(heightDirty, tile.coord).Add(0, 0, TerrainApi.HRes - 1, TerrainApi.HRes - 1, TerrainApi.HRes - 1);
            if (splat) Get(splatDirty, tile.coord).Add(0, 0, TerrainApi.SRes - 1, TerrainApi.SRes - 1, TerrainApi.SRes - 1);
            if (holes) Get(holeDirty, tile.coord).Add(0, 0, TerrainApi.SRes - 1, TerrainApi.SRes - 1, TerrainApi.SRes - 1);
        }

        internal void OnLocalTileAdded(LandscapeCoord c)
        {
            session.SendOp(session.NewOp(Msg.TileAdd).Int(c.x).Int(c.y));
            newTiles.Add(c);
        }

        internal void OnLocalTileRemoved(LandscapeCoord c)
        {
            heightDirty.Remove(c);
            splatDirty.Remove(c);
            holeDirty.Remove(c);
            newTiles.Remove(c);
            materialCache.Remove(c);
            session.SendOp(session.NewOp(Msg.TileRemove).Int(c.x).Int(c.y));
        }

        private static DirtyRect Get(Dictionary<LandscapeCoord, DirtyRect> d, LandscapeCoord c)
        {
            if (!d.TryGetValue(c, out var r)) d[c] = r = new DirtyRect();
            return r;
        }

        // ---- Tick --------------------------------------------------------------------------------

        public void Tick()
        {
            ApplyPending(force: false);
            float now = Time.realtimeSinceStartup;

            foreach (var c in newTiles)
            {
                var tile = Landscape.getTile(c);
                if (tile == null) continue;
                SendMaterials(tile);
                MarkWholeTile(tile, true, true, true);
            }
            newTiles.Clear();

            if (now - lastFlush >= 0.12f)
            {
                lastFlush = now;
                Flush(heightDirty, SendHeights);
                Flush(splatDirty, SendSplat);
                Flush(holeDirty, SendHoles);
            }

            if (now - lastMaterialCheck > 1f)
            {
                lastMaterialCheck = now;
                CheckMaterials();
            }
        }

        private void Flush(Dictionary<LandscapeCoord, DirtyRect> dirty, Action<LandscapeTile, DirtyRect> send)
        {
            if (dirty.Count == 0) return;
            foreach (var kv in dirty)
            {
                var tile = Landscape.getTile(kv.Key);
                if (tile != null && kv.Value.Any) send(tile, kv.Value);
            }
            dirty.Clear();
        }

        private void SendHeights(LandscapeTile tile, DirtyRect r)
        {
            int h = r.MaxI - r.MinI + 1, w = r.MaxJ - r.MinJ + 1;
            var buf = new byte[h * w * 4];
            int o = 0;
            var hm = tile.heightmap;
            for (int i = r.MinI; i <= r.MaxI; i++)
                for (int j = r.MinJ; j <= r.MaxJ; j++)
                {
                    WriteFloat(buf, o, hm[i, j]);
                    o += 4;
                }
            var data = Compression.Deflate(buf);
            session.SendOp(session.NewOp(Msg.HeightRect, data.Length + 32).Int(tile.coord.x).Int(tile.coord.y)
                .Short((short)r.MinI).Short((short)r.MinJ).Short((short)h).Short((short)w).Bytes(data));
        }

        private void SendSplat(LandscapeTile tile, DirtyRect r)
        {
            int h = r.MaxI - r.MinI + 1, w = r.MaxJ - r.MinJ + 1;
            var buf = new byte[h * w * TerrainApi.Layers * 4];
            int o = 0;
            var sm = tile.splatmap;
            for (int i = r.MinI; i <= r.MaxI; i++)
                for (int j = r.MinJ; j <= r.MaxJ; j++)
                    for (int k = 0; k < TerrainApi.Layers; k++)
                    {
                        WriteFloat(buf, o, sm[i, j, k]);
                        o += 4;
                    }
            var data = Compression.Deflate(buf);
            session.SendOp(session.NewOp(Msg.SplatRect, data.Length + 32).Int(tile.coord.x).Int(tile.coord.y)
                .Short((short)r.MinI).Short((short)r.MinJ).Short((short)h).Short((short)w).Bytes(data));
        }

        private void SendHoles(LandscapeTile tile, DirtyRect r)
        {
            int h = r.MaxI - r.MinI + 1, w = r.MaxJ - r.MinJ + 1;
            var buf = new byte[h * w];
            int o = 0;
            var holes = tile.holes;
            for (int i = r.MinI; i <= r.MaxI; i++)
                for (int j = r.MinJ; j <= r.MaxJ; j++)
                    buf[o++] = (byte)(holes[i, j] ? 1 : 0);
            var data = Compression.Deflate(buf);
            session.SendOp(session.NewOp(Msg.HoleRect, data.Length + 32).Int(tile.coord.x).Int(tile.coord.y)
                .Short((short)r.MinI).Short((short)r.MinJ).Short((short)h).Short((short)w).Bytes(data));
        }

        private static unsafe void WriteFloat(byte[] b, int o, float v)
        {
            uint u = *(uint*)&v;
            b[o] = (byte)u; b[o + 1] = (byte)(u >> 8); b[o + 2] = (byte)(u >> 16); b[o + 3] = (byte)(u >> 24);
        }

        private static unsafe float ReadFloat(byte[] b, int o)
        {
            uint u = (uint)(b[o] | (b[o + 1] << 8) | (b[o + 2] << 16) | (b[o + 3] << 24));
            return *(float*)&u;
        }

        // ---- Materials -----------------------------------------------------------------------------

        private static Guid[] ReadMaterials(LandscapeTile tile)
        {
            var g = new Guid[TerrainApi.Layers];
            for (int i = 0; i < TerrainApi.Layers; i++) g[i] = tile.materials[i].GUID;
            return g;
        }

        private void RebuildMaterialCache()
        {
            materialCache.Clear();
            var tiles = TerrainApi.Tiles;
            if (tiles == null) return;
            foreach (var kv in tiles) materialCache[kv.Key] = ReadMaterials(kv.Value);
        }

        private void CheckMaterials()
        {
            var tiles = TerrainApi.Tiles;
            if (tiles == null) return;
            foreach (var kv in tiles)
            {
                var cur = ReadMaterials(kv.Value);
                if (materialCache.TryGetValue(kv.Key, out var old))
                {
                    bool same = true;
                    for (int i = 0; i < cur.Length; i++)
                        if (cur[i] != old[i]) { same = false; break; }
                    if (same) continue;
                }
                materialCache[kv.Key] = cur;
                if (old != null) SendMaterials(kv.Value);
            }
        }

        private void SendMaterials(LandscapeTile tile)
        {
            var w = session.NewOp(Msg.TileMaterials).Int(tile.coord.x).Int(tile.coord.y);
            var g = ReadMaterials(tile);
            materialCache[tile.coord] = g;
            foreach (var guid in g) w.Guid(guid);
            session.SendOp(w);
        }

        // ---- Incoming ------------------------------------------------------------------------------

        private static LandscapeTile ReadTile(PacketReader r) => Landscape.getTile(new LandscapeCoord(r.Int(), r.Int()));

        internal static bool Fits(int i0, int j0, int h, int w, int size) =>
            i0 >= 0 && j0 >= 0 && h > 0 && w > 0 && i0 + h <= size && j0 + w <= size;

        private void OnHeightRect(Packet p, PacketReader r)
        {
            var tile = ReadTile(r);
            int i0 = r.Short(), j0 = r.Short(), h = r.Short(), w = r.Short();
            var data = Compression.Inflate(r.Bytes());
            if (tile == null || !Fits(i0, j0, h, w, TerrainApi.HRes) || data.Length != h * w * 4) return;
            var hm = tile.heightmap;
            if (!easing.TryGetValue(tile, out var ease))
                easing[tile] = ease = new Easing { Shown = (float[,])hm.Clone() };
            ease.Rect.Add(i0, j0, i0 + h - 1, j0 + w - 1, TerrainApi.HRes - 1);
            ease.LastData = Time.realtimeSinceStartup;
            int o = 0;
            for (int i = i0; i < i0 + h; i++)
                for (int j = j0; j < j0 + w; j++)
                {
                    hm[i, j] = ReadFloat(data, o);
                    o += 4;
                }
            lastRemoteTerrain = Time.realtimeSinceStartup;
        }

        private void OnSplatRect(Packet p, PacketReader r)
        {
            var tile = ReadTile(r);
            int i0 = r.Short(), j0 = r.Short(), h = r.Short(), w = r.Short();
            var data = Compression.Inflate(r.Bytes());
            if (tile == null || !Fits(i0, j0, h, w, TerrainApi.SRes) || data.Length != h * w * TerrainApi.Layers * 4) return;
            var sm = tile.splatmap;
            int o = 0;
            for (int i = i0; i < i0 + h; i++)
                for (int j = j0; j < j0 + w; j++)
                    for (int k = 0; k < TerrainApi.Layers; k++)
                    {
                        sm[i, j, k] = ReadFloat(data, o);
                        o += 4;
                    }
            pendingSplat.Add(tile);
            lastRemoteTerrain = Time.realtimeSinceStartup;
        }

        private void OnHoleRect(Packet p, PacketReader r)
        {
            var tile = ReadTile(r);
            int i0 = r.Short(), j0 = r.Short(), h = r.Short(), w = r.Short();
            var data = Compression.Inflate(r.Bytes());
            if (tile == null || !Fits(i0, j0, h, w, TerrainApi.SRes) || data.Length != h * w) return;
            var holes = tile.holes;
            int o = 0;
            bool any = false;
            for (int i = i0; i < i0 + h; i++)
                for (int j = j0; j < j0 + w; j++)
                {
                    bool v = data[o++] != 0;
                    any |= v != holes[i, j];
                    holes[i, j] = v;
                }
            if (any) tile.hasAnyHolesData = true;
            pendingHoles.Add(tile);
            lastRemoteTerrain = Time.realtimeSinceStartup;
        }

        private void OnTileAdd(Packet p, PacketReader r)
        {
            var c = new LandscapeCoord(r.Int(), r.Int());
            if (Landscape.getTile(c) != null) return;
            var tile = Landscape.addTile(c);
            if (tile != null)
            {
                Landscape.linkNeighbors();
                materialCache[c] = ReadMaterials(tile);
                LevelHierarchy.MarkDirty();
            }
        }

        private void OnTileRemove(Packet p, PacketReader r)
        {
            var c = new LandscapeCoord(r.Int(), r.Int());
            var tile = Landscape.getTile(c);
            if (tile == null) return;
            easing.Remove(tile);
            pendingSplat.Remove(tile);
            pendingHoles.Remove(tile);
            pendingLod.Remove(tile);
            if (TerrainEditor.selectedTile == tile) TerrainEditor.selectedTile = null;
            Landscape.removeTile(c);
            Landscape.linkNeighbors();
            materialCache.Remove(c);
            LevelHierarchy.MarkDirty();
        }

        private void OnTileMaterials(Packet p, PacketReader r)
        {
            var tile = ReadTile(r);
            var g = new Guid[TerrainApi.Layers];
            for (int i = 0; i < g.Length; i++) g[i] = r.Guid();
            if (tile == null) return;
            for (int i = 0; i < g.Length; i++) tile.materials[i] = new AssetReference<LandscapeMaterialAsset>(g[i]);
            tile.updatePrototypes();
            materialCache[tile.coord] = g;
            LevelHierarchy.MarkDirty();
        }

        private void ApplyPending(bool force)
        {
            if (easing.Count > 0)
            {
                float k = 1f - Mathf.Exp(-14f * Time.unscaledDeltaTime);
                List<LandscapeTile> done = null;
                foreach (var kv in easing)
                {
                    var e = kv.Value;
                    // Whole tiles (resync, tile add) and finished strokes go straight to the exact heights.
                    bool whole = e.Rect.MaxI - e.Rect.MinI > 200 && e.Rect.MaxJ - e.Rect.MinJ > 200;
                    if (force || whole || Time.realtimeSinceStartup - e.LastData > 0.4f)
                    {
                        kv.Key.SetHeightsDelayLOD();
                        pendingLod.Add(kv.Key);
                        (done = done ?? new List<LandscapeTile>()).Add(kv.Key);
                    }
                    else Ease(kv.Key, e, k);
                }
                if (done != null) foreach (var t in done) easing.Remove(t);
                LevelHierarchy.MarkDirty();
            }
            if (pendingSplat.Count > 0)
            {
                foreach (var t in pendingSplat) t.data.SetAlphamaps(0, 0, t.splatmap);
                pendingSplat.Clear();
                LevelHierarchy.MarkDirty();
            }
            if (pendingHoles.Count > 0)
            {
                foreach (var t in pendingHoles) t.SetHoles();
                foreach (var t in pendingHoles) pendingLod.Add(t);
                pendingHoles.Clear();
                LevelHierarchy.MarkDirty();
            }
            // Rebuild terrain LOD/colliders once remote strokes pause (like vanilla on mouse-up).
            if (pendingLod.Count > 0 && (force || Time.realtimeSinceStartup - lastRemoteTerrain > 0.35f))
            {
                foreach (var t in pendingLod) t.SyncDelayedLOD();
                pendingLod.Clear();
            }
        }

        private static void Ease(LandscapeTile tile, Easing e, float k)
        {
            var r = e.Rect;
            var part = new float[r.MaxI - r.MinI + 1, r.MaxJ - r.MinJ + 1];
            for (int i = r.MinI; i <= r.MaxI; i++)
                for (int j = r.MinJ; j <= r.MaxJ; j++)
                    part[i - r.MinI, j - r.MinJ] = e.Shown[i, j] += (tile.heightmap[i, j] - e.Shown[i, j]) * k;
            tile.data.SetHeightsDelayLOD(r.MinJ, r.MinI, part);
        }

        // ---- Resync ------------------------------------------------------------------------------

        public IEnumerable<byte[]> BuildFullState(CollabSession s)
        {
            var frames = new List<byte[]>();
            var tiles = TerrainApi.Tiles;
            if (tiles == null) return frames;
            // Temporarily capture sends into frames instead of the live stream.
            foreach (var kv in tiles)
            {
                var tile = kv.Value;
                frames.Add(s.NewOp(Msg.TileAdd).Int(tile.coord.x).Int(tile.coord.y).ToFrame());
                var mw = s.NewOp(Msg.TileMaterials).Int(tile.coord.x).Int(tile.coord.y);
                foreach (var g in ReadMaterials(tile)) mw.Guid(g);
                frames.Add(mw.ToFrame());
                frames.Add(BuildRect(s, Msg.HeightRect, tile, TerrainApi.HRes));
                frames.Add(BuildRect(s, Msg.SplatRect, tile, TerrainApi.SRes));
                frames.Add(BuildRect(s, Msg.HoleRect, tile, TerrainApi.SRes));
            }
            return frames;
        }

        private static byte[] BuildRect(CollabSession s, Msg type, LandscapeTile tile, int res)
        {
            int per = type == Msg.HeightRect ? 4 : type == Msg.SplatRect ? TerrainApi.Layers * 4 : 1;
            var buf = new byte[res * res * per];
            int o = 0;
            for (int i = 0; i < res; i++)
                for (int j = 0; j < res; j++)
                {
                    if (type == Msg.HeightRect) { WriteFloat(buf, o, tile.heightmap[i, j]); o += 4; }
                    else if (type == Msg.SplatRect)
                        for (int k = 0; k < TerrainApi.Layers; k++) { WriteFloat(buf, o, tile.splatmap[i, j, k]); o += 4; }
                    else buf[o++] = (byte)(tile.holes[i, j] ? 1 : 0);
                }
            var data = Compression.Deflate(buf);
            return s.NewOp(type, data.Length + 32).Int(tile.coord.x).Int(tile.coord.y).Short(0).Short(0).Short((short)res).Short((short)res).Bytes(data).ToFrame();
        }
    }

    // ---- Hooks -------------------------------------------------------------------------------------

    [HarmonyPatch(typeof(Landscape), nameof(Landscape.writeHeightmap))]
    internal static class WriteHeightmapPatch
    {
        static void Postfix(Bounds worldBounds)
        {
            if (TerrainSync.ShouldSend) TerrainSync.Instance.MarkHeights(worldBounds);
        }
    }

    [HarmonyPatch(typeof(Landscape), nameof(Landscape.writeSplatmap))]
    internal static class WriteSplatmapPatch
    {
        static void Postfix(Bounds worldBounds)
        {
            if (TerrainSync.ShouldSend) TerrainSync.Instance.MarkSplat(worldBounds);
        }
    }

    [HarmonyPatch(typeof(Landscape), nameof(Landscape.writeHoles))]
    internal static class WriteHolesPatch
    {
        static void Postfix(Bounds worldBounds)
        {
            if (TerrainSync.ShouldSend) TerrainSync.Instance.MarkHoles(worldBounds);
        }
    }

    [HarmonyPatch(typeof(LandscapeHeightmapTransaction), nameof(LandscapeHeightmapTransaction.undo))]
    internal static class HeightUndoPatch
    {
        static void Postfix(LandscapeTile ___tile)
        {
            if (TerrainSync.ShouldSend) TerrainSync.Instance.MarkWholeTile(___tile, true, false, false);
        }
    }

    [HarmonyPatch(typeof(LandscapeSplatmapTransaction), nameof(LandscapeSplatmapTransaction.undo))]
    internal static class SplatUndoPatch
    {
        static void Postfix(LandscapeTile ___tile)
        {
            if (TerrainSync.ShouldSend) TerrainSync.Instance.MarkWholeTile(___tile, false, true, false);
        }
    }

    [HarmonyPatch(typeof(LandscapeHoleTransaction), nameof(LandscapeHoleTransaction.undo))]
    internal static class HoleUndoPatch
    {
        static void Postfix(LandscapeTile ___tile)
        {
            if (TerrainSync.ShouldSend) TerrainSync.Instance.MarkWholeTile(___tile, false, false, true);
        }
    }

    [HarmonyPatch(typeof(LandscapeTile), nameof(LandscapeTile.resetHeightmap))]
    internal static class ResetHeightmapPatch
    {
        static void Postfix(LandscapeTile __instance)
        {
            if (TerrainSync.ShouldSend) TerrainSync.Instance.MarkWholeTile(__instance, true, false, false);
        }
    }

    [HarmonyPatch(typeof(LandscapeTile), nameof(LandscapeTile.resetSplatmap))]
    internal static class ResetSplatmapPatch
    {
        static void Postfix(LandscapeTile __instance)
        {
            if (TerrainSync.ShouldSend) TerrainSync.Instance.MarkWholeTile(__instance, false, true, false);
        }
    }

    [HarmonyPatch(typeof(LandscapeTile), nameof(LandscapeTile.normalizeSplatmap))]
    internal static class NormalizeSplatmapPatch
    {
        static void Postfix(LandscapeTile __instance)
        {
            if (TerrainSync.ShouldSend) TerrainSync.Instance.MarkWholeTile(__instance, false, true, false);
        }
    }

    [HarmonyPatch(typeof(Landscape), nameof(Landscape.reconcileNeighbors))]
    internal static class ReconcilePatch
    {
        static void Postfix(LandscapeTile tile)
        {
            if (!TerrainSync.ShouldSend || tile == null) return;
            TerrainSync.Instance.MarkWholeTile(tile, true, false, false);
            for (int dx = -1; dx <= 1; dx++)
                for (int dy = -1; dy <= 1; dy++)
                    TerrainSync.Instance.MarkWholeTile(Landscape.getTile(new LandscapeCoord(tile.coord.x + dx, tile.coord.y + dy)), true, false, false);
        }
    }

    [HarmonyPatch(typeof(Landscape), nameof(Landscape.addTile))]
    internal static class AddTilePatch
    {
        static void Postfix(LandscapeTile __result, LandscapeCoord coord)
        {
            if (__result != null && TerrainSync.ShouldSend) TerrainSync.Instance.OnLocalTileAdded(coord);
        }
    }

    [HarmonyPatch(typeof(Landscape), nameof(Landscape.removeTile))]
    internal static class RemoveTilePatch
    {
        static void Postfix(bool __result, LandscapeCoord coord)
        {
            if (__result && TerrainSync.ShouldSend) TerrainSync.Instance.OnLocalTileRemoved(coord);
        }
    }
}
