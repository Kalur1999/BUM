using System;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using BetterUnturnedMaps.Collab;
using BetterUnturnedMaps.Collab.Net;
using BetterUnturnedMaps.Core;
using BetterUnturnedMaps.UI;
using SDG.Unturned;
using UnityEngine;

namespace BetterUnturnedMaps.Features
{
    /// <summary>UI for hosting/joining collaborative sessions, the user list and in-world presence (chat: ChatFeature).</summary>
    public sealed class CollabFeature : Feature
    {
        public override string Id => "collab";
        public override string Title => "Co-op";
        public override string Icon => "coop";
        public override int Group => 0;
        public override string ToolbarLabel => "Co-op";
        public override bool AvailableInMenu => true;
        public override Vector2 DefaultWindowSize => new Vector2(450, 560);

        private string joinAddress;
        private string portText;
        private string localIps;
        private string joinCode = "";
        private bool steamInitDone;
        private bool commandLineJoinChecked;

        // Steam invite received while editing: ask instead of throwing away unsaved work.
        private ulong inviteFrom;
        private string invitePass;

        private CollabSession S => CollabSession.GetOrCreate();

        public override void OnInit()
        {
            joinAddress = Settings.Current.LastJoinAddress;
            portText = Settings.Current.Port.ToString();
            joinCode = Settings.Current.LastJoinCode ?? "";
            SteamNet.JoinRequested += OnSteamJoinRequested;
        }

        private void OnSteamJoinRequested(ulong hostId, string pass)
        {
            if (S.IsActive)
            {
                Gui.Toast(L.F("Steam invite from {0} ignored: leave your current session first", SteamNet.NameOf(hostId)), 6f);
                return;
            }
            if (Level.isEditor)
            {
                inviteFrom = hostId;
                invitePass = pass;
                WindowOpen = true;
                Gui.Toast(L.F("{0} invited you to co-op. Accept in the Co-op window", SteamNet.NameOf(hostId)), 8f);
                return;
            }
            S.JoinSteam(hostId, pass);
            WindowOpen = true;
        }

        public override void OnAlwaysUpdate()
        {
            if (WindowOpen && !S.IsActive) SteamNet.PumpFriends();
            // Steam is initialized by the game after modules load; hook our callbacks once it is up.
            if (!steamInitDone && SteamNet.Available)
            {
                steamInitDone = true;
                SteamNet.Init();
            }
            // Game started from a Steam invite while not running: "+bum_join <id> [pass]" on the command line.
            if (!commandLineJoinChecked && steamInitDone && !Assets.isLoading && !Level.isLoaded && !Level.isEditor &&
                UnityEngine.SceneManagement.SceneManager.GetActiveScene().name == "Menu")
            {
                commandLineJoinChecked = true;
                if (SteamNet.TryGetCommandLineJoin(out var id, out var pass) && !S.IsActive)
                {
                    Log.Info("Joining BUM session from command line: " + id);
                    S.JoinSteam(id, pass);
                    WindowOpen = true;
                }
            }
            S.Update();
        }

        public override void OnEditorUnloaded()
        {
            // Hosts lose the session when leaving the editor; clients joining keep it (map reload).
            if (S.IsHost) S.Stop("Host left the editor");
            else if (S.Mode == SessionMode.Client && S.LocalState == PeerState.Ready) S.Stop("Left the editor");
        }

        /// <summary>Looked up in the background: asking Windows can take a while.</summary>
        private string LocalIps()
        {
            if (localIps != null) return localIps;
            localIps = "...";
            System.Threading.Tasks.Task.Run(() =>
            {
                try
                {
                    localIps = string.Join(", ", Dns.GetHostAddresses(Dns.GetHostName())
                        .Where(a => a.AddressFamily == AddressFamily.InterNetwork && !IPAddress.IsLoopback(a))
                        .Select(a => a.ToString()));
                }
                catch
                {
                    localIps = "?";
                }
            });
            return localIps;
        }

