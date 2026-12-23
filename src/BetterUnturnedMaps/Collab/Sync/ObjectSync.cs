using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using BetterUnturnedMaps.Collab.Net;
using BetterUnturnedMaps.Core;
using BetterUnturnedMaps.UI;
using HarmonyLib;
using SDG.Unturned;
using UnityEngine;

namespace BetterUnturnedMaps.Collab.Sync
{
    /// <summary>Replicates level objects (and editor-placed barricades/structures).</summary>
    public sealed class ObjectSync : ISyncModule, IResyncable
    {
        public string Name => "Objects";
        public string ResyncKey => "objects";
        internal static ObjectSync Instance;
        private CollabSession session;

        private static readonly MethodInfo reapplyCulling = AccessTools.Method(typeof(LevelObject), "ReapplyOwnedCullingVolumeAllowed");

        // Drag preview: last transform we sent for selected objects.
        private readonly Dictionary<Transform, (Vector3, Quaternion, Vector3)> previewSent = new Dictionary<Transform, (Vector3, Quaternion, Vector3)>();
        private float lastPreview;

        public void Register(CollabSession s)
        {
            Instance = this;
            session = s;
            s.Handle(Msg.ObjAdd, OnAdd);
            s.Handle(Msg.ObjRemove, OnRemove);
            s.Handle(Msg.ObjTransform, OnTransform);
            s.Handle(Msg.ObjProps, OnProps);
            s.Handle(Msg.BuildableAdd, OnBuildableAdd);
            s.Handle(Msg.BuildableRemove, OnBuildableRemove);
            s.Handle(Msg.BuildableTransform, OnBuildableTransform);
            s.Handle(Msg.ObjFullState, OnFullState);
        }

        public void OnLiveStart() => previewSent.Clear();
        public void OnLiveStop() => previewSent.Clear();

        internal static bool ShouldSend => Instance != null && Instance.session.IsLive && !CollabSession.ApplyingRemote;

        public void Tick()
        {
            // Stream live handle drags so others see objects move while you drag (final value is sent on release).
            if (Time.realtimeSinceStartup - lastPreview < 0.12f) return;
            lastPreview = Time.realtimeSinceStartup;
            var sel = EditorApi.ObjectSelection;
            if (sel == null || sel.Count == 0 || sel.Count > 150)
            {
                previewSent.Clear();
                return;
            }
            foreach (var s in sel)
            {
                var t = s.transform;
                if (t == null) continue;
                var cur = (t.position, t.rotation, t.localScale);
                if (!previewSent.TryGetValue(t, out var last))
                {
                    previewSent[t] = cur;
                    continue;
                }
                if (last.Item1 == cur.Item1 && last.Item2 == cur.Item2 && last.Item3 == cur.Item3) continue;
                previewSent[t] = cur;
                SendTransform(t);
            }
        }

        // ---- Outgoing ---------------------------------------------------------------------

        internal void SendAdd(LevelObject lo)
        {
            if (lo == null) return;
            var t = lo.transform;
            var pos = t != null ? t.position : EditorApi.ObjectPosition(lo);
            var rot = t != null ? t.rotation : Quaternion.identity;
            var scale = t != null ? t.localScale : Vector3.one;
            var w = session.NewOp(Msg.ObjAdd)
                .UInt(lo.instanceID).Guid(lo.GUID).UShort(lo.id)
                .Vec3(pos).Quat(rot).Vec3(scale);
            WriteProps(w, lo);
            session.SendOp(w);
        }

        private static void WriteProps(PacketWriter w, LevelObject lo)
        {
            var mat = EditorApi.CustomMaterialRef(lo);
            w.Guid(mat.GUID).Int(EditorApi.MaterialIndexRef(lo)).Bool(EditorApi.OwnedCullingAllowedRef(lo));
        }

        internal void SendRemove(LevelObject lo)
        {
            if (lo == null) return;
            session.SendOp(session.NewOp(Msg.ObjRemove).UInt(lo.instanceID));
        }

        internal void SendTransform(Transform t)
        {
            var lo = EditorApi.FindObject(t);
            if (lo != null)
            {
                session.SendOp(session.NewOp(Msg.ObjTransform).UInt(lo.instanceID).Vec3(t.position).Quat(t.rotation).Vec3(t.localScale));
            }
        }

        internal void SendProps(LevelObject lo)
        {
            var w = session.NewOp(Msg.ObjProps).UInt(lo.instanceID);
            WriteProps(w, lo);
            session.SendOp(w);
        }

