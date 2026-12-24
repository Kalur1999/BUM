using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using BetterUnturnedMaps.Collab.Net;
using BetterUnturnedMaps.Collab.Sync;
using BetterUnturnedMaps.Core;
using BetterUnturnedMaps.UI;
using SDG.Unturned;
using UnityEngine;

namespace BetterUnturnedMaps.Collab
{
    public enum SessionMode
    {
        None,
        Host,
        Client,
    }

    public interface ISyncModule
    {
        string Name { get; }
        void Register(CollabSession s);
        /// <summary>Local editing becomes replicated (host started / client finished loading). Build caches here.</summary>
        void OnLiveStart();
        void OnLiveStop();
        /// <summary>Detect local changes and send ops. Main thread, editor ready, session live.</summary>
        void Tick();
    }

    public struct ChatLine
    {
        public string From;
        public Color Color;
        public string Text;
        public DateTime Time;
    }

    /// <summary>
    /// Collaborative editing session. Star topology: the host listens on TCP and/or Steam P2P inside the game; every op a
    /// client makes is applied locally first, sent to the host, applied there and forwarded to everyone else.
    /// Joining clients receive a fresh copy of the host's map, so everybody starts from identical state.
    /// </summary>
    public sealed class CollabSession
    {
        public const int ProtocolVersion = 7;

        public static CollabSession Instance { get; private set; }

        /// <summary>True while applying an op that came from the network (hooks must not re-broadcast).</summary>
        public static bool ApplyingRemote;
        public static short RemoteOrigin;

        public SessionMode Mode { get; private set; }
        public short SelfId { get; private set; }
        public PeerState LocalState { get; private set; }
        public string Status { get; private set; } = "Not connected";
        public readonly Dictionary<short, Peer> Peers = new Dictionary<short, Peer>();
        public readonly List<ChatLine> Chat = new List<ChatLine>();
        public readonly List<ISyncModule> Modules = new List<ISyncModule>();
        public string HostMapName { get; private set; }
        public float PingMs { get; private set; }
        public long OpsSent, OpsReceived;

        private readonly List<IConnectionListener> listeners = new List<IConnectionListener>();
        private float lastAdvertise;
        public bool SteamHosting { get; private set; }
        public int TcpPort { get; private set; }
        public string HostTransport => hostConn?.Transport ?? "";
        private Connection hostConn;
        private string password = "";
        private short nextPeerId = 2;
        private readonly Dictionary<Msg, Action<Packet, PacketReader>> handlers = new Dictionary<Msg, Action<Packet, PacketReader>>();
        private readonly List<Packet> bufferedOps = new List<Packet>();
        private float lastPresenceSent, lastPing;
        private Vector3 lastPresencePos;
        private Quaternion lastPresenceRot;
        private Vector3 lastPresenceCursor;
        private DateTime pingSentUtc;
        public readonly MapTransfer Transfer = new MapTransfer();

        public bool IsActive => Mode != SessionMode.None;
        public bool IsHost => Mode == SessionMode.Host;
        /// <summary>Local edits are replicated.</summary>
        public bool IsLive => Mode == SessionMode.Host || (Mode == SessionMode.Client && LocalState == PeerState.Ready);
        /// <summary>We are a guest the host only lets look around.</summary>
        public static bool ViewOnly => Instance != null && Instance.Mode == SessionMode.Client && Instance.LocalState == PeerState.Ready && Instance.Self?.CanEdit == false;
        public Peer Self => Peers.TryGetValue(SelfId, out var p) ? p : null;

        public static CollabSession GetOrCreate()
        {
            if (Instance == null)
            {
                Instance = new CollabSession();
                Instance.RegisterModules();
            }
            return Instance;
        }

        private void RegisterModules()
        {
            Modules.Add(new ObjectSync());
            Modules.Add(new DevkitSync());
            Modules.Add(new TerrainSync());
            Modules.Add(new SpawnSync());
            Modules.Add(new RoadSync());
            Modules.Add(new FoliageSync());
            Modules.Add(new ResourceSync());
            Modules.Add(new LightingSync());
            Modules.Add(new AssetSync());
            Modules.Add(new CollectionSync());
            foreach (var m in Modules) m.Register(this);
        }

        public void Handle(Msg type, Action<Packet, PacketReader> handler) => handlers[type] = handler;

        public T Module<T>() where T : class, ISyncModule => Modules.OfType<T>().FirstOrDefault();

        // ---- Starting / stopping -------------------------------------------------------------