        public override void DrawWindow()
        {
            var s = S;
            GUILayout.Label(L.T(s.Status), Gui.Wrap);
            if (s.Mode == SessionMode.Client && (s.Transfer.ClientState == MapTransfer.ClientPhase.Receiving || s.Transfer.ClientState == MapTransfer.ClientPhase.Installing))
            {
                var r = GUILayoutUtility.GetRect(100, 14, GUILayout.ExpandWidth(true));
                GUI.Box(r, "");
                GUI.Box(new Rect(r.x, r.y, r.width * s.Transfer.Progress, r.height), "", Gui.Pill);
            }

            Gui.Section("You");
            Settings.Current.PlayerName = Gui.LabeledText("Name", "collab_name", Settings.Current.PlayerName, 80);

            if (!s.IsActive)
            {
                Gui.Section("Host this map");
                if (Bum.IsEditorReady)
                {
                    bool steamOk = SteamNet.Available;
                    Settings.Current.HostOverSteam = GUILayout.Toggle(Settings.Current.HostOverSteam && steamOk,
                        L.T(steamOk ? "Steam friends can join (internet, no port forwarding)" : "Steam friends can join (Steam not available)"));
                    Settings.Current.HostOverTcp = GUILayout.Toggle(Settings.Current.HostOverTcp, L.T("LAN / direct IP (TCP)"));
                    if (Settings.Current.HostOverTcp)
                    {
                        GUILayout.BeginHorizontal();
                        GUILayout.Label(L.T("TCP port"), GUILayout.Width(80));
                        portText = Gui.TextField("collab_port", portText, GUILayout.Width(70));
                        GUILayout.EndHorizontal();
                    }
                    Settings.Current.SessionPassword = Gui.LabeledText("Password", "collab_pass", Settings.Current.SessionPassword, 80);
                    GUILayout.BeginHorizontal();
                    GUILayout.Label(L.T("New guests can"));
                    GUILayout.FlexibleSpace();
                    Settings.Current.GuestsCanEdit = Gui.Segment(Settings.Current.GuestsCanEdit ? 1 : 0, Roles, 70) == 1;
                    GUILayout.EndHorizontal();
                    DrawLimit();
                    if (Gui.PrimaryButton(L.F("Start hosting \"{0}\"", EditorApi.MapName)))
                    {
                        if (int.TryParse(portText, out var port)) Settings.Current.Port = port;
                        Settings.Save();
                        s.StartHost(Settings.Current.Port, Settings.Current.SessionPassword, Settings.Current.HostOverTcp, Settings.Current.HostOverSteam && steamOk);
                    }
                    Gui.Hint(L.T("Friends see your session here and in the Steam friends list (Join Game), or you invite them. Nobody forwards ports. Your map is saved and sent to everyone who joins."));
                    if (Settings.Current.HostOverTcp) Gui.Hint(L.F("On your own network, others use your IP ({0}) and port {1}.", LocalIps(), Settings.Current.Port));
                }
                else
                {
                    Gui.Hint(L.T("Open a map in the editor to host it."));
                }

                if (inviteFrom != 0)
                {
                    GUILayout.BeginVertical(Gui.BoxStyle);
                    GUILayout.Label(L.F("<b>{0}</b> invited you to edit their map together.", SteamNet.NameOf(inviteFrom)), Gui.Wrap);
                    if (Level.isEditor) Gui.Hint(L.T("Joining closes the map you have open. Save first if you need to."));
                    GUILayout.BeginHorizontal();
                    if (Gui.PrimaryButton(L.T("Join")))
                    {
                        var id = inviteFrom;
                        inviteFrom = 0;
                        s.JoinSteam(id, invitePass);
                    }
                    if (GUILayout.Button(L.T("Dismiss"))) inviteFrom = 0;
                    GUILayout.EndHorizontal();
                    GUILayout.EndVertical();
                }

                Gui.Section("Join a friend (Steam)");
                if (!SteamNet.Available)
                {
                    Gui.Hint(L.T("Steam is not available."));
                }
                else
                {
                    var friendSessions = SteamNet.Friends;
                    if (friendSessions.Count == 0) Gui.Hint(L.T("No friends are hosting right now (friends must be in Unturned with BetterUnturnedMaps and hosting)."));
                    foreach (var f in friendSessions)
                    {
                        GUILayout.BeginHorizontal(Gui.BoxStyle);
                        GUILayout.Label("<b>" + Gui.Plain(f.Name) + "</b>  " + Theme.Tag(Theme.TextMuted) + Gui.Plain(f.Map) + ", " + L.F("{0} people", f.People) + (f.Locked ? L.T(", password") : "") + "</color>", Gui.RichLabel);
                        GUILayout.FlexibleSpace();
                        if (GUILayout.Button(L.T("Join"), GUILayout.Width(60))) s.JoinSteam(f.Id, Settings.Current.SessionPassword);
                        GUILayout.EndHorizontal();
                    }
                    GUILayout.BeginHorizontal();
                    GUILayout.Label(L.T("Join code"), GUILayout.Width(80));
                    joinCode = Gui.TextField("collab_code", joinCode);
                    if (GUILayout.Button(L.T("Join"), GUILayout.Width(60)))
                    {
                        string code = joinCode.Trim();
                        if (ulong.TryParse(code, out var hostId))
                        {
                            Settings.Current.LastJoinCode = code;
                            Settings.Save();
                            s.JoinSteam(hostId, Settings.Current.SessionPassword);
                        }
                        else Gui.Error(L.T("A join code is the host's 17-digit Steam ID (shown in their Co-op window)"));
                    }
                    GUILayout.EndHorizontal();
                }

                Gui.Section("Join by IP (LAN / VPN / forwarded port)");
                joinAddress = Gui.LabeledText("Host IP", "collab_addr", joinAddress, 80);
                GUILayout.BeginHorizontal();
                GUILayout.Label(L.T("Port"), GUILayout.Width(80));
                portText = Gui.TextField("collab_port2", portText, GUILayout.Width(70));
                GUILayout.EndHorizontal();
                Settings.Current.SessionPassword = Gui.LabeledText("Password", "collab_pass2", Settings.Current.SessionPassword, 80);
                if (GUILayout.Button(L.T("Join by IP")))
                {
                    if (int.TryParse(portText, out var port)) Settings.Current.Port = port;
                    Settings.Current.LastJoinAddress = joinAddress.Trim();
                    Settings.Save();
                    string addr = joinAddress.Trim();
                    int p = Settings.Current.Port;
                    int colon = addr.LastIndexOf(':');
                    if (colon > 0 && int.TryParse(addr.Substring(colon + 1), out var inlinePort))
                    {
                        p = inlinePort;
                        addr = addr.Substring(0, colon);
                    }
                    s.Join(addr, p, Settings.Current.SessionPassword);
                }
                Gui.Hint(L.T("The host's map is downloaded into Maps/ (your old copy is backed up) and opened in the editor automatically.") +
                         (Level.isEditor ? " " + L.T("Unsaved changes in your current map will be lost, so save first!") : ""));
            }
            else
            {
                DrawSession(s);
            }
        }

