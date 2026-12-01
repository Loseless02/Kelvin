using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;

namespace Kelvin.Hw
{
    /// <summary>
    /// Thin PDH wrapper. .NET's PerformanceCounter re-reads a whole category blob on
    /// every NextValue (tens of ms of CPU and MBs of garbage); PDH reads just our counters.
    /// </summary>
    public sealed class Pdh : IDisposable
    {
        [DllImport("pdh.dll", CharSet = CharSet.Unicode)] static extern int PdhOpenQuery(string source, IntPtr user, out IntPtr query);
        [DllImport("pdh.dll", CharSet = CharSet.Unicode)] static extern int PdhAddEnglishCounter(IntPtr query, string path, IntPtr user, out IntPtr counter);
        [DllImport("pdh.dll")] static extern int PdhCollectQueryData(IntPtr query);
        [DllImport("pdh.dll")] static extern int PdhGetFormattedCounterValue(IntPtr counter, uint format, IntPtr type, out Value value);
        [DllImport("pdh.dll")] static extern int PdhCloseQuery(IntPtr query);
        [DllImport("pdh.dll", CharSet = CharSet.Unicode)]
        static extern int PdhExpandWildCardPath(string source, string wildcard, char[] list, ref uint length, uint flags);

        [StructLayout(LayoutKind.Explicit)]
        struct Value { [FieldOffset(0)] public uint Status; [FieldOffset(8)] public double Double; }

        const uint Double = 0x200, NoCap100 = 0x8000;
        readonly IntPtr query;
        readonly List<IntPtr> counters = new List<IntPtr>();

        public Pdh() { PdhOpenQuery(null, IntPtr.Zero, out query); }

        /// <returns>Counter index, or -1 if this machine does not have it.</returns>
        public int Add(string path)
        {
            if (query == IntPtr.Zero || PdhAddEnglishCounter(query, path, IntPtr.Zero, out IntPtr c) != 0) return -1;
            counters.Add(c);
            return counters.Count - 1;
        }

        /// <summary>Concrete paths for a wildcard like \Thermal Zone Information(*)\Temperature.</summary>
        public static List<string> Expand(string wildcard)
        {
            var result = new List<string>();
            uint len = 0;
            PdhExpandWildCardPath(null, wildcard, null, ref len, 0);
            if (len == 0) return result;
            var buf = new char[len];
            if (PdhExpandWildCardPath(null, wildcard, buf, ref len, 0) != 0) return result;
            foreach (var s in new string(buf).Split('\0')) if (s.Length > 0) result.Add(s);
            return result;
        }

        public void Collect() { if (query != IntPtr.Zero) PdhCollectQueryData(query); }

        public double Get(int index)
        {
            if (index < 0 || index >= counters.Count) return double.NaN;
            return PdhGetFormattedCounterValue(counters[index], Double | NoCap100, IntPtr.Zero, out var v) == 0 && v.Status <= 1 ? v.Double : double.NaN;
        }

        public void Dispose() { if (query != IntPtr.Zero) PdhCloseQuery(query); }
    }
}