        public bool StartHost(int port, string pass, bool tcp = true, bool steam = true)
        {
            if (IsActive) return false;
            if (!Bum.IsEditorReady)
            {
                Gui.Error("Open a map in the editor first, then host.");
                return false;
            }
            listeners.Clear();
            SteamHosting = false;
            TcpPort = 0;
            string problems = "";
            if (tcp)
            {
                try
                {
                    listeners.Add(new TcpListenerHost(port));
                    TcpPort = port;
                }
                catch (Exception e)
                {
                    problems += "TCP port " + port + ": " + e.Message + ". ";
                }
            }
            if (steam)
            {
                if (!SteamNet.Available) problems += "Steam is not available. ";
                else
                {
                    try
                    {
                        listeners.Add(SteamNet.Listen());
                        SteamHosting = true;
                    }
                    catch (Exception e)
                    {
                        problems += "Steam P2P: " + e.Message + ". ";
                    }
                }
            }
            if (listeners.Count == 0)
            {
                Gui.Error("Could not host: " + problems);
                return false;
            }
            if (problems.Length > 0) Gui.Error(problems.Trim());
            password = pass ?? "";
            Mode = SessionMode.Host;
            SelfId = 1;
            nextPeerId = 2;
            LocalState = PeerState.Ready;
            Peers.Clear();
            Peers[1] = new Peer { Id = 1, Name = Settings.Current.PlayerName, Color = Peer.Palette[0], State = PeerState.Ready, IsSelf = true };
            HostMapName = Level.info?.name;
            IdAllocator.HostInit();
            StartModules();
            Status = L.F("Hosting \"{0}\" ({1})", HostMapName, string.Join(" + ", listeners.Select(l => l.Describe)));
            Gui.Success(Status);
            if (SteamHosting)
            {
                SteamNet.Advertise(HostMapName, Peers.Count, password);
                AddChat("*", Color.gray, "Session started. Steam friends can join from their Co-op window or the Steam friends list (Join Game), or with your join code " + SteamNet.MySteamId + ".");
            }
            if (TcpPort > 0) AddChat("*", Color.gray, "LAN/IP: others can also connect to your IP on TCP port " + TcpPort + ".");
            return true;
        }

        public void Join(string address, int port, string pass)
        {
            if (IsActive) return;
            Mode = SessionMode.Client;
            LocalState = PeerState.Handshake;
            Status = L.F("Connecting to {0}...", address + ":" + port);
            Peers.Clear();
            bufferedOps.Clear();
            var name = Settings.Current.PlayerName;
            ThreadPool.QueueUserWorkItem(_ =>
            {
                try
                {
                    var c = TcpConnection.Connect(address, port);
                    Bum.RunOnMainThread(() =>
                    {
                        if (Mode != SessionMode.Client || hostConn != null)
                        {
                            c.Close("Cancelled");
                            return;
                        }
                        hostConn = c;
                        Status = L.T("Connected");
                        var w = new PacketWriter(Msg.Hello, 0).Int(ProtocolVersion).Str(name).Str(pass ?? "").Str(Bum.Version);
                        hostConn.Send(w);
                    });
                }
                catch (Exception e)
                {
                    Bum.RunOnMainThread(() =>
                    {
                        Gui.Error("Join failed: " + e.Message);
                        Stop("Join failed: " + e.Message);
                    });
                }
            });
        }

        /// <summary>Join a host through Steam P2P (friends list, invite or join code). No port forwarding needed.</summary>
        public void JoinSteam(ulong hostSteamId, string pass)
        {
            if (IsActive) return;
            if (!SteamNet.Available)
            {
                Gui.Error("Steam is not available");
                return;
            }
            if (hostSteamId == SteamNet.MySteamId && !SteamNet.AllowSelfConnect)
            {
                Gui.Error("That join code is your own Steam account");
                return;
            }
            JoinWith(() => SteamNet.Connect(hostSteamId), "Connecting to " + SteamNet.NameOf(hostSteamId) + " over Steam...", pass);
        }

        /// <summary>Start a client session on a connection made by the given factory (Steam transports).</summary>
        public void JoinWith(Func<Connection> connect, string status, string pass)
        {
            if (IsActive) return;
            Mode = SessionMode.Client;
            LocalState = PeerState.Handshake;
            Peers.Clear();
            bufferedOps.Clear();
            try
            {
                hostConn = connect();
            }
            catch (Exception e)
            {
                Gui.Error("Join failed: " + e.Message);
                Stop("Join failed: " + e.Message);
                return;
            }
            Status = status;
            // Queued until the route is up.
            hostConn.Send(new PacketWriter(Msg.Hello, 0).Int(ProtocolVersion).Str(Settings.Current.PlayerName).Str(pass ?? "").Str(Bum.Version));
        }

