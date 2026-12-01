// Chat 7 - transmitir pantalla (captura GDI + JPEG) y visor de directos
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Windows.Forms;

namespace D7
{
    public class CaptureSource
    {
        public string Name;
        public Rectangle Screen;   // si es una pantalla
        public IntPtr Window;      // si es una ventana
        public override string ToString() { return Name; }
    }

    static class Cap
    {
        [DllImport("user32.dll")] static extern bool EnumWindows(EnumProc cb, IntPtr l);
        delegate bool EnumProc(IntPtr h, IntPtr l);
        [DllImport("user32.dll")] static extern bool IsWindowVisible(IntPtr h);
        [DllImport("user32.dll")] public static extern bool IsIconic(IntPtr h);
        [DllImport("user32.dll")] public static extern bool IsWindow(IntPtr h);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int GetWindowText(IntPtr h, StringBuilder s, int max);
        [DllImport("user32.dll")] static extern int GetWindowTextLength(IntPtr h);
        [DllImport("user32.dll")] static extern int GetWindowLong(IntPtr h, int idx);
        [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr h, out uint pid);
        [DllImport("user32.dll")] public static extern bool GetWindowRect(IntPtr h, out RECT r);
        [DllImport("user32.dll")] public static extern bool PrintWindow(IntPtr h, IntPtr hdc, int flags);
        [DllImport("dwmapi.dll")] static extern int DwmGetWindowAttribute(IntPtr h, int attr, out int val, int size);
        [DllImport("dwmapi.dll")] static extern int DwmGetWindowAttribute(IntPtr h, int attr, out RECT val, int size);
        [DllImport("user32.dll")] static extern bool GetCursorInfo(ref CURSORINFO ci);
        [DllImport("user32.dll")] static extern bool DrawIconEx(IntPtr hdc, int x, int y, IntPtr icon, int w, int h, int step, IntPtr brush, int flags);

        [StructLayout(LayoutKind.Sequential)] public struct RECT { public int L, T, R, B; }
        [StructLayout(LayoutKind.Sequential)] struct CURSORINFO { public int cbSize, flags; public IntPtr hCursor; public int x, y; }

        public static List<CaptureSource> Sources()
        {
            var list = new List<CaptureSource>();
            int n = 1;
            foreach (var s in System.Windows.Forms.Screen.AllScreens)
                list.Add(new CaptureSource { Name = "Pantalla " + (n++) + "  (" + s.Bounds.Width + "×" + s.Bounds.Height + ")" + (s.Primary ? "  · principal" : ""), Screen = s.Bounds });
            uint me = (uint)Process.GetCurrentProcess().Id;
            EnumWindows((h, l) =>
            {
                if (!IsWindowVisible(h) || GetWindowTextLength(h) == 0) return true;
                int ex = GetWindowLong(h, -20);
                if ((ex & 0x80) != 0) return true; // ventanas de herramientas
                int cloaked; if (DwmGetWindowAttribute(h, 14, out cloaked, 4) == 0 && cloaked != 0) return true;
                uint pid; GetWindowThreadProcessId(h, out pid);
                if (pid == me) return true;
                var sb = new StringBuilder(256); GetWindowText(h, sb, 256);
                string t = sb.ToString();
                if (t == "Program Manager") return true;
                list.Add(new CaptureSource { Name = "Ventana: " + t, Window = h });
                return true;
            }, IntPtr.Zero);
            return list;
        }

        public static Rectangle WindowBounds(IntPtr h)
        {
            RECT r;
            if (DwmGetWindowAttribute(h, 9, out r, Marshal.SizeOf(typeof(RECT))) != 0) GetWindowRect(h, out r); // sin sombra
            return Rectangle.FromLTRB(r.L, r.T, r.R, r.B);
        }

        public static void DrawCursor(Graphics g, Point origin)
        {
            var ci = new CURSORINFO { cbSize = Marshal.SizeOf(typeof(CURSORINFO)) };
            if (!GetCursorInfo(ref ci) || (ci.flags & 1) == 0) return;
            IntPtr hdc = g.GetHdc();
            try { DrawIconEx(hdc, ci.x - origin.X, ci.y - origin.Y, ci.hCursor, 0, 0, 0, IntPtr.Zero, 3); }
            finally { g.ReleaseHdc(hdc); }
        }
    }

