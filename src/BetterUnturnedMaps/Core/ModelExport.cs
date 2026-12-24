using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using SDG.Unturned;
using UnityEngine;
using UnityEngine.Rendering;

namespace BetterUnturnedMaps.Core
{
    /// <summary>Saves objects as one .obj model with its textures, for Blender or Unity.</summary>
    public static class ModelExport
    {
        /// <summary>Returns the number of triangles written.</summary>
        public static int Save(IEnumerable<Transform> objects, string folder, string name)
        {
            var list = objects.Where(t => t != null).ToList();
            if (list.Count == 0) throw new InvalidOperationException("nothing selected");
            Directory.CreateDirectory(folder);
            var origin = new Vector3(list.Average(t => t.position.x), list.Min(t => t.position.y), list.Average(t => t.position.z));
            var materials = new Dictionary<Material, string>();
            int triangles = 0, first = 1, group = 0;
            using (var w = new StreamWriter(Path.Combine(folder, name + ".obj"), false, new UTF8Encoding(false)))
            {
                w.WriteLine("mtllib " + name + ".mtl");
                foreach (var t in list)
                    foreach (var r in t.GetComponentsInChildren<MeshRenderer>(true))
                    {
                        if (!Shown(r.transform, t) || !NearestLod(r) || !r.TryGetComponent<MeshFilter>(out var filter) || filter.sharedMesh == null) continue;
                        var mesh = filter.sharedMesh;
                        var data = MeshData.Read(mesh);
                        var m = r.transform.localToWorldMatrix;
                        var normals = m.inverse.transpose;
                        w.WriteLine("o " + Clean(t.name) + "_" + group++);
                        for (int i = 0; i < data.Positions.Length; i++)
                        {
                            // Unity is left-handed, .obj is not: x is mirrored and the triangles are turned around.
                            var p = m.MultiplyPoint3x4(data.Positions[i]) - origin;
                            w.WriteLine(Row("v", -p.x, p.y, p.z));
                        }
                        foreach (var uv in data.Uvs) w.WriteLine(Row("vt", uv.x, uv.y));
                        foreach (var n0 in data.Normals)
                        {
                            var n = normals.MultiplyVector(n0).normalized;
                            w.WriteLine(Row("vn", -n.x, n.y, n.z));
                        }
                        bool flip = m.determinant < 0f;
                        var mats = r.sharedMaterials;
                        for (int s = 0; s < mesh.subMeshCount; s++)
                        {
                            var sub = mesh.GetSubMesh(s);
                            if (sub.topology != MeshTopology.Triangles) continue;
                            var mat = mats.Length == 0 ? null : mats[Mathf.Min(s, mats.Length - 1)];
                            if (mat != null)
                            {
                                if (!materials.TryGetValue(mat, out string id)) materials[mat] = id = Clean(mat.name) + "_" + materials.Count;
                                w.WriteLine("usemtl " + id);
                            }
                            for (int i = sub.indexStart; i + 2 < sub.indexStart + sub.indexCount; i += 3)
                            {
                                int a = first + data.Indices[i] + sub.baseVertex, b = first + data.Indices[i + 1] + sub.baseVertex, c = first + data.Indices[i + 2] + sub.baseVertex;
                                if (flip) (b, c) = (c, b);
                                w.WriteLine("f " + a + "/" + a + "/" + a + " " + c + "/" + c + "/" + c + " " + b + "/" + b + "/" + b);
                                triangles++;
                            }
                        }
                        first += data.Positions.Length;
                    }
            }
            var mtl = new StringBuilder();
            foreach (var kv in materials)
            {
                var color = kv.Key.HasProperty("_Color") ? kv.Key.color : Color.white;
                mtl.AppendLine("newmtl " + kv.Value).AppendLine(Row("Kd", color.r, color.g, color.b));
                if (!(kv.Key.HasProperty("_MainTex") && kv.Key.mainTexture is Texture2D tex)) continue;
                File.WriteAllBytes(Path.Combine(folder, kv.Value + ".png"), Png(tex));
                mtl.AppendLine("map_Kd " + kv.Value + ".png");
            }
            File.WriteAllText(Path.Combine(folder, name + ".mtl"), mtl.ToString());
            return triangles;
        }

        /// <summary>The game switches far objects off, so only look at the parts below the object itself.</summary>
        private static bool Shown(Transform part, Transform root)
        {
            for (; part != root; part = part.parent) if (!part.gameObject.activeSelf) return false;
            return true;
        }

        private static bool NearestLod(Renderer r)
        {
            var g = r.GetComponentInParent<LODGroup>(true);
            if (g == null) return true;
            var lods = g.GetLODs();
            for (int i = 0; i < lods.Length; i++) if (Array.IndexOf(lods[i].renderers, r) >= 0) return i == 0;
            return true;
        }

        private static string Row(string head, params float[] v) => head + string.Concat(v.Select(f => " " + f.ToString("0.######", CultureInfo.InvariantCulture)));