        public void Stop(string reason)
        {
            if (!IsActive) return;
            bool wasLive = IsLive;
            Log.Info("Session stopping: " + reason);
            try
            {
                if (IsHost)
                {
                    var w = new PacketWriter(Msg.Kick, SelfId).Str("Host ended the session");
                    var frame = w.ToFrame();
                    foreach (var p in Peers.Values)
                        if (p.Conn != null)
                        {
                            p.Conn.SendFrame(frame);
                            p.Conn.CloseGracefully("Session ended");
                        }
                }
                else
                {
                    hostConn?.CloseGracefully(reason);
                }
            }
            catch (Exception e)
            {
                Log.Exception(e, "Stop");
            }
            foreach (var l in listeners)
            {
                try { l.Dispose(); } catch { }
            }
            listeners.Clear();
            if (SteamHosting) SteamNet.StopAdvertising();
            SteamHosting = false;
            hostConn = null;
            if (wasLive) StopModules();
            if (Bum.IsEditorReady) IdAllocator.SyncVanillaCounters();
            IdAllocator.Reset();
            Transfer.Cancel();
            Mode = SessionMode.None;
            LocalState = PeerState.Handshake;
            Peers.Clear();
            bufferedOps.Clear();
            Status = L.F("Not connected ({0})", L.T(reason));
            AddChat("*", Color.gray, "Session ended: " + reason);
        }

        private void StartModules()
        {
            foreach (var m in Modules)
            {
                try { m.OnLiveStart(); }
                catch (Exception e) { Log.Exception(e, m.Name + ".OnLiveStart"); }
            }
        }

        private void StopModules()
        {
            foreach (var m in Modules)
            {
                try { m.OnLiveStop(); }
                catch (Exception e) { Log.Exception(e, m.Name + ".OnLiveStop"); }
            }
        }

        // ---- Sending -------------------------------------------------------------------------

        public PacketWriter NewOp(Msg type, int capacity = 64) => new PacketWriter(type, SelfId, capacity);

        /// <summary>Client only: control message straight to the host.</summary>
        internal void SendToHost(PacketWriter w) => hostConn?.Send(w);

        /// <summary>Replicate a locally made change. No-op when not live or while applying a remote op.</summary>
        public void SendOp(PacketWriter w)
        {
            if (!IsLive || ApplyingRemote) return;
            if (ViewOnly)
            {
                // A change slipped past the blocked tools (vanilla sliders, lists): fetch that part from the host again.
                if (ResyncKeyOf(w.Type) is string key) refusedLocal.Add(key);
                refusedLocalAt = Time.realtimeSinceStartup;
                return;
            }
            OpsSent++;
            var frame = w.ToFrame();
            if (IsHost) BroadcastFrame(frame, -1);
            else hostConn?.SendFrame(frame);
        }

        /// <summary>Host only: send frame to every peer except `except`.</summary>
        private void BroadcastFrame(byte[] frame, short except)
        {
            foreach (var p in Peers.Values)
            {
                if (p.IsSelf || p.Id == except || p.Conn == null) continue;
                if (p.State == PeerState.Handshake) continue;
                SendToPeer(p, frame);
            }
        }

        internal void SendToPeer(Peer p, byte[] frame)
        {
            if (p.PendingFrames != null) p.PendingFrames.Add(frame);
            else p.Conn?.SendFrame(frame);
        }

        /// <summary>Control message to everybody (host) or to the host (client).</summary>
        public void SendControl(PacketWriter w)
        {
            if (!IsActive) return;
            var frame = w.ToFrame();
            if (IsHost) BroadcastFrame(frame, -1);
            else hostConn?.SendFrame(frame);
        }

        public static byte[] FrameOf(Packet p)
        {
            int total = 1 + p.Data.Length;
            var frame = new byte[4 + total];
            frame[0] = (byte)total;
            frame[1] = (byte)(total >> 8);
            frame[2] = (byte)(total >> 16);
            frame[3] = (byte)(total >> 24);
            frame[4] = (byte)p.Type;
            Buffer.BlockCopy(p.Data, 0, frame, 5, p.Data.Length);
            return frame;
        }

        public void SendChat(string text)
        {
            if (string.IsNullOrWhiteSpace(text)) return;
            var self = Self;
            AddChat(self?.Name ?? Settings.Current.PlayerName, self?.Color ?? Color.white, text);
            if (IsActive) SendControl(new PacketWriter(Msg.Chat, SelfId).Str(text));
        }

        public void RequestIdBlock(IdKind kind)
        {
            if (IsHost)
            {
                IdAllocator.HostGrant(kind, out var s, out var c);
                IdAllocator.AcceptGrant(kind, s, c, IdAllocator.HostNext(kind));
            }
            else
            {
                hostConn?.Send(new PacketWriter(Msg.IdBlockRequest, SelfId).Byte((byte)kind));
            }
        }

        /// <summary>Ask everybody (including us) to save the map now.</summary>
        public void SaveAll()
        {
            if (!IsActive) return;
            var w = new PacketWriter(Msg.SaveAll, SelfId).Str(Self?.Name ?? "?");
            SendControl(w);
            DoSave(Self?.Name ?? "you");
        }

        private void DoSave(string by)
        {
            try
            {
                Level.save();
                Gui.Success("Map saved (requested by " + by + ")");
            }
            catch (Exception e)
            {
                Log.Exception(e, "SaveAll");
                Gui.Error("Save failed: " + e.Message);
            }
        }

        private readonly HashSet<string> refusedLocal = new HashSet<string>();
        private float refusedLocalAt;

