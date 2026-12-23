using System.Collections.Generic;
using System.Reflection;
using BetterUnturnedMaps.Collab;
using HarmonyLib;
using SDG.Framework.Devkit.Transactions;
using SDG.Framework.Foliage;
using SDG.Unturned;

namespace BetterUnturnedMaps.Core.Patches
{
    /// <summary>
    /// Switches the vanilla editing tools off for view-only guests. The host refuses their changes anyway;
    /// this keeps their own copy of the map from drifting.
    /// </summary>
    [HarmonyPatch]
    internal static class ViewOnlyPatches
    {
        private static IEnumerable<MethodBase> TargetMethods()
        {
            yield return AccessTools.Method(typeof(EditorObjects), "Update");
            yield return AccessTools.Method(typeof(EditorSpawns), "Update");
            yield return AccessTools.Method(typeof(EditorRoads), "Update");
            yield return AccessTools.Method(typeof(EditorNavigation), "Update");
            yield return AccessTools.Method(typeof(SelectionTool), "update");
            yield return AccessTools.Method(typeof(TerrainEditor), "update");
            yield return AccessTools.Method(AccessTools.TypeByName("SDG.Unturned.FoliageEditor"), "update");
            yield return AccessTools.Method(typeof(DevkitTransactionManager), nameof(DevkitTransactionManager.undo));
            yield return AccessTools.Method(typeof(DevkitTransactionManager), nameof(DevkitTransactionManager.redo));
            yield return AccessTools.Method(typeof(FoliageSystem), nameof(FoliageSystem.bakeGlobal));
            yield return AccessTools.Method(typeof(FoliageSystem), nameof(FoliageSystem.bakeLocal));
        }

        private static bool Prefix() => !CollabSession.ViewOnly;
    }
}
