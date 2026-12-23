using System;
using System.Globalization;
using HarmonyLib;
using SDG.Unturned;

namespace BetterUnturnedMaps.Core.Patches
{
    /// <summary>
    /// Dev/testing only: "-BumSimulateMissingWorkshop=&lt;id&gt;" makes this game treat objects from that Workshop
    /// item as missing (placeholders), so the Assets download/refresh flow can be tested with one Steam account.
    /// </summary>
    [HarmonyPatch(typeof(LevelObject), "LoadAsset")]
    internal static class SimulateMissingPatch
    {
        public static ulong HiddenWorkshopId;

        private static readonly AccessTools.FieldRef<LevelObject, ObjectAsset> assetRef =
            AccessTools.FieldRefAccess<LevelObject, ObjectAsset>("_asset");

        private static bool Prepare()
        {
            foreach (var a in Environment.GetCommandLineArgs())
                if (a.StartsWith("-BumSimulateMissingWorkshop=", StringComparison.OrdinalIgnoreCase))
                    ulong.TryParse(a.Substring(28), NumberStyles.Integer, CultureInfo.InvariantCulture, out HiddenWorkshopId);
            if (HiddenWorkshopId != 0) Log.Warn("DEV: pretending Workshop item " + HiddenWorkshopId + " is not installed");
            return HiddenWorkshopId != 0;
        }

        private static void Postfix(LevelObject __instance)
        {
            if (HiddenWorkshopId == 0) return;
            var a = assetRef(__instance);
            if (a != null && AssetScanner.WorkshopOf(a) == HiddenWorkshopId) assetRef(__instance) = null;
        }

        public static bool Hides(Asset a) => HiddenWorkshopId != 0 && a != null && AssetScanner.WorkshopOf(a) == HiddenWorkshopId;
    }
}