        private static readonly string[] Roles = { "View", "Edit" };
        private static readonly int[] Limits = { 4, 8, 16, 0 };
        private static readonly string[] LimitNames = { "4", "8", "16", "No limit" };
        private short menuFor;

        private void DrawSession(CollabSession s)
        {
            if (s.IsHost && s.SteamHosting)
            {
                GUILayout.BeginHorizontal();
                GUILayout.Label(L.T("Join code"), GUILayout.Width(80));
                GUILayout.Label("<b>" + SteamNet.MySteamId + "</b>", Gui.RichLabel);
                GUILayout.FlexibleSpace();
                if (GUILayout.Button(L.T("Copy"), GUILayout.Width(90)))
                {
                    GUIUtility.systemCopyBuffer = SteamNet.MySteamId.ToString();
                    Gui.Toast(L.T("Join code copied"));
                }
                GUILayout.EndHorizontal();
            }
            GUILayout.BeginHorizontal();
            if (s.IsHost && s.SteamHosting && Gui.PrimaryButton(L.T("Invite Steam friends")) && !SteamNet.OpenInviteOverlay(Settings.Current.SessionPassword))
                Gui.Error(L.T("Steam overlay unavailable. Send your join code instead."));
            if (s.IsLive && !CollabSession.ViewOnly && GUILayout.Button(L.T("Save for everyone"))) s.SaveAll();
            GUILayout.EndHorizontal();
            if (CollabSession.ViewOnly) GUILayout.Label(L.T("You can only look around in this session. Ask the host to let you edit."), Gui.BoxStyle);

            Gui.Section(L.F("People ({0})", s.Peers.Count));
            foreach (var p in s.Peers.Values.OrderBy(x => x.Id).ToList()) DrawPerson(s, p);

            if (s.IsHost)
            {
                Gui.Section("Rules");
                GUILayout.BeginHorizontal();
                GUILayout.Label(L.T("New guests can"));
                GUILayout.FlexibleSpace();
                Settings.Current.GuestsCanEdit = Gui.Segment(Settings.Current.GuestsCanEdit ? 1 : 0, Roles, 70) == 1;
                GUILayout.EndHorizontal();
                DrawLimit();
            }

            Gui.Section("Show");
            Settings.Current.ShowPresenceLabels = GUILayout.Toggle(Settings.Current.ShowPresenceLabels, L.T("Other people's cameras and names"));
            Settings.Current.ShowPresenceBrushes = GUILayout.Toggle(Settings.Current.ShowPresenceBrushes, L.T("Other people's cursors and brushes"));

            if (s.Mode == SessionMode.Client && s.IsLive)
            {
                Gui.Section("Something looks wrong?");
                Gui.Hint(L.T("Get that part of the map from the host again:"));
                DrawResync(s, "Objects", "objects", "Volumes", "devkit", "Spawns", "spawns", "Lighting", "lighting");
                DrawResync(s, "Terrain", "terrain", "Roads", "roads", "Trees", "trees", "Foliage", "foliage");
                DrawResync(s, "Everything", "all");
            }
            string transport = s.IsHost ? (s.SteamHosting ? "Steam relay: " + SteamNet.RelayStatus() : "") : s.HostTransport;
            GUILayout.Label($"{transport}  {L.T("Changes sent")} {s.OpsSent}, {L.T("received")} {s.OpsReceived}" + (s.IsHost ? $", {s.PingMs:0} ms" : ""), Gui.Small);
            if (Gui.DangerButton(L.T(s.IsHost ? "Stop hosting" : "Leave session"))) s.Stop(s.IsHost ? "Host stopped" : "Left");
        }

