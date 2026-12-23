using System.Collections.Generic;
using HarmonyLib;
using SDG.Framework.Landscapes;
using UnityEngine;

namespace BetterUnturnedMaps.Core
{
    /// <summary>Access to Landscape tiles plus index/world conversions.</summary>
    public static class TerrainApi
    {
        public const int HRes = 257;   // heightmap samples per tile edge
        public const int SRes = 256;   // splatmap/hole texels per tile edge
        public const int Layers = 8;
        public const float TileSize = 1024f;
        public const float TileHeight = 2048f;
        public const float HStep = TileSize / (HRes - 1); // 4m
        public const float SStep = TileSize / SRes;       // 4m

        private static readonly AccessTools.FieldRef<Dictionary<LandscapeCoord, LandscapeTile>> tilesRef =
            AccessTools.StaticFieldRefAccess<Dictionary<LandscapeCoord, LandscapeTile>>(AccessTools.Field(typeof(Landscape), "tiles"));

        public static Dictionary<LandscapeCoord, LandscapeTile> Tiles => tilesRef();

        public static bool HasLandscape => Landscape.instance != null && Tiles != null && Tiles.Count > 0;

        /// <summary>Normalized height (0..1) to world Y.</summary>
        public static float ToWorldY(float h01) => -TileHeight / 2f + h01 * TileHeight;
        public static float To01(float worldY) => Mathf.Clamp01((worldY + TileHeight / 2f) / TileHeight);

        /// <summary>Bilinear sample of world height at XZ (returns false outside tiles).</summary>
        public static bool SampleHeight01(float x, float z, out float h)
        {
            h = 0;
            var c = new LandscapeCoord(Mathf.FloorToInt(x / TileSize), Mathf.FloorToInt(z / TileSize));
            var tile = Landscape.getTile(c);
            if (tile == null) return false;
            float fx = (x - c.x * TileSize) / HStep;
            float fz = (z - c.y * TileSize) / HStep;
            int j0 = Mathf.Clamp(Mathf.FloorToInt(fx), 0, HRes - 1), i0 = Mathf.Clamp(Mathf.FloorToInt(fz), 0, HRes - 1);
            int j1 = Mathf.Min(j0 + 1, HRes - 1), i1 = Mathf.Min(i0 + 1, HRes - 1);
            float tx = Mathf.Clamp01(fx - j0), tz = Mathf.Clamp01(fz - i0);
            var hm = tile.heightmap;
            float a = Mathf.Lerp(hm[i0, j0], hm[i0, j1], tx);
            float b = Mathf.Lerp(hm[i1, j0], hm[i1, j1], tx);
            h = Mathf.Lerp(a, b, tz);
            return true;
        }

        public static IEnumerable<LandscapeCoord> TilesIn(Bounds worldBounds)
        {
            var lb = new LandscapeBounds(worldBounds);
            for (int x = lb.min.x; x <= lb.max.x; x++)
                for (int y = lb.min.y; y <= lb.max.y; y++)
                {
                    var c = new LandscapeCoord(x, y);
                    if (Landscape.getTile(c) != null) yield return c;
                }
        }
    }
}
