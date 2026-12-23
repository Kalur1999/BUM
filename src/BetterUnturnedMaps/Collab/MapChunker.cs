using System;
using System.Collections.Concurrent;
using System.IO;
using System.Security.Cryptography;

namespace BetterUnturnedMaps.Collab
{
    /// <summary>128-bit hash value usable as a dictionary key.</summary>
    public struct H128 : IEquatable<H128>
    {
        public ulong A, B;

        public static H128 From(byte[] b, int offset = 0) => new H128 { A = BitConverter.ToUInt64(b, offset), B = BitConverter.ToUInt64(b, offset + 8) };

        public void Write(BinaryWriter w)
        {
            w.Write(A);
            w.Write(B);
        }

        public static H128 Read(BinaryReader r) => new H128 { A = r.ReadUInt64(), B = r.ReadUInt64() };

        public bool Equals(H128 o) => A == o.A && B == o.B;
        public override bool Equals(object obj) => obj is H128 o && Equals(o);
        public override int GetHashCode() => (int)A ^ (int)(A >> 32) ^ (int)B;
        public override string ToString() => A.ToString("x16") + B.ToString("x16");
    }

    /// <summary>A file cut into content-defined chunks.</summary>
    public sealed class FileChunks
    {
        public long Size;
        public long Ticks;
        public int[] Lengths;
        public H128[] Hashes;
        public H128 FileHash;

        public long[] Offsets()
        {
            var r = new long[Lengths.Length];
            long o = 0;
            for (int i = 0; i < Lengths.Length; i++)
            {
                r[i] = o;
                o += Lengths[i];
            }
            return r;
        }
    }

    /// <summary>
    /// Splits files at content-defined boundaries (gear rolling hash, like rsync/restic) so an edit in the middle of a
    /// big file (Foliage.blob is ~500 MB on Russia) only changes the chunks around it. Results are cached per path,
    /// keyed by size + modification time. Thread-safe; meant to run on worker threads.
    /// </summary>
    public static class MapChunker
    {
        public const int MinChunk = 64 * 1024;
        public const int MaxChunk = 1024 * 1024;
        // Top 18 bits zero -> about one cut per 256 KB after the minimum. They depend on the last 64 bytes.
        private const ulong CutMask = 0xFFFFC00000000000UL;

        private static readonly ulong[] Gear = BuildGear();
        private static readonly ConcurrentDictionary<string, FileChunks> cache = new ConcurrentDictionary<string, FileChunks>(StringComparer.OrdinalIgnoreCase);

        private static ulong[] BuildGear()
        {
            var g = new ulong[256];
            ulong x = 0x42554D5F43444331UL; // fixed seed: both sides must cut identically
            for (int i = 0; i < 256; i++)
            {
                x += 0x9E3779B97F4A7C15UL;
                ulong z = x;
                z = (z ^ (z >> 30)) * 0xBF58476D1CE4E5B9UL;
                z = (z ^ (z >> 27)) * 0x94D049BB133111EBUL;
                g[i] = z ^ (z >> 31);
            }
            return g;
        }

        public static FileChunks Get(string path)
        {
            var fi = new FileInfo(path);
            long size = fi.Length;
            long ticks = fi.LastWriteTimeUtc.Ticks;
            string key = Path.GetFullPath(path);
            if (cache.TryGetValue(key, out var c) && c.Size == size && c.Ticks == ticks) return c;
            c = Compute(path, ticks);
            cache[key] = c;
            return c;
        }

        public static void Forget(string path)
        {
            try { cache.TryRemove(Path.GetFullPath(path), out _); } catch { }
        }

        private static FileChunks Compute(string path, long ticks)
        {
            var lengths = new System.Collections.Generic.List<int>();
            var hashes = new System.Collections.Generic.List<H128>();
            long size = 0;
            using (var md5 = MD5.Create())
            using (var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 1 << 16))
            {
                var buf = new byte[1 << 20];
                int curLen = 0;
                ulong h = 0;
                int n;
                while ((n = fs.Read(buf, 0, buf.Length)) > 0)
                {
                    size += n;
                    int i = 0, start = 0;
                    while (i < n)
                    {
                        // Boundaries never fall inside the first MinChunk bytes, so skip hashing most of them.
                        int warm = MinChunk - 64 - curLen;
                        if (warm > 0)
                        {
                            int skip = Math.Min(n - i, warm);
                            i += skip;
                            curLen += skip;
                            continue;
                        }
                        bool cut = false;
                        while (i < n)
                        {
                            h = (h << 1) + Gear[buf[i]];
                            i++;
                            curLen++;
                            if ((curLen >= MinChunk && (h & CutMask) == 0) || curLen >= MaxChunk)
                            {
                                cut = true;
                                break;
                            }
                        }
                        if (cut)
                        {
                            md5.TransformBlock(buf, start, i - start, null, 0);
                            md5.TransformFinalBlock(Array.Empty<byte>(), 0, 0);
                            lengths.Add(curLen);
                            hashes.Add(H128.From(md5.Hash));
                            md5.Initialize();
                            start = i;
                            curLen = 0;
                            h = 0;
                        }
                    }
                    if (n > start) md5.TransformBlock(buf, start, n - start, null, 0);
                }
                if (curLen > 0)
                {
                    md5.TransformFinalBlock(Array.Empty<byte>(), 0, 0);
                    lengths.Add(curLen);
                    hashes.Add(H128.From(md5.Hash));
                }
            }

            var result = new FileChunks { Size = size, Ticks = ticks, Lengths = lengths.ToArray(), Hashes = hashes.ToArray() };
            result.FileHash = CombinedHash(result);
            return result;
        }

        public static H128 CombinedHash(FileChunks c)
        {
            var all = new byte[8 + c.Hashes.Length * 16];
            BitConverter.GetBytes(c.Size).CopyTo(all, 0);
            for (int i = 0; i < c.Hashes.Length; i++)
            {
                BitConverter.GetBytes(c.Hashes[i].A).CopyTo(all, 8 + i * 16);
                BitConverter.GetBytes(c.Hashes[i].B).CopyTo(all, 16 + i * 16);
            }
            using (var md5 = MD5.Create()) return H128.From(md5.ComputeHash(all));
        }

        public static H128 HashBytes(byte[] data, int offset, int count)
        {
            using (var md5 = MD5.Create()) return H128.From(md5.ComputeHash(data, offset, count));
        }
    }
}
