using System;
using System.Collections.Generic;

namespace BetterUnturnedMaps.Core
{
    /// <summary>Lays out streets on a grid of road tiles. Pure numbers, no game code.</summary>
    public sealed class CityPlan
    {
        // Which sides of a tile the street goes on to.
        public const int N = 1, E = 2, S = 4, W = 8;
        public enum Piece { None, Straight, Corner, T, Cross, End }

        public readonly int Width, Height;
        private readonly int[] links;

        /// <summary>blocksX by blocksZ city blocks, each block tiles long. density 1 keeps every street, 0 only as many as needed to reach everywhere.</summary>
        public CityPlan(int blocksX, int blocksZ, int block, float density, int seed)
        {
            int step = block + 1;
            Width = blocksX * step + 1;
            Height = blocksZ * step + 1;
            links = new int[Width * Height];
            int nx = blocksX + 1, nz = blocksZ + 1;
            var rng = new Random(seed);
            var streets = new List<(int a, int b)>();
            for (int z = 0; z < nz; z++)
                for (int x = 0; x < nx; x++)
                {
                    if (x + 1 < nx) streets.Add((z * nx + x, z * nx + x + 1));
                    if (z + 1 < nz) streets.Add((z * nx + x, (z + 1) * nx + x));
                }
            for (int i = streets.Count - 1; i > 0; i--)
            {
                int j = rng.Next(i + 1);
                (streets[i], streets[j]) = (streets[j], streets[i]);
            }
            // Streets that join two separate parts always stay, so every crossing can be reached.
            var group = new int[nx * nz];
            for (int i = 0; i < group.Length; i++) group[i] = i;
            int Root(int i)
            {
                while (group[i] != i) i = group[i] = group[group[i]];
                return i;
            }
            foreach (var (a, b) in streets)
            {
                int ra = Root(a), rb = Root(b);
                if (ra == rb && rng.NextDouble() > density) continue;
                group[ra] = rb;
                int x = a % nx * step, z = a / nx * step;
                bool east = b == a + 1;
                for (int i = 0; i < step; i++)
                {
                    links[z * Width + x] |= east ? E : N;
                    if (east) x++;
                    else z++;
                    links[z * Width + x] |= east ? W : S;
                }
            }
        }

        public int Links(int x, int z) => x < 0 || z < 0 || x >= Width || z >= Height ? 0 : links[z * Width + x];

        /// <summary>Which piece goes here, and how many quarter turns clockwise. Unturned: straight N-S, corner N-E, T without S, end open to N.</summary>
        public Piece At(int x, int z, out int turns)
        {
            int l = Links(x, z);
            for (turns = 0; turns < 4; turns++)
            {
                if (l == Turn(N | S, turns)) return Piece.Straight;
                if (l == Turn(N | E, turns)) return Piece.Corner;
                if (l == Turn(N | E | W, turns)) return Piece.T;
                if (l == Turn(N, turns)) return Piece.End;
            }
            turns = 0;
            return l == (N | E | S | W) ? Piece.Cross : Piece.None;
        }

        public static int Turn(int l, int turns)
        {
            for (int i = 0; i < turns; i++) l = (l << 1 | l >> 3) & 15;
            return l;
        }
    }
}