        private static void DrawLimit()
        {
            GUILayout.BeginHorizontal();
            GUILayout.Label(L.T("Most people, with you"));
            GUILayout.FlexibleSpace();
            int now = System.Array.IndexOf(Limits, Settings.Current.PlayerLimit);
            int picked = Gui.Segment(now, LimitNames);
            if (picked != now) Settings.Current.PlayerLimit = Limits[picked];
            GUILayout.EndHorizontal();
        }

        private static void DrawResync(CollabSession s, params string[] nameAndKey)
        {
            GUILayout.BeginHorizontal();
            for (int i = 0; i < nameAndKey.Length; i += 2)
                if (GUILayout.Button(L.T(nameAndKey[i]))) s.RequestResync(nameAndKey[i + 1]);
            GUILayout.EndHorizontal();
        }

        private void DrawPerson(CollabSession s, Peer p)
        {
            GUILayout.BeginHorizontal(Gui.BoxStyle);
            GUILayout.BeginVertical();
            GUILayout.Label("<b>" + Gui.Plain(p.Name) + "</b>" + (p.IsSelf ? " (" + L.T("you") + ")" : "") + (p.Id == 1 ? " " + Theme.Tag(Theme.TextMuted) + L.T("host") + "</color>" : ""), Gui.RichLabel);
            GUILayout.Label(p.State != PeerState.Ready ? L.T(p.TransferText ?? "Joining") : ActivityOf(p), Gui.Small);
            GUILayout.EndVertical();
            GUILayout.FlexibleSpace();
            if (!p.IsSelf && Bum.IsEditorReady && p.State == PeerState.Ready && GUILayout.Button(L.T("Go to")))
            {
                var fwd = p.CamRot * Vector3.forward;
                EditorApi.Teleport(p.CamPos - fwd * 4f + Vector3.up * 1f, p.CamRot.eulerAngles.y, NormalizePitch(p.CamRot.eulerAngles.x));
            }
            if (s.IsHost && !p.IsSelf)
            {
                if (menuFor == p.Id)
                {
                    if (Gui.DangerButton(L.T("Kick")))
                    {
                        s.Kick(p.Id);
                        menuFor = 0;
                    }
                }
                if (GUILayout.Button("\u2026", GUILayout.Width(30))) menuFor = menuFor == p.Id ? (short)0 : p.Id;
                bool edit = Gui.Segment(p.CanEdit ? 1 : 0, Roles, 74) == 1;
                if (edit != p.CanEdit) s.SetCanEdit(p.Id, edit);
            }
            else if (p.Id != 1) GUILayout.Label(L.T(p.CanEdit ? "Edit" : "View"), Theme.PillMuted, GUILayout.ExpandWidth(false));
            GUILayout.EndHorizontal();
            if (Event.current.type != EventType.Repaint) return;
            var r = GUILayoutUtility.GetLastRect();
            var prev = GUI.color;
            GUI.color = p.Color;
            GUI.DrawTexture(new Rect(r.x + 1, r.y + 4, 4, r.height - 8), Theme.White);
            GUI.color = prev;
        }

        private static string ActivityOf(Peer p)
        {
            if (p.IsSelf) return "";
            if (p.BrushRadius > 0f) return L.F("{0}, {1:0} m brush", L.T(string.IsNullOrEmpty(p.Activity) ? "Terrain" : p.Activity), p.BrushRadius);
            return L.T(string.IsNullOrEmpty(p.Activity) ? "Looking around" : p.Activity);
        }

        private static float NormalizePitch(float x) => x > 180f ? x - 360f : x;