        // ---- Incoming ---------------------------------------------------------------------

        private static Transform AddLocal(uint id, Guid guid, ushort assetId, Vector3 pos, Quaternion rot, Vector3 scale)
        {
            IdAllocator.ForcedObjectId = id;
            try
            {
#pragma warning disable CS0618
                return LevelObjects.addObject(pos, rot, scale, assetId, null, guid, ELevelObjectPlacementOrigin.MANUAL);
#pragma warning restore CS0618
            }
            finally
            {
                IdAllocator.ForcedObjectId = 0;
            }
        }

        private void OnAdd(Packet p, PacketReader r)
        {
            uint id = r.UInt();
            Guid guid = r.Guid();
            ushort assetId = r.UShort();
            Vector3 pos = r.Vec3();
            Quaternion rot = r.Quat();
            Vector3 scale = r.Vec3();
            var existing = EditorApi.FindObject(id);
            if (existing != null)
            {
                if (existing.transform != null)
                    LevelObjects.transformObject(existing.transform, pos, rot, scale, existing.transform.position, existing.transform.rotation, existing.transform.localScale);
                ReadProps(r, existing);
                return;
            }
            var t = AddLocal(id, guid, assetId, pos, rot, scale);
            var lo = t != null ? EditorApi.FindObject(t) : EditorApi.FindObject(id);
            if (lo != null) ReadProps(r, lo);
        }

        private static void ReadProps(PacketReader r, LevelObject lo)
        {
            if (r.AtEnd) return;
            ApplyProps(lo, r.Guid(), r.Int(), r.Bool());
        }

        private static void ApplyProps(LevelObject lo, Guid matGuid, int matIndex, bool culling)
        {
            var curMat = EditorApi.CustomMaterialRef(lo);
            bool matChanged = curMat.GUID != matGuid || EditorApi.MaterialIndexRef(lo) != matIndex;
            if (matChanged)
            {
                EditorApi.CustomMaterialRef(lo) = new AssetReference<MaterialPaletteAsset>(matGuid);
                EditorApi.MaterialIndexRef(lo) = matIndex;
                try { EditorApi.ReapplyMaterials(lo); } catch (Exception e) { Log.Exception(e, "ReapplyMaterialOverrides"); }
            }
            if (EditorApi.OwnedCullingAllowedRef(lo) != culling)
            {
                EditorApi.OwnedCullingAllowedRef(lo) = culling;
                try { reapplyCulling?.Invoke(lo, null); } catch (Exception e) { Log.Exception(e, "ReapplyOwnedCulling"); }
            }
        }

        private static void Deselect(Transform t)
        {
            if (t != null && EditorObjects.containsSelection(t)) EditorObjects.removeSelection(t);
        }

        private void OnRemove(Packet p, PacketReader r)
        {
            var lo = EditorApi.FindObject(r.UInt());
            if (lo?.transform == null) return;
            Deselect(lo.transform);
            previewSent.Remove(lo.transform);
            LevelObjects.removeObject(lo.transform);
        }

        private void OnTransform(Packet p, PacketReader r)
        {
            var lo = EditorApi.FindObject(r.UInt());
            var pos = r.Vec3();
            var rot = r.Quat();
            var scale = r.Vec3();
            if (lo?.transform == null) return;
            var t = lo.transform;
            LevelObjects.transformObject(t, pos, rot, scale, t.position, t.rotation, t.localScale);
            if (previewSent.ContainsKey(t)) previewSent[t] = (t.position, t.rotation, t.localScale);
        }

        private void OnProps(Packet p, PacketReader r)
        {
            var lo = EditorApi.FindObject(r.UInt());
            if (lo != null) ReadProps(r, lo);
        }

        // Buildables have no ids; match by asset id + exact position.
        private static LevelBuildableObject FindBuildable(ushort id, Vector3 pos)
        {
            LevelBuildableObject best = null;
            float bestD = 0.05f * 0.05f;
            foreach (var b in EditorApi.AllBuildables())
            {
                if (b.transform == null || b.id != id) continue;
                float d = (b.transform.position - pos).sqrMagnitude;
                if (d <= bestD) { bestD = d; best = b; }
            }
            return best;
        }

        internal void SendBuildableAdd(Transform t, ushort id)
        {
            session.SendOp(session.NewOp(Msg.BuildableAdd).UShort(id).Vec3(t.position).Quat(t.rotation));
        }

