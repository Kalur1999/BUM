using System;
using System.IO;
using System.IO.Compression;
using System.Text;
using UnityEngine;

namespace BetterUnturnedMaps.Collab.Net
{
    /// <summary>Every message on the wire. Values are part of the protocol; append only.</summary>
    public enum Msg : byte
    {
        // Control
        Hello = 1,
        Welcome = 2,
        Reject = 3,
        PeerJoined = 4,
        PeerLeft = 5,
        PeerReady = 6,
        Ping = 7,
        Pong = 8,
        Chat = 9,
        Presence = 10,
        MapBegin = 11,
        MapChunk = 12,
        MapEnd = 13,
        Ready = 14,
        IdBlockRequest = 15,
        IdBlockGrant = 16,
        Kick = 17,
        SaveAll = 18,
        IntegrityReport = 19,
        ResyncRequest = 20,
        Notice = 21,
        // Map transfer v2: manifest of chunk hashes, joiner asks only for chunks it lacks.
        MapManifest = 22,
        MapNeed = 23,
        MapPart = 24,
        MapDone = 25,
        /// <summary>Host changed what a person may do: id, can edit.</summary>
        Role = 26,
        /// <summary>Transport-level heartbeat (TCP writer thread); never reaches the session.</summary>
        KeepAlive = 39,

        // Level objects
        ObjAdd = 40,
        ObjRemove = 41,
        ObjTransform = 42,
        ObjProps = 43,
        BuildableAdd = 44,
        BuildableRemove = 45,
        BuildableTransform = 46,
        ObjFullState = 47,

        // Devkit hierarchy (volumes, nodes, ...)
        DevkitUpsert = 60,
        DevkitRemove = 61,

        // Landscape
        TileAdd = 80,
        TileRemove = 81,
        TileMaterials = 82,
        HeightRect = 83,
        SplatRect = 84,
        HoleRect = 85,

        // Spawns
        SpawnAdd = 100,
        SpawnRemoveExact = 101,
        SpawnRemoveRadius = 102,
        SpawnReplace = 103,
        SpawnTables = 104,
        SpawnTableRemove = 105,
        SpawnBatch = 106,
        SpawnFullState = 107,

        // Misc systems
        Roads = 120,
        FoliageTile = 121,
        TreeRegion = 122,
        /// <summary>Only the roads that changed (same number of roads on both sides).</summary>
        RoadPatch = 123,
        Lighting = 130,

        // Assets / Workshop
        AssetManifest = 140,
        /// <summary>A foliage collection made in the editor: id, name, still exists, items. Versions before 1.2 ignore it.</summary>
        Collection = 141,
    }

    public sealed class Packet
    {
        public Msg Type;
        public byte[] Data;
        /// <summary>Peer id that originated this op (0 = unknown/control).</summary>
        public short Origin;
    }

    /// <summary>Little-endian binary writer with Unity/Guid helpers.</summary>
    public sealed class PacketWriter
    {
        private readonly MemoryStream ms;
        private readonly BinaryWriter w;
        public readonly Msg Type;

        public PacketWriter(Msg type, short origin, int capacity = 64)
        {
            Type = type;
            ms = new MemoryStream(capacity);
            w = new BinaryWriter(ms, Encoding.UTF8);
            w.Write(origin);
        }

        public BinaryWriter Raw => w;
        public long Length => ms.Length;

        public PacketWriter Byte(byte v) { w.Write(v); return this; }
        public PacketWriter Bool(bool v) { w.Write(v); return this; }
        public PacketWriter Short(short v) { w.Write(v); return this; }
        public PacketWriter UShort(ushort v) { w.Write(v); return this; }
        public PacketWriter Int(int v) { w.Write(v); return this; }
        public PacketWriter UInt(uint v) { w.Write(v); return this; }
        public PacketWriter Long(long v) { w.Write(v); return this; }
        public PacketWriter Float(float v) { w.Write(v); return this; }
        public PacketWriter Str(string v) { w.Write(v ?? ""); return this; }
        public PacketWriter Vec3(Vector3 v) { w.Write(v.x); w.Write(v.y); w.Write(v.z); return this; }
        public PacketWriter Quat(Quaternion q) { w.Write(q.x); w.Write(q.y); w.Write(q.z); w.Write(q.w); return this; }
        public PacketWriter Color(Color c) { w.Write(c.r); w.Write(c.g); w.Write(c.b); w.Write(c.a); return this; }
        public PacketWriter Guid(Guid g) { w.Write(g.ToByteArray()); return this; }

