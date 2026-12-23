using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using BetterUnturnedMaps.Collab;
using BetterUnturnedMaps.Core;
using BetterUnturnedMaps.UI;
using SDG.Unturned;
using UnityEngine;

namespace BetterUnturnedMaps.Features
{
    /// <summary>
    /// Developer automation (only with -BumDev): reads commands from BetterUnturnedMaps/dev/cmd_&lt;id&gt;.txt so the
    /// editor can be driven and tested from outside the game (load maps, host/join, run self-tests, screenshots).
    /// </summary>
    public sealed class DevCommandsFeature : Feature
    {
        public override string Id => "dev";
        public override string Title => "Dev / Self-test";
        public override string ToolbarLabel => "Dev";
        public override bool AvailableInMenu => true;

        public static string InstanceId { get; private set; } = "A";
        private string CmdFile => Path.Combine(Bum.DataDir, "dev", "cmd_" + InstanceId + ".txt");
        private string OutFile => Path.Combine(Bum.DataDir, "dev", "out_" + InstanceId + ".txt");

        private readonly Queue<string> queue = new Queue<string>();
        private float waitUntil;
        private string waitFor;
        private float waitForDeadline;
        private float lastPoll;
        private string lastOutput = "";

        public override void OnInit()
        {
            foreach (var a in Environment.GetCommandLineArgs())
            {
                if (a.StartsWith("-BumDevId=", StringComparison.OrdinalIgnoreCase)) InstanceId = a.Substring(10);
                if (a.StartsWith("-BumName=", StringComparison.OrdinalIgnoreCase)) Settings.Current.PlayerName = a.Substring(9);
            }
            Directory.CreateDirectory(Path.GetDirectoryName(CmdFile));
            Out("Dev instance " + InstanceId + " ready");
        }

        public void Out(string line)
        {
            lastOutput = line;
            Log.Info("[dev " + InstanceId + "] " + line);
            try { File.AppendAllText(OutFile, DateTime.Now.ToString("HH:mm:ss.fff") + " " + line + Environment.NewLine); }
            catch { }
        }

        public override void OnAlwaysUpdate()
        {
            float now = Time.realtimeSinceStartup;
            string perf = Perf.Frame();
            if (perf != null) Out(perf);
            if (now - lastPoll > 0.5f)
            {
                lastPoll = now;
                try
                {
                    if (File.Exists(CmdFile))
                    {
                        var lines = File.ReadAllLines(CmdFile);
                        File.Delete(CmdFile);
                        foreach (var l in lines)
                            if (!string.IsNullOrWhiteSpace(l) && !l.TrimStart().StartsWith("#")) queue.Enqueue(l.Trim());
                    }
                }
                catch (Exception e)
                {
                    Log.Exception(e, "dev cmd read");
                }
            }

            if (now < waitUntil) return;
            if (waitFor != null)
            {
                if (now > waitForDeadline)
                {
                    Out("TIMEOUT waiting for " + waitFor);
                    waitFor = null;
                }
                else if (!Condition(waitFor)) return;
                else
                {
                    Out("ok " + waitFor);
                    waitFor = null;
                }
            }
            while (queue.Count > 0 && now >= waitUntil && waitFor == null)
            {
                var cmd = queue.Dequeue();
                try { Execute(cmd); }
                catch (Exception e)
                {
                    Out("ERROR " + cmd + ": " + e.GetType().Name + " " + e.Message);
                    Log.Exception(e, "dev " + cmd);
                }
            }
        }

        private static bool Condition(string what)
        {
            var s = CollabSession.Instance;
            if (what.StartsWith("flag:")) return File.Exists(Path.Combine(Bum.DataDir, "dev", "flag_" + what.Substring(5)));
            switch (what)
            {
                case "editor": return Bum.IsEditorReady;
                case "menu": return !Assets.isLoading && !Level.isLoaded && !Level.isEditor && UnityEngine.SceneManagement.SceneManager.GetActiveScene().name == "Menu";
                case "live": return s != null && s.IsLive;
                case "peers2": return s != null && s.Peers.Count >= 2 && s.Peers.Values.All(p => p.State == PeerState.Ready);
                case "solo": return s == null || !s.IsActive;
            }
            return true;
        }

        private static float F(string s) => float.Parse(s, CultureInfo.InvariantCulture);

