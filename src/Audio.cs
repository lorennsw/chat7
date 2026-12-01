// Chat 7 - voz: micrófono y altavoces con winmm (incluido en Windows) + compresión IMA ADPCM
using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Threading;

namespace D7
{
    static class WinMM
    {
        [StructLayout(LayoutKind.Sequential)]
        public struct WAVEFORMATEX { public short wFormatTag, nChannels; public int nSamplesPerSec, nAvgBytesPerSec; public short nBlockAlign, wBitsPerSample, cbSize; }

        [StructLayout(LayoutKind.Sequential)]
        public struct WAVEHDR { public IntPtr lpData; public int dwBufferLength, dwBytesRecorded; public IntPtr dwUser; public int dwFlags, dwLoops; public IntPtr lpNext, reserved; }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        public struct WAVEINCAPS { public short wMid, wPid; public int vDriverVersion; [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string szPname; public int dwFormats; public short wChannels, wReserved1; }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        public struct WAVEOUTCAPS { public short wMid, wPid; public int vDriverVersion; [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string szPname; public int dwFormats; public short wChannels, wReserved1; public int dwSupport; }

        [DllImport("winmm.dll")] public static extern int waveInOpen(out IntPtr h, int dev, ref WAVEFORMATEX fmt, IntPtr cb, IntPtr inst, int flags);
        [DllImport("winmm.dll")] public static extern int waveInPrepareHeader(IntPtr h, IntPtr hdr, int size);
        [DllImport("winmm.dll")] public static extern int waveInUnprepareHeader(IntPtr h, IntPtr hdr, int size);
        [DllImport("winmm.dll")] public static extern int waveInAddBuffer(IntPtr h, IntPtr hdr, int size);
        [DllImport("winmm.dll")] public static extern int waveInStart(IntPtr h);
        [DllImport("winmm.dll")] public static extern int waveInReset(IntPtr h);
        [DllImport("winmm.dll")] public static extern int waveInClose(IntPtr h);
        [DllImport("winmm.dll")] public static extern int waveInGetNumDevs();
        [DllImport("winmm.dll", CharSet = CharSet.Unicode, EntryPoint = "waveInGetDevCapsW")] public static extern int waveInGetDevCaps(IntPtr id, ref WAVEINCAPS caps, int size);

        [DllImport("winmm.dll")] public static extern int waveOutOpen(out IntPtr h, int dev, ref WAVEFORMATEX fmt, IntPtr cb, IntPtr inst, int flags);
        [DllImport("winmm.dll")] public static extern int waveOutPrepareHeader(IntPtr h, IntPtr hdr, int size);
        [DllImport("winmm.dll")] public static extern int waveOutUnprepareHeader(IntPtr h, IntPtr hdr, int size);
        [DllImport("winmm.dll")] public static extern int waveOutWrite(IntPtr h, IntPtr hdr, int size);
        [DllImport("winmm.dll")] public static extern int waveOutReset(IntPtr h);
        [DllImport("winmm.dll")] public static extern int waveOutClose(IntPtr h);
        [DllImport("winmm.dll")] public static extern int waveOutGetNumDevs();
        [DllImport("winmm.dll", CharSet = CharSet.Unicode, EntryPoint = "waveOutGetDevCapsW")] public static extern int waveOutGetDevCaps(IntPtr id, ref WAVEOUTCAPS caps, int size);

        public static readonly int HdrSize = Marshal.SizeOf(typeof(WAVEHDR));
        public static readonly int FlagsOffset = (int)Marshal.OffsetOf(typeof(WAVEHDR), "dwFlags");
        public const int WHDR_DONE = 1;

        public static WAVEFORMATEX Format()
        {
            var f = new WAVEFORMATEX { wFormatTag = 1, nChannels = 1, nSamplesPerSec = Voice.Rate, wBitsPerSample = 16, nBlockAlign = 2 };
            f.nAvgBytesPerSec = Voice.Rate * 2;
            return f;
        }

        public static List<string> InputNames()
        {
            var l = new List<string>();
            int n = waveInGetNumDevs();
            for (int i = 0; i < n; i++) { var c = new WAVEINCAPS(); waveInGetDevCaps((IntPtr)i, ref c, Marshal.SizeOf(c)); l.Add(c.szPname); }
            return l;
        }

        public static List<string> OutputNames()
        {
            var l = new List<string>();
            int n = waveOutGetNumDevs();
            for (int i = 0; i < n; i++) { var c = new WAVEOUTCAPS(); waveOutGetDevCaps((IntPtr)i, ref c, Marshal.SizeOf(c)); l.Add(c.szPname); }
            return l;
        }

        // buffer + cabecera en memoria no administrada (no se mueve con el GC)
        public static IntPtr NewHeader(int bytes)
        {
            var hdr = new WAVEHDR { lpData = Marshal.AllocHGlobal(bytes), dwBufferLength = bytes };
            var p = Marshal.AllocHGlobal(HdrSize);
            Marshal.StructureToPtr(hdr, p, false);
            return p;
        }
        public static IntPtr Data(IntPtr hdr) { return Marshal.ReadIntPtr(hdr); }
        public static bool Done(IntPtr hdr) { return (Marshal.ReadInt32(hdr, FlagsOffset) & WHDR_DONE) != 0; }
        public static void FreeHeader(IntPtr hdr) { Marshal.FreeHGlobal(Data(hdr)); Marshal.FreeHGlobal(hdr); }
    }