    // ---------- Emisor: captura, reduce, comprime y entrega fotogramas ----------
    public class Streamer
    {
        public event Action<byte[]> OnFrame;
        public event Action<string> OnStopped;
        readonly CaptureSource src;
        readonly int maxH, fps, quality;
        Thread thread;
        volatile bool run;

        public Streamer(CaptureSource s, int maxHeight, int fps, int quality)
        {
            src = s; maxH = maxHeight; this.fps = Math.Max(1, fps); this.quality = quality;
        }

        public void Start() { run = true; thread = new Thread(Loop) { IsBackground = true, Name = "stream" }; thread.Start(); }
        public void Stop() { run = false; if (thread != null && thread != Thread.CurrentThread) thread.Join(1500); }

        void Loop()
        {
            var jpeg = GetCodec();
            var ep = new EncoderParameters(1);
            ep.Param[0] = new EncoderParameter(System.Drawing.Imaging.Encoder.Quality, (long)quality);
            Bitmap full = null, small = null;
            long lastHash = 0; var lastSent = Stopwatch.StartNew();
            var clock = Stopwatch.StartNew();
            long frameTicks = Stopwatch.Frequency / fps;
            long next = 0;
            try
            {
                while (run)
                {
                    Rectangle area;
                    if (src.Window != IntPtr.Zero)
                    {
                        if (!Cap.IsWindow(src.Window)) { Stopped("La ventana se cerró."); return; }
                        if (Cap.IsIconic(src.Window)) { Thread.Sleep(200); continue; }
                        area = Cap.WindowBounds(src.Window);
                    }
                    else area = src.Screen;
                    if (area.Width < 16 || area.Height < 16) { Thread.Sleep(200); continue; }

                    if (full == null || full.Width != area.Width || full.Height != area.Height)
                    {
                        if (full != null) full.Dispose();
                        full = new Bitmap(area.Width, area.Height, PixelFormat.Format32bppRgb);
                    }
                    using (var g = Graphics.FromImage(full))
                    {
                        // CopyFromScreen captura lo que se ve (incluye juegos en ventana sin bordes)
                        try { g.CopyFromScreen(area.Location, Point.Empty, area.Size, CopyPixelOperation.SourceCopy); }
                        catch { Thread.Sleep(100); continue; }
                        Cap.DrawCursor(g, area.Location);
                    }

                    // reducir al tamaño elegido
                    Bitmap toEncode = full;
                    if (area.Height > maxH)
                    {
                        int h = maxH & ~1, w = (int)((long)area.Width * h / area.Height) & ~1;
                        if (small == null || small.Width != w || small.Height != h)
                        {
                            if (small != null) small.Dispose();
                            small = new Bitmap(w, h, PixelFormat.Format24bppRgb);
                        }
                        using (var g = Graphics.FromImage(small))
                        {
                            g.InterpolationMode = InterpolationMode.Bilinear;
                            g.PixelOffsetMode = PixelOffsetMode.HighSpeed;
                            g.CompositingMode = CompositingMode.SourceCopy;
                            g.DrawImage(full, 0, 0, w, h);
                        }
                        toEncode = small;
                    }

                    byte[] data;
                    using (var ms = new MemoryStream())
                    {
                        toEncode.Save(ms, jpeg, ep);
                        data = ms.ToArray();
                    }
                    // si la imagen no cambió, no se envía (pantalla quieta = 0 de red), salvo cada 2 s
                    long hsh = Hash(data);
                    if (hsh != lastHash || lastSent.ElapsedMilliseconds > 2000)
                    {
                        lastHash = hsh; lastSent.Restart();
                        var cb = OnFrame; if (cb != null) cb(data);
                    }

                    next += frameTicks;
                    long wait = (next - clock.ElapsedTicks) * 1000 / Stopwatch.Frequency;
                    if (wait > 0) Thread.Sleep((int)wait); else next = clock.ElapsedTicks;
                }
            }
            catch (Exception ex) { Stopped("Error al capturar: " + ex.Message); }
            finally { if (full != null) full.Dispose(); if (small != null) small.Dispose(); }
        }

        void Stopped(string why) { run = false; var h = OnStopped; if (h != null) h(why); }

        static long Hash(byte[] d)
        {
            unchecked
            {
                long h = (long)14695981039346656037UL;
                int step = Math.Max(1, d.Length / 4096);
                for (int i = 0; i < d.Length; i += step) h = (h ^ d[i]) * 1099511628211L;
                return h ^ d.Length;
            }
        }

