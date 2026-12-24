using System;
using System.IO;
using System.Linq;
using BetterUnturnedMaps.Collab;
using BetterUnturnedMaps.Core;
using BetterUnturnedMaps.UI;
using Newtonsoft.Json;
using SDG.Unturned;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace BetterUnturnedMaps.Features
{
    /// <summary>Discord status, and one of your prefabs as the main menu background.</summary>
    public sealed class ExtrasFeature : Feature
    {
        public override string Id => "extras";
        public override string Title => "Menu and Discord";
        public override string About => "Your prefab in the main menu, and a Discord status";
        public override string Icon => "home";
        public override bool AvailableInMenu => true;
        public override Vector2 DefaultWindowSize => new Vector2(400, 520);

        private GameObject scene;
        private string built;
        private float lastCheck;

        private static bool InMenu => !Level.isLoaded && !Level.isLoading && !Assets.isLoading && MainCamera.instance != null && SceneManager.GetActiveScene().name == "Menu";

        public override void OnAlwaysUpdate()
        {
            if (Time.realtimeSinceStartup - lastCheck < 1f) return;
            lastCheck = Time.realtimeSinceStartup;
            UpdateDiscord();
            var s = Settings.Current;
            if (!InMenu || string.IsNullOrEmpty(s.MenuPrefab)) Clear();
            else if (built != Wanted) Build();
        }

        private static string Wanted => Settings.Current.MenuPrefab + "|" + string.Join("|", Settings.Current.MenuPlace);

        private void Clear()
        {
            if (scene != null) UnityEngine.Object.Destroy(scene);
            scene = null;
            built = null;
        }

        private void Build()
        {
            Clear();
            built = Wanted;
            var s = Settings.Current;
            try
            {
                var clip = JsonConvert.DeserializeObject<ClipData>(File.ReadAllText(Path.Combine(ClipboardFeature.LibraryDir, s.MenuPrefab + ".json")));
                scene = new GameObject("BUM menu");
                foreach (var o in clip.Objects)
                {
                    var asset = Guid.TryParse(o.Guid, out var g) && g != Guid.Empty ? Assets.find(g) : null;
                    var model = asset is ObjectAsset oa ? oa.GetOrLoadModel(true) : asset is ItemBarricadeAsset b ? b.barricade : asset is ItemStructureAsset st ? st.structure : null;
                    if (model == null) continue;
                    var go = UnityEngine.Object.Instantiate(model, scene.transform);
                    go.transform.localPosition = ClipData.V(o.P) - clip.PivotV;
                    go.transform.localRotation = ClipData.Q(o.R);
                    go.transform.localScale = ClipData.V(o.S);
                    // Only looks: no colliders in front of the menu, no scripts running.
                    foreach (var c in go.GetComponentsInChildren<Collider>(true)) c.enabled = false;
                    foreach (var script in go.GetComponentsInChildren<MonoBehaviour>(true)) if (script != null) script.enabled = false;
                    foreach (var body in go.GetComponentsInChildren<Rigidbody>(true)) body.isKinematic = true;
                }
                scene.transform.SetPositionAndRotation(new Vector3(s.MenuPlace[0], s.MenuPlace[1], s.MenuPlace[2]), Quaternion.Euler(0f, s.MenuPlace[3], 0f));
            }
            catch (Exception e)
            {
                Log.Exception(e, "Menu prefab");
                Gui.Error(L.F("Could not load the prefab: {0}", e.Message));
            }
        }

        private static void UpdateDiscord()
        {
            var s = Settings.Current;
            if (!s.Discord || s.DiscordAppId.Length == 0)
            {
                DiscordStatus.Stop();
                return;
            }
            var session = CollabSession.Instance;
            string what = Bum.IsEditorReady ? s.DiscordMapName ? "Editing " + EditorApi.MapName : "Editing a map" : "In the menu";
            DiscordStatus.Set(s.DiscordAppId, what, session?.IsActive == true ? "Co-op, " + session.Peers.Count + " people" : null);
        }

        public override void DrawWindow()
        {
            var s = Settings.Current;
            Gui.Section("Main menu background");
            var files = Directory.Exists(ClipboardFeature.LibraryDir) ? Directory.GetFiles(ClipboardFeature.LibraryDir, "*.json").Select(Path.GetFileNameWithoutExtension).ToArray() : new string[0];
            if (files.Length == 0) Gui.Hint("Save a prefab in the Clipboard window first. Then you can put it in the main menu.");
            if (GUILayout.Button(L.T("None"), s.MenuPrefab.Length == 0 ? Theme.SegmentOn : Theme.Segment)) s.MenuPrefab = "";
            foreach (var f in files)
                if (GUILayout.Button(f, s.MenuPrefab == f ? Theme.SegmentOn : Theme.Segment)) s.MenuPrefab = f;
            if (s.MenuPrefab.Length > 0)
            {
                string[] names = { "X", "Y", "Z", "Turn" };
                for (int i = 0; i < 4; i++) s.MenuPlace[i] = Gui.FloatField(names[i], "menu_" + i, s.MenuPlace[i]);
                if (InMenu && GUILayout.Button(L.T("Put it in front of the camera")))
                {
                    var cam = MainCamera.instance.transform;
                    var p = cam.position + Vector3.ProjectOnPlane(cam.forward, Vector3.up).normalized * 12f;
                    s.MenuPlace[0] = Mathf.Round(p.x * 10f) / 10f;
                    s.MenuPlace[1] = 0f;
                    s.MenuPlace[2] = Mathf.Round(p.z * 10f) / 10f;
                }
            }

            Gui.Section("Discord status");
            s.Discord = GUILayout.Toggle(s.Discord, L.T("Show on Discord that I am making a map"));
            if (!s.Discord) return;
            s.DiscordAppId = new string(Gui.LabeledText("Application ID", "dc_id", s.DiscordAppId).Where(char.IsDigit).ToArray());
            s.DiscordMapName = GUILayout.Toggle(s.DiscordMapName, L.T("Show the name of the map"));
            Gui.Hint("Make an application at discord.com/developers and paste its ID here. Its name is what Discord shows you playing.");
            if (s.DiscordAppId.Length > 0) GUILayout.Label(L.T(DiscordStatus.Connected ? "Connected" : DiscordStatus.Problem), Gui.Small);
        }
    }
}
