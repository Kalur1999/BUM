using System;
using System.Collections.Generic;
using System.IO;
using HarmonyLib;
using SDG.Unturned;
using UnityEngine;

namespace BetterUnturnedMaps.Core
{
    /// <summary>Binary snapshot of a spawn kind's tables (used for sync and for copying tables between maps).</summary>
    public static class SpawnTables
    {
        private static readonly AccessTools.FieldRef<int> zombieNextUid =
            AccessTools.StaticFieldRefAccess<int>(AccessTools.Field(typeof(LevelZombies), "nextTableUniqueId"));

        private static readonly System.Reflection.MethodInfo generateUid = AccessTools.Method(typeof(LevelZombies), "GenerateTableUniqueId");

        private static void W(BinaryWriter w, Color c)
        {
            w.Write(c.r); w.Write(c.g); w.Write(c.b); w.Write(c.a);
        }

        private static Color RC(BinaryReader r) => new Color(r.ReadSingle(), r.ReadSingle(), r.ReadSingle(), r.ReadSingle());

        public static byte[] Serialize(SpawnKind kind)
        {
            using (var ms = new MemoryStream())
            using (var w = new BinaryWriter(ms))
            {
                w.Write((byte)kind);
                switch (kind)
                {
                    case SpawnKind.Item:
                        w.Write(LevelItems.tables.Count);
                        foreach (var t in LevelItems.tables)
                        {
                            W(w, t.color); w.Write(t.name ?? ""); w.Write(t.tableID);
                            w.Write(t.tiers.Count);
                            foreach (var tier in t.tiers)
                            {
                                w.Write(tier.name ?? ""); w.Write(tier.chance); w.Write(tier.table.Count);
                                foreach (var s in tier.table) w.Write(s.item);
                            }
                        }
                        break;
                    case SpawnKind.Vehicle:
                        w.Write(LevelVehicles.tables.Count);
                        foreach (var t in LevelVehicles.tables)
                        {
                            W(w, t.color); w.Write(t.name ?? ""); w.Write(t.tableID);
                            w.Write(t.tiers.Count);
                            foreach (var tier in t.tiers)
                            {
                                w.Write(tier.name ?? ""); w.Write(tier.chance); w.Write(tier.table.Count);
                                foreach (var s in tier.table) w.Write(s.vehicle);
                            }
                        }
                        break;
                    case SpawnKind.Animal:
                        w.Write(LevelAnimals.tables.Count);
                        foreach (var t in LevelAnimals.tables)
                        {
                            W(w, t.color); w.Write(t.name ?? ""); w.Write(t.tableID);
                            w.Write(t.tiers.Count);
                            foreach (var tier in t.tiers)
                            {
                                w.Write(tier.name ?? ""); w.Write(tier.chance); w.Write(tier.table.Count);
                                foreach (var s in tier.table) w.Write(s.animal);
                            }
                        }
                        break;
                    case SpawnKind.Zombie:
                        w.Write(zombieNextUid());
                        w.Write(LevelZombies.tables.Count);
                        foreach (var t in LevelZombies.tables)
                        {
                            w.Write(t.tableUniqueId); W(w, t.color); w.Write(t.name ?? ""); w.Write(t.isMega);
                            w.Write(t.health); w.Write(t.damage); w.Write(t.lootIndex); w.Write(t.lootID);
                            w.Write(t.xp); w.Write(t.regen); w.Write(t.difficultyGUID ?? "");
                            w.Write(t.slots.Length);
                            foreach (var slot in t.slots)
                            {
                                w.Write(slot.chance); w.Write(slot.table.Count);
                                foreach (var c in slot.table) w.Write(c.item);
                            }
                        }
                        break;
                    default:
                        return Array.Empty<byte>();
                }
                w.Flush();
                return ms.ToArray();
            }
        }

        /// <summary>Append tables from a snapshot (e.g. exported from another map) to the current list.</summary>
        public static int Append(byte[] data)
        {
            var kind = PeekKind(data);
            var before = Serialize(kind);
            Apply(data, keepZombieUids: false);
            var imported = CopyOf(CurrentTables(kind));
            Apply(before);
            var list = CurrentTables(kind);
            int added = 0;
            foreach (var t in imported)
            {
                if (list.Count >= 255) break;
                list.Add(t);
                added++;
            }
            AfterTablesChanged(kind);
            return added;
        }

        public static SpawnKind PeekKind(byte[] data) => (SpawnKind)data[0];

        public static System.Collections.IList CurrentTables(SpawnKind kind)
        {
            switch (kind)
            {
                case SpawnKind.Item: return LevelItems.tables;
                case SpawnKind.Zombie: return LevelZombies.tables;
                case SpawnKind.Vehicle: return LevelVehicles.tables;
                case SpawnKind.Animal: return LevelAnimals.tables;
            }
            return new List<object>();
        }

        /// <summary>Returns a copy of the table objects (used by Append to stash imported tables).</summary>
        private static System.Collections.IList CopyOf(System.Collections.IList l)
        {
            var copy = new List<object>();
            foreach (var o in l) copy.Add(o);
            return copy;
        }

