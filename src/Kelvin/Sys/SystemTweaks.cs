using System;
using System.Diagnostics;
using System.Linq;
using System.ServiceProcess;
using Microsoft.Win32;

namespace Kelvin.Sys
{
    /// <summary>Windows power mode slider (Settings › System › Power › Power mode).</summary>
    public static class WinPower
    {
        public static readonly Guid Efficiency = new Guid("961cc777-2547-4f9d-8174-7d86181b8a7a");
        public static readonly Guid Balanced = Guid.Empty;
        public static readonly Guid Performance = new Guid("ded574b5-45a0-4f42-8737-46345c09c238");

        public static bool Set(int level)
        {
            var g = level <= 0 ? Efficiency : level == 1 ? Balanced : Performance;
            try { return Native.PowerSetActiveOverlayScheme(ref g) == 0; } catch { return false; }
        }

        public static int Get()
        {
            try
            {
                if (Native.PowerGetActualOverlayScheme(out var g) != 0) return -1;
                return g == Efficiency ? 0 : g == Performance ? 2 : 1;
            }
            catch { return -1; }
        }

        public static int FromAsusMode(int asus) => asus == Hw.AsusAcpi.Turbo ? 2 : asus == Hw.AsusAcpi.Silent ? 0 : 1;
    }

    /// <summary>Classic power plans (Control Panel › Power Options).</summary>
    public static class PowerPlans
    {
        public sealed class Plan { public Guid Id; public string Name; public bool Active; }

        public static System.Collections.Generic.List<Plan> List()
        {
            var list = new System.Collections.Generic.List<Plan>();
            var psi = new ProcessStartInfo("powercfg.exe", "/list") { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, StandardOutputEncoding = System.Text.Encoding.GetEncoding(System.Globalization.CultureInfo.CurrentCulture.TextInfo.OEMCodePage) };
            using (var p = Process.Start(psi))
            {
                string output = p.StandardOutput.ReadToEnd();
                p.WaitForExit(5000);
                foreach (System.Text.RegularExpressions.Match m in System.Text.RegularExpressions.Regex.Matches(output, @"([0-9a-f]{8}-[0-9a-f-]{27})\s+\((.+?)\)\s*(\*)?", System.Text.RegularExpressions.RegexOptions.IgnoreCase))
                    list.Add(new Plan { Id = new Guid(m.Groups[1].Value), Name = m.Groups[2].Value.Trim(), Active = m.Groups[3].Success });
            }
            return list;
        }

        public static bool Activate(Guid id)
        {
            var psi = new ProcessStartInfo("powercfg.exe", "/setactive " + id) { UseShellExecute = false, CreateNoWindow = true };
            using (var p = Process.Start(psi)) { p.WaitForExit(5000); return p.ExitCode == 0; }
        }
    }

    /// <summary>Settings › Display › Graphics: which GPU an app uses. 2 = high performance.</summary>
    public static class GpuPreference
    {
        const string Key = @"Software\Microsoft\DirectX\UserGpuPreferences";

        public static void Set(string exePath, bool highPerf)
        {
            if (string.IsNullOrEmpty(exePath)) return;
            using (var k = Registry.CurrentUser.CreateSubKey(Key))
            {
                if (highPerf) k.SetValue(exePath, "GpuPreference=2;");
                else if (k.GetValue(exePath) != null) k.DeleteValue(exePath, false);
            }
        }

        public static bool Get(string exePath)
        {
            if (string.IsNullOrEmpty(exePath)) return false;
            using (var k = Registry.CurrentUser.OpenSubKey(Key))
                return (k?.GetValue(exePath) as string)?.Contains("GpuPreference=2") == true;
        }
    }

    /// <summary>
    /// Armoury Crate's background services. Stopping them stops the constant updates and
    /// mode fights; the ACPI driver Kelvin talks to is a driver and stays untouched.
    /// </summary>
    public static class AsusServices
    {
        public static readonly string[] Names =
        {
            "ArmouryCrateService", "AsusAppService", "ASUSSoftwareManager", "ASUSSwitch", "ASUSSystemAnalysis",
            "ASUSSystemDiagnosis", "AsusCertService", "ASUSOptimization", "ROG Live Service", "ASUSLinkNear", "ASUSLinkRemote",
            "AsusUpdateCheck", "ArmouryCrateControlInterface",
        };

