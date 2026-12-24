using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection.Emit;
using System.Text;
using BetterUnturnedMaps.Core;
using BetterUnturnedMaps.UI;
using HarmonyLib;
using SDG.Unturned;
using UnityEngine;

namespace BetterUnturnedMaps.Features
{
    /// <summary>The in-game map pictures in a bigger size, and lists of what is on the map for a spreadsheet.</summary>
    public sealed class MapFilesFeature : Feature
    {
        public override string Id => "files";
        public override string Title => "Pictures and lists";
        public override string About => "Sharper map pictures, lists for Excel, 3D models";
        public override string Icon => "picture";
        public override Vector2 DefaultWindowSize => new Vector2(380, 520);

        /// <summary>1 = the size the game uses.</summary>
        public static int Scale = 1;

        public static string ExportDir => Path.Combine(Bum.DataDir, "Exports", string.Join("_", EditorApi.MapName.Split(Path.GetInvalidFileNameChars())));

        public override void OnEditorUnloaded() => Scale = 1;

        private static void Capture(Action capture, string file)
        {
            var watch = System.Diagnostics.Stopwatch.StartNew();
            try
            {
                capture();
                Gui.Success(L.F("Saved {0} in {1:0.0} s", file, watch.Elapsed.TotalSeconds));
            }
            catch (Exception e)
            {
                Log.Exception(e, file);
                Gui.Error(L.F("Could not save: {0}", e.Message));
            }
        }

        /// <summary>One CSV line. Text that a spreadsheet would run as a formula gets a leading quote.</summary>
        public static string Line(params object[] cells) => string.Join(",", cells.Select(c =>
        {
            string s = Convert.ToString(c, CultureInfo.InvariantCulture) ?? "";
            if (c is string && s.Length > 0 && "=+-@".IndexOf(s[0]) >= 0) s = "'" + s;
            return s.IndexOfAny(new[] { ',', '"', '\n', '\r' }) >= 0 ? "\"" + s.Replace("\"", "\"\"") + "\"" : s;
        }));

        private static void Write(string name, string head, IEnumerable<string> lines) =>
            File.WriteAllLines(Path.Combine(ExportDir, name), new[] { head }.Concat(lines), new UTF8Encoding(true));

        public static void Export()
        {
            Directory.CreateDirectory(ExportDir);
            Write("objects.csv", "Name,Id,GUID,From,X,Y,Z,Pitch,Yaw,Roll,Scale X,Scale Y,Scale Z,Instance", EditorApi.AllObjects().Where(o => o.transform != null).Select(o =>
            {
                Vector3 p = o.transform.position, r = o.transform.eulerAngles, s = o.transform.localScale;
                return Line(EditorApi.ObjectName(o), o.id, o.GUID.ToString("N"), AssetScanner.OriginName(o.asset), p.x, p.y, p.z, r.x, r.y, r.z, s.x, s.y, s.z, o.instanceID);
            }));
            Write("spawns.csv", "Kind,Table,X,Y,Z,Angle", SpawnApi.AllKinds.SelectMany(k => SpawnApi.Enumerate(k).Select(s =>
                Line(k.ToString(), SpawnApi.HasTables(k) ? SpawnApi.TableName(k, s.Type) : "", s.Point.x, s.Point.y, s.Point.z, s.Angle))));
            Write("assets.csv", "Name,Used as,Times,From,Workshop id,Missing", AssetScanner.ScanMap().Values.OrderByDescending(r => r.Uses).Select(r =>
                Line(r.Missing ? r.Key : AssetScanner.NameOf(r.Asset), r.What, r.Uses, AssetScanner.OriginName(r.Asset), AssetScanner.WorkshopOf(r.Asset), r.Missing ? "yes" : "")));
        }

