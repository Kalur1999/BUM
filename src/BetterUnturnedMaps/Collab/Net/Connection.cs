using System;
using System.Collections.Concurrent;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Threading;

namespace BetterUnturnedMaps.Collab.Net
{
    /// <summary>
    /// A reliable, ordered byte stream to one peer carrying frames: [int32 len][byte type][payload].
    /// Implementations: <see cref="TcpConnection"/> (LAN / direct IP) and <see cref="SteamConnection"/>
    /// (Steam P2P through Valve's relays, no port forwarding). Incoming packets are queued for the main thread.
    /// </summary>
    public abstract class Connection : IDisposable
    {
        public const int MaxFrame = 128 * 1024 * 1024;

        public readonly ConcurrentQueue<Packet> Incoming = new ConcurrentQueue<Packet>();
        protected volatile bool closed;

        public string RemoteAddress { get; protected set; } = "?";
        public string CloseReason { get; protected set; }
        public bool IsClosed => closed;
        public long BytesSent;
        public long BytesReceived;
        public long QueuedBytes;
        public DateTime LastReceiveUtc = DateTime.UtcNow;

        /// <summary>Optional tag for the owner (e.g. peer object).</summary>
        public object Tag;

        /// <summary>Human readable transport name for the UI.</summary>
        public abstract string Transport { get; }

        /// <summary>
        /// True when LastReceiveUtc keeps moving even while the other game's main thread is frozen (map save/load), so
        /// an idle check is meaningful. Steam detects dead connections itself on its own thread.
        /// </summary>
        public virtual bool HasIdleHeartbeat => false;

        /// <summary>Sent bytes not yet confirmed as delivered (best estimate), for progress/speed display.</summary>
        public virtual long UnconfirmedBytes => QueuedBytes;

        public void Send(PacketWriter w) => SendFrame(w.ToFrame());

        public abstract void SendFrame(byte[] frame);

        /// <summary>Flushes queued frames (best effort) then closes.</summary>
        public abstract void CloseGracefully(string reason, int timeoutMs = 1500);

        public abstract void Close(string reason);

        public void Dispose() => Close("Disposed");

        protected void EnqueueFrame(byte[] body, int len)
        {
            LastReceiveUtc = DateTime.UtcNow;
            if (body[0] == (byte)Msg.KeepAlive) return;
            var data = new byte[len - 1];
            Buffer.BlockCopy(body, 1, data, 0, len - 1);
            var p = new Packet { Type = (Msg)body[0], Data = data };
            if (data.Length >= 2) p.Origin = (short)(data[0] | (data[1] << 8));
            Incoming.Enqueue(p);
            LastReceiveUtc = DateTime.UtcNow;
        }
    }

    /// <summary>Reassembles frames from arbitrary byte chunks (for message-based transports).</summary>
    public sealed class FrameParser
    {
        private byte[] buffer = new byte[64 * 1024];
        private int count;

        /// <summary>Feed bytes; calls onFrame(body, len) for every complete frame. Throws on corrupt length.</summary>
        public void Append(byte[] data, int length, Action<byte[], int> onFrame)
        {
            if (count + length > buffer.Length)
            {
                int size = buffer.Length;
                while (size < count + length) size *= 2;
                Array.Resize(ref buffer, size);
            }
            Buffer.BlockCopy(data, 0, buffer, count, length);
            count += length;

            int offset = 0;
            while (count - offset >= 4)
            {
                int len = buffer[offset] | (buffer[offset + 1] << 8) | (buffer[offset + 2] << 16) | (buffer[offset + 3] << 24);
                if (len < 1 || len > Connection.MaxFrame) throw new InvalidDataException("Bad frame length " + len);
                if (count - offset - 4 < len) break;
                var body = new byte[len];
                Buffer.BlockCopy(buffer, offset + 4, body, 0, len);
                onFrame(body, len);
                offset += 4 + len;
            }
            if (offset > 0)
            {
                Buffer.BlockCopy(buffer, offset, buffer, 0, count - offset);
                count -= offset;
            }
            // Give memory back after a big transfer.
            if (count == 0 && buffer.Length > 4 * 1024 * 1024) buffer = new byte[64 * 1024];
        }
    }

    /// <summary>TCP connection with a reader thread and a writer thread.</summary>
    public sealed class TcpConnection : Connection
    {
        private readonly TcpClient client;
        private readonly NetworkStream stream;
        private readonly BlockingCollection<byte[]> outgoing = new BlockingCollection<byte[]>(new ConcurrentQueue<byte[]>());
        private readonly Thread readThread, writeThread;

        public override string Transport => "TCP";
        public override bool HasIdleHeartbeat => true;

        private static readonly byte[] KeepAliveFrame = { 1, 0, 0, 0, (byte)Msg.KeepAlive };

