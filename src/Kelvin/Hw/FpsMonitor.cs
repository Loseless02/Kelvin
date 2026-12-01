using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Threading;

namespace Kelvin.Hw
{
    /// <summary>
    /// Counts frames by listening to the DXGI / D3D9 "Present" ETW events, the same
    /// signal PresentMon and Game Bar use. Nothing is injected into the game, so it is
    /// safe with anti-cheat (BattlEye, EAC). Needs admin rights to start the session.
    /// Covers DirectX 9-12; Vulkan/OpenGL games are not counted.
    /// </summary>
    public sealed class FpsMonitor : IDisposable
    {
        const string SessionName = "Kelvin-FPS";
        static readonly Guid DxgiProvider = new Guid("CA11C036-0102-4A2D-A6AD-F03CFED5D3C9");
        static readonly Guid D3d9Provider = new Guid("783ACA0A-790E-4D7F-8451-AA850511C6B9");
        const uint DxgiData1 = 0xCA11C036, D3d9Data1 = 0x783ACA0A;

        [DllImport("advapi32.dll", CharSet = CharSet.Unicode)] static extern uint StartTraceW(out ulong handle, string name, IntPtr props);
        [DllImport("advapi32.dll", CharSet = CharSet.Unicode)] static extern uint ControlTraceW(ulong handle, string name, IntPtr props, uint code);
        [DllImport("advapi32.dll")] static extern uint EnableTraceEx2(ulong handle, ref Guid provider, uint control, byte level, ulong any, ulong all, uint timeout, IntPtr parameters);
        [DllImport("advapi32.dll")] static extern ulong OpenTraceW(IntPtr logfile);
        [DllImport("advapi32.dll")] static extern uint ProcessTrace(ulong[] handles, uint count, IntPtr start, IntPtr end);
        [DllImport("advapi32.dll")] static extern uint CloseTrace(ulong handle);

