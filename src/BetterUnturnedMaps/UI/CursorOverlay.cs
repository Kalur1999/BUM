using System;
using BetterUnturnedMaps.Core;
using HarmonyLib;
using SDG.Unturned;
using UnityEngine;

namespace BetterUnturnedMaps.UI
{
    /// <summary>
    /// Unturned hides the system cursor and draws its own as a UI image, which ends up underneath our IMGUI windows.
    /// While the pointer is over one of our windows we show the system cursor instead, using Unturned's cursor
    /// image and colour, so it looks the same but stays on top.
    /// </summary>
    internal static class CursorOverlay
    {
        private static Texture2D texture;
        private static Color textureColor;
        private static int textureSize;
        private static bool failed;
        private static bool shown;

        /// <summary>Should the system cursor be shown right now (pointer over our windows, not flying)?</summary>
        public static bool Wanted =>
            !NativeUi.On && Bum.Root != null && Bum.Root.UiVisible && Gui.MouseOverOurWindows
            && !(Level.isEditor && EditorApi.IsFlying);

        public static void LateUpdate()
        {
            bool want = Wanted && Cursor.lockState == CursorLockMode.None;
            if (want)
            {
                EnsureTexture();
                if (!shown)
                {
                    if (texture != null) Cursor.SetCursor(texture, Vector2.zero, CursorMode.ForceSoftware);
                    shown = true;
                }
                if (!Cursor.visible) Cursor.visible = true;
            }
            else if (shown)
            {
                shown = false;
                Cursor.SetCursor(null, Vector2.zero, CursorMode.Auto);
                Cursor.visible = false;
            }
        }

        /// <summary>Dev: build the cursor image and save it as PNG.</summary>
        internal static string DebugDump(string path)
        {
            EnsureTexture();
            if (texture == null) return "no texture (failed=" + failed + ")";
            System.IO.File.WriteAllBytes(path, texture.EncodeToPNG());
            return $"cursor {texture.width}x{texture.height} color {textureColor} -> {path}";
        }

        private static void EnsureTexture()
        {
            if (failed) return;
            Color color;
            float scale;
            try
            {
                color = SleekCustomization.cursorColor;
                scale = SDG.Unturned.GraphicsSettings.userInterfaceScale;
            }
            catch
            {
                color = Color.white;
                scale = 1f;
            }
            // Drawn by Unity, not Windows: Windows would resize it to its own cursor size.
            int size = Mathf.Clamp(Mathf.RoundToInt(20f * scale), 8, 128);
            if (texture != null && size == textureSize && color == textureColor) return;
            try
            {
                var src = Resources.Load<Texture2D>("UI/Glazier_uGUI/Cursor") ?? Resources.Load<Texture2D>("UI/Glazier_IMGUI/Cursor");
                if (src == null)
                {
                    failed = true;
                    return;
                }
                // The resource isn't CPU-readable: render it to a temporary target and read the pixels back.
                var rt = RenderTexture.GetTemporary(size, size, 0, RenderTextureFormat.ARGB32, RenderTextureReadWrite.sRGB);
                var prev = RenderTexture.active;
                Graphics.Blit(src, rt);
                RenderTexture.active = rt;
                var tex = new Texture2D(size, size, TextureFormat.RGBA32, false) { hideFlags = HideFlags.HideAndDontSave };
                tex.ReadPixels(new Rect(0, 0, size, size), 0, 0);
                RenderTexture.active = prev;
                RenderTexture.ReleaseTemporary(rt);
                var px = tex.GetPixels();
                for (int i = 0; i < px.Length; i++)
                {
                    px[i] *= color;
                    px[i].a = Mathf.LinearToGammaSpace(px[i].a); // the game blends its cursor brighter than Unity does
                }
                tex.SetPixels(px);
                tex.Apply();
                if (texture != null) UnityEngine.Object.Destroy(texture);
                texture = tex;
                textureSize = size;
                textureColor = color;
                if (shown) Cursor.SetCursor(texture, Vector2.zero, CursorMode.ForceSoftware);
            }
            catch (Exception e)
            {
                failed = true;
                Log.Exception(e, "Cursor texture");
            }
        }
    }

    /// <summary>
    /// Unturned's root UI window hides the system cursor every frame. While our cursor is wanted, skip that one
    /// line (keep the rest: unlocking the cursor) so the cursor isn't hidden and re-shown each frame (flicker).
    /// </summary>
    [HarmonyPatch(typeof(SleekWindow), nameof(SleekWindow.OnUpdate))]
    internal static class SleekWindowCursorPatch
    {
        private static readonly AccessTools.FieldRef<SleekWindow, bool> wasCursorLocked =
            AccessTools.FieldRefAccess<SleekWindow, bool>("wasCursorLocked");

        private static bool Prefix(SleekWindow __instance)
        {
            if (!__instance.ShouldDrawCursor || !CursorOverlay.Wanted) return true;
            // Same as vanilla's "cursor should be drawn" branch, minus Cursor.visible = false.
            wasCursorLocked(__instance) = false;
            if (Cursor.lockState != CursorLockMode.None) Cursor.lockState = CursorLockMode.None;
            return false;
        }
    }
}
