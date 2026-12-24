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
            ["road"] = "8,3 4,21|16,3 20,21|12,4 12,7|12,10.5 12,13.5|12,17 12,20",
            ["play"] = "7,4 19,12 7,20 7,4",
            ["hills"] = "a 8,20,6,180,360|a 17,20,5,180,360|o 13,6,2.5|2,20 22,20",
            ["sliders"] = "4,7 10,7|14,7 20,7|o 12,7,2|4,17 6,17|10,17 20,17|o 8,17,2|4,12 14,12|18,12 20,12|o 16,12,2",
            ["keys"] = "3,6 21,6 21,18 3,18 3,6|7,10 7,10.2|11,10 11,10.2|15,10 15,10.2|8,14.5 16,14.5",
            ["picture"] = "3,5 21,5 21,19 3,19 3,5|3,16 9,10 14,15 17,12 21,16|o 16,8.5,1.2",
            ["camera"] = "3,7 7.5,7 9,4.5 15,4.5 16.5,7 21,7 21,19 3,19 3,7|o 12,13,3.5",
            ["city"] = "3,21 3,10 9,10 9,21|9,21 9,3 16,3 16,21|16,21 16,8 21,8 21,21|2,21 22,21|12,7 13,7|12,11 13,11|12,15 13,15",
            ["box"] = "12,3 20,7.5 20,16.5 12,21 4,16.5 4,7.5 12,3|4,7.5 12,12 20,7.5|12,12 12,21",
            ["home"] = "3,12 12,4 21,12|5.5,10 5.5,20 18.5,20 18.5,10|10,20 10,14 14,14 14,20",
            ["tools"] = "14.5,9.5 5,19 3,21|a 16.5,7.5,4.5,20,290|16,4 16.5,7.5 20,8|5,5 10,10|14,14 19.5,19.5",
            ["tree"] = "12,3 6,11 9,11 4.5,17 19.5,17 15,11 18,11 12,3|12,17 12,21.5",
            ["swap"] = "4,8 19,8|15,4 19,8 15,12|20,16 5,16|9,12 5,16 9,20",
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

        private static List<string> toWarm;

        /// <summary>Draws one icon per frame at start, so no window has to wait for its icons.</summary>
        public static void WarmOne()
        {
            if (toWarm == null) toWarm = new List<string>(Shapes.Keys);
            if (toWarm.Count == 0) return;
            Get(toWarm[toWarm.Count - 1]);
            toWarm.RemoveAt(toWarm.Count - 1);
        }

        internal static Texture2D Get(string name)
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
