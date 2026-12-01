using System;
using System.Runtime.InteropServices;

namespace Kelvin.Nv
{
    /// <summary>
    /// Per-game NVIDIA driver settings (what NVIDIA Control Panel's "Program Settings" writes),
    /// through the public NvAPI DRS interface. IDs and layouts come from NVIDIA's nvapi SDK headers.
    /// </summary>
    public static class NvDrs
    {
        public const uint FpsLimit = 0x10835002;      // FRL_FPS_ID, 0 = off
        public const uint PowerMode = 0x1057EB71;     // PREFERRED_PSTATE_ID: 0 adaptive, 1 prefer max, 5 optimal (default)
        public const uint VSync = 0x00A879CF;         // VSYNCMODE_ID
        public const uint PreRender = 0x007BA09E;     // PRERENDERLIMIT_ID: 0 app, 1 = "Low latency mode: On"
        public const uint VSyncApp = 0x60925292, VSyncOff = 0x08416747, VSyncOn = 0x47814940;
        public const uint TextureQuality = 0x00CE2691;   // QUALITY_ENHANCEMENTS_ID
        public static readonly uint[] TextureQualityValues = { 0xFFFFFFF6, 0x00000000, 0x0000000A, 0x00000014 };
        public const uint AnisoSelector = 0x10D2BB16, AnisoLevel = 0x101E61A9; // selector 1 = user level
        public const uint Fxaa = 0x1074C972;
        public const uint ShaderCache = 0x00198FFF;

        [DllImport("nvapi64.dll", EntryPoint = "nvapi_QueryInterface", CallingConvention = CallingConvention.Cdecl)]
        static extern IntPtr QueryInterface(uint id);

        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate int D0();
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate int DOut(out IntPtr h);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate int DSession(IntPtr s);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate int DFindApp(IntPtr s, IntPtr name, out IntPtr profile, IntPtr app);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate int DFindProfile(IntPtr s, IntPtr name, out IntPtr profile);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate int DCreateProfile(IntPtr s, IntPtr info, out IntPtr profile);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate int DCreateApp(IntPtr s, IntPtr profile, IntPtr app);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate int DSet(IntPtr s, IntPtr profile, IntPtr setting);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate int DGet(IntPtr s, IntPtr profile, uint id, IntPtr setting);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate int DDelSetting(IntPtr s, IntPtr profile, uint id);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate int DDelProfile(IntPtr s, IntPtr profile);

        static T Fn<T>(uint id) where T : class
        {
            IntPtr p = QueryInterface(id);
            if (p == IntPtr.Zero) throw new InvalidOperationException("NvAPI function missing: 0x" + id.ToString("X8"));
            return Marshal.GetDelegateForFunctionPointer(p, typeof(T)) as T;
        }

        const int StrBytes = 4096;          // NvAPI_UnicodeString = 2048 UTF-16 chars
        const int SettingSize = 12320;      // NVDRS_SETTING_V1, pack 4
        const int AppSize = 20492;          // NVDRS_APPLICATION_V4
        const int ProfileSize = 4116;       // NVDRS_PROFILE_V1
        static uint Ver(int size, int v) => (uint)size | ((uint)v << 16);

        static bool initialized;

        public static bool Available
        {
            get
            {
                try { Init(); return true; } catch { return false; }
            }
        }

        static void Init()
        {
            if (initialized) return;
            int rc = Fn<D0>(0x0150E828)(); // NvAPI_Initialize
            if (rc != 0) throw new InvalidOperationException("NvAPI_Initialize " + rc);
            initialized = true;
        }

        sealed class Session : IDisposable
        {
            public IntPtr H;
            public Session()
            {
                Init();
                Check(Fn<DOut>(0x0694D52E)(out H), "CreateSession");
                Check(Fn<DSession>(0x375DBD6B)(H), "LoadSettings");
            }
            public void Save() => Check(Fn<DSession>(0xFCBC7E14)(H), "SaveSettings");
            public void Dispose() { if (H != IntPtr.Zero) Fn<DSession>(0xDAD9CFF8)(H); H = IntPtr.Zero; }
        }

        static void Check(int rc, string what) { if (rc != 0) throw new InvalidOperationException(what + " hata " + rc); }

        static IntPtr Alloc(int size) { var p = Marshal.AllocHGlobal(size); for (int i = 0; i < size; i += 4) Marshal.WriteInt32(p, i, 0); return p; }

