using System;
using System.Collections.Generic;
using System.IO;
using BetterUnturnedMaps.Collab.Net;
using BetterUnturnedMaps.Core;
using BetterUnturnedMaps.UI;
using HarmonyLib;
using SDG.Unturned;
using UnityEngine;

namespace BetterUnturnedMaps.Collab.Sync
{
    /// <summary>
    /// Replicates item/zombie/vehicle/animal/player spawnpoints and spawn tables. Vanilla add/remove calls are
    /// hooked; BUM's own spawn tools report batched edits through Report*().
    /// </summary>
    public sealed class SpawnSync : ISyncModule, IResyncable
    {
        public string Name => "Spawns";
        public string ResyncKey => "spawns";
        internal static SpawnSync Instance;
        private CollabSession session;

        private readonly Dictionary<SpawnKind, byte[]> tableCache = new Dictionary<SpawnKind, byte[]>();
        private float lastTableCheck;

        private enum BatchOp : byte { Add = 0, Remove = 1, Replace = 2 }

        private MemoryStream batch;
        private BinaryWriter batchWriter;
        private int batchCount;

        public void Register(CollabSession s)
        {
            Instance = this;
            session = s;
            s.Handle(Msg.SpawnAdd, OnAdd);
            s.Handle(Msg.SpawnRemoveRadius, OnRemoveRadius);
            s.Handle(Msg.SpawnRemoveExact, OnRemoveExact);
            s.Handle(Msg.SpawnTables, OnTables);
            s.Handle(Msg.SpawnTableRemove, OnTableRemove);
            s.Handle(Msg.SpawnBatch, OnBatch);
            s.Handle(Msg.SpawnFullState, OnFullState);
        }

        public void OnLiveStart()
        {
            tableCache.Clear();
            foreach (var k in SpawnApi.AllKinds)
                if (SpawnApi.HasTables(k)) tableCache[k] = SpawnTables.Serialize(k);
            ResetBatch();
        }

        public void OnLiveStop() => ResetBatch();

        internal static bool ShouldSend => Instance != null && Instance.session.IsLive && !CollabSession.ApplyingRemote;

        public void Tick()
        {
            FlushBatch();
            if (Time.realtimeSinceStartup - lastTableCheck > 0.75f)
            {
                lastTableCheck = Time.realtimeSinceStartup;
                foreach (var k in SpawnApi.AllKinds)
                {
                    if (!SpawnApi.HasTables(k)) continue;
                    var cur = SpawnTables.Serialize(k);
                    if (tableCache.TryGetValue(k, out var old) && BytesEqual(old, cur)) continue;
                    tableCache[k] = cur;
                    if (old != null) session.SendOp(session.NewOp(Msg.SpawnTables, cur.Length + 16).Bytes(cur));
                }
            }
        }

        private static bool BytesEqual(byte[] a, byte[] b)
        {
            if (a.Length != b.Length) return false;
            for (int i = 0; i < a.Length; i++)
                if (a[i] != b[i]) return false;
            return true;
        }

        internal void RefreshTableCache(SpawnKind k)
        {
            if (SpawnApi.HasTables(k)) tableCache[k] = SpawnTables.Serialize(k);
        }

        // ---- Batched reports from BUM tools ------------------------------------------------------

        private void ResetBatch()
        {
            batch = new MemoryStream();
            batchWriter = new BinaryWriter(batch);
            batchCount = 0;
        }

        private static void W(BinaryWriter w, Vector3 v) { w.Write(v.x); w.Write(v.y); w.Write(v.z); }
        private static Vector3 RV(BinaryReader r) => new Vector3(r.ReadSingle(), r.ReadSingle(), r.ReadSingle());

        public static void ReportAdd(SpawnInfo s)
        {
            if (!ShouldSend || s == null) return;
            var w = Instance.batchWriter;
            w.Write((byte)BatchOp.Add); w.Write((byte)s.Kind); w.Write(s.Type); W(w, s.Point); w.Write(s.Angle); w.Write(s.Alt);
            Instance.batchCount++;
        }

        public static void ReportRemove(SpawnInfo s)
        {
            if (!ShouldSend || s == null) return;
            var w = Instance.batchWriter;
            w.Write((byte)BatchOp.Remove); w.Write((byte)s.Kind); w.Write(s.Type); W(w, s.Point);
            Instance.batchCount++;
        }