        public static int Running()
        {
            int n = 0;
            foreach (var s in ServiceController.GetServices())
                using (s)
                    if (Names.Contains(s.ServiceName, StringComparer.OrdinalIgnoreCase) && s.Status == ServiceControllerStatus.Running) n++;
            return n;
        }

        /// <summary>Runs elevated through one UAC prompt: stop + manual, or back to automatic + start.</summary>
        public static bool Toggle(bool disable)
        {
            var sb = new System.Text.StringBuilder();
            foreach (var n in Names)
            {
                if (disable) sb.Append($"sc.exe stop \"{n}\" & sc.exe config \"{n}\" start= demand & ");
                else sb.Append($"sc.exe config \"{n}\" start= auto & sc.exe start \"{n}\" & ");
            }
            sb.Append("exit /b 0");
            try
            {
                var psi = new ProcessStartInfo("cmd.exe", "/c " + sb) { UseShellExecute = true, Verb = "runas", WindowStyle = ProcessWindowStyle.Hidden };
                using (var p = Process.Start(psi)) p.WaitForExit(60000);
                return true;
            }
            catch { return false; } // UAC declined
        }
    }

    /// <summary>Start with Windows through an elevated scheduled task: no UAC prompt at logon.</summary>
    public static class Autostart
    {
        const string Task = "Kelvin";

        public static bool Enabled()
        {
            var psi = new ProcessStartInfo("schtasks.exe", $"/Query /TN \"{Task}\"") { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true };
            using (var p = Process.Start(psi)) { p.WaitForExit(5000); return p.ExitCode == 0; }
        }

        public static bool Set(bool on)
        {
            string args = $"/Delete /F /TN \"{Task}\"";
            string xmlPath = null;
            if (on)
            {
                // XML instead of plain /Create: schtasks' defaults would skip the task on battery power.
                string exe = Process.GetCurrentProcess().MainModule.FileName;
                string user = System.Security.Principal.WindowsIdentity.GetCurrent().Name;
                string xml = $@"<?xml version=""1.0"" encoding=""UTF-16""?>
<Task version=""1.2"" xmlns=""http://schemas.microsoft.com/windows/2004/02/mit/task"">
  <Triggers><LogonTrigger><Enabled>true</Enabled><UserId>{System.Security.SecurityElement.Escape(user)}</UserId><Delay>PT5S</Delay></LogonTrigger></Triggers>
  <Principals><Principal id=""Author""><UserId>{System.Security.SecurityElement.Escape(user)}</UserId><LogonType>InteractiveToken</LogonType><RunLevel>HighestAvailable</RunLevel></Principal></Principals>
  <Settings>
    <MultipleInstancesPolicy>IgnoreNew</MultipleInstancesPolicy>
    <DisallowStartIfOnBatteries>false</DisallowStartIfOnBatteries>
    <StopIfGoingOnBatteries>false</StopIfGoingOnBatteries>
    <ExecutionTimeLimit>PT0S</ExecutionTimeLimit>
    <Priority>5</Priority>
  </Settings>
  <Actions Context=""Author""><Exec><Command>{System.Security.SecurityElement.Escape(exe)}</Command><Arguments>--tray</Arguments></Exec></Actions>
</Task>";
                xmlPath = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "kelvin-task.xml");
                System.IO.File.WriteAllText(xmlPath, xml, System.Text.Encoding.Unicode);
                args = $"/Create /F /TN \"{Task}\" /XML \"{xmlPath}\"";
            }
            var psi = new ProcessStartInfo("schtasks.exe", args) { CreateNoWindow = true, WindowStyle = ProcessWindowStyle.Hidden };
            if (Native.IsElevated()) psi.UseShellExecute = false;
            else { psi.UseShellExecute = true; psi.Verb = "runas"; }
            try { using (var p = Process.Start(psi)) { p.WaitForExit(15000); return p.ExitCode == 0; } }
            catch { return false; }
            finally { if (xmlPath != null) try { System.IO.File.Delete(xmlPath); } catch { } }
        }
    }
}
