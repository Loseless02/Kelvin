using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;

namespace Kelvin.Rec
{
    public sealed class AudioDevice
    {
        public string Id, Name;
        public bool IsDefault;
    }

    /// <summary>
    /// Core Audio (WASAPI) without NAudio. Kelvin only ever *reads* from devices; it never
    /// changes the Windows default speaker or microphone.
    /// </summary>
    public static class Wasapi
    {
        public const int Render = 0, Capture = 1;

        [ComImport, Guid("BCDE0395-E52F-467C-8E3D-C4579291692E")] class MMDeviceEnumeratorCo { }

        [ComImport, Guid("A95664D2-9614-4F35-A746-DE8DB63617E6"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IMMDeviceEnumerator
        {
            [PreserveSig] int EnumAudioEndpoints(int flow, uint mask, out IMMDeviceCollection devices);
            [PreserveSig] int GetDefaultAudioEndpoint(int flow, int role, out IMMDevice device);
            [PreserveSig] int GetDevice([MarshalAs(UnmanagedType.LPWStr)] string id, out IMMDevice device);
        }

        [ComImport, Guid("0BD7A1BE-7A1A-44DB-8397-CC5392387B5E"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IMMDeviceCollection
        {
            [PreserveSig] int GetCount(out uint count);
            [PreserveSig] int Item(uint index, out IMMDevice device);
        }

        [ComImport, Guid("D666063F-1587-4E43-81F1-B948E807363F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        internal interface IMMDevice
        {
            [PreserveSig] int Activate(ref Guid iid, uint ctx, IntPtr par, [MarshalAs(UnmanagedType.IUnknown)] out object iface);
            [PreserveSig] int OpenPropertyStore(uint access, out IPropertyStore store);
            [PreserveSig] int GetId([MarshalAs(UnmanagedType.LPWStr)] out string id);
            [PreserveSig] int GetState(out uint state);
        }

        [ComImport, Guid("886d8eeb-8cf2-4446-8d02-cdba1dbdcf99"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        internal interface IPropertyStore
        {
            [PreserveSig] int GetCount(out uint count);
            [PreserveSig] int GetAt(uint index, out PropertyKey key);
            [PreserveSig] int GetValue(ref PropertyKey key, out PropVariant value);
        }

        [StructLayout(LayoutKind.Sequential)] internal struct PropertyKey { public Guid Fmt; public uint Pid; }
        [StructLayout(LayoutKind.Explicit, Size = 24)] internal struct PropVariant { [FieldOffset(0)] public ushort Vt; [FieldOffset(8)] public IntPtr Ptr; }
        [DllImport("ole32.dll")] static extern int PropVariantClear(ref PropVariant v);

        [ComImport, Guid("1CB9AD4C-DBFA-4c32-B178-C2F568A703B2"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        internal interface IAudioClient
        {
            [PreserveSig] int Initialize(int shareMode, uint flags, long bufferDuration, long periodicity, IntPtr format, IntPtr session);
            [PreserveSig] int GetBufferSize(out uint frames);
            [PreserveSig] int GetStreamLatency(out long latency);
            [PreserveSig] int GetCurrentPadding(out uint padding);
            [PreserveSig] int IsFormatSupported(int shareMode, IntPtr format, out IntPtr closest);
            [PreserveSig] int GetMixFormat(out IntPtr format);
            [PreserveSig] int GetDevicePeriod(out long def, out long min);
            [PreserveSig] int Start();
            [PreserveSig] int Stop();
            [PreserveSig] int Reset();
            [PreserveSig] int SetEventHandle(IntPtr handle);
            [PreserveSig] int GetService(ref Guid iid, [MarshalAs(UnmanagedType.IUnknown)] out object service);
        }

        [ComImport, Guid("C8ADBD64-E71E-48a0-A4DE-185C395CD317"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        internal interface IAudioCaptureClient
        {
            [PreserveSig] int GetBuffer(out IntPtr data, out uint frames, out uint flags, out ulong devicePosition, out ulong qpcPosition);
            [PreserveSig] int ReleaseBuffer(uint frames);
            [PreserveSig] int GetNextPacketSize(out uint frames);
        }

        static IMMDeviceEnumerator Enumerator() => (IMMDeviceEnumerator)new MMDeviceEnumeratorCo();

        static string Name(IMMDevice d)
        {
            if (d.OpenPropertyStore(0, out var store) != 0) return "?";
            var key = new PropertyKey { Fmt = new Guid("a45c254e-df1c-4efd-8020-67d146a850e0"), Pid = 14 }; // PKEY_Device_FriendlyName
            if (store.GetValue(ref key, out var v) != 0) return "?";
            string s = v.Vt == 31 ? Marshal.PtrToStringUni(v.Ptr) : "?";
            PropVariantClear(ref v);
            return s;
        }

        /// <summary>Active devices; call from an MTA thread (Task.Run).</summary>
        public static List<AudioDevice> List(int flow)
        {
            var list = new List<AudioDevice>();
            var en = Enumerator();
            string def = null;
            if (en.GetDefaultAudioEndpoint(flow, 0, out var d) == 0) d.GetId(out def);
            if (en.EnumAudioEndpoints(flow, 1, out var col) != 0) return list; // DEVICE_STATE_ACTIVE
            col.GetCount(out uint n);
            for (uint i = 0; i < n; i++)
            {
                if (col.Item(i, out var dev) != 0) continue;
                dev.GetId(out string id);
                list.Add(new AudioDevice { Id = id, Name = Name(dev), IsDefault = id == def });
            }
            return list;
        }

        internal static IMMDevice Get(string id, int flow)
        {
            var en = Enumerator();
            IMMDevice d;
            if (!string.IsNullOrEmpty(id) && en.GetDevice(id, out d) == 0) return d;
            return en.GetDefaultAudioEndpoint(flow, 0, out d) == 0 ? d : null;
        }
    }

    /// <summary>
    /// One WASAPI input (a microphone, or "what you hear" via loopback) converted to
    /// 48 kHz stereo float. Poll Read() from the thread that created it.
    /// </summary>
    public sealed class AudioSource : IDisposable
    {
        public const int OutRate = 48000;
        readonly Wasapi.IAudioClient client;
        readonly Wasapi.IAudioCaptureClient capture;
        readonly int rate, channels, bits;
        readonly bool isFloat;
        public string Name { get; }
        public float Volume = 1f;

        // resampler state
        double pos;
        float lastL, lastR;
        readonly List<float> tmp = new List<float>(4096);

        public AudioSource(string deviceId, bool loopback)
        {
            var dev = Wasapi.Get(deviceId, loopback ? Wasapi.Render : Wasapi.Capture) ?? throw new InvalidOperationException("Ses cihazı bulunamadı");
            dev.GetId(out string id);
            Name = id;
            var iid = new Guid("1CB9AD4C-DBFA-4c32-B178-C2F568A703B2");
            Marshal.ThrowExceptionForHR(dev.Activate(ref iid, 23 /* CLSCTX_ALL */, IntPtr.Zero, out object o));
            client = (Wasapi.IAudioClient)o;
            Marshal.ThrowExceptionForHR(client.GetMixFormat(out IntPtr fmt));
            try
            {
                channels = Marshal.ReadInt16(fmt, 2);
                rate = Marshal.ReadInt32(fmt, 4);
                bits = Marshal.ReadInt16(fmt, 14);
                int tag = (ushort)Marshal.ReadInt16(fmt, 0);
                isFloat = tag == 3 || (tag == 0xFFFE && Marshal.PtrToStructure<Guid>(fmt + 24) == new Guid("00000003-0000-0010-8000-00aa00389b71"));
                Marshal.ThrowExceptionForHR(client.Initialize(0, loopback ? 0x00020000u : 0u, 2_000_000 /* 200 ms */, 0, fmt, IntPtr.Zero));
            }
            finally { Marshal.FreeCoTaskMem(fmt); }
            var ciid = new Guid("C8ADBD64-E71E-48a0-A4DE-185C395CD317");
            Marshal.ThrowExceptionForHR(client.GetService(ref ciid, out object c));
            capture = (Wasapi.IAudioCaptureClient)c;
            Marshal.ThrowExceptionForHR(client.Start());
        }

        /// <summary>Drains everything the device has and appends 48 kHz stereo frames to dst.</summary>
        public void Read(FloatQueue dst)
        {
            while (capture.GetNextPacketSize(out uint packet) == 0 && packet > 0)
            {
                if (capture.GetBuffer(out IntPtr data, out uint frames, out uint flags, out _, out _) != 0) return;
                tmp.Clear();
                bool silent = (flags & 0x2) != 0;
                int samples = (int)frames * channels;
                if (!silent) Convert(data, samples);
                for (int i = 0; i < frames; i++)
                {
                    float l = 0, r = 0;
                    if (!silent)
                    {
                        l = conv[i * channels];
                        r = channels > 1 ? conv[i * channels + 1] : l;
                    }
                    tmp.Add(l * Volume); tmp.Add(r * Volume);
                }
                capture.ReleaseBuffer(frames);
                Resample(dst);
            }
        }

        float[] conv = new float[0];
        short[] pcm16 = new short[0];
        int[] pcm32 = new int[0];

        /// <summary>Device samples into conv[] as floats (one bulk copy per packet).</summary>
        void Convert(IntPtr data, int samples)
        {
            if (conv.Length < samples) conv = new float[samples];
            if (isFloat && bits == 32) { Marshal.Copy(data, conv, 0, samples); return; }
            if (bits == 16)
            {
                if (pcm16.Length < samples) pcm16 = new short[samples];
                Marshal.Copy(data, pcm16, 0, samples);
                for (int i = 0; i < samples; i++) conv[i] = pcm16[i] / 32768f;
                return;
            }
            if (bits == 32)
            {
                if (pcm32.Length < samples) pcm32 = new int[samples];
                Marshal.Copy(data, pcm32, 0, samples);
                for (int i = 0; i < samples; i++) conv[i] = pcm32[i] / 2147483648f;
                return;
            }
            for (int i = 0; i < samples; i++)
            {
                if (bits == 24) { int b0 = Marshal.ReadByte(data, i * 3), b1 = Marshal.ReadByte(data, i * 3 + 1), b2 = (sbyte)Marshal.ReadByte(data, i * 3 + 2); conv[i] = ((b2 << 16) | (b1 << 8) | b0) / 8388608f; }
                else conv[i] = 0;
            }
        }

        void Resample(FloatQueue dst)
        {
            int n = tmp.Count / 2;
            if (n == 0) return;
            if (rate == OutRate) { for (int i = 0; i < tmp.Count; i++) dst.Add(tmp[i]); lastL = tmp[tmp.Count - 2]; lastR = tmp[tmp.Count - 1]; return; }
            // Linear interpolation; frame -1 is the previous packet's last frame.
            double step = (double)rate / OutRate;
            while (pos < n - 1)
            {
                int i = (int)Math.Floor(pos);
                double f = pos - i;
                float l0 = i < 0 ? lastL : tmp[i * 2], r0 = i < 0 ? lastR : tmp[i * 2 + 1];
                float l1 = tmp[(i + 1) * 2], r1 = tmp[(i + 1) * 2 + 1];
                dst.Add((float)(l0 + (l1 - l0) * f));
                dst.Add((float)(r0 + (r1 - r0) * f));
                pos += step;
            }
            pos -= n;
            lastL = tmp[(n - 1) * 2]; lastR = tmp[(n - 1) * 2 + 1];
        }

        public void Dispose()
        {
            try { client?.Stop(); } catch { }
            if (capture != null) Marshal.ReleaseComObject(capture);
            if (client != null) Marshal.ReleaseComObject(client);
        }
    }

    /// <summary>Growable ring of interleaved stereo floats.</summary>
    public sealed class FloatQueue
    {
        float[] buf = new float[48000 * 2];
        int head, count;
        public int Frames => count / 2;

        public void Add(float v)
        {
            if (count == buf.Length)
            {
                var n = new float[buf.Length * 2];
                for (int i = 0; i < count; i++) n[i] = buf[(head + i) % buf.Length];
                buf = n; head = 0;
            }
            buf[(head + count) % buf.Length] = v;
            count++;
        }

        public float Take() { float v = buf[head]; head = (head + 1) % buf.Length; count--; return v; }

        public void DropFrames(int frames) { int n = Math.Min(count, frames * 2); head = (head + n) % buf.Length; count -= n; }
    }
}
