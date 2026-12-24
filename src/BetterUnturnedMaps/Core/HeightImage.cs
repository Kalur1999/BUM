using System;
using System.IO;
using System.IO.Compression;
using UnityEngine;

namespace BetterUnturnedMaps.Core
{
    /// <summary>Reads a PNG as heights from 0 to 1. Unity cuts 16-bit pictures down to 8 bits, which gives stairs, so those are read here.</summary>
    public static class HeightImage
    {
        private const int MaxSide = 16384;

        /// <summary>Heights row by row, top row first.</summary>
        public static float[] Load(string path, out int width, out int height)
        {
            var file = File.ReadAllBytes(path);
            if (file.Length < 33 || file[0] != 0x89 || file[1] != 'P') throw new InvalidDataException("not a PNG file");
            width = Int(file, 16);
            height = Int(file, 20);
            if (width < 2 || height < 2 || width > MaxSide || height > MaxSide) throw new InvalidDataException("bad picture size " + width + "x" + height);
            int bits = file[24], color = file[25];
            if (bits == 16 && file[28] == 0) return Read16(file, width, height, color);

            var tex = new Texture2D(2, 2, TextureFormat.RGBA32, false, true) { hideFlags = HideFlags.HideAndDontSave };
            try
            {
                if (!tex.LoadImage(file)) throw new InvalidDataException("could not read the picture");
                var pixels = tex.GetPixels32();
                var h = new float[width * height];
                for (int y = 0; y < height; y++) // Unity's first row is the bottom one
                    for (int x = 0; x < width; x++)
                    {
                        var p = pixels[(height - 1 - y) * width + x];
                        h[y * width + x] = (p.r + p.g + p.b) / 765f;
                    }
                return h;
            }
            finally { UnityEngine.Object.DestroyImmediate(tex); }
        }

        private static int Int(byte[] b, int at) => b[at] << 24 | b[at + 1] << 16 | b[at + 2] << 8 | b[at + 3];

        private static float[] Read16(byte[] file, int width, int height, int color)
        {
            int channels = color == 0 ? 1 : color == 2 ? 3 : color == 4 ? 2 : color == 6 ? 4 : throw new InvalidDataException("unknown colour type " + color);
            var packed = new MemoryStream();
            for (int at = 8; at + 12 <= file.Length;)
            {
                int length = Int(file, at);
                if (length < 0 || length > file.Length - at - 12) throw new InvalidDataException("the file is cut off");
                if (file[at + 4] == 'I' && file[at + 5] == 'D' && file[at + 6] == 'A' && file[at + 7] == 'T') packed.Write(file, at + 8, length);
                at += length + 12;
            }
            packed.Position = 2; // zlib header
            int step = channels * 2, stride = width * step;
            byte[] line = new byte[stride], above = new byte[stride];
            var h = new float[width * height];
            using (var z = new DeflateStream(packed, CompressionMode.Decompress))
                for (int y = 0; y < height; y++)
                {
                    int filter = z.ReadByte();
                    for (int got = 0; got < stride;)
                    {
                        int n = z.Read(line, got, stride - got);
                        if (n <= 0) throw new InvalidDataException("the file is cut off");
                        got += n;
                    }
                    for (int i = 0; i < stride; i++)
                    {
                        int a = i >= step ? line[i - step] : 0, b = above[i], c = i >= step ? above[i - step] : 0;
                        line[i] += (byte)(filter == 1 ? a : filter == 2 ? b : filter == 3 ? (a + b) / 2 : filter == 4 ? Paeth(a, b, c) : 0);
                    }
                    for (int x = 0; x < width; x++) h[y * width + x] = (line[x * step] << 8 | line[x * step + 1]) / 65535f;
                    var swap = above;
                    above = line;
                    line = swap;
                }
            return h;
        }

        private static int Paeth(int a, int b, int c)
        {
            int p = a + b - c, pa = Math.Abs(p - a), pb = Math.Abs(p - b), pc = Math.Abs(p - c);
            return pa <= pb && pa <= pc ? a : pb <= pc ? b : c;
        }
    }
}
