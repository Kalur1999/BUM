using System;
using System.Collections.Generic;
using System.Linq;
using BetterUnturnedMaps.Core;
using BetterUnturnedMaps.UI;
using SDG.Unturned;
using UnityEngine;

namespace BetterUnturnedMaps.Features
{
    /// <summary>Fill spawn tables by picking from pictures instead of typing ids.</summary>
    public sealed class LootFeature : Feature
    {
        public override string Id => "loot";
        public override string Title => "Spawn tables";
        public override string About => "Fill spawn tables by clicking pictures";
        public override string Icon => "box";
        public override bool EditsMap => true;
        public override Vector2 DefaultWindowSize => new Vector2(440, 660);

        private static readonly SpawnKind[] Kinds = { SpawnKind.Item, SpawnKind.Vehicle, SpawnKind.Animal };
        private int kind, table, tier;
        private Vector2 tableScroll, entryScroll;
        private readonly AssetPicker[] pickers =
        {
            new AssetPicker("loot_items", () => AssetPicker.Of<ItemAsset>().Where(a => a.id != 0)),
            new AssetPicker("loot_vehicles", () => AssetPicker.Of<VehicleAsset>().Where(a => a.id != 0)),
            new AssetPicker("loot_animals", () => AssetPicker.Of<AnimalAsset>().Where(a => a.id != 0)),
        };

        public override void OnEditorLoaded()
        {
            table = tier = 0;
            foreach (var p in pickers) p.Reload();
        }

        /// <summary>The three kinds of table have the same shape but no shared type.</summary>
        private sealed class Tier
        {
            public string Name;
            public float Chance;
            public List<ushort> Ids;
        }

        private static List<Tier> TiersOf(SpawnKind k, int t)
        {
            switch (k)
            {
                case SpawnKind.Item: return LevelItems.tables[t].tiers.Select(x => new Tier { Name = x.name, Chance = x.chance, Ids = x.table.Select(s => s.item).ToList() }).ToList();
                case SpawnKind.Vehicle: return LevelVehicles.tables[t].tiers.Select(x => new Tier { Name = x.name, Chance = x.chance, Ids = x.table.Select(s => s.vehicle).ToList() }).ToList();
                default: return LevelAnimals.tables[t].tiers.Select(x => new Tier { Name = x.name, Chance = x.chance, Ids = x.table.Select(s => s.animal).ToList() }).ToList();
            }
        }

        public static void Add(SpawnKind k, int t, int tier, ushort id)
        {
            switch (k)
            {
                case SpawnKind.Item: LevelItems.tables[t].addItem((byte)tier, id); break;
                case SpawnKind.Vehicle: LevelVehicles.tables[t].addVehicle((byte)tier, id); break;
                default: LevelAnimals.tables[t].addAnimal((byte)tier, id); break;
            }
            Changed(k);
        }

        public static void Remove(SpawnKind k, int t, int tier, int index)
        {
            switch (k)
            {
                case SpawnKind.Item: LevelItems.tables[t].removeItem((byte)tier, (byte)index); break;
                case SpawnKind.Vehicle: LevelVehicles.tables[t].removeVehicle((byte)tier, (byte)index); break;
                default: LevelAnimals.tables[t].removeAnimal((byte)tier, (byte)index); break;
            }
            Changed(k);
        }

        private static void SetChance(SpawnKind k, int t, int tier, float chance)
        {
            switch (k)
            {
                case SpawnKind.Item: LevelItems.tables[t].updateChance(tier, chance); break;
                case SpawnKind.Vehicle: LevelVehicles.tables[t].updateChance(tier, chance); break;
                default: LevelAnimals.tables[t].updateChance(tier, chance); break;
            }
            Changed(k);
        }

        private static void AddTier(SpawnKind k, int t, string name)
        {
            switch (k)
            {
                case SpawnKind.Item: LevelItems.tables[t].addTier(name); break;
                case SpawnKind.Vehicle: LevelVehicles.tables[t].addTier(name); break;
                default: LevelAnimals.tables[t].addTier(name); break;
            }
            Changed(k);
        }

        // Co-op notices changed tables by itself.
        private static void Changed(SpawnKind k)
        {
            SpawnTables.AfterTablesChanged(k);
            SDG.Framework.Devkit.LevelHierarchy.MarkDirty();
        }

        private static Asset Find(SpawnKind k, ushort id) => Assets.find(k == SpawnKind.Item ? EAssetType.ITEM : k == SpawnKind.Vehicle ? EAssetType.VEHICLE : EAssetType.ANIMAL, id);

        public override void DrawWindow()
        {
            int now = Gui.Segment(kind, new[] { "Items", "Vehicles", "Animals" });
            if (now != kind)
            {
                kind = now;
                table = tier = 0;
            }
            var k = Kinds[kind];
            int count = SpawnApi.TableCount(k);
            if (count == 0)
            {
                Gui.Hint("No tables yet. Make one in the vanilla Spawns tab first.");
                return;
            }
            table = Mathf.Clamp(table, 0, count - 1);
            tableScroll = GUILayout.BeginScrollView(tableScroll, GUILayout.Height(110));
            for (int i = 0; i < count; i++)
                if (GUILayout.Button(Gui.Plain(SpawnApi.TableName(k, i)), i == table ? Theme.SegmentOn : Theme.Segment))
                {
                    table = i;
                    tier = 0;
                }
            GUILayout.EndScrollView();

            var tiers = TiersOf(k, table);
            if (tiers.Count == 0)
            {
                Gui.Hint("This table has no groups. Spawns with it stay empty until you add one, unless it uses a spawn asset.");
                if (GUILayout.Button(L.T("Add a group"))) AddTier(k, table, "New");
                return;
            }
            tier = Mathf.Clamp(tier, 0, tiers.Count - 1);
            for (int i = 0; i < tiers.Count; i += 3)
            {
                GUILayout.BeginHorizontal();
                for (int j = i; j < Mathf.Min(i + 3, tiers.Count); j++)
                    if (GUILayout.Button(Gui.Plain(tiers[j].Name) + " " + (tiers[j].Chance * 100f).ToString("0.#") + "%", j == tier ? Theme.SegmentOn : Theme.Segment)) tier = j;
                GUILayout.EndHorizontal();
            }
            var t = tiers[tier];
            float chance = Gui.Slider("Chance, %", t.Chance * 100f, 0f, 100f, "0.#") / 100f;
            if (Mathf.Abs(chance - t.Chance) > 0.0005f) SetChance(k, table, tier, chance);
            entryScroll = GUILayout.BeginScrollView(entryScroll, GUILayout.Height(150));
            for (int i = 0; i < t.Ids.Count; i++)
            {
                var r = GUILayoutUtility.GetRect(100, 38, GUILayout.ExpandWidth(true));
                AssetPicker.Row(new Rect(r.x, r.y, r.width - 60, 35), Find(k, t.Ids[i]), false);
                if (GUI.Button(new Rect(r.xMax - 54, r.y, 50, 35), L.T("Del")))
                {
                    Remove(k, table, tier, i);
                    break;
                }
            }
            GUILayout.EndScrollView();
            Gui.Section("Click to add");
            var picked = pickers[kind].Draw(200);
            if (picked == null) return;
            if (t.Ids.Contains(picked.id)) Gui.Toast(L.T("It is already in this group"));
            else Add(k, table, tier, picked.id);
        }
    }
}
