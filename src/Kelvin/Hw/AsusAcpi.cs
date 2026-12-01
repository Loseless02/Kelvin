using System;
using Microsoft.Win32.SafeHandles;

namespace Kelvin.Hw
{
    /// <summary>
    /// Talks to the ASUS System Control Interface driver (\\.\ATKACPI), the same
    /// channel Armoury Crate uses. Works without admin rights.
    /// </summary>
    public sealed class AsusAcpi : IDisposable
    {
        const uint Ioctl = 0x0022240C;
        const uint DSTS = 0x53545344; // read
        const uint DEVS = 0x53564544; // write

        public const uint CpuFan = 0x00110013, GpuFan = 0x00110014, MidFan = 0x00110031;
        public const uint PerformanceMode = 0x00120075, VivoBookMode = 0x00110019;
        public const uint BatteryLimit = 0x00120057;
        public const uint CpuFanCurve = 0x00110024, GpuFanCurve = 0x00110025;
        public const uint TempCpu = 0x00120094, TempGpu = 0x00120097;

        // ASUS mode numbers
        public const int Balanced = 0, Turbo = 1, Silent = 2;

        readonly SafeFileHandle handle;
        readonly object gate = new object();

        public AsusAcpi()
        {
            handle = Native.CreateFile(@"\\.\ATKACPI", 0xC0000000, 3, IntPtr.Zero, 3, 0x80, IntPtr.Zero);
        }

        public bool Connected => handle != null && !handle.IsInvalid;

        byte[] Call(uint method, byte[] args)
        {
            var buf = new byte[8 + args.Length];
            BitConverter.GetBytes(method).CopyTo(buf, 0);
            BitConverter.GetBytes((uint)args.Length).CopyTo(buf, 4);
            args.CopyTo(buf, 8);
            var output = new byte[16];
            if (!Connected) return output;
            lock (gate) Native.DeviceIoControl(handle, Ioctl, buf, (uint)buf.Length, output, (uint)output.Length, out _, IntPtr.Zero);
            return output;
        }

        public byte[] Get(uint device, uint arg = 0)
        {
            var args = new byte[8];
            BitConverter.GetBytes(device).CopyTo(args, 0);
            BitConverter.GetBytes(arg).CopyTo(args, 4);
            return Call(DSTS, args);
        }

        /// <returns>1 when the firmware accepted the value.</returns>
        public int Set(uint device, int value)
        {
            var args = new byte[8];
            BitConverter.GetBytes(device).CopyTo(args, 0);
            BitConverter.GetBytes(value).CopyTo(args, 4);
            return BitConverter.ToInt32(Call(DEVS, args), 0);
        }

        public int Set(uint device, byte[] data)
        {
            var args = new byte[4 + data.Length];
            BitConverter.GetBytes(device).CopyTo(args, 0);
            data.CopyTo(args, 4);
            return BitConverter.ToInt32(Call(DEVS, args), 0);
        }

        /// <summary>Fan speed in RPM, or -1 when this fan does not exist.</summary>
        public int FanRpm(uint fan)
        {
            if (!Connected) return -1;
            var b = Get(fan);
            int v = b[0] | (b[1] << 8);
            if (v > 120) return -1; // firmware reports hundreds of RPM, 0..~80
            return v * 100;
        }

        /// <summary>Fan curves exist on 2021+ models; older ones return zeros.</summary>
        public bool SupportsFanCurves()
        {
            if (!Connected) return false;
            var b = Get(CpuFanCurve);
            for (int i = 0; i < 16; i++) if (b[i] != 0) return true;
            return false;
        }

        public bool SetMode(int mode)
        {
            if (Set(PerformanceMode, mode) == 1) return true;
            // VivoBooks swap Turbo and Silent
            int vivo = mode == Turbo ? Silent : mode == Silent ? Turbo : mode;
            return Set(VivoBookMode, vivo) == 1;
        }

        public bool SetBatteryLimit(int percent) => Set(BatteryLimit, Math.Max(40, Math.Min(100, percent))) == 1;

        public void Dispose() => handle?.Dispose();
    }
}
