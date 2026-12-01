// Chat 7 - servidor (funciona dentro del programa de quien lo crea)
using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;

namespace D7
{
    public class Server
    {
        class User
        {
            public int Id; public string Nick; public Conn C; public bool Authed, IsHost;
            public int Voice; public bool Muted, Deaf, Streaming;
            public HashSet<int> Watching = new HashSet<int>();
        }

        public readonly string Name, Password;
        public readonly int Port;
        TcpListener listener;
        readonly object lk = new object();
        readonly List<Room> rooms = new List<Room>();
        readonly Dictionary<int, User> users = new Dictionary<int, User>();
        readonly Dictionary<int, List<Msg>> history = new Dictionary<int, List<Msg>>();
        int nextUser = 1, nextRoom = 1, nextMsg = 1;
        volatile bool running;
        readonly string dir, roomsFile, logFile;

        public Server(string name, int port, string password) : this(name, port, password, null) { }

        public Server(string name, int port, string password, string dataDir)
        {
            Name = string.IsNullOrWhiteSpace(name) ? "Mi servidor" : name.Trim();
            Port = port;
            Password = password ?? "";
            dir = dataDir ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Chat7", "servidor");
            roomsFile = Path.Combine(dir, "canales.txt");
            logFile = Path.Combine(dir, "historial.txt");
        }

        public void Start()
        {
            Directory.CreateDirectory(dir);
            LoadRooms();
            LoadHistory();
            listener = new TcpListener(IPAddress.IPv6Any, Port);
            try { listener.Server.DualMode = true; } catch { listener = new TcpListener(IPAddress.Any, Port); }
            listener.Start();
            running = true;
            new Thread(AcceptLoop) { IsBackground = true, Name = "server-accept" }.Start();
        }

        public void Stop()
        {
            running = false;
            try { listener.Stop(); } catch { }
            List<User> all;
            lock (lk) all = new List<User>(users.Values);
            foreach (var u in all) u.C.Close();
        }

        void AcceptLoop()
        {
            while (running)
            {
                TcpClient t;
                try { t = listener.AcceptTcpClient(); } catch { if (!running) return; continue; }
                var u = new User();
                var c = new Conn(t);
                u.C = c;
                lock (lk) { u.Id = nextUser++; }
                c.OnPacket += p => { try { Handle(u, p); } catch { u.C.Close(); } };
                c.OnClosed += () => Drop(u);
                c.Start();
                // si no se identifica en 10 s, fuera
                var timer = new Timer(_ => { if (!u.Authed) u.C.Close(); }, null, 10000, Timeout.Infinite);
                c.Tag = timer;
            }
        }

        // ---------------- paquetes ----------------
        void Handle(User u, PacketReader p)
        {
            if (!u.Authed && p.Type != Pk.Hello) return;
            switch (p.Type)
            {
                case Pk.Hello: Hello(u, p); break;
                case Pk.Text: Text(u, p.Int(), p.Str()); break;
                case Pk.History: SendHistory(u, p.Int()); break;
                case Pk.JoinVoice:
                    {
                        int id = p.Int();
                        lock (lk)
                        {
                            var r = FindRoom(id);
                            if (r == null || !r.Voice) return;
                            if (u.Voice != id) { u.Voice = id; u.Streaming = false; }
                            BroadcastVoice(u);
                        }
                        break;
                    }
                case Pk.LeaveVoice: lock (lk) { u.Voice = 0; u.Streaming = false; BroadcastVoice(u); } break;
                case Pk.VoiceState: lock (lk) { u.Muted = p.Bool(); u.Deaf = p.Bool(); BroadcastVoice(u); } break;
                case Pk.Audio:
                    {
                        var data = p.Bytes();
                        lock (lk)
                        {
                            if (u.Voice == 0 || u.Muted) return;
                            var pkt = new PacketWriter(Pk.AudioData).Int(u.Id).Bytes(data).Build();
                            foreach (var o in users.Values)
                                if (o != u && o.Authed && o.Voice == u.Voice && !o.Deaf) o.C.SendAudio(pkt);
                        }
                        break;
                    }
                case Pk.StreamStart: lock (lk) { if (u.Voice != 0) { u.Streaming = true; BroadcastVoice(u); } } break;
                case Pk.StreamStop: lock (lk) { StopStream(u); } break;
                case Pk.Frame:
                    {
                        var data = p.Bytes();
                        lock (lk)
                        {
                            if (!u.Streaming) return;
                            byte[] pkt = null;
                            foreach (var o in users.Values)
                                if (o != u && o.Authed && o.Watching.Contains(u.Id))
                                {
                                    if (pkt == null) pkt = new PacketWriter(Pk.FrameData).Int(u.Id).Bytes(data).Build();
                                    o.C.SendVideo(pkt);
                                }
                        }
                        break;
                    }
                case Pk.Watch: lock (lk) u.Watching.Add(p.Int()); break;
                case Pk.Unwatch: lock (lk) u.Watching.Remove(p.Int()); break;
                case Pk.Ping: u.C.Send(new PacketWriter(Pk.Pong).Long(p.Long()).Build()); break;
                case Pk.AddRoom:
                    {
                        string name = Clean(p.Str(), 40); bool voice = p.Bool();
                        if (!u.IsHost || name.Length == 0) return;
                        lock (lk) { rooms.Add(new Room { Id = nextRoom++, Name = name, Voice = voice }); SaveRooms(); Broadcast(RoomPacket()); }
                        break;
                    }
                case Pk.DelRoom:
                    {
                        int id = p.Int();
                        if (!u.IsHost) return;
                        lock (lk)
                        {
                            var r = FindRoom(id); if (r == null) return;
                            rooms.Remove(r);
                            foreach (var o in users.Values) if (o.Voice == id) { o.Voice = 0; o.Streaming = false; BroadcastVoice(o); }
                            SaveRooms();
                            Broadcast(RoomPacket());
                        }
                        break;
                    }
            }
        }

