using System;
using System.Collections.Generic;
using System.IO;
using BetterUnturnedMaps.Collab.Net;
using BetterUnturnedMaps.Core;
using HarmonyLib;
using SDG.Unturned;
using UnityEngine;

namespace BetterUnturnedMaps.Collab.Sync
{
    /// <summary>One tree/rock ("resource") as stored in Trees.dat.</summary>
    public struct TreeData
    {
        public Guid Asset;
        public Vector3 Pos;
        public Quaternion Rot;
        public Vector3 Scale;
        public bool Generated;

        public static TreeData Of(ResourceSpawnpoint r) => new TreeData { Asset = r.guid, Pos = r.point, Rot = r.angle, Scale = r.scale, Generated = r.isGenerated };

        public void Write(BinaryWriter w)
        {
            w.Write(Asset.ToByteArray());
            w.Write(Pos.x); w.Write(Pos.y); w.Write(Pos.z);
            w.Write(Rot.x); w.Write(Rot.y); w.Write(Rot.z); w.Write(Rot.w);
            w.Write(Scale.x); w.Write(Scale.y); w.Write(Scale.z);
            w.Write(Generated);
        }

        public static TreeData Read(BinaryReader r) => new TreeData
        {
            Asset = new Guid(r.ReadBytes(16)),
            Pos = new Vector3(r.ReadSingle(), r.ReadSingle(), r.ReadSingle()),
            Rot = new Quaternion(r.ReadSingle(), r.ReadSingle(), r.ReadSingle(), r.ReadSingle()),
            Scale = new Vector3(r.ReadSingle(), r.ReadSingle(), r.ReadSingle()),
            Generated = r.ReadBoolean(),
        };
    }

    /// <summary>Helpers for trees/rocks placed with the foliage tool (LevelGround resources), stored per 128 m region.</summary>
    public static class TreeApi
    {
        private static readonly AccessTools.FieldRef<List<ResourceSpawnpoint>[,]> legacyRef =
            AccessTools.StaticFieldRefAccess<List<ResourceSpawnpoint>[,]>(AccessTools.Field(typeof(LevelGround), "_trees"));

        public static List<TreeData> InRegion(Vector2Int c)
        {
            var list = LevelGround.GetTreesOrNullInRegion(c);
            var r = new List<TreeData>(list?.Count ?? 0);
            if (list != null)
                foreach (var t in list)
                    if (t != null) r.Add(TreeData.Of(t));
            return r;
        }

        public static IEnumerable<Vector2Int> RegionsIn(Rect rect)
        {
            var b = new Bounds(new Vector3(rect.center.x, 0, rect.center.y), new Vector3(rect.width, 1, rect.height));
            var min = Regions.GetCoordinateVector2Int(b.min);
            var max = Regions.GetCoordinateVector2Int(b.max);
            for (int x = min.x; x <= max.x; x++)
                for (int y = min.y; y <= max.y; y++)
                    yield return new Vector2Int(x, y);
        }

        /// <summary>Remove every tree in a region and put the given ones there (positions must lie in it).</summary>
        public static void ReplaceRegion(Vector2Int c, List<TreeData> trees)
        {
            var list = LevelGround.GetTreesOrNullInRegion(c);
            if (list != null)
            {
                List<ResourceSpawnpoint>[,] legacy = null;
                try { legacy = legacyRef(); } catch { }
                foreach (var t in list)
                {
                    if (t == null) continue;
                    t.destroy();
                    if (legacy != null && c.x >= 0 && c.y >= 0 && c.x < legacy.GetLength(0) && c.y < legacy.GetLength(1))
                        legacy[c.x, c.y]?.Remove(t);
                }
                list.Clear();
            }
            foreach (var t in trees) LevelGround.addSpawn(t.Pos, t.Rot, t.Scale, t.Asset, t.Generated);
        }

        /// <summary>Remove trees inside rect. Returns how many.</summary>
        public static int RemoveIn(Rect rect)
        {
            int n = 0;
            foreach (var c in RegionsIn(rect))
            {
                var list = LevelGround.GetTreesOrNullInRegion(c);
                if (list == null) continue;
                for (int i = list.Count - 1; i >= 0; i--)
                {
                    var t = list[i];
                    if (t == null || !rect.Contains(new Vector2(t.point.x, t.point.z))) continue;
                    t.destroy();
                    list.RemoveAt(i);
                    n++;
                }
            }
            return n;
        }
    }