        public static void ReportReplace(SpawnInfo old, SpawnInfo now)
        {
            if (!ShouldSend || old == null || now == null) return;
            var w = Instance.batchWriter;
            w.Write((byte)BatchOp.Replace); w.Write((byte)old.Kind); w.Write(old.Type); W(w, old.Point);
            w.Write(now.Type); W(w, now.Point); w.Write(now.Angle);
            Instance.batchCount++;
        }

        private void FlushBatch()
        {
            if (batchCount == 0) return;
            batchWriter.Flush();
            var data = Compression.Deflate(batch.ToArray());
            session.SendOp(session.NewOp(Msg.SpawnBatch, data.Length + 16).Int(batchCount).Bytes(data));
            ResetBatch();
        }

        private void OnBatch(Packet p, PacketReader r)
        {
            int count = r.Int();
            var br = new BinaryReader(new MemoryStream(Compression.Inflate(r.Bytes())));
            for (int i = 0; i < count; i++)
            {
                var op = (BatchOp)br.ReadByte();
                var kind = (SpawnKind)br.ReadByte();
                byte type = br.ReadByte();
                var point = RV(br);
                switch (op)
                {
                    case BatchOp.Add:
                    {
                        float angle = br.ReadSingle();
                        bool alt = br.ReadBoolean();
                        SpawnApi.Add(kind, type, point, angle, alt);
                        break;
                    }
                    case BatchOp.Remove:
                    {
                        var s = SpawnApi.Find(kind, point, 0.01f, SpawnApi.HasTables(kind) ? type : -1);
                        if (s != null) SpawnApi.Remove(s);
                        break;
                    }
                    case BatchOp.Replace:
                    {
                        byte nt = br.ReadByte();
                        var np = RV(br);
                        float na = br.ReadSingle();
                        var s = SpawnApi.Find(kind, point, 0.01f, SpawnApi.HasTables(kind) ? type : -1);
                        if (s != null) SpawnApi.Replace(s, np, nt, na);
                        else SpawnApi.Add(kind, nt, np, na); // keep converging even if we missed the original
                        break;
                    }
                }
            }
            Bum.Get<Features.SpawnTool>()?.OnRemoteSpawnsChanged();
        }

        // ---- Vanilla hooks -----------------------------------------------------------------------

        internal void SendVanillaAdd(SpawnKind k, Vector3 point)
        {
            var s = SpawnApi.Find(k, point, 0.001f);
            if (s == null) return;
            session.SendOp(session.NewOp(Msg.SpawnAdd).Byte((byte)k).Byte(s.Type).Vec3(s.Point).Float(s.Angle).Bool(s.Alt));
        }

        internal void SendVanillaRemove(SpawnKind k, Vector3 point, float radius)
        {
            session.SendOp(session.NewOp(Msg.SpawnRemoveRadius).Byte((byte)k).Vec3(point).Float(radius));
        }

        internal void SendTableRemove(SpawnKind k, byte index)
        {
            session.SendOp(session.NewOp(Msg.SpawnTableRemove).Byte((byte)k).Byte(index));
            RefreshTableCache(k);
        }

        private void OnAdd(Packet p, PacketReader r)
        {
            var k = (SpawnKind)r.Byte();
            byte type = r.Byte();
            var point = r.Vec3();
            float angle = r.Float();
            bool alt = r.Bool();
            SpawnApi.Add(k, type, point, angle, alt);
        }

        private void OnRemoveExact(Packet p, PacketReader r)
        {
            var k = (SpawnKind)r.Byte();
            var s = SpawnApi.Find(k, r.Vec3(), 0.01f);
            if (s != null) SpawnApi.Remove(s);
        }

        private void OnRemoveRadius(Packet p, PacketReader r)
        {
            var k = (SpawnKind)r.Byte();
            var point = r.Vec3();
            float radius = r.Float();
            switch (k)
            {
                case SpawnKind.Item: LevelItems.removeSpawn(point, radius); break;
                case SpawnKind.Zombie: LevelZombies.removeSpawn(point, radius); break;
                case SpawnKind.Vehicle: LevelVehicles.removeSpawn(point, radius); break;
                case SpawnKind.Animal: LevelAnimals.removeSpawn(point, radius); break;
                case SpawnKind.Player: LevelPlayers.removeSpawn(point, radius); break;
            }
            Bum.Get<Features.SpawnTool>()?.OnRemoteSpawnsChanged();
        }

