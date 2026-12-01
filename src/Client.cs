// Chat 7 - cliente de red
using System;
using System.Collections.Generic;
using System.Net.Sockets;

namespace D7
{
    public class Member
    {
        public int Id, Voice;
        public string Nick;
        public bool Muted, Deaf, Streaming;
        public DateTime LastAudio = DateTime.MinValue;
        public bool Speaking { get { return (DateTime.UtcNow - LastAudio).TotalMilliseconds < 350; } }
    }

    public class ChatClient
    {
        Conn conn;
        public int MyId;
        public string ServerName, Host;
        public int Port;
        public bool IsHost;
        public List<Room> Rooms = new List<Room>();
        public readonly Dictionary<int, Member> Members = new Dictionary<int, Member>();

        public event Action OnWelcome, OnRooms, OnMembers, OnClosed;
        public event Action<string> OnReject;
        public event Action<Msg> OnText;
        public event Action<int, List<Msg>> OnHistory;
        public event Action<int, byte[]> OnAudio, OnFrame;
        public event Action<int> OnPong;

        public Member Me { get { lock (Members) { Member m; return Members.TryGetValue(MyId, out m) ? m : null; } } }

        public void Connect(string host, int port, string nick, string password)
        {
            Host = host; Port = port;
            System.Net.IPAddress addr = null;
            if (!System.Net.IPAddress.TryParse(host, out addr))
            {
                System.Net.IPAddress[] all;
                try { all = System.Net.Dns.GetHostAddresses(host); } catch { throw new Exception("No se encuentra \"" + host + "\"."); }
                foreach (var a in all) if (a.AddressFamily == AddressFamily.InterNetwork) { addr = a; break; }
                if (addr == null && all.Length > 0) addr = all[0];
                if (addr == null) throw new Exception("No se encuentra \"" + host + "\".");
            }
            var tcp = new TcpClient(addr.AddressFamily);
            var ar = tcp.BeginConnect(addr, port, null, null);
            if (!ar.AsyncWaitHandle.WaitOne(6000)) { tcp.Close(); throw new Exception("No responde. Revisa la IP, el puerto y que el servidor esté abierto."); }
            tcp.EndConnect(ar);
            conn = new Conn(tcp);
            conn.OnPacket += Handle;
            conn.OnClosed += () => { var h = OnClosed; if (h != null) h(); };
            conn.Start();
            conn.Send(new PacketWriter(Pk.Hello).Int(Pk.Version).Str(nick).Str(password).Build());
        }

        public void Close() { if (conn != null) conn.Close(); }

        void Handle(PacketReader p)
        {
            switch (p.Type)
            {
                case Pk.Welcome:
                    {
                        MyId = p.Int(); ServerName = p.Str(); IsHost = p.Bool();
                        Rooms = ReadRooms(p);
                        int n = p.Int();
                        lock (Members)
                        {
                            Members.Clear();
                            for (int i = 0; i < n; i++)
                            {
                                var m = new Member { Id = p.Int(), Nick = p.Str(), Voice = p.Int(), Muted = p.Bool(), Deaf = p.Bool(), Streaming = p.Bool() };
                                Members[m.Id] = m;
                            }
                        }
                        Raise(OnWelcome);
                        break;
                    }
                case Pk.Reject: { var h = OnReject; if (h != null) h(p.Str()); break; }
                case Pk.RoomList: Rooms = ReadRooms(p); Raise(OnRooms); break;
                case Pk.TextMsg:
                    {
                        var m = new Msg { Room = p.Int(), Id = p.Int(), Author = p.Str(), Time = p.Long(), Text = p.Str() };
                        var h = OnText; if (h != null) h(m);
                        break;
                    }
                case Pk.HistoryData:
                    {
                        int room = p.Int(), n = p.Int();
                        var list = new List<Msg>(n);
                        for (int i = 0; i < n; i++) list.Add(new Msg { Room = room, Id = p.Int(), Author = p.Str(), Time = p.Long(), Text = p.Str() });
                        var h = OnHistory; if (h != null) h(room, list);
                        break;
                    }
                case Pk.UserJoined:
                    {
                        var m = new Member { Id = p.Int(), Nick = p.Str() };
                        lock (Members) Members[m.Id] = m;
                        Raise(OnMembers);
                        break;
                    }
                case Pk.UserLeft: lock (Members) Members.Remove(p.Int()); Raise(OnMembers); break;
                case Pk.VoiceUpdate:
                    {
                        int id = p.Int();
                        lock (Members)
                        {
                            Member m;
                            if (!Members.TryGetValue(id, out m)) Members[id] = m = new Member { Id = id, Nick = "?" };
                            m.Voice = p.Int(); m.Muted = p.Bool(); m.Deaf = p.Bool(); m.Streaming = p.Bool();
                        }
                        Raise(OnMembers);
                        break;
                    }
                case Pk.AudioData:
                    {
                        int id = p.Int(); var data = p.Bytes();
                        lock (Members) { Member m; if (Members.TryGetValue(id, out m)) m.LastAudio = DateTime.UtcNow; }
                        var h = OnAudio; if (h != null) h(id, data);
                        break;
                    }
                case Pk.FrameData: { int id = p.Int(); var data = p.Bytes(); var h = OnFrame; if (h != null) h(id, data); break; }
                case Pk.Pong: { long t = p.Long(); var h = OnPong; if (h != null) h((int)((DateTime.UtcNow.Ticks - t) / 10000)); break; }
            }
        }

        static List<Room> ReadRooms(PacketReader p)
        {
            int n = p.Int();
            var list = new List<Room>(n);
            for (int i = 0; i < n; i++) list.Add(new Room { Id = p.Int(), Name = p.Str(), Voice = p.Bool() });
            return list;
        }

        static void Raise(Action a) { if (a != null) a(); }

        // ---------------- envío ----------------
        void S(byte[] b) { if (conn != null) conn.Send(b); }
        public void SendText(int room, string text) { S(new PacketWriter(Pk.Text).Int(room).Str(text).Build()); }
        public void RequestHistory(int room) { S(new PacketWriter(Pk.History).Int(room).Build()); }
        public void JoinVoice(int room) { S(new PacketWriter(Pk.JoinVoice).Int(room).Build()); }
        public void LeaveVoice() { S(new PacketWriter(Pk.LeaveVoice).Build()); }
        public void SetVoiceState(bool muted, bool deaf) { S(new PacketWriter(Pk.VoiceState).Bool(muted).Bool(deaf).Build()); }
        public void SendAudio(byte[] data) { if (conn != null) conn.SendAudio(new PacketWriter(Pk.Audio).Bytes(data).Build()); }
        public void StreamStart() { S(new PacketWriter(Pk.StreamStart).Build()); }
        public void StreamStop() { S(new PacketWriter(Pk.StreamStop).Build()); }
        public void SendFrame(byte[] jpeg) { if (conn != null) conn.SendVideo(new PacketWriter(Pk.Frame).Bytes(jpeg).Build()); }
        public void Watch(int user) { S(new PacketWriter(Pk.Watch).Int(user).Build()); }
        public void Unwatch(int user) { S(new PacketWriter(Pk.Unwatch).Int(user).Build()); }
        public void Ping() { S(new PacketWriter(Pk.Ping).Long(DateTime.UtcNow.Ticks).Build()); }
        public void AddRoom(string name, bool voice) { S(new PacketWriter(Pk.AddRoom).Str(name).Bool(voice).Build()); }
        public void DelRoom(int id) { S(new PacketWriter(Pk.DelRoom).Int(id).Build()); }
    }
}
