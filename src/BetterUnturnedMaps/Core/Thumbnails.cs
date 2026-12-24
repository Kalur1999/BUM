using System;
using System.Collections.Generic;
using System.Diagnostics;
using SDG.Framework.Foliage;
using SDG.Unturned;
using UnityEngine;
using UnityEngine.Rendering;

namespace BetterUnturnedMaps.Core
{
    /// <summary>Small pictures of objects, buildables and foliage, drawn from their models without placing them in the map.</summary>
    public static class Thumbnails
    {
        public sealed class Thumb
        {
            public Texture2D Picture; // null = nothing to show
            public Vector3 Size;      // metres
            internal int LastUsed;
        }

        private struct Part
        {
            public Mesh Mesh;
            public Matrix4x4 Matrix;
            public Material[] Materials;
        }

        private const int Pixels = 128, MaxCached = 700, Layer = 14, BudgetMs = 3;
        private static readonly Vector3 Stage = new Vector3(0f, -6000f, 0f);
        private static readonly Dictionary<Asset, Thumb> cache = new Dictionary<Asset, Thumb>();
        private static readonly List<Asset> wanted = new List<Asset>();
        private static Camera camera;
        private static Light light;
        private static int slot;

        /// <summary>The picture, or null while it is still waiting to be drawn.</summary>
        public static Thumb Get(Asset a)
        {
            if (cache.TryGetValue(a, out var t))
            {
                t.LastUsed = Time.frameCount;
                return t;
            }
            if (!wanted.Contains(a)) wanted.Add(a);
            return null;
        }

        /// <summary>Draw a few of the pictures asked for since last frame.</summary>
        public static void Tick()
        {
            if (wanted.Count == 0) return;
            var sw = Stopwatch.StartNew();
            slot = 0;
            foreach (var a in wanted)
            {
                if (sw.ElapsedMilliseconds > BudgetMs) break;
                Thumb t;
                try { t = Render(a); }
                catch (Exception e)
                {
                    Log.Exception(e, "Picture of " + a.name);
                    t = new Thumb();
                }
                t.LastUsed = Time.frameCount;
                cache[a] = t;
            }
            wanted.Clear(); // tiles still on screen ask again
            if (cache.Count > MaxCached) DropOldest();
        }

        public static void Clear()
        {
            foreach (var t in cache.Values) if (t.Picture != null) UnityEngine.Object.Destroy(t.Picture);
            cache.Clear();
            wanted.Clear();
        }

        private static void DropOldest()
        {
            var list = new List<KeyValuePair<Asset, Thumb>>(cache);
            list.Sort((x, y) => x.Value.LastUsed.CompareTo(y.Value.LastUsed));
            for (int i = 0; i < MaxCached / 4; i++)
            {
                if (list[i].Value.Picture != null) UnityEngine.Object.Destroy(list[i].Value.Picture);
                cache.Remove(list[i].Key);
            }
        }

        // ---- Collecting meshes ------------------------------------------------------------------

        private static List<Part> PartsOf(Asset a)
        {
            var parts = new List<Part>();
            var upright = Matrix4x4.Rotate(Quaternion.Euler(-90f, 0f, 0f)); // Unturned models lie on their back
            switch (a)
            {
                case ObjectAsset o: AddPrefab(parts, o.GetOrLoadModel(true), upright); break;
                case ItemBarricadeAsset b: AddPrefab(parts, b.barricade, upright); break;
                case ItemStructureAsset s: AddPrefab(parts, s.structure, upright); break;
                case ItemAsset i: AddPrefab(parts, i.item, upright); break;
                case VehicleAsset v: AddPrefab(parts, v.GetOrLoadModel(), upright); break;
                case AnimalAsset an: AddPrefab(parts, an.client, Matrix4x4.identity); break;
                case ResourceAsset tree: AddPrefab(parts, tree.modelGameObject, Matrix4x4.identity); break;
                case FoliageResourceInfoAsset r: AddPrefab(parts, Assets.find(r.resource)?.modelGameObject, Matrix4x4.identity); break;
                case FoliageObjectInfoAsset fo:
                    var inner = Assets.find(fo.obj);
                    if (inner != null) AddPrefab(parts, inner.GetOrLoadModel(true), upright);
                    break;
                case FoliageInstancedMeshInfoAsset m:
                    var mesh = Assets.load(m.mesh);
                    var mat = Assets.load(m.material);
                    if (mesh != null && mat != null) parts.Add(new Part { Mesh = mesh, Matrix = Matrix4x4.identity, Materials = new[] { mat } });
                    break;
            }
            return parts;
        }

        private static void AddPrefab(List<Part> parts, GameObject prefab, Matrix4x4 root)
        {
            if (prefab == null) return;
            var toRoot = root * prefab.transform.worldToLocalMatrix;
            var skip = new HashSet<Renderer>();
            foreach (var g in prefab.GetComponentsInChildren<LODGroup>(true))
            {
                var lods = g.GetLODs();
                for (int i = 1; i < lods.Length; i++)
                    foreach (var r in lods[i].renderers)
                        if (r != null && Array.IndexOf(lods[0].renderers, r) < 0) skip.Add(r);
            }
            foreach (var r in prefab.GetComponentsInChildren<Renderer>(true))
            {
                if (skip.Contains(r) || !r.enabled || !ActiveUnder(r.transform, prefab.transform)) continue;
                Mesh mesh = null;
                if (r is SkinnedMeshRenderer s) mesh = s.sharedMesh;
                else if (r is MeshRenderer && r.TryGetComponent<MeshFilter>(out var filter)) mesh = filter.sharedMesh;
                if (mesh == null) continue;
                parts.Add(new Part { Mesh = mesh, Matrix = toRoot * r.transform.localToWorldMatrix, Materials = r.sharedMaterials });
            }
        }