        void Hello(User u, PacketReader p)
        {
            int ver = p.Int(); string nick = Clean(p.Str(), 32); string pass = p.Str();
            if (ver != Pk.Version) { Reject(u, "Versión distinta. Usad todos el mismo Chat 7."); return; }
            if (Password.Length > 0 && pass != Password) { Reject(u, "Contraseña incorrecta."); return; }
            if (nick.Length == 0) nick = "Invitado";
            lock (lk)
            {
                if (u.Authed) return;
                string baseNick = nick; int n = 2;
                while (NickTaken(nick)) nick = baseNick + " (" + (n++) + ")";
                u.Nick = nick;
                u.IsHost = u.C.IsLoopback;
                u.Authed = true;
                users[u.Id] = u;

                var w = new PacketWriter(Pk.Welcome).Int(u.Id).Str(Name).Bool(u.IsHost).Int(rooms.Count);
                foreach (var r in rooms) w.Int(r.Id).Str(r.Name).Bool(r.Voice);
                var list = new List<User>();
                foreach (var o in users.Values) if (o.Authed) list.Add(o);
                w.Int(list.Count);
                foreach (var o in list) w.Int(o.Id).Str(o.Nick).Int(o.Voice).Bool(o.Muted).Bool(o.Deaf).Bool(o.Streaming);
                u.C.Send(w.Build());

                var joined = new PacketWriter(Pk.UserJoined).Int(u.Id).Str(u.Nick).Build();
                foreach (var o in users.Values) if (o != u && o.Authed) o.C.Send(joined);
            }
        }

        void Reject(User u, string why)
        {
            u.C.Send(new PacketWriter(Pk.Reject).Str(why).Build());
            new Timer(_ => u.C.Close(), null, 500, Timeout.Infinite);
        }

        void Text(User u, int room, string text)
        {
            text = (text ?? "").Trim();
            if (text.Length == 0) return;
            if (text.Length > 2000) text = text.Substring(0, 2000);
            lock (lk)
            {
                var r = FindRoom(room);
                if (r == null || r.Voice) return;
                var m = new Msg { Id = nextMsg++, Room = room, Author = u.Nick, Text = text, Time = DateTime.UtcNow.Ticks };
                AddHistory(m);
                AppendLog(m);
                Broadcast(new PacketWriter(Pk.TextMsg).Int(m.Room).Int(m.Id).Str(m.Author).Long(m.Time).Str(m.Text).Build());
            }
        }

        void SendHistory(User u, int room)
        {
            lock (lk)
            {
                List<Msg> list;
                if (!history.TryGetValue(room, out list)) list = new List<Msg>();
                int start = Math.Max(0, list.Count - 100);
                var w = new PacketWriter(Pk.HistoryData).Int(room).Int(list.Count - start);
                for (int i = start; i < list.Count; i++) { var m = list[i]; w.Int(m.Id).Str(m.Author).Long(m.Time).Str(m.Text); }
                u.C.Send(w.Build());
            }
        }

        void Drop(User u)
        {
            var timer = u.C.Tag as Timer;
            if (timer != null) timer.Dispose();
            lock (lk)
            {
                if (!users.Remove(u.Id) || !u.Authed) return;
                foreach (var o in users.Values) o.Watching.Remove(u.Id);
                Broadcast(new PacketWriter(Pk.UserLeft).Int(u.Id).Build());
            }
        }

