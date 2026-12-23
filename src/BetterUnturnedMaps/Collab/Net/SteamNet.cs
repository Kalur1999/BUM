using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Runtime.InteropServices;
using BetterUnturnedMaps.Core;
using Steamworks;

namespace BetterUnturnedMaps.Collab.Net
{
    /// <summary>
    /// Steam P2P transport (ISteamNetworkingSockets). Peers are addressed by SteamID and traffic goes through
    /// Valve's relay network when a direct route isn't possible, so nobody needs to forward ports. Unturned
    /// already runs SteamAPI and pumps callbacks every frame; everything here runs on the main thread.
    /// </summary>
    public static class SteamNet
    {
        /// <summary>Virtual port of our listen socket (Unturned's own P2P traffic uses 0).</summary>
        public const int VirtualPort = 27600;

        /// <summary>Prefix of our Steam connect string ("+bum_join &lt;steamid64&gt; [password]").</summary>
        public const string ConnectPrefix = "+bum_join";

        private static Callback<SteamNetConnectionStatusChangedCallback_t> statusCallback;
        private static Callback<GameRichPresenceJoinRequested_t> joinCallback;
        private static readonly Dictionary<uint, SteamConnection> connections = new Dictionary<uint, SteamConnection>();
        private static SteamListener listener;
        private static bool relayRequested;

        /// <summary>Raised when the user accepts a Steam invite / clicks "Join game" on a friend hosting a session.</summary>
        public static event Action<ulong, string> JoinRequested;

        public static bool Available
        {
            get
            {
                try { return SteamAPI.IsSteamRunning() && SteamUser.GetSteamID().IsValid(); }
                catch { return false; }
            }
        }

        public static ulong MySteamId
        {
            get
            {
                try { return SteamUser.GetSteamID().m_SteamID; }
                catch { return 0; }
            }
        }

        public static void Init()
        {
            if (statusCallback != null) return;
            try
            {
                statusCallback = Callback<SteamNetConnectionStatusChangedCallback_t>.Create(OnStatusChanged);
                joinCallback = Callback<GameRichPresenceJoinRequested_t>.Create(OnJoinRequested);
            }
            catch (Exception e)
            {
                Log.Exception(e, "Steam callbacks");
            }
        }

        /// <summary>Start talking to the relay network early so the first connection is fast.</summary>
        public static void WarmUp()
        {
            if (relayRequested || !Available) return;
            relayRequested = true;
            try { SteamNetworkingUtils.InitRelayNetworkAccess(); }
            catch (Exception e) { Log.Exception(e, "InitRelayNetworkAccess"); }
        }

        public static string RelayStatus()
        {
            try
            {
                var a = SteamNetworkingUtils.GetRelayNetworkStatus(out var details);
                return a.ToString().Replace("k_ESteamNetworkingAvailability_", "");
            }
            catch
            {
                return "unavailable";
            }
        }

        /// <summary>Send rate a new connection starts at; SteamConnection.Tune raises it while a transfer runs.</summary>
        public const int StartRate = 1024 * 1024;
        public const int MinRate = 256 * 1024;
        public const int MaxRate = 64 * 1024 * 1024;

        /// <summary>Dev/testing: leave the speed to Steam (its own rate between 256 KB/s and 32 MB/s, no tuning).</summary>
        internal static bool NoRateTune = Environment.GetCommandLineArgs().Any(a => a.Equals("-BumNoRateTune", StringComparison.OrdinalIgnoreCase));

        /// <summary>Dev/testing: switch our rate control on/off for every open connection.</summary>
        public static string SetRateTuning(bool on)
        {
            NoRateTune = !on;
            foreach (var c in connections.Values) c.ResetRate();
            return "rate tuning " + (on ? "on" : "off (Steam default 256 KB/s .. 32 MB/s)") + " for " + connections.Count + " connection(s)";
        }

