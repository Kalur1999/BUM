using System;
using System.Collections.Generic;
using HarmonyLib;
using SDG.Framework.Devkit;
using SDG.Unturned;
using UnityEngine;

namespace BetterUnturnedMaps.Core
{
    /// <summary>Helpers around vanilla editor internals (camera, selection, object lookup).</summary>
    public static class EditorApi
    {
        private static readonly AccessTools.FieldRef<float> yawRef = SafeStaticRef<float>(typeof(EditorLook), "_yaw");
        private static readonly AccessTools.FieldRef<float> pitchRef = SafeStaticRef<float>(typeof(EditorLook), "_pitch");
        private static readonly AccessTools.FieldRef<List<EditorSelection>> objectSelectionRef =
            SafeStaticRef<List<EditorSelection>>(typeof(EditorObjects), "selection");

        public static readonly AccessTools.FieldRef<LevelObject, AssetReference<MaterialPaletteAsset>> CustomMaterialRef =
            AccessTools.FieldRefAccess<LevelObject, AssetReference<MaterialPaletteAsset>>("customMaterialOverride");
        public static readonly AccessTools.FieldRef<LevelObject, int> MaterialIndexRef =
            AccessTools.FieldRefAccess<LevelObject, int>("materialIndexOverride");
        public static readonly AccessTools.FieldRef<LevelObject, bool> OwnedCullingAllowedRef =
            AccessTools.FieldRefAccess<LevelObject, bool>("isOwnedCullingVolumeAllowed");

        private static AccessTools.FieldRef<T> SafeStaticRef<T>(Type t, string name)
        {
            try { return AccessTools.StaticFieldRefAccess<T>(AccessTools.Field(t, name)); }
            catch (Exception e)
            {
                Log.Exception(e, "Missing static field " + t.Name + "." + name);
                return null;
            }
        }

        public static Camera Camera => MainCamera.instance;

        /// <summary>Editor rig root (EditorMovement/EditorLook live on the camera's parent).</summary>
        public static Transform Rig => MainCamera.instance != null ? MainCamera.instance.transform.parent : null;

        public static Vector3 CameraPosition => MainCamera.instance != null ? MainCamera.instance.transform.position : Vector3.zero;
        public static Quaternion CameraRotation => MainCamera.instance != null ? MainCamera.instance.transform.rotation : Quaternion.identity;
        public static float Yaw => yawRef != null ? yawRef() : 0f;
        public static float Pitch => pitchRef != null ? pitchRef() : 0f;

        /// <summary>Move the editor camera. Yaw/pitch optional.</summary>
        public static void Teleport(Vector3 position, float? yaw = null, float? pitch = null)
        {
            var rig = Rig;
            if (rig == null) return;
            rig.position = position;
            if (yaw.HasValue && yawRef != null)
            {
                yawRef() = yaw.Value;
                rig.rotation = Quaternion.Euler(0f, yaw.Value, 0f);
            }
            if (pitch.HasValue && pitchRef != null)
            {
                pitchRef() = Mathf.Clamp(pitch.Value, -90f, 90f);
                MainCamera.instance.transform.localRotation = Quaternion.Euler(pitchRef(), 0f, 0f);
            }
        }

        /// <summary>Fly the camera to look at a point from a distance, keeping current heading.</summary>
        public static void FocusOn(Vector3 target, float distance = 20f)
        {
            if (MainCamera.instance == null) return;
            float yaw = Yaw;
            float pitch = 35f;
            var rot = Quaternion.Euler(pitch, yaw, 0f);
            Teleport(target - rot * Vector3.forward * distance, yaw, pitch);
        }

        // EditorInteract is internal; read its static properties through compiled delegates.
        private static readonly Type interactType = AccessTools.TypeByName("SDG.Unturned.EditorInteract");
        private static readonly Func<Ray> rayGetter = Getter<Ray>("ray");
        private static readonly Func<RaycastHit> worldHitGetter = Getter<RaycastHit>("worldHit");
        private static readonly Func<bool> flyingGetter = Getter<bool>("isFlying");

        private static Func<T> Getter<T>(string name)
        {
            try
            {
                var m = AccessTools.PropertyGetter(interactType, name);
                return (Func<T>)Delegate.CreateDelegate(typeof(Func<T>), m);
            }
            catch (Exception e)
            {
                Log.Exception(e, "EditorInteract." + name);
                return () => default;
            }
        }

        public static Ray CursorRay => rayGetter();
        /// <summary>True while the user holds right mouse to fly the camera.</summary>
        public static bool IsFlying => flyingGetter();