        public PacketWriter Bytes(byte[] b)
        {
            w.Write(b?.Length ?? 0);
            if (b != null && b.Length > 0) w.Write(b);
            return this;
        }

        /// <summary>Encodes [len][type][payload] ready for the socket.</summary>
        public byte[] ToFrame()
        {
            w.Flush();
            var payload = ms.GetBuffer();
            int len = (int)ms.Length;
            var frame = new byte[4 + 1 + len];
            int total = 1 + len;
            frame[0] = (byte)total;
            frame[1] = (byte)(total >> 8);
            frame[2] = (byte)(total >> 16);
            frame[3] = (byte)(total >> 24);
            frame[4] = (byte)Type;
            Buffer.BlockCopy(payload, 0, frame, 5, len);
            return frame;
        }
    }

    public sealed class PacketReader
    {
        private readonly BinaryReader r;
        public readonly short Origin;

        public PacketReader(Packet p)
        {
            r = new BinaryReader(new MemoryStream(p.Data, false), Encoding.UTF8);
            Origin = r.ReadInt16();
        }

        public bool AtEnd => r.BaseStream.Position >= r.BaseStream.Length;
        public BinaryReader Raw => r;
        public byte Byte() => r.ReadByte();
        public bool Bool() => r.ReadBoolean();
        public short Short() => r.ReadInt16();
        public ushort UShort() => r.ReadUInt16();
        public int Int() => r.ReadInt32();
        public uint UInt() => r.ReadUInt32();
        public long Long() => r.ReadInt64();
        public float Float() => r.ReadSingle();
        public string Str() => r.ReadString();
        public Vector3 Vec3() => new Vector3(r.ReadSingle(), r.ReadSingle(), r.ReadSingle());
        public Quaternion Quat() => new Quaternion(r.ReadSingle(), r.ReadSingle(), r.ReadSingle(), r.ReadSingle());
        public Color Color() => new Color(r.ReadSingle(), r.ReadSingle(), r.ReadSingle(), r.ReadSingle());
        public Guid Guid() => new Guid(r.ReadBytes(16));

        public byte[] Bytes()
        {
            int n = r.ReadInt32();
            if (n < 0 || n > 512 * 1024 * 1024) throw new InvalidDataException("bad byte array length " + n);
            return n == 0 ? Array.Empty<byte>() : r.ReadBytes(n);
        }
    }

    public static class Compression
    {
        /// <summary>A tiny packet can unpack to gigabytes; nothing real gets near this.</summary>
        public const int MaxInflated = 256 * 1024 * 1024;

        public static byte[] Deflate(byte[] data)
        {
            using (var ms = new MemoryStream())
            {
                using (var ds = new DeflateStream(ms, System.IO.Compression.CompressionLevel.Fastest, true))
                    ds.Write(data, 0, data.Length);
                return ms.ToArray();
            }
        }

        public static byte[] Inflate(byte[] data)
        {
            using (var input = new MemoryStream(data))
            using (var ds = new DeflateStream(input, CompressionMode.Decompress))
            using (var output = new MemoryStream())
            {
                var buf = new byte[81920];
                int n;
                while ((n = ds.Read(buf, 0, buf.Length)) > 0)
                {
                    if (output.Length + n > MaxInflated) throw new InvalidDataException("unpacked data is too big");
                    output.Write(buf, 0, n);
                }
                return output.ToArray();
            }
        }
    }
}
