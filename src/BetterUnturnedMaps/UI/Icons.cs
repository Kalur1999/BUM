using System.Collections.Generic;
using System.Globalization;
using UnityEngine;

namespace BetterUnturnedMaps.UI
{
    /// <summary>Line icons on a 24x24 grid, drawn into textures at first use.</summary>
    public static class Icons
    {
        // "x,y x,y ..." is a line; "o cx,cy,r" is a circle; "a cx,cy,r,from,to" is an arc in degrees. Split by '|'.
        private static readonly Dictionary<string, string> Shapes = new Dictionary<string, string>
        {
            ["coop"] = "o 9,8,3.5|a 9,20,6.5,180,360|a 16,8.2,3.3,-80,80|a 15.5,20,6,-65,0",
            ["chat"] = "4,5 20,5 20,16 11,16 7,20 7,16 4,16 4,5",
            ["browse"] = "4,4 10,4 10,10 4,10 4,4|14,4 20,4 20,10 14,10 14,4|4,14 10,14 10,20 4,20 4,14|14,14 20,14 20,20 14,20 14,14",
            ["move"] = "12,3 12,21|3,12 21,12|9.5,5.5 12,3 14.5,5.5|9.5,18.5 12,21 14.5,18.5|5.5,9.5 3,12 5.5,14.5|18.5,9.5 21,12 18.5,14.5",
            ["clip"] = "8,8 20,8 20,20 8,20 8,8|16,8 16,4 4,4 4,16 8,16",
            ["terrain"] = "2.5,19 9,7 13,14 15.5,10 21.5,19 2.5,19",
            ["spawn"] = "a 12,10,6.5,165,375|5.7,11.7 12,21 18.3,11.7|o 12,10,2",
            ["light"] = "o 12,12,4|12,2.5 12,5|12,19 12,21.5|2.5,12 5,12|19,12 21.5,12|5.3,5.3 7,7|17,17 18.7,18.7|5.3,18.7 7,17|17,7 18.7,5.3",
            ["search"] = "o 10.5,10.5,6.5|15.5,15.5 20.5,20.5",
            ["assets"] = "12,3 12,14|7.5,10 12,14.5 16.5,10|4,16 4,20 20,20 20,16",
            ["mark"] = "6,3 18,3 18,21 12,16 6,21 6,3",
            ["backup"] = "4,4 4,9 9,9|a 12,12,8,-158,170|12,8 12,12.5 15,14.5",
            ["stats"] = "5,20 5,11|12,20 12,4|19,20 19,14",
            ["help"] = "o 12,12,9|a 12,9.6,2.7,180,400|14.1,11.3 12,13.2 12,14.4|12,17.2 12,17.4",
            ["star"] = "12,3 14.7,9 21,9.7 16.3,14 17.6,20.4 12,17.1 6.4,20.4 7.7,14 3,9.7 9.3,9 12,3",
            ["eye"] = "2.5,12 6,8 12,5.8 18,8 21.5,12 18,16 12,18.2 6,16 2.5,12|o 12,12,2.7",
        };

        private static readonly Dictionary<string, Texture2D> cache = new Dictionary<string, Texture2D>();

        public static void Draw(Rect r, string name, Color color)
        {
            if (name == null || Event.current.type != EventType.Repaint) return;
            var tex = Get(name);
            if (tex == null) return;
            var prev = GUI.color;
            GUI.color = new Color(color.r, color.g, color.b, color.a * prev.a);
            GUI.DrawTexture(r, tex);
            GUI.color = prev;
        }

        private static Texture2D Get(string name)
        {
            if (cache.TryGetValue(name, out var t) && t != null) return t;
            if (!Shapes.TryGetValue(name, out var shape)) return null;
            const int s = 48;
            var segs = Parse(shape);
            var px = new Color[s * s];
            for (int y = 0; y < s; y++)
                for (int x = 0; x < s; x++)
                {
                    var p = new Vector2((x + 0.5f) * 24f / s, 24f - (y + 0.5f) * 24f / s);
                    float d = 99f;
                    foreach (var g in segs) d = Mathf.Min(d, Dist(p, g.Key, g.Value));
                    px[y * s + x] = new Color(1, 1, 1, Mathf.Clamp01((0.95f - d) * s / 24f + 0.5f));
                }
            t = new Texture2D(s, s, TextureFormat.RGBA32, true) { hideFlags = HideFlags.HideAndDontSave, wrapMode = TextureWrapMode.Clamp, filterMode = FilterMode.Trilinear };
            t.SetPixels(px);
            t.Apply();
            return cache[name] = t;
        }

        private static List<KeyValuePair<Vector2, Vector2>> Parse(string shape)
        {
            var segs = new List<KeyValuePair<Vector2, Vector2>>();
            foreach (var part in shape.Split('|'))
            {
                var pts = new List<Vector2>();
                if (part[0] == 'o' || part[0] == 'a')
                {
                    var n = Nums(part.Substring(2));
                    float from = part[0] == 'o' ? 0 : n[3], to = part[0] == 'o' ? 360 : n[4];
                    for (int i = 0; i <= 24; i++)
                    {
                        float a = Mathf.Lerp(from, to, i / 24f) * Mathf.Deg2Rad;
                        pts.Add(new Vector2(n[0] + Mathf.Cos(a) * n[2], n[1] + Mathf.Sin(a) * n[2]));
                    }
                }
                else
                    foreach (var xy in part.Split(' ')) { var n = Nums(xy); pts.Add(new Vector2(n[0], n[1])); }
                for (int i = 1; i < pts.Count; i++) segs.Add(new KeyValuePair<Vector2, Vector2>(pts[i - 1], pts[i]));
            }
            return segs;
        }

        private static float[] Nums(string s) => System.Array.ConvertAll(s.Split(','), v => float.Parse(v, CultureInfo.InvariantCulture));

        private static float Dist(Vector2 p, Vector2 a, Vector2 b)
        {
            var v = b - a;
            float t = v.sqrMagnitude < 1e-6f ? 0 : Mathf.Clamp01(Vector2.Dot(p - a, v) / v.sqrMagnitude);
            return (p - a - v * t).magnitude;
        }
    }
}