        public override void DrawWindow()
        {
            Gui.Section("Map pictures");
            int index = Scale == 4 ? 2 : Scale - 1;
            Scale = new[] { 1, 2, 4 }[Gui.Segment(index, new[] { "Normal", "2x", "4x" })];
            GUILayout.Label(L.F("Up to {0} pixels wide", Mathf.Min(Level.size * Scale, PictureSizePatch.MaxSide)), Gui.Small);
            if (Scale > 1) Gui.Hint("Bigger pictures look sharper, but the game stands still while making them and the files get large.");
            GUILayout.BeginHorizontal();
            if (GUILayout.Button(L.T("Satellite picture"))) Capture(Level.CaptureSatelliteImage, "Map.png");
            if (GUILayout.Button(L.T("Chart"))) Capture(Level.CaptureChartImage, "Chart.png");
            GUILayout.EndHorizontal();
            Gui.Hint("Replaces the picture in the map folder, like the buttons in the pause menu.");

            Gui.Section("Lists for Excel");
            Gui.Hint("Objects, spawns and used assets as .csv files.");
            if (GUILayout.Button(L.T("Export lists"))) Capture(Export, "objects.csv, spawns.csv, assets.csv");

            Gui.Section("Selected objects as a 3D model");
            Gui.Hint("One .obj file with its textures. Join it in Blender and bring it back through Unity as a single object.");
            if (GUILayout.Button(L.T("Save the selection as a model")))
            {
                var picked = EditorApi.ObjectSelection?.Select(s => s.transform).ToList();
                if (picked == null || picked.Count == 0) Gui.Toast(L.T("Select an object first"));
                else
                {
                    string name = "model_" + DateTime.Now.ToString("yyyyMMdd_HHmmss");
                    Capture(() => ModelExport.Save(picked, Path.Combine(ExportDir, name), name), name + ".obj");
                }
            }
            if (Directory.Exists(ExportDir) && GUILayout.Button(L.T("Open the folder"))) System.Diagnostics.Process.Start("explorer.exe", "\"" + ExportDir + "\"");
        }
    }

    /// <summary>Makes the vanilla satellite picture bigger by scaling the textures it asks for. The chart does it in ChartPatch.</summary>
    [HarmonyPatch(typeof(Level), nameof(Level.CaptureSatelliteImage))]
    internal static class PictureSizePatch
    {
        public const int MaxSide = 8192;

        /// <summary>How much bigger, kept under the largest size a graphics card can draw.</summary>
        public static int For(int width, int height)
        {
            int s = MapFilesFeature.Scale;
            while (s > 1 && Mathf.Max(width, height) * s > MaxSide) s /= 2;
            return s;
        }

        private static RenderTexture Big(int w, int h, int depth) // w and h are already doubled for smoothing
        {
            int s = For(w / 2, h / 2);
            return RenderTexture.GetTemporary(w * s, h * s, depth);
        }

        private static RenderTexture Small(int w, int h) => RenderTexture.GetTemporary(w * For(w, h), h * For(w, h));

        private static Texture2D Picture(int w, int h)
        {
            int s = For(w, h);
            return s == 1 ? new Texture2D(w, h) : new Texture2D(w * s, h * s, TextureFormat.RGB24, false);
        }

        private static void Read(Texture2D to, Rect from, int x, int y) => to.ReadPixels(new Rect(0f, 0f, to.width, to.height), x, y);

        static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> code)
        {
            var big = AccessTools.Method(typeof(RenderTexture), nameof(RenderTexture.GetTemporary), new[] { typeof(int), typeof(int), typeof(int) });
            var small = AccessTools.Method(typeof(RenderTexture), nameof(RenderTexture.GetTemporary), new[] { typeof(int), typeof(int) });
            var picture = AccessTools.Constructor(typeof(Texture2D), new[] { typeof(int), typeof(int) });
            var read = AccessTools.Method(typeof(Texture2D), nameof(Texture2D.ReadPixels), new[] { typeof(Rect), typeof(int), typeof(int) });
            foreach (var c in code)
            {
                string swap = c.Calls(big) ? nameof(Big) : c.Calls(small) ? nameof(Small) : c.Calls(read) ? nameof(Read) : c.opcode == OpCodes.Newobj && Equals(c.operand, picture) ? nameof(Picture) : null;
                if (swap != null)
                {
                    c.opcode = OpCodes.Call;
                    c.operand = AccessTools.Method(typeof(PictureSizePatch), swap);
                }
                yield return c;
            }
        }
    }
}
