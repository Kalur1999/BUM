using System;
using System.Collections.Generic;
using System.Linq;
using BetterUnturnedMaps.Collab.Net;
using BetterUnturnedMaps.Core;
using SDG.Framework.Foliage;
using UnityEngine;

namespace BetterUnturnedMaps.Collab.Sync
{
    /// <summary>Sends custom foliage collections to the others when they change.</summary>
    public sealed class CollectionSync : ISyncModule
    {
        public string Name => "Collections";
        private const int MaxElements = 256;
        private static CollectionSync instance;
        private CollabSession session;
        private readonly HashSet<FoliageInfoCollectionAsset> dirty = new HashSet<FoliageInfoCollectionAsset>();
        private float lastFlush;

        public void Register(CollabSession s)
        {
            instance = this;
            session = s;
            s.Handle(Msg.Collection, OnCollection);
        }

        public void OnLiveStart() => dirty.Clear();
        public void OnLiveStop() => dirty.Clear();

        public static void Changed(FoliageInfoCollectionAsset c) => instance?.dirty.Add(c);

        public void Tick()
        {
            if (dirty.Count == 0 || Time.realtimeSinceStartup - lastFlush < 0.5f) return;
            lastFlush = Time.realtimeSinceStartup;
            foreach (var c in dirty)
            {
                var w = session.NewOp(Msg.Collection, c.elements.Count * 40 + 128).Str(c.GUID.ToString("N")).Str(c.name).Bool(CollectionStore.Mine.Contains(c)).Short((short)c.elements.Count);
                foreach (var e in c.elements) w.Str(e.asset.GUID.ToString("N")).Float(e.weight);
                session.SendOp(w);
            }
            dirty.Clear();
        }

        private void OnCollection(Packet p, PacketReader r)
        {
            var guid = Guid.Parse(r.Str());
            string name = r.Str();
            bool alive = r.Bool();
            int n = r.Short();
            if (guid == Guid.Empty || n < 0 || n > MaxElements) return;
            var elements = new List<FoliageInfoCollectionAsset.FoliageInfoCollectionElement>();
            for (int i = 0; i < n; i++)
            {
                var id = Guid.Parse(r.Str());
                float weight = r.Float();
                elements.Add(CollectionStore.Make(id, float.IsNaN(weight) ? 0f : Mathf.Clamp01(weight)));
            }
            var known = CollectionStore.Mine.FirstOrDefault(c => c.GUID == guid);
            // Collections that belong to the game or a mod are never changed from outside.
            if (known == null && SDG.Unturned.Assets.find(guid) != null) return;
            if (alive) CollectionStore.Save(CollectionStore.Put(guid, CollectionStore.FreeName(name, known), elements));
            else if (known != null) CollectionStore.Delete(known);
        }
    }
}