        private static readonly System.Reflection.FieldInfo interactInstance = AccessTools.Field(interactType, "instance");
        private static readonly System.Reflection.FieldInfo activeToolField = AccessTools.Field(interactType, "activeTool");
        private static readonly System.Reflection.MethodInfo terrainRadius = AccessTools.PropertyGetter(typeof(TerrainEditor), "brushRadius");
        private static readonly System.Reflection.MethodInfo terrainFalloff = AccessTools.PropertyGetter(typeof(TerrainEditor), "brushFalloff");

        /// <summary>The terrain, foliage or selection tool in use (null = none).</summary>
        public static object ActiveTool
        {
            get
            {
                var i = interactInstance?.GetValue(null);
                return i == null ? null : activeToolField?.GetValue(i);
            }
        }

        /// <summary>Size of the brush in use. False when no brush is out.</summary>
        public static bool TryGetBrush(out float radius, out float falloff)
        {
            radius = falloff = 0f;
            var tool = ActiveTool;
            if (tool is TerrainEditor && TerrainEditor.toolMode != TerrainEditor.EDevkitLandscapeToolMode.TILE)
            {
                radius = (float)terrainRadius.Invoke(tool, null);
                falloff = (float)terrainFalloff.Invoke(tool, null);
            }
            else if (tool != null && tool.GetType().Name == "FoliageEditor" && Convert.ToInt32(AccessTools.Field(tool.GetType(), "mode").GetValue(tool)) == 0)
            {
                radius = SDG.Framework.Devkit.Tools.DevkitFoliageToolOptions.instance.brushRadius;
                falloff = SDG.Framework.Devkit.Tools.DevkitFoliageToolOptions.instance.brushFalloff;
            }
            return radius > 0f;
        }

        /// <summary>False while typing in any text field (ours or vanilla), so raw-key hotkeys stay quiet.</summary>
        public static bool KeysAllowed
        {
            get
            {
                if (BetterUnturnedMaps.UI.Gui.TypingInOurField) return false;
                try { return Glazier.Get().ShouldGameProcessKeyDown; }
                catch { return true; }
            }
        }

        public static bool TryGetCursorHit(out RaycastHit hit)
        {
            hit = worldHitGetter();
            return hit.transform != null;
        }

        public static float GroundHeight(Vector3 pos, float fallback)
        {
            var start = new Vector3(pos.x, 2048f, pos.z);
            if (Physics.Raycast(start, Vector3.down, out var hit, 4096f, RayMasks.GROUND | RayMasks.GROUND2))
                return hit.point.y;
            if (SDG.Framework.Landscapes.Landscape.getWorldHeight(pos, out var h)) return h;
            return fallback;
        }

        // ---- Level objects -----------------------------------------------------------------

        public static IEnumerable<LevelObject> AllObjects()
        {
            var objects = LevelObjects.objects;
            if (objects == null) yield break;
            for (int x = 0; x < Regions.WORLD_SIZE; x++)
                for (int y = 0; y < Regions.WORLD_SIZE; y++)
                {
                    var list = objects[x, y];
                    if (list == null) continue;
                    for (int i = 0; i < list.Count; i++)
                        yield return list[i];
                }
        }

        public static IEnumerable<LevelBuildableObject> AllBuildables()
        {
            var b = LevelObjects.buildables;
            if (b == null) yield break;
            for (int x = 0; x < Regions.WORLD_SIZE; x++)
                for (int y = 0; y < Regions.WORLD_SIZE; y++)
                {
                    var list = b[x, y];
                    if (list == null) continue;
                    for (int i = 0; i < list.Count; i++)
                        yield return list[i];
                }
        }

        public static LevelObject FindObject(uint instanceId) => LevelObjects.FindLevelObjectByInstanceId(instanceId);

        public static LevelObject FindObject(Transform t)
        {
            if (t == null || LevelObjects.objects == null) return null;
            if (!Regions.tryGetCoordinate(t.position, out var x, out var y)) return null;
            var list = LevelObjects.objects[x, y];
            for (int i = 0; i < list.Count; i++)
                if (list[i].transform == t) return list[i];
            // Object may sit in a neighbouring region list if it was moved without transformObject.
            for (int dx = -1; dx <= 1; dx++)
                for (int dy = -1; dy <= 1; dy++)
                {
                    int rx = x + dx, ry = y + dy;
                    if ((dx == 0 && dy == 0) || rx < 0 || ry < 0 || rx >= Regions.WORLD_SIZE || ry >= Regions.WORLD_SIZE) continue;
                    var l = LevelObjects.objects[rx, ry];
                    for (int i = 0; i < l.Count; i++)
                        if (l[i].transform == t) return l[i];
                }
            return null;
        }

        public static string ObjectName(LevelObject o)
        {
            if (o == null) return "?";
            if (o.asset != null) return o.asset.objectName ?? o.asset.name;
            return "Missing " + o.GUID.ToString("N");
        }