        internal static SteamNetworkingConfigValue_t[] Options()
        {
            var list = new List<SteamNetworkingConfigValue_t>
            {
                Int(ESteamNetworkingConfigValue.k_ESteamNetworkingConfig_TimeoutInitial, 30000),
                Int(ESteamNetworkingConfigValue.k_ESteamNetworkingConfig_TimeoutConnected, 45000),
                Int(ESteamNetworkingConfigValue.k_ESteamNetworkingConfig_SendBufferSize, 16 * 1024 * 1024),
                // Steam doesn't estimate bandwidth itself (it stays near the minimum), so we set a fixed rate and
                // move it ourselves.
                Int(ESteamNetworkingConfigValue.k_ESteamNetworkingConfig_SendRateMin, NoRateTune ? 256 * 1024 : StartRate),
                Int(ESteamNetworkingConfigValue.k_ESteamNetworkingConfig_SendRateMax, NoRateTune ? 32 * 1024 * 1024 : StartRate),
            };
            return list.ToArray();
        }

        internal static unsafe bool SetConnectionInt(HSteamNetConnection h, ESteamNetworkingConfigValue key, int value)
        {
            try
            {
                return SteamNetworkingUtils.SetConfigValue(key, ESteamNetworkingConfigScope.k_ESteamNetworkingConfig_Connection,
                    new IntPtr(h.m_HSteamNetConnection), ESteamNetworkingConfigDataType.k_ESteamNetworkingConfig_Int32, new IntPtr(&value));
            }
            catch
            {
                return false;
            }
        }

        /// <summary>Dev/testing: make every Steam connection in this game behave like a bad internet link.</summary>
        public static unsafe string Simulate(int lagMs, float lossPercent, int rateBytes)
        {
            bool a, b, c, d;
            int lag = lagMs, rate = rateBytes, burst = Math.Max(16 * 1024, rateBytes / 20);
            float loss = lossPercent;
            a = SteamNetworkingUtils.SetConfigValue(ESteamNetworkingConfigValue.k_ESteamNetworkingConfig_FakePacketLag_Send, ESteamNetworkingConfigScope.k_ESteamNetworkingConfig_Global,
                IntPtr.Zero, ESteamNetworkingConfigDataType.k_ESteamNetworkingConfig_Int32, new IntPtr(&lag));
            b = SteamNetworkingUtils.SetConfigValue(ESteamNetworkingConfigValue.k_ESteamNetworkingConfig_FakePacketLoss_Send, ESteamNetworkingConfigScope.k_ESteamNetworkingConfig_Global,
                IntPtr.Zero, ESteamNetworkingConfigDataType.k_ESteamNetworkingConfig_Float, new IntPtr(&loss));
            c = SteamNetworkingUtils.SetConfigValue(ESteamNetworkingConfigValue.k_ESteamNetworkingConfig_FakeRateLimit_Send_Rate, ESteamNetworkingConfigScope.k_ESteamNetworkingConfig_Global,
                IntPtr.Zero, ESteamNetworkingConfigDataType.k_ESteamNetworkingConfig_Int32, new IntPtr(&rate));
            d = SteamNetworkingUtils.SetConfigValue(ESteamNetworkingConfigValue.k_ESteamNetworkingConfig_FakeRateLimit_Send_Burst, ESteamNetworkingConfigScope.k_ESteamNetworkingConfig_Global,
                IntPtr.Zero, ESteamNetworkingConfigDataType.k_ESteamNetworkingConfig_Int32, new IntPtr(&burst));
            return $"netsim lag={lagMs}ms loss={lossPercent}% rate={rateBytes / 1024}KB/s burst={burst / 1024}KB ok={a}/{b}/{c}/{d}";
        }

        /// <summary>Apply our timeouts/buffer/rates to one connection (connection scope, never global).</summary>
        internal static unsafe void ApplyConfig(HSteamNetConnection h)
        {
            foreach (var o in Options())
            {
                int v = o.m_val.m_int32;
                try
                {
                    bool ok = SteamNetworkingUtils.SetConfigValue(o.m_eValue, ESteamNetworkingConfigScope.k_ESteamNetworkingConfig_Connection,
                        new IntPtr(h.m_HSteamNetConnection), ESteamNetworkingConfigDataType.k_ESteamNetworkingConfig_Int32, new IntPtr(&v));
                    if (!ok) Log.Warn("Steam SetConfigValue failed: " + o.m_eValue + " on connection " + h.m_HSteamNetConnection);
                }
                catch (Exception e)
                {
                    Log.Warn("SetConfigValue " + o.m_eValue + ": " + e.Message);
                }
            }
        }