        /// <summary>Which resync restores what this message changed.</summary>
        private static string ResyncKeyOf(Msg m)
        {
            byte b = (byte)m;
            if (b >= 40 && b < 60) return "objects";
            if (b >= 60 && b < 80) return "devkit";
            if (b >= 80 && b < 100) return "terrain";
            if (b >= 100 && b < 120) return "spawns";
            switch (m)
            {
                case Msg.Roads: case Msg.RoadPatch: return "roads";
                case Msg.FoliageTile: return "foliage";
                case Msg.TreeRegion: return "trees";
                case Msg.Lighting: return "lighting";
            }
            return null;
        }

        /// <summary>Host: let a guest edit, or only look around.</summary>
        public void SetCanEdit(short peerId, bool canEdit)
        {
            if (!IsHost || !Peers.TryGetValue(peerId, out var p) || p.IsSelf || p.CanEdit == canEdit) return;
            p.CanEdit = canEdit;
            BroadcastFrame(new PacketWriter(Msg.Role, SelfId).Short(p.Id).Bool(canEdit).ToFrame(), -1);
            AddChat("*", p.Color, L.F(canEdit ? "{0} can now edit" : "{0} can now only look around", p.Name));
        }

        public void Kick(short peerId)
        {
            if (!IsHost || !Peers.TryGetValue(peerId, out var p) || p.Conn == null) return;
            p.Conn.Send(new PacketWriter(Msg.Kick, SelfId).Str("Kicked by host"));
            p.Conn.CloseGracefully("Kicked");
        }

        public void AddChat(string from, Color c, string text)
        {
            Chat.Add(new ChatLine { From = from, Color = c, Text = text, Time = DateTime.Now });
            if (Chat.Count > 200) Chat.RemoveAt(0);
        }

        // ---- Per frame ----------------------------------------------------------------------

        public void Update()
        {
            SteamNet.Pump(); // also flushes connections that are closing after Stop()
            if (!IsActive) return;
            if (IsHost) UpdateHost();
            else UpdateClient();

            if (IsLive && Bum.IsEditorReady)
            {
                SendPresenceIfNeeded();
                foreach (var m in Modules)
                {
                    long t = Perf.Begin();
                    try { m.Tick(); }
                    catch (Exception e) { ThrottledError(m.Name + ".Tick", e); }
                    Perf.End(t, "sync." + m.Name);
                }
            }
        }

        private float lastErr;

        private void ThrottledError(string ctx, Exception e)
        {
            if (Time.realtimeSinceStartup - lastErr < 2f) return;
            lastErr = Time.realtimeSinceStartup;
            Log.Exception(e, ctx);
        }

        private void UpdateHost()
        {
            if (!Bum.IsEditorReady)
            {
                Stop("Host left the editor");
                return;
            }
            if (SteamHosting && Time.realtimeSinceStartup - lastAdvertise > 5f)
            {
                lastAdvertise = Time.realtimeSinceStartup;
                SteamNet.Advertise(HostMapName, Peers.Count, password); // Unturned rewrites rich presence on scene changes
            }
            foreach (var l in listeners)
            while (l.Accepted.TryDequeue(out var conn))
            {
                var p = new Peer { Id = 0, State = PeerState.Handshake, Conn = conn };
                conn.Tag = p;
                pendingHandshakes.Add(p);
                Log.Info("Incoming connection from " + conn.RemoteAddress);
            }

            for (int i = pendingHandshakes.Count - 1; i >= 0; i--)
            {
                var p = pendingHandshakes[i];
                if (p.Conn.IsClosed || (DateTime.UtcNow - p.Conn.LastReceiveUtc).TotalSeconds > 20)
                {
                    p.Conn.Close("Handshake timeout");
                    pendingHandshakes.RemoveAt(i);
                    continue;
                }
                if (p.Conn.Incoming.TryDequeue(out var packet))
                {
                    pendingHandshakes.RemoveAt(i);
                    HostHandshake(p, packet);
                }
            }

            foreach (var p in Peers.Values.ToList())
            {
                if (p.IsSelf || p.Conn == null) continue;
                int budget = 400;
                while (budget-- > 0 && p.Conn.Incoming.TryDequeue(out var packet))
                {
                    try { HostReceive(p, packet); }
                    catch (Exception e) { ThrottledError("HostReceive " + packet.Type, e); }
                }
                // Steam watches its connections on its own thread; TCP has a heartbeat from its writer thread.
                if (p.Conn.IsClosed || (p.Conn.HasIdleHeartbeat && (DateTime.UtcNow - p.Conn.LastReceiveUtc).TotalSeconds > 60))
                {
                    RemovePeer(p, p.Conn.CloseReason ?? "timeout");
                }
            }

            foreach (var p in Peers.Values)
            {
                if (p.Refused.Count == 0 || Time.realtimeSinceStartup - p.RefusedAt < 1f) continue;
                foreach (var key in p.Refused) SendFullState(p, key);
                p.Refused.Clear();
            }

            Transfer.HostTick(this);

            if (Time.realtimeSinceStartup - lastPing > 5f)
            {
                lastPing = Time.realtimeSinceStartup;
                pingSentUtc = DateTime.UtcNow;
                BroadcastFrame(new PacketWriter(Msg.Ping, SelfId).Long(pingSentUtc.Ticks).ToFrame(), -1);
            }
        }

