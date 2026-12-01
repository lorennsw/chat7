// Chat 7 - diálogos
using System;
using System.Collections.Generic;
using System.Drawing;
using System.Net;
using System.Net.Sockets;
using System.Threading;
using System.Windows.Forms;

namespace D7
{
    static class UI
    {
        public static FlowLayoutPanel Row(int h) { return new FlowLayoutPanel { Dock = DockStyle.Top, Height = Theme.S(h), WrapContents = false, ForeColor = Color.Black, Padding = new Padding(0, Theme.S(2), 0, 0) }; }
        public static Label Lbl(string t, int w) { return new Label { Text = t, Width = Theme.S(w), AutoSize = w == 0, Margin = new Padding(0, Theme.S(5), Theme.S(4), 0), ForeColor = Color.Black }; }
        public static GroupBox Group(string t, int h) { return new GroupBox { Text = t, Dock = DockStyle.Top, Height = Theme.S(h), ForeColor = Theme.Ink, Padding = new Padding(Theme.S(8), Theme.S(4), Theme.S(8), Theme.S(4)) }; }
        public static Panel Gap(int h) { return new Panel { Dock = DockStyle.Top, Height = Theme.S(h) }; }
        public static void Error(IWin32Window w, string msg) { MessageBox.Show(w, msg, "Chat 7", MessageBoxButtons.OK, MessageBoxIcon.Warning); }
        // añade de abajo arriba para que el orden visual sea el escrito
        public static void Stack(Control parent, params Control[] items) { for (int i = items.Length - 1; i >= 0; i--) parent.Controls.Add(items[i]); }
    }

    // ---------- Conectarse ----------
    public class ConnectForm : Win7Dialog
    {
        TextBox host, nick, pass; NumericUpDown port;
        public ChatClient Client;
        public Server HostedServer;

        public ConnectForm(Server existing) : base("Chat 7 - Conectar", 430, 320)
        {
            StartPosition = FormStartPosition.CenterScreen;
            ShowInTaskbar = true;
            HostedServer = existing;

            host = new TextBox { Width = Theme.S(250), Text = existing != null ? "127.0.0.1" : Cfg.Host };
            port = new NumericUpDown { Width = Theme.S(80), Minimum = 1, Maximum = 65535, Value = existing != null ? existing.Port : Cfg.Port };
            nick = new TextBox { Width = Theme.S(250), Text = Cfg.Nick, MaxLength = 32 };
            pass = new TextBox { Width = Theme.S(250), UseSystemPasswordChar = true };

            var r1 = UI.Row(30); r1.Controls.Add(UI.Lbl("Servidor (IP):", 110)); r1.Controls.Add(host);
            var r2 = UI.Row(30); r2.Controls.Add(UI.Lbl("Puerto:", 110)); r2.Controls.Add(port);
            var r3 = UI.Row(30); r3.Controls.Add(UI.Lbl("Tu apodo:", 110)); r3.Controls.Add(nick);
            var r4 = UI.Row(30); r4.Controls.Add(UI.Lbl("Contraseña:", 110)); r4.Controls.Add(pass);
            var hint = new Label
            {
                Dock = DockStyle.Top, Height = Theme.S(40), ForeColor = Theme.Muted,
                Text = existing != null ? "Tu servidor sigue abierto en este PC." : "¿Eres tú quien aloja el servidor? Pulsa «Crear servidor…». La contraseña solo hace falta si el servidor tiene una."
            };
            UI.Stack(Body, Instruction("Conectarse a un servidor"), r1, r2, r3, r4, UI.Gap(4), hint);

            var create = new Win7Button { Text = "Crear servidor…", Dock = DockStyle.Left, Width = Theme.S(120), Enabled = existing == null };
            create.Click += (s, e) => CreateServer();
            Foot.Controls.Add(create);
            AddButton("Salir", DialogResult.Cancel, false);
            var ok = AddButton("Conectar", DialogResult.None, true);
            ok.Click += (s, e) =>
            {
                if (Connect(host.Text.Trim(), (int)port.Value, pass.Text))
                {
                    Cfg.Host = host.Text.Trim(); Cfg.Port = (int)port.Value; Cfg.Save();
                    DialogResult = DialogResult.OK;
                }
            };
        }

