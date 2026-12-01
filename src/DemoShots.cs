// Modo de prueba: servidor local + 2 usuarios reales por red; guarda capturas de pantalla.
using System;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Threading;
using System.Windows.Forms;

namespace D7
{
    static class DemoShots
    {
        public static void Run(string prefix)
        {
            string dir = Path.Combine(Path.GetTempPath(), "chat7-prueba-" + Environment.TickCount);
            var srv = new Server("Servidor de prueba", 47777, "", dir);
            srv.Start();

            var a = Connect("Tú");
            var b = Connect("Marcos");
            int voiceRoom = 0, textRoom = 0;
            foreach (var r in a.Rooms) { if (r.Voice && voiceRoom == 0) voiceRoom = r.Id; if (!r.Voice && textRoom == 0) textRoom = r.Id; }

            b.SendText(textRoom, "buenas!! alguien para unas partidas?");
            b.SendText(textRoom, "estoy en la Sala 1, venid");
            a.SendText(textRoom, "voy, mira qué ligero va esto");
            b.SendText(textRoom, "@Tú pues transmito para que lo veas");
            Thread.Sleep(300);
            b.JoinVoice(voiceRoom);
            b.SetVoiceState(false, false);
            b.StreamStart();

            // Marcos "habla" (ruido muy bajo) y transmite fotogramas generados
            bool run = true;
            var enc = new Adpcm();
            var rnd = new Random();
            var bot = new Thread(() =>
            {
                int n = 0;
                using (var bmp = new Bitmap(1280, 720))
                using (var g = Graphics.FromImage(bmp))
                using (var f = new Font("Segoe UI", 40f, FontStyle.Bold))
                while (run)
                {
                    var pcm = new short[Voice.Frame];
                    for (int i = 0; i < pcm.Length; i++) pcm[i] = (short)rnd.Next(-40, 40);
                    b.SendAudio(enc.Encode(pcm));
                    if (n % 3 == 0)
                    {
                        g.Clear(Color.FromArgb(30, 60, 110));
                        g.FillEllipse(Brushes.Orange, 100 + (n * 8) % 1000, 300, 120, 120);
                        g.DrawString("Directo de Marcos  #" + n / 3, f, Brushes.White, 60, 60);
                        using (var ms = new MemoryStream()) { bmp.Save(ms, ImageFormat.Jpeg); b.SendFrame(ms.ToArray()); }
                    }
                    n++;
                    Thread.Sleep(40);
                }
            }) { IsBackground = true };
            bot.Start();

            Cfg.Width = Theme.S(960); Cfg.Height = Theme.S(620); Cfg.X = 30; Cfg.Y = 30; Cfg.Maximized = false;
            var main = new MainForm(a, srv);
            main.Shown += (s, e) =>
            {
                Step(800, () => main.DemoJoin(voiceRoom), () =>
                Step(1500, () => { Shot(main, prefix + "-principal.png"); main.DemoWatch(b.MyId); }, () =>
                Step(2500, () =>
                {
                    var v = main.DemoViewer(b.MyId);
                    if (v != null) { v.Location = new Point(main.Left + Theme.S(300), main.Top + Theme.S(180)); v.Size = new Size(Theme.S(640), Theme.S(400)); }
                }, () =>
                Step(1500, () =>
                {
                    var v = main.DemoViewer(b.MyId);
                    if (v != null) Shot(v, prefix + "-directo.png");
                    run = false;
                    File.WriteAllText(prefix + "-ram.txt", "RAM: " + (System.Diagnostics.Process.GetCurrentProcess().WorkingSet64 >> 20) + " MB\nMiembros: " + a.Members.Count);
                }, () =>
                Step(300, () =>
                {
                    var dlg = new HostForm();
                    dlg.StartPosition = FormStartPosition.Manual; dlg.Location = new Point(main.Left + 60, main.Top + 60);
                    dlg.Shown += (s2, e2) => Step(600, () => { Shot(dlg, prefix + "-crear.png"); dlg.Close(); }, null);
                    dlg.ShowDialog(main);
                    var set = new SettingsForm(main, () => 0.5f);
                    set.StartPosition = FormStartPosition.Manual; set.Location = new Point(main.Left + 60, main.Top + 20);
                    set.Shown += (s2, e2) => Step(600, () => { Shot(set, prefix + "-config.png"); set.Close(); }, null);
                    set.ShowDialog(main);
                    main.DemoQuit();
                }, null)))));
            };
            Application.Run(main);
            b.Close();
            srv.Stop();
            try { Directory.Delete(dir, true); } catch { }
        }

        static ChatClient Connect(string nick)
        {
            var c = new ChatClient();
            var ok = new ManualResetEvent(false);
            c.OnWelcome += () => ok.Set();
            c.Connect("127.0.0.1", 47777, nick, "");
            if (!ok.WaitOne(5000)) throw new Exception("sin Welcome para " + nick);
            return c;
        }

        static void Step(int ms, Action a, Action next)
        {
            var t = new System.Windows.Forms.Timer { Interval = ms };
            t.Tick += (s, e) => { t.Stop(); t.Dispose(); a(); if (next != null) next(); };
            t.Start();
        }

        static void Shot(Form f, string path)
        {
            f.Activate(); f.Refresh(); Application.DoEvents();
            var b = f.Bounds;
            using (var bmp = new Bitmap(b.Width, b.Height))
            {
                using (var g = Graphics.FromImage(bmp)) g.CopyFromScreen(b.Location, Point.Empty, b.Size);
                bmp.Save(path, ImageFormat.Png);
            }
        }
    }
}
