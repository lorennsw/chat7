// Chat 7 - protocolo de red (paquetes binarios sobre TCP)
using System;
using System.Collections.Generic;
using System.IO;
using System.Net.Sockets;
using System.Text;
using System.Threading;

namespace D7
{
    static class Pk
    {
        public const int Version = 1;
        // cliente -> servidor
        public const byte Hello = 1, Text = 2, JoinVoice = 3, LeaveVoice = 4, Audio = 5, VoiceState = 6,
                          StreamStart = 7, StreamStop = 8, Frame = 9, Watch = 10, Unwatch = 11, History = 12,
                          Ping = 13, AddRoom = 14, DelRoom = 15;
        // servidor -> cliente
        public const byte Welcome = 101, Reject = 102, TextMsg = 103, HistoryData = 104, UserJoined = 105,
                          UserLeft = 106, VoiceUpdate = 107, AudioData = 108, FrameData = 109, RoomList = 110,
                          Pong = 112;
    }

    public class Room { public int Id; public string Name; public bool Voice; }
    public class Msg { public int Id, Room; public string Author, Text; public long Time; }

    public class PacketWriter
    {
        readonly MemoryStream ms = new MemoryStream();
        readonly BinaryWriter w;
        public PacketWriter(byte type) { w = new BinaryWriter(ms, Encoding.UTF8); w.Write(0); w.Write(type); }
        public PacketWriter Str(string s) { w.Write(s ?? ""); return this; }
        public PacketWriter Int(int v) { w.Write(v); return this; }
        public PacketWriter Long(long v) { w.Write(v); return this; }
        public PacketWriter Bool(bool v) { w.Write(v); return this; }
        public PacketWriter Bytes(byte[] b) { w.Write(b.Length); w.Write(b); return this; }
        public byte[] Build()
        {
            w.Flush();
            var b = ms.ToArray();
            var len = BitConverter.GetBytes(b.Length - 4);
            Buffer.BlockCopy(len, 0, b, 0, 4);
            return b;
        }
    }

    public class PacketReader
    {
        readonly BinaryReader r;
        public readonly byte Type;
        public PacketReader(byte[] data) { r = new BinaryReader(new MemoryStream(data), Encoding.UTF8); Type = r.ReadByte(); }
        public string Str() { return r.ReadString(); }
        public int Int() { return r.ReadInt32(); }
        public long Long() { return r.ReadInt64(); }
        public bool Bool() { return r.ReadBoolean(); }
        public byte[] Bytes() { int n = r.ReadInt32(); if (n < 0 || n > 8 << 20) throw new IOException("paquete inválido"); return r.ReadBytes(n); }
    }

    // Conexión con dos colas: la prioritaria (texto, voz, control) siempre sale antes que el vídeo.
    // Si la red no da abasto, se tiran fotogramas de vídeo viejos en vez de acumular retraso.
    public class Conn
    {
        readonly TcpClient tcp;
        readonly NetworkStream ns;
        readonly Queue<byte[]> hi = new Queue<byte[]>(), lo = new Queue<byte[]>();
        readonly AutoResetEvent signal = new AutoResetEvent(false);
        int hiBytes;
        volatile bool closed;
        public object Tag;
        public event Action<PacketReader> OnPacket;
        public event Action OnClosed;
        public bool IsLoopback;

        public Conn(TcpClient t)
        {
            tcp = t;
            tcp.NoDelay = true;
            tcp.SendBufferSize = 256 * 1024;
            tcp.ReceiveBufferSize = 256 * 1024;
            ns = tcp.GetStream();
            try { IsLoopback = System.Net.IPAddress.IsLoopback(((System.Net.IPEndPoint)tcp.Client.RemoteEndPoint).Address); } catch { }
        }

        public void Start()
        {
            new Thread(ReadLoop) { IsBackground = true, Name = "net-read" }.Start();
            new Thread(WriteLoop) { IsBackground = true, Name = "net-write" }.Start();
        }

        public void Send(byte[] pkt) { lock (hi) { if (closed) return; hi.Enqueue(pkt); hiBytes += pkt.Length; if (hiBytes > 4 << 20) { ThreadPool.QueueUserWorkItem(_ => Close()); return; } } signal.Set(); }

        // audio: se descarta si ya hay mucho atasco (llegaría tarde de todas formas)
        public void SendAudio(byte[] pkt) { lock (hi) { if (closed || hiBytes > 64 * 1024) return; hi.Enqueue(pkt); hiBytes += pkt.Length; } signal.Set(); }

        // vídeo: solo se guardan los 2 fotogramas más recientes
        public void SendVideo(byte[] pkt) { lock (hi) { if (closed) return; lo.Enqueue(pkt); while (lo.Count > 2) lo.Dequeue(); } signal.Set(); }

        void ReadLoop()
        {
            try
            {
                var hdr = new byte[4];
                while (!closed)
                {
                    ReadExact(hdr, 4);
                    int len = BitConverter.ToInt32(hdr, 0);
                    if (len <= 0 || len > 8 << 20) break;
                    var buf = new byte[len];
                    ReadExact(buf, len);
                    var h = OnPacket;
                    if (h != null) h(new PacketReader(buf));
                }
            }
            catch { }
            Close();
        }

        void ReadExact(byte[] b, int n)
        {
            int got = 0;
            while (got < n)
            {
                int r = ns.Read(b, got, n - got);
                if (r <= 0) throw new IOException("cerrado");
                got += r;
            }
        }

        void WriteLoop()
        {
            try
            {
                while (!closed)
                {
                    signal.WaitOne(1000);
                    while (!closed)
                    {
                        byte[] p = null;
                        lock (hi)
                        {
                            if (hi.Count > 0) { p = hi.Dequeue(); hiBytes -= p.Length; }
                            else if (lo.Count > 0) p = lo.Dequeue();
                        }
                        if (p == null) break;
                        ns.Write(p, 0, p.Length);
                    }
                }
            }
            catch { }
            Close();
        }

        public void Close()
        {
            if (closed) return;
            closed = true;
            try { tcp.Close(); } catch { }
            signal.Set();
            var h = OnClosed; if (h != null) h();
        }
    }
}