        protected override void OnShown(EventArgs e) { base.OnShown(e); (host.Text.Length == 0 ? host : nick).Focus(); }

        bool Connect(string h, int p, string password)
        {
            if (h.Length == 0) { UI.Error(this, "Escribe la IP del servidor."); return false; }
            Cfg.Nick = nick.Text.Trim().Length > 0 ? nick.Text.Trim() : "Invitado";
            var c = new ChatClient();
            var done = new ManualResetEvent(false);
            string reject = null;
            c.OnWelcome += () => done.Set();
            c.OnReject += r => { reject = r; done.Set(); };
            c.OnClosed += () => done.Set();
            Cursor = Cursors.WaitCursor;
            try
            {
                c.Connect(h, p, Cfg.Nick, password);
                if (!done.WaitOne(8000)) { c.Close(); UI.Error(this, "El servidor no contesta."); return false; }
                if (reject != null) { c.Close(); UI.Error(this, reject); return false; }
                if (c.MyId == 0) { UI.Error(this, "Se cerró la conexión."); return false; }
                Client = c;
                return true;
            }
            catch (Exception ex) { UI.Error(this, "No se pudo conectar: " + ex.Message); return false; }
            finally { Cursor = Cursors.Default; }
        }

        void CreateServer()
        {
            using (var dlg = new HostForm())
            {
                if (dlg.ShowDialog(this) != DialogResult.OK) return;
                HostedServer = dlg.Server;
                host.Text = "127.0.0.1";
                port.Value = dlg.Server.Port;
                pass.Text = dlg.Server.Password;
                if (Connect("127.0.0.1", dlg.Server.Port, dlg.Server.Password)) DialogResult = DialogResult.OK;
            }
        }
    }

    // ---------- Crear servidor ----------
    public class HostForm : Win7Dialog
    {
        TextBox name, pass; NumericUpDown port; Label pubIp;
        public Server Server;

        public HostForm() : base("Crear servidor", 470, 400)
        {
            name = new TextBox { Width = Theme.S(260), Text = Cfg.ServerName, MaxLength = 40 };
            port = new NumericUpDown { Width = Theme.S(80), Minimum = 1024, Maximum = 65535, Value = Cfg.ServerPort };
            pass = new TextBox { Width = Theme.S(260) };
            var r1 = UI.Row(30); r1.Controls.Add(UI.Lbl("Nombre:", 100)); r1.Controls.Add(name);
            var r2 = UI.Row(30); r2.Controls.Add(UI.Lbl("Puerto (TCP):", 100)); r2.Controls.Add(port);
            var r3 = UI.Row(30); r3.Controls.Add(UI.Lbl("Contraseña:", 100)); r3.Controls.Add(pass);
            var r3b = new Label { Dock = DockStyle.Top, Height = Theme.S(18), ForeColor = Theme.Muted, Text = "Opcional. Déjala vacía para que entre cualquiera que tenga tu IP." };

            var ips = new List<string>();
            try { foreach (var a in Dns.GetHostAddresses(Dns.GetHostName())) if (a.AddressFamily == AddressFamily.InterNetwork && !IPAddress.IsLoopback(a)) ips.Add(a.ToString()); } catch { }
            var info = new Label
            {
                Dock = DockStyle.Top, Height = Theme.S(118), ForeColor = Color.Black,
                Text = "Tus IP en este PC: " + (ips.Count > 0 ? string.Join(",  ", ips) : "(ninguna)") + "\n\n" +
                       "• Misma casa / WiFi: tus amigos usan tu IP local (192.168…).\n" +
                       "• Desde otras casas, lo fácil: instalad todos Radmin VPN o ZeroTier, uníos a la misma red y usad la IP que os da.\n" +
                       "• O abre el puerto en tu router (reenvío TCP a este PC) y dales tu IP pública.\n" +
                       "Windows te preguntará si permites la conexión: pulsa «Permitir»."
            };
            pubIp = new Label { AutoSize = true, Margin = new Padding(Theme.S(8), Theme.S(5), 0, 0), ForeColor = Color.Black };
            var link = new LinkLabel { Text = "Ver mi IP pública", AutoSize = true, Margin = new Padding(0, Theme.S(5), 0, 0), LinkColor = Color.FromArgb(0, 102, 204) };
            link.LinkClicked += (s, e) => FetchPublicIp();
            var r4 = UI.Row(28); r4.Controls.Add(link); r4.Controls.Add(pubIp);
            UI.Stack(Body, Instruction("Crear un servidor en este PC"), r1, r2, r3, r3b, UI.Gap(6), info, r4);

            AddButton("Cancelar", DialogResult.Cancel, false);
            var ok = AddButton("Crear", DialogResult.None, true);
            ok.Click += (s, e) =>
            {
                var srv = new Server(name.Text, (int)port.Value, pass.Text);
                try { srv.Start(); }
                catch (SocketException) { UI.Error(this, "El puerto " + port.Value + " ya está en uso. Prueba con otro."); return; }
                catch (Exception ex) { UI.Error(this, "No se pudo crear el servidor: " + ex.Message); return; }
                Cfg.ServerName = name.Text.Trim(); Cfg.ServerPort = (int)port.Value; Cfg.Save();
                Server = srv;
                DialogResult = DialogResult.OK;
            };
        }

