using System;
using System.Collections.Generic;
using System.Linq;
using BetterUnturnedMaps.Collab.Net;
using BetterUnturnedMaps.Core;
using SDG.Unturned;
using UnityEngine;

namespace BetterUnturnedMaps.Collab.Sync
{
    /// <summary>
    /// Every peer tells the others which Workshop item each asset used in the map comes from. A player who is
    /// missing an asset (e.g. invisible placeholder objects) can then subscribe to exactly the right items.
    /// Works in both directions: whoever has an item installed reports it.
    /// </summary>
    public sealed class AssetSync : ISyncModule
    {
        public string Name => "Assets";
        public static AssetSync Instance { get; private set; }

        public sealed class Source
        {
            public ulong Id;
            public string Sample = "";
            public readonly HashSet<string> Keys = new HashSet<string>();
            public readonly HashSet<string> ReportedBy = new HashSet<string>();
        }

        /// <summary>Workshop items other people use in this map.</summary>
        public readonly Dictionary<ulong, Source> Known = new Dictionary<ulong, Source>();
        public readonly Dictionary<string, ulong> KeyToWorkshop = new Dictionary<string, ulong>();
        /// <summary>The host's map is a Workshop map: its page lists required items.</summary>
        public ulong MapWorkshopId { get; private set; }
        public int Version { get; private set; }

        private CollabSession session;
        private bool replyPending, sendPending;
        private float lastCheck;
        private int lastSignature = -1;

        public void Register(CollabSession s)
        {
            Instance = this;
            session = s;
            s.Handle(Msg.AssetManifest, OnManifest);
        }

        public void OnLiveStart()
        {
            Known.Clear();
            KeyToWorkshop.Clear();
            MapWorkshopId = 0;
            Version++;
            lastSignature = Signature();
            SendManifest(request: true);
        }

        public void OnLiveStop() { }

        public void Tick()
        {
            if (replyPending || sendPending)
            {
                bool request = false;
                replyPending = sendPending = false;
                SendManifest(request);
            }
            if (Time.realtimeSinceStartup - lastCheck < 15f) return;
            lastCheck = Time.realtimeSinceStartup;
            int sig = Signature();
            if (sig == lastSignature) return;
            lastSignature = sig;
            SendManifest(request: false); // someone placed something new
        }

        /// <summary>Cheap change detector: distinct object assets + terrain/foliage counts.</summary>
        private static int Signature()
        {
            var set = new HashSet<Guid>();
            foreach (var o in EditorApi.AllObjects()) set.Add(o.GUID);
            return set.Count * 397 ^ (TerrainApi.Tiles?.Count ?? 0) ^ (SpawnApi.TableCount(SpawnKind.Item) << 16);
        }

        private void SendManifest(bool request)
        {
            var refs = AssetScanner.ScanMap();
            var groups = refs.Values.Where(r => !r.Missing)
                .Select(r => (r, ws: AssetScanner.WorkshopOf(r.Asset)))
                .Where(x => x.ws != 0)
                .GroupBy(x => x.ws)
                .ToList();
            var w = session.NewOp(Msg.AssetManifest, 1024);
            w.Bool(request).Long((long)(Level.info?.publishedFileId ?? 0)).Str(session.Self?.Name ?? Settings.Current.PlayerName);
            w.Int(groups.Count);
            foreach (var g in groups)
            {
                w.Long((long)g.Key);
                w.Str(string.Join(", ", g.Take(3).Select(x => AssetScanner.NameOf(x.r.Asset))));
                var keys = g.Select(x => x.r.Key).ToList();
                w.Int(keys.Count);
                foreach (var k in keys) w.Str(k);
            }
            session.SendOp(w);
        }

        private void OnManifest(Packet p, PacketReader r)
        {
            bool request = r.Bool();
            ulong mapWs = (ulong)r.Long();
            string who = r.Str();
            int n = r.Int();
            for (int i = 0; i < n; i++)
            {
                ulong id = (ulong)r.Long();
                string sample = r.Str();
                int k = r.Int();
                if (!Known.TryGetValue(id, out var src)) Known[id] = src = new Source { Id = id };
                src.Sample = sample;
                src.ReportedBy.Add(who);
                for (int j = 0; j < k; j++)
                {
                    string key = r.Str();
                    src.Keys.Add(key);
                    KeyToWorkshop[key] = id;
                }
                WorkshopApi.RequestDetails(id);
            }
            // Only the host's map can be a Workshop map; joiners have a local copy (id 0).
            if (mapWs != 0) MapWorkshopId = mapWs;
            Version++;
            if (request) replyPending = true; // can't send while applying a remote op
        }

        /// <summary>Re-announce soon (e.g. after downloading items, so others learn the mapping too).</summary>
        public void Announce() => sendPending = true;
    }
}
