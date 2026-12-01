// Chat 7 - ventana principal
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows.Forms;

namespace D7
{
    public class MainForm : Win7Form
    {
        [DllImport("user32.dll")] static extern short GetAsyncKeyState(int key);

        class NodeTag { public Room R; public Member M; public bool InVoice; public string Cat; }

        public bool BackToConnect, StopServer;
        readonly ChatClient client;
        readonly Server server;
        readonly bool demo;

        TreeView tree;
        RichTextBox chat;
        TextBox input;
        Win7Button sendBtn;
        Label chanTitle, chanTopic, statusText, pingText, ramText;
        CmdButton bMute, bDeaf, bStream, bHang, bRoom;
        SplitContainer split;
        System.Windows.Forms.Timer uiTimer, pingTimer;

        int currentRoom, voiceRoom;
        readonly Dictionary<int, List<Msg>> cache = new Dictionary<int, List<Msg>>();
        readonly HashSet<int> unread = new HashSet<int>();
        readonly Dictionary<int, ViewerForm> viewers = new Dictionary<int, ViewerForm>();
        bool muted, deaf, rebuilding, closingOnPurpose;
        string lastAuthor; long lastTime;
        Font fNormal, fBold, fSmall, fItalic;
        string speakSig = "";

        // voz
        Mic mic; Speaker speaker; readonly Adpcm enc = new Adpcm();
        volatile float micLevel; DateTime gateUntil;
        Streamer streamer;

        public MainForm(ChatClient c, Server srv) : this(c, srv, false) { }

        public MainForm(ChatClient c, Server srv, bool demo)
        {
            client = c; server = srv; this.demo = demo;
            Text = (client.ServerName ?? "Chat 7") + " - Chat 7";
            MinimumSize = new Size(Theme.S(520), Theme.S(340));
            StartPosition = FormStartPosition.Manual;
            Size = new Size(Cfg.Width, Cfg.Height);
            if (Cfg.X != int.MinValue && OnScreen(new Rectangle(Cfg.X, Cfg.Y, Cfg.Width, Cfg.Height))) Location = new Point(Cfg.X, Cfg.Y);
            else { var wa = Screen.PrimaryScreen.WorkingArea; Location = new Point(wa.X + (wa.Width - Width) / 2, wa.Y + (wa.Height - Height) / 2); }
            TopMost = Cfg.TopMost;
            KeyPreview = true;
            BuildFonts();
            BuildUI();

            client.OnRooms += () => Ui(RebuildTree);
            client.OnMembers += () => Ui(MembersChanged);
            client.OnText += m => Ui(() => GotText(m));
            client.OnHistory += (r, l) => Ui(() => GotHistory(r, l));
            client.OnAudio += (id, data) => { if (!deaf && speaker != null) speaker.Push(id, Adpcm.Decode(data)); };
            client.OnFrame += (id, data) => { ViewerForm v; lock (viewers) viewers.TryGetValue(id, out v); if (v != null) v.Feed(data); };
            client.OnPong += ms => Ui(() => pingText.Text = "Ping: " + ms + " ms");
            client.OnClosed += () => Ui(ConnectionLost);
        }

        static bool OnScreen(Rectangle r) { foreach (var s in Screen.AllScreens) if (s.WorkingArea.IntersectsWith(r)) return true; return false; }
        void Ui(Action a) { if (IsDisposed || !IsHandleCreated) return; try { BeginInvoke(a); } catch { } }

        void BuildFonts()
        {
            float sz = Cfg.FontSize;
            fNormal = new Font("Segoe UI", sz); fBold = new Font("Segoe UI", sz, FontStyle.Bold);
            fSmall = new Font("Segoe UI", Math.Max(6.5f, sz - 1.5f)); fItalic = new Font("Segoe UI", Math.Max(6.5f, sz - 1f), FontStyle.Italic);
        }

