using System;
using System.Threading;

namespace Kelvin.Hw
{
    /// <summary>One reading of every sensor. NaN = not available.</summary>
    public sealed class Snapshot
    {
        public DateTime Time;
        public double CpuLoad = double.NaN, CpuMhz = double.NaN, CpuTemp = double.NaN;
        public double RamUsedMb, RamTotalMb, RamLoad;
        public string GpuName = "";
        public double GpuTemp = double.NaN, GpuLoad = double.NaN, GpuMemLoad = double.NaN, GpuCoreMhz = double.NaN, GpuMemMhz = double.NaN, GpuPowerW = double.NaN;
        public double VramUsedMb = double.NaN, VramTotalMb = double.NaN;
        public int GpuPState = -1;
        public int CpuFanRpm = -1, GpuFanRpm = -1;
        public bool OnAc = true, HasBattery;
        public double BatteryPct = double.NaN, BatteryW = double.NaN; // W: + charging, - discharging
        public int FpsPid;
        public string FpsProcess = "";
        public double Fps = double.NaN, FpsLow1 = double.NaN, FrameMs = double.NaN;
    }

    /// <summary>Running min/max plus a short history for sparklines.</summary>
    public sealed class Stat
    {
        public const int Len = 120;
        public readonly double[] History = new double[Len];
        public int Count, Head;
        public double Min = double.NaN, Max = double.NaN, Last = double.NaN;

        public void Add(double v)
        {
            Last = v;
            if (double.IsNaN(v)) return;
            if (double.IsNaN(Min) || v < Min) Min = v;
            if (double.IsNaN(Max) || v > Max) Max = v;
            History[Head] = v;
            Head = (Head + 1) % Len;
            if (Count < Len) Count++;
        }

        public void Reset() { Min = Max = double.NaN; Count = 0; Head = 0; }

        /// <summary>Oldest-first copy of the history.</summary>
        public double[] Series()
        {
            var r = new double[Count];
            int start = (Head - Count + Len) % Len;
            for (int i = 0; i < Count; i++) r[i] = History[(start + i) % Len];
            return r;
        }
    }

    public sealed class Sensors : IDisposable
    {
        public readonly AsusAcpi Acpi = new AsusAcpi();
        public Nvml Nvml { get; private set; }
        public readonly Stat CpuTemp = new Stat(), CpuLoad = new Stat(), CpuMhz = new Stat(), GpuTemp = new Stat(), GpuLoad = new Stat(),
            GpuPower = new Stat(), Ram = new Stat(), CpuFan = new Stat(), GpuFan = new Stat(), Fps = new Stat();

        Pdh pdh;
        int perfIdx = -1, freqIdx = -1;
        int[] zoneIdx = new int[0];
        long lastIdle, lastKernel, lastUser;
        double baseMhz;

        public string CpuName { get; } = ReadCpuName();
        public int Cores { get; } = Environment.ProcessorCount;

        static string ReadCpuName()
        {
            try
            {
                using (var k = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(@"HARDWARE\DESCRIPTION\System\CentralProcessor\0"))
                    return ((k?.GetValue("ProcessorNameString") as string) ?? "CPU").Replace("(R)", "").Replace("(TM)", "").Replace(" CPU", "").Trim();
            }
            catch { return "CPU"; }
        }

        void InitCounters()
        {
            pdh = new Pdh();
            perfIdx = pdh.Add(@"\Processor Information(_Total)\% Processor Performance");
            freqIdx = pdh.Add(@"\Processor Information(_Total)\Processor Frequency");
            var zones = new System.Collections.Generic.List<int>();
            var paths = Pdh.Expand(@"\Thermal Zone Information(*)\High Precision Temperature");
            if (paths.Count == 0)
            {
                // the wildcard is resolved with localized names; build English paths from the instance list instead
                try
                {
                    foreach (var inst in new System.Diagnostics.PerformanceCounterCategory("Thermal Zone Information").GetInstanceNames())
                        paths.Add($@"\Thermal Zone Information({inst})\High Precision Temperature");
                }
                catch { }
            }
            foreach (var path in paths)
            {
                int i = pdh.Add(path);
                if (i >= 0) zones.Add(i);
            }
            zoneIdx = zones.ToArray();
            pdh.Collect();
        }

