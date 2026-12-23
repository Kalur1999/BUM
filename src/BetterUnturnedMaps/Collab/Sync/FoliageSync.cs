using BetterUnturnedMaps.Core;
using System;
using System.Collections.Generic;
using System.IO;
using BetterUnturnedMaps.Collab.Net;
using HarmonyLib;
using SDG.Framework.Foliage;
using SDG.Unturned;
using UnityEngine;

namespace BetterUnturnedMaps.Collab.Sync
{
    /// <summary>Replicates painted/erased/baked foliage by resending whole 32m foliage tiles that changed.</summary>
    public sealed class FoliageSync : ISyncModule, IResyncable
    {
        public string Name => "Foliage";
        public string ResyncKey => "foliage";
        internal static FoliageSync Instance;
        private CollabSession session;
        private readonly HashSet<FoliageCoord> dirty = new HashSet<FoliageCoord>();
        private float lastFlush;

        public void Register(CollabSession s)
        {
            Instance = this;
            session = s;
            s.Handle(Msg.FoliageTile, OnTile);
        }

        public void OnLiveStart() => dirty.Clear();
        public void OnLiveStop() => dirty.Clear();

        internal static bool ShouldSend => Instance != null && Instance.session.IsLive && !Collab.CollabSession.ApplyingRemote;

        internal void Mark(FoliageTile tile)
        {
            if (tile != null) dirty.Add(tile.coord);
        }

        public void Tick()
        {
            if (dirty.Count == 0 || Time.realtimeSinceStartup - lastFlush < 0.4f) return;
            lastFlush = Time.realtimeSinceStartup;
            int budget = 64; // spread large bakes over several frames
            var sent = new List<FoliageCoord>();
            foreach (var c in dirty)
            {
                if (budget-- <= 0) break;
                sent.Add(c);
                var tile = FoliageSystem.getTile(c);
                var data = Compression.Deflate(SerializeTile(tile));
                session.SendOp(session.NewOp(Msg.FoliageTile, data.Length + 24).Int(c.x).Int(c.y).Bytes(data));
            }
            foreach (var c in sent) dirty.Remove(c);
        }

        public IEnumerable<byte[]> BuildFullState(CollabSession s)
        {
            var tiles = EditorApi.FoliageTiles;
            if (tiles == null) yield break;
            foreach (var kv in new List<KeyValuePair<FoliageCoord, FoliageTile>>(tiles))
            {
                var data = Compression.Deflate(SerializeTile(kv.Value));
                yield return s.NewOp(Msg.FoliageTile, data.Length + 24).Int(kv.Key.x).Int(kv.Key.y).Bytes(data).ToFrame();
            }
        }

        private static byte[] SerializeTile(FoliageTile tile)
        {
            using (var ms = new MemoryStream())
            using (var w = new BinaryWriter(ms))
            {
                if (tile == null)
                {
                    w.Write(0);
                    return ms.ToArray();
                }
                w.Write(tile.instances.Count);
                foreach (var kv in tile.instances)
                {
                    w.Write(kv.Key.GUID.ToByteArray());
                    var list = kv.Value;
                    int total = 0;
                    foreach (var m in list.matrices) total += m.Count;
                    w.Write(total);
                    for (int i = 0; i < list.matrices.Count; i++)
                    {
                        var mats = list.matrices[i];
                        var clear = list.clearWhenBaked[i];
                        for (int j = 0; j < mats.Count; j++)
                        {
                            var m = mats[j];
                            for (int k = 0; k < 16; k++) w.Write(m[k]);
                            w.Write(clear[j]);
                        }
                    }
                }
                w.Flush();
                return ms.ToArray();
            }
        }

        private void OnTile(Packet p, PacketReader r)
        {
            var c = new FoliageCoord(r.Int(), r.Int());
            var data = Compression.Inflate(r.Bytes());
            using (var br = new BinaryReader(new MemoryStream(data)))
            {
                int lists = br.ReadInt32();
                var tile = lists == 0 ? FoliageSystem.getTile(c) : FoliageSystem.getOrAddTile(c);
                if (tile == null) return;
                tile.clearAndReleaseInstances();
                for (int i = 0; i < lists; i++)
                {
                    var guid = new Guid(br.ReadBytes(16));
                    var aref = new AssetReference<FoliageInstancedMeshInfoAsset>(guid);
                    int count = br.ReadInt32();
                    var list = tile.getOrAddList(aref);
                    for (int j = 0; j < count; j++)
                    {
                        var m = new Matrix4x4();
                        for (int k = 0; k < 16; k++) m[k] = br.ReadSingle();
                        bool clear = br.ReadBoolean();
                        list.addInstanceAppend(new FoliageInstanceGroup(aref, m, clear));
                    }
                }
                tile.updateBounds();
                tile.hasUnsavedChanges = true;
            }
        }
    }

    [HarmonyPatch(typeof(FoliageTile), nameof(FoliageTile.addInstance))]
    internal static class FoliageAddPatch
    {
        static void Postfix(FoliageTile __instance) { if (FoliageSync.ShouldSend) FoliageSync.Instance.Mark(__instance); }
    }

    [HarmonyPatch(typeof(FoliageTile), nameof(FoliageTile.removeInstance))]
    internal static class FoliageRemovePatch
    {
        static void Postfix(FoliageTile __instance) { if (FoliageSync.ShouldSend) FoliageSync.Instance.Mark(__instance); }
    }

    [HarmonyPatch(typeof(FoliageTile), nameof(FoliageTile.clearGeneratedInstances))]
    internal static class FoliageClearGeneratedPatch
    {
        static void Postfix(FoliageTile __instance) { if (FoliageSync.ShouldSend) FoliageSync.Instance.Mark(__instance); }
    }

    [HarmonyPatch(typeof(FoliageTile), nameof(FoliageTile.clearAndReleaseInstances))]
    internal static class FoliageClearAllPatch
    {
        static void Postfix(FoliageTile __instance) { if (FoliageSync.ShouldSend) FoliageSync.Instance.Mark(__instance); }
    }
}
