using System;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using Microsoft.Win32.SafeHandles;

namespace Kelvin.Rec
{
    /// <summary>
    /// Runs a helper (ffmpeg) without admin rights even when Kelvin itself is elevated.
    /// ffmpeg may live in a folder the user can write to; launching it elevated would let any
    /// program that drops an ffmpeg.exe there skip the UAC prompt.
    /// </summary>
    public sealed class Child : IDisposable
    {
        public Process Process { get; private set; }
        public Stream StdIn { get; private set; }
        public event Action<string> ErrorLine;

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        struct STARTUPINFO
        {
            public int cb; public string lpReserved, lpDesktop, lpTitle;
            public int dwX, dwY, dwXSize, dwYSize, dwXCountChars, dwYCountChars, dwFillAttribute, dwFlags;
            public short wShowWindow, cbReserved2; public IntPtr lpReserved2, hStdInput, hStdOutput, hStdError;
        }
        [StructLayout(LayoutKind.Sequential)] struct PROCESS_INFORMATION { public IntPtr hProcess, hThread; public int dwProcessId, dwThreadId; }
        [StructLayout(LayoutKind.Sequential)] struct SECURITY_ATTRIBUTES { public int nLength; public IntPtr lpSecurityDescriptor; public bool bInheritHandle; }
        [StructLayout(LayoutKind.Sequential)] struct TOKEN_MANDATORY_LABEL { public IntPtr Sid; public uint Attributes; }