        // ---------------- interfaz ----------------
        void BuildUI()
        {
            SuspendLayout();
            split = new SplitContainer { Dock = DockStyle.Fill, FixedPanel = FixedPanel.Panel1, SplitterWidth = Theme.S(4), BackColor = Color.FromArgb(200, 214, 232) };
            split.Panel1.BackColor = Theme.NavBack;
            split.Panel2.BackColor = Color.White;

            tree = new TreeView
            {
                Dock = DockStyle.Fill, BorderStyle = BorderStyle.None, BackColor = Theme.NavBack, ShowLines = false, ShowPlusMinus = false,
                HideSelection = false, HotTracking = true, FullRowSelect = true, ItemHeight = Theme.S(22), Indent = Theme.S(12),
                DrawMode = TreeViewDrawMode.OwnerDrawText, Font = Theme.UI
            };
            var il = new ImageList { ImageSize = new Size(Theme.S(16), Theme.S(16)), ColorDepth = ColorDepth.Depth32Bit };
            il.Images.Add("none", new Bitmap(Theme.S(16), Theme.S(16)));
            il.Images.Add("text", Theme.Glyph("text", Color.FromArgb(110, 125, 145)));
            il.Images.Add("voice", Theme.Glyph("voice", Color.FromArgb(60, 140, 80)));
            il.Images.Add("user", Theme.Glyph("user", Color.FromArgb(88, 101, 242)));
            il.Images.Add("group", Theme.Glyph("group", Color.FromArgb(88, 101, 242)));
            tree.ImageList = il;
            tree.DrawNode += DrawNode;
            tree.AfterSelect += (s, e) => { if (!rebuilding) SelectNode(e.Node); };
            tree.NodeMouseDoubleClick += (s, e) => DoubleClickNode(e.Node);
            tree.NodeMouseClick += (s, e) => { if (e.Button == MouseButtons.Right) { tree.SelectedNode = e.Node; NodeMenu(e.Node, e.Location); } };
            tree.BeforeCollapse += (s, e) => e.Cancel = true;
            split.Panel1.Controls.Add(tree);

            chat = new RichTextBox { Dock = DockStyle.Fill, ReadOnly = true, BorderStyle = BorderStyle.None, BackColor = Color.White, DetectUrls = true, HideSelection = false, ScrollBars = RichTextBoxScrollBars.Vertical, Font = fNormal };
            chat.LinkClicked += (s, e) => OpenUrl(e.LinkText);

            var header = new GradPanel { Dock = DockStyle.Top, Height = Theme.S(34), TopColor = Color.FromArgb(250, 252, 255), BottomColor = Color.FromArgb(233, 240, 249), BorderBottom = Color.FromArgb(197, 211, 230), Padding = new Padding(Theme.S(10), 0, Theme.S(6), 0) };
            chanTitle = new Label { Dock = DockStyle.Left, AutoSize = true, Font = new Font("Segoe UI", 10.5f), ForeColor = Theme.Instruction, Padding = new Padding(0, Theme.S(8), 0, 0), BackColor = Color.Transparent };
            chanTopic = new Label { Dock = DockStyle.Fill, AutoEllipsis = true, ForeColor = Theme.Muted, TextAlign = ContentAlignment.MiddleLeft, Padding = new Padding(Theme.S(8), 0, 0, 0), BackColor = Color.Transparent };
            header.Controls.Add(chanTopic); header.Controls.Add(chanTitle);

            var inputPanel = new GradPanel { Dock = DockStyle.Bottom, Height = Theme.S(58), TopColor = Color.FromArgb(241, 245, 251), BottomColor = Color.FromArgb(228, 236, 247), BorderTop = Color.FromArgb(197, 211, 230), Padding = new Padding(Theme.S(8)) };
            input = new TextBox { Dock = DockStyle.Fill, Multiline = true, Font = fNormal, Enabled = false };
            input.KeyDown += InputKey;
            sendBtn = new Win7Button { Text = "Enviar", Dock = DockStyle.Right, Width = Theme.S(76), Enabled = false };
            sendBtn.Click += (s, e) => Send();
            inputPanel.Controls.Add(input);
            inputPanel.Controls.Add(new Panel { Dock = DockStyle.Right, Width = Theme.S(6), BackColor = Color.Transparent });
            inputPanel.Controls.Add(sendBtn);
            split.Panel2.Controls.Add(chat); split.Panel2.Controls.Add(header); split.Panel2.Controls.Add(inputPanel);

            var cmd = new GradPanel { Dock = DockStyle.Top, Height = Theme.S(30), BorderBottom = Color.FromArgb(160, 175, 195), Padding = new Padding(Theme.S(4), Theme.S(4), Theme.S(4), 0) };
            var flow = new FlowLayoutPanel { Dock = DockStyle.Fill, BackColor = Color.Transparent, WrapContents = false };
            bMute = new CmdButton("Silenciar micro"); bMute.Click += (s, e) => { muted = !muted; VoiceStateChanged(); };
            bDeaf = new CmdButton("Ensordecer"); bDeaf.Click += (s, e) => { deaf = !deaf; VoiceStateChanged(); };
            bStream = new CmdButton("Transmitir pantalla"); bStream.Click += (s, e) => ToggleStream();
            bHang = new CmdButton("Colgar"); bHang.Click += (s, e) => LeaveVoice();
            bRoom = new CmdButton("Crear canal"); bRoom.Click += (s, e) => CreateRoom();
            var bSet = new CmdButton("Configuración"); bSet.Click += (s, e) => OpenSettings();
            var bDisc = new CmdButton("Desconectar"); bDisc.Click += (s, e) => Disconnect();
            foreach (var b in new Control[] { bMute, bDeaf, bStream, bHang, bRoom, bSet, bDisc }) { b.Margin = new Padding(0, 0, Theme.S(2), 0); flow.Controls.Add(b); }
            cmd.Controls.Add(flow);

            var status = new GradPanel { Dock = DockStyle.Bottom, Height = Theme.S(22), TopColor = Color.FromArgb(241, 245, 251), BottomColor = Color.FromArgb(223, 232, 244), BorderTop = Color.FromArgb(169, 184, 204), Grip = true, Padding = new Padding(Theme.S(8), 0, Theme.S(20), 0) };
            statusText = new Label { Dock = DockStyle.Fill, ForeColor = Theme.Ink, TextAlign = ContentAlignment.MiddleLeft, BackColor = Color.Transparent, AutoEllipsis = true };
            pingText = new Label { Dock = DockStyle.Right, Width = Theme.S(90), ForeColor = Theme.Ink, TextAlign = ContentAlignment.MiddleRight, BackColor = Color.Transparent };
            ramText = new Label { Dock = DockStyle.Right, Width = Theme.S(100), ForeColor = Theme.Ink, TextAlign = ContentAlignment.MiddleRight, BackColor = Color.Transparent };
            status.Controls.Add(statusText); status.Controls.Add(pingText); status.Controls.Add(ramText);

            Controls.Add(split); Controls.Add(cmd); Controls.Add(status);
            ResumeLayout();

            uiTimer = new System.Windows.Forms.Timer { Interval = 150 };
            uiTimer.Tick += (s, e) => Tick();
            uiTimer.Start();
            pingTimer = new System.Windows.Forms.Timer { Interval = 5000 };
            pingTimer.Tick += (s, e) => { if (!demo) client.Ping(); UpdateRam(); };
            pingTimer.Start();
        }