        private static string Clean(string s) => new string(s.Select(c => char.IsLetterOrDigit(c) && c < 128 ? c : '_').ToArray());

        /// <summary>Game textures cannot be read directly, so draw them first.</summary>
        private static byte[] Png(Texture2D tex)
        {
            var rt = RenderTexture.GetTemporary(tex.width, tex.height, 0, RenderTextureFormat.ARGB32, RenderTextureReadWrite.sRGB);
            var before = RenderTexture.active;
            Texture2D copy = null;
            try
            {
                Graphics.Blit(tex, rt);
                RenderTexture.active = rt;
                copy = new Texture2D(tex.width, tex.height, TextureFormat.RGBA32, false);
                copy.ReadPixels(new Rect(0, 0, tex.width, tex.height), 0, 0);
                return copy.EncodeToPNG();
            }
            finally
            {
                RenderTexture.active = before;
                RenderTexture.ReleaseTemporary(rt);
                if (copy != null) UnityEngine.Object.DestroyImmediate(copy);
            }
        }

        private sealed class MeshData
        {
            public Vector3[] Positions, Normals;
            public Vector2[] Uvs;
            public int[] Indices;

            public static MeshData Read(Mesh mesh)
            {
                var d = new MeshData();
                int n = mesh.vertexCount;
                if (mesh.isReadable)
                {
                    d.Positions = mesh.vertices;
                    d.Normals = mesh.normals;
                    d.Uvs = mesh.uv;
                    // Raw indices, so base vertices are added in one place.
                    d.Indices = new int[Enumerable.Range(0, mesh.subMeshCount).Max(s => mesh.GetSubMesh(s).indexStart + mesh.GetSubMesh(s).indexCount)];
                    for (int s = 0; s < mesh.subMeshCount; s++) mesh.GetIndices(s, false).CopyTo(d.Indices, mesh.GetSubMesh(s).indexStart);
                }
                else
                {
                    // Most game meshes live only on the graphics card.
                    var streams = new byte[mesh.vertexBufferCount][];
                    for (int s = 0; s < streams.Length; s++)
                        using (var buffer = mesh.GetVertexBuffer(s))
                        {
                            streams[s] = new byte[buffer.count * buffer.stride];
                            buffer.GetData(streams[s]);
                        }
                    d.Positions = Read(mesh, streams, VertexAttribute.Position, n).Select(v => (Vector3)v).ToArray();
                    d.Normals = Read(mesh, streams, VertexAttribute.Normal, n).Select(v => (Vector3)v).ToArray();
                    d.Uvs = Read(mesh, streams, VertexAttribute.TexCoord0, n).Select(v => (Vector2)v).ToArray();
                    using (var buffer = mesh.GetIndexBuffer())
                    {
                        var raw = new byte[buffer.count * buffer.stride];
                        buffer.GetData(raw);
                        d.Indices = new int[buffer.count];
                        for (int i = 0; i < d.Indices.Length; i++) d.Indices[i] = buffer.stride == 2 ? BitConverter.ToUInt16(raw, i * 2) : BitConverter.ToInt32(raw, i * 4);
                    }
                }
                if (d.Normals.Length != n) d.Normals = Enumerable.Repeat(Vector3.up, n).ToArray();
                if (d.Uvs.Length != n) d.Uvs = new Vector2[n];
                return d;
            }

            private static Vector4[] Read(Mesh mesh, byte[][] streams, VertexAttribute attribute, int count)
            {
                if (!mesh.HasVertexAttribute(attribute)) return new Vector4[0];
                int stream = mesh.GetVertexAttributeStream(attribute), offset = mesh.GetVertexAttributeOffset(attribute);
                int stride = mesh.GetVertexBufferStride(stream), size = Mathf.Min(4, mesh.GetVertexAttributeDimension(attribute));
                var format = mesh.GetVertexAttributeFormat(attribute);
                var raw = streams[stream];
                var r = new Vector4[count];
                for (int i = 0; i < count; i++)
                    for (int k = 0; k < size; k++)
                    {
                        int at = i * stride + offset;
                        switch (format)
                        {
                            case VertexAttributeFormat.Float32: r[i][k] = BitConverter.ToSingle(raw, at + k * 4); break;
                            case VertexAttributeFormat.Float16: r[i][k] = Mathf.HalfToFloat(BitConverter.ToUInt16(raw, at + k * 2)); break;
                            case VertexAttributeFormat.SNorm8: r[i][k] = Mathf.Max(-1f, (sbyte)raw[at + k] / 127f); break;
                            case VertexAttributeFormat.UNorm8: r[i][k] = raw[at + k] / 255f; break;
                            case VertexAttributeFormat.SNorm16: r[i][k] = Mathf.Max(-1f, BitConverter.ToInt16(raw, at + k * 2) / 32767f); break;
                            case VertexAttributeFormat.UNorm16: r[i][k] = BitConverter.ToUInt16(raw, at + k * 2) / 65535f; break;
                            default: throw new NotSupportedException("mesh format " + format);
                        }
                    }
                return r;
            }
        }
    }
}
