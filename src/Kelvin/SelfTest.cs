using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using Kelvin.Hw;
using Kelvin.Nv;
using Kelvin.Sys;

namespace Kelvin
{
    /// <summary>
    /// `Kelvin.exe --selftest out.txt [--net] [--drs] [--fps]`: reads every sensor without
    /// opening a window and writes a report. Changes nothing on the machine except the
    /// --drs round trip on a dummy "KelvinSelfTest.exe" NVIDIA profile, which it deletes again.
    /// </summary>
    static class SelfTest
    {
        public static int Run(string[] args)
        {
            string outFile = args.Length > 1 && !args[1].StartsWith("--") ? args[1] : Path.Combine(Path.GetTempPath(), "kelvin-selftest.txt");
            var r = new StringBuilder();
            int fails = 0;
            void Line(string s) => r.AppendLine(s);
            void Check(bool ok, string what) { Line((ok ? "PASS " : "FAIL ") + what); if (!ok) fails++; }

            Line("Kelvin self-test " + DateTime.Now.ToString("s") + "  elevated=" + Native.IsElevated());
            using (var sensors = new Sensors())
            {
                Check(sensors.Acpi.Connected, "ASUS ACPI driver reachable");
                Line("  fan curves supported: " + sensors.Acpi.SupportsFanCurves());
                sensors.Read(true);
                Thread.Sleep(1000);
                var s = sensors.Read(true);
                Line($"  CPU {sensors.CpuName} load={s.CpuLoad:F1}% mhz={s.CpuMhz:F0} temp={s.CpuTemp:F1}C");
                Line($"  RAM {s.RamUsedMb:F0}/{s.RamTotalMb:F0} MB ({s.RamLoad}%)");
                Line($"  GPU {s.GpuName} temp={s.GpuTemp} load={s.GpuLoad}% core={s.GpuCoreMhz} mem={s.GpuMemMhz} power={s.GpuPowerW:F1}W vram={s.VramUsedMb:F0}/{s.VramTotalMb:F0} P{s.GpuPState}");
                Line($"  fans cpu={s.CpuFanRpm} gpu={s.GpuFanRpm} rpm");
                Line($"  battery present={s.HasBattery} ac={s.OnAc} pct={s.BatteryPct:F0} rate={s.BatteryW:F1}W");
                Check(!double.IsNaN(s.CpuLoad), "CPU load");
                Check(!double.IsNaN(s.CpuTemp), "CPU temperature (ACPI thermal zone)");
                Check(s.RamTotalMb > 1000, "RAM");
                Check(sensors.Nvml?.Ok == true, "NVML");
                Check(s.CpuFanRpm >= 0, "CPU fan RPM");
                Line("  driver " + sensors.Nvml?.DriverVersion);

                var pl = new ProcessList();
                pl.Read(); Thread.Sleep(500);
                var procs = pl.Read();
                Check(procs.Count > 20, "process table (" + procs.Count + ")");
                foreach (var p in procs.OrderByDescending(p => p.Cpu).Take(5)) Line($"  {p.Name,-28} pid={p.Pid,-6} cpu={p.Cpu,5:F1}% ram={p.PrivateMb,7:F0} MB");

                Line("  windows power mode: " + WinPower.Get());
                Line("  autostart task: " + Autostart.Enabled());
                Line("  asus services running: " + AsusServices.Running());

                if (args.Contains("--scan"))
                {
                    var sw = System.Diagnostics.Stopwatch.StartNew();
                    var games = GameScanner.Scan();
                    Line($"  scan: {games.Count} games in {sw.ElapsedMilliseconds} ms");
                    foreach (var g in games) Line($"  [{g.Source,-9}] {g.Name,-40} {g.Exe,-34} {g.Path}");
                }

                if (args.Contains("--replay"))
                {
                    foreach (var d in Rec.Displays.List()) Line($"  display {d.Device} adapter={d.Adapter} output={d.Output} vendor={d.Vendor:X4} {d.Width}x{d.Height} '{d.AdapterName}'");
                    var outs = System.Threading.Tasks.Task.Run(() => Rec.Wasapi.List(Rec.Wasapi.Render)).Result;
                    var mics = System.Threading.Tasks.Task.Run(() => Rec.Wasapi.List(Rec.Wasapi.Capture)).Result;
                    foreach (var d in outs) Line($"  speaker {(d.IsDefault ? "*" : " ")} {d.Name}");
                    foreach (var d in mics) Line($"  mic     {(d.IsDefault ? "*" : " ")} {d.Name}");
                    Line("  ffmpeg: " + (Rec.FfmpegTool.Find() ?? "none"));
                    var st = new Settings { ReplayOn = true, ReplaySeconds = 30, ReplayFps = 60, ReplayQuality = 1, ReplayFolder = Path.Combine(Path.GetTempPath(), "kelvin-replay-test") };
                    int hi = Array.IndexOf(args, "--height"), fi = Array.IndexOf(args, "--rate");
                    if (hi >= 0) st.ReplayHeight = int.Parse(args[hi + 1]);
                    if (fi >= 0) st.ReplayFps = int.Parse(args[fi + 1]);
                    int di = Array.IndexOf(args, "--display");
                    if (di >= 0 && di + 1 < args.Length) st.ReplayDisplay = args[di + 1];
                    using (var rp = new Rec.Replay())
                    {
                        rp.Start(st);
                        var proc = System.Diagnostics.Process.GetCurrentProcess();
                        for (int i = 0; i < 20 && rp.Now != Rec.Replay.State.Running && rp.Now != Rec.Replay.State.Failed; i++) Thread.Sleep(500);
                        Line($"  replay state: {rp.Now} · {rp.Info}");
                        // play a sound so loopback has something to capture
                        using (var sp = new System.Media.SoundPlayer(@"C:\Windows\Media\Alarm01.wav")) sp.Play();
                        var ffs = System.Diagnostics.Process.GetProcessesByName("ffmpeg");
                        double c0 = ffs.Sum(p => p.TotalProcessorTime.TotalMilliseconds);
                        Thread.Sleep(10000);
                        double c1 = System.Diagnostics.Process.GetProcessesByName("ffmpeg").Sum(p => p.TotalProcessorTime.TotalMilliseconds);
                        Line($"  ffmpeg cpu over 10 s: {(c1 - c0) / 100:F1}% of one core");
                        try
                        {
                            string clip = rp.Save("SelfTest");
                            Line($"  saved {clip} ({new FileInfo(clip).Length / 1024} KB)");
                            Check(File.Exists(clip) && new FileInfo(clip).Length > 100_000, "instant replay clip written");
                        }
                        catch (Exception ex) { Check(false, "instant replay save: " + ex.Message); }
                        Check(rp.Now == Rec.Replay.State.Running, "instant replay running (" + rp.Encoder + ")");
                    }
                }

                if (args.Contains("--record"))
                {
                    var st = new Settings { ReplayFps = 60, ReplayFolder = Path.Combine(Path.GetTempPath(), "kelvin-record-test") };
                    if (args.Contains("--cam")) { st.CamDevice = Rec.Webcams.List().FirstOrDefault() ?? ""; st.CamInRecord = true; st.CamCorner = 1; st.CamMirror = true; }
                    Line("  camera: " + (st.CamDevice.Length > 0 ? st.CamDevice : "none"));
                    using (var rec = new Rec.Replay(recorder: true))
                    {
                        rec.Start(st, "SelfTest");
                        for (int i = 0; i < 24 && rec.Now != Rec.Replay.State.Running && rec.Now != Rec.Replay.State.Failed; i++) Thread.Sleep(500);
                        Line($"  record state: {rec.Now} · {rec.Info} · camera failed={rec.CameraFailed}");
                        Thread.Sleep(8000);
                        string file = rec.RecordFile;
                        rec.Stop();
                        long len = File.Exists(file) ? new FileInfo(file).Length : 0;
                        Line($"  recorded {Path.GetFileName(file)} {len / 1024} KB");
                        Check(len > 100_000, "normal recording written");
                    }
                }

                if (args.Contains("--mode-noop"))
                {
                    // Writes the mode Armoury Crate says is active, so nothing actually changes.
                    using (var k = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(@"SOFTWARE\ASUS\Armoury Crate Service\ThrottlePlugin\ROG ATKStatus"))
                    {
                        int mode = k?.GetValue(s.OnAc ? "ThrottleModeOnAC" : "ThrottleModeOnDC") is int m ? m : -1;
                        if (mode < 0) Line("  mode-noop skipped: current mode unknown");
                        else Check(sensors.Acpi.SetMode(mode), "ASUS mode write (same mode " + mode + ")");
                    }
                }

                if (args.Contains("--bench"))
                {
                    var proc = System.Diagnostics.Process.GetCurrentProcess();
                    double Cpu() { proc.Refresh(); return proc.TotalProcessorTime.TotalMilliseconds; }
                    void Bench(string what, Action a)
                    {
                        a();
                        double c0 = Cpu(); var sw = System.Diagnostics.Stopwatch.StartNew();
                        for (int i = 0; i < 50; i++) a();
                        Line($"  bench {what,-22} {sw.Elapsed.TotalMilliseconds / 50,7:F2} ms wall  {(Cpu() - c0) / 50,7:F2} ms cpu");
                    }
                    var pdhOnly = new Pdh();
                    int z = -1; foreach (var path in Pdh.Expand(@"\Thermal Zone Information(*)\High Precision Temperature")) z = pdhOnly.Add(path);
                    pdhOnly.Add(@"\Processor Information(_Total)\% Processor Performance");
                    Bench("pdh collect", () => pdhOnly.Collect());
                    Bench("acpi fan x2", () => { sensors.Acpi.FanRpm(AsusAcpi.CpuFan); sensors.Acpi.FanRpm(AsusAcpi.GpuFan); });
                    Bench("battery", () => Native.CallNtPowerInformation(5, IntPtr.Zero, 0, out var _b, 48));
                    Bench("sensors.Read(no gpu)", () => sensors.Read(false));
                    Bench("sensors.Read(gpu)", () => sensors.Read(true));
                    Bench("process table", () => pl.Read());
                    Bench("winpower get", () => WinPower.Get());
                    GC.Collect();
                    Line($"  managed heap {GC.GetTotalMemory(true) / 1048576.0:F1} MB, private {proc.PrivateMemorySize64 / 1048576.0:F1} MB");
                }

                if (args.Contains("--net"))
                {
                    try
                    {
                        var d = DriverUpdate.Latest(s.GpuName, s.HasBattery);
                        Line($"  latest driver {d.Version} ({d.Date}, {d.Size}) {d.Url}");
                        Line("  update available: " + DriverUpdate.IsNewer(d.Version, sensors.Nvml?.DriverVersion));
                        Line("  installed per Windows (WMI): " + DriverUpdate.InstalledVersion() + " · NVML: " + sensors.Nvml?.DriverVersion);
                        Check(DriverUpdate.InstalledVersion() == sensors.Nvml?.DriverVersion, "WMI driver version matches NVML");
                        Check(d.Url.Contains("download.nvidia.com"), "NVIDIA driver lookup");
                    }
                    catch (Exception ex) { Check(false, "NVIDIA driver lookup: " + ex.Message); }
                }

                if (args.Contains("--driver-download"))
                {
                    // Downloads and verifies the installer, then deletes it. Never installs.
                    try
                    {
                        var d = DriverUpdate.Latest(s.GpuName, s.HasBattery);
                        var sw = System.Diagnostics.Stopwatch.StartNew();
                        string file = DriverUpdate.Download(d, null, CancellationToken.None);
                        DriverUpdate.VerifySignature(file);
                        Line($"  downloaded {Path.GetFileName(file)} {new FileInfo(file).Length / 1048576} MB in {sw.Elapsed.TotalSeconds:F0} s");
                        Check(true, "NVIDIA installer download + signature check");
                        File.Delete(file);
                        string fake = Path.Combine(Path.GetTempPath(), "kelvin-unsigned-test.exe");
                        File.WriteAllBytes(fake, new byte[] { 0x4D, 0x5A, 0, 0 });
                        try { DriverUpdate.VerifySignature(fake); Check(false, "unsigned file rejected"); }
                        catch (InvalidOperationException) { Check(!File.Exists(fake), "unsigned file rejected and deleted"); }
                    }
                    catch (Exception ex) { Check(false, "driver download: " + ex.Message); }
                }

                if (args.Contains("--drs"))
                {
                    const string exe = "KelvinSelfTest.exe";
                    try
                    {
                        NvDrs.Apply(exe, (NvDrs.FpsLimit, 77u), (NvDrs.PowerMode, 1u));
                        var fps = NvDrs.Read(exe, NvDrs.FpsLimit);
                        var pw = NvDrs.Read(exe, NvDrs.PowerMode);
                        Check(fps == 77 && pw == 1, $"NVIDIA profile write/read (fps={fps}, power={pw})");
                        NvDrs.Apply(exe, (NvDrs.TextureQuality, NvDrs.TextureQualityValues[2]), (NvDrs.AnisoSelector, 1u), (NvDrs.AnisoLevel, 8u), (NvDrs.Fxaa, 1u), (NvDrs.ShaderCache, 1u));
                        Check(NvDrs.Read(exe, NvDrs.TextureQuality) == NvDrs.TextureQualityValues[2] && NvDrs.Read(exe, NvDrs.AnisoLevel) == 8
                              && NvDrs.Read(exe, NvDrs.Fxaa) == 1 && NvDrs.Read(exe, NvDrs.ShaderCache) == 1, "NVIDIA texture/aniso/FXAA/shader cache write/read");
                        NvDrs.Apply(exe, (NvDrs.FpsLimit, (uint?)null));
                        Line("  after reset fps=" + NvDrs.Read(exe, NvDrs.FpsLimit));
                        Check(NvDrs.RemoveOwnProfile(exe), "NVIDIA test profile removed");
                    }
                    catch (Exception ex) { Check(false, "NVIDIA DRS: " + ex.Message); }
                }

                if (args.Contains("--fps"))
                {
                    using (var fm = new FpsMonitor())
                    {
                        bool ok = fm.Start();
                        Check(ok, "ETW session " + (fm.Error ?? ""));
                        if (ok)
                        {
                            Thread.Sleep(3000);
                            foreach (int pid in fm.ActivePids())
                            {
                                fm.Get(pid, out double f, out double low, out double ms);
                                string name = procs.FirstOrDefault(p => p.Pid == pid)?.Name ?? "?";
                                Line($"  presenting: {name,-24} pid={pid,-6} fps={f,6:F1} 1%low={low,6:F1} frame={ms:F2}ms");
                            }
                        }
                    }
                }
            }
            Line(fails == 0 ? "ALL PASS" : fails + " FAILED");
            File.WriteAllText(outFile, r.ToString(), Encoding.UTF8);
            return fails;
        }
    }
}