        private readonly List<Peer> pendingHandshakes = new List<Peer>();

        private void HostHandshake(Peer p, Packet packet)
        {
            if (packet.Type != Msg.Hello)
            {
                p.Conn.Close("Expected hello");
                return;
            }
            var r = new PacketReader(packet);
            int version = r.Int();
            string name = r.Str();
            string pass = r.Str();
            string modVersion = r.AtEnd ? "?" : r.Str();
            if (version != ProtocolVersion)
            {
                Reject(p, "Version mismatch: host has BetterUnturnedMaps " + Bum.Version + " (protocol " + ProtocolVersion + "), you have " + modVersion + " (protocol " + version + ")");
                return;
            }
            if (!string.IsNullOrEmpty(password) && pass != password)
            {
                Reject(p, "Wrong session password");
                return;
            }
            int limit = Settings.Current.PlayerLimit;
            if (limit > 0 && Peers.Count >= limit)
            {
                Reject(p, "The session is full (" + Peers.Count + " of " + limit + " people)");
                return;
            }
            p.CanEdit = Settings.Current.GuestsCanEdit;
            p.Id = nextPeerId++;
            p.Name = string.IsNullOrWhiteSpace(name) ? "User" + p.Id : Gui.Plain(Shorten(name.Trim(), 32));
            p.Color = Peer.Palette[(p.Id - 1) % Peer.Palette.Length];
            p.State = PeerState.Transferring;
            Peers[p.Id] = p;

            IdAllocator.HostGrant(IdKind.Object, out var os, out var oc);
            IdAllocator.HostGrant(IdKind.Devkit, out var ds, out var dc);
            var w = new PacketWriter(Msg.Welcome, SelfId)
                .Short(p.Id).Str(HostMapName ?? "").Color(p.Color).Bool(p.CanEdit)
                .UInt(os).UInt(oc).UInt(IdAllocator.HostNext(IdKind.Object))
                .UInt(ds).UInt(dc).UInt(IdAllocator.HostNext(IdKind.Devkit));
            var others = Peers.Values.Where(x => x.Id != p.Id).ToList();
            w.Int(others.Count);
            foreach (var o in others) w.Short(o.Id).Str(o.Name).Color(o.Color).Byte((byte)o.State).Bool(o.CanEdit);
            p.Conn.Send(w);

            BroadcastFrame(new PacketWriter(Msg.PeerJoined, SelfId).Short(p.Id).Str(p.Name).Color(p.Color).Byte((byte)p.State).Bool(p.CanEdit).ToFrame(), p.Id);
            AddChat("*", p.Color, p.Name + " joined (" + p.Conn.RemoteAddress + "), sending map...");
            Gui.Toast(p.Name + " is joining");

            // Snapshot the map (saves it!) and stream it. Ops made from now on are buffered for this peer.
            p.PendingFrames = new List<byte[]>();
            Transfer.HostSendMap(this, p);
        }

        private static string Shorten(string s, int max) => s.Length <= max ? s : s.Substring(0, max);

        private void Reject(Peer p, string reason)
        {
            Log.Info("Rejecting " + p.Conn.RemoteAddress + ": " + reason);
            p.Conn.Send(new PacketWriter(Msg.Reject, SelfId).Str(reason));
            p.Conn.CloseGracefully(reason);
        }

        /// <summary>Called by MapTransfer once the snapshot frames for this peer were queued.</summary>
        internal void FlushPending(Peer p)
        {
            var pending = p.PendingFrames;
            p.PendingFrames = null;
            if (pending == null || p.Conn == null) return;
            foreach (var f in pending) p.Conn.SendFrame(f);
        }

        private void RemovePeer(Peer p, string reason)
        {
            if (!Peers.Remove(p.Id)) return;
            p.Conn?.Close(reason);
            BroadcastFrame(new PacketWriter(Msg.PeerLeft, SelfId).Short(p.Id).Str(reason).ToFrame(), -1);
            AddChat("*", p.Color, p.Name + " left (" + reason + ")");
            Gui.Toast(p.Name + " left");
        }