        protected override void OnLoad(EventArgs e)
        {
            base.OnLoad(e);
            try { split.SplitterDistance = Math.Max(Theme.S(150), Math.Min(Cfg.TreeWidth, Width - Theme.S(260))); } catch { }
            if (Cfg.Maximized) WindowState = FormWindowState.Maximized;
            RebuildTree();
            UpdateButtons();
            UpdateStatus();
            // abrir el primer canal de texto
            foreach (var r in client.Rooms) if (!r.Voice) { SelectRoomNode(r.Id); break; }
            if (!demo) client.Ping();
            UpdateRam();
        }

        void UpdateRam() { using (var p = Process.GetCurrentProcess()) ramText.Text = "RAM: " + (p.WorkingSet64 >> 20) + " MB"; }

        void UpdateStatus()
        {
            int n; lock (client.Members) n = client.Members.Count;
            string s = client.ServerName + " · " + n + (n == 1 ? " conectado" : " conectados");
            if (server != null) s += " · tu servidor está abierto (puerto " + server.Port + ")";
            if (voiceRoom != 0) { var r = FindRoom(voiceRoom); s = "En voz: " + (r != null ? r.Name : "?") + (streamer != null ? " · TRANSMITIENDO" : "") + "   |   " + s; }
            statusText.Text = s;
        }