        private static SteamNetworkingConfigValue_t Int(ESteamNetworkingConfigValue key, int value)
        {
            var v = new SteamNetworkingConfigValue_t
            {
                m_eDataType = ESteamNetworkingConfigDataType.k_ESteamNetworkingConfig_Int32,
                m_eValue = key,
            };
            v.m_val.m_int32 = value;
            return v;
        }

        public static SteamListener Listen()
        {
            Init();
            WarmUp();
            if (listener != null) return listener;
            var opts = Options();
            var h = SteamNetworkingSockets.CreateListenSocketP2P(VirtualPort, opts.Length, opts);
            if (h == HSteamListenSocket.Invalid) throw new InvalidOperationException("Steam refused to create a P2P listen socket");
            listener = new SteamListener(h);
            Log.Info("Steam P2P listening as " + MySteamId + " (virtual port " + VirtualPort + ")");
            return listener;
        }

        internal static void StopListening(SteamListener l)
        {
            if (l == null || listener != l) return;
            foreach (var h in l.Handles)
            {
                try { SteamNetworkingSockets.CloseListenSocket(h); } catch { }
            }
            listener = null;
        }

        private static SteamNetworkingConfigValue_t[] IpOptions()
        {
            var o = new List<SteamNetworkingConfigValue_t>(Options()) { Int(ESteamNetworkingConfigValue.k_ESteamNetworkingConfig_IP_AllowWithoutAuth, 1) };
            return o.ToArray();
        }

        /// <summary>Dev/test: also accept Steam-sockets connections over plain IP (same code path as P2P minus relays).</summary>
        public static void ListenIP(ushort port)
        {
            if (listener == null) throw new InvalidOperationException("Listen() first");
            var addr = new SteamNetworkingIPAddr();
            addr.Clear();
            addr.m_port = port;
            var opts = IpOptions();
            var h = SteamNetworkingSockets.CreateListenSocketIP(ref addr, opts.Length, opts);
            if (h == HSteamListenSocket.Invalid) throw new InvalidOperationException("CreateListenSocketIP failed");
            listener.Handles.Add(h);
            Log.Info("Steam sockets also listening on IP port " + port + " (dev)");
        }

        /// <summary>Dev/test: connect with Steam sockets over plain IP.</summary>
        public static SteamConnection ConnectIP(uint ipv4, ushort port)
        {
            Init();
            var addr = new SteamNetworkingIPAddr();
            addr.SetIPv4(ipv4, port);
            var opts = IpOptions();
            var h = SteamNetworkingSockets.ConnectByIPAddress(ref addr, opts.Length, opts);
            if (h == HSteamNetConnection.Invalid) throw new InvalidOperationException("ConnectByIPAddress failed");
            var c = new SteamConnection(h, 0, incoming: false);
            connections[h.m_HSteamNetConnection] = c;
            return c;
        }

        public static SteamConnection Connect(ulong steamId)
        {
            Init();
            WarmUp();
            var identity = new SteamNetworkingIdentity();
            identity.SetSteamID(new CSteamID(steamId));
            var opts = Options();
            var h = SteamNetworkingSockets.ConnectP2P(ref identity, VirtualPort, opts.Length, opts);
            if (h == HSteamNetConnection.Invalid) throw new InvalidOperationException("Steam could not start a connection to " + steamId);
            var c = new SteamConnection(h, steamId, incoming: false);
            connections[h.m_HSteamNetConnection] = c;
            return c;
        }

        /// <summary>Dev/test: two connected endpoints inside this process, through Steam's real loopback stack.</summary>
        public static bool CreateLoopbackPair(out SteamConnection a, out SteamConnection b)
        {
            Init();
            a = b = null;
            var ia = new SteamNetworkingIdentity();
            var ib = new SteamNetworkingIdentity();
            ia.SetLocalHost();
            ib.SetLocalHost();
            if (!SteamNetworkingSockets.CreateSocketPair(out var ha, out var hb, true, ref ia, ref ib)) return false;
            ApplyConfig(ha);
            ApplyConfig(hb);
            a = new SteamConnection(ha, 0, incoming: false);
            b = new SteamConnection(hb, 0, incoming: true);
            a.OnConnected();
            b.OnConnected();
            connections[ha.m_HSteamNetConnection] = a;
            connections[hb.m_HSteamNetConnection] = b;
            return true;
        }