    public static class Voice
    {
        public const int Rate = 16000;      // 16 kHz: calidad de voz clara
        public const int Frame = 640;       // 40 ms por paquete

        public static float Level(short[] pcm)
        {
            double sum = 0;
            for (int i = 0; i < pcm.Length; i++) sum += (double)pcm[i] * pcm[i];
            double rms = Math.Sqrt(sum / pcm.Length) / 32768.0;
            double db = 20 * Math.Log10(rms + 1e-9);         // -90 .. 0
            return (float)Math.Max(0, Math.Min(1, (db + 60) / 60)); // 0..1
        }
    }

    // ---------- IMA ADPCM: 4 bits por muestra (64 kbps a 16 kHz) ----------
    public class Adpcm
    {
        static readonly int[] IndexTable = { -1, -1, -1, -1, 2, 4, 6, 8, -1, -1, -1, -1, 2, 4, 6, 8 };
        static readonly int[] StepTable = {
            7, 8, 9, 10, 11, 12, 13, 14, 16, 17, 19, 21, 23, 25, 28, 31, 34, 37, 41, 45, 50, 55, 60, 66, 73, 80, 88, 97,
            107, 118, 130, 143, 157, 173, 190, 209, 230, 253, 279, 307, 337, 371, 408, 449, 494, 544, 598, 658, 724, 796,
            876, 963, 1060, 1166, 1282, 1411, 1552, 1707, 1878, 2066, 2272, 2499, 2749, 3024, 3327, 3660, 4026, 4428,
            4871, 5358, 5894, 6484, 7132, 7845, 8630, 9493, 10442, 11487, 12635, 13899, 15289, 16818, 18500, 20350,
            22385, 24623, 27086, 29794, 32767 };

        int pred, index;

        // Cabecera de 3 bytes con el estado: si se pierde un paquete el siguiente se decodifica bien igual.
        public byte[] Encode(short[] pcm)
        {
            var o = new byte[3 + pcm.Length / 2];
            o[0] = (byte)(pred & 0xFF); o[1] = (byte)((pred >> 8) & 0xFF); o[2] = (byte)index;
            for (int i = 0; i < pcm.Length; i++)
            {
                int diff = pcm[i] - pred, step = StepTable[index], nib = 0;
                if (diff < 0) { nib = 8; diff = -diff; }
                int delta = step >> 3;
                if (diff >= step) { nib |= 4; diff -= step; delta += step; }
                step >>= 1;
                if (diff >= step) { nib |= 2; diff -= step; delta += step; }
                step >>= 1;
                if (diff >= step) { nib |= 1; delta += step; }
                pred += (nib & 8) != 0 ? -delta : delta;
                if (pred > 32767) pred = 32767; else if (pred < -32768) pred = -32768;
                index += IndexTable[nib];
                if (index < 0) index = 0; else if (index > 88) index = 88;
                if ((i & 1) == 0) o[3 + i / 2] = (byte)nib; else o[3 + i / 2] |= (byte)(nib << 4);
            }
            return o;
        }

        public static short[] Decode(byte[] d)
        {
            if (d.Length < 4) return null;
            int pred = (short)(d[0] | (d[1] << 8)), index = Math.Min(88, (int)d[2]);
            int n = (d.Length - 3) * 2;
            var pcm = new short[n];
            for (int i = 0; i < n; i++)
            {
                int nib = (i & 1) == 0 ? d[3 + i / 2] & 0x0F : d[3 + i / 2] >> 4;
                int step = StepTable[index];
                int delta = step >> 3;
                if ((nib & 4) != 0) delta += step;
                if ((nib & 2) != 0) delta += step >> 1;
                if ((nib & 1) != 0) delta += step >> 2;
                pred += (nib & 8) != 0 ? -delta : delta;
                if (pred > 32767) pred = 32767; else if (pred < -32768) pred = -32768;
                index += IndexTable[nib];
                if (index < 0) index = 0; else if (index > 88) index = 88;
                pcm[i] = (short)pred;
            }
            return pcm;
        }
    }

    // ---------- Micrófono ----------
    public class Mic
    {
        public event Action<short[]> OnFrame;
        Thread thread;
        volatile bool run;
        public string Error;

        public void Start(int device)
        {
            Stop();
            run = true;
            Error = null;
            thread = new Thread(() => Loop(device)) { IsBackground = true, Name = "mic", Priority = ThreadPriority.AboveNormal };
            thread.Start();
        }

        public void Stop()
        {
            run = false;
            if (thread != null) { thread.Join(1000); thread = null; }
        }

