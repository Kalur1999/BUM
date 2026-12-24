using System;
using System.Threading.Tasks;
using UnityEngine;

namespace BetterUnturnedMaps.Core
{
    public enum TerrainShape { Hills, Mountains, Islands, Plateaus, Dunes }

    /// <summary>Random land. The same seed and settings always give the same result.</summary>
    public sealed class TerrainRecipe
    {
        public TerrainShape Shape = TerrainShape.Hills;
        public int Seed = 1;
        public float Size = 400f;       // metres from one hill to the next
        public float Detail = 0.45f;    // how rough the small shapes are
        public int Erosion = 20;        // rounds of soil sliding down steep slopes
        public float Steepest = 40f;    // degrees

        /// <summary>Heights 0..1, row by row, step metres apart.</summary>
        public float[] Build(int w, int h, float step)
        {
            var rng = new System.Random(Seed);
            var shift = new Vector2[6];
            for (int i = 0; i < shift.Length; i++) shift[i] = new Vector2(rng.Next(0, 20000) + 0.37f, rng.Next(0, 20000) + 0.61f);
            var r = new float[w * h];
            Parallel.For(0, h, z =>
            {
                for (int x = 0; x < w; x++) r[z * w + x] = At(x * step, z * step, (x + 0.5f) / w * 2f - 1f, (z + 0.5f) / h * 2f - 1f, shift);
            });
            Stretch(r);
            return r;
        }

        private float Noise(float x, float z, Vector2[] shift, bool ridges)
        {
            float sum = 0f, weight = 1f, total = 0f, scale = 1f / Mathf.Max(10f, Size);
            for (int o = 0; o < shift.Length; o++)
            {
                float n = Mathf.PerlinNoise(x * scale + shift[o].x, z * scale + shift[o].y);
                if (ridges)
                {
                    n = 1f - Mathf.Abs(n * 2f - 1f);
                    n *= n;
                }
                sum += n * weight;
                total += weight;
                weight *= Detail;
                scale *= 2.03f;
            }
            return sum / total;
        }

        private float At(float x, float z, float u, float v, Vector2[] shift)
        {
            switch (Shape)
            {
                case TerrainShape.Mountains:
                    float big = Noise(x * 0.5f, z * 0.5f, shift, false);
                    return Noise(x, z, shift, true) * Mathf.SmoothStep(0.15f, 1f, big);
                case TerrainShape.Islands:
                    float edge = Mathf.Max(Mathf.Abs(u), Mathf.Abs(v));
                    return Noise(x, z, shift, false) * (1f - Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(0.45f, 0.95f, edge)));
                case TerrainShape.Plateaus:
                    float n = Noise(x, z, shift, false) * 5f, floor = Mathf.Floor(n);
                    return (floor + Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(0.65f, 1f, n - floor))) / 5f;
                case TerrainShape.Dunes:
                    float bend = Noise(x, z, shift, false) * 6f;
                    return Mathf.Pow(Mathf.Sin(x / Mathf.Max(10f, Size) * Mathf.PI + bend) * 0.5f + 0.5f, 1.5f) * 0.7f + bend / 20f;
                default:
                    return Noise(x, z, shift, false);
            }
        }

        private static void Stretch(float[] r)
        {
            float min = float.MaxValue, max = float.MinValue;
            foreach (float f in r)
            {
                if (f < min) min = f;
                if (f > max) max = f;
            }
            float range = Mathf.Max(1e-6f, max - min);
            for (int i = 0; i < r.Length; i++) r[i] = (r[i] - min) / range;
        }

        /// <summary>Let ground that is steeper than allowed slide down. Heights in metres.</summary>
        public void Erode(float[] r, int w, int h, float step)
        {
            float allowed = Mathf.Tan(Steepest * Mathf.Deg2Rad) * step;
            var next = new float[r.Length];
            for (int round = 0; round < Erosion; round++)
            {
                Parallel.For(0, h, z =>
                {
                    for (int x = 0; x < w; x++)
                    {
                        int i = z * w + x;
                        float here = r[i], change = 0f;
                        if (x > 0) change += Slide(r[i - 1] - here, allowed);
                        if (x < w - 1) change += Slide(r[i + 1] - here, allowed);
                        if (z > 0) change += Slide(r[i - w] - here, allowed);
                        if (z < h - 1) change += Slide(r[i + w] - here, allowed);
                        next[i] = here + change * 0.2f;
                    }
                });
                Array.Copy(next, r, r.Length);
            }
        }

        private static float Slide(float difference, float allowed) =>
            difference > allowed ? difference - allowed : difference < -allowed ? difference + allowed : 0f;
    }
}
