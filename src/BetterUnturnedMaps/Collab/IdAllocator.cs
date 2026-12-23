using System;
using BetterUnturnedMaps.Collab.Net;
using BetterUnturnedMaps.Core;
using HarmonyLib;
using SDG.Framework.Devkit;
using SDG.Unturned;

namespace BetterUnturnedMaps.Collab
{
    public enum IdKind : byte
    {
        Object = 0,
        Devkit = 1,
    }

    /// <summary>
    /// Instance IDs of level objects and devkit items must be unique map-wide. While a session runs, every peer
    /// allocates from host-granted blocks so two people placing things at the same time never collide.
    /// </summary>
    public static class IdAllocator
    {
        public const uint ObjectBlockSize = 4000;
        public const uint DevkitBlockSize = 500;

        private sealed class Block
        {
            public uint Next, End; // [Next, End)
            public uint PendingNext, PendingEnd; // prefetched block
            public bool Requested;
            public uint Remaining => End > Next ? End - Next : 0;
        }

        private static readonly Block[] blocks = { new Block(), new Block() };

        /// <summary>Host only: next unallocated id for each kind.</summary>
        private static readonly uint[] hostNext = new uint[2];

        /// <summary>Highest "next" value we know of (used when saving so vanilla counters never go backwards).</summary>
        private static readonly uint[] globalHighWater = new uint[2];

        /// <summary>When non-zero, the next vanilla generateUniqueInstanceID returns this (used to apply remote adds).</summary>
        public static uint ForcedObjectId;

        public static uint ForcedDevkitId;

        private static readonly AccessTools.FieldRef<uint> objectCounter =
            AccessTools.StaticFieldRefAccess<uint>(AccessTools.Field(typeof(LevelObjects), "availableInstanceID"));

        private static readonly AccessTools.FieldRef<uint> devkitCounter =
            AccessTools.StaticFieldRefAccess<uint>(AccessTools.Field(typeof(LevelHierarchy), "availableInstanceID"));

        public static bool Active => CollabSession.Instance != null && CollabSession.Instance.IsLive;

        public static void Reset()
        {
            foreach (var b in blocks)
            {
                b.Next = b.End = b.PendingNext = b.PendingEnd = 0;
                b.Requested = false;
            }
        }

        /// <summary>Host: compute starting points from the loaded map.</summary>
        public static void HostInit()
        {
            Reset();
            uint objMax = objectCounter();
            foreach (var o in EditorApi.AllObjects())
                if (o.instanceID >= objMax) objMax = o.instanceID + 1;
            uint dkMax = devkitCounter();
            foreach (var i in EditorApi.DevkitItems())
                if (i.instanceID >= dkMax) dkMax = i.instanceID + 1;
            hostNext[0] = RoundUp(objMax + 16, 1000);
            hostNext[1] = RoundUp(dkMax + 16, 100);
            globalHighWater[0] = hostNext[0];
            globalHighWater[1] = hostNext[1];
            // Host grants itself blocks directly.
            for (int k = 0; k < 2; k++)
            {
                HostGrant((IdKind)k, out var start, out var count);
                AcceptGrant((IdKind)k, start, count, hostNext[k]);
            }
        }

        private static uint RoundUp(uint v, uint step) => (v + step - 1) / step * step;

        public static void HostGrant(IdKind kind, out uint start, out uint count)
        {
            int k = (int)kind;
            count = kind == IdKind.Object ? ObjectBlockSize : DevkitBlockSize;
            start = hostNext[k];
            hostNext[k] += count;
            globalHighWater[k] = Math.Max(globalHighWater[k], hostNext[k]);
        }

        public static uint HostNext(IdKind kind) => hostNext[(int)kind];

