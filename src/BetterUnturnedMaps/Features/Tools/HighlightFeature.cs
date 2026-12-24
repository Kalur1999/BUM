using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using BetterUnturnedMaps.Core;
using BetterUnturnedMaps.UI;
using Newtonsoft.Json;
using SDG.Unturned;
using UnityEngine;

namespace BetterUnturnedMaps.Features
{
    /// <summary>Show, count, visit and select every copy of an object, everything from one mod, or objects with a tag.</summary>
    public sealed class HighlightFeature : Feature
    {
        public override string Id => "highlight";
        public override string Title => "Highlight";
        public override string About => "Show every copy of an object, or everything from one mod";
        public override string Icon => "eye";
        public override Vector2 DefaultWindowSize => new Vector2(380, 560);

        private const int MaxBoxes = 300, PerFrame = 1500;
        private static readonly Color[] Colors = { Theme.Hex("B8EF0B"), Theme.Hex("F08D80"), Theme.Hex("86B8F2"), Theme.Hex("FFC24D"), Color.magenta, Color.white };

        public readonly List<LevelObject> Found = new List<LevelObject>();
        private readonly List<LevelObject> near = new List<LevelObject>();
        private string title = "";
        private int color, at = -1;
        private float lastSort;
        private int scan;
        private float[] distances;
        private LevelObject[] candidates;
        private bool modsOpen;
        private List<KeyValuePair<string, int>> mods;

        // Tags live in a small file next to the map, by object instance id.
        private Dictionary<string, HashSet<uint>> tags = new Dictionary<string, HashSet<uint>>();
        private string newTag = "";

        private static string TagFile => Path.Combine(Level.info.path, "BUM_Tags.json");

        public override void OnEditorLoaded()
        {
            Clear();
            mods = null;
            tags = new Dictionary<string, HashSet<uint>>();
            try { if (File.Exists(TagFile)) tags = JsonConvert.DeserializeObject<Dictionary<string, HashSet<uint>>>(File.ReadAllText(TagFile)) ?? tags; }
            catch (Exception e) { Log.Exception(e, "Tags"); }
        }

        private void SaveTags()
        {
            try { File.WriteAllText(TagFile, JsonConvert.SerializeObject(tags)); }
            catch (Exception e)
            {
                Log.Exception(e, "Tags");
                Gui.Error(L.F("Could not save: {0}", e.Message));
            }
        }

        public override void OnEditorUnloaded() => Clear();

        public void Clear()
        {
            Found.Clear();
            near.Clear();
            scan = 0;
            at = -1;
            title = "";
        }

        public int Show(string name, Predicate<LevelObject> match)
        {
            Clear();
            title = name;
            foreach (var o in EditorApi.AllObjects())
                if (match(o)) Found.Add(o);
            lastSort = 0f;
            return Found.Count;
        }

        private static List<LevelObject> SelectedObjects()
        {
            var r = new List<LevelObject>();
            if (EditorApi.ObjectSelection == null) return r;
            foreach (var s in EditorApi.ObjectSelection)
            {
                var o = EditorApi.FindObject(s.transform);
                if (o != null) r.Add(o);
            }
            return r;
        }

        public void SameAsSelected()
        {
            var picked = SelectedObjects();
            if (picked.Count == 0)
            {
                Gui.Toast(L.T("Select an object first"));
                return;
            }
            var ids = new HashSet<Guid>(picked.Select(o => o.GUID));
            Show(string.Join(", ", picked.Select(EditorApi.ObjectName).Distinct().Take(3)), o => ids.Contains(o.GUID));
        }

        /// <summary>Objects that are mirrored or flat: they break lighting and collisions in the game.</summary>
        public int ShowWrong() => Show(L.T("Wrong scale"), o =>
        {
            if (o.transform == null) return false;
            var s = o.transform.localScale;
            return s.x <= 0f || s.y <= 0f || s.z <= 0f;
        });

        private void Visit(int step)
        {
            Found.RemoveAll(o => o.transform == null);
            if (Found.Count == 0) return;
            at = ((at + step) % Found.Count + Found.Count) % Found.Count;
            var t = Found[at].transform;
            var b = EditorApi.LocalBounds(t, Found[at].GUID.ToString());
            EditorApi.FocusOn(t.position, Mathf.Clamp(Vector3.Scale(b.size, t.lossyScale).magnitude * 1.5f, 8f, 200f));
        }