        /// <summary>Dev/test only: allow connecting to our own Steam ID (second game instance, same account).</summary>
        public static bool AllowSelfConnect;

        private static void OnStatusChanged(SteamNetConnectionStatusChangedCallback_t cb)
        {
            uint key = cb.m_hConn.m_HSteamNetConnection;
            var state = cb.m_info.m_eState;
            if (connections.TryGetValue(key, out var conn))
            {
                switch (state)
                {
                    case ESteamNetworkingConnectionState.k_ESteamNetworkingConnectionState_Connected:
                        conn.OnConnected();
                        break;
                    case ESteamNetworkingConnectionState.k_ESteamNetworkingConnectionState_ClosedByPeer:
                    case ESteamNetworkingConnectionState.k_ESteamNetworkingConnectionState_ProblemDetectedLocally:
                        string why = string.IsNullOrEmpty(cb.m_info.m_szEndDebug) ? state.ToString() : cb.m_info.m_szEndDebug;
                        conn.Close((state == ESteamNetworkingConnectionState.k_ESteamNetworkingConnectionState_ClosedByPeer ? "Closed by peer: " : "Connection problem: ") + why);
                        break;
                }
                return;
            }
            // New incoming connection on our listen socket.
            if (listener != null && listener.Owns(cb.m_info.m_hListenSocket) &&
                state == ESteamNetworkingConnectionState.k_ESteamNetworkingConnectionState_Connecting)
            {
                var r = SteamNetworkingSockets.AcceptConnection(cb.m_hConn);
                if (r != EResult.k_EResultOK)
                {
                    Log.Warn("Steam AcceptConnection failed: " + r);
                    return;
                }
                ApplyConfig(cb.m_hConn);
                ulong remote = cb.m_info.m_identityRemote.GetSteamID().m_SteamID;
                var c = new SteamConnection(cb.m_hConn, remote, incoming: true);
                connections[key] = c;
                listener.Accepted.Enqueue(c);
                Log.Info("Steam P2P connection from " + c.RemoteAddress);
            }
        }

        private static void OnJoinRequested(GameRichPresenceJoinRequested_t cb)
        {
            if (TryParseConnect(cb.m_rgchConnect, out var id, out var pass))
            {
                Log.Info("Steam join request for BUM session of " + id);
                JoinRequested?.Invoke(id, pass);
            }
        }