        public static void AcceptGrant(IdKind kind, uint start, uint count, uint globalNext)
        {
            var b = blocks[(int)kind];
            globalHighWater[(int)kind] = Math.Max(globalHighWater[(int)kind], globalNext);
            if (b.Remaining == 0)
            {
                b.Next = start;
                b.End = start + count;
            }
            else
            {
                b.PendingNext = start;
                b.PendingEnd = start + count;
            }
            b.Requested = false;
        }

        public static uint Next(IdKind kind)
        {
            var b = blocks[(int)kind];
            if (b.Remaining == 0 && b.PendingEnd > b.PendingNext)
            {
                b.Next = b.PendingNext;
                b.End = b.PendingEnd;
                b.PendingNext = b.PendingEnd = 0;
            }
            if (b.Remaining == 0)
            {
                // Emergency: no block. Fall back to a high, per-peer region so we stay unique even if the
                // host is unreachable. (Devkit ids must stay under 2^30 for net ids.)
                short self = CollabSession.Instance?.SelfId ?? 0;
                uint baseId = kind == IdKind.Object ? 600_000_000u : 900_000_000u;
                b.Next = baseId + (uint)self * 1_000_000u + (uint)(DateTime.UtcNow.Ticks % 900_000);
                b.End = b.Next + 1000;
                Log.Warn("ID block exhausted for " + kind + ", using emergency range " + b.Next);
            }
            uint id = b.Next++;
            uint blockSize = kind == IdKind.Object ? ObjectBlockSize : DevkitBlockSize;
            if (!b.Requested && b.PendingEnd == 0 && b.Remaining < blockSize / 4)
            {
                b.Requested = true;
                CollabSession.Instance?.RequestIdBlock(kind);
            }
            return id;
        }

        /// <summary>Bump vanilla counters so ids handed out after the session (or saved) never collide.</summary>
        public static void SyncVanillaCounters()
        {
            try
            {
                uint objMax = Math.Max(objectCounter(), globalHighWater[0]);
                foreach (var o in EditorApi.AllObjects())
                    if (o.instanceID >= objMax) objMax = o.instanceID + 1;
                objectCounter() = objMax;

                uint dkMax = Math.Max(devkitCounter(), globalHighWater[1]);
                foreach (var i in EditorApi.DevkitItems())
                    if (i.instanceID >= dkMax) dkMax = i.instanceID + 1;
                devkitCounter() = dkMax;
            }
            catch (Exception e)
            {
                Log.Exception(e, "SyncVanillaCounters");
            }
        }
    }

    [HarmonyPatch(typeof(LevelObjects), "generateUniqueInstanceID")]
    internal static class ObjectIdPatch
    {
        public static bool Prefix(ref uint __result)
        {
            if (IdAllocator.ForcedObjectId != 0)
            {
                __result = IdAllocator.ForcedObjectId;
                IdAllocator.ForcedObjectId = 0;
                return false;
            }
            if (IdAllocator.Active)
            {
                __result = IdAllocator.Next(IdKind.Object);
                return false;
            }
            return true;
        }
    }

    [HarmonyPatch(typeof(LevelHierarchy), nameof(LevelHierarchy.generateUniqueInstanceID))]
    internal static class DevkitIdPatch
    {
        public static bool Prefix(ref uint __result)
        {
            if (IdAllocator.ForcedDevkitId != 0)
            {
                __result = IdAllocator.ForcedDevkitId;
                IdAllocator.ForcedDevkitId = 0;
                return false;
            }
            if (IdAllocator.Active)
            {
                __result = IdAllocator.Next(IdKind.Devkit);
                return false;
            }
            return true;
        }
    }

    [HarmonyPatch(typeof(LevelObjects), nameof(LevelObjects.save))]
    internal static class ObjectsSavePatch
    {
        public static void Prefix() => IdAllocator.SyncVanillaCounters();
    }

    [HarmonyPatch(typeof(LevelHierarchy), nameof(LevelHierarchy.save))]
    internal static class HierarchySavePatch
    {
        public static void Prefix() => IdAllocator.SyncVanillaCounters();
    }
}