        // ---------------- árbol ----------------
        void RebuildTree()
        {
            rebuilding = true;
            var sel = tree.SelectedNode != null ? tree.SelectedNode.Tag as NodeTag : null;
            int selRoom = sel != null && sel.R != null && sel.M == null ? sel.R.Id : currentRoom;
            tree.BeginUpdate();
            tree.Nodes.Clear();
            var tText = new TreeNode("CANALES DE TEXTO") { ImageKey = "none", SelectedImageKey = "none", Tag = new NodeTag { Cat = "t" } };
            var tVoice = new TreeNode("CANALES DE VOZ") { ImageKey = "none", SelectedImageKey = "none", Tag = new NodeTag { Cat = "v" } };
            List<Member> members; lock (client.Members) members = new List<Member>(client.Members.Values);
            members.Sort((a, b) => string.Compare(a.Nick, b.Nick, StringComparison.OrdinalIgnoreCase));
            TreeNode select = null;
            foreach (var r in client.Rooms)
            {
                var n = new TreeNode(r.Name) { ImageKey = r.Voice ? "voice" : "text", SelectedImageKey = r.Voice ? "voice" : "text", Tag = new NodeTag { R = r } };
                if (r.Voice)
                {
                    foreach (var m in members) if (m.Voice == r.Id) n.Nodes.Add(new TreeNode(m.Nick) { ImageKey = "user", SelectedImageKey = "user", Tag = new NodeTag { R = r, M = m, InVoice = true } });
                    tVoice.Nodes.Add(n);
                }
                else tText.Nodes.Add(n);
                if (r.Id == selRoom) select = n;
            }
            var tOnline = new TreeNode("EN LÍNEA — " + members.Count) { ImageKey = "none", SelectedImageKey = "none", Tag = new NodeTag { Cat = "o" } };
            foreach (var m in members) tOnline.Nodes.Add(new TreeNode(m.Nick) { ImageKey = "user", SelectedImageKey = "user", Tag = new NodeTag { M = m } });
            tree.Nodes.Add(tText); tree.Nodes.Add(tVoice); tree.Nodes.Add(tOnline);
            tree.ExpandAll();
            if (select != null) tree.SelectedNode = select;
            tree.EndUpdate();
            rebuilding = false;
            if (tree.Nodes.Count > 0 && select == null) tree.Nodes[0].EnsureVisible();
        }

        void SelectRoomNode(int id)
        {
            foreach (TreeNode cat in tree.Nodes)
                foreach (TreeNode n in cat.Nodes)
                {
                    var t = (NodeTag)n.Tag;
                    if (t.R != null && t.R.Id == id) { tree.SelectedNode = n; return; }
                }
        }

        void DrawNode(object sender, DrawTreeNodeEventArgs e)
        {
            if (e.Bounds.Width == 0) return;
            var g = e.Graphics;
            var t = e.Node.Tag as NodeTag;
            var r = new Rectangle(e.Bounds.X, e.Bounds.Y, Math.Max(e.Bounds.Width, tree.ClientSize.Width - e.Bounds.X - Theme.S(2)), e.Bounds.Height);
            using (var b = new SolidBrush(tree.BackColor)) g.FillRectangle(b, r);
            if (t != null && t.Cat != null)
            {
                using (var f = new Font("Segoe UI", 7.5f, FontStyle.Bold))
                    TextRenderer.DrawText(g, e.Node.Text, f, new Rectangle(Theme.S(6), r.Y, r.Right, r.Height), Theme.Muted, TextFormatFlags.VerticalCenter | TextFormatFlags.Left | TextFormatFlags.NoPrefix);
                return;
            }
            bool sel = (e.State & TreeNodeStates.Selected) != 0, hot = (e.State & TreeNodeStates.Hot) != 0;
            if (sel) Theme.Selection(g, r, tree.Focused); else if (hot) Theme.Hover(g, r);

            Color col = Color.FromArgb(45, 60, 85);
            Font font = Theme.UI;
            bool isUnread = t != null && t.R != null && t.M == null && unread.Contains(t.R.Id);
            if (isUnread) { font = Theme.UIBold; col = Color.Black; }
            int x = r.X + Theme.S(2);
            var flags = TextFormatFlags.VerticalCenter | TextFormatFlags.Left | TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis;

            if (t != null && t.M != null)
            {
                var m = t.M;
                bool speaking = t.InVoice && m.Speaking && !m.Muted;
                if (m.Id == client.MyId) font = Theme.UIBold;
                if (speaking) col = Color.FromArgb(20, 140, 40);
                var sz = TextRenderer.MeasureText(g, e.Node.Text, font, Size.Empty, TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix);
                if (speaking)
                {
                    g.SmoothingMode = SmoothingMode.AntiAlias;
                    using (var p = new Pen(Color.FromArgb(60, 190, 80), 2)) using (var path = Theme.Round(new Rectangle(x - 1, r.Y + 3, sz.Width + 4, r.Height - 7), 3, 3, 3, 3)) g.DrawPath(p, path);
                    g.SmoothingMode = SmoothingMode.None;
                }
                TextRenderer.DrawText(g, e.Node.Text, font, new Point(x + 1, r.Y + (r.Height - sz.Height) / 2), col, TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix);
                int cx = x + sz.Width + Theme.S(8);
                if (t.InVoice)
                {
                    if (m.Streaming) cx = Pill(g, cx, r, "EN DIRECTO", Color.FromArgb(220, 50, 40));
                    if (m.Deaf) cx = Tiny(g, cx, r, "ensordecido");
                    else if (m.Muted) cx = Tiny(g, cx, r, "silenciado");
                }
                else if (m.Voice != 0)
                {
                    var vr = FindRoom(m.Voice);
                    Tiny(g, cx, r, "en " + (vr != null ? vr.Name : "voz"));
                }
                return;
            }
            TextRenderer.DrawText(g, e.Node.Text, font, new Rectangle(x, r.Y, r.Right - x - Theme.S(2), r.Height), col, flags);
        }