        /// <summary>Parses "+bum_join &lt;steamid64&gt; [password]".</summary>
        public static bool TryParseConnect(string s, out ulong id, out string pass)
        {
            id = 0;
            pass = "";
            if (string.IsNullOrEmpty(s)) return false;
            var parts = s.Trim().Split(new[] { ' ' }, 3, StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length < 2 || !string.Equals(parts[0], ConnectPrefix, StringComparison.OrdinalIgnoreCase)) return false;
            if (!ulong.TryParse(parts[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out id)) return false;
            if (parts.Length > 2) pass = parts[2];
            return true;
        }

        public static string BuildConnect(ulong id, string pass)
        {
            return ConnectPrefix + " " + id.ToString(CultureInfo.InvariantCulture) + (string.IsNullOrEmpty(pass) ? "" : " " + pass);
        }

        /// <summary>A "+bum_join id [pass]" pair on the command line (game launched from a Steam invite).</summary>
        public static bool TryGetCommandLineJoin(out ulong id, out string pass)
        {
            var args = Environment.GetCommandLineArgs();
            for (int i = 0; i < args.Length; i++)
            {
                if (!string.Equals(args[i], ConnectPrefix, StringComparison.OrdinalIgnoreCase)) continue;
                string s = string.Join(" ", args.Skip(i).Take(3));
                return TryParseConnect(s, out id, out pass);
            }
            id = 0;
            pass = "";
            return false;
        }

        /// <summary>Receive and flush every Steam connection. Called every frame while a session is active.</summary>
        public static void Pump()
        {
            if (connections.Count == 0) return;
            List<uint> dead = null;
            foreach (var kv in connections)
            {
                var c = kv.Value;
                c.Pump();
                if (c.ReleasedHandle) (dead ?? (dead = new List<uint>())).Add(kv.Key);
            }
            if (dead != null) foreach (var k in dead) connections.Remove(k);
        }

        internal static void Forget(SteamConnection c) => c.ReleaseHandle();

        // ---- Rich presence / friends ------------------------------------------------------------------

        public static void Advertise(string mapName, int people, string pass)
        {
            if (!Available) return;
            try
            {
                SteamFriends.SetRichPresence("bum_host", "1");
                SteamFriends.SetRichPresence("bum_map", mapName ?? "");
                SteamFriends.SetRichPresence("bum_people", people.ToString(CultureInfo.InvariantCulture));
                SteamFriends.SetRichPresence("bum_locked", string.IsNullOrEmpty(pass) ? "0" : "1");
                // Enables "Join Game" in the Steam friends list. Unturned ignores connect strings it doesn't know.
                SteamFriends.SetRichPresence("connect", BuildConnect(MySteamId, ""));
            }
            catch (Exception e)
            {
                Log.Exception(e, "SetRichPresence");
            }
        }

        public static void StopAdvertising()
        {
            if (!Available) return;
            try
            {
                SteamFriends.SetRichPresence("bum_host", "");
                SteamFriends.SetRichPresence("bum_map", "");
                SteamFriends.SetRichPresence("bum_people", "");
                SteamFriends.SetRichPresence("bum_locked", "");
                SteamFriends.SetRichPresence("connect", "");
            }
            catch { }
        }

        public static bool OpenInviteOverlay(string pass)
        {
            if (!Available) return false;
            try
            {
                SteamFriends.ActivateGameOverlayInviteDialogConnectString(BuildConnect(MySteamId, pass));
                return true;
            }
            catch (Exception e)
            {
                Log.Exception(e, "Invite overlay");
                return false;
            }
        }

        public sealed class FriendSession
        {
            public ulong Id;
            public string Name;
            public string Map;
            public int People;
            public bool Locked;
        }

        private static readonly Dictionary<ulong, float> lastPresenceRequest = new Dictionary<ulong, float>();

        /// <summary>Friends currently in Unturned who advertise a BUM session. Kept fresh by PumpFriends.</summary>
        public static List<FriendSession> Friends = new List<FriendSession>();
        private static List<FriendSession> friendsFound = new List<FriendSession>();
        private static int friendIndex;
        private static float nextFriendPass;

        /// <summary>Every frame while the list is on screen. Looks at a few friends at a time: a long friend list takes Steam a while.</summary>
        public static void PumpFriends()
        {
            if (UnityEngine.Time.realtimeSinceStartup < nextFriendPass || !Available) return;
            try
            {
                var appId = SteamUtils.GetAppID();
                int n = SteamFriends.GetFriendCount(EFriendFlags.k_EFriendFlagImmediate);
                float now = UnityEngine.Time.realtimeSinceStartup;
                int end = Math.Min(n, friendIndex + 4);
                for (; friendIndex < end; friendIndex++)
                {
                    var f = SteamFriends.GetFriendByIndex(friendIndex, EFriendFlags.k_EFriendFlagImmediate);
                    if (!SteamFriends.GetFriendGamePlayed(f, out var game) || game.m_gameID.AppID() != appId) continue;
                    if (!lastPresenceRequest.TryGetValue(f.m_SteamID, out var t) || now - t > 10f)
                    {
                        lastPresenceRequest[f.m_SteamID] = now;
                        SteamFriends.RequestFriendRichPresence(f);
                    }
                    if (SteamFriends.GetFriendRichPresence(f, "bum_host") != "1") continue;
                    int.TryParse(SteamFriends.GetFriendRichPresence(f, "bum_people"), out var people);
                    friendsFound.Add(new FriendSession
                    {
                        Id = f.m_SteamID,
                        Name = SteamFriends.GetFriendPersonaName(f),
                        Map = SteamFriends.GetFriendRichPresence(f, "bum_map"),
                        People = people,
                        Locked = SteamFriends.GetFriendRichPresence(f, "bum_locked") == "1",
                    });
                }
                if (friendIndex < n) return;
                Friends = friendsFound;
            }
            catch (Exception e)
            {
                Log.Exception(e, "Friend sessions");
            }
            friendsFound = new List<FriendSession>();
            friendIndex = 0;
            nextFriendPass = UnityEngine.Time.realtimeSinceStartup + 2f;
        }

        public static string NameOf(ulong id)
        {
            try { return SteamFriends.GetFriendPersonaName(new CSteamID(id)); }
            catch { return id.ToString(CultureInfo.InvariantCulture); }
        }
    }

