using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;

namespace Kelvin.Rec
{
    public sealed class Display
    {
        public int Adapter, Output;          // DXGI indexes, what ffmpeg's d3d11va/ddagrab want
        public string Device, AdapterName;   // \\.\DISPLAY1, "NVIDIA GeForce GTX 1650"
        public uint Vendor;                  // 0x10DE NVIDIA, 0x8086 Intel, 0x1002 AMD
        public int Left, Top, Width, Height;
        public bool Primary => Left == 0 && Top == 0;
        public string Label => $"{(Primary ? "Ana ekran" : "Ekran")} {Width}×{Height} · {Short(AdapterName)}";
        static string Short(string n) => (n ?? "").Replace("NVIDIA ", "").Replace("(R)", "").Replace("Intel ", "Intel ").Trim();
    }

    /// <summary>Which monitor hangs off which GPU, via DXGI (raw vtable calls, no extra libraries).</summary>
    public static class Displays
    {
        [DllImport("dxgi.dll")] static extern int CreateDXGIFactory1(ref Guid riid, out IntPtr factory);

        [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate int EnumFn(IntPtr self, uint index, out IntPtr obj);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate int DescFn(IntPtr self, IntPtr desc);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate uint ReleaseFn(IntPtr self);

        static T Slot<T>(IntPtr obj, int slot) where T : class =>
            Marshal.GetDelegateForFunctionPointer(Marshal.ReadIntPtr(Marshal.ReadIntPtr(obj), slot * IntPtr.Size), typeof(T)) as T;

        static void Release(IntPtr obj) { if (obj != IntPtr.Zero) Slot<ReleaseFn>(obj, 2)(obj); }

        public static List<Display> List()
        {
            var result = new List<Display>();
            var iid = new Guid("770aae78-f26f-4dba-a829-253c83d1b387"); // IDXGIFactory1
            if (CreateDXGIFactory1(ref iid, out IntPtr factory) != 0) return result;
            IntPtr desc = Marshal.AllocHGlobal(512);
            try
            {
                for (uint a = 0; ; a++)
                {
                    if (Slot<EnumFn>(factory, 12)(factory, a, out IntPtr adapter) != 0) break; // EnumAdapters1
                    try
                    {
                        if (Slot<DescFn>(adapter, 8)(adapter, desc) != 0) continue;            // GetDesc
                        string name = Marshal.PtrToStringUni(desc);
                        uint vendor = (uint)Marshal.ReadInt32(desc, 256);
                        for (uint o = 0; ; o++)
                        {
                            if (Slot<EnumFn>(adapter, 7)(adapter, o, out IntPtr output) != 0) break; // EnumOutputs
                            try
                            {
                                if (Slot<DescFn>(output, 7)(output, desc) != 0) continue;      // GetDesc
                                int l = Marshal.ReadInt32(desc, 64), t = Marshal.ReadInt32(desc, 68), r = Marshal.ReadInt32(desc, 72), b = Marshal.ReadInt32(desc, 76);
                                result.Add(new Display
                                {
                                    Adapter = (int)a, Output = (int)o, Device = Marshal.PtrToStringUni(desc), AdapterName = name, Vendor = vendor,
                                    Left = l, Top = t, Width = r - l, Height = b - t,
                                });
                            }
                            finally { Release(output); }
                        }
                    }
                    finally { Release(adapter); }
                }
            }
            finally { Marshal.FreeHGlobal(desc); Release(factory); }
            result.Sort((x, y) => (y.Primary ? 1 : 0) - (x.Primary ? 1 : 0));
            return result;
        }
    }
}
