using System;
using System.Collections.Generic;
using BetterUnturnedMaps.Core;
using BetterUnturnedMaps.UI;
using HarmonyLib;
using SDG.Framework.Devkit;
using SDG.Unturned;
using UnityEngine;

namespace BetterUnturnedMaps.Features
{
    /// <summary>Things to see in the world (place names, regions, zombie walls) and what the mouse may select.</summary>
    public sealed class ViewFeature : Feature
    {
        public override string Id => "view";
        public override string Title => "View and selection";
        public override string About => "Place names, regions, navigation, what you can select";
        public override string Icon => "eye";
        public override Vector2 DefaultWindowSize => new Vector2(380, 600);

        private const int MaxNav = 80;
        private const float NavDistance = 150f;

        public bool Names, Borders, Nav;
        private readonly MoveHandle flagHandle;
        private Vector3 flagStart;

        // What the mouse may select, by EObjectType, then barricades and structures.
        public static readonly bool[] Pick = { true, true, true, true, true, true };
        private static readonly string[] PickNames = { "Large objects", "Medium objects", "Small objects", "NPCs", "Decals", "Barricades and structures" };

        public ViewFeature()
        {
            flagHandle = new MoveHandle(() => flagStart = EditorNavigation.flag.point, d => EditorNavigation.flag?.move(flagStart + d), LevelHierarchy.MarkDirty);
        }

        public override bool CapturesWorldMouse => EditorNavigation.isPathfinding && flagHandle.WantsMouse;

        public override void OnEditorUnloaded()
        {
            for (int i = 0; i < Pick.Length; i++) Pick[i] = true;
            navShapes.Clear();
            nearNav.Clear();
        }

        /// <summary>May the mouse select this? Used by the selection patch.</summary>
        public static bool CanPick(Transform t)
        {
            if (Array.TrueForAll(Pick, on => on)) return true;
            var asset = LevelObjects.getAsset(t);
            return asset != null ? Pick[(int)asset.type] : Pick[5];
        }

        public override void OnUpdate()
        {
            var flag = EditorNavigation.isPathfinding && !Collab.CollabSession.ViewOnly ? EditorNavigation.flag : null;
            flagHandle.Update(flag != null, flag?.point ?? Vector3.zero);
            if (Nav) DrawNav();
        }

        // ---- Navigation shapes of objects ----

        private struct Shape { public Mesh Mesh; public Matrix4x4 Local; }

        private readonly Dictionary<ObjectAsset, List<Shape>> navShapes = new Dictionary<ObjectAsset, List<Shape>>();
        private readonly List<(LevelObject o, float d)> nearNav = new List<(LevelObject, float)>();
        private float lastNavScan;
        private static Mesh cube;
        private static Material navMaterial;

        private List<Shape> NavOf(ObjectAsset a)
        {
            if (navShapes.TryGetValue(a, out var list)) return list;
            navShapes[a] = list = new List<Shape>();
            var prefab = a.navGameObject?.getOrLoad();
            if (prefab == null) return list;
            if (cube == null)
            {
                var go = GameObject.CreatePrimitive(PrimitiveType.Cube);
                cube = go.GetComponent<MeshFilter>().sharedMesh;
                UnityEngine.Object.Destroy(go);
            }
            var root = prefab.transform.worldToLocalMatrix;
            foreach (var c in prefab.GetComponentsInChildren<Collider>(true))
            {
                var local = root * c.transform.localToWorldMatrix;
                if (c is MeshCollider m && m.sharedMesh != null) list.Add(new Shape { Mesh = m.sharedMesh, Local = local });
                else if (c is BoxCollider b) list.Add(new Shape { Mesh = cube, Local = local * Matrix4x4.TRS(b.center, Quaternion.identity, b.size) });
            }
            return list;
        }

        private void DrawNav()
        {
            if (Time.realtimeSinceStartup - lastNavScan > 1f)
            {
                lastNavScan = Time.realtimeSinceStartup;
                nearNav.Clear();
                var cam = EditorApi.CameraPosition;
                foreach (var o in ObjectsAround(cam, 2))
                {
                    if (o.asset == null || o.transform == null) continue;
                    float d = (o.transform.position - cam).sqrMagnitude;
                    if (d < NavDistance * NavDistance && NavOf(o.asset).Count > 0) nearNav.Add((o, d));
                }
                nearNav.Sort((a, b) => a.d.CompareTo(b.d));
                if (nearNav.Count > MaxNav) nearNav.RemoveRange(MaxNav, nearNav.Count - MaxNav);
            }
            if (navMaterial == null) navMaterial = new Material(Shader.Find("Sprites/Default")) { color = new Color(0.25f, 0.7f, 1f, 0.35f), hideFlags = HideFlags.HideAndDontSave };
            foreach (var (o, _) in nearNav)
            {
                if (o.transform == null) continue;
                var world = o.transform.localToWorldMatrix;
                foreach (var s in NavOf(o.asset))
                    for (int sub = 0; sub < s.Mesh.subMeshCount; sub++)
                        Graphics.DrawMesh(s.Mesh, world * s.Local, navMaterial, 0, MainCamera.instance, sub, null, false, false);
            }
        }

        private static IEnumerable<LevelObject> ObjectsAround(Vector3 p, int regions)
        {
            if (LevelObjects.objects == null || !Regions.tryGetCoordinate(p, out byte cx, out byte cy)) yield break;
            for (int x = Mathf.Max(0, cx - regions); x <= Mathf.Min(Regions.WORLD_SIZE - 1, cx + regions); x++)
                for (int y = Mathf.Max(0, cy - regions); y <= Mathf.Min(Regions.WORLD_SIZE - 1, cy + regions); y++)
                    foreach (var o in LevelObjects.objects[x, y]) yield return o;
        }