    public sealed class SteamListener : IConnectionListener
    {
        internal readonly List<HSteamListenSocket> Handles = new List<HSteamListenSocket>();
        public ConcurrentQueue<Connection> Accepted { get; } = new ConcurrentQueue<Connection>();
        public string Describe => "Steam";

        internal SteamListener(HSteamListenSocket h) => Handles.Add(h);

        internal bool Owns(HSteamListenSocket h)
        {
            foreach (var x in Handles)
                if (x == h) return true;
            return false;
        }

        public void Dispose() => SteamNet.StopListening(this);
    }

    /// <summary>
    /// Steam messages are limited in size, so frames are written as a byte stream cut into reliable messages and
    /// reassembled by <see cref="FrameParser"/> on the other side. Reliable messages arrive in order.
    /// </summary>
    public sealed class SteamConnection : Connection
    {
        private const int ChunkSize = 256 * 1024;

        private HSteamNetConnection handle;
        private readonly ulong remoteId;
        private readonly FrameParser parser = new FrameParser();
        private readonly Queue<byte[]> pending = new Queue<byte[]>();
        private readonly IntPtr[] messagePtrs = new IntPtr[64];
        private readonly object sendLock = new object();
        private bool connected;
        private bool closing;
        private float rate = SteamNet.StartRate;
        private float nextTune, holdUntil, nextLog, pingWindowStart, lastTuneAt = -1;
        private int minPing = -1, windowMinPing = -1;
        private long lastDelivered, inflight;
        private readonly float[] deliveredRates = new float[10]; // last 5 s
        private int deliveredCount;

        /// <summary>Bytes handed to Steam that the other side hasn't confirmed yet, plus our own queue.</summary>
        public override long UnconfirmedBytes => QueuedBytes + inflight;

        internal void ResetRate()
        {
            rate = SteamNet.StartRate;
            deliveredCount = 0;
            if (ReleasedHandle) return;
            SteamNet.SetConnectionInt(handle, ESteamNetworkingConfigValue.k_ESteamNetworkingConfig_SendRateMin, SteamNet.NoRateTune ? 256 * 1024 : (int)rate);
            SteamNet.SetConnectionInt(handle, ESteamNetworkingConfigValue.k_ESteamNetworkingConfig_SendRateMax, SteamNet.NoRateTune ? 32 * 1024 * 1024 : (int)rate);
        }
        private float closingSince;
        internal bool ReleasedHandle;

        public override string Transport => "Steam P2P";

        internal SteamConnection(HSteamNetConnection h, ulong remote, bool incoming)
        {
            handle = h;
            remoteId = remote;
            RemoteAddress = "steam:" + remote;
        }

        internal void OnConnected()
        {
            connected = true;
            LastReceiveUtc = DateTime.UtcNow;
            try { RemoteAddress = SteamNet.NameOf(remoteId) + " (steam:" + remoteId + ")"; } catch { }
        }

        public override void SendFrame(byte[] frame)
        {
            if (closed || closing) return;
            lock (sendLock)
            {
                for (int off = 0; off < frame.Length; off += ChunkSize)
                {
                    int n = Math.Min(ChunkSize, frame.Length - off);
                    byte[] chunk;
                    if (off == 0 && n == frame.Length) chunk = frame;
                    else
                    {
                        chunk = new byte[n];
                        Buffer.BlockCopy(frame, off, chunk, 0, n);
                    }
                    pending.Enqueue(chunk);
                    QueuedBytes += n;
                }
            }
        }

