using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using BetterUnturnedMaps.Collab;
using BetterUnturnedMaps.Features;
using HarmonyLib;
using SDG.Framework.Devkit;
using SDG.Framework.Modules;
using SDG.Unturned;
using UnityEngine;

namespace BetterUnturnedMaps.Core
{
    /// <summary>Module entry point. Unturned instantiates every IModuleNexus it finds in module assemblies.</summary>
    public class BumNexus : IModuleNexus
    {
        public void initialize() => Bum.Init();
        public void shutdown() => Bum.Shutdown();
    }

    /// <summary>Global facade: feature registry, paths, editor lifecycle, main-thread dispatch.</summary>
    public static class Bum
    {
        /// <summary>From the csproj &lt;Version&gt;.</summary>
        public static readonly string Version = typeof(Bum).Assembly.GetName().Version.ToString(3);
        public static Harmony Harmony { get; private set; }
        public static readonly List<Feature> Features = new List<Feature>();
        public static string DataDir { get; private set; }
        public static bool IsEditorReady { get; private set; }
        public static bool DevMode { get; private set; }
        internal static BumRoot Root { get; private set; }

        private static readonly ConcurrentQueue<Action> mainThreadQueue = new ConcurrentQueue<Action>();
        private static bool initialized;

        internal static void Init()
        {
            if (initialized) return;
            initialized = true;
            try
            {
                DataDir = Path.Combine(ReadWrite.PATH, "BetterUnturnedMaps");
                Directory.CreateDirectory(DataDir);
                DevMode = Environment.GetCommandLineArgs().Any(a => string.Equals(a, "-BumDev", StringComparison.OrdinalIgnoreCase));
                Settings.Load();
                Log.Info($"BetterUnturnedMaps {Version} initializing (data dir: {DataDir}, dev: {DevMode})");

                Harmony = new Harmony("com.betterunturnedmaps");
                ApplyPatches();

                RegisterFeatures();

                var go = new GameObject("BetterUnturnedMaps");
                UnityEngine.Object.DontDestroyOnLoad(go);
                Root = go.AddComponent<BumRoot>();

                foreach (var f in Features)
                {
                    try { f.OnInit(); }
                    catch (Exception e) { Log.Exception(e, "OnInit failed for " + f.Id); }
                }
                Log.Info("Initialized " + Features.Count + " features");
            }
            catch (Exception e)
            {
                Log.Exception(e, "Init failed");
            }
        }

        internal static void Shutdown()
        {
            try
            {
                CollabSession.Instance?.Stop("Game shutting down");
                Settings.Save();
                Harmony?.UnpatchAll(Harmony.Id);
            }
            catch (Exception e)
            {
                Log.Exception(e, "Shutdown");
            }
        }

        private static void ApplyPatches()
        {
            int ok = 0, failed = 0;
            foreach (var type in typeof(Bum).Assembly.GetTypes())
            {
                if (type.GetCustomAttributes(typeof(HarmonyPatch), true).Length == 0) continue;
                try
                {
                    Harmony.CreateClassProcessor(type).Patch();
                    ok++;
                }
                catch (Exception e)
                {
                    failed++;
                    Log.Exception(e, "Patch failed: " + type.FullName);
                }
            }
            try { Patches.InputPatches.ApplyManual(Harmony); }
            catch (Exception e) { failed++; Log.Exception(e, "Manual input patches failed"); }
            Log.Info($"Harmony patches applied: {ok} ok, {failed} failed");
        }

        private static void RegisterFeatures()
        {
            Features.Add(new CollabFeature());
            Features.Add(new ChatFeature());
            Features.Add(new BrowseFeature());
            Features.Add(new TransformFeature());
            Features.Add(new ClipboardFeature());
            Features.Add(new TerrainStampFeature());
            Features.Add(new SpawnTool());
            Features.Add(new LightingFeature());
            Features.Add(new SearchFeature());
            Features.Add(new AssetsFeature());
            Features.Add(new BookmarksFeature());
            Features.Add(new BackupFeature());
            Features.Add(new MapStatsFeature());
            Features.Add(new ToolsFeature());
            Features.Add(new CollectionsFeature());
            Features.Add(new ReplaceFeature());
            Features.Add(new HighlightFeature());
            Features.Add(new RoadsFeature());
            Features.Add(new LandFeature());
            Features.Add(new PlayFeature());
            Features.Add(new ViewFeature());
            Features.Add(new MapSettingsFeature());
            Features.Add(new MapFilesFeature());
            Features.Add(new CameraFeature());
            Features.Add(new CityFeature());
            Features.Add(new LootFeature());
            Features.Add(new ModsFeature());
            Features.Add(new ExtrasFeature());
            Features.Add(new HotkeysFeature());
            Features.Add(new PaletteFeature());
            Features.Add(new HelpFeature());
            if (DevMode) Features.Add(new DevCommandsFeature());
            for (int i = 0; i < Features.Count; i++) Features[i].WindowId = 0x4255000 + i;
        }

        public static T Get<T>() where T : Feature => Features.OfType<T>().FirstOrDefault();

        /// <summary>Queue work for the Unity main thread (safe to call from any thread).</summary>
        public static void RunOnMainThread(Action a) => mainThreadQueue.Enqueue(a);

        internal static void PumpMainThread()
        {
            int budget = 5000;
            while (budget-- > 0 && mainThreadQueue.TryDequeue(out var a))
            {
                try { a(); }
                catch (Exception e) { Log.Exception(e, "Main thread task"); }
            }
        }

        internal static bool ComputeEditorReady()
        {
            try
            {
                return Level.isEditor && Level.isLoaded && !Level.isExiting && Editor.editor != null
                       && LevelHierarchy.instance != null && MainCamera.instance != null;
            }
            catch
            {
                return false;
            }
        }

        internal static void SetEditorReady(bool ready)
        {
            if (ready == IsEditorReady) return;
            IsEditorReady = ready;
            Log.Info("Editor ready = " + ready + (ready ? " (map: " + Level.info?.name + ")" : ""));
            foreach (var f in Features)
            {
                try
                {
                    if (ready) f.OnEditorLoaded();
                    else f.OnEditorUnloaded();
                }
                catch (Exception e)
                {
                    Log.Exception(e, (ready ? "OnEditorLoaded" : "OnEditorUnloaded") + " failed for " + f.Id);
                }
            }
        }
    }
}