        // ---------------- utilidades ----------------
        void StopStream(User u) { if (u.Streaming) { u.Streaming = false; BroadcastVoice(u); } }

        void BroadcastVoice(User u)
        {
            Broadcast(new PacketWriter(Pk.VoiceUpdate).Int(u.Id).Int(u.Voice).Bool(u.Muted).Bool(u.Deaf).Bool(u.Streaming).Build());
        }

        void Broadcast(byte[] pkt) { foreach (var o in users.Values) if (o.Authed) o.C.Send(pkt); }

        byte[] RoomPacket()
        {
            var w = new PacketWriter(Pk.RoomList).Int(rooms.Count);
            foreach (var r in rooms) w.Int(r.Id).Str(r.Name).Bool(r.Voice);
            return w.Build();
        }

        Room FindRoom(int id) { foreach (var r in rooms) if (r.Id == id) return r; return null; }
        bool NickTaken(string n) { foreach (var o in users.Values) if (o.Authed && string.Equals(o.Nick, n, StringComparison.OrdinalIgnoreCase)) return true; return false; }
        static string Clean(string s, int max)
        {
            s = (s ?? "").Replace("\r", " ").Replace("\n", " ").Replace("\t", " ").Trim();
            return s.Length > max ? s.Substring(0, max) : s;
        }

        void AddHistory(Msg m)
        {
            List<Msg> list;
            if (!history.TryGetValue(m.Room, out list)) history[m.Room] = list = new List<Msg>();
            list.Add(m);
            if (list.Count > 400) list.RemoveRange(0, 100);
        }

        // ---------------- disco ----------------
        void LoadRooms()
        {
            try
            {
                foreach (var line in File.ReadAllLines(roomsFile, Encoding.UTF8))
                {
                    var parts = line.Split('\t');
                    if (parts.Length < 3) continue;
                    var r = new Room { Id = int.Parse(parts[0]), Voice = parts[1] == "voz", Name = parts[2] };
                    rooms.Add(r);
                    nextRoom = Math.Max(nextRoom, r.Id + 1);
                }
            }
            catch { }
            if (rooms.Count == 0)
            {
                rooms.Add(new Room { Id = nextRoom++, Name = "general" });
                rooms.Add(new Room { Id = nextRoom++, Name = "memes" });
                rooms.Add(new Room { Id = nextRoom++, Name = "Sala 1", Voice = true });
                rooms.Add(new Room { Id = nextRoom++, Name = "Sala 2", Voice = true });
                SaveRooms();
            }
        }

        void SaveRooms()
        {
            var lines = new List<string>();
            foreach (var r in rooms) lines.Add(r.Id + "\t" + (r.Voice ? "voz" : "texto") + "\t" + r.Name);
            try { File.WriteAllLines(roomsFile, lines.ToArray(), Encoding.UTF8); } catch { }
        }

        void LoadHistory()
        {
            try
            {
                foreach (var line in File.ReadAllLines(logFile, Encoding.UTF8))
                {
                    var p = line.Split('\t');
                    if (p.Length < 5) continue;
                    var m = new Msg { Id = int.Parse(p[0]), Room = int.Parse(p[1]), Time = long.Parse(p[2]), Author = p[3], Text = Unesc(p[4]) };
                    AddHistory(m);
                    nextMsg = Math.Max(nextMsg, m.Id + 1);
                }
                // compactar el archivo si creció mucho
                if (new FileInfo(logFile).Length > 2 << 20)
                {
                    var lines = new List<string>();
                    foreach (var l in history.Values) foreach (var m in l) lines.Add(LogLine(m));
                    File.WriteAllLines(logFile, lines.ToArray(), Encoding.UTF8);
                }
            }
            catch { }
        }

        void AppendLog(Msg m) { try { File.AppendAllText(logFile, LogLine(m) + "\n", Encoding.UTF8); } catch { } }
        static string LogLine(Msg m) { return m.Id + "\t" + m.Room + "\t" + m.Time + "\t" + m.Author + "\t" + Esc(m.Text); }
        static string Esc(string s) { return s.Replace("\\", "\\\\").Replace("\t", "\\t").Replace("\n", "\\n").Replace("\r", ""); }
        static string Unesc(string s)
        {
            var sb = new StringBuilder();
            for (int i = 0; i < s.Length; i++)
            {
                if (s[i] == '\\' && i + 1 < s.Length) { char c = s[++i]; sb.Append(c == 'n' ? '\n' : c == 't' ? '\t' : c); }
                else sb.Append(s[i]);
            }
            return sb.ToString();
        }
    }
}