        int Pill(Graphics g, int x, Rectangle r, string text, Color c)
        {
            using (var f = new Font("Segoe UI", 6.5f, FontStyle.Bold))
            {
                var sz = TextRenderer.MeasureText(g, text, f, Size.Empty, TextFormatFlags.NoPadding);
                var pr = new Rectangle(x, r.Y + (r.Height - sz.Height - 2) / 2, sz.Width + Theme.S(8), sz.Height + 2);
                g.SmoothingMode = SmoothingMode.AntiAlias;
                using (var b = new SolidBrush(c)) using (var path = Theme.Round(pr, 3, 3, 3, 3)) g.FillPath(b, path);
                g.SmoothingMode = SmoothingMode.None;
                TextRenderer.DrawText(g, text, f, pr, Color.White, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);
                return pr.Right + Theme.S(4);
            }
        }

        int Tiny(Graphics g, int x, Rectangle r, string text)
        {
            using (var f = new Font("Segoe UI", 7f))
            {
                var sz = TextRenderer.MeasureText(g, text, f, Size.Empty, TextFormatFlags.NoPadding);
                TextRenderer.DrawText(g, text, f, new Point(x, r.Y + (r.Height - sz.Height) / 2), Color.FromArgb(170, 70, 60), TextFormatFlags.NoPadding);
                return x + sz.Width + Theme.S(4);
            }
        }

        void SelectNode(TreeNode n)
        {
            var t = n.Tag as NodeTag;
            if (t == null || t.R == null || t.M != null) return;
            if (t.R.Voice)
            {
                chanTitle.Text = t.R.Name;
                chanTopic.Text = voiceRoom == t.R.Id ? "Estás en este canal de voz." : "Doble clic para entrar al canal de voz.";
                return;
            }
            OpenRoom(t.R);
        }

        void DoubleClickNode(TreeNode n)
        {
            var t = n.Tag as NodeTag;
            if (t == null) return;
            if (t.M != null) { if (t.M.Streaming && t.M.Id != client.MyId) Watch(t.M); return; }
            if (t.R != null && t.R.Voice) JoinVoice(t.R.Id);
        }

        void NodeMenu(TreeNode n, Point p)
        {
            var t = n.Tag as NodeTag;
            if (t == null) return;
            var menu = new ContextMenuStrip();
            if (t.M != null && t.M.Streaming && t.M.Id != client.MyId) menu.Items.Add("Ver transmisión", null, (s, e) => Watch(t.M));
            if (t.R != null && t.M == null)
            {
                if (t.R.Voice && voiceRoom != t.R.Id) menu.Items.Add("Entrar al canal de voz", null, (s, e) => JoinVoice(t.R.Id));
                if (client.IsHost) menu.Items.Add("Eliminar canal", null, (s, e) =>
                {
                    if (MessageBox.Show(this, "¿Eliminar el canal \"" + t.R.Name + "\"?", "Chat 7", MessageBoxButtons.YesNo, MessageBoxIcon.Question) == DialogResult.Yes) client.DelRoom(t.R.Id);
                });
            }
            if (menu.Items.Count > 0) menu.Show(tree, p);
        }

        Room FindRoom(int id) { foreach (var r in client.Rooms) if (r.Id == id) return r; return null; }

        void MembersChanged()
        {
            RebuildTree();
            UpdateStatus();
            // directos que terminaron
            List<ViewerForm> list; lock (viewers) list = new List<ViewerForm>(viewers.Values);
            foreach (var v in list)
            {
                Member m; lock (client.Members) client.Members.TryGetValue(v.UserId, out m);
                if (m == null || !m.Streaming) v.Ended();
            }
            // el servidor me sacó del canal (p. ej. se borró)
            var me = client.Me;
            if (me != null && voiceRoom != 0 && me.Voice == 0 && !demo) StopVoiceLocal();
        }

