using System;
using System.Collections.Generic;
using System.Linq;
using BetterUnturnedMaps.Collab.Net;
using BetterUnturnedMaps.Core;
using BetterUnturnedMaps.UI;
using SDG.Framework.Devkit;
using UnityEngine;

namespace BetterUnturnedMaps.Collab.Sync
{
    /// <summary>
    /// Replicates devkit hierarchy items (all volume types, location/airdrop nodes, devkit spawnpoints...).
    /// Adds/removes come from LevelHierarchy events; property and transform edits are found by diffing each
    /// item's serialized text, which catches every inspector field without hooking each one.
    /// </summary>
    public sealed class DevkitSync : ISyncModule, IResyncable
    {
        public string Name => "Devkit";
        public string ResyncKey => "devkit";

        private sealed class Entry
        {
            public IDevkitHierarchyItem Item;
            public Transform T;
            public string Text;
            public Vector3 P;
            public Quaternion R;
            public Vector3 S;
        }

        private CollabSession session;
        private readonly Dictionary<uint, Entry> cache = new Dictionary<uint, Entry>();
        private readonly HashSet<IDevkitHierarchyItem> pendingAdds = new HashSet<IDevkitHierarchyItem>();
        private readonly List<(uint id, IDevkitHierarchyItem item)> pendingRemoves = new List<(uint, IDevkitHierarchyItem)>();
        private List<uint> roundRobin = new List<uint>();
        private int rrIndex;
        private float lastTick, lastSelectedCheck;
        private bool live;

        public void Register(CollabSession s)
        {
            session = s;
            s.Handle(Msg.DevkitUpsert, OnUpsert);
            s.Handle(Msg.DevkitRemove, OnRemove);
            LevelHierarchy.itemAdded += OnItemAdded;
            LevelHierarchy.itemRemoved += OnItemRemoved;
        }

        public void OnLiveStart()
        {
            live = true;
            RebuildCache();
        }

        public void OnLiveStop()
        {
            live = false;
            cache.Clear();
            pendingAdds.Clear();
            pendingRemoves.Clear();
        }

        private void RebuildCache()
        {
            cache.Clear();
            foreach (var item in EditorApi.DevkitItems())
                Track(item);
            roundRobin = cache.Keys.ToList();
        }

        private Entry Track(IDevkitHierarchyItem item)
        {
            if (DevkitSerializer.IsExcluded(item) || item.instanceID == 0) return null;
            var t = (item as Component)?.transform;
            if (t == null) return null;
            var e = new Entry { Item = item, T = t, Text = SafeSerialize(item), P = t.position, R = t.rotation, S = t.localScale };
            cache[item.instanceID] = e;
            return e;
        }

        private static string SafeSerialize(IDevkitHierarchyItem item)
        {
            try { return DevkitSerializer.Serialize(item); }
            catch (Exception e)
            {
                Log.Exception(e, "Serialize " + item.GetType().Name);
                return null;
            }
        }

        private void OnItemAdded(IDevkitHierarchyItem item)
        {
            if (!live || CollabSession.ApplyingRemote || DevkitSerializer.IsExcluded(item)) return;
            pendingAdds.Add(item);
        }

        private void OnItemRemoved(IDevkitHierarchyItem item)
        {
            if (!live || CollabSession.ApplyingRemote || item == null || item.instanceID == 0) return;
            if (DevkitSerializer.IsExcluded(item)) return;
            pendingRemoves.Add((item.instanceID, item));
        }

        public void Tick()
        {
            // Removes first (an item can be removed and re-added in one frame by undo/redo).
            if (pendingRemoves.Count > 0)
            {
                var current = new HashSet<IDevkitHierarchyItem>(LevelHierarchy.instance.items);
                foreach (var (id, item) in pendingRemoves)
                {
                    if (current.Contains(item)) continue; // came back
                    cache.Remove(id);
                    session.SendOp(session.NewOp(Msg.DevkitRemove).UInt(id));
                }
                pendingRemoves.Clear();
            }

            if (pendingAdds.Count > 0)
            {
                var done = new List<IDevkitHierarchyItem>();
                foreach (var item in pendingAdds)
                {
                    if (item == null || (item is Component c && c == null)) { done.Add(item); continue; }
                    if (item.instanceID == 0) continue; // not assigned yet (vanilla paste assigns right after Instantiate)
                    done.Add(item);
                    // Added and removed again within the same frame (e.g. paste + undo): nothing to replicate.
                    if (item is Behaviour b && !b.isActiveAndEnabled) continue;
                    var e = Track(item);
                    if (e?.Text != null) SendUpsert(item, e.Text);
                }
                foreach (var d in done) pendingAdds.Remove(d);
            }

            float now = Time.realtimeSinceStartup;
            // Selected items: full diff often (inspector edits happen on the selection).
            if (now - lastSelectedCheck > 0.15f)
            {
                lastSelectedCheck = now;
                foreach (var sel in DevkitSelectionManager.selection)
                {
                    if (sel?.gameObject == null) continue;
                    var item = sel.gameObject.GetComponent<IDevkitHierarchyItem>();
                    if (item == null || item.instanceID == 0) continue;
                    CheckItem(item, fullDiff: true);
                }
            }

            if (now - lastTick < 0.1f) return;
            lastTick = now;
            // Transform check across everything (cheap), plus a few full diffs round-robin.
            int transformBudget = 3000;
            foreach (var e in cache.Values.ToList())
            {
                if (transformBudget-- <= 0) break;
                if (e.T == null) continue;
                if (e.T.position != e.P || e.T.rotation != e.R || e.T.localScale != e.S)
                    CheckItem(e.Item, fullDiff: true);
            }
            if (roundRobin.Count != cache.Count) roundRobin = cache.Keys.ToList();
            for (int i = 0; i < 25 && roundRobin.Count > 0; i++)
            {
                rrIndex = (rrIndex + 1) % roundRobin.Count;
                if (cache.TryGetValue(roundRobin[rrIndex], out var e)) CheckItem(e.Item, fullDiff: true);
            }
        }

