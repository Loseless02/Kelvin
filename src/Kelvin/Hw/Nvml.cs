using System;
using System.Runtime.InteropServices;
using System.Text;

namespace Kelvin.Hw
{
    /// <summary>NVIDIA Management Library (nvml.dll ships with every driver).</summary>
    public sealed class Nvml
    {
        const string Dll = "nvml.dll";

        [DllImport(Dll)] static extern int nvmlInit_v2();
        [DllImport(Dll)] static extern int nvmlShutdown();
        [DllImport(Dll)] static extern int nvmlDeviceGetHandleByIndex_v2(uint index, out IntPtr device);
        [DllImport(Dll)] static extern int nvmlDeviceGetName(IntPtr device, StringBuilder name, uint length);
        [DllImport(Dll)] static extern int nvmlSystemGetDriverVersion(StringBuilder version, uint length);
        [DllImport(Dll)] static extern int nvmlDeviceGetTemperature(IntPtr device, int sensor, out uint temp);
        [DllImport(Dll)] static extern int nvmlDeviceGetUtilizationRates(IntPtr device, out Utilization u);
        [DllImport(Dll)] static extern int nvmlDeviceGetClockInfo(IntPtr device, int type, out uint mhz);
        [DllImport(Dll)] static extern int nvmlDeviceGetMaxClockInfo(IntPtr device, int type, out uint mhz);
        [DllImport(Dll)] static extern int nvmlDeviceGetPowerUsage(IntPtr device, out uint milliwatts);
        [DllImport(Dll)] static extern int nvmlDeviceGetMemoryInfo(IntPtr device, out Memory m);
        [DllImport(Dll)] static extern int nvmlDeviceGetFanSpeed(IntPtr device, out uint percent);
        [DllImport(Dll)] static extern int nvmlDeviceGetPerformanceState(IntPtr device, out int pstate);

        [StructLayout(LayoutKind.Sequential)] struct Utilization { public uint Gpu, Memory; }
        [StructLayout(LayoutKind.Sequential)] struct Memory { public ulong Total, Free, Used; }

        IntPtr dev;
        public bool Ok { get; private set; }
        public string Name { get; private set; } = "";
        public string DriverVersion { get; private set; } = "";
        public int MaxCoreMhz { get; private set; }

        public Nvml()
        {
            try
            {
                if (nvmlInit_v2() != 0) return;
                if (nvmlDeviceGetHandleByIndex_v2(0, out dev) != 0) return;
                var sb = new StringBuilder(96);
                if (nvmlDeviceGetName(dev, sb, 96) == 0) Name = sb.ToString();
                sb.Clear();
                if (nvmlSystemGetDriverVersion(sb, 80) == 0) DriverVersion = sb.ToString();
                if (nvmlDeviceGetMaxClockInfo(dev, 0, out uint max) == 0) MaxCoreMhz = (int)max;
                Ok = true;
            }
            catch (DllNotFoundException) { }
            catch (EntryPointNotFoundException) { }
        }

        public void Read(Snapshot s)
        {
            if (!Ok) return;
            s.GpuName = Name;
            if (nvmlDeviceGetTemperature(dev, 0, out uint t) == 0) s.GpuTemp = t;
            if (nvmlDeviceGetUtilizationRates(dev, out Utilization u) == 0) { s.GpuLoad = u.Gpu; s.GpuMemLoad = u.Memory; }
            if (nvmlDeviceGetClockInfo(dev, 0, out uint core) == 0) s.GpuCoreMhz = core;
            if (nvmlDeviceGetClockInfo(dev, 2, out uint mem) == 0) s.GpuMemMhz = mem;
            if (nvmlDeviceGetPowerUsage(dev, out uint mw) == 0) s.GpuPowerW = mw / 1000.0;
            if (nvmlDeviceGetMemoryInfo(dev, out Memory m) == 0) { s.VramUsedMb = m.Used / 1048576.0; s.VramTotalMb = m.Total / 1048576.0; }
            if (nvmlDeviceGetPerformanceState(dev, out int p) == 0) s.GpuPState = p;
        }

        public void Shutdown() { if (Ok) { Ok = false; try { nvmlShutdown(); } catch { } } }
    }
}