        [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate void EventRecordCallback(IntPtr record);

        sealed class Frames
        {
            public readonly long[] Stamps = new long[512];
            public int Head, Count;
            public long Last;
        }

        readonly Dictionary<int, Frames> perPid = new Dictionary<int, Frames>();
        readonly object gate = new object();
        readonly EventRecordCallback callback;
        ulong session, trace;
        IntPtr props, logfile, loggerName;
        Thread thread;
        static readonly double TicksPerMs = Stopwatch.Frequency / 1000.0;

        public bool Running { get; private set; }
        public string Error { get; private set; }

        public FpsMonitor() { callback = OnEvent; }

        public bool Start()
        {
            if (Running) return true;
            Error = null;
            const int propsSize = 120, nameBytes = 1024;
            props = Marshal.AllocHGlobal(propsSize + nameBytes);
            uint rc = StartSession(propsSize, nameBytes);
            if (rc == 183) // ERROR_ALREADY_EXISTS: stale session from a crash
            {
                ControlTraceW(0, SessionName, props, 1);
                rc = StartSession(propsSize, nameBytes);
            }
            if (rc != 0) { Error = rc == 5 ? "Yönetici izni gerekli" : "ETW hatası " + rc; Cleanup(); return false; }

            var dxgi = DxgiProvider; var d3d9 = D3d9Provider;
            EnableTraceEx2(session, ref dxgi, 1, 4, ulong.MaxValue, 0, 0, IntPtr.Zero);
            EnableTraceEx2(session, ref d3d9, 1, 4, ulong.MaxValue, 0, 0, IntPtr.Zero);

            logfile = Marshal.AllocHGlobal(448); // sizeof(EVENT_TRACE_LOGFILEW) on x64
            Zero(logfile, 448);
            loggerName = Marshal.StringToHGlobalUni(SessionName);
            Marshal.WriteIntPtr(logfile, 8, loggerName);
            Marshal.WriteInt32(logfile, 28, 0x100 | 0x10000000); // REAL_TIME | EVENT_RECORD
            Marshal.WriteIntPtr(logfile, 424, Marshal.GetFunctionPointerForDelegate(callback));
            trace = OpenTraceW(logfile);
            if (trace == ulong.MaxValue) { Error = "OpenTrace hatası " + Marshal.GetLastWin32Error(); Stop(); return false; }

            Running = true;
            thread = new Thread(() => { try { ProcessTrace(new[] { trace }, 1, IntPtr.Zero, IntPtr.Zero); } catch { } })
            { IsBackground = true, Name = "Kelvin ETW", Priority = ThreadPriority.BelowNormal };
            thread.Start();
            return true;
        }

        uint StartSession(int propsSize, int nameBytes)
        {
            Zero(props, propsSize + nameBytes);
            Marshal.WriteInt32(props, 0, propsSize + nameBytes); // Wnode.BufferSize
            Marshal.WriteInt32(props, 40, 1);                    // Wnode.ClientContext = QPC timestamps
            Marshal.WriteInt32(props, 44, 0x00020000);           // Wnode.Flags = WNODE_FLAG_TRACED_GUID
            Marshal.WriteInt32(props, 48, 64);                   // BufferSize KB
            Marshal.WriteInt32(props, 52, 4);                    // MinimumBuffers
            Marshal.WriteInt32(props, 56, 16);                   // MaximumBuffers
            Marshal.WriteInt32(props, 64, 0x100);                // LogFileMode = EVENT_TRACE_REAL_TIME_MODE
            Marshal.WriteInt32(props, 68, 1);                    // FlushTimer 1 s
            Marshal.WriteInt32(props, 116, propsSize);           // LoggerNameOffset
            return StartTraceW(out session, SessionName, props);
        }

        static void Zero(IntPtr p, int len) { for (int i = 0; i < len; i += 4) Marshal.WriteInt32(p, i, 0); }

        void OnEvent(IntPtr rec)
        {
            uint data1 = (uint)Marshal.ReadInt32(rec, 24);
            ushort id = (ushort)Marshal.ReadInt16(rec, 40);
            bool present = (data1 == DxgiData1 && (id == 42 || id == 55)) || (data1 == D3d9Data1 && id == 1);
            if (!present) return;
            int pid = Marshal.ReadInt32(rec, 12);
            long ts = Marshal.ReadInt64(rec, 16);
            lock (gate)
            {
                if (!perPid.TryGetValue(pid, out var f)) perPid[pid] = f = new Frames();
                f.Stamps[f.Head] = ts;
                f.Head = (f.Head + 1) % f.Stamps.Length;
                if (f.Count < f.Stamps.Length) f.Count++;
                f.Last = ts;
            }
        }

        /// <summary>FPS over the last second of frames, 1% low over the buffer, avg frame time.</summary>
        public bool Get(int pid, out double fps, out double low1, out double frameMs)
        {
            fps = low1 = frameMs = double.NaN;
            long now = Stopwatch.GetTimestamp();
            lock (gate)
            {
                if (!perPid.TryGetValue(pid, out var f) || f.Count < 3) return false;
                if ((now - f.Last) / TicksPerMs > 2500) return false; // stopped presenting

                int n = f.Count;
                var times = new long[n];
                int start = (f.Head - n + f.Stamps.Length) % f.Stamps.Length;
                for (int i = 0; i < n; i++) times[i] = f.Stamps[(start + i) % f.Stamps.Length];

                long last = times[n - 1];
                int inWindow = 0;
                for (int i = n - 1; i >= 0 && (last - times[i]) / TicksPerMs <= 1000; i--) inWindow++;
                if (inWindow >= 2)
                {
                    double span = (last - times[n - inWindow]) / TicksPerMs;
                    if (span > 0) { fps = (inWindow - 1) * 1000.0 / span; frameMs = span / (inWindow - 1); }
                }

                var gaps = new double[n - 1];
                for (int i = 1; i < n; i++) gaps[i - 1] = (times[i] - times[i - 1]) / TicksPerMs;
                Array.Sort(gaps);
                double p99 = gaps[Math.Min(gaps.Length - 1, (int)(gaps.Length * 0.99))];
                if (p99 > 0) low1 = 1000.0 / p99;
            }
            return !double.IsNaN(fps);
        }

        public int[] ActivePids()
        {
            long now = Stopwatch.GetTimestamp();
            lock (gate)
            {
                var r = new List<int>();
                foreach (var kv in perPid) if ((now - kv.Value.Last) / TicksPerMs < 2500) r.Add(kv.Key);
                return r.ToArray();
            }
        }

        /// <summary>Drop processes that stopped presenting so the table does not grow forever.</summary>
        public void Prune()
        {
            long now = Stopwatch.GetTimestamp();
            lock (gate)
            {
                var dead = new List<int>();
                foreach (var kv in perPid) if ((now - kv.Value.Last) / TicksPerMs > 10000) dead.Add(kv.Key);
                foreach (var d in dead) perPid.Remove(d);
            }
        }

        public void Stop()
        {
            if (trace != 0 && trace != ulong.MaxValue) { CloseTrace(trace); trace = 0; }
            if (props != IntPtr.Zero && session != 0) { ControlTraceW(session, null, props, 1); session = 0; }
            Running = false;
            Cleanup();
        }

        void Cleanup()
        {
            if (props != IntPtr.Zero) { Marshal.FreeHGlobal(props); props = IntPtr.Zero; }
            if (logfile != IntPtr.Zero) { Marshal.FreeHGlobal(logfile); logfile = IntPtr.Zero; }
            if (loggerName != IntPtr.Zero) { Marshal.FreeHGlobal(loggerName); loggerName = IntPtr.Zero; }
        }

        public void Dispose() => Stop();
    }
}