        internal void SendBuildableRemove(LevelBuildableObject b)
        {
            session.SendOp(session.NewOp(Msg.BuildableRemove).UShort(b.id).Vec3(b.transform.position));
        }

        internal void SendBuildableTransform(ushort id, Vector3 from, Transform t)
        {
            session.SendOp(session.NewOp(Msg.BuildableTransform).UShort(id).Vec3(from).Vec3(t.position).Quat(t.rotation));
        }

        private void OnBuildableAdd(Packet p, PacketReader r)
        {
            ushort id = r.UShort();
            var pos = r.Vec3();
            var rot = r.Quat();
            if (FindBuildable(id, pos) != null) return;
            LevelObjects.addBuildable(pos, rot, id);
        }

        private void OnBuildableRemove(Packet p, PacketReader r)
        {
            var b = FindBuildable(r.UShort(), r.Vec3());
            if (b?.transform == null) return;
            Deselect(b.transform);
            LevelObjects.removeBuildable(b.transform);
        }

        private void OnBuildableTransform(Packet p, PacketReader r)
        {
            ushort id = r.UShort();
            var from = r.Vec3();
            var to = r.Vec3();
            var rot = r.Quat();
            var b = FindBuildable(id, from);
            if (b?.transform == null) return;
            var t = b.transform;
            LevelObjects.transformObject(t, to, rot, Vector3.one, t.position, t.rotation, t.localScale);
        }

        // ---- Full state (resync) ----------------------------------------------------------

        public IEnumerable<byte[]> BuildFullState(CollabSession s)
        {
            var ms = new MemoryStream();
            var bw = new BinaryWriter(ms);
            int count = 0;
            long countPos = 0;
            bw.Write(0);
            foreach (var lo in EditorApi.AllObjects())
            {
                if (lo.transform == null) continue;
                bw.Write(lo.instanceID);
                bw.Write(lo.GUID.ToByteArray());
                bw.Write(lo.id);
                var t = lo.transform;
                Write(bw, t.position);
                bw.Write(t.rotation.x); bw.Write(t.rotation.y); bw.Write(t.rotation.z); bw.Write(t.rotation.w);
                Write(bw, t.localScale);
                var mat = EditorApi.CustomMaterialRef(lo);
                bw.Write(mat.GUID.ToByteArray());
                bw.Write(EditorApi.MaterialIndexRef(lo));
                bw.Write(EditorApi.OwnedCullingAllowedRef(lo));
                count++;
            }
            bw.Flush();
            ms.Position = countPos;
            bw.Write(count);
            bw.Flush();
            var data = Compression.Deflate(ms.ToArray());
            yield return s.NewOp(Msg.ObjFullState, data.Length + 16).Bytes(data).ToFrame();
        }

        private static void Write(BinaryWriter bw, Vector3 v)
        {
            bw.Write(v.x); bw.Write(v.y); bw.Write(v.z);
        }

        private void OnFullState(Packet p, PacketReader r)
        {
            var data = Compression.Inflate(r.Bytes());
            var br = new BinaryReader(new MemoryStream(data));
            int count = br.ReadInt32();
            var seen = new HashSet<uint>();
            int added = 0, moved = 0, removed = 0, replaced = 0, missing = 0;
            for (int i = 0; i < count; i++)
            {
                uint id = br.ReadUInt32();
                var guid = new Guid(br.ReadBytes(16));
                ushort assetId = br.ReadUInt16();
                var pos = new Vector3(br.ReadSingle(), br.ReadSingle(), br.ReadSingle());
                var rot = new Quaternion(br.ReadSingle(), br.ReadSingle(), br.ReadSingle(), br.ReadSingle());
                var scale = new Vector3(br.ReadSingle(), br.ReadSingle(), br.ReadSingle());
                var matGuid = new Guid(br.ReadBytes(16));
                int matIndex = br.ReadInt32();
                bool culling = br.ReadBoolean();
                seen.Add(id);
                var lo = EditorApi.FindObject(id);
                // Same id but another asset (id clash, e.g. from a paste): moving it would keep the wrong object.
                if (lo != null && (guid != Guid.Empty ? lo.GUID != guid : lo.id != assetId))
                {
                    if (lo.transform != null)
                    {
                        Deselect(lo.transform);
                        LevelObjects.removeObject(lo.transform);
                    }
                    lo = null;
                    replaced++;
                }
                if (lo == null)
                {
                    var t = AddLocal(id, guid, assetId, pos, rot, scale);
                    lo = t != null ? EditorApi.FindObject(t) : EditorApi.FindObject(id);
                    added++;
                }
                else if (lo.transform != null && (lo.transform.position != pos || lo.transform.rotation != rot || lo.transform.localScale != scale))
                {
                    LevelObjects.transformObject(lo.transform, pos, rot, scale, lo.transform.position, lo.transform.rotation, lo.transform.localScale);
                    moved++;
                }
                if (lo == null || lo.asset == null || lo.transform == null)
                {
                    missing++;
                    continue;
                }
                ApplyProps(lo, matGuid, matIndex, culling);
            }
            var toRemove = new List<LevelObject>();
            foreach (var lo in EditorApi.AllObjects())
                if (lo.transform != null && !seen.Contains(lo.instanceID)) toRemove.Add(lo);
            foreach (var lo in toRemove)
            {
                Deselect(lo.transform);
                LevelObjects.removeObject(lo.transform);
                removed++;
            }
            string msg = $"Objects resynced: +{added} ~{moved} -{removed}" + (replaced > 0 ? $" ({replaced} replaced: wrong asset)" : "");
            if (missing > 0) Gui.Error(msg + $" · {missing} objects use assets you don't have (see Assets tab)");
            else Gui.Success(msg);
        }
    }