        private void OnTables(Packet p, PacketReader r)
        {
            var kind = SpawnTables.Apply(r.Bytes());
            RefreshTableCache(kind);
        }

        private void OnTableRemove(Packet p, PacketReader r)
        {
            var k = (SpawnKind)r.Byte();
            byte index = r.Byte();
            if (index >= SpawnApi.TableCount(k)) return;
            switch (k)
            {
                case SpawnKind.Item: { var prev = EditorSpawns.selectedItem; EditorSpawns.selectedItem = index; LevelItems.removeTable(); EditorSpawns.selectedItem = Adjust(prev, index); break; }
                case SpawnKind.Zombie: { var prev = EditorSpawns.selectedZombie; EditorSpawns.selectedZombie = index; LevelZombies.removeTable(); EditorSpawns.selectedZombie = Adjust(prev, index); break; }
                case SpawnKind.Vehicle: { var prev = EditorSpawns.selectedVehicle; EditorSpawns.selectedVehicle = index; LevelVehicles.removeTable(); EditorSpawns.selectedVehicle = Adjust(prev, index); break; }
                case SpawnKind.Animal: { var prev = EditorSpawns.selectedAnimal; EditorSpawns.selectedAnimal = index; LevelAnimals.removeTable(); EditorSpawns.selectedAnimal = Adjust(prev, index); break; }
            }
            SpawnTables.AfterTablesChanged(k);
            RefreshTableCache(k);
            Bum.Get<Features.SpawnTool>()?.OnRemoteSpawnsChanged();
        }

        private static byte Adjust(byte prev, byte removed)
        {
            if (prev == removed) return 0;
            return prev > removed ? (byte)(prev - 1) : prev;
        }

        // ---- Full state -------------------------------------------------------------------------

        public IEnumerable<byte[]> BuildFullState(CollabSession s)
        {
            foreach (var k in SpawnApi.AllKinds)
            {
                if (SpawnApi.HasTables(k))
                {
                    var t = SpawnTables.Serialize(k);
                    yield return s.NewOp(Msg.SpawnTables, t.Length + 16).Bytes(t).ToFrame();
                }
                var ms = new MemoryStream();
                var w = new BinaryWriter(ms);
                int n = 0;
                foreach (var sp in SpawnApi.Enumerate(k))
                {
                    w.Write(sp.Type); W(w, sp.Point); w.Write(sp.Angle); w.Write(sp.Alt);
                    n++;
                }
                w.Flush();
                var data = Compression.Deflate(ms.ToArray());
                yield return s.NewOp(Msg.SpawnFullState, data.Length + 16).Byte((byte)k).Int(n).Bytes(data).ToFrame();
            }
        }

        private void OnFullState(Packet p, PacketReader r)
        {
            var k = (SpawnKind)r.Byte();
            int n = r.Int();
            var br = new BinaryReader(new MemoryStream(Compression.Inflate(r.Bytes())));
            foreach (var s in new List<SpawnInfo>(SpawnApi.Enumerate(k))) SpawnApi.Remove(s);
            for (int i = 0; i < n; i++)
            {
                byte type = br.ReadByte();
                var point = RV(br);
                float angle = br.ReadSingle();
                bool alt = br.ReadBoolean();
                SpawnApi.Add(k, type, point, angle, alt);
            }
            Bum.Get<Features.SpawnTool>()?.OnRemoteSpawnsChanged();
            Gui.Success(k + " spawns resynced (" + n + ")");
        }
    }

    // ---- Hooks ---------------------------------------------------------------------------------

    [HarmonyPatch(typeof(LevelItems), nameof(LevelItems.addSpawn))]
    internal static class ItemAddSpawnPatch
    {
        static void Postfix(Vector3 point) { if (SpawnSync.ShouldSend) SpawnSync.Instance.SendVanillaAdd(SpawnKind.Item, point); }
    }

    [HarmonyPatch(typeof(LevelZombies), nameof(LevelZombies.addSpawn))]
    internal static class ZombieAddSpawnPatch
    {
        static void Postfix(Vector3 point) { if (SpawnSync.ShouldSend) SpawnSync.Instance.SendVanillaAdd(SpawnKind.Zombie, point); }
    }

