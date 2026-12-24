using System;
using System.Collections.Generic;
using System.IO;
using BetterUnturnedMaps.Collab.Net;
using BetterUnturnedMaps.Core;
using HarmonyLib;
using SDG.Unturned;
using UnityEngine;

namespace BetterUnturnedMaps.Collab.Sync
{
    /// <summary>
    /// Roads have no ids and are edited through many small calls, so we diff a compact snapshot of every road
    /// a few times a second and resend the road list when it changes. Receivers rebuild only roads that differ.
    /// </summary>
    public sealed class RoadSync : ISyncModule, IResyncable
    {
        public string Name => "Roads";
        public string ResyncKey => "roads";
        private CollabSession session;
        private byte[] lastSnapshot;
        private float lastCheck;

        private static readonly AccessTools.FieldRef<List<Road>> roadsRef =
            AccessTools.StaticFieldRefAccess<List<Road>>(AccessTools.Field(typeof(LevelRoads), "roads"));
        public static List<Road> Roads => roadsRef();

        public void Register(CollabSession s)
        {
            session = s;
            s.Handle(Msg.Roads, OnRoads);
            s.Handle(Msg.RoadPatch, OnRoadPatch);
        }

        public void OnLiveStart() => lastSnapshot = Snapshot();
        public void OnLiveStop() { }

        public void Tick()
        {
            // Faster while the road tool is open so others see joints move smoothly.
            if (Time.realtimeSinceStartup - lastCheck < (EditorRoads.isPaving ? 0.1f : 0.35f)) return;
            lastCheck = Time.realtimeSinceStartup;
            var snap = Snapshot();
            if (lastSnapshot != null && Equal(lastSnapshot, snap)) return;
            var patch = lastSnapshot == null ? null : Patch(lastSnapshot, snap);
            lastSnapshot = snap;
            if (patch != null)
            {
                patch = Compression.Deflate(patch);
                session.SendOp(session.NewOp(Msg.RoadPatch, patch.Length + 16).Bytes(patch));
                return;
            }
            var data = Compression.Deflate(snap);
            session.SendOp(session.NewOp(Msg.Roads, data.Length + 16).Bytes(data));
        }

        /// <summary>Cut a snapshot into its material part and one part per road.</summary>
        private static byte[] Split(byte[] snap, List<byte[]> roads)
        {
            using (var r = new BinaryReader(new MemoryStream(snap)))
            {
                int mats = r.ReadInt32();
                var head = r.ReadBytes(mats * 17);
                int n = r.ReadInt32();
                for (int i = 0; i < n; i++) roads.Add(r.ReadBytes(r.ReadInt32()));
                return head;
            }
        }

        /// <summary>Only the roads that differ. Null when roads were added or removed, or materials changed: send everything then.</summary>
        private static byte[] Patch(byte[] before, byte[] after)
        {
            List<byte[]> a = new List<byte[]>(), b = new List<byte[]>();
            if (!Equal(Split(before, a), Split(after, b)) || a.Count != b.Count) return null;
            using (var ms = new MemoryStream())
            using (var w = new BinaryWriter(ms))
            {
                w.Write(b.Count);
                for (int i = 0; i < b.Count; i++)
                {
                    if (Equal(a[i], b[i])) continue;
                    w.Write(i);
                    w.Write(b[i].Length);
                    w.Write(b[i]);
                }
                w.Flush();
                return ms.ToArray();
            }
        }

        private void OnRoadPatch(Packet p, PacketReader r)
        {
            var roads = Roads;
            var data = Compression.Inflate(r.Bytes());
            using (var br = new BinaryReader(new MemoryStream(data)))
            {
                int count = br.ReadInt32();
                if (roads == null) return;
                if (roads.Count != count)
                {
                    // We missed a road being added or removed.
                    session.RequestResync("roads");
                    return;
                }
                while (br.BaseStream.Position < br.BaseStream.Length)
                {
                    int i = br.ReadInt32();
                    var bytes = br.ReadBytes(br.ReadInt32());
                    if (i < 0 || i >= roads.Count || Equal(SerializeRoad(roads[i]), bytes)) continue;
                    EditorApi.DeselectRoad();
                    var road = DeserializeRoad(bytes, (ushort)i);
                    roads[i].remove();
                    roads[i] = road;
                    road.updatePoints();
                    road.buildMesh();
                }
            }
            lastSnapshot = Snapshot();
            RoadHistory.SkipRemote();
        }

        internal static bool Equal(byte[] a, byte[] b)
        {
            if (a.Length != b.Length) return false;
            for (int i = 0; i < a.Length; i++) if (a[i] != b[i]) return false;
            return true;
        }

        private static void W(BinaryWriter w, Vector3 v) { w.Write(v.x); w.Write(v.y); w.Write(v.z); }
        private static Vector3 RV(BinaryReader r) => new Vector3(r.ReadSingle(), r.ReadSingle(), r.ReadSingle());