        internal unsafe void Pump()
        {
            if (ReleasedHandle) return;
            if (!closed)
            {
                // Receive
                while (true)
                {
                    int got = SteamNetworkingSockets.ReceiveMessagesOnConnection(handle, messagePtrs, messagePtrs.Length);
                    if (got <= 0) break;
                    for (int i = 0; i < got; i++)
                    {
                        var ptr = messagePtrs[i];
                        try
                        {
                            var msg = Marshal.PtrToStructure<SteamNetworkingMessage_t>(ptr);
                            int size = msg.m_cbSize;
                            if (msg.m_pData != IntPtr.Zero && size > 0)
                            {
                                var buf = new byte[size];
                                Marshal.Copy(msg.m_pData, buf, 0, size);
                                BytesReceived += size;
                                parser.Append(buf, size, EnqueueFrame);
                            }
                        }
                        catch (Exception e)
                        {
                            Close("Bad data: " + e.Message);
                        }
                        finally
                        {
                            SteamNetworkingMessage_t.Release(ptr);
                        }
                    }
                    if (got < messagePtrs.Length || closed) break;
                }

                // Send (Steam accepts messages while still connecting, but keep them until the route is up)
                if (connected)
                {
                    lock (sendLock)
                    {
                        while (pending.Count > 0)
                        {
                            var chunk = pending.Peek();
                            EResult r;
                            fixed (byte* p = chunk)
                                r = SteamNetworkingSockets.SendMessageToConnection(handle, new IntPtr(p), (uint)chunk.Length, Constants.k_nSteamNetworkingSend_Reliable, out _);
                            if (r == EResult.k_EResultOK)
                            {
                                pending.Dequeue();
                                BytesSent += chunk.Length;
                                QueuedBytes -= chunk.Length;
                                continue;
                            }
                            if (r == EResult.k_EResultLimitExceeded) break; // send buffer full; retry next frame
                            Close(r == EResult.k_EResultNoConnection || r == EResult.k_EResultInvalidParam ? "Disconnected" : "Steam send failed: " + r);
                            break;
                        }
                    }
                }
            }

            if (connected && !closed && !SteamNet.NoRateTune && UnityEngine.Time.realtimeSinceStartup >= nextTune) Tune();

            if (closing && !closed && (pending.Count == 0 || UnityEngine.Time.realtimeSinceStartup - closingSince > 3f))
            {
                closed = true;
                try { SteamNetworkingSockets.CloseConnection(handle, 0, CloseReason ?? "closed", true); } catch { }
                ReleaseHandle();
            }
            if (closed && !ReleasedHandle)
            {
                try { SteamNetworkingSockets.CloseConnection(handle, 0, CloseReason ?? "closed", false); } catch { }
                ReleaseHandle();
            }
        }