        [DllImport("advapi32.dll", SetLastError = true)] static extern bool OpenProcessToken(IntPtr process, uint access, out IntPtr token);
        [DllImport("advapi32.dll", SetLastError = true)] static extern bool SaferCreateLevel(uint scope, uint level, uint flags, out IntPtr handle, IntPtr reserved);
        [DllImport("advapi32.dll", SetLastError = true)] static extern bool SaferComputeTokenFromLevel(IntPtr level, IntPtr inToken, out IntPtr outToken, uint flags, IntPtr reserved);
        [DllImport("advapi32.dll", SetLastError = true)] static extern bool SaferCloseLevel(IntPtr level);
        [DllImport("advapi32.dll", SetLastError = true)] static extern bool SetTokenInformation(IntPtr token, int cls, ref TOKEN_MANDATORY_LABEL info, int len);
        [DllImport("advapi32.dll", SetLastError = true, CharSet = CharSet.Unicode)] static extern bool ConvertStringSidToSid(string sid, out IntPtr psid);
        [DllImport("advapi32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        static extern bool CreateProcessAsUser(IntPtr token, string app, StringBuilder cmd, IntPtr pa, IntPtr ta, bool inherit, uint flags, IntPtr env, string dir, ref STARTUPINFO si, out PROCESS_INFORMATION pi);
        [DllImport("kernel32.dll", SetLastError = true)] static extern bool CreatePipe(out IntPtr read, out IntPtr write, ref SECURITY_ATTRIBUTES sa, int size);
        [DllImport("kernel32.dll", SetLastError = true)] static extern bool SetHandleInformation(IntPtr h, uint mask, uint flags);
        [DllImport("kernel32.dll")] static extern IntPtr LocalFree(IntPtr p);

        public static Child Start(string exe, string args, bool withStdin)
        {
            var c = new Child();
            if (!Native.IsElevated()) c.StartNormal(exe, args, withStdin);
            else c.StartRestricted(exe, args, withStdin);
            try { AssignProcessToJobObject(Job.Value, c.Process.Handle); } catch { }
            return c;
        }

        // A job that dies with Kelvin: if Kelvin crashes or is killed, ffmpeg does not keep recording.
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] static extern IntPtr CreateJobObject(IntPtr sa, string name);
        [DllImport("kernel32.dll")] static extern bool SetInformationJobObject(IntPtr job, int cls, IntPtr info, int len);
        [DllImport("kernel32.dll")] static extern bool AssignProcessToJobObject(IntPtr job, IntPtr process);

        static readonly Lazy<IntPtr> Job = new Lazy<IntPtr>(() =>
        {
            IntPtr job = CreateJobObject(IntPtr.Zero, null);
            const int size = 144; // JOBOBJECT_EXTENDED_LIMIT_INFORMATION on x64
            IntPtr info = Marshal.AllocHGlobal(size);
            try
            {
                for (int i = 0; i < size; i += 4) Marshal.WriteInt32(info, i, 0);
                Marshal.WriteInt32(info, 16, 0x2000); // BasicLimitInformation.LimitFlags = KILL_ON_JOB_CLOSE
                SetInformationJobObject(job, 9 /* ExtendedLimitInformation */, info, size);
            }
            finally { Marshal.FreeHGlobal(info); }
            return job;
        });

        void StartNormal(string exe, string args, bool withStdin)
        {
            var psi = new ProcessStartInfo(exe, args)
            {
                UseShellExecute = false, CreateNoWindow = true, RedirectStandardInput = withStdin, RedirectStandardError = true, StandardErrorEncoding = Encoding.UTF8,
            };
            Process = Process.Start(psi);
            Process.ErrorDataReceived += (o, e) => { if (e.Data != null) ErrorLine?.Invoke(e.Data); };
            Process.BeginErrorReadLine();
            if (withStdin) StdIn = Process.StandardInput.BaseStream;
        }

        void StartRestricted(string exe, string args, bool withStdin)
        {
            const uint CREATE_NO_WINDOW = 0x08000000, STARTF_USESTDHANDLES = 0x100;
            IntPtr token = IntPtr.Zero, inR = IntPtr.Zero, inW = IntPtr.Zero, errR = IntPtr.Zero, errW = IntPtr.Zero, sid = IntPtr.Zero;
            try
            {
                // "Normal user" Safer level (what runas /trustlevel:0x20000 does): admin group made
                // deny-only and a default DACL the child can use, then medium integrity on top.
                if (!SaferCreateLevel(2 /* SCOPEID_USER */, 0x20000 /* LEVELID_NORMALUSER */, 1 /* LEVEL_OPEN */, out IntPtr level, IntPtr.Zero)) throw new Win32Exception();
                try { if (!SaferComputeTokenFromLevel(level, IntPtr.Zero, out token, 0, IntPtr.Zero)) throw new Win32Exception(); }
                finally { SaferCloseLevel(level); }
                if (!ConvertStringSidToSid("S-1-16-8192", out sid)) throw new Win32Exception();
                var label = new TOKEN_MANDATORY_LABEL { Sid = sid, Attributes = 0x20 /* SE_GROUP_INTEGRITY */ };
                if (!SetTokenInformation(token, 25 /* TokenIntegrityLevel */, ref label, Marshal.SizeOf(typeof(TOKEN_MANDATORY_LABEL)) + GetLength(sid))) throw new Win32Exception();

                var sa = new SECURITY_ATTRIBUTES { nLength = Marshal.SizeOf(typeof(SECURITY_ATTRIBUTES)), bInheritHandle = true };
                if (withStdin) { if (!CreatePipe(out inR, out inW, ref sa, 1 << 16)) throw new Win32Exception(); SetHandleInformation(inW, 1, 0); }
                if (!CreatePipe(out errR, out errW, ref sa, 1 << 16)) throw new Win32Exception();
                SetHandleInformation(errR, 1, 0);

                var si = new STARTUPINFO { cb = Marshal.SizeOf(typeof(STARTUPINFO)), dwFlags = (int)STARTF_USESTDHANDLES, hStdInput = inR, hStdOutput = errW, hStdError = errW };
                var cmd = new StringBuilder("\"" + exe + "\" " + args);
                if (!CreateProcessAsUser(token, null, cmd, IntPtr.Zero, IntPtr.Zero, true, CREATE_NO_WINDOW, IntPtr.Zero, null, ref si, out var pi)) throw new Win32Exception();
                Native.CloseHandle(pi.hThread);
                Process = Process.GetProcessById(pi.dwProcessId);
                Native.CloseHandle(pi.hProcess);

                if (withStdin) { StdIn = new FileStream(new SafeFileHandle(inW, true), FileAccess.Write, 1 << 16); inW = IntPtr.Zero; }
                var reader = new StreamReader(new FileStream(new SafeFileHandle(errR, true), FileAccess.Read, 4096), Encoding.UTF8);
                errR = IntPtr.Zero;
                new Thread(() =>
                {
                    try { string line; while ((line = reader.ReadLine()) != null) ErrorLine?.Invoke(line); } catch { }
                    reader.Dispose();
                }) { IsBackground = true, Name = "ffmpeg stderr" }.Start();
            }
            finally
            {
                // child has its own copies of the pipe ends it inherited
                if (inR != IntPtr.Zero) Native.CloseHandle(inR);
                if (errW != IntPtr.Zero) Native.CloseHandle(errW);
                if (inW != IntPtr.Zero) Native.CloseHandle(inW);
                if (errR != IntPtr.Zero) Native.CloseHandle(errR);
                if (token != IntPtr.Zero) Native.CloseHandle(token);
                if (sid != IntPtr.Zero) LocalFree(sid);
            }
        }

        [DllImport("advapi32.dll")] static extern int GetLengthSid(IntPtr sid);
        static int GetLength(IntPtr sid) => GetLengthSid(sid);

        public void Dispose()
        {
            try { StdIn?.Dispose(); } catch { }
            Process?.Dispose();
        }
    }

    /// <summary>Opens links and folders through the user's shell, never as admin.</summary>
    public static class Shell
    {
        public static void Open(string target)
        {
            try { Process.Start("explorer.exe", "\"" + target + "\""); } catch { }
        }

        public static bool Run(string exe, string args = "")
        {
            try { Process.Start(new ProcessStartInfo(exe, args) { UseShellExecute = true }); return true; } catch { return false; }
        }
    }
}