    // ---- Hooks ---------------------------------------------------------------------------------

    [HarmonyPatch]
    internal static class ObjectAddPatch
    {
        static MethodBase TargetMethod() => AccessTools.Method(typeof(LevelObjects), "addObject",
            new[] { typeof(Vector3), typeof(Quaternion), typeof(Vector3), typeof(ushort), typeof(Guid), typeof(ELevelObjectPlacementOrigin) });

        static void Postfix(Transform __result)
        {
            if (__result == null || !ObjectSync.ShouldSend) return;
            ObjectSync.Instance.SendAdd(EditorApi.FindObject(__result));
        }
    }

    [HarmonyPatch(typeof(LevelObjects), nameof(LevelObjects.removeObject))]
    internal static class ObjectRemovePatch
    {
        static void Prefix(Transform select)
        {
            if (select == null || !ObjectSync.ShouldSend) return;
            ObjectSync.Instance.SendRemove(EditorApi.FindObject(select));
        }
    }

    [HarmonyPatch(typeof(LevelObjects), nameof(LevelObjects.transformObject))]
    internal static class ObjectTransformPatch
    {
        static void Postfix(Transform select, Vector3 fromPosition)
        {
            if (select == null || !ObjectSync.ShouldSend) return;
            if (select.CompareTag("Barricade") || select.CompareTag("Structure"))
            {
                foreach (var b in EditorApi.AllBuildables())
                    if (b.transform == select)
                    {
                        ObjectSync.Instance.SendBuildableTransform(b.id, fromPosition, select);
                        return;
                    }
                return;
            }
            ObjectSync.Instance.SendTransform(select);
        }
    }

    [HarmonyPatch(typeof(LevelObjects), nameof(LevelObjects.addBuildable))]
    internal static class BuildableAddPatch
    {
        static void Postfix(Transform __result, ushort id)
        {
            if (__result == null || !ObjectSync.ShouldSend) return;
            ObjectSync.Instance.SendBuildableAdd(__result, id);
        }
    }

    [HarmonyPatch(typeof(LevelObjects), nameof(LevelObjects.removeBuildable))]
    internal static class BuildableRemovePatch
    {
        static void Prefix(Transform select)
        {
            if (select == null || !ObjectSync.ShouldSend) return;
            foreach (var b in EditorApi.AllBuildables())
                if (b.transform == select)
                {
                    ObjectSync.Instance.SendBuildableRemove(b);
                    return;
                }
        }
    }

    [HarmonyPatch(typeof(LevelObject), "ReapplyMaterialOverrides")]
    internal static class ObjectMaterialPatch
    {
        static void Postfix(LevelObject __instance)
        {
            if (!ObjectSync.ShouldSend) return;
            ObjectSync.Instance.SendProps(__instance);
        }
    }

    [HarmonyPatch(typeof(LevelObject), "ReapplyOwnedCullingVolumeAllowed")]
    internal static class ObjectCullingPatch
    {
        static void Postfix(LevelObject __instance)
        {
            if (!ObjectSync.ShouldSend) return;
            ObjectSync.Instance.SendProps(__instance);
        }
    }
}