        private void Execute(string line)
        {
            var parts = line.Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);
            string c = parts[0].ToLowerInvariant();
            string rest = line.Length > parts[0].Length ? line.Substring(parts[0].Length).Trim() : "";
            Out("> " + line);
            switch (c)
            {
                case "wait":
                    waitUntil = Time.realtimeSinceStartup + F(parts[1]);
                    break;
                case "perf": // perf <label> <seconds> [off]: time per tool; off = without the mod
                    Perf.Bypass = parts.Length > 3 && parts[3] == "off";
                    Perf.Start(parts[1], F(parts[2]));
                    if (parts.Length > 3 && parts[3] == "bg") break; // keep running commands meanwhile
                    waitUntil = Time.realtimeSinceStartup + F(parts[2]) + 0.5f;
                    break;
                case "waitfor":
                    waitFor = parts[1];
                    waitForDeadline = Time.realtimeSinceStartup + (parts.Length > 2 ? F(parts[2]) : 120f);
                    break;
                case "flag":
                    File.WriteAllText(Path.Combine(Bum.DataDir, "dev", "flag_" + rest), DateTime.Now.ToString("O"));
                    break;
                case "waitflag":
                    waitFor = "flag:" + parts[1];
                    waitForDeadline = Time.realtimeSinceStartup + (parts.Length > 2 ? F(parts[2]) : 300f);
                    break;
                case "edit":
                {
                    var info = Level.getLevel(rest);
                    if (info == null) { Out("no such map " + rest); break; }
                    Level.edit(info);
                    break;
                }
                case "exit":
                    Level.exit();
                    break;
                case "quit":
                    Application.Quit();
                    break;
                case "save":
                    Level.save();
                    Out("saved");
                    break;
                case "host":
                    CollabSession.GetOrCreate().StartHost(parts.Length > 1 ? int.Parse(parts[1]) : Settings.Current.Port, "");
                    break;
                case "join":
                    CollabSession.GetOrCreate().Join(parts[1], int.Parse(parts[2]), parts.Length > 3 ? parts[3] : "");
                    break;
                case "leave":
                    CollabSession.Instance?.Stop("dev leave");
                    break;
                case "chat":
                    CollabSession.Instance?.SendChat(rest);
                    break;
                case "resync":
                    CollabSession.Instance?.RequestResync(rest);
                    break;
                case "cam":
                    EditorApi.Teleport(new Vector3(F(parts[1]), F(parts[2]), F(parts[3])), parts.Length > 4 ? F(parts[4]) : (float?)null, parts.Length > 5 ? F(parts[5]) : (float?)null);
                    break;
                case "shot":
                {
                    var path = Path.Combine(Bum.DataDir, "dev", (parts.Length > 1 ? parts[1] : "shot") + "_" + InstanceId + ".png");
                    ScreenCapture.CaptureScreenshot(path);
                    Out("screenshot " + path);
                    break;
                }
                case "open":
                case "close":
                {
                    var f = Bum.Features.FirstOrDefault(x => x.Id == rest);
                    if (f != null) f.WindowOpen = c == "open";
                    break;
                }
                case "closeall":
                    foreach (var f in Bum.Features) f.WindowOpen = false;
                    break;
                case "status":
                {
                    var s = CollabSession.Instance;
                    Out($"editor={Bum.IsEditorReady} map={Level.info?.name} session={s?.Mode} state={s?.LocalState} peers={s?.Peers.Count} sent={s?.OpsSent} recv={s?.OpsReceived} status={s?.Status}");
                    break;
                }
                case "test":
                    foreach (var r in SelfTests.Run(rest, this)) Out(r);
                    break;
                case "fingerprint":
                    Out("FINGERPRINT " + SelfTests.Fingerprint());
                    break;
                case "log":
                    Out(rest);
                    break;
                default:
                    if (!SelfTests.TryCommand(c, parts, rest, this)) Out("unknown command " + c);
                    break;
            }
        }

        public override void DrawWindow()
        {
            GUILayout.Label("Instance " + InstanceId + "\nCommands file: " + CmdFile + "\nLast: " + lastOutput, Gui.Wrap);
            if (Bum.IsEditorReady)
            {
                foreach (var t in new[] { "spawns", "clipboard", "search", "stamp", "serialize", "all" })
                    if (GUILayout.Button("Run self-test: " + t))
                        foreach (var r in SelfTests.Run(t, this)) Out(r);
            }
        }
    }
}