        private void HostReceive(Peer p, Packet packet)
        {
            switch (packet.Type)
            {
                case Msg.Ready:
                    p.State = PeerState.Ready;
                    BroadcastFrame(new PacketWriter(Msg.PeerReady, SelfId).Short(p.Id).ToFrame(), p.Id);
                    AddChat("*", p.Color, p.Name + " finished loading" + (p.CanEdit ? " and is now editing" : " and is looking around"));
                    Gui.Success(p.Name + (p.CanEdit ? " is now editing with you" : " joined and can look around"));
                    return;
                case Msg.Pong:
                {
                    var r = new PacketReader(packet);
                    long ticks = r.Long();
                    PingMs = (float)(DateTime.UtcNow - new DateTime(ticks)).TotalMilliseconds;
                    return;
                }
                case Msg.Ping:
                    p.Conn.Send(new PacketWriter(Msg.Pong, SelfId).Long(new PacketReader(packet).Long()));
                    return;
                case Msg.Chat:
                {
                    var r = new PacketReader(packet);
                    AddChat(p.Name, p.Color, Shorten(r.Str(), 1000));
                    BroadcastFrame(FrameOf(ForceOrigin(packet, p.Id)), p.Id);
                    return;
                }
                case Msg.Presence:
                    ReadPresence(p, new PacketReader(packet));
                    BroadcastFrame(FrameOf(ForceOrigin(packet, p.Id)), p.Id);
                    return;
                case Msg.IdBlockRequest:
                {
                    var kind = (IdKind)new PacketReader(packet).Byte();
                    IdAllocator.HostGrant(kind, out var s, out var c);
                    p.Conn.Send(new PacketWriter(Msg.IdBlockGrant, SelfId).Byte((byte)kind).UInt(s).UInt(c).UInt(IdAllocator.HostNext(kind)));
                    return;
                }
                case Msg.SaveAll:
                {
                    if (!p.CanEdit) return;
                    var by = new PacketReader(packet).Str();
                    BroadcastFrame(FrameOf(packet), p.Id);
                    DoSave(by);
                    return;
                }
                case Msg.ResyncRequest:
                    HandleResyncRequest(p, packet);
                    return;
                case Msg.MapNeed:
                    Transfer.HostOnNeed(this, p, packet);
                    return;
            }

            if ((byte)packet.Type < 40) return; // unknown control
            if (p.State != PeerState.Ready) return;
            if (!p.CanEdit)
            {
                if (ResyncKeyOf(packet.Type) is string key) p.Refused.Add(key);
                p.RefusedAt = Time.realtimeSinceStartup;
                return;
            }
            packet = ForceOrigin(packet, p.Id);
            p.OpsSent++;
            ApplyRemote(packet);
            BroadcastFrame(FrameOf(packet), p.Id);
        }

        /// <summary>Host never trusts the origin field a client wrote.</summary>
        private static Packet ForceOrigin(Packet p, short origin)
        {
            if (p.Data.Length >= 2)
            {
                p.Data[0] = (byte)origin;
                p.Data[1] = (byte)(origin >> 8);
            }
            p.Origin = origin;
            return p;
        }

        private void UpdateClient()
        {
            if (hostConn == null) return; // still connecting
            int budget = 2000;
            while (budget-- > 0 && hostConn.Incoming.TryDequeue(out var packet))
            {
                try { ClientReceive(packet); }
                catch (Exception e) { ThrottledError("ClientReceive " + packet.Type, e); }
                if (hostConn == null) return;
            }
            if (hostConn.IsClosed)
            {
                string reason = hostConn.CloseReason ?? "connection lost";
                Gui.Error("Disconnected from host: " + reason);
                Stop("Disconnected: " + reason);
                return;
            }
            if (hostConn.HasIdleHeartbeat && (DateTime.UtcNow - hostConn.LastReceiveUtc).TotalSeconds > 60)
            {
                Gui.Error("Host timed out");
                Stop("Host timed out");
                return;
            }

            if (refusedLocal.Count > 0 && Time.realtimeSinceStartup - refusedLocalAt > 0.5f)
            {
                foreach (var key in refusedLocal) hostConn.Send(new PacketWriter(Msg.ResyncRequest, SelfId).Str(key));
                refusedLocal.Clear();
                Gui.Toast(L.T("You can only look around, so that change was undone"), Theme.Warning, 4f);
            }

            if (LocalState == PeerState.Transferring)
            {
                var ts = Transfer.ClientState;
                if (ts == MapTransfer.ClientPhase.Failed)
                {
                    Stop("Map transfer failed: " + Transfer.ProgressText);
                    return;
                }
                if (ts == MapTransfer.ClientPhase.Loading)
                {
                    LocalState = PeerState.Loading;
                    if (Peers.TryGetValue(SelfId, out var me)) me.State = PeerState.Loading;
                    Status = L.F("Loading map \"{0}\"...", HostMapName);
                }
                else if (ts != MapTransfer.ClientPhase.Idle)
                {
                    Status = Transfer.ProgressText;
                }
            }

            if (LocalState == PeerState.Loading && Transfer.ClientMapLoaded())
            {
                FinishClientLoad();
            }
        }