        /// <summary>Replace the kind's tables with the snapshot. Spawns keep their table indices.</summary>
        public static SpawnKind Apply(byte[] data, bool keepZombieUids = true)
        {
            using (var r = new BinaryReader(new MemoryStream(data)))
            {
                var kind = (SpawnKind)r.ReadByte();
                switch (kind)
                {
                    case SpawnKind.Item:
                    {
                        int n = r.ReadInt32();
                        var list = new List<ItemTable>(n);
                        for (int i = 0; i < n; i++)
                        {
                            var color = RC(r); string name = r.ReadString(); ushort id = r.ReadUInt16();
                            int tc = r.ReadInt32();
                            var tiers = new List<ItemTier>(tc);
                            for (int k = 0; k < tc; k++)
                            {
                                string tn = r.ReadString(); float ch = r.ReadSingle(); int sc = r.ReadInt32();
                                var spawns = new List<ItemSpawn>(sc);
                                for (int s = 0; s < sc; s++) spawns.Add(new ItemSpawn(r.ReadUInt16()));
                                tiers.Add(new ItemTier(spawns, tn, ch));
                            }
                            list.Add(new ItemTable(tiers, color, name, id));
                        }
                        LevelItems.tables.Clear();
                        LevelItems.tables.AddRange(list);
                        if (EditorSpawns.selectedItem >= list.Count) EditorSpawns.selectedItem = 0;
                        break;
                    }
                    case SpawnKind.Vehicle:
                    {
                        int n = r.ReadInt32();
                        var list = new List<VehicleTable>(n);
                        for (int i = 0; i < n; i++)
                        {
                            var color = RC(r); string name = r.ReadString(); ushort id = r.ReadUInt16();
                            int tc = r.ReadInt32();
                            var tiers = new List<VehicleTier>(tc);
                            for (int k = 0; k < tc; k++)
                            {
                                string tn = r.ReadString(); float ch = r.ReadSingle(); int sc = r.ReadInt32();
                                var spawns = new List<VehicleSpawn>(sc);
                                for (int s = 0; s < sc; s++) spawns.Add(new VehicleSpawn(r.ReadUInt16()));
                                tiers.Add(new VehicleTier(spawns, tn, ch));
                            }
                            list.Add(new VehicleTable(tiers, color, name, id));
                        }
                        LevelVehicles.tables.Clear();
                        LevelVehicles.tables.AddRange(list);
                        if (EditorSpawns.selectedVehicle >= list.Count) EditorSpawns.selectedVehicle = 0;
                        break;
                    }
                    case SpawnKind.Animal:
                    {
                        int n = r.ReadInt32();
                        var list = new List<AnimalTable>(n);
                        for (int i = 0; i < n; i++)
                        {
                            var color = RC(r); string name = r.ReadString(); ushort id = r.ReadUInt16();
                            int tc = r.ReadInt32();
                            var tiers = new List<AnimalTier>(tc);
                            for (int k = 0; k < tc; k++)
                            {
                                string tn = r.ReadString(); float ch = r.ReadSingle(); int sc = r.ReadInt32();
                                var spawns = new List<AnimalSpawn>(sc);
                                for (int s = 0; s < sc; s++) spawns.Add(new AnimalSpawn(r.ReadUInt16()));
                                tiers.Add(new AnimalTier(spawns, tn, ch));
                            }
                            list.Add(new AnimalTable(tiers, color, name, id));
                        }
                        LevelAnimals.tables.Clear();
                        LevelAnimals.tables.AddRange(list);
                        if (EditorSpawns.selectedAnimal >= list.Count) EditorSpawns.selectedAnimal = 0;
                        break;
                    }
                    case SpawnKind.Zombie:
                    {
                        int nextUid = r.ReadInt32();
                        int n = r.ReadInt32();
                        var list = new List<ZombieTable>(n);
                        for (int i = 0; i < n; i++)
                        {
                            int uid = r.ReadInt32(); var color = RC(r); string name = r.ReadString(); bool mega = r.ReadBoolean();
                            ushort health = r.ReadUInt16(); byte damage = r.ReadByte(); byte lootIndex = r.ReadByte(); ushort lootId = r.ReadUInt16();
                            uint xp = r.ReadUInt32(); float regen = r.ReadSingle(); string diff = r.ReadString();
                            int sc = r.ReadInt32();
                            var slots = new ZombieSlot[sc];
                            for (int k = 0; k < sc; k++)
                            {
                                float ch = r.ReadSingle(); int cc = r.ReadInt32();
                                var cloth = new List<ZombieCloth>(cc);
                                for (int c = 0; c < cc; c++) cloth.Add(new ZombieCloth(r.ReadUInt16()));
                                slots[k] = new ZombieSlot(ch, cloth);
                            }
                            if (!keepZombieUids) uid = (int)generateUid.Invoke(null, null);
                            list.Add(new ZombieTable(slots, color, name, mega, health, damage, lootIndex, lootId, xp, regen, diff, uid));
                        }
                        LevelZombies.tables.Clear();
                        LevelZombies.tables.AddRange(list);
                        if (keepZombieUids) zombieNextUid() = Math.Max(zombieNextUid(), nextUid);
                        if (EditorSpawns.selectedZombie >= list.Count) EditorSpawns.selectedZombie = 0;
                        break;
                    }
                }
                AfterTablesChanged(kind);
                return kind;
            }
        }

        /// <summary>Refresh vanilla spawn UI lists and marker colours.</summary>
        public static void AfterTablesChanged(SpawnKind kind)
        {
            try
            {
                switch (kind)
                {
                    case SpawnKind.Item: EditorSpawnsItemsUI.updateTables(); EditorSpawnsItemsUI.updateSelection(); break;
                    case SpawnKind.Zombie: EditorSpawnsZombiesUI.updateTables(); EditorSpawnsZombiesUI.updateSelection(); break;
                    case SpawnKind.Vehicle: EditorSpawnsVehiclesUI.updateTables(); EditorSpawnsVehiclesUI.updateSelection(); break;
                    case SpawnKind.Animal: EditorSpawnsAnimalsUI.updateTables(); EditorSpawnsAnimalsUI.updateSelection(); break;
                }
            }
            catch (Exception e)
            {
                Log.Warn("Spawn UI refresh failed (" + kind + "): " + e.Message);
            }
            SpawnApi.RefreshColors(kind);
        }
    }
}