    [HarmonyPatch(typeof(LevelVehicles), nameof(LevelVehicles.addSpawn))]
    internal static class VehicleAddSpawnPatch
    {
        static void Postfix(Vector3 point) { if (SpawnSync.ShouldSend) SpawnSync.Instance.SendVanillaAdd(SpawnKind.Vehicle, point); }
    }

    [HarmonyPatch(typeof(LevelAnimals), nameof(LevelAnimals.addSpawn))]
    internal static class AnimalAddSpawnPatch
    {
        static void Postfix(Vector3 point) { if (SpawnSync.ShouldSend) SpawnSync.Instance.SendVanillaAdd(SpawnKind.Animal, point); }
    }

    [HarmonyPatch(typeof(LevelPlayers), nameof(LevelPlayers.addSpawn))]
    internal static class PlayerAddSpawnPatch
    {
        static void Postfix(Vector3 point) { if (SpawnSync.ShouldSend) SpawnSync.Instance.SendVanillaAdd(SpawnKind.Player, point); }
    }

    [HarmonyPatch(typeof(LevelItems), nameof(LevelItems.removeSpawn))]
    internal static class ItemRemoveSpawnPatch
    {
        static void Prefix(Vector3 point, float radius) { if (SpawnSync.ShouldSend) SpawnSync.Instance.SendVanillaRemove(SpawnKind.Item, point, radius); }
    }

    [HarmonyPatch(typeof(LevelZombies), nameof(LevelZombies.removeSpawn))]
    internal static class ZombieRemoveSpawnPatch
    {
        static void Prefix(Vector3 point, float radius) { if (SpawnSync.ShouldSend) SpawnSync.Instance.SendVanillaRemove(SpawnKind.Zombie, point, radius); }
    }

    [HarmonyPatch(typeof(LevelVehicles), nameof(LevelVehicles.removeSpawn))]
    internal static class VehicleRemoveSpawnPatch
    {
        static void Prefix(Vector3 point, float radius) { if (SpawnSync.ShouldSend) SpawnSync.Instance.SendVanillaRemove(SpawnKind.Vehicle, point, radius); }
    }

    [HarmonyPatch(typeof(LevelAnimals), nameof(LevelAnimals.removeSpawn))]
    internal static class AnimalRemoveSpawnPatch
    {
        static void Prefix(Vector3 point, float radius) { if (SpawnSync.ShouldSend) SpawnSync.Instance.SendVanillaRemove(SpawnKind.Animal, point, radius); }
    }

    [HarmonyPatch(typeof(LevelPlayers), nameof(LevelPlayers.removeSpawn))]
    internal static class PlayerRemoveSpawnPatch
    {
        static void Prefix(Vector3 point, float radius) { if (SpawnSync.ShouldSend) SpawnSync.Instance.SendVanillaRemove(SpawnKind.Player, point, radius); }
    }

    [HarmonyPatch(typeof(LevelItems), nameof(LevelItems.removeTable))]
    internal static class ItemRemoveTablePatch
    {
        static void Prefix(out byte __state) => __state = EditorSpawns.selectedItem;
        static void Postfix(byte __state) { if (SpawnSync.ShouldSend) SpawnSync.Instance.SendTableRemove(SpawnKind.Item, __state); }
    }

    [HarmonyPatch(typeof(LevelZombies), nameof(LevelZombies.removeTable))]
    internal static class ZombieRemoveTablePatch
    {
        static void Prefix(out byte __state) => __state = EditorSpawns.selectedZombie;
        static void Postfix(byte __state) { if (SpawnSync.ShouldSend) SpawnSync.Instance.SendTableRemove(SpawnKind.Zombie, __state); }
    }

    [HarmonyPatch(typeof(LevelVehicles), nameof(LevelVehicles.removeTable))]
    internal static class VehicleRemoveTablePatch
    {
        static void Prefix(out byte __state) => __state = EditorSpawns.selectedVehicle;
        static void Postfix(byte __state) { if (SpawnSync.ShouldSend) SpawnSync.Instance.SendTableRemove(SpawnKind.Vehicle, __state); }
    }

    [HarmonyPatch(typeof(LevelAnimals), nameof(LevelAnimals.removeTable))]
    internal static class AnimalRemoveTablePatch
    {
        static void Prefix(out byte __state) => __state = EditorSpawns.selectedAnimal;
        static void Postfix(byte __state) { if (SpawnSync.ShouldSend) SpawnSync.Instance.SendTableRemove(SpawnKind.Animal, __state); }
    }
}