        void Tick()
        {
            // indicador de quién habla: solo repinta si cambió algo
            var sb = new StringBuilder();
            lock (client.Members) foreach (var m in client.Members.Values) if (m.Voice != 0 && m.Speaking) sb.Append(m.Id).Append(',');
            string sig = sb.ToString();
            if (sig != speakSig) { speakSig = sig; tree.Invalidate(); }
        }

        // ---------------- texto ----------------
        void OpenRoom(Room r)
        {
            currentRoom = r.Id;
            if (unread.Remove(r.Id)) tree.Invalidate();
            chanTitle.Text = "#" + r.Name;
            chanTopic.Text = client.ServerName;
            input.Enabled = sendBtn.Enabled = true;
            List<Msg> list;
            if (cache.TryGetValue(r.Id, out list)) RenderAll(list);
            else
            {
                chat.Clear();
                Add("Cargando mensajes…", fItalic, Theme.Muted);
                if (!demo) client.RequestHistory(r.Id);
            }
            input.Focus();
        }

        void GotHistory(int room, List<Msg> list)
        {
            List<Msg> existing;
            if (cache.TryGetValue(room, out existing))
            {
                var ids = new HashSet<int>(); foreach (var m in list) ids.Add(m.Id);
                foreach (var m in existing) if (!ids.Contains(m.Id)) list.Add(m);
            }
            cache[room] = list;
            if (room == currentRoom) RenderAll(list);
        }

        void GotText(Msg m)
        {
            List<Msg> list;
            if (!cache.TryGetValue(m.Room, out list))
            {
                if (m.Room != currentRoom) { unread.Add(m.Room); tree.Invalidate(); FlashIfAway(m); return; }
                cache[m.Room] = list = new List<Msg>();
            }
            list.Add(m);
            if (list.Count > 300) list.RemoveRange(0, 100);
            if (m.Room == currentRoom)
            {
                if (list.Count == 1) chat.Clear();
                AppendMsg(m);
                ScrollBottom();
            }
            else { unread.Add(m.Room); tree.Invalidate(); }
            FlashIfAway(m);
        }

        void FlashIfAway(Msg m)
        {
            var me = client.Me;
            if (!ContainsFocus && me != null && m.Author != me.Nick) Native.Flash(this);
        }

        void Add(string s, Font f, Color c)
        {
            chat.SelectionStart = chat.TextLength; chat.SelectionLength = 0;
            chat.SelectionFont = f; chat.SelectionColor = c; chat.SelectedText = s;
        }

        void RenderAll(List<Msg> list)
        {
            Native.Redraw(chat, false);
            chat.Clear();
            lastAuthor = null;
            if (list.Count == 0) Add("Todavía no hay mensajes aquí. ¡Saluda!", fItalic, Theme.Muted);
            foreach (var m in list) AppendMsg(m);
            Native.Redraw(chat, true);
            ScrollBottom();
        }

        void AppendMsg(Msg m)
        {
            var me = client.Me;
            var time = new DateTime(m.Time, DateTimeKind.Utc).ToLocalTime();
            bool grouped = m.Author == lastAuthor && (m.Time - lastTime) < TimeSpan.FromMinutes(7).Ticks;
            chat.SelectionIndent = 0;
            if (!grouped)
            {
                if (chat.TextLength > 0) Add("\n", fSmall, Color.Black);
                bool mine = me != null && m.Author == me.Nick;
                Add(m.Author, fBold, mine ? Color.FromArgb(35, 110, 60) : Color.FromArgb(30, 70, 140));
                Add("   " + (time.Date == DateTime.Today ? "hoy " : time.ToString("dd/MM ")) + time.ToString("HH:mm") + "\n", fSmall, Color.FromArgb(140, 150, 165));
            }
            chat.SelectionIndent = Theme.S(10);
            bool mention = me != null && m.Text.IndexOf("@" + me.Nick, StringComparison.OrdinalIgnoreCase) >= 0;
            Add(m.Text + "\n", fNormal, mention ? Color.FromArgb(160, 90, 0) : Color.Black);
            chat.SelectionIndent = 0;
            lastAuthor = m.Author; lastTime = m.Time;
        }