        static void WriteStr(IntPtr p, int offset, string s)
        {
            var chars = (s ?? "").ToCharArray();
            int n = Math.Min(chars.Length, 2047);
            for (int i = 0; i < n; i++) Marshal.WriteInt16(p, offset + i * 2, chars[i]);
            Marshal.WriteInt16(p, offset + n * 2, 0);
        }

        /// <summary>Finds the profile that owns exeName, creating "Kelvin - exe" when the driver has none.</summary>
        static IntPtr ProfileFor(Session s, string exeName, bool create)
        {
            IntPtr name = Alloc(StrBytes), app = Alloc(AppSize);
            try
            {
                WriteStr(name, 0, exeName);
                Marshal.WriteInt32(app, 0, (int)Ver(AppSize, 4));
                if (Fn<DFindApp>(0xEEE566B2)(s.H, name, out IntPtr prof, app) == 0 && prof != IntPtr.Zero) return prof;
                if (!create) return IntPtr.Zero;

                string profName = "Kelvin - " + exeName;
                WriteStr(name, 0, profName);
                if (Fn<DFindProfile>(0x7E4A9A0B)(s.H, name, out prof) != 0 || prof == IntPtr.Zero)
                {
                    IntPtr info = Alloc(ProfileSize);
                    try
                    {
                        Marshal.WriteInt32(info, 0, (int)Ver(ProfileSize, 1));
                        WriteStr(info, 4, profName);
                        Check(Fn<DCreateProfile>(0xCC176068)(s.H, info, out prof), "CreateProfile");
                    }
                    finally { Marshal.FreeHGlobal(info); }
                }
                for (int i = 0; i < AppSize; i += 4) Marshal.WriteInt32(app, i, 0);
                Marshal.WriteInt32(app, 0, (int)Ver(AppSize, 4));
                WriteStr(app, 8, exeName.ToLowerInvariant());
                Check(Fn<DCreateApp>(0x4347A9DE)(s.H, prof, app), "CreateApplication");
                return prof;
            }
            finally { Marshal.FreeHGlobal(name); Marshal.FreeHGlobal(app); }
        }

        /// <summary>value null = remove our override (back to driver default).</summary>
        public static void Apply(string exeName, params (uint Id, uint? Value)[] settings)
        {
            using (var s = new Session())
            {
                IntPtr prof = ProfileFor(s, exeName, true);
                IntPtr st = Alloc(SettingSize);
                try
                {
                    foreach (var (id, value) in settings)
                    {
                        if (value == null) { Fn<DDelSetting>(0xE4A26362)(s.H, prof, id); continue; }
                        for (int i = 0; i < SettingSize; i += 4) Marshal.WriteInt32(st, i, 0);
                        Marshal.WriteInt32(st, 0, (int)Ver(SettingSize, 1));
                        Marshal.WriteInt32(st, 4100, (int)id);       // settingId
                        Marshal.WriteInt32(st, 4104, 0);             // NVDRS_DWORD_TYPE
                        Marshal.WriteInt32(st, 8220, (int)value.Value); // u32CurrentValue
                        Check(Fn<DSet>(0x577DD202)(s.H, prof, st), "SetSetting 0x" + id.ToString("X"));
                    }
                }
                finally { Marshal.FreeHGlobal(st); }
                s.Save();
            }
        }

        /// <summary>Deletes the profile Kelvin created for exeName (never touches NVIDIA's own profiles).</summary>
        public static bool RemoveOwnProfile(string exeName)
        {
            using (var s = new Session())
            {
                IntPtr name = Alloc(StrBytes);
                try
                {
                    WriteStr(name, 0, "Kelvin - " + exeName);
                    if (Fn<DFindProfile>(0x7E4A9A0B)(s.H, name, out IntPtr prof) != 0 || prof == IntPtr.Zero) return false;
                    Check(Fn<DDelProfile>(0x17093206)(s.H, prof), "DeleteProfile");
                    s.Save();
                    return true;
                }
                finally { Marshal.FreeHGlobal(name); }
            }
        }

        /// <summary>Current DWORD value for the game, or null if the driver uses its default.</summary>
        public static uint? Read(string exeName, uint id)
        {
            using (var s = new Session())
            {
                IntPtr prof = ProfileFor(s, exeName, false);
                if (prof == IntPtr.Zero) return null;
                IntPtr st = Alloc(SettingSize);
                try
                {
                    Marshal.WriteInt32(st, 0, (int)Ver(SettingSize, 1));
                    if (Fn<DGet>(0x73BF8338)(s.H, prof, id, st) != 0) return null;
                    return (uint)Marshal.ReadInt32(st, 8220);
                }
                finally { Marshal.FreeHGlobal(st); }
            }
        }
    }
}