        public override void OnDrawGizmos()
        {
            var s = S;
            if (!s.IsLive) return;
            var g = RuntimeGizmos.Get();
            foreach (var p in s.Peers.Values)
            {
                if (p.IsSelf || p.State != PeerState.Ready) continue;
                var c = p.Color;
                if (Settings.Current.ShowPresenceLabels)
                {
                    var fwd = p.CamRot * Vector3.forward;
                    var up = p.CamRot * Vector3.up;
                    var right = p.CamRot * Vector3.right;
                    // Little camera frustum
                    g.Box(p.CamPos, p.CamRot, new Vector3(0.8f, 0.6f, 0.8f), c);
                    Vector3 tip = p.CamPos + fwd * 2.2f;
                    g.Line(p.CamPos, tip + up * 0.6f + right * 0.8f, c);
                    g.Line(p.CamPos, tip + up * 0.6f - right * 0.8f, c);
                    g.Line(p.CamPos, tip - up * 0.6f + right * 0.8f, c);
                    g.Line(p.CamPos, tip - up * 0.6f - right * 0.8f, c);
                }
                if (!p.HasCursor || !Settings.Current.ShowPresenceBrushes) continue;
                // Positions arrive ten times a second: glide between them, jump when far.
                bool far = (p.CursorShown - p.CursorPos).sqrMagnitude > 250f * 250f;
                p.CursorShown = far ? p.CursorPos : Vector3.Lerp(p.CursorShown, p.CursorPos, 1f - Mathf.Exp(-14f * Time.unscaledDeltaTime));
                g.Line(p.CursorShown, p.CursorShown + Vector3.up * 3f, c);
                if (p.BrushRadius <= 0f)
                {
                    g.Circle(p.CursorShown + Vector3.up * 0.1f, Vector3.right, Vector3.forward, 1.5f, c);
                    continue;
                }
                GroundRing(g, p.CursorShown, p.BrushRadius, c);
                if (p.BrushFalloff > 0.02f && p.BrushFalloff < 0.98f) GroundRing(g, p.CursorShown, p.BrushRadius * p.BrushFalloff, new Color(c.r, c.g, c.b, 0.45f));
            }
        }

        /// <summary>Circle that follows the ground.</summary>
        private static void GroundRing(RuntimeGizmos g, Vector3 center, float radius, Color c)
        {
            const int steps = 48;
            Vector3 last = Vector3.zero;
            for (int i = 0; i <= steps; i++)
            {
                float a = i * Mathf.PI * 2f / steps;
                var p = center + new Vector3(Mathf.Cos(a) * radius, 0f, Mathf.Sin(a) * radius);
                if (SDG.Framework.Landscapes.Landscape.getWorldHeight(p, out var h)) p.y = h;
                p.y += 0.25f;
                if (i > 0) g.Line(last, p, c);
                last = p;
            }
        }

        /// <summary>What session we are in, or null.</summary>
        public string Status
        {
            get
            {
                var s = S;
                if (!s.IsLive) return null;
                return s.IsHost ? L.F("Hosting {0}, guests: {1}", s.HostMapName, s.Peers.Count - 1)
                    : CollabSession.ViewOnly ? L.F("Looking around {0}, {1} people", s.HostMapName, s.Peers.Count) : L.F("Editing {0}, {1} people", s.HostMapName, s.Peers.Count);
            }
        }

        public override void OnOverlayGUI()
        {
            var s = S;
            if (!Bum.IsEditorReady || !s.IsLive) return;
            if (Settings.Current.ShowPresenceLabels)
                foreach (var p in s.Peers.Values)
                {
                    if (p.IsSelf || p.State != PeerState.Ready) continue;
                    float dist = Vector3.Distance(EditorApi.CameraPosition, p.CamPos);
                    Gui.WorldLabel(p.CamPos + Vector3.up * 1.2f, "<b>" + Gui.Plain(p.Name) + "</b>  <size=11>" + ActivityOf(p) + $", {dist:0} m</size>", p.Color, 6000f);
                }
            if (NativeUi.On) return; // shown on the BUM tab
            var badge = new GUIContent(Status);
            var size = Theme.PillMuted.CalcSize(badge);
            var r = new Rect(Screen.width / Gui.Scale - size.x - 26, 6, size.x + 18, size.y + 4);
            GUI.Label(r, badge, Theme.PillMuted);
            var prev = GUI.color;
            GUI.color = CollabSession.ViewOnly ? Theme.Warning : Theme.Accent;
            GUI.DrawTexture(new Rect(r.x + 9, r.center.y - 3, 7, 7), Theme.Dot);
            GUI.color = prev;
        }
    }
}