        void ScrollBottom() { Native.SendMessage(chat.Handle, 0x115, (IntPtr)7, IntPtr.Zero); }

        void InputKey(object sender, KeyEventArgs e)
        {
            if (e.KeyCode == Keys.Enter && !e.Shift) { e.SuppressKeyPress = true; Send(); }
            else if (e.KeyCode == Keys.Enter && e.Shift) { e.SuppressKeyPress = true; int p = input.SelectionStart; input.Text = input.Text.Insert(p, "\r\n"); input.SelectionStart = p + 2; }
            else if (e.Control && e.KeyCode == Keys.A) { input.SelectAll(); e.SuppressKeyPress = true; }
        }

        void Send()
        {
            string text = input.Text.Trim();
            if (text.Length == 0 || currentRoom == 0) return;
            if (text.Length > 2000) { statusText.Text = "Mensaje demasiado largo (máximo 2000)."; return; }
            client.SendText(currentRoom, text.Replace("\r\n", "\n"));
            input.Clear();
        }

        // ---------------- voz ----------------
        void JoinVoice(int room)
        {
            if (voiceRoom == room) return;
            voiceRoom = room;
            client.JoinVoice(room);
            if (muted || deaf) client.SetVoiceState(muted, deaf);
            if (mic == null)
            {
                speaker = new Speaker { Volume = Cfg.Volume / 100f };
                speaker.Start(Cfg.OutDev);
                mic = new Mic();
                mic.OnFrame += MicFrame;
                mic.Start(Cfg.MicDev);
            }
            UpdateButtons(); UpdateStatus();
        }

        void MicFrame(short[] pcm)
        {
            float lv = Voice.Level(pcm);
            micLevel = lv;
            bool talk;
            if (muted || deaf) talk = false;
            else if (Cfg.PushToTalk) talk = (GetAsyncKeyState(Cfg.PttKey) & 0x8000) != 0;
            else
            {
                if (lv * 100 >= Cfg.Sensitivity) gateUntil = DateTime.UtcNow.AddMilliseconds(400);
                talk = DateTime.UtcNow < gateUntil;
            }
            if (!talk) return;
            client.SendAudio(enc.Encode(pcm));
            var me = client.Me; if (me != null) me.LastAudio = DateTime.UtcNow;
        }

        void LeaveVoice()
        {
            if (voiceRoom == 0) return;
            client.LeaveVoice();
            StopVoiceLocal();
        }

        void StopVoiceLocal()
        {
            StopStream();
            voiceRoom = 0;
            if (mic != null) { mic.Stop(); mic = null; }
            if (speaker != null) { speaker.Stop(); speaker = null; }
            micLevel = 0;
            UpdateButtons(); UpdateStatus();
            Native.Trim();
        }

        void VoiceStateChanged()
        {
            client.SetVoiceState(muted, deaf);
            UpdateButtons();
        }

        void UpdateButtons()
        {
            bool inVoice = voiceRoom != 0;
            bMute.Text = muted ? "Activar micro" : "Silenciar micro";
            bDeaf.Text = deaf ? "Activar sonido" : "Ensordecer";
            bStream.Text = streamer != null ? "Dejar de transmitir" : "Transmitir pantalla";
            bStream.Enabled = inVoice;
            bHang.Enabled = inVoice;
            bRoom.Visible = client.IsHost;
            foreach (var b in new CmdButton[] { bMute, bDeaf, bStream }) b.Width = TextRenderer.MeasureText(b.Text, Theme.UI).Width + Theme.S(18);
            foreach (Control c in new Control[] { bMute, bDeaf, bStream, bHang }) c.Invalidate();
        }

        // ---------------- transmitir / ver ----------------
        void ToggleStream()
        {
            if (streamer != null) { StopStream(); return; }
            if (voiceRoom == 0) { UI.Error(this, "Primero entra en un canal de voz (doble clic en él)."); return; }
            CaptureSource src;
            using (var dlg = new SourceForm()) { if (dlg.ShowDialog(this) != DialogResult.OK) return; src = dlg.Source; }
            streamer = new Streamer(src, Cfg.StreamRes, Cfg.StreamFps, Cfg.StreamQuality);
            streamer.OnFrame += data => client.SendFrame(data);
            streamer.OnStopped += why => Ui(() => { StopStream(); statusText.Text = why; });
            client.StreamStart();
            streamer.Start();
            UpdateButtons(); UpdateStatus();
        }