        public TcpConnection(TcpClient client)
        {
            this.client = client;
            client.NoDelay = true;
            client.SendBufferSize = 1 << 20;
            client.ReceiveBufferSize = 1 << 20;
            stream = client.GetStream();
            try { RemoteAddress = ((IPEndPoint)client.Client.RemoteEndPoint).ToString(); }
            catch { RemoteAddress = "?"; }
            readThread = new Thread(ReadLoop) { IsBackground = true, Name = "BUM-read " + RemoteAddress };
            writeThread = new Thread(WriteLoop) { IsBackground = true, Name = "BUM-write " + RemoteAddress };
            readThread.Start();
            writeThread.Start();
        }

        public static TcpConnection Connect(string host, int port, int timeoutMs = 8000)
        {
            var c = new TcpClient();
            var ar = c.BeginConnect(host, port, null, null);
            if (!ar.AsyncWaitHandle.WaitOne(timeoutMs))
            {
                c.Close();
                throw new TimeoutException("Connection to " + host + ":" + port + " timed out");
            }
            c.EndConnect(ar);
            return new TcpConnection(c);
        }

        public override void SendFrame(byte[] frame)
        {
            if (closed) return;
            Interlocked.Add(ref QueuedBytes, frame.Length);
            try { outgoing.Add(frame); }
            catch (InvalidOperationException) { }
        }

        private void ReadLoop()
        {
            var header = new byte[4];
            try
            {
                while (!closed)
                {
                    ReadExact(header, 4);
                    int len = header[0] | (header[1] << 8) | (header[2] << 16) | (header[3] << 24);
                    if (len < 1 || len > MaxFrame) throw new InvalidDataException("Bad frame length " + len);
                    var body = new byte[len];
                    ReadExact(body, len);
                    Interlocked.Add(ref BytesReceived, len + 4);
                    EnqueueFrame(body, len);
                }
            }
            catch (Exception e)
            {
                Close(closed ? CloseReason : "Read: " + e.Message);
            }
        }

        private void ReadExact(byte[] buf, int count)
        {
            int read = 0;
            while (read < count)
            {
                int n = stream.Read(buf, read, count - read);
                if (n <= 0) throw new EndOfStreamException("Connection closed by remote");
                read += n;
            }
        }

        private void WriteLoop()
        {
            try
            {
                // Runs off the main thread, so the heartbeat keeps going while the game is frozen saving/loading a map.
                while (!outgoing.IsCompleted)
                {
                    if (outgoing.TryTake(out var frame, 2000))
                    {
                        stream.Write(frame, 0, frame.Length);
                        Interlocked.Add(ref BytesSent, frame.Length);
                        Interlocked.Add(ref QueuedBytes, -frame.Length);
                    }
                    else if (!outgoing.IsAddingCompleted)
                    {
                        stream.Write(KeepAliveFrame, 0, KeepAliveFrame.Length);
                    }
                }
            }
            catch (Exception e)
            {
                Close(closed ? CloseReason : "Write: " + e.Message);
            }
        }

        public override void CloseGracefully(string reason, int timeoutMs = 1500)
        {
            if (closed) return;
            CloseReason = reason;
            try { outgoing.CompleteAdding(); } catch { }
            ThreadPool.QueueUserWorkItem(_ =>
            {
                writeThread.Join(timeoutMs);
                Close(reason);
            });
        }

        public override void Close(string reason)
        {
            if (closed) return;
            closed = true;
            CloseReason = reason;
            try { outgoing.CompleteAdding(); } catch { }
            try { stream.Close(); } catch { }
            try { client.Close(); } catch { }
        }
    }

    /// <summary>Anything that produces incoming connections for a hosting session.</summary>
    public interface IConnectionListener : IDisposable
    {
        ConcurrentQueue<Connection> Accepted { get; }
        string Describe { get; }
    }

    /// <summary>Accepts TCP clients on a background thread.</summary>
    public sealed class TcpListenerHost : IConnectionListener
    {
        private readonly TcpListener listener;
        private readonly Thread thread;
        private volatile bool stopped;
        public ConcurrentQueue<Connection> Accepted { get; } = new ConcurrentQueue<Connection>();
        public int Port { get; }
        public string Describe => "TCP port " + Port;

        public TcpListenerHost(int port)
        {
            Port = port;
            listener = new TcpListener(IPAddress.Any, port);
            listener.Start();
            thread = new Thread(AcceptLoop) { IsBackground = true, Name = "BUM-accept" };
            thread.Start();
        }

        private void AcceptLoop()
        {
            while (!stopped)
            {
                try
                {
                    var c = listener.AcceptTcpClient();
                    Accepted.Enqueue(new TcpConnection(c));
                }
                catch (Exception)
                {
                    if (stopped) return;
                    Thread.Sleep(100);
                }
            }
        }

        public void Dispose()
        {
            stopped = true;
            try { listener.Stop(); } catch { }
        }
    }
}
