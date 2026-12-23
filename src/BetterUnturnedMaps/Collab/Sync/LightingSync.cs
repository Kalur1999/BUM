using System;
using System.Collections.Generic;
using BetterUnturnedMaps.Collab.Net;
using BetterUnturnedMaps.Core;
using UnityEngine;

namespace BetterUnturnedMaps.Collab.Sync
{
    /// <summary>
    /// Sends lighting, fog, sky, sea level and weather settings as they change. Only the numbers that changed are sent, so two
    /// people can edit different settings at once. The preview time stays local.
    /// </summary>
    public sealed class LightingSync : ISyncModule, IResyncable
    {
        public string Name => "Lighting";
        public string ResyncKey => "lighting";
        /// <summary>Who changed what last, for the Lighting window.</summary>
        public string LastChangeBy, LastChangeWhat;
        public float LastChangeAt;

        private CollabSession session;
        private float[] last;
        private float lastCheck;

        public void Register(CollabSession s)
        {
            session = s;
            s.Handle(Msg.Lighting, OnLighting);
        }

        public void OnLiveStart()
        {
            last = LightingApi.Read();
            LastChangeBy = null;
        }

        public void OnLiveStop() => last = null;

        public void Tick()
        {
            if (last == null || Time.realtimeSinceStartup - lastCheck < 0.15f) return;
            lastCheck = Time.realtimeSinceStartup;
            var now = LightingApi.Read();
            var changed = new List<int>();
            for (int i = 0; i < now.Length; i++) if (now[i] != last[i]) changed.Add(i);
            if (changed.Count == 0) return;
            last = now;
            session.SendOp(Build(session, now, changed));
            Note(session.Self, changed);
        }

        private static PacketWriter Build(CollabSession s, float[] values, List<int> which)
        {
            var w = s.NewOp(Msg.Lighting, which.Count * 6 + 8).Short((short)which.Count);
            foreach (int i in which) w.Short((short)i).Float(values[i]);
            return w;
        }

        private void OnLighting(Packet p, PacketReader r)
        {
            var v = LightingApi.Read();
            var which = new List<int>();
            int n = r.Short();
            for (int k = 0; k < n; k++)
            {
                int i = r.Short();
                float f = r.Float();
                if (i < 0 || i >= v.Length || float.IsNaN(f) || float.IsInfinity(f)) continue;
                if (v[i] != f) which.Add(i);
                v[i] = f;
                if (last != null) last[i] = f;
            }
            if (which.Count == 0) return;
            LightingApi.Write(v);
            // Writing can round a value; take that as known so it is not sent back.
            if (last != null)
            {
                var written = LightingApi.Read();
                foreach (int i in which) last[i] = written[i];
            }
            Note(session.Peers.TryGetValue(p.Origin, out var peer) ? peer : null, which);
        }

        private void Note(Peer who, List<int> which)
        {
            LastChangeBy = who == null ? "?" : who.IsSelf ? UI.L.T("You") : who.Name;
            LastChangeWhat = LightingApi.Describe(which[0]);
            LastChangeAt = Time.realtimeSinceStartup;
        }

        public IEnumerable<byte[]> BuildFullState(CollabSession s)
        {
            var all = new List<int>();
            for (int i = 0; i < LightingApi.Count; i++) all.Add(i);
            yield return Build(s, LightingApi.Read(), all).ToFrame();
        }
    }
}