        void Loop(int device)
        {
            IntPtr h;
            var fmt = WinMM.Format();
            if (WinMM.waveInOpen(out h, device, ref fmt, IntPtr.Zero, IntPtr.Zero, 0) != 0)
            {
                if (WinMM.waveInOpen(out h, -1, ref fmt, IntPtr.Zero, IntPtr.Zero, 0) != 0) { Error = "No se pudo abrir el micrófono."; return; }
            }
            const int N = 4;
            var hdrs = new IntPtr[N];
            for (int i = 0; i < N; i++)
            {
                hdrs[i] = WinMM.NewHeader(Voice.Frame * 2);
                WinMM.waveInPrepareHeader(h, hdrs[i], WinMM.HdrSize);
                WinMM.waveInAddBuffer(h, hdrs[i], WinMM.HdrSize);
            }
            WinMM.waveInStart(h);
            int cur = 0;
            try
            {
                while (run)
                {
                    if (!WinMM.Done(hdrs[cur])) { Thread.Sleep(5); continue; }
                    var pcm = new short[Voice.Frame];
                    Marshal.Copy(WinMM.Data(hdrs[cur]), pcm, 0, Voice.Frame);
                    WinMM.waveInAddBuffer(h, hdrs[cur], WinMM.HdrSize);
                    cur = (cur + 1) % N;
                    var cb = OnFrame;
                    if (cb != null) try { cb(pcm); } catch { }
                }
            }
            finally
            {
                WinMM.waveInReset(h);
                for (int i = 0; i < N; i++) { WinMM.waveInUnprepareHeader(h, hdrs[i], WinMM.HdrSize); WinMM.FreeHeader(hdrs[i]); }
                WinMM.waveInClose(h);
            }
        }
    }

    // ---------- Altavoces: mezcla a todos los que hablan en un único flujo ----------
    public class Speaker
    {
        class Track { public Queue<short[]> Q = new Queue<short[]>(); public bool Primed; }
        readonly Dictionary<int, Track> tracks = new Dictionary<int, Track>();
        Thread thread;
        volatile bool run;
        public volatile float Volume = 1f;

        public void Push(int user, short[] pcm)
        {
            if (pcm == null || pcm.Length != Voice.Frame) return;
            lock (tracks)
            {
                Track t;
                if (!tracks.TryGetValue(user, out t)) tracks[user] = t = new Track();
                t.Q.Enqueue(pcm);
                while (t.Q.Count > 6) t.Q.Dequeue(); // no acumular retraso
            }
        }

        public void Start(int device)
        {
            Stop();
            run = true;
            thread = new Thread(() => Loop(device)) { IsBackground = true, Name = "speaker", Priority = ThreadPriority.AboveNormal };
            thread.Start();
        }

        public void Stop()
        {
            run = false;
            if (thread != null) { thread.Join(1000); thread = null; }
            lock (tracks) tracks.Clear();
        }

        void Loop(int device)
        {
            IntPtr h;
            var fmt = WinMM.Format();
            if (WinMM.waveOutOpen(out h, device, ref fmt, IntPtr.Zero, IntPtr.Zero, 0) != 0)
                if (WinMM.waveOutOpen(out h, -1, ref fmt, IntPtr.Zero, IntPtr.Zero, 0) != 0) return;
            const int N = 3;
            var hdrs = new IntPtr[N];
            var silence = new short[Voice.Frame];
            for (int i = 0; i < N; i++)
            {
                hdrs[i] = WinMM.NewHeader(Voice.Frame * 2);
                Marshal.Copy(silence, 0, WinMM.Data(hdrs[i]), Voice.Frame);
                WinMM.waveOutPrepareHeader(h, hdrs[i], WinMM.HdrSize);
                WinMM.waveOutWrite(h, hdrs[i], WinMM.HdrSize);
            }
            var acc = new int[Voice.Frame];
            var outBuf = new short[Voice.Frame];
            int cur = 0;
            try
            {
                while (run)
                {
                    if (!WinMM.Done(hdrs[cur])) { Thread.Sleep(4); continue; }
                    Array.Clear(acc, 0, acc.Length);
                    lock (tracks)
                    {
                        foreach (var t in tracks.Values)
                        {
                            if (!t.Primed) { if (t.Q.Count >= 2) t.Primed = true; else continue; }
                            if (t.Q.Count == 0) { t.Primed = false; continue; }
                            var f = t.Q.Dequeue();
                            for (int i = 0; i < acc.Length; i++) acc[i] += f[i];
                        }
                    }
                    float vol = Volume;
                    for (int i = 0; i < acc.Length; i++)
                    {
                        int v = (int)(acc[i] * vol);
                        outBuf[i] = (short)(v > 32767 ? 32767 : v < -32768 ? -32768 : v);
                    }
                    Marshal.Copy(outBuf, 0, WinMM.Data(hdrs[cur]), Voice.Frame);
                    WinMM.waveOutWrite(h, hdrs[cur], WinMM.HdrSize);
                    cur = (cur + 1) % N;
                }
            }
            finally
            {
                WinMM.waveOutReset(h);
                for (int i = 0; i < N; i++) { WinMM.waveOutUnprepareHeader(h, hdrs[i], WinMM.HdrSize); WinMM.FreeHeader(hdrs[i]); }
                WinMM.waveOutClose(h);
            }
        }
    }
}