        public static byte[] SerializeRoad(Road road)
        {
            using (var ms = new MemoryStream())
            using (var w = new BinaryWriter(ms))
            {
                w.Write(road.material);
                w.Write(road.isLoop);
                w.Write(road.RoadAssetRef.Guid.ToByteArray());
                w.Write(road.joints.Count);
                foreach (var j in road.joints)
                {
                    W(w, j.vertex); W(w, j.getTangent(0)); W(w, j.getTangent(1));
                    w.Write((byte)j.mode); w.Write(j.offset); w.Write(j.ignoreTerrain);
                }
                w.Flush();
                return ms.ToArray();
            }
        }

        public static Road DeserializeRoad(byte[] data, ushort index)
        {
            using (var r = new BinaryReader(new MemoryStream(data)))
            {
                byte material = r.ReadByte();
                bool loop = r.ReadBoolean();
                var guid = new Guid(r.ReadBytes(16));
                int n = r.ReadInt32();
                var joints = new List<RoadJoint>(n);
                for (int i = 0; i < n; i++)
                {
                    var v = RV(r);
                    var tangents = new[] { RV(r), RV(r) };
                    var mode = (ERoadMode)r.ReadByte();
                    float offset = r.ReadSingle();
                    bool ignore = r.ReadBoolean();
                    joints.Add(new RoadJoint(v, tangents, mode, offset, ignore));
                }
                return new Road(material, (CachingAssetRef)guid, index, loop, joints);
            }
        }

        private static byte[] Snapshot()
        {
            using (var ms = new MemoryStream())
            using (var w = new BinaryWriter(ms))
            {
                var mats = LevelRoads.materials;
                w.Write(mats?.Length ?? 0);
                if (mats != null)
                    foreach (var m in mats)
                    {
                        w.Write(m.width); w.Write(m.height); w.Write(m.depth); w.Write(m.offset); w.Write(m.isConcrete);
                    }
                var roads = Roads;
                w.Write(roads?.Count ?? 0);
                if (roads != null)
                    foreach (var road in roads)
                    {
                        var b = SerializeRoad(road);
                        w.Write(b.Length);
                        w.Write(b);
                    }
                w.Flush();
                return ms.ToArray();
            }
        }

        private void OnRoads(Packet p, PacketReader r)
        {
            var snap = Compression.Inflate(r.Bytes());
            ApplySnapshot(snap);
            lastSnapshot = Snapshot();
            RoadHistory.SkipRemote();
        }

        private static void ApplySnapshot(byte[] snap)
        {
            var roads = Roads;
            if (roads == null) return;
            using (var br = new BinaryReader(new MemoryStream(snap)))
            {
                int matCount = br.ReadInt32();
                bool matsChanged = false;
                var mats = LevelRoads.materials;
                for (int i = 0; i < matCount; i++)
                {
                    float wdt = br.ReadSingle(), h = br.ReadSingle(), d = br.ReadSingle(), o = br.ReadSingle();
                    bool c = br.ReadBoolean();
                    if (mats == null || i >= mats.Length) continue;
                    var m = mats[i];
                    if (m.width != wdt || m.height != h || m.depth != d || m.offset != o || m.isConcrete != c)
                    {
                        m.width = wdt; m.height = h; m.depth = d; m.offset = o; m.isConcrete = c;
                        matsChanged = true;
                    }
                }
                int count = br.ReadInt32();
                var incoming = new List<byte[]>(count);
                for (int i = 0; i < count; i++) incoming.Add(br.ReadBytes(br.ReadInt32()));
                SetRoads(incoming, matsChanged);
            }
        }

        /// <summary>Make the map's roads match this list. Only roads that differ are rebuilt.</summary>
        internal static void SetRoads(List<byte[]> incoming, bool rebuildAll)
        {
            var roads = Roads;
            int count = incoming.Count;
            bool deselected = false;
            void Deselect()
            {
                if (deselected) return;
                deselected = true;
                EditorApi.DeselectRoad();
            }

            for (int i = 0; i < Math.Max(count, roads.Count); i++)
            {
                if (i >= count)
                {
                    // Extra local roads: remove from the end.
                    Deselect();
                    for (int k = roads.Count - 1; k >= count; k--)
                    {
                        roads[k].remove();
                        roads.RemoveAt(k);
                    }
                    break;
                }
                if (i < roads.Count && !rebuildAll && Equal(SerializeRoad(roads[i]), incoming[i])) continue;
                Deselect();
                var road = DeserializeRoad(incoming[i], (ushort)i);
                if (i < roads.Count)
                {
                    roads[i].remove();
                    roads[i] = road;
                }
                else
                {
                    roads.Add(road);
                }
                road.updatePoints(); // positions the editor vertex/tangent handles like LevelRoads.bakeRoads
                road.buildMesh();
            }
        }

        public IEnumerable<byte[]> BuildFullState(CollabSession s)
        {
            var data = Compression.Deflate(Snapshot());
            yield return s.NewOp(Msg.Roads, data.Length + 16).Bytes(data).ToFrame();
        }
    }
}