        private void CheckItem(IDevkitHierarchyItem item, bool fullDiff)
        {
            if (item == null || (item is Component c && c == null) || DevkitSerializer.IsExcluded(item)) return;
            if (!cache.TryGetValue(item.instanceID, out var e))
            {
                e = Track(item);
                if (e?.Text != null) SendUpsert(item, e.Text);
                return;
            }
            var t = e.T;
            if (t == null) return;
            e.P = t.position;
            e.R = t.rotation;
            e.S = t.localScale;
            if (!fullDiff) return;
            var text = SafeSerialize(item);
            if (text == null || text == e.Text) return;
            e.Text = text;
            SendUpsert(item, text);
        }

        private void SendUpsert(IDevkitHierarchyItem item, string text)
        {
            session.SendOp(session.NewOp(Msg.DevkitUpsert, text.Length + 64).UInt(item.instanceID).Str(DevkitSerializer.TypeName(item)).Str(text));
        }

        // ---- Incoming ---------------------------------------------------------------------

        private IDevkitHierarchyItem FindItem(uint id)
        {
            if (cache.TryGetValue(id, out var e) && e.Item is Component c && c != null) return e.Item;
            foreach (var item in EditorApi.DevkitItems())
                if (item.instanceID == id) return item;
            return null;
        }

        private void OnUpsert(Packet p, PacketReader r)
        {
            uint id = r.UInt();
            string typeName = r.Str();
            string text = r.Str();
            var item = FindItem(id);
            if (item != null && item.GetType().FullName != typeName)
            {
                Log.Warn($"Devkit id {id} type mismatch ({item.GetType().FullName} vs {typeName}), replacing");
                DestroyItem(item);
                item = null;
            }
            if (item == null)
            {
                var type = DevkitSerializer.ResolveType(typeName);
                if (type == null)
                {
                    Log.Warn("Unknown devkit type " + typeName);
                    return;
                }
                item = DevkitSerializer.Create(type, id, text);
            }
            else
            {
                DevkitSerializer.Deserialize(item, text);
                LevelHierarchy.MarkDirty();
            }
            if (item != null && live) Track(item);
        }

        private void OnRemove(Packet p, PacketReader r)
        {
            uint id = r.UInt();
            if (id == 0)
            {
                int n = r.Int();
                var keep = new HashSet<uint>();
                for (int i = 0; i < n; i++) keep.Add(r.UInt());
                PruneExcept(keep);
                return;
            }
            var item = FindItem(id);
            cache.Remove(id);
            if (item != null) DestroyItem(item);
        }

        private static void DestroyItem(IDevkitHierarchyItem item)
        {
            var go = (item as Component)?.gameObject;
            if (go == null) return;
            DevkitSelectionManager.remove(new DevkitSelection(go, null));
            go.SetActive(false); // fires OnDisable -> LevelHierarchy.removeItem now, Destroy is deferred
            UnityEngine.Object.Destroy(go);
            LevelHierarchy.MarkDirty();
        }

        // ---- Resync -----------------------------------------------------------------------

        public IEnumerable<byte[]> BuildFullState(CollabSession s)
        {
            // Upserts for everything, then a "keep list" so the receiver can delete strays.
            var ids = new List<uint>();
            var frames = new List<byte[]>();
            foreach (var item in EditorApi.DevkitItems())
            {
                if (DevkitSerializer.IsExcluded(item) || item.instanceID == 0) continue;
                var text = SafeSerialize(item);
                if (text == null) continue;
                ids.Add(item.instanceID);
                frames.Add(s.NewOp(Msg.DevkitUpsert, text.Length + 64).UInt(item.instanceID).Str(DevkitSerializer.TypeName(item)).Str(text).ToFrame());
            }
            // Removal of strays: send remove for ids the client may have but we don't; the client handles
            // a DevkitRemove of 0 as "prune everything not upserted since the marker".
            var marker = s.NewOp(Msg.DevkitRemove).UInt(0).Int(ids.Count);
            foreach (var id in ids) marker.UInt(id);
            frames.Add(marker.ToFrame());
            return frames;
        }

        internal void PruneExcept(HashSet<uint> keep)
        {
            int n = 0;
            foreach (var item in EditorApi.DevkitItems())
            {
                if (DevkitSerializer.IsExcluded(item) || item.instanceID == 0) continue;
                if (keep.Contains(item.instanceID)) continue;
                cache.Remove(item.instanceID);
                DestroyItem(item);
                n++;
            }
            Gui.Success("Devkit items resynced (" + keep.Count + " kept, " + n + " removed)");
        }
    }
}