        static ImageCodecInfo GetCodec()
        {
            foreach (var c in ImageCodecInfo.GetImageEncoders()) if (c.FormatID == ImageFormat.Jpeg.Guid) return c;
            return null;
        }
    }

    // ---------- Visor de un directo ----------
    public class ViewerForm : Win7Form
    {
        public readonly int UserId;
        readonly Panel view;
        Bitmap frame;
        string message = "Esperando la imagen…";
        int frames; DateTime fpsTime = DateTime.UtcNow; int fpsShown;
        bool full; Rectangle normalBounds;

        public ViewerForm(int userId, string nick)
        {
            UserId = userId;
            Text = "Directo de " + nick;
            Size = new Size(Theme.S(800), Theme.S(480));
            MinimumSize = new Size(Theme.S(320), Theme.S(200));
            StartPosition = FormStartPosition.CenterScreen;
            KeyPreview = true;
            view = new DoubleBufferedPanel { Dock = DockStyle.Fill, BackColor = Color.Black };
            view.Paint += PaintFrame;
            view.DoubleClick += (s, e) => ToggleFull();
            Controls.Add(view);
        }

        class DoubleBufferedPanel : Panel
        {
            public DoubleBufferedPanel() { SetStyle(ControlStyles.OptimizedDoubleBuffer | ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint, true); }
        }

        // se llama desde el hilo de red
        public void Feed(byte[] jpeg)
        {
            Bitmap bmp;
            try { using (var ms = new MemoryStream(jpeg)) using (var tmp = new Bitmap(ms)) bmp = new Bitmap(tmp); }
            catch { return; }
            try
            {
                BeginInvoke(new Action(() =>
                {
                    var old = frame; frame = bmp; message = null;
                    if (old != null) old.Dispose();
                    frames++;
                    view.Invalidate();
                }));
            }
            catch { bmp.Dispose(); }
        }

        public void Ended() { message = "La transmisión ha terminado."; if (frame != null) { frame.Dispose(); frame = null; } view.Invalidate(); }

        void PaintFrame(object sender, PaintEventArgs e)
        {
            var g = e.Graphics;
            g.Clear(Color.Black);
            if (frame != null)
            {
                float k = Math.Min((float)view.Width / frame.Width, (float)view.Height / frame.Height);
                int w = (int)(frame.Width * k), h = (int)(frame.Height * k);
                g.InterpolationMode = k < 1 ? InterpolationMode.Bilinear : InterpolationMode.NearestNeighbor;
                g.PixelOffsetMode = PixelOffsetMode.HighSpeed;
                g.DrawImage(frame, (view.Width - w) / 2, (view.Height - h) / 2, w, h);
                var now = DateTime.UtcNow;
                if ((now - fpsTime).TotalSeconds >= 1) { fpsShown = frames; frames = 0; fpsTime = now; }
                TextRenderer.DrawText(g, frame.Width + "×" + frame.Height + "  " + fpsShown + " fps   (doble clic: pantalla completa)", Theme.UI, new Point(Theme.S(6), Theme.S(4)), Color.FromArgb(150, 150, 150));
            }
            if (message != null)
                TextRenderer.DrawText(g, message, new Font("Segoe UI", 12f), view.ClientRectangle, Color.Silver, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
        }

        void ToggleFull()
        {
            if (!full)
            {
                normalBounds = WindowState == FormWindowState.Normal ? Bounds : RestoreBounds;
                WindowState = FormWindowState.Normal;
                Padding = Padding.Empty;
                Bounds = System.Windows.Forms.Screen.FromControl(this).Bounds;
                TopMost = true;
                full = true;
            }
            else
            {
                full = false;
                TopMost = false;
                Bounds = normalBounds;
                OnResize(EventArgs.Empty);
            }
        }

        protected override void OnResize(EventArgs e)
        {
            base.OnResize(e);
            if (full) Padding = Padding.Empty;
        }

        protected override void OnKeyDown(KeyEventArgs e)
        {
            if (e.KeyCode == Keys.Escape && full) ToggleFull();
            else if (e.KeyCode == Keys.F11 || (e.Alt && e.KeyCode == Keys.Enter)) ToggleFull();
            base.OnKeyDown(e);
        }

        protected override void OnFormClosed(FormClosedEventArgs e)
        {
            base.OnFormClosed(e);
            if (frame != null) frame.Dispose();
        }
    }
}
