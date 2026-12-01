// Chat 7 - inicio y configuración
using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Windows.Forms;

namespace D7
{
    static class Program
    {
        [STAThread]
        static void Main(string[] args)
        {
            try { Native.SetProcessDPIAware(); } catch { }
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            Theme.Init();
            Cfg.Load();
            if (args.Length == 2 && args[0] == "--captura") { Cfg.NoSave = true; try { DemoShots.Run(args[1]); } catch (Exception ex) { File.WriteAllText(args[1] + "-error.txt", ex.ToString()); } return; }

            Server server = null;
            try
            {
                while (true)
                {
                    ChatClient client;
                    using (var dlg = new ConnectForm(server))
                    {
                        if (dlg.ShowDialog() != DialogResult.OK) break;
                        client = dlg.Client;
                        server = dlg.HostedServer;
                    }
                    var main = new MainForm(client, server);
                    Application.Run(main);
                    if (!main.BackToConnect) break;
                    if (main.StopServer && server != null) { server.Stop(); server = null; }
                }
            }
            finally
            {
                if (server != null) server.Stop();
                Cfg.Save();
            }
        }
    }

    static class Cfg
    {
        static readonly string Dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Chat7");
        static string IniPath { get { return Path.Combine(Dir, "config.ini"); } }
        static readonly Dictionary<string, string> v = new Dictionary<string, string>();

        public static string Host = "", Nick = Environment.UserName, ServerName = "Servidor de " + Environment.UserName;
        public static int Port = 7777, ServerPort = 7777;
        public static int MicDev = -1, OutDev = -1, Volume = 100, Sensitivity = 35;
        public static bool PushToTalk; public static int PttKey = (int)Keys.V;
        public static int StreamRes = 720, StreamFps = 15, StreamQuality = 60;
        public static int Width = 960, Height = 620, X = int.MinValue, Y = int.MinValue, FontSize = 9, TreeWidth = 220;
        public static bool Maximized, TopMost, NoSave;

        public static void Load()
        {
            try
            {
                foreach (var line in File.ReadAllLines(IniPath))
                {
                    int i = line.IndexOf('=');
                    if (i > 0) v[line.Substring(0, i)] = line.Substring(i + 1);
                }
            }
            catch { }
            Host = S("host", Host); Nick = S("nick", Nick); ServerName = S("servername", ServerName);
            Port = I("port", Port); ServerPort = I("serverport", ServerPort);
            MicDev = I("mic", MicDev); OutDev = I("out", OutDev); Volume = I("volume", Volume); Sensitivity = I("sens", Sensitivity);
            PushToTalk = I("ptt", 0) == 1; PttKey = I("pttkey", PttKey);
            StreamRes = I("res", StreamRes); StreamFps = I("fps", StreamFps); StreamQuality = I("quality", StreamQuality);
            Width = Math.Max(480, I("width", Width)); Height = Math.Max(320, I("height", Height));
            X = I("x", X); Y = I("y", Y); FontSize = Math.Max(7, Math.Min(16, I("font", FontSize))); TreeWidth = I("tree", TreeWidth);
            Maximized = I("max", 0) == 1; TopMost = I("top", 0) == 1;
        }

        public static void Save()
        {
            if (NoSave) return;
            try
            {
                Directory.CreateDirectory(Dir);
                File.WriteAllLines(IniPath, new[] {
                    "host=" + Host, "nick=" + Nick, "servername=" + ServerName, "port=" + Port, "serverport=" + ServerPort,
                    "mic=" + MicDev, "out=" + OutDev, "volume=" + Volume, "sens=" + Sensitivity,
                    "ptt=" + (PushToTalk ? 1 : 0), "pttkey=" + PttKey,
                    "res=" + StreamRes, "fps=" + StreamFps, "quality=" + StreamQuality,
                    "width=" + Width, "height=" + Height, "x=" + X, "y=" + Y, "font=" + FontSize, "tree=" + TreeWidth,
                    "max=" + (Maximized ? 1 : 0), "top=" + (TopMost ? 1 : 0) });
            }
            catch { }
        }

        static string S(string k, string d) { string r; return v.TryGetValue(k, out r) ? r : d; }
        static int I(string k, int d) { string r; int n; return v.TryGetValue(k, out r) && int.TryParse(r, out n) ? n : d; }
    }
}
