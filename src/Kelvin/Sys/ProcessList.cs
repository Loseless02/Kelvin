using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Runtime.InteropServices;

namespace Kelvin.Sys
{
    public sealed class ProcInfo
    {
        public int Pid, ParentPid, Threads, Handles, BasePriority, Session;
        public string Name;
        public long CpuTime;           // 100 ns units, kernel + user
        public double Cpu;             // % of the whole machine since the last refresh
        public double PrivateMb;       // private working set, like Task Manager
        public long Created;
    }

    /// <summary>
    /// Whole process table in one NtQuerySystemInformation call: no per-process
    /// handles, so it also sees protected/anti-cheat processes and costs ~1 ms.
    /// </summary>
    public sealed class ProcessList
    {
        IntPtr buf = IntPtr.Zero;
        int bufLen;
        readonly Dictionary<(int, long), long> lastCpu = new Dictionary<(int, long), long>();
        long lastStamp;
        readonly int cores = Environment.ProcessorCount;

        public List<ProcInfo> Read()
        {
            var list = new List<ProcInfo>(400);
            for (int tries = 0; tries < 5; tries++)
            {
                if (buf == IntPtr.Zero) { bufLen = 1 << 20; buf = Marshal.AllocHGlobal(bufLen); }
                int st = Native.NtQuerySystemInformation(5, buf, bufLen, out int needed);
                if (st == unchecked((int)0xC0000004)) // STATUS_INFO_LENGTH_MISMATCH
                {
                    Marshal.FreeHGlobal(buf);
                    bufLen = Math.Max(needed + 65536, bufLen * 2);
                    buf = Marshal.AllocHGlobal(bufLen);
                    continue;
                }
                if (st != 0) return list;
                break;
            }

            long now = Stopwatch.GetTimestamp();
            double elapsed100ns = lastStamp == 0 ? 0 : (now - lastStamp) * 1e7 / Stopwatch.Frequency;
            lastStamp = now;
            var seen = new Dictionary<(int, long), long>(lastCpu.Count + 16);

            int offset = 0;
            while (true)
            {
                IntPtr p = buf + offset;
                int next = Marshal.ReadInt32(p, 0);
                var pi = new ProcInfo
                {
                    Threads = Marshal.ReadInt32(p, 4),
                    Created = Marshal.ReadInt64(p, 32),
                    CpuTime = Marshal.ReadInt64(p, 40) + Marshal.ReadInt64(p, 48),
                    BasePriority = Marshal.ReadInt32(p, 72),
                    Pid = (int)Marshal.ReadInt64(p, 80),
                    ParentPid = (int)Marshal.ReadInt64(p, 88),
                    Handles = Marshal.ReadInt32(p, 96),
                    Session = Marshal.ReadInt32(p, 100),
                    PrivateMb = Marshal.ReadInt64(p, 8) / 1048576.0,
                };
                ushort nameLen = (ushort)Marshal.ReadInt16(p, 56);
                IntPtr namePtr = Marshal.ReadIntPtr(p, 64);
                pi.Name = pi.Pid == 0 ? "System Idle Process" : namePtr == IntPtr.Zero ? "System" : Marshal.PtrToStringUni(namePtr, nameLen / 2);

                var key = (pi.Pid, pi.Created);
                if (elapsed100ns > 0 && lastCpu.TryGetValue(key, out long prev))
                    pi.Cpu = Math.Max(0, Math.Min(100, 100.0 * (pi.CpuTime - prev) / (elapsed100ns * cores)));
                seen[key] = pi.CpuTime;
                if (pi.Pid != 0) list.Add(pi);

                if (next == 0) break;
                offset += next;
            }

            lastCpu.Clear();
            foreach (var kv in seen) lastCpu[kv.Key] = kv.Value;
            return list;
        }

        // ---- actions ----
        public static string Kill(int pid)
        {
            IntPtr h = Native.OpenProcess(Native.PROCESS_TERMINATE, false, pid);
            if (h == IntPtr.Zero) return "Erişim yok (yönetici izni ya da korumalı süreç)";
            try { return Native.TerminateProcess(h, 1) ? null : "Kapatılamadı (" + Marshal.GetLastWin32Error() + ")"; }
            finally { Native.CloseHandle(h); }
        }

        public static readonly (string Label, uint Class)[] Priorities =
        {
            ("Düşük", 0x40), ("Normalin altı", 0x4000), ("Normal", 0x20), ("Normalin üstü", 0x8000), ("Yüksek", 0x80),
        };

        public static string SetPriority(int pid, uint cls)
        {
            IntPtr h = Native.OpenProcess(Native.PROCESS_SET_INFORMATION, false, pid);
            if (h == IntPtr.Zero) return "Erişim yok";
            try { return Native.SetPriorityClass(h, cls) ? null : "Ayarlanamadı (" + Marshal.GetLastWin32Error() + ")"; }
            finally { Native.CloseHandle(h); }
        }
    }
}