        /// <summary>
        /// Our own congestion control, twice a second, while there is a backlog: raise the rate 25% as long as most of
        /// it actually arrives; clamp it to 1.25x the delivered rate when far above it; cut 30% on packet loss or a
        /// ping well above the lowest seen (a queue building up somewhere).
        /// </summary>
        private void Tune()
        {
            float now = UnityEngine.Time.realtimeSinceStartup;
            nextTune = now + 0.5f;
            var st = new SteamNetConnectionRealTimeStatus_t();
            var lanes = new SteamNetConnectionRealTimeLaneStatus_t();
            try
            {
                if (SteamNetworkingSockets.GetConnectionRealTimeStatus(handle, ref st, 0, ref lanes) != EResult.k_EResultOK) return;
            }
            catch
            {
                return;
            }
            int ping = st.m_nPing;
            if (ping > 0)
            {
                // Lowest ping over the last ~20 s is the "empty pipe" ping.
                if (windowMinPing < 0 || ping < windowMinPing) windowMinPing = ping;
                if (minPing < 0 || ping < minPing) minPing = ping;
                if (now - pingWindowStart > 20f)
                {
                    minPing = windowMinPing;
                    windowMinPing = ping;
                    pingWindowStart = now;
                }
            }
            float quality = st.m_flConnectionQualityRemote >= 0 ? st.m_flConnectionQualityRemote : st.m_flConnectionQualityLocal;
            inflight = (long)st.m_cbPendingReliable + st.m_cbSentUnackedReliable;
            long delivered = BytesSent - inflight;
            if (lastTuneAt > 0 && now > lastTuneAt)
            {
                deliveredRates[deliveredCount % deliveredRates.Length] = Math.Max(0, delivered - lastDelivered) / (now - lastTuneAt);
                deliveredCount++;
            }
            lastDelivered = delivered;
            lastTuneAt = now;
            float maxDelivered = 0, sumDelivered = 0;
            int samples = Math.Min(deliveredCount, deliveredRates.Length);
            for (int i = 0; i < samples; i++)
            {
                maxDelivered = Math.Max(maxDelivered, deliveredRates[i]);
                sumDelivered += deliveredRates[i];
            }
            float meanDelivered = samples > 0 ? sumDelivered / samples : 0;

            long backlog = inflight + QueuedBytes;
            bool busy = backlog > rate * 0.25f;
            bool lossy = quality >= 0 && quality < 0.97f;
            bool queueing = minPing > 0 && ping > minPing * 1.5f + 40;
            float before = rate;
            if (!busy)
            {
                // Idle or app-limited: delivered rate says nothing about the link.
                deliveredCount = 0;
            }
            else if ((lossy || queueing) && now >= holdUntil)
            {
                rate = Math.Max(SteamNet.MinRate, rate * 0.7f);
                holdUntil = now + 1.5f; // give the cut time to show before judging again
            }
            else if (deliveredCount >= 4 && rate > meanDelivered * 1.4f && now >= holdUntil)
            {
                // Sending far more than arrives: the link is full.
                rate = Math.Max(SteamNet.MinRate, meanDelivered * 1.15f);
                holdUntil = now + 1.5f;
            }
            else if (!lossy && !queueing && (deliveredCount < 2 || maxDelivered >= rate * 0.9f))
            {
                rate = Math.Min(SteamNet.MaxRate, rate * 1.25f);
            }
            if (Math.Abs(rate - before) > 1f)
            {
                SteamNet.SetConnectionInt(handle, ESteamNetworkingConfigValue.k_ESteamNetworkingConfig_SendRateMin, (int)rate);
                SteamNet.SetConnectionInt(handle, ESteamNetworkingConfigValue.k_ESteamNetworkingConfig_SendRateMax, (int)rate);
            }
            if (busy && now >= nextLog)
            {
                nextLog = now + 10f;
                Log.Info($"Steam send to {RemoteAddress}: delivered {meanDelivered / 1048576f:0.00} MB/s (peak {maxDelivered / 1048576f:0.00}), sending {st.m_flOutBytesPerSec / 1048576f:0.00} MB/s, target {rate / 1048576f:0.00} MB/s, ping {ping} ms (min {minPing}), quality {quality:0.000}, backlog {backlog / 1024} KB");
            }
        }

        /// <summary>Steam's current estimate of our send rate and queued bytes (for the UI / diagnostics).</summary>
        public string RateInfo()
        {
            try
            {
                var st = new SteamNetConnectionRealTimeStatus_t();
                var lanes = new SteamNetConnectionRealTimeLaneStatus_t();
                var r = SteamNetworkingSockets.GetConnectionRealTimeStatus(handle, ref st, 0, ref lanes);
                if (r != EResult.k_EResultOK) return r.ToString();
                return $"ping {st.m_nPing} ms · target {rate / 1024:0} KB/s · rate {st.m_nSendRateBytesPerSecond / 1024} KB/s · out {st.m_flOutBytesPerSec / 1024:0} KB/s · in {st.m_flInBytesPerSec / 1024:0} KB/s · pending {st.m_cbPendingReliable / 1024} KB";
            }
            catch (Exception e)
            {
                return e.Message;
            }
        }

        internal void ReleaseHandle()
        {
            ReleasedHandle = true;
            handle = HSteamNetConnection.Invalid;
        }

        public override void CloseGracefully(string reason, int timeoutMs = 1500)
        {
            if (closed || closing) return;
            CloseReason = reason;
            closing = true;
            closingSince = UnityEngine.Time.realtimeSinceStartup;
        }

        public override void Close(string reason)
        {
            if (closed) return;
            CloseReason = reason;
            closed = true;
        }
    }
}