        readonly object gpuGate = new object();

        public void EnsureGpu()
        {
            lock (gpuGate) if (Nvml == null) Nvml = new Nvml();
        }

        /// <summary>Drops NVML so the next read loads it fresh (after a driver update).</summary>
        public void ResetGpu()
        {
            lock (gpuGate) { Nvml?.Shutdown(); Nvml = null; }
        }

        /// <param name="withGpu">NVML calls can wake a sleeping dGPU, so only ask when someone is looking.</param>
        public Snapshot Read(bool withGpu)
        {
            if (pdh == null) InitCounters();
            pdh.Collect();
            var s = new Snapshot { Time = DateTime.Now };

            // CPU load from system times (same source Task Manager's "Processes" tab uses)
            if (Native.GetSystemTimes(out long idle, out long kernel, out long user))
            {
                long di = idle - lastIdle, dk = kernel - lastKernel, du = user - lastUser;
                if (lastKernel != 0 && dk + du > 0) s.CpuLoad = Math.Max(0, Math.Min(100, 100.0 * (dk + du - di) / (dk + du)));
                lastIdle = idle; lastKernel = kernel; lastUser = user;
            }
            if (baseMhz <= 0) baseMhz = pdh.Get(freqIdx);
            double perf = pdh.Get(perfIdx);
            if (baseMhz > 0 && !double.IsNaN(perf)) s.CpuMhz = baseMhz * perf / 100.0;

            double best = double.NaN;
            foreach (int z in zoneIdx)
            {
                double c = pdh.Get(z) / 10.0 - 273.15;
                if (c > 0 && c < 125 && (double.IsNaN(best) || c > best)) best = c;
            }
            s.CpuTemp = best;

            var m = new Native.MEMORYSTATUSEX { dwLength = 64 };
            if (Native.GlobalMemoryStatusEx(ref m))
            {
                s.RamTotalMb = m.ullTotalPhys / 1048576.0;
                s.RamUsedMb = (m.ullTotalPhys - m.ullAvailPhys) / 1048576.0;
                s.RamLoad = m.dwMemoryLoad;
            }

            s.CpuFanRpm = Acpi.FanRpm(AsusAcpi.CpuFan);
            s.GpuFanRpm = Acpi.FanRpm(AsusAcpi.GpuFan);

            if (Native.CallNtPowerInformation(5, IntPtr.Zero, 0, out var b, (uint)System.Runtime.InteropServices.Marshal.SizeOf(typeof(Native.SYSTEM_BATTERY_STATE))) == 0)
            {
                s.OnAc = b.AcOnLine != 0;
                s.HasBattery = b.BatteryPresent != 0 && b.MaxCapacity > 0;
                if (s.HasBattery)
                {
                    s.BatteryPct = Math.Min(100, 100.0 * b.RemainingCapacity / b.MaxCapacity);
                    s.BatteryW = b.Rate / 1000.0;
                }
            }

            if (withGpu)
            {
                EnsureGpu();
                Nvml.Read(s);
            }

            CpuTemp.Add(s.CpuTemp); CpuLoad.Add(s.CpuLoad); CpuMhz.Add(s.CpuMhz);
            Ram.Add(s.RamLoad);
            CpuFan.Add(s.CpuFanRpm < 0 ? double.NaN : s.CpuFanRpm);
            GpuFan.Add(s.GpuFanRpm < 0 ? double.NaN : s.GpuFanRpm);
            if (withGpu) { GpuTemp.Add(s.GpuTemp); GpuLoad.Add(s.GpuLoad); GpuPower.Add(s.GpuPowerW); }
            return s;
        }

        public void ResetStats()
        {
            foreach (var st in new[] { CpuTemp, CpuLoad, CpuMhz, GpuTemp, GpuLoad, GpuPower, Ram, CpuFan, GpuFan, Fps }) st.Reset();
        }

        public void Dispose()
        {
            Acpi.Dispose();
            Nvml?.Shutdown();
            pdh?.Dispose();
        }
    }
}