        void StopStream()
        {
            if (streamer == null) return;
            var s = streamer; streamer = null;
            s.Stop();
            client.StreamStop();
            UpdateButtons(); UpdateStatus();
        }

        void Watch(Member m)
        {
            ViewerForm v;
            lock (viewers) viewers.TryGetValue(m.Id, out v);
            if (v != null && !v.IsDisposed) { v.Activate(); return; }
            v = new ViewerForm(m.Id, m.Nick);
            lock (viewers) viewers[m.Id] = v;
            int id = m.Id;
            v.FormClosed += (s, e) => { lock (viewers) viewers.Remove(id); client.Unwatch(id); Native.Trim(); };
            client.Watch(id);
            v.Show();
        }

        // ---------------- otros ----------------
        void CreateRoom()
        {
            using (var dlg = new RoomForm()) if (dlg.ShowDialog(this) == DialogResult.OK) client.AddRoom(dlg.RoomName, dlg.IsVoice);
        }

        void OpenSettings()
        {
            Func<float> lv = null;
            if (mic != null) lv = () => micLevel;
            using (var dlg = new SettingsForm(this, lv)) if (dlg.ShowDialog(this) != DialogResult.OK) return;
            TopMost = Cfg.TopMost;
            BuildFonts(); chat.Font = fNormal; input.Font = fNormal;
            List<Msg> list; if (cache.TryGetValue(currentRoom, out list)) RenderAll(list);
            if (mic != null)
            {
                // reiniciar los dispositivos por si cambiaron
                mic.Stop(); mic.Start(Cfg.MicDev);
                speaker.Stop(); speaker.Volume = Cfg.Volume / 100f; speaker.Start(Cfg.OutDev);
            }
        }

        void Disconnect()
        {
            if (server != null)
            {
                var r = MessageBox.Show(this, "Eres el anfitrión. ¿Cerrar también tu servidor? (todos se desconectarán)\n\nSí: cerrar servidor   No: seguir alojando", "Chat 7", MessageBoxButtons.YesNoCancel, MessageBoxIcon.Question);
                if (r == DialogResult.Cancel) return;
                StopServer = r == DialogResult.Yes;
            }
            BackToConnect = true;
            closingOnPurpose = true;
            Close();
        }

        void ConnectionLost()
        {
            if (closingOnPurpose || IsDisposed) return;
            closingOnPurpose = true;
            MessageBox.Show(this, "Se perdió la conexión con el servidor.", "Chat 7", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            BackToConnect = true;
            Close();
        }

        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            if (server != null && !BackToConnect && !closingOnPurpose)
            {
                if (MessageBox.Show(this, "Si cierras Chat 7 se cerrará tu servidor y todos se desconectarán. ¿Cerrar?", "Chat 7", MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) { e.Cancel = true; return; }
            }
            closingOnPurpose = true;
            Cfg.Maximized = WindowState == FormWindowState.Maximized;
            if (WindowState == FormWindowState.Normal) { Cfg.Width = Width; Cfg.Height = Height; Cfg.X = Left; Cfg.Y = Top; }
            try { Cfg.TreeWidth = split.SplitterDistance; } catch { }
            Cfg.Save();
            StopStream();
            if (mic != null) mic.Stop();
            if (speaker != null) speaker.Stop();
            List<ViewerForm> list; lock (viewers) list = new List<ViewerForm>(viewers.Values);
            foreach (var v in list) v.Close();
            uiTimer.Stop(); pingTimer.Stop();
            if (!demo) client.Close();
            base.OnFormClosing(e);
        }

        protected override void OnResize(EventArgs e) { base.OnResize(e); if (WindowState == FormWindowState.Minimized) Native.Trim(); }

        static void OpenUrl(string url)
        {
            if (!url.StartsWith("http://", StringComparison.OrdinalIgnoreCase) && !url.StartsWith("https://", StringComparison.OrdinalIgnoreCase)) return;
            try { Process.Start(new ProcessStartInfo(url) { UseShellExecute = true }); } catch { }
        }

        // usado por el modo de prueba
        public void DemoJoin(int room) { JoinVoice(room); }
        public void DemoQuit() { closingOnPurpose = true; Close(); }
        public void DemoWatch(int id) { Member m; lock (client.Members) client.Members.TryGetValue(id, out m); if (m != null) Watch(m); }
        public ViewerForm DemoViewer(int id) { ViewerForm v; lock (viewers) viewers.TryGetValue(id, out v); return v; }
    }
}
