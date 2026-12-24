using System;
using System.Linq;
using BetterUnturnedMaps.Collab.Sync;
using BetterUnturnedMaps.Core;
using BetterUnturnedMaps.UI;
using SDG.Framework.Foliage;
using SDG.Unturned;
using UnityEngine;

namespace BetterUnturnedMaps.Features
{
    /// <summary>Make your own mix of trees, rocks and grass for the foliage brush.</summary>
    public sealed class CollectionsFeature : Feature
    {
        public override string Id => "collections";
        public override string Title => "Collections";
        public override string About => "Your own mix of trees, rocks and grass to paint with";
        public override string Icon => "tree";
        public override bool EditsMap => true;
        public override Vector2 DefaultWindowSize => new Vector2(430, 620);

        private readonly AssetPicker picker = new AssetPicker("coll", AssetPicker.Of<FoliageInfoAsset>);
        private FoliageInfoCollectionAsset current;
        private bool adding, unsaved, confirmDelete;
        private float changedAt;
        private string name = "";

        public override void OnEditorLoaded()
        {
            current = null;
            picker.Reload();
            CollectionStore.LoadForMap();
        }

        public override void OnUpdate()
        {
            // Sliders change every frame: write the file once they rest.
            if (unsaved && Time.realtimeSinceStartup - changedAt > 0.5f) Flush();
        }

        public override void OnEditorUnloaded() => unsaved = false;

        private void Flush()
        {
            unsaved = false;
            if (current == null || !CollectionStore.Mine.Contains(current)) return;
            try { CollectionStore.Save(current); }
            catch (Exception e)
            {
                Log.Exception(e, "Save collection");
                Gui.Error(L.F("Could not save: {0}", e.Message));
            }
        }

        private void Changed()
        {
            unsaved = true;
            changedAt = Time.realtimeSinceStartup;
            CollectionSync.Changed(current);
        }

        private void Open(FoliageInfoCollectionAsset c)
        {
            if (unsaved) Flush();
            current = c;
            name = c?.name ?? "";
            adding = c != null && c.elements.Count == 0;
            confirmDelete = false;
        }

        public FoliageInfoCollectionAsset New(string title)
        {
            Open(CollectionStore.Create(title));
            CollectionSync.Changed(current);
            return current;
        }

        public void Add(Asset a)
        {
            if (current == null || !(a is FoliageInfoAsset) || current.elements.Count >= 256 || current.elements.Any(e => e.asset.GUID == a.GUID)) return;
            current.elements.Add(CollectionStore.Make(a.GUID, a is FoliageInstancedMeshInfoAsset ? 1f : 0.5f));
            Changed();
        }

        public override void DrawWindow()
        {
            if (current != null && !CollectionStore.Mine.Contains(current)) Open(null); // a friend deleted it
            if (current == null) DrawList();
            else DrawOne();
        }

        private void DrawList()
        {
            GUILayout.Label(L.T("Mix trees, rocks, bushes and grass, then paint them together. Collections are saved inside the map."), Gui.Wrap);
            if (Gui.PrimaryButton(L.T("New collection"))) New(L.T("My collection"));
            Gui.Separator();
            foreach (var c in CollectionStore.Mine.ToArray())
                if (GUILayout.Button(c.name + "  (" + c.elements.Count + ")")) Open(c);
        }

        private void DrawOne()
        {
            GUILayout.BeginHorizontal();
            if (GUILayout.Button(L.T("Back"), GUILayout.Width(70)))
            {
                Open(null);
                GUILayout.EndHorizontal();
                return;
            }
            name = Gui.TextField("coll_name", name);
            GUI.enabled = name.Trim().Length > 0 && name != current.name;
            if (GUILayout.Button(L.T("Rename"), GUILayout.Width(80)))
            {
                CollectionStore.Rename(current, name);
                name = current.name;
                CollectionSync.Changed(current);
            }
            GUI.enabled = true;
            GUILayout.EndHorizontal();

            GUI.enabled = current.elements.Count > 0;
            if (Gui.PrimaryButton(L.T("Paint with this"))) VanillaUi.PickFoliage(current);
            GUI.enabled = true;

            float total = current.elements.Sum(e => e.weight);
            int remove = -1;
            for (int i = 0; i < current.elements.Count; i++)
            {
                var e = current.elements[i];
                GUILayout.BeginHorizontal();
                var r = GUILayoutUtility.GetRect(150, 38, GUILayout.ExpandWidth(true));
                AssetPicker.Row(r, Assets.find(e.asset), false);
                float w = GUILayout.HorizontalSlider(e.weight, 0f, 1f, GUILayout.Width(90));
                GUILayout.Label(total <= 0f ? "0%" : Mathf.RoundToInt(e.weight / total * 100f) + "%", GUILayout.Width(38));
                if (GUILayout.Button("\u00D7", GUILayout.Width(28))) remove = i;
                GUILayout.EndHorizontal();
                if (Mathf.Abs(w - e.weight) < 0.0005f) continue;
                e.weight = Mathf.Round(w * 100f) / 100f;
                current.elements[i] = e;
                Changed();
            }
            if (remove >= 0)
            {
                current.elements.RemoveAt(remove);
                // The game's brush cannot paint with an empty collection.
                if (current.elements.Count == 0 && VanillaUi.FoliageToolActive) VanillaUi.PickFoliage(null);
                Changed();
            }

            if (Gui.ToggleButton(adding, L.T(adding ? "Done adding" : "Add trees, rocks or grass"))) adding = !adding;
            if (adding)
            {
                var a = picker.Draw(260f);
                if (a != null) Add(a);
            }
            Gui.Separator();
            if (!confirmDelete)
            {
                if (Gui.DangerButton(L.T("Delete collection"))) confirmDelete = true;
                return;
            }
            GUILayout.Label(L.T("Delete it? What you already painted stays."), Gui.Wrap);
            GUILayout.BeginHorizontal();
            if (Gui.DangerButton(L.T("Delete")))
            {
                var c = current;
                unsaved = false;
                Open(null);
                CollectionStore.Delete(c);
                CollectionSync.Changed(c);
            }
            if (GUILayout.Button(L.T("Cancel"))) confirmDelete = false;
            GUILayout.EndHorizontal();
        }
    }
}