        /// <summary>Drawing thousands of boxes is slow, so only the closest ones get one. Measured a part per frame to keep it smooth.</summary>
        private void PickNearest()
        {
            if (scan == 0)
            {
                if (Time.realtimeSinceStartup - lastSort < 0.5f) return;
                distances = new float[Found.Count];
                candidates = Found.ToArray();
            }
            int end = Mathf.Min(candidates.Length, scan + PerFrame);
            var c = EditorApi.CameraPosition;
            for (; scan < end; scan++)
            {
                var t = candidates[scan].transform;
                distances[scan] = t == null ? float.MaxValue : (t.position - c).sqrMagnitude;
            }
            if (scan < candidates.Length) return;
            Array.Sort(distances, candidates);
            near.Clear();
            for (int i = 0; i < candidates.Length && i < MaxBoxes; i++) near.Add(candidates[i]);
            scan = 0;
            lastSort = Time.realtimeSinceStartup;
        }

        public override void OnDrawGizmos()
        {
            if (Found.Count == 0) return;
            PickNearest();
            var giz = RuntimeGizmos.Get();
            foreach (var o in near)
            {
                var t = o.transform;
                if (t == null) continue;
                var b = EditorApi.LocalBounds(t, o.GUID.ToString());
                giz.Box(t.localToWorldMatrix, b.center, b.size, Colors[color], 0f, EGizmoLayer.Foreground);
            }
        }

        private List<KeyValuePair<string, int>> CountMods() =>
            EditorApi.AllObjects().Where(o => o.asset != null).GroupBy(o => AssetScanner.OriginName(o.asset))
                .Select(g => new KeyValuePair<string, int>(g.Key, g.Count())).OrderByDescending(g => g.Value).ToList();

        public override void DrawWindow()
        {
            if (Gui.PrimaryButton(L.T("Same as selected"))) SameAsSelected();
            GUILayout.BeginHorizontal();
            if (Gui.ToggleButton(modsOpen, L.T("From one mod")))
            {
                modsOpen = !modsOpen;
                if (modsOpen) mods = CountMods();
            }
            if (GUILayout.Button(L.T("Wrong scale"))) ShowWrong();
            GUILayout.EndHorizontal();
            if (modsOpen && mods != null)
                foreach (var m in mods)
                    if (GUILayout.Button(m.Key + "  (" + m.Value + ")")) Show(m.Key, o => o.asset != null && AssetScanner.OriginName(o.asset) == m.Key);

            if (title.Length > 0)
            {
                Gui.Separator();
                GUILayout.Label("<b>" + title + "</b>: " + Found.Count + (at >= 0 ? "  (" + (at + 1) + ")" : ""), Gui.RichLabel);
                GUILayout.BeginHorizontal();
                if (GUILayout.Button(L.T("Previous"))) Visit(-1);
                if (GUILayout.Button(L.T("Next"))) Visit(1);
                GUILayout.EndHorizontal();
                GUILayout.BeginHorizontal();
                if (!Collab.CollabSession.ViewOnly && GUILayout.Button(L.T("Select all")))
                {
                    VanillaUi.OpenObjects();
                    EditorApi.SelectObjects(Found.Where(o => o.transform != null).Select(o => o.transform), false);
                }
                if (GUILayout.Button(L.T("Clear"))) Clear();
                GUILayout.EndHorizontal();
                GUILayout.BeginHorizontal();
                for (int i = 0; i < Colors.Length; i++)
                {
                    var r = GUILayoutUtility.GetRect(30, 24, GUILayout.Width(30));
                    if (GUI.Button(r, GUIContent.none, i == color ? Theme.TileOn : Theme.Tile)) color = i;
                    var prev = GUI.color;
                    GUI.color = Colors[i];
                    GUI.DrawTexture(new Rect(r.x + 7, r.y + 6, r.width - 14, r.height - 12), Theme.White);
                    GUI.color = prev;
                }
                GUILayout.EndHorizontal();
            }

            Gui.Section("Tags");
            Gui.Hint("Give objects a name of your own to find them again. Tags stay on this PC.");
            GUILayout.BeginHorizontal();
            newTag = Gui.TextField("tag_new", newTag);
            GUI.enabled = newTag.Trim().Length > 0;
            if (GUILayout.Button(L.T("Tag selected"), GUILayout.Width(120)))
            {
                string tag = newTag.Trim();
                if (!tags.TryGetValue(tag, out var set)) tags[tag] = set = new HashSet<uint>();
                foreach (var o in SelectedObjects()) set.Add(o.instanceID);
                if (set.Count == 0) tags.Remove(tag);
                SaveTags();
            }
            GUI.enabled = true;
            GUILayout.EndHorizontal();
            foreach (var kv in tags.ToArray())
            {
                GUILayout.BeginHorizontal();
                if (GUILayout.Button(kv.Key + "  (" + kv.Value.Count + ")")) Show(kv.Key, o => kv.Value.Contains(o.instanceID));
                if (GUILayout.Button("\u00D7", GUILayout.Width(28)))
                {
                    tags.Remove(kv.Key);
                    SaveTags();
                }
                GUILayout.EndHorizontal();
            }
        }
    }
}