        public static Vector3 ObjectPosition(LevelObject o)
        {
            if (o.transform != null) return o.transform.position;
            if (o.placeholderTransform != null) return o.placeholderTransform.position;
            return Vector3.zero;
        }

        private static readonly Dictionary<string, Bounds> localBounds = new Dictionary<string, Bounds>();

        /// <summary>Size of an object in its own space, from its meshes. Worked out once per kind of object.</summary>
        public static Bounds LocalBounds(Transform t, string key)
        {
            if (localBounds.TryGetValue(key, out var all)) return all;
            bool first = true;
            foreach (var mf in t.GetComponentsInChildren<MeshFilter>(true))
            {
                if (mf.sharedMesh == null) continue;
                var m = t.worldToLocalMatrix * mf.transform.localToWorldMatrix;
                var b = mf.sharedMesh.bounds;
                for (int i = 0; i < 8; i++)
                {
                    var corner = m.MultiplyPoint3x4(b.center + Vector3.Scale(b.extents, new Vector3((i & 1) * 2 - 1, (i >> 1 & 1) * 2 - 1, (i >> 2) * 2 - 1)));
                    if (first) all = new Bounds(corner, Vector3.zero);
                    else all.Encapsulate(corner);
                    first = false;
                }
            }
            if (first) all = new Bounds(Vector3.zero, Vector3.one);
            return localBounds[key] = all;
        }

        // ---- Private vanilla helpers ----------------------------------------------------------

        private static readonly System.Reflection.MethodInfo reapplyMaterials = AccessTools.Method(typeof(LevelObject), "ReapplyMaterialOverrides");
        private static readonly System.Reflection.MethodInfo deselectRoad = AccessTools.Method(typeof(EditorRoads), "deselect");
        private static readonly System.Reflection.FieldInfo foliageTiles = AccessTools.Field(typeof(SDG.Framework.Foliage.FoliageSystem), "tiles");

        /// <summary>Show an object's custom material after changing it.</summary>
        public static void ReapplyMaterials(LevelObject lo)
        {
            try { reapplyMaterials?.Invoke(lo, null); }
            catch (Exception e) { Log.Warn("Material of " + lo.GUID + ": " + e.Message); }
        }

        /// <summary>Let go of the selected road first, or the vanilla tool keeps pointing at a removed one.</summary>
        public static void DeselectRoad()
        {
            try { deselectRoad?.Invoke(null, null); }
            catch (Exception e) { Log.Warn("Road deselect: " + e.Message); }
        }

        /// <summary>Every foliage tile in the map, or null.</summary>
        public static Dictionary<SDG.Framework.Foliage.FoliageCoord, SDG.Framework.Foliage.FoliageTile> FoliageTiles =>
            foliageTiles?.GetValue(null) as Dictionary<SDG.Framework.Foliage.FoliageCoord, SDG.Framework.Foliage.FoliageTile>;

        // ---- Selection ----------------------------------------------------------------------

        public static List<EditorSelection> ObjectSelection => objectSelectionRef?.Invoke();

        public static void SelectObjects(IEnumerable<Transform> transforms, bool additive)
        {
            var sel = ObjectSelection;
            if (sel == null) return;
            if (!additive)
            {
                var copy = new List<EditorSelection>(sel);
                foreach (var s in copy)
                    if (s.transform != null) EditorObjects.removeSelection(s.transform);
                sel.Clear();
            }
            Features.PickPatch.Bypass = true;
            try
            {
                foreach (var t in transforms)
                    if (t != null && !EditorObjects.containsSelection(t))
                        EditorObjects.addSelection(t);
            }
            finally { Features.PickPatch.Bypass = false; }
        }

        public static void SelectDevkit(IEnumerable<GameObject> gos, bool additive)
        {
            if (!additive) DevkitSelectionManager.clear();
            foreach (var go in gos)
                if (go != null) DevkitSelectionManager.add(new DevkitSelection(go, null));
        }

        // ---- Devkit hierarchy ---------------------------------------------------------------

        public static IEnumerable<IDevkitHierarchyItem> DevkitItems()
        {
            var h = LevelHierarchy.instance;
            if (h?.items == null) yield break;
            // Copy: callers may modify the hierarchy while iterating.
            var copy = h.items.ToArray();
            foreach (var i in copy) yield return i;
        }

        public static string DevkitItemName(IDevkitHierarchyItem item)
        {
            if (item == null) return "?";
            string n = item.GetType().Name;
            if (item is LocationDevkitNode loc && !string.IsNullOrEmpty(loc.locationName)) n += " \"" + loc.locationName + "\"";
            return n;
        }

        public static Vector3 DevkitPosition(IDevkitHierarchyItem item)
        {
            if (item is Component c && c != null) return c.transform.position;
            return Vector3.zero;
        }

        public static string MapName => Level.info?.name ?? "";
    }
}
