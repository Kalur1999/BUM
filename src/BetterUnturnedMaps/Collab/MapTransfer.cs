using System;
using System.Collections;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Threading;
using BetterUnturnedMaps.Collab.Net;
using BetterUnturnedMaps.Core;
using BetterUnturnedMaps.UI;
using HarmonyLib;
using SDG.Unturned;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace BetterUnturnedMaps.Collab
{
    /// <summary>
    /// Gets the host's map onto a joining client.
    ///
    /// Host: saves the map, cuts every file into content-defined chunks and sends the list of chunk hashes.
    /// Joiner: compares that list with its own copy of the map (if any) and asks only for chunks it doesn't have.
    /// Host streams those, a few MB at a time. The joiner rebuilds changed files in a staging folder, moves replaced
    /// files to a backup folder, moves the new ones in and opens the map. Joining a 600 MB map you already have
    /// (Russia) only downloads what the host changed.
    ///
    /// Joiners are served one at a time; the snapshot point (the save) is where the peer's buffered ops start.
    /// </summary>
    public sealed class MapTransfer
    {
        public enum ClientPhase { Idle, Preparing, Receiving, Installing, Loading, Done, Failed }

        private const long QueueLimit = 4 * 1024 * 1024;

        public ClientPhase ClientState { get; private set; } = ClientPhase.Idle;
        public string ProgressText { get; private set; } = "";
        public float Progress { get; private set; }

        /// <summary>Host: a joiner's snapshot is being read from disk; saving now would force a restart.</summary>
        public bool HostSnapshotOpen => active != null && active.Phase != HostPhase.Streaming;

        public void Cancel()
        {
            if (active != null) EndJob();
            queue.Clear();
            CancelClient();
            ClientState = ClientPhase.Idle;
            editorReadySince = -1;
        }

        // =====================================================================================
        // Host
        // =====================================================================================

        private enum HostPhase { Hashing, WaitNeed, Copying, Streaming }

        private struct SendItem
        {
            public int File, Chunk, Length;
            public long TempOffset;
        }

        private sealed class HostJob
        {
            public Peer Peer;
            public int Id;
            public int Attempts;
            public HostPhase Phase;
            public string MapPath, MapName;
            public List<string> Rels;
            public List<FileChunks> Files;
            public Dictionary<string, long> Stats;
            public string TempPath;
            public FileStream Temp;
            public List<SendItem> Items;
            public int Next;
            public long TotalBytes, NeedBytes, SentBytes;
            public float StartedAt;
            public float StreamStartedAt, NextLog;
        }

        private readonly List<HostJob> queue = new List<HostJob>();
        private HostJob active;
        private int nextJobId = 1;

        /// <summary>Queue a map transfer for a peer that was just welcomed (its frames are being buffered).</summary>
        public void HostSendMap(CollabSession s, Peer peer)
        {
            if (Level.info == null) return;
            queue.Add(new HostJob { Peer = peer, MapPath = Level.info.path, MapName = Level.info.name });
            peer.TransferText = "Waiting for another download";
            if (active != null)
                peer.Conn.Send(new PacketWriter(Msg.Notice, s.SelfId).Str("The host is sending the map to " + active.Peer.Name + " first. You're next."));
        }

        /// <summary>Main thread, every frame while hosting.</summary>
        public void HostTick(CollabSession s)
        {
            if (active != null && Gone(s, active.Peer))
            {
                Log.Info("Map transfer to " + active.Peer.Name + " stopped: they disconnected");
                EndJob();
            }
            while (active == null && queue.Count > 0)
            {
                var j = queue[0];
                queue.RemoveAt(0);
                if (Gone(s, j.Peer)) continue;
                active = j;
                j.StartedAt = Time.realtimeSinceStartup;
                StartSnapshot(s, j);
            }
            if (active != null && active.Phase == HostPhase.Streaming) Stream(s, active);
        }

        private static bool Gone(CollabSession s, Peer p) =>
            p.Conn == null || p.Conn.IsClosed || !s.Peers.TryGetValue(p.Id, out var cur) || cur != p;

        private void StartSnapshot(CollabSession s, HostJob job)
        {
            job.Attempts++;
            if (job.Attempts > 5)
            {
                Fail(s, job, "The host's map kept changing on disk while preparing it. Try joining again.");
                return;
            }
            job.Id = nextJobId++;
            job.Phase = HostPhase.Hashing;
            job.Peer.TransferText = "Preparing map";
            try
            {
                Gui.Toast("Saving map to send it to " + job.Peer.Name + "...");
                Level.save();
                // Ops made before this save are in the files now: keep only control frames buffered for the peer.
                job.Peer.PendingFrames?.RemoveAll(f => f.Length > 4 && f[4] >= 40);
                job.Stats = StatFiles(job.MapPath);
            }
            catch (Exception e)
            {
                Log.Exception(e, "Map snapshot failed");
                Fail(s, job, "Host failed to save its map: " + e.Message);
                return;
            }

            int id = job.Id;
            ThreadPool.QueueUserWorkItem(_ =>
            {
                List<string> rels = null;
                List<FileChunks> files = null;
                Exception err = null;
                try { BuildManifest(job.MapPath, out rels, out files); }
                catch (Exception e) { err = e; }
                Bum.RunOnMainThread(() =>
                {
                    if (active != job || job.Id != id) return;
                    if (err != null)
                    {
                        Log.Exception(err, "Reading map for transfer");
                        Fail(s, job, "Host failed to read its map: " + err.Message);
                        return;
                    }
                    if (!SameStats(job.Stats, StatFiles(job.MapPath)))
                    {
                        Log.Info("Map was saved again while preparing it for " + job.Peer.Name + ", starting over");
                        StartSnapshot(s, job);
                        return;
                    }
                    job.Rels = rels;
                    job.Files = files;
                    job.TotalBytes = files.Sum(f => f.Size);
                    var blob = Compression.Deflate(SerializeManifest(rels, files));
                    job.Peer.Conn.Send(new PacketWriter(Msg.MapManifest, s.SelfId, blob.Length + 64).Int(job.Id).Str(job.MapName).Bytes(blob));
                    job.Phase = HostPhase.WaitNeed;
                    job.Peer.TransferText = "Comparing with their copy";
                    Log.Info($"Map manifest for {job.Peer.Name}: {rels.Count} files, {Mb(job.TotalBytes)} MB, {files.Sum(f => f.Hashes.Length)} chunks");
                });
            });
        }

        /// <summary>The joiner told us which chunks it lacks.</summary>
        public void HostOnNeed(CollabSession s, Peer peer, Packet packet)
        {
            var job = active;
            var r = new PacketReader(packet);
            int id = r.Int();
            if (job == null || job.Peer != peer || job.Id != id || job.Phase != HostPhase.WaitNeed) return;
            int n = r.Int();
            var need = new List<KeyValuePair<int, int>>(Math.Max(0, Math.Min(n, 1 << 20)));
            for (int i = 0; i < n; i++)
            {
                int f = r.Int(), c = r.Int();
                if (f < 0 || f >= job.Files.Count || c < 0 || c >= job.Files[f].Lengths.Length) continue;
                need.Add(new KeyValuePair<int, int>(f, c));
            }
            job.Phase = HostPhase.Copying;
            job.Peer.TransferText = "Reading changed parts";
            job.TempPath = Path.Combine(TempRoot, "send_" + peer.Id + "_" + DateTime.Now.Ticks + ".bin");

            ThreadPool.QueueUserWorkItem(_ =>
            {
                var items = new List<SendItem>(need.Count);
                bool changed = false;
                Exception err = null;
                try
                {
                    // Copy just the needed chunks out now, so a later save on the host can't mix states.
                    Directory.CreateDirectory(Path.GetDirectoryName(job.TempPath));
                    var offsets = new Dictionary<int, long[]>();
                    var open = new Dictionary<int, FileStream>();
                    try
                    {
                        using (var temp = new FileStream(job.TempPath, FileMode.Create, FileAccess.Write, FileShare.Read, 1 << 20))
                        {
                            foreach (var kv in need)
                            {
                                var fc = job.Files[kv.Key];
                                if (!offsets.TryGetValue(kv.Key, out var offs)) offsets[kv.Key] = offs = fc.Offsets();
                                if (!open.TryGetValue(kv.Key, out var fs))
                                    open[kv.Key] = fs = new FileStream(Path.Combine(job.MapPath, job.Rels[kv.Key]), FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 1 << 16);
                                int len = fc.Lengths[kv.Value];
                                var buf = new byte[len];
                                fs.Position = offs[kv.Value];
                                if (ReadFully(fs, buf, len) != len || !MapChunker.HashBytes(buf, 0, len).Equals(fc.Hashes[kv.Value]))
                                {
                                    changed = true;
                                    break;
                                }
                                items.Add(new SendItem { File = kv.Key, Chunk = kv.Value, Length = len, TempOffset = temp.Position });
                                temp.Write(buf, 0, len);
                            }
                        }
                    }
                    finally
                    {
                        foreach (var fs in open.Values) fs.Dispose();
                    }
                }
                catch (Exception e)
                {
                    err = e;
                }
                Bum.RunOnMainThread(() =>
                {
                    if (active != job || job.Id != id)
                    {
                        TryDelete(job.TempPath);
                        return;
                    }
                    if (err != null)
                    {
                        Log.Exception(err, "Reading map chunks");
                        Fail(s, job, "Host failed to read its map: " + err.Message);
                        return;
                    }
                    if (changed)
                    {
                        TryDelete(job.TempPath);
                        Log.Info("Map changed on disk while sending it to " + job.Peer.Name + ", starting over");
                        StartSnapshot(s, job);
                        return;
                    }
                    job.Items = items;
                    job.Next = 0;
                    job.NeedBytes = items.Sum(x => (long)x.Length);
                    job.SentBytes = 0;
                    job.Temp = new FileStream(job.TempPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 1 << 20);
                    job.Phase = HostPhase.Streaming;
                    job.StreamStartedAt = Time.realtimeSinceStartup;
                    job.NextLog = job.StreamStartedAt + 10f;
                    Log.Info($"Sending map {job.MapName} to {job.Peer.Name}: {Mb(job.NeedBytes)} MB to send, {Mb(job.TotalBytes - job.NeedBytes)} MB they already have");
                });
            });
        }

        private void Stream(CollabSession s, HostJob job)
        {
            var conn = job.Peer.Conn;
            var sw = Stopwatch.StartNew();
            while (job.Next < job.Items.Count && conn.QueuedBytes < QueueLimit && sw.ElapsedMilliseconds < 8)
            {
                var it = job.Items[job.Next++];
                var data = new byte[it.Length];
                job.Temp.Position = it.TempOffset;
                if (ReadFully(job.Temp, data, it.Length) != it.Length)
                {
                    Fail(s, job, "Host failed to read its map copy");
                    return;
                }
                var packed = Compression.Deflate(data);
                bool z = packed.Length < data.Length - data.Length / 16; // only when it saves >6%
                conn.Send(new PacketWriter(Msg.MapPart, s.SelfId, it.Length + 32).Int(job.Id).Int(it.File).Int(it.Chunk).Bool(z).Bytes(z ? packed : data));
                job.SentBytes += it.Length;
            }
            // Bytes still in our queue haven't left yet.
            long gone = Math.Max(0, job.SentBytes - conn.UnconfirmedBytes);
            float secs = Mathf.Max(0.5f, Time.realtimeSinceStartup - job.StreamStartedAt);
            string speed = $"{gone / secs / 1048576f:0.0} MB/s";
            job.Peer.TransferText = job.NeedBytes > 0 ? $"Downloading {(int)(100.0 * gone / job.NeedBytes)}% · {speed}" : "Downloading";
            if (Time.realtimeSinceStartup >= job.NextLog)
            {
                job.NextLog = Time.realtimeSinceStartup + 10f;
                Log.Info($"Map to {job.Peer.Name}: {Mb(gone)} / {Mb(job.NeedBytes)} MB, average {speed}");
            }
            if (job.Next < job.Items.Count || conn.QueuedBytes > 0) return;

            // Everything handed to the transport: finish.
            conn.Send(new PacketWriter(Msg.MapDone, s.SelfId).Int(job.Id));
            // The game drops spawn-table entries whose items aren't installed when it loads a map. Send our
            // complete tables so a joiner missing Workshop items can't strip them from everyone's map.
            foreach (var k in SpawnApi.AllKinds)
            {
                if (!SpawnApi.HasTables(k)) continue;
                var t = SpawnTables.Serialize(k);
                conn.Send(s.NewOp(Msg.SpawnTables, t.Length + 16).Bytes(t));
            }
            Log.Info($"Map sent to {job.Peer.Name}: {Mb(job.SentBytes)} MB in {Time.realtimeSinceStartup - job.StartedAt:0}s");
            job.Peer.State = PeerState.Loading;
            job.Peer.TransferText = null;
            s.FlushPending(job.Peer);
            EndJob();
        }

        private void Fail(CollabSession s, HostJob job, string reason)
        {
            try
            {
                job.Peer.Conn?.Send(new PacketWriter(Msg.Reject, s.SelfId).Str(reason));
                job.Peer.Conn?.CloseGracefully(reason);
            }
            catch { }
            if (active == job) EndJob();
        }

        private void EndJob()
        {
            var j = active;
            active = null;
            if (j == null) return;
            try { j.Temp?.Dispose(); } catch { }
            j.Temp = null;
            if (j.TempPath != null) TryDelete(j.TempPath);
        }

        private static void BuildManifest(string dir, out List<string> rels, out List<FileChunks> files)
        {
            rels = new List<string>();
            files = new List<FileChunks>();
            var all = Directory.GetFiles(dir, "*", SearchOption.AllDirectories);
            Array.Sort(all, StringComparer.OrdinalIgnoreCase);
            foreach (var f in all)
            {
                rels.Add(RelPath(dir, f));
                files.Add(MapChunker.Get(f));
            }
        }

        private static byte[] SerializeManifest(List<string> rels, List<FileChunks> files)
        {
            using (var ms = new MemoryStream())
            using (var w = new BinaryWriter(ms))
            {
                w.Write(rels.Count);
                for (int i = 0; i < rels.Count; i++)
                {
                    var f = files[i];
                    w.Write(rels[i]);
                    w.Write(f.Size);
                    f.FileHash.Write(w);
                    w.Write(f.Lengths.Length);
                    for (int c = 0; c < f.Lengths.Length; c++)
                    {
                        w.Write(f.Lengths[c]);
                        f.Hashes[c].Write(w);
                    }
                }
                w.Flush();
                return ms.ToArray();
            }
        }

        private static void ParseManifest(byte[] blob, out List<string> rels, out List<FileChunks> files)
        {
            rels = new List<string>();
            files = new List<FileChunks>();
            using (var r = new BinaryReader(new MemoryStream(blob)))
            {
                int n = r.ReadInt32();
                if (n < 0 || n > 200000) throw new InvalidDataException("bad file count " + n);
                for (int i = 0; i < n; i++)
                {
                    string rel = r.ReadString();
                    var f = new FileChunks { Size = r.ReadInt64(), FileHash = H128.Read(r) };
                    int cn = r.ReadInt32();
                    if (cn < 0 || cn > 10_000_000) throw new InvalidDataException("bad chunk count " + cn);
                    f.Lengths = new int[cn];
                    f.Hashes = new H128[cn];
                    long sum = 0;
                    for (int c = 0; c < cn; c++)
                    {
                        f.Lengths[c] = r.ReadInt32();
                        if (f.Lengths[c] <= 0 || f.Lengths[c] > MapChunker.MaxChunk) throw new InvalidDataException("bad chunk length");
                        f.Hashes[c] = H128.Read(r);
                        sum += f.Lengths[c];
                    }
                    if (sum != f.Size) throw new InvalidDataException("chunk sizes don't add up for " + rel);
                    rels.Add(rel);
                    files.Add(f);
                }
            }
        }

        private static Dictionary<string, long> StatFiles(string dir)
        {
            var d = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);
            foreach (var f in Directory.GetFiles(dir, "*", SearchOption.AllDirectories))
            {
                var fi = new FileInfo(f);
                d[f] = fi.Length * 31 + fi.LastWriteTimeUtc.Ticks;
            }
            return d;
        }

        private static bool SameStats(Dictionary<string, long> a, Dictionary<string, long> b)
        {
            if (a.Count != b.Count) return false;
            foreach (var kv in a)
                if (!b.TryGetValue(kv.Key, out var v) || v != kv.Value) return false;
            return true;
        }

        // =====================================================================================
        // Client
        // =====================================================================================

        private sealed class ClientJob
        {
            public int Id;
            public string MapName, OriginalName;
            public string TargetDir, SourceDir, StageDir;
            public List<string> Rels;
            public List<FileChunks> Files;
            public bool[] Same;
            /// <summary>Remote chunk hash -> every (file, offset) it goes to.</summary>
            public Dictionary<H128, List<KeyValuePair<int, long>>> RemoteTargets;
            /// <summary>(file, offset, source path, source offset, length) copied from the local copy.</summary>
            public List<LocalFill> LocalFills;
            public long NeedBytes, GotBytes, ReuseBytes;
            public int NeedCount, GotCount;
            public float ReceiveStarted;
            public readonly BlockingCollection<Action> Writes = new BlockingCollection<Action>(new ConcurrentQueue<Action>());
            public readonly Dictionary<int, FileStream> Out = new Dictionary<int, FileStream>();
            public volatile Exception WriteError;
            public volatile bool Cancelled;
            public bool DoneReceived;
        }

        private struct LocalFill
        {
            public int File;
            public long Offset;
            public string Src;
            public long SrcOffset;
            public int Length;
        }

        private ClientJob cj;
        private string targetDir;
        private float editorReadySince = -1;

        private void CancelClient()
        {
            var j = cj;
            cj = null;
            if (j == null) return;
            j.Cancelled = true;
            try { j.Writes.CompleteAdding(); } catch { }
        }

        public void ClientReceive(CollabSession s, Packet packet)
        {
            switch (packet.Type)
            {
                case Msg.MapManifest: OnManifest(s, packet); break;
                case Msg.MapPart: OnPart(packet); break;
                case Msg.MapDone: OnDone(packet); break;
            }
        }

        private void OnManifest(CollabSession s, Packet packet)
        {
            var r = new PacketReader(packet);
            int id = r.Int();
            string name = r.Str();
            byte[] blob = r.Bytes();
            CancelClient(); // the host started over: drop the older attempt

            var job = new ClientJob { Id = id, OriginalName = name, MapName = SanitizeName(name) };
            try
            {
                ParseManifest(Compression.Inflate(blob), out job.Rels, out job.Files);
                foreach (var rel in job.Rels) CheckRel(rel);
            }
            catch (Exception e)
            {
                Log.Exception(e, "Bad map manifest");
                FailClient("Bad map data from host: " + e.Message);
                return;
            }
            job.TargetDir = Path.Combine(ReadWrite.PATH, "Maps", job.MapName);
            job.SourceDir = FindLocalCopy(job.TargetDir, name) ?? FindSimilarLevel(job.Rels, job.Files);
            job.StageDir = Path.Combine(TempRoot, "recv_" + DateTime.Now.Ticks);
            string mapsDir = Path.GetDirectoryName(job.TargetDir);
            try
            {
                // Fail before a long download when the game folder (e.g. under Program Files) isn't writable.
                Directory.CreateDirectory(mapsDir);
                string probe = Path.Combine(mapsDir, ".bum_write_test");
                File.WriteAllBytes(probe, Array.Empty<byte>());
                File.Delete(probe);
            }
            catch (Exception e)
            {
                Log.Exception(e, "Maps folder not writable: " + mapsDir);
                FailClient("Can't write to " + mapsDir + " (" + e.GetType().Name + "). Run Unturned as administrator, or move the Steam library out of Program Files.");
                return;
            }
            targetDir = job.TargetDir;
            cj = job;
            ClientState = ClientPhase.Preparing;
            Progress = 0;
            ProgressText = job.SourceDir != null ? "Comparing the host's map with your copy..." : "Preparing download...";
            if (job.SourceDir != null) Log.Info("Reusing local copy of " + name + " from " + job.SourceDir);

            ThreadPool.QueueUserWorkItem(_ =>
            {
                List<KeyValuePair<int, int>> need = null;
                Exception err = null;
                try { need = Plan(job); }
                catch (Exception e) { err = e; }
                Bum.RunOnMainThread(() =>
                {
                    if (cj != job) return;
                    if (err != null)
                    {
                        Log.Exception(err, "Planning map download");
                        FailClient("Could not compare map: " + err.Message);
                        return;
                    }
                    var w = new PacketWriter(Msg.MapNeed, s.SelfId, need.Count * 8 + 32).Int(job.Id).Int(need.Count);
                    foreach (var kv in need) w.Int(kv.Key).Int(kv.Value);
                    s.SendToHost(w);
                    job.NeedCount = need.Count;
                    job.ReceiveStarted = Time.realtimeSinceStartup;
                    ClientState = ClientPhase.Receiving;
                    UpdateProgress(job);
                    Log.Info($"Map {name}: need {Mb(job.NeedBytes)} MB from host, reusing {Mb(job.ReuseBytes)} MB, {job.Same.Count(x => x)} of {job.Rels.Count} files unchanged");
                    new Thread(() => WriterLoop(job)) { IsBackground = true, Name = "BUM-map-writer" }.Start();
                });
            });
        }

        /// <summary>Worker thread: decide what we already have.</summary>
        private static List<KeyValuePair<int, int>> Plan(ClientJob job)
        {
            var index = new Dictionary<H128, KeyValuePair<string, long>>();
            var localByRel = new Dictionary<string, FileChunks>(StringComparer.OrdinalIgnoreCase);
            if (job.SourceDir != null)
            {
                foreach (var f in Directory.GetFiles(job.SourceDir, "*", SearchOption.AllDirectories))
                {
                    try
                    {
                        var c = MapChunker.Get(f);
                        localByRel[RelPath(job.SourceDir, f)] = c;
                        var offs = c.Offsets();
                        for (int i = 0; i < c.Hashes.Length; i++)
                            if (!index.ContainsKey(c.Hashes[i])) index[c.Hashes[i]] = new KeyValuePair<string, long>(f, offs[i]);
                    }
                    catch (Exception e)
                    {
                        Log.Warn("Skipping local file " + f + ": " + e.Message);
                    }
                }
            }
            bool inPlace = job.SourceDir != null && PathsEqual(job.SourceDir, job.TargetDir);

            job.Same = new bool[job.Rels.Count];
            job.RemoteTargets = new Dictionary<H128, List<KeyValuePair<int, long>>>();
            job.LocalFills = new List<LocalFill>();
            var need = new List<KeyValuePair<int, int>>();
            for (int i = 0; i < job.Rels.Count; i++)
            {
                var f = job.Files[i];
                if (inPlace && localByRel.TryGetValue(job.Rels[i], out var lc) && lc.FileHash.Equals(f.FileHash))
                {
                    job.Same[i] = true;
                    job.ReuseBytes += f.Size;
                    continue;
                }
                var offs = f.Offsets();
                for (int c = 0; c < f.Hashes.Length; c++)
                {
                    var h = f.Hashes[c];
                    if (index.TryGetValue(h, out var src))
                    {
                        job.LocalFills.Add(new LocalFill { File = i, Offset = offs[c], Src = src.Key, SrcOffset = src.Value, Length = f.Lengths[c] });
                        job.ReuseBytes += f.Lengths[c];
                        continue;
                    }
                    if (!job.RemoteTargets.TryGetValue(h, out var list))
                    {
                        job.RemoteTargets[h] = list = new List<KeyValuePair<int, long>>();
                        need.Add(new KeyValuePair<int, int>(i, c));
                        job.NeedBytes += f.Lengths[c];
                    }
                    list.Add(new KeyValuePair<int, long>(i, offs[c]));
                }
            }
            return need;
        }

        /// <summary>Single writer thread per download: builds the changed files in the staging folder.</summary>
        private void WriterLoop(ClientJob job)
        {
            var srcStreams = new Dictionary<string, FileStream>(StringComparer.OrdinalIgnoreCase);
            try
            {
                // Create every changed file at full size, then copy what we already have.
                for (int i = 0; i < job.Rels.Count; i++)
                {
                    if (job.Same[i]) continue;
                    string path = Path.Combine(job.StageDir, job.Rels[i]);
                    Directory.CreateDirectory(Path.GetDirectoryName(path));
                    var fs = new FileStream(path, FileMode.Create, FileAccess.ReadWrite, FileShare.Read, 1 << 16);
                    fs.SetLength(job.Files[i].Size);
                    job.Out[i] = fs;
                }
                var buf = new byte[MapChunker.MaxChunk];
                foreach (var lf in job.LocalFills)
                {
                    if (job.Cancelled) break;
                    if (!srcStreams.TryGetValue(lf.Src, out var src))
                        srcStreams[lf.Src] = src = new FileStream(lf.Src, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 1 << 16);
                    src.Position = lf.SrcOffset;
                    if (ReadFully(src, buf, lf.Length) != lf.Length) throw new IOException("Your copy of " + lf.Src + " changed while joining");
                    var o = job.Out[lf.File];
                    o.Position = lf.Offset;
                    o.Write(buf, 0, lf.Length);
                }
            }
            catch (Exception e)
            {
                job.WriteError = e;
            }
            finally
            {
                foreach (var s in srcStreams.Values) s.Dispose();
            }

            foreach (var a in job.Writes.GetConsumingEnumerable())
            {
                if (job.WriteError != null || job.Cancelled) continue;
                try { a(); }
                catch (Exception e) { job.WriteError = e; }
            }

            foreach (var fs in job.Out.Values)
            {
                try { fs.Dispose(); } catch { }
            }
            if (job.Cancelled)
            {
                TryDeleteDir(job.StageDir);
                return;
            }
            Bum.RunOnMainThread(() =>
            {
                if (cj != job) return;
                if (job.WriteError != null)
                {
                    Log.Exception(job.WriteError, "Writing received map");
                    FailClient("Could not write map: " + job.WriteError.Message + " (staging in " + job.StageDir + ")");
                    return;
                }
                StartInstall(job);
            });
        }

        private void OnPart(Packet packet)
        {
            var job = cj;
            var r = new PacketReader(packet);
            int id = r.Int();
            if (job == null || job.Id != id || ClientState != ClientPhase.Receiving) return;
            int f = r.Int(), c = r.Int();
            bool z = r.Bool();
            var data = r.Bytes();
            if (z)
            {
                try { data = Compression.Inflate(data); }
                catch (Exception) { FailClient("A map chunk arrived corrupted"); return; }
            }
            if (f < 0 || f >= job.Files.Count || c < 0 || c >= job.Files[f].Hashes.Length) return;
            var hash = job.Files[f].Hashes[c];
            if (!job.RemoteTargets.TryGetValue(hash, out var targets)) return;
            job.GotCount++;
            job.GotBytes += data.Length;
            try
            {
                job.Writes.Add(() =>
                {
                    if (!MapChunker.HashBytes(data, 0, data.Length).Equals(hash)) throw new InvalidDataException("A map chunk arrived corrupted");
                    foreach (var t in targets)
                    {
                        var o = job.Out[t.Key];
                        o.Position = t.Value;
                        o.Write(data, 0, data.Length);
                    }
                });
            }
            catch (InvalidOperationException) { }
            UpdateProgress(job);
        }

        private void OnDone(Packet packet)
        {
            var job = cj;
            int id = new PacketReader(packet).Int();
            if (job == null || job.Id != id || ClientState != ClientPhase.Receiving) return;
            if (job.GotCount < job.NeedCount)
            {
                FailClient($"Map transfer incomplete ({job.GotCount}/{job.NeedCount} parts)");
                return;
            }
            job.DoneReceived = true;
            ClientState = ClientPhase.Installing;
            ProgressText = "Installing map...";
            Progress = 1;
            job.Writes.CompleteAdding(); // writer finishes, then StartInstall
        }

        private void UpdateProgress(ClientJob job)
        {
            Progress = job.NeedBytes > 0 ? (float)job.GotBytes / job.NeedBytes : 1f;
            float secs = Mathf.Max(0.5f, Time.realtimeSinceStartup - job.ReceiveStarted);
            string text = $"Downloading map: {Mb(job.GotBytes)} / {Mb(job.NeedBytes)} MB";
            if (job.GotBytes > 0) text += $" ({job.GotBytes / secs / (1024 * 1024):0.0} MB/s)";
            if (job.ReuseBytes > 0) text += $" · {Mb(job.ReuseBytes)} MB reused from your copy";
            ProgressText = text;
        }

        private void FailClient(string reason)
        {
            Gui.Error(reason);
            CancelClient();
            ClientState = ClientPhase.Failed;
            ProgressText = reason;
        }

        private void StartInstall(ClientJob job)
        {
            bool editingIt = Level.isEditor && Level.info != null && PathsEqual(Level.info.path, job.TargetDir);
            Bum.Root.StartCoroutine(InstallRoutine(job, editingIt));
        }

        private IEnumerator InstallRoutine(ClientJob job, bool leaveFirst)
        {
            if (leaveFirst)
            {
                // Files of the open level can't be replaced safely: leave it first.
                Gui.Toast("Leaving your copy of " + job.MapName + " to update it...");
                Level.exit();
                yield return WaitForMenu();
            }
            Exception err = null;
            string backup = null;
            bool done = false;
            ThreadPool.QueueUserWorkItem(_ =>
            {
                try { backup = InstallFiles(job); }
                catch (Exception e) { err = e; }
                done = true;
            });
            while (!done) yield return null;
            if (cj != job) yield break;
            if (err != null)
            {
                Log.Exception(err, "Installing received map");
                FailClient("Could not install map: " + err.Message);
                yield break;
            }
            if (backup != null) Log.Info("Replaced files of your old copy were moved to " + backup);
            Log.Info("Installed map to " + job.TargetDir);
            cj = null;
            ClientState = ClientPhase.Loading;
            yield return LoadInEditor();
        }

        /// <summary>Worker thread. Returns the backup folder, or null when nothing was replaced.</summary>
        private static string InstallFiles(ClientJob job)
        {
            Directory.CreateDirectory(job.TargetDir);
            // Short path on purpose: deep Workshop bundle paths under Program Files hit the 260-char limit.
            string backupRoot = Path.Combine(Bum.DataDir, "Backups", "join");
            string backup = Path.Combine(backupRoot, DateTime.Now.ToString("yyMMdd-HHmmss"));
            int moved = 0;

            void ToBackup(string file)
            {
                string dst = Path.Combine(backup, RelPath(job.TargetDir, file));
                Directory.CreateDirectory(Path.GetDirectoryName(dst));
                if (File.Exists(dst)) File.Delete(dst);
                File.Move(file, dst);
                moved++;
            }

            var keep = new HashSet<string>(job.Rels.Select(x => x.Replace('/', '\\')), StringComparer.OrdinalIgnoreCase) { ".unlocker" };
            for (int i = 0; i < job.Rels.Count; i++)
            {
                if (job.Same[i]) continue;
                string dst = Path.Combine(job.TargetDir, job.Rels[i]);
                if (File.Exists(dst)) ToBackup(dst);
                Directory.CreateDirectory(Path.GetDirectoryName(dst));
                File.Move(Path.Combine(job.StageDir, job.Rels[i]), dst);
            }
            // Mirror the host: files it doesn't have go to the backup too.
            foreach (var f in Directory.GetFiles(job.TargetDir, "*", SearchOption.AllDirectories))
                if (!keep.Contains(RelPath(job.TargetDir, f).Replace('/', '\\'))) ToBackup(f);

            // The host's save stamps Level.dat with the host's Steam ID; without this the map is read-only for us.
            string unlocker = Path.Combine(job.TargetDir, ".unlocker");
            if (!File.Exists(unlocker)) File.WriteAllBytes(unlocker, Array.Empty<byte>());

            TryDeleteDir(job.StageDir);
            RotateBackups(backupRoot, 3);
            return moved > 0 ? backup : null;
        }

        private static void RotateBackups(string root, int keep)
        {
            try
            {
                if (!Directory.Exists(root)) return;
                var items = Directory.GetDirectories(root)
                    .OrderByDescending(x => Path.GetFileName(x), StringComparer.Ordinal).Skip(keep).ToList();
                foreach (var x in items)
                {
                    if (Directory.Exists(x)) TryDeleteDir(x);
                    else TryDelete(x);
                }
            }
            catch (Exception e)
            {
                Log.Warn("Rotating join backups: " + e.Message);
            }
        }

        /// <summary>No copy by name (host renamed the map): the installed level sharing the most bytes of same-path, same-size files.</summary>
        private static string FindSimilarLevel(List<string> rels, List<FileChunks> files)
        {
            if (Environment.GetCommandLineArgs().Any(a => a.Equals("-BumNoLocalCopy", StringComparison.OrdinalIgnoreCase))) return null;
            long total = files.Sum(f => f.Size);
            string best = null;
            long bestScore = 0;
            try
            {
                foreach (var l in Level.getLevels(ESingleplayerMapCategory.ALL))
                {
                    if (l == null || !Directory.Exists(l.path)) continue;
                    long score = 0;
                    for (int i = 0; i < rels.Count; i++)
                    {
                        var fi = new FileInfo(Path.Combine(l.path, rels[i]));
                        if (fi.Exists && fi.Length == files[i].Size) score += files[i].Size;
                    }
                    if (score > bestScore) { bestScore = score; best = l.path; }
                }
            }
            catch (Exception e)
            {
                Log.Warn("Looking for a similar local map: " + e.Message);
            }
            // Below a third in common, comparing costs more than it saves.
            return bestScore * 3 >= total ? best : null;
        }

        /// <summary>Our existing copy to reuse chunks from: Maps/name, else any installed level of that name (Workshop).</summary>
        private static string FindLocalCopy(string target, string name)
        {
            if (File.Exists(Path.Combine(target, "Level.dat"))) return target;
            // Dev/testing: don't borrow the host's own folder when both games run on this PC.
            if (Environment.GetCommandLineArgs().Any(a => a.Equals("-BumNoLocalCopy", StringComparison.OrdinalIgnoreCase))) return null;
            try
            {
                var l = Level.getLevel(name);
                if (l != null && Directory.Exists(l.path) && File.Exists(Path.Combine(l.path, "Level.dat"))) return l.path;
            }
            catch { }
            return null;
        }

        private static void CheckRel(string rel)
        {
            if (string.IsNullOrEmpty(rel) || Path.IsPathRooted(rel) || rel.Split('/', '\\').Any(p => p == ".." || p.Length == 0))
                throw new InvalidDataException("Bad file path in map: " + rel);
            foreach (var c in Path.GetInvalidPathChars())
                if (rel.IndexOf(c) >= 0) throw new InvalidDataException("Bad file path in map: " + rel);
        }

        private static string SanitizeName(string name)
        {
            foreach (var c in Path.GetInvalidFileNameChars()) name = name.Replace(c, '_');
            if (string.IsNullOrWhiteSpace(name) || name == "." || name == "..") name = "CollabMap";
            // Dev/testing: a second game instance on the same PC must not overwrite the host's map folder.
            foreach (var a in Environment.GetCommandLineArgs())
                if (a.StartsWith("-BumJoinSuffix=", StringComparison.OrdinalIgnoreCase)) name += a.Substring(15);
            return name;
        }

        private static IEnumerator WaitForMenu()
        {
            float t = Time.realtimeSinceStartup;
            while (Time.realtimeSinceStartup - t < 60f)
            {
                if (!Assets.isLoading && !Level.isEditor && !Level.isLoaded && SceneManager.GetActiveScene().name == "Menu") break;
                yield return null;
            }
            // Give the menu a moment to finish initializing.
            float wait = Time.realtimeSinceStartup;
            while (Time.realtimeSinceStartup - wait < 1.5f) yield return null;
        }

        private IEnumerator LoadInEditor()
        {
            // Startup asset loading must finish first, otherwise the game launches the menu over the editor.
            while (Assets.isLoading) yield return null;
            if (Level.isEditor || Level.isLoaded)
            {
                Gui.Toast("Leaving current map to load the shared one...");
                Level.exit();
                yield return WaitForMenu();
            }
            var info = FindLevelInfo(targetDir);
            if (info == null)
            {
                Gui.Error("Received map could not be found by the game (" + targetDir + ")");
                ClientState = ClientPhase.Failed;
                yield break;
            }
            Log.Info("Opening received map in editor: " + info.name + " @ " + info.path + (info.isEditable ? "" : " (not editable?)"));
            editorReadySince = -1;
            Level.edit(info);
        }

        private static LevelInfo FindLevelInfo(string dir)
        {
            // Drop cached info for this folder so a changed Level.dat/.unlocker is re-read.
            try
            {
                var known = AccessTools.StaticFieldRefAccess<List<LevelInfo>>(AccessTools.Field(typeof(Level), "knownLevels"))();
                known?.RemoveAll(l => l != null && PathsEqual(l.path, dir));
            }
            catch (Exception e)
            {
                Log.Exception(e, "Clearing known level cache");
            }
            foreach (var l in Level.getLevels(ESingleplayerMapCategory.ALL))
                if (l != null && PathsEqual(l.path, dir)) return l;
            return null;
        }

        /// <summary>True once the received map is open in the editor and had a moment to settle.</summary>
        public bool ClientMapLoaded()
        {
            if (ClientState != ClientPhase.Loading) return false;
            if (!Bum.IsEditorReady || Level.info == null || !PathsEqual(Level.info.path, targetDir))
            {
                editorReadySince = -1;
                return false;
            }
            if (editorReadySince < 0) editorReadySince = Time.realtimeSinceStartup;
            if (Time.realtimeSinceStartup - editorReadySince < 2f) return false;
            ClientState = ClientPhase.Done;
            return true;
        }

        // =====================================================================================
        // Helpers (also used by backups)
        // =====================================================================================

        private static string RelPath(string root, string file) =>
            file.Substring(root.TrimEnd('\\', '/').Length).TrimStart('\\', '/').Replace('\\', '/');

        private static int ReadFully(Stream s, byte[] buf, int count)
        {
            int read = 0;
            while (read < count)
            {
                int n = s.Read(buf, read, count - read);
                if (n <= 0) break;
                read += n;
            }
            return read;
        }

        private static string Mb(long bytes) => (bytes / (1024.0 * 1024.0)).ToString("0.0");

        /// <summary>Short, always-writable scratch folder outside the game install (Program Files installs broke staging).</summary>
        private static string TempRoot
        {
            get
            {
                string local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
                return Path.Combine(string.IsNullOrEmpty(local) ? Path.GetTempPath() : local, "BetterUnturnedMaps", "temp");
            }
        }

        private static void TryDelete(string file)
        {
            try { if (File.Exists(file)) File.Delete(file); } catch { }
        }

        private static void TryDeleteDir(string dir)
        {
            try { if (Directory.Exists(dir)) Directory.Delete(dir, true); } catch { }
        }

        private static bool PathsEqual(string a, string b)
        {
            try
            {
                return string.Equals(Path.GetFullPath(a).TrimEnd('\\', '/'), Path.GetFullPath(b).TrimEnd('\\', '/'), StringComparison.OrdinalIgnoreCase);
            }
            catch
            {
                return false;
            }
        }

        public static void ZipDirectoryToFile(string dir, string zipPath)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(zipPath));
            using (var fs = File.Create(zipPath))
            using (var zip = new ZipArchive(fs, ZipArchiveMode.Create))
            {
                foreach (var file in Directory.GetFiles(dir, "*", SearchOption.AllDirectories))
                {
                    string rel = RelPath(dir, file);
                    var entry = zip.CreateEntry(rel, System.IO.Compression.CompressionLevel.Fastest);
                    using (var es = entry.Open())
                    using (var src = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
                        src.CopyTo(es);
                }
            }
        }

        /// <summary>Streams a zip file into a folder (no whole-file buffer: map backups can be hundreds of MB).</summary>
        public static void UnzipFile(string zipPath, string dir)
        {
            Directory.CreateDirectory(dir);
            string root = Path.GetFullPath(dir);
            using (var fs = new FileStream(zipPath, FileMode.Open, FileAccess.Read, FileShare.Read))
            using (var zip = new ZipArchive(fs, ZipArchiveMode.Read))
            {
                foreach (var entry in zip.Entries)
                {
                    if (string.IsNullOrEmpty(entry.Name)) continue;
                    string full = Path.GetFullPath(Path.Combine(dir, entry.FullName));
                    if (!full.StartsWith(root, StringComparison.OrdinalIgnoreCase))
                        throw new InvalidDataException("Zip entry escapes target folder: " + entry.FullName);
                    Directory.CreateDirectory(Path.GetDirectoryName(full));
                    using (var es = entry.Open())
                    using (var outFs = File.Create(full))
                        es.CopyTo(outFs);
                }
            }
        }
    }
}