        private static bool ActiveUnder(Transform t, Transform root)
        {
            for (; t != null && t != root; t = t.parent) if (!t.gameObject.activeSelf) return false;
            return true;
        }

        private static Bounds BoundsOf(List<Part> parts)
        {
            var all = new Bounds();
            bool first = true;
            foreach (var p in parts)
            {
                var b = p.Mesh.bounds;
                for (int i = 0; i < 8; i++)
                {
                    var corner = b.center + Vector3.Scale(b.extents, new Vector3((i & 1) * 2 - 1, (i >> 1 & 1) * 2 - 1, (i >> 2) * 2 - 1));
                    corner = p.Matrix.MultiplyPoint3x4(corner);
                    if (first) all = new Bounds(corner, Vector3.zero);
                    else all.Encapsulate(corner);
                    first = false;
                }
            }
            return all;
        }

        // ---- Drawing ----------------------------------------------------------------------------

        private static void EnsureCamera()
        {
            if (camera != null) return;
            var go = new GameObject("BUM thumbnails") { hideFlags = HideFlags.HideAndDontSave };
            camera = go.AddComponent<Camera>();
            camera.enabled = false;
            camera.cullingMask = 1 << Layer;
            camera.clearFlags = CameraClearFlags.SolidColor;
            camera.fieldOfView = 30f;
            camera.renderingPath = RenderingPath.Forward;
            camera.allowHDR = false;
            var lightGo = new GameObject("Light");
            lightGo.transform.SetParent(go.transform, false);
            lightGo.transform.localRotation = Quaternion.Euler(20f, -35f, 0f);
            light = lightGo.AddComponent<Light>();
            light.type = LightType.Directional;
            light.cullingMask = 1 << Layer;
            light.intensity = 0.9f;
            light.enabled = false;
        }

        private static Thumb Render(Asset a)
        {
            var thumb = new Thumb();
            var parts = PartsOf(a);
            if (parts.Count == 0) return thumb;
            var bounds = BoundsOf(parts);
            thumb.Size = bounds.size;
            float radius = Mathf.Max(bounds.extents.magnitude, 0.01f);
            EnsureCamera();
            camera.backgroundColor = UI.Theme.FieldBg; // same as the tile, so soft edges stay clean
            // Meshes queued for a camera stay queued until the frame ends, so every picture gets its own spot.
            var offset = Stage + Vector3.right * (slot++ * 4000f) - bounds.center;
            foreach (var p in parts)
                for (int i = 0; i < p.Mesh.subMeshCount && p.Materials.Length > 0; i++)
                {
                    var mat = p.Materials[Mathf.Min(i, p.Materials.Length - 1)];
                    if (mat != null) Graphics.DrawMesh(p.Mesh, Matrix4x4.Translate(offset) * p.Matrix, mat, Layer, camera, i, null, ShadowCastingMode.Off, false);
                }
            var rot = Quaternion.Euler(24f, 215f, 0f);
            float distance = radius / Mathf.Sin(camera.fieldOfView * 0.5f * Mathf.Deg2Rad);
            camera.transform.SetPositionAndRotation(offset + bounds.center - rot * Vector3.forward * distance, rot);
            camera.nearClipPlane = Mathf.Max(0.01f, distance - radius * 1.1f);
            camera.farClipPlane = distance + radius * 1.1f;

            var rt = RenderTexture.GetTemporary(Pixels * 2, Pixels * 2, 24, RenderTextureFormat.ARGB32, RenderTextureReadWrite.sRGB, 4);
            rt.filterMode = FilterMode.Bilinear;
            var small = RenderTexture.GetTemporary(Pixels, Pixels, 0, RenderTextureFormat.ARGB32, RenderTextureReadWrite.sRGB);
            var active = RenderTexture.active;
            bool fog = RenderSettings.fog;
            var mode = RenderSettings.ambientMode;
            Color sky = RenderSettings.ambientSkyColor, equator = RenderSettings.ambientEquatorColor, ground = RenderSettings.ambientGroundColor;
            try
            {
                RenderSettings.fog = false;
                RenderSettings.ambientMode = AmbientMode.Trilight;
                RenderSettings.ambientSkyColor = new Color(0.62f, 0.62f, 0.62f);
                RenderSettings.ambientEquatorColor = new Color(0.5f, 0.5f, 0.5f);
                RenderSettings.ambientGroundColor = new Color(0.38f, 0.38f, 0.38f);
                LevelLighting.setEnabled(false);
                light.enabled = true;
                camera.targetTexture = rt;
                camera.Render();
                Graphics.Blit(rt, small); // drawn at double size: fine leaves come out smooth
                // Copied on the graphics card: reading it back would make the game wait for it.
                var tex = new Texture2D(Pixels, Pixels, TextureFormat.RGBA32, false) { hideFlags = HideFlags.HideAndDontSave, wrapMode = TextureWrapMode.Clamp };
                tex.Apply(false, true);
                Graphics.CopyTexture(small, tex);
                thumb.Picture = tex;
            }
            finally
            {
                camera.targetTexture = null;
                RenderTexture.active = active;
                RenderTexture.ReleaseTemporary(rt);
                RenderTexture.ReleaseTemporary(small);
                light.enabled = false;
                LevelLighting.setEnabled(true);
                RenderSettings.fog = fog;
                RenderSettings.ambientMode = mode;
                RenderSettings.ambientSkyColor = sky;
                RenderSettings.ambientEquatorColor = equator;
                RenderSettings.ambientGroundColor = ground;
            }
            return thumb;
        }
    }
}