        void FetchPublicIp()
        {
            pubIp.Text = "consultando…";
            ThreadPool.QueueUserWorkItem(_ =>
            {
                string r;
                try
                {
                    ServicePointManager.SecurityProtocol = (SecurityProtocolType)3072;
                    using (var wc = new WebClient()) r = wc.DownloadString("https://api.ipify.org").Trim();
                }
                catch { r = "no se pudo consultar"; }
                try { BeginInvoke(new Action(() => pubIp.Text = r)); } catch { }
            });
        }
    }

    // ---------- Ajustes ----------
    public class SettingsForm : Win7Dialog
    {
        ComboBox mic, spk, res, fps; TrackBar vol, sens, quality; RadioButton vad, ptt; Win7Button keyBtn;
        NumericUpDown w, h, font; CheckBox top;
        Panel meter; System.Windows.Forms.Timer meterTimer;
        readonly Func<float> getLevel; Mic testMic; volatile float testLevel;
        int pttKey; bool waitingKey;
        readonly Form owner;

        public SettingsForm(Form owner, Func<float> liveLevel) : base("Configuración", 470, 600)
        {
            this.owner = owner;
            getLevel = liveLevel;
            pttKey = Cfg.PttKey;

            // --- voz ---
            var gv = UI.Group("Voz", 236);
            mic = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = Theme.S(290) };
            spk = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = Theme.S(290) };
            mic.Items.Add("Predeterminado de Windows"); foreach (var n in WinMM.InputNames()) mic.Items.Add(n);
            spk.Items.Add("Predeterminado de Windows"); foreach (var n in WinMM.OutputNames()) spk.Items.Add(n);
            mic.SelectedIndex = Math.Min(mic.Items.Count - 1, Cfg.MicDev + 1);
            spk.SelectedIndex = Math.Min(spk.Items.Count - 1, Cfg.OutDev + 1);
            vol = new TrackBar { Minimum = 0, Maximum = 200, TickFrequency = 25, Value = Math.Max(0, Math.Min(200, Cfg.Volume)), Width = Theme.S(290), Height = Theme.S(30), AutoSize = false };
            vad = new RadioButton { Text = "Detectar voz automáticamente", AutoSize = true, Checked = !Cfg.PushToTalk, Margin = new Padding(0, Theme.S(4), Theme.S(10), 0) };
            ptt = new RadioButton { Text = "Pulsar para hablar:", AutoSize = true, Checked = Cfg.PushToTalk, Margin = new Padding(0, Theme.S(4), Theme.S(4), 0) };
            keyBtn = new Win7Button { Text = ((Keys)pttKey).ToString(), Width = Theme.S(80) };
            keyBtn.Click += (s, e) => { waitingKey = true; keyBtn.Text = "Pulsa…"; };
            sens = new TrackBar { Minimum = 0, Maximum = 100, TickFrequency = 10, Value = Math.Max(0, Math.Min(100, Cfg.Sensitivity)), Width = Theme.S(290), Height = Theme.S(30), AutoSize = false };
            meter = new Panel { Width = Theme.S(290), Height = Theme.S(10), Margin = new Padding(Theme.S(114), 0, 0, 0) };
            typeof(Panel).GetProperty("DoubleBuffered", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance).SetValue(meter, true, null);
            meter.Paint += PaintMeter;

