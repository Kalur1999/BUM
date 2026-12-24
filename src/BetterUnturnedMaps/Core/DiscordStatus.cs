using System;
using System.Diagnostics;
using System.IO;
using System.IO.Pipes;
using System.Text;
using System.Threading;
using Newtonsoft.Json;

namespace BetterUnturnedMaps.Core
{
    /// <summary>Shows "Editing map X" on Discord. Talks to the Discord app on this PC only, on its own thread.</summary>
    public static class DiscordStatus
    {
        private static readonly object gate = new object();
        private static Thread thread;
        private static AutoResetEvent wake;
        private static string appId, details, state;
        private static long since;
        private static bool stop;

        /// <summary>What happened last, for the window.</summary>
        public static volatile string Problem = "";
        public static volatile bool Connected;

        public static void Set(string id, string newDetails, string newState)
        {
            lock (gate)
            {
                if (thread != null && id == appId && newDetails == details && newState == state) return;
                if (newDetails != details) since = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
                appId = id;
                details = newDetails;
                state = newState;
                stop = false;
                if (thread == null)
                {
                    wake = new AutoResetEvent(true);
                    thread = new Thread(Loop) { IsBackground = true, Name = "BUM Discord" };
                    thread.Start();
                }
                else wake.Set();
            }
        }

        public static void Stop()
        {
            lock (gate)
            {
                stop = true;
                wake?.Set();
            }
        }

        private static void Loop()
        {
            while (true)
            {
                try
                {
                    Session();
                    lock (gate)
                    {
                        if (!stop) continue; // the app id changed: connect again
                        thread = null;
                        return;
                    }
                }
                catch (Exception e)
                {
                    Connected = false;
                    Problem = e is TimeoutException || e is IOException ? "Discord is not running" : e.Message;
                }
                wake.WaitOne(30000);
                lock (gate)
                {
                    if (!stop) continue;
                    thread = null;
                    return;
                }
            }
        }

        private static void Session()
        {
            string id;
            lock (gate)
            {
                if (stop) return;
                id = appId;
            }
            using (var pipe = new NamedPipeClientStream(".", "discord-ipc-0", PipeDirection.InOut))
            {
                pipe.Connect(2000);
                Send(pipe, 0, new { v = 1, client_id = id });
                Problem = Read(pipe, out int op).Contains("\"READY\"") && op == 1 ? "" : throw new InvalidOperationException("Discord did not accept the application ID");
                Connected = true;
                while (true)
                {
                    object activity;
                    lock (gate)
                    {
                        if (stop || appId != id) break;
                        activity = new { details, state, timestamps = new { start = since } };
                    }
                    Send(pipe, 1, new { cmd = "SET_ACTIVITY", nonce = Guid.NewGuid().ToString(), args = new { pid = Process.GetCurrentProcess().Id, activity } });
                    Read(pipe, out _);
                    wake.WaitOne();
                    Thread.Sleep(4000); // Discord allows about one change every four seconds
                }
                Connected = false;
            }
        }

        private static void Send(Stream s, int op, object data)
        {
            var body = Encoding.UTF8.GetBytes(JsonConvert.SerializeObject(data, new JsonSerializerSettings { NullValueHandling = NullValueHandling.Ignore }));
            var all = new byte[8 + body.Length];
            BitConverter.GetBytes(op).CopyTo(all, 0);
            BitConverter.GetBytes(body.Length).CopyTo(all, 4);
            body.CopyTo(all, 8);
            s.Write(all, 0, all.Length);
            s.Flush();
        }

        private static string Read(Stream s, out int op)
        {
            var head = Exactly(s, 8);
            op = BitConverter.ToInt32(head, 0);
            int length = BitConverter.ToInt32(head, 4);
            if (length < 0 || length > 1 << 20) throw new InvalidDataException("bad answer from Discord");
            return Encoding.UTF8.GetString(Exactly(s, length));
        }

        private static byte[] Exactly(Stream s, int n)
        {
            var b = new byte[n];
            for (int got = 0; got < n;)
            {
                int k = s.Read(b, got, n - got);
                if (k <= 0) throw new IOException("Discord closed the connection");
                got += k;
            }
            return b;
        }
    }
}
