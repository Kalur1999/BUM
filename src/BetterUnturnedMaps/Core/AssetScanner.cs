using System;
using System.Collections.Generic;
using System.Globalization;
using HarmonyLib;
using SDG.Framework.Foliage;
using SDG.Unturned;
using UnityEngine;

namespace BetterUnturnedMaps.Core
{
    /// <summary>
    /// Lists every asset the open map refers to (objects, barricades, terrain materials, foliage, roads, spawn
    /// tables), whether it is installed here, and which Workshop item it came from.
    /// Keys: "g:&lt;guid&gt;" for GUID references, "i:&lt;TYPE&gt;:&lt;id&gt;" for legacy numeric ids.
    /// </summary>
    public static class AssetScanner
    {
        public sealed class Ref
        {
            public string Key;
            public string What;
            public int Uses;
            public Asset Asset;
            public bool Missing => Asset == null;
        }

        private static readonly AccessTools.FieldRef<Asset, AssetOrigin> originRef =
            AccessTools.FieldRefAccess<Asset, AssetOrigin>("origin");

        public static string GuidKey(Guid g) => "g:" + g.ToString("N");
        public static string IdKey(EAssetType t, ushort id) => "i:" + t + ":" + id.ToString(CultureInfo.InvariantCulture);

        public static AssetOrigin OriginOf(Asset a)
        {
            if (a == null) return null;
            try { return originRef(a); }
            catch { return null; }
        }

        public static ulong WorkshopOf(Asset a)
        {
            var o = OriginOf(a);
            if (o == null) return 0;
            // Dev/testing: "-BumSimulateWorkshopOrigin=<origin name part>:<id>" pretends an origin is a Workshop item.
            if (simOriginId != 0 && o.name != null && o.name.IndexOf(simOriginName, StringComparison.OrdinalIgnoreCase) >= 0) return simOriginId;
            return o.workshopFileId;
        }

        private static readonly string simOriginName;
        private static readonly ulong simOriginId;

        static AssetScanner()
        {
            foreach (var arg in Environment.GetCommandLineArgs())
            {
                if (!arg.StartsWith("-BumSimulateWorkshopOrigin=", StringComparison.OrdinalIgnoreCase)) continue;
                var v = arg.Substring(27);
                int c = v.LastIndexOf(':');
                if (c > 0 && ulong.TryParse(v.Substring(c + 1), out var id))
                {
                    simOriginName = v.Substring(0, c);
                    simOriginId = id;
                }
            }
        }

        public static string OriginName(Asset a) => OriginOf(a)?.name ?? "?";

        public static string NameOf(Asset a)
        {
            switch (a)
            {
                case null: return "?";
                case ObjectAsset o: return o.objectName ?? o.name;
                case ItemAsset i: return i.itemName ?? i.name;
                case VehicleAsset v: return v.vehicleName ?? v.name;
                case AnimalAsset an: return an.animalName ?? an.name;
                default: return a.FriendlyName ?? a.name;
            }
        }

        private static void Add(Dictionary<string, Ref> refs, string key, string what, Func<Asset> resolve, int uses = 1)
        {
            if (refs.TryGetValue(key, out var r))
            {
                r.Uses += uses;
                return;
            }
            Asset a = null;
            try { a = resolve(); }
            catch { }
            if (Patches.SimulateMissingPatch.Hides(a)) a = null;
            refs[key] = new Ref { Key = key, What = what, Uses = uses, Asset = a };
        }

        public static Dictionary<string, Ref> ScanMap()
        {
            var refs = new Dictionary<string, Ref>();

            // Count per asset first: maps have tens of thousands of objects but only a few hundred kinds.
            var objects = new Dictionary<(Guid, ushort), (LevelObject first, int uses)>();
            foreach (var lo in EditorApi.AllObjects())
            {
                var k = (lo.GUID, lo.GUID != Guid.Empty ? (ushort)0 : lo.id);
                objects[k] = objects.TryGetValue(k, out var o) ? (o.first, o.uses + 1) : (lo, 1);
            }
            foreach (var (lo, uses) in objects.Values)
            {
                if (lo.GUID != Guid.Empty) Add(refs, GuidKey(lo.GUID), "object", () => lo.asset ?? Assets.find(lo.GUID), uses);
                else Add(refs, IdKey(EAssetType.OBJECT, lo.id), "object", () => lo.asset ?? Assets.find(EAssetType.OBJECT, lo.id), uses);
            }

            foreach (var b in EditorApi.AllBuildables())
                Add(refs, IdKey(EAssetType.ITEM, b.id), "barricade/structure", () => b.asset ?? Assets.find(EAssetType.ITEM, b.id));

            var guids = new Dictionary<Guid, int>();
            void Count(Guid g)
            {
                if (g == Guid.Empty) return;
                guids.TryGetValue(g, out int n);
                guids[g] = n + 1;
            }
            void AddCounted(string what)
            {
                foreach (var kv in guids) Add(refs, GuidKey(kv.Key), what, () => Assets.find(kv.Key), kv.Value);
                guids.Clear();
            }

            if (TerrainApi.Tiles != null)
                foreach (var kv in TerrainApi.Tiles)
                    for (int l = 0; l < TerrainApi.Layers; l++)
                        Count(kv.Value.materials[l].GUID);
            AddCounted("terrain material");

            try
            {
                var tiles = EditorApi.FoliageTiles;
                if (tiles != null)
                    foreach (var t in tiles.Values)
                    {
                        if (t?.instances == null) continue;
                        foreach (var key in t.instances.Keys) Count(key.GUID);
                    }
            }
            catch (Exception e)
            {
                Log.Warn("Foliage scan: " + e.Message);
            }
            AddCounted("foliage");

            var roads = Collab.Sync.RoadSync.Roads;
            if (roads != null)
                foreach (var r in roads)
                {
                    var g = r.RoadAssetRef.Guid;
                    if (g != Guid.Empty) Add(refs, GuidKey(g), "road", () => Assets.find(g));
                }

            if (LevelItems.tables != null)
                foreach (var t in LevelItems.tables)
                {
                    if (t.tableID != 0) Add(refs, IdKey(EAssetType.SPAWN, t.tableID), "spawn table", () => Assets.find(EAssetType.SPAWN, t.tableID));
                    foreach (var tier in t.tiers)
                        foreach (var s in tier.table)
                            Add(refs, IdKey(EAssetType.ITEM, s.item), "item spawn table", () => Assets.find(EAssetType.ITEM, s.item));
                }
            if (LevelVehicles.tables != null)
                foreach (var t in LevelVehicles.tables)
                    foreach (var tier in t.tiers)
                        foreach (var s in tier.table)
                            Add(refs, IdKey(EAssetType.VEHICLE, s.vehicle), "vehicle spawn table", () => Assets.find(EAssetType.VEHICLE, s.vehicle));
            if (LevelAnimals.tables != null)
                foreach (var t in LevelAnimals.tables)
                    foreach (var tier in t.tiers)
                        foreach (var s in tier.table)
                            Add(refs, IdKey(EAssetType.ANIMAL, s.animal), "animal spawn table", () => Assets.find(EAssetType.ANIMAL, s.animal));
            if (LevelZombies.tables != null)
                foreach (var t in LevelZombies.tables)
                    foreach (var slot in t.slots)
                        foreach (var c in slot.table)
                            Add(refs, IdKey(EAssetType.ITEM, c.item), "zombie clothing", () => Assets.find(EAssetType.ITEM, c.item));

            return refs;
        }
    }
}