        // ---- Regions ----

        private int regionX = -1, regionY = -1;
        private float lastCount;
        private string regionText = "";

        private readonly List<MeshFilter> filters = new List<MeshFilter>();

        private void CountRegion(byte x, byte y)
        {
            regionX = x;
            regionY = y;
            lastCount = Time.realtimeSinceStartup;
            long triangles = 0;
            var perAsset = new Dictionary<Guid, long>();
            foreach (var o in LevelObjects.objects[x, y])
            {
                if (o.transform == null) continue;
                if (!perAsset.TryGetValue(o.GUID, out long n))
                {
                    o.transform.GetComponentsInChildren(true, filters);
                    var lod = o.transform.GetComponentInChildren<LODGroup>(true);
                    var first = lod != null ? lod.GetLODs() : null;
                    foreach (var f in filters)
                    {
                        if (f.sharedMesh == null) continue;
                        // With LODs, only the nearest one counts.
                        if (first != null && first.Length > 0 && !Array.Exists(first[0].renderers, r => r != null && r.gameObject == f.gameObject)) continue;
                        for (int i = 0; i < f.sharedMesh.subMeshCount; i++) n += f.sharedMesh.GetIndexCount(i) / 3;
                    }
                    perAsset[o.GUID] = n;
                }
                triangles += n;
            }
            regionText = L.F("Region {0}, {1}: {2} objects, {3} trees, {4} buildables, {5:n0} triangles", x, y,
                LevelObjects.objects[x, y].Count, LevelGround.trees?[x, y].Count ?? 0, LevelObjects.buildables?[x, y].Count ?? 0, triangles);
        }

        public override void OnDrawGizmos()
        {
            if (!Borders) return;
            var cam = EditorApi.CameraPosition;
            if (!Regions.tryGetCoordinate(cam, out byte x, out byte y)) return;
            if (x != regionX || y != regionY || Time.realtimeSinceStartup - lastCount > 2f) CountRegion(x, y);
            var g = RuntimeGizmos.Get();
            float size = Regions.REGION_SIZE, h = EditorApi.GroundHeight(cam, cam.y) + 1f;
            var corner = new Vector3(Mathf.Floor(cam.x / size) * size, h, Mathf.Floor(cam.z / size) * size);
            for (int i = -1; i <= 2; i++)
            {
                g.Line(corner + new Vector3(i * size, 0f, -size), corner + new Vector3(i * size, 0f, size * 2f), Theme.TextDim, 0f, EGizmoLayer.World);
                g.Line(corner + new Vector3(-size, 0f, i * size), corner + new Vector3(size * 2f, 0f, i * size), Theme.TextDim, 0f, EGizmoLayer.World);
            }
            g.Box(corner + new Vector3(size / 2f, 0f, size / 2f), new Vector3(size, 0.5f, size), Theme.Accent, 0f, EGizmoLayer.World);
        }

        public override void OnOverlayGUI()
        {
            if (!Bum.IsEditorReady || Event.current.type != EventType.Repaint) return;
            if (Names && LocationDevkitNodeSystem.Get() != null)
                foreach (var n in LocationDevkitNodeSystem.Get().GetAllNodes())
                    if (n != null) Gui.WorldLabel(n.transform.position, Gui.Plain(n.locationName), n.isVisibleOnMap ? Theme.Accent : Theme.TextDim, 6000f);
        }

        public override void DrawWindow()
        {
            Gui.Section("Show in the world");
            Names = GUILayout.Toggle(Names, L.T("Place names"));
            Nav = GUILayout.Toggle(Nav, L.T("Navigation shapes of objects near you"));
            if (Nav) Gui.Hint("Blue is what zombies walk around or on. Objects without blue do not block them.");
            Borders = GUILayout.Toggle(Borders, L.T("Region borders"));
            if (Borders) GUILayout.Label(regionText, Gui.Wrap);

            Gui.Section("The mouse can select");
            for (int i = 0; i < Pick.Length; i++) Pick[i] = GUILayout.Toggle(Pick[i], L.T(PickNames[i]));

            Gui.Section("Navigation");
            if (!EditorNavigation.isPathfinding) Gui.Hint("Open Environment > Navigation and click a flag to move it with arrows.");
            else if (EditorNavigation.flag == null) Gui.Hint("Click a flag. Move arrows appear on it.");
            else
            {
                var p = EditorNavigation.flag.point;
                bool changed = false;
                GUILayout.BeginHorizontal();
                for (int axis = 0; axis < 3; axis++)
                {
                    float v = p[axis];
                    if (!Gui.CommitFloat("nav_p" + axis, ref v)) continue;
                    p[axis] = v;
                    changed = true;
                }
                GUILayout.EndHorizontal();
                if (changed) EditorNavigation.flag.move(p);
            }
            if (Collab.CollabSession.Instance?.IsActive == true) Gui.Hint("Navigation is not shared live. Friends get it when they download the map again.");
        }
    }

    /// <summary>Applies the "mouse can select" switches to clicks and box selection. Our own tools are not limited.</summary>
    [HarmonyPatch(typeof(EditorObjects), nameof(EditorObjects.addSelection))]
    internal static class PickPatch
    {
        internal static bool Bypass;

        static bool Prefix(Transform select) => Bypass || select == null || ViewFeature.CanPick(select);
    }
}
