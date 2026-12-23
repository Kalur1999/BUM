using System;
using System.Linq;
using System.Reflection;
using BetterUnturnedMaps.UI;
using HarmonyLib;
using SDG.Unturned;
using UnityEngine;

namespace BetterUnturnedMaps.Core.Patches
{
    /// <summary>
    /// Keeps vanilla editor tools from reacting to clicks/keys meant for our IMGUI windows,
    /// and lets our tools take exclusive world-mouse control when active.
    /// </summary>
    internal static class InputPatches
    {
        /// <summary>Set by tools that want vanilla to ignore world clicks this frame.</summary>
        public static bool WorldMouseCaptured
        {
            get
            {
                foreach (var f in Bum.Features)
                    if (f.CapturesWorldMouse) return true;
                return false;
            }
        }

        private static int flyStateFrame = -1;
        private static bool flyHeld;
        private static bool flyStartedOverUi;

        /// <summary>
        /// The editor only lets you fly the camera while it may read the mouse. Holding the fly button (right mouse)
        /// must always work unless that press began on one of our windows, or you get stuck unable to move.
        /// </summary>
        private static bool FlyingAllowed
        {
            get
            {
                if (flyStateFrame != Time.frameCount)
                {
                    flyStateFrame = Time.frameCount;
                    bool held = Input.GetKey(ControlsSettings.secondary);
                    if (held && !flyHeld) flyStartedOverUi = Gui.MouseOverOurWindows;
                    if (!held) flyStartedOverUi = false;
                    flyHeld = held;
                }
                return flyHeld && !flyStartedOverUi;
            }
        }

        /// <summary>Should vanilla see mouse input? False when hovering our windows or our tool owns the mouse.</summary>
        public static bool BlockVanillaMouse
        {
            get
            {
                if (FlyingAllowed) return false;
                return Gui.MouseOverOurWindows || (Bum.IsEditorReady && WorldMouseCaptured);
            }
        }

        public static void ApplyManual(Harmony harmony)
        {
            var glazierBase = AccessTools.TypeByName("SDG.Unturned.GlazierBase");
            if (glazierBase == null)
            {
                Log.Warn("GlazierBase not found; input blocking disabled");
                return;
            }
            var mouseGetter = AccessTools.PropertyGetter(glazierBase, "ShouldGameProcessInput");
            if (mouseGetter != null)
                harmony.Patch(mouseGetter, postfix: new HarmonyMethod(typeof(InputPatches), nameof(MousePostfix)));

            // ShouldGameProcessKeyDown is virtual and overridden per Glazier backend; patch every implementation.
            var asm = glazierBase.Assembly;
            Type[] types;
            try { types = asm.GetTypes(); }
            catch (ReflectionTypeLoadException e) { types = e.Types.Where(t => t != null).ToArray(); }
            foreach (var t in types)
            {
                if (t != glazierBase && !glazierBase.IsAssignableFrom(t)) continue;
                var prop = t.GetProperty("ShouldGameProcessKeyDown", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly);
                var getter = prop?.GetGetMethod(true);
                if (getter == null || getter.IsAbstract) continue;
                harmony.Patch(getter, postfix: new HarmonyMethod(typeof(InputPatches), nameof(KeyPostfix)));
            }
        }

        public static void MousePostfix(ref bool __result)
        {
            if (__result && BlockVanillaMouse) __result = false;
        }

        public static void KeyPostfix(ref bool __result)
        {
            if (__result && Gui.TypingInOurField) __result = false;
        }
    }

    /// <summary>
    /// Vanilla SelectionTool pastes on plain V and vanilla objects paste on Ctrl+V. Our clipboard uses Shift+C/V/D,
    /// so hide C/V/D from vanilla while Shift is held to avoid double-pastes.
    /// </summary>
    [HarmonyPatch(typeof(InputEx), nameof(InputEx.GetKeyDown))]
    internal static class InputExGetKeyDownPatch
    {
        public static bool Prefix(KeyCode key, ref bool __result)
        {
            if (!Bum.IsEditorReady || !Settings.Current.ClipboardHotkeys) return true;
            if ((key == KeyCode.C || key == KeyCode.V || key == KeyCode.D) &&
                (Input.GetKey(KeyCode.LeftShift) || Input.GetKey(KeyCode.RightShift)))
            {
                __result = false;
                return false;
            }
            return true;
        }
    }
}