        private void FinishClientLoad()
        {
            LocalState = PeerState.Ready;
            if (Peers.TryGetValue(SelfId, out var me)) me.State = PeerState.Ready;
            // Apply everything that happened while we were downloading/loading.
            int n = bufferedOps.Count;
            foreach (var p in bufferedOps)
            {
                try { ApplyRemote(p); }
                catch (Exception e) { ThrottledError("Buffered op " + p.Type, e); }
            }
            bufferedOps.Clear();
            // Tell the host first: it ignores our ops until it knows we're ready.
            hostConn.Send(new PacketWriter(Msg.Ready, SelfId));
            StartModules();
            Status = L.F("Editing \"{0}\", {1} people", HostMapName, Peers.Count);
            Gui.Success("Joined session. Applied " + n + " pending change(s).");
            AddChat("*", Color.gray, "You joined the session.");
        }

        private void ClientReceive(Packet packet)
        {
            switch (packet.Type)
            {
                case Msg.Reject:
                {
                    string reason = new PacketReader(packet).Str();
                    Gui.Error("Host rejected you: " + reason);
                    Stop("Rejected: " + reason);
                    return;
                }
                case Msg.Kick:
                {
                    string reason = new PacketReader(packet).Str();
                    Gui.Error(reason);
                    Stop(reason);
                    return;
                }
                case Msg.Welcome:
                {
                    var r = new PacketReader(packet);
                    SelfId = r.Short();
                    HostMapName = r.Str();
                    var color = r.Color();
                    bool canEdit = r.Bool();
                    IdAllocator.Reset();
                    uint os = r.UInt(), oc = r.UInt(), on = r.UInt();
                    uint ds = r.UInt(), dc = r.UInt(), dn = r.UInt();
                    IdAllocator.AcceptGrant(IdKind.Object, os, oc, on);
                    IdAllocator.AcceptGrant(IdKind.Devkit, ds, dc, dn);
                    Peers.Clear();
                    Peers[SelfId] = new Peer { Id = SelfId, Name = Settings.Current.PlayerName, Color = color, IsSelf = true, CanEdit = canEdit, State = PeerState.Transferring };
                    int count = r.Int();
                    for (int i = 0; i < count; i++)
                    {
                        var p = new Peer { Id = r.Short(), Name = r.Str(), Color = r.Color(), State = (PeerState)r.Byte(), CanEdit = r.Bool() };
                        Peers[p.Id] = p;
                    }
                    LocalState = PeerState.Transferring;
                    Status = L.F("Downloading map \"{0}\"...", HostMapName);
                    return;
                }
                case Msg.MapManifest:
                case Msg.MapPart:
                case Msg.MapDone:
                    if (LocalState == PeerState.Transferring) Transfer.ClientReceive(this, packet);
                    return;
                case Msg.PeerJoined:
                {
                    var r = new PacketReader(packet);
                    var p = new Peer { Id = r.Short(), Name = r.Str(), Color = r.Color(), State = (PeerState)r.Byte(), CanEdit = r.Bool() };
                    Peers[p.Id] = p;
                    AddChat("*", p.Color, p.Name + " is joining");
                    return;
                }
                case Msg.Role:
                {
                    var r = new PacketReader(packet);
                    if (!Peers.TryGetValue(r.Short(), out var p)) return;
                    p.CanEdit = r.Bool();
                    AddChat("*", p.Color, L.F(p.CanEdit ? "{0} can now edit" : "{0} can now only look around", p.Name));
                    if (p.IsSelf) Gui.Toast(L.T(p.CanEdit ? "The host lets you edit now" : "You can only look around now"), 5f);
                    return;
                }
                case Msg.PeerReady:
                {
                    short id = new PacketReader(packet).Short();
                    if (Peers.TryGetValue(id, out var p))
                    {
                        p.State = PeerState.Ready;
                        AddChat("*", p.Color, p.Name + (p.CanEdit ? " is now editing" : " is looking around"));
                    }
                    return;
                }
                case Msg.PeerLeft:
                {
                    var r = new PacketReader(packet);
                    short id = r.Short();
                    string reason = r.Str();
                    if (Peers.TryGetValue(id, out var p))
                    {
                        Peers.Remove(id);
                        AddChat("*", p.Color, p.Name + " left (" + reason + ")");
                        Gui.Toast(p.Name + " left");
                    }
                    return;
                }
                case Msg.Ping:
                {
                    long t = new PacketReader(packet).Long();
                    hostConn.Send(new PacketWriter(Msg.Pong, SelfId).Long(t));
                    return;
                }
                case Msg.Chat:
                {
                    var r = new PacketReader(packet);
                    var from = Peers.TryGetValue(r.Origin, out var p) ? p : null;
                    AddChat(from?.Name ?? "?", from?.Color ?? Color.white, r.Str());
                    return;
                }
                case Msg.Notice:
                    AddChat("*", Color.gray, new PacketReader(packet).Str());
                    return;
                case Msg.Presence:
                {
                    var r = new PacketReader(packet);
                    if (Peers.TryGetValue(r.Origin, out var p)) ReadPresence(p, r);
                    return;
                }
                case Msg.IdBlockGrant:
                {
                    var r = new PacketReader(packet);
                    var kind = (IdKind)r.Byte();
                    IdAllocator.AcceptGrant(kind, r.UInt(), r.UInt(), r.UInt());
                    return;
                }
                case Msg.SaveAll:
                {
                    var by = new PacketReader(packet).Str();
                    if (LocalState == PeerState.Ready) DoSave(by);
                    return;
                }
            }

            if ((byte)packet.Type < 40) return;
            if (LocalState != PeerState.Ready)
            {
                bufferedOps.Add(packet);
                return;
            }
            ApplyRemote(packet);
        }

