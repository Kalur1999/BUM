using System;
using System.Collections.Generic;
using HarmonyLib;
using SDG.Framework.Devkit.Transactions;
using SDG.Unturned;
using UnityEngine;

namespace BetterUnturnedMaps.Core.Patches
{
    /// <summary>
    /// Undo history for objects. Vanilla keeps 256 single steps (one per object), so a big group came back in part,
    /// and forgets everything when you edit after an undo. Here a group is one step and there is no limit.
    /// </summary>
    internal static class ObjectHistory
    {
        private sealed class Entry
        {
            public IReun Op;
            public int Key;
        }

        private static readonly List<Entry> entries = new List<Entry>();
        private static int position; // entries before this index are done, the rest can be redone
        private static readonly Dictionary<int, int> keyOf = new Dictionary<int, int>();
        private static int nextKey;
        private static object vanillaArray;
        private static readonly AccessTools.FieldRef<IReun[]> vanillaRef =
            AccessTools.StaticFieldRefAccess<IReun[]>(AccessTools.Field(typeof(LevelObjects), "reun"));

        public static int UndoCount => position;

        private static Transform Model(IReun op) => (Transform)AccessTools.Field(op.GetType(), "model").GetValue(op);

        // Loading a map makes a new vanilla array.
        private static void ResetOnNewMap()
        {
            if (ReferenceEquals(vanillaArray, vanillaRef())) return;
            vanillaArray = vanillaRef();
            entries.Clear();
            keyOf.Clear();
            position = 0;
        }

        public static Transform Register(IReun op)
        {
            ResetOnNewMap();
            entries.RemoveRange(position, entries.Count - position);
            var before = Model(op);
            var result = op.redo();
            var model = before is null ? result : before;
            var e = new Entry { Op = op, Key = -1 };
            if (!(model is null))
            {
                int id = model.GetInstanceID();
                if (!keyOf.TryGetValue(id, out e.Key)) keyOf[id] = e.Key = nextKey++;
            }
            entries.Add(e);
            position = entries.Count;
            return result;
        }

        public static void Undo()
        {
            ResetOnNewMap();
            if (position == 0) return;
            int step = entries[position - 1].Op.step;
            while (position > 0 && entries[position - 1].Op.step == step) Run(entries[--position], false);
        }

        public static void Redo()
        {
            ResetOnNewMap();
            if (position >= entries.Count) return;
            int step = entries[position].Op.step;
            while (position < entries.Count && entries[position].Op.step == step) Run(entries[position++], true);
        }

        private static void Run(Entry e, bool redo)
        {
            try
            {
                var old = Model(e.Op);
                if (redo) e.Op.redo(); else e.Op.undo();
                var now = Model(e.Op);
                if (now == null || ReferenceEquals(old, now)) return;
                // The object was created again: point the other steps of the same object at the new one.
                keyOf[now.GetInstanceID()] = e.Key;
                foreach (var other in entries)
                    if (other.Key == e.Key) AccessTools.Field(other.Op.GetType(), "model").SetValue(other.Op, now);
            }
            catch (Exception ex)
            {
                Log.Exception(ex, "Undo step");
            }
        }
    }

    [HarmonyPatch(typeof(LevelObjects), nameof(LevelObjects.register))]
    internal static class ObjectRegisterPatch
    {
        static bool Prefix(IReun newReun, ref Transform __result)
        {
            __result = ObjectHistory.Register(newReun);
            return false;
        }
    }

    [HarmonyPatch(typeof(LevelObjects), nameof(LevelObjects.undo))]
    internal static class ObjectUndoPatch
    {
        static bool Prefix() { ObjectHistory.Undo(); return false; }
    }

    [HarmonyPatch(typeof(LevelObjects), nameof(LevelObjects.redo))]
    internal static class ObjectRedoPatch
    {
        static bool Prefix() { ObjectHistory.Redo(); return false; }
    }

    /// <summary>Terrain, foliage settings and volumes: vanilla keeps 25 steps. Each terrain step holds a copy of its tiles, so this one stays limited.</summary>
    [HarmonyPatch(typeof(DevkitTransactionManager), "pushUndo")]
    internal static class DevkitHistoryPatch
    {
        static void Prefix() { if (DevkitTransactionManager.historyLength < 300) DevkitTransactionManager.historyLength = 300; }
    }
}