            var v1 = UI.Row(30); v1.Controls.Add(UI.Lbl("Micrófono:", 110)); v1.Controls.Add(mic);
            var v2 = UI.Row(30); v2.Controls.Add(UI.Lbl("Altavoces:", 110)); v2.Controls.Add(spk);
            var v3 = UI.Row(34); v3.Controls.Add(UI.Lbl("Volumen:", 110)); v3.Controls.Add(vol);
            var v4 = UI.Row(30); v4.Controls.Add(vad); v4.Controls.Add(ptt); v4.Controls.Add(keyBtn);
            var v5 = UI.Row(34); v5.Controls.Add(UI.Lbl("Sensibilidad:", 110)); v5.Controls.Add(sens);
            var v6 = UI.Row(16); v6.Controls.Add(meter);
            var v7 = new Label { Dock = DockStyle.Top, Height = Theme.S(18), ForeColor = Theme.Muted, Text = "Habla: si la barra pasa la raya, se te oye. Usa cascos para evitar eco." };
            UI.Stack(gv, v1, v2, v3, v4, v5, v6, v7);

            // --- transmitir ---
            var gs = UI.Group("Transmitir pantalla", 104);
            res = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = Theme.S(110) };
            res.Items.AddRange(new object[] { "480p", "720p", "1080p", "Original" });
            res.SelectedIndex = Cfg.StreamRes <= 480 ? 0 : Cfg.StreamRes <= 720 ? 1 : Cfg.StreamRes <= 1080 ? 2 : 3;
            fps = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = Theme.S(70) };
            fps.Items.AddRange(new object[] { "5", "10", "15", "30", "60" });
            fps.SelectedItem = Cfg.StreamFps.ToString(); if (fps.SelectedIndex < 0) fps.SelectedIndex = 2;
            quality = new TrackBar { Minimum = 20, Maximum = 90, TickFrequency = 10, Value = Math.Max(20, Math.Min(90, Cfg.StreamQuality)), Width = Theme.S(290), Height = Theme.S(30), AutoSize = false };
            var s1 = UI.Row(30); s1.Controls.Add(UI.Lbl("Resolución:", 110)); s1.Controls.Add(res); s1.Controls.Add(UI.Lbl("   FPS:", 0)); s1.Controls.Add(fps);
            var s2 = UI.Row(34); s2.Controls.Add(UI.Lbl("Calidad:", 110)); s2.Controls.Add(quality);
            UI.Stack(gs, s1, s2);

            // --- ventana ---
            var gw = UI.Group("Ventana", 128);
            w = new NumericUpDown { Minimum = 480, Maximum = 7680, Increment = 10, Width = Theme.S(70), Value = Math.Max(480, Math.Min(7680, owner.Width)) };
            h = new NumericUpDown { Minimum = 320, Maximum = 4320, Increment = 10, Width = Theme.S(70), Value = Math.Max(320, Math.Min(4320, owner.Height)) };
            var apply = new Win7Button { Text = "Aplicar", Width = Theme.S(70) };
            apply.Click += (s, e) => ApplySize(false);
            var w1 = UI.Row(30); w1.Controls.Add(UI.Lbl("Ancho:", 50)); w1.Controls.Add(w); w1.Controls.Add(UI.Lbl("  Alto:", 0)); w1.Controls.Add(h); w1.Controls.Add(apply);
            var w2 = UI.Row(30);
            foreach (var p in new[] { "Mini:600x400", "Pequeño:780x520", "Mediano:960x620", "Grande:1240x800" })
            {
                var parts = p.Split(':'); var d = parts[1].Split('x');
                int pw = int.Parse(d[0]), ph = int.Parse(d[1]);
                var b = new Win7Button { Text = parts[0], Width = Theme.S(80) };
                b.Click += (s, e) => { w.Value = Math.Min(w.Maximum, Theme.S(pw)); h.Value = Math.Min(h.Maximum, Theme.S(ph)); ApplySize(true); };
                w2.Controls.Add(b);
            }
            font = new NumericUpDown { Minimum = 7, Maximum = 16, Width = Theme.S(50), Value = Cfg.FontSize };
            top = new CheckBox { Text = "Siempre visible", AutoSize = true, Checked = Cfg.TopMost, Margin = new Padding(Theme.S(16), Theme.S(4), 0, 0) };
            var w3 = UI.Row(30); w3.Controls.Add(UI.Lbl("Letra del chat:", 0)); w3.Controls.Add(font); w3.Controls.Add(top);
            UI.Stack(gw, w1, w2, w3);

            UI.Stack(Body, gv, UI.Gap(6), gs, UI.Gap(6), gw);

            AddButton("Cancelar", DialogResult.Cancel, false);
            var ok = AddButton("Aceptar", DialogResult.OK, true);
            ok.Click += (s, e) => Save();

            if (getLevel == null) { testMic = new Mic(); testMic.OnFrame += pcm => testLevel = Voice.Level(pcm); testMic.Start(Cfg.MicDev); }
            meterTimer = new System.Windows.Forms.Timer { Interval = 60 };
            meterTimer.Tick += (s, e) => meter.Invalidate();
            meterTimer.Start();
        }

        float Level() { return getLevel != null ? getLevel() : testLevel; }

        void PaintMeter(object sender, PaintEventArgs e)
        {
            var g = e.Graphics;
            var r = meter.ClientRectangle;
            g.FillRectangle(Brushes.White, r);
            float lv = Level();
            int lw = (int)(r.Width * lv);
            bool over = lv * 100 >= sens.Value;
            Theme.Vertical(g, new Rectangle(0, 0, lw, r.Height), over ? Color.FromArgb(120, 220, 120) : Color.FromArgb(200, 200, 200), over ? Color.FromArgb(40, 160, 40) : Color.FromArgb(160, 160, 160));
            int tx = r.Width * sens.Value / 100;
            g.FillRectangle(Brushes.Red, tx - 1, 0, 2, r.Height);
            g.DrawRectangle(Pens.Gray, 0, 0, r.Width - 1, r.Height - 1);
        }

        protected override bool ProcessCmdKey(ref System.Windows.Forms.Message msg, Keys keyData)
        {
            if (waitingKey)
            {
                var k = keyData & Keys.KeyCode;
                if (k != Keys.Escape) { pttKey = (int)k; }
                keyBtn.Text = ((Keys)pttKey).ToString();
                waitingKey = false;
                ptt.Checked = true;
                return true;
            }
            return base.ProcessCmdKey(ref msg, keyData);
        }

        void ApplySize(bool center)
        {
            if (owner.WindowState == FormWindowState.Maximized) owner.WindowState = FormWindowState.Normal;
            owner.Size = new Size((int)w.Value, (int)h.Value);
            if (center)
            {
                var wa = System.Windows.Forms.Screen.FromControl(owner).WorkingArea;
                owner.Location = new Point(wa.X + (wa.Width - owner.Width) / 2, wa.Y + (wa.Height - owner.Height) / 2);
            }
        }

        void Save()
        {
            Cfg.MicDev = mic.SelectedIndex - 1;
            Cfg.OutDev = spk.SelectedIndex - 1;
            Cfg.Volume = vol.Value;
            Cfg.PushToTalk = ptt.Checked;
            Cfg.PttKey = pttKey;
            Cfg.Sensitivity = sens.Value;
            Cfg.StreamRes = new[] { 480, 720, 1080, 4320 }[res.SelectedIndex];
            Cfg.StreamFps = int.Parse((string)fps.SelectedItem);
            Cfg.StreamQuality = quality.Value;
            Cfg.FontSize = (int)font.Value;
            Cfg.TopMost = top.Checked;
            if (owner.WindowState == FormWindowState.Normal && (owner.Width != (int)w.Value || owner.Height != (int)h.Value)) ApplySize(false);
            Cfg.Save();
        }

        protected override void OnFormClosed(FormClosedEventArgs e)
        {
            meterTimer.Stop();
            if (testMic != null) testMic.Stop();
            base.OnFormClosed(e);
        }
    }

    // ---------- Elegir qué transmitir ----------
    public class SourceForm : Win7Dialog
    {
        ListBox list; ComboBox res, fps;
        public CaptureSource Source;

        public SourceForm() : base("Transmitir pantalla", 470, 400)
        {
            list = new ListBox { Dock = DockStyle.Top, Height = Theme.S(190), IntegralHeight = false, Font = Theme.UI };
            foreach (var s in Cap.Sources()) list.Items.Add(s);
            if (list.Items.Count > 0) list.SelectedIndex = 0;
            list.DoubleClick += (s, e) => Accept();

            res = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = Theme.S(100) };
            res.Items.AddRange(new object[] { "480p", "720p", "1080p", "Original" });
            res.SelectedIndex = Cfg.StreamRes <= 480 ? 0 : Cfg.StreamRes <= 720 ? 1 : Cfg.StreamRes <= 1080 ? 2 : 3;
            fps = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = Theme.S(60) };
            fps.Items.AddRange(new object[] { "5", "10", "15", "30", "60" });
            fps.SelectedItem = Cfg.StreamFps.ToString(); if (fps.SelectedIndex < 0) fps.SelectedIndex = 2;
            var row = UI.Row(34); row.Controls.Add(UI.Lbl("Resolución:", 0)); row.Controls.Add(res); row.Controls.Add(UI.Lbl("    FPS:", 0)); row.Controls.Add(fps);
            var hint = new Label { Dock = DockStyle.Top, Height = Theme.S(34), ForeColor = Theme.Muted, Text = "Más resolución y FPS = más subida de internet. Para juegos, usa el juego en «ventana sin bordes» y transmite la pantalla." };
            UI.Stack(Body, Instruction("¿Qué quieres transmitir?"), list, UI.Gap(4), row, hint);

            AddButton("Cancelar", DialogResult.Cancel, false);
            var ok = AddButton("Transmitir", DialogResult.None, true);
            ok.Click += (s, e) => Accept();
        }

        void Accept()
        {
            Source = list.SelectedItem as CaptureSource;
            if (Source == null) return;
            Cfg.StreamRes = new[] { 480, 720, 1080, 4320 }[res.SelectedIndex];
            Cfg.StreamFps = int.Parse((string)fps.SelectedItem);
            Cfg.Save();
            DialogResult = DialogResult.OK;
        }
    }

    // ---------- Crear canal ----------
    public class RoomForm : Win7Dialog
    {
        TextBox name; RadioButton voice;
        public string RoomName { get { return name.Text.Trim(); } }
        public bool IsVoice { get { return voice.Checked; } }

        public RoomForm() : base("Crear canal", 360, 210)
        {
            name = new TextBox { Width = Theme.S(220), MaxLength = 40 };
            var text = new RadioButton { Text = "Texto", Checked = true, AutoSize = true, Margin = new Padding(0, Theme.S(4), Theme.S(16), 0) };
            voice = new RadioButton { Text = "Voz", AutoSize = true, Margin = new Padding(0, Theme.S(4), 0, 0) };
            var r1 = UI.Row(30); r1.Controls.Add(UI.Lbl("Nombre:", 70)); r1.Controls.Add(name);
            var r2 = UI.Row(30); r2.Controls.Add(UI.Lbl("Tipo:", 70)); r2.Controls.Add(text); r2.Controls.Add(voice);
            UI.Stack(Body, Instruction("Nuevo canal"), r1, r2);
            AddButton("Cancelar", DialogResult.Cancel, false);
            var ok = AddButton("Crear", DialogResult.None, true);
            ok.Click += (s, e) => { if (RoomName.Length > 0) DialogResult = DialogResult.OK; };
        }
        protected override void OnShown(EventArgs e) { base.OnShown(e); name.Focus(); }
    }
}
