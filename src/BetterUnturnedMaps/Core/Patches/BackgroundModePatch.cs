using System;
using System.Linq;
using HarmonyLib;
using SDG.Unturned;
using UnityEngine;

namespace BetterUnturnedMaps.Core.Patches
{
    /// <summary>
    /// Opt-in "-BumBackground" launch flag (used by tools/launch-background.ps1): the game keeps running while
    /// another window has focus, and is fully muted instead of Unturned's default half volume when unfocused.
    /// Without the flag this patch is skipped entirely.
    /// </summary>
    [HarmonyPatch(typeof(UnturnedMasterVolume), "synchronizeAudioListener")]
    internal static class BackgroundModePatch
    {
        public static readonly bool Enabled =
            Environment.GetCommandLineArgs().Any(a => string.Equals(a, "-BumBackground", StringComparison.OrdinalIgnoreCase));

        /// <summary>Harmony calls this before patching; returning false skips the patch.</summary>
        private static bool Prepare()
        {
            if (!Enabled) return false;
            Application.runInBackground = true;
            Log.Info("Background mode: keeps running unfocused, muted while unfocused");
            return true;
        }

        private static readonly AccessTools.FieldRef<float> unfocusedMultiplier =
            AccessTools.StaticFieldRefAccess<float>(AccessTools.Field(typeof(UnturnedMasterVolume), "internalUnfocusedVolumeMultiplier"));

        /// <summary>Unturned scales volume by this when unfocused (default 0.5, user-adjustable); force silence.</summary>
        private static void Prefix()
        {
            unfocusedMultiplier() = 0f;
        }
    }
}