        public void ApplyRemote(Packet packet)
        {
            if (!handlers.TryGetValue(packet.Type, out var h))
            {
                ThrottledError("No handler", new InvalidOperationException("Unhandled op " + packet.Type));
                return;
            }
            OpsReceived++;
            bool prev = ApplyingRemote;
            short prevOrigin = RemoteOrigin;
            ApplyingRemote = true;
            RemoteOrigin = packet.Origin;
            try
            {
                h(packet, new PacketReader(packet));
            }
            finally
            {
                ApplyingRemote = prev;
                RemoteOrigin = prevOrigin;
            }
        }

        // ---- Presence -----------------------------------------------------------------------

        public string CurrentActivity = "";

        private void SendPresenceIfNeeded()
        {
            float now = Time.realtimeSinceStartup;
            if (now - lastPresenceSent < 0.1f) return;
            var pos = EditorApi.CameraPosition;
            var rot = EditorApi.CameraRotation;
            bool moved = (pos - lastPresencePos).sqrMagnitude > 0.01f || Quaternion.Angle(rot, lastPresenceRot) > 0.5f;
            bool hasCursor = EditorApi.TryGetCursorHit(out var hit);
            if (hasCursor && (hit.point - lastPresenceCursor).sqrMagnitude > 0.06f) moved = true;
            if (!moved && now - lastPresenceSent < 1f) return;
            lastPresenceSent = now;
            lastPresencePos = pos;
            lastPresenceRot = rot;
            lastPresenceCursor = hit.point;
            EditorApi.TryGetBrush(out float radius, out float falloff);
            CurrentActivity = DescribeActivity();
            var w = new PacketWriter(Msg.Presence, SelfId).Vec3(pos).Quat(rot).Bool(hasCursor).Vec3(hasCursor ? hit.point : Vector3.zero).Str(CurrentActivity).Float(radius).Float(falloff);
            SendControl(w);
            var self = Self;
            if (self != null)
            {
                self.CamPos = pos;
                self.CamRot = rot;
            }
        }

        private static string DescribeActivity()
        {
            try
            {
                if (EditorObjects.isBuilding) return "Objects";
                if (EditorSpawns.isSpawning) return "Spawns";
                if (EditorRoads.isPaving) return "Roads";
                if (EditorNavigation.isPathfinding) return "Navigation";
                if (EditorTerrainUI.active) return "Terrain";
                if (EditorEnvironmentUI.active) return "Environment";
                if (EditorLevelUI.active) return "Level";
            }
            catch { }
            return "";
        }

        private static void ReadPresence(Peer p, PacketReader r)
        {
            p.CamPos = r.Vec3();
            p.CamRot = r.Quat();
            p.HasCursor = r.Bool();
            p.CursorPos = r.Vec3();
            p.Activity = r.Str();
            p.BrushRadius = Mathf.Clamp(r.Float(), 0f, 2048f);
            p.BrushFalloff = Mathf.Clamp01(r.Float());
            p.LastPresenceTime = Time.realtimeSinceStartup;
        }

        // ---- Resync -------------------------------------------------------------------------

        /// <summary>Client: ask the host to resend authoritative state for a subsystem.</summary>
        public void RequestResync(string what)
        {
            if (Mode != SessionMode.Client || LocalState != PeerState.Ready) return;
            hostConn?.Send(new PacketWriter(Msg.ResyncRequest, SelfId).Str(what));
            Gui.Toast("Requested " + what + " resync from host...");
        }

        private void HandleResyncRequest(Peer p, Packet packet)
        {
            string what = new PacketReader(packet).Str();
            Log.Info(p.Name + " requested resync of " + what);
            SendFullState(p, what);
        }

        private void SendFullState(Peer p, string what)
        {
            foreach (var m in Modules)
            {
                if (m is IResyncable rs && (what == "all" || string.Equals(rs.ResyncKey, what, StringComparison.OrdinalIgnoreCase)))
                {
                    try
                    {
                        foreach (var frame in rs.BuildFullState(this))
                            SendToPeer(p, frame);
                    }
                    catch (Exception e)
                    {
                        Log.Exception(e, "Resync " + rs.ResyncKey);
                    }
                }
            }
        }
    }

    /// <summary>Sync modules that can send their whole state to a peer on request.</summary>
    public interface IResyncable
    {
        string ResyncKey { get; }
        IEnumerable<byte[]> BuildFullState(CollabSession s);
    }
}