    /// <summary>
    /// Replicates trees/rocks painted, erased or baked with the foliage tool by resending whole 128 m regions that
    /// changed (like foliage tiles).
    /// </summary>
    public sealed class ResourceSync : ISyncModule, IResyncable
    {
        public string Name => "Trees";
        public string ResyncKey => "trees";
        internal static ResourceSync Instance;
        private CollabSession session;
        private readonly HashSet<Vector2Int> dirty = new HashSet<Vector2Int>();
        private float lastFlush;

        public void Register(CollabSession s)
        {
            Instance = this;
            session = s;
            s.Handle(Msg.TreeRegion, OnRegion);
        }

        public void OnLiveStart() => dirty.Clear();
        public void OnLiveStop() => dirty.Clear();

        internal static bool ShouldSend => Instance != null && Instance.session.IsLive && !CollabSession.ApplyingRemote && Bum.IsEditorReady && !Level.isExiting;

        internal void Mark(Vector3 point) => dirty.Add(Regions.GetCoordinateVector2Int(point));

        public void Tick()
        {
            if (dirty.Count == 0 || Time.realtimeSinceStartup - lastFlush < 0.4f) return;
            lastFlush = Time.realtimeSinceStartup;
            int budget = 32; // spread big bakes over several frames
            var sent = new List<Vector2Int>();
            foreach (var c in dirty)
            {
                if (budget-- <= 0) break;
                sent.Add(c);
                session.SendOp(RegionOp(session, c));
            }
            foreach (var c in sent) dirty.Remove(c);
        }

        private static PacketWriter RegionOp(CollabSession s, Vector2Int c)
        {
            var data = Compression.Deflate(Serialize(TreeApi.InRegion(c)));
            return s.NewOp(Msg.TreeRegion, data.Length + 24).Int(c.x).Int(c.y).Bytes(data);
        }

        private static byte[] Serialize(List<TreeData> trees)
        {
            using (var ms = new MemoryStream())
            using (var w = new BinaryWriter(ms))
            {
                w.Write(trees.Count);
                foreach (var t in trees) t.Write(w);
                w.Flush();
                return ms.ToArray();
            }
        }

        private void OnRegion(Packet p, PacketReader r)
        {
            var c = new Vector2Int(r.Int(), r.Int());
            var data = Compression.Inflate(r.Bytes());
            var trees = new List<TreeData>();
            using (var br = new BinaryReader(new MemoryStream(data)))
            {
                int n = br.ReadInt32();
                for (int i = 0; i < n; i++) trees.Add(TreeData.Read(br));
            }
            if (c.x == int.MinValue)
            {
                // Full resync: clear every region we have, then the host sends its regions.
                var all = new List<ResourceSpawnpoint>();
                LevelGround.GatherAllTrees(all);
                var regions = new HashSet<Vector2Int>();
                foreach (var t in all) if (t != null) regions.Add(Regions.GetCoordinateVector2Int(t.point));
                foreach (var rc in regions) TreeApi.ReplaceRegion(rc, new List<TreeData>());
                return;
            }
            TreeApi.ReplaceRegion(c, trees);
        }

        public IEnumerable<byte[]> BuildFullState(CollabSession s)
        {
            var empty = Compression.Deflate(Serialize(new List<TreeData>()));
            yield return s.NewOp(Msg.TreeRegion, empty.Length + 24).Int(int.MinValue).Int(0).Bytes(empty).ToFrame();
            var all = new List<ResourceSpawnpoint>();
            LevelGround.GatherAllTrees(all);
            var regions = new HashSet<Vector2Int>();
            foreach (var t in all) if (t != null) regions.Add(Regions.GetCoordinateVector2Int(t.point));
            foreach (var c in regions) yield return RegionOp(s, c).ToFrame();
        }
    }

    [HarmonyPatch(typeof(LevelGround), nameof(LevelGround.addSpawn), new[] { typeof(Vector3), typeof(Quaternion), typeof(Vector3), typeof(Guid), typeof(bool) })]
    internal static class TreeAddPatch
    {
        static void Postfix(Vector3 point) { if (ResourceSync.ShouldSend) ResourceSync.Instance.Mark(point); }
    }

    /// <summary>Every editor removal path (foliage brush erase, removeSpawn) destroys the spawnpoint first.</summary>
    [HarmonyPatch(typeof(ResourceSpawnpoint), nameof(ResourceSpawnpoint.destroy))]
    internal static class TreeDestroyPatch
    {
        static void Postfix(ResourceSpawnpoint __instance) { if (ResourceSync.ShouldSend) ResourceSync.Instance.Mark(__instance.point); }
    }
}
