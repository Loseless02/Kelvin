using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Windows.Threading;
using Kelvin.Hw;
using Kelvin.Sys;

namespace Kelvin
{
    /// <summary>
    /// Owns every sensor and background job. One timer, no busy threads:
    /// 1 s ticks while a window or the overlay is visible, 3 s otherwise (only
    /// cheap reads then, the GPU is left asleep).
    /// </summary>
    public sealed class Core : IDisposable
    {
        public static Core I { get; private set; }

        public readonly Settings S;
        public readonly Sensors Sensors = new Sensors();
        public readonly FpsMonitor Fps = new FpsMonitor();
        public readonly Rec.Replay Replay = new Rec.Replay();
        public readonly Rec.Replay Record = new Rec.Replay(recorder: true);
        public readonly Nv.DriverJob Driver = new Nv.DriverJob();
        volatile bool gpuPaused;

        /// <summary>The display driver is about to be replaced: let go of the GPU and the screen grabber.</summary>
        public void BeginDriverInstall()
        {
            gpuPaused = true;
            Sensors.ResetGpu();
            ThreadPool.QueueUserWorkItem(_ => { Replay.Stop(); Record.Stop(); });
            Log.Write("driver install started");
        }

        public void EndDriverInstall()
        {
            Sensors.ResetGpu();
            gpuPaused = false;
            Log.Write("driver install finished");
            if (Driver.State == Nv.DriverJob.St.Done)
            {
                // nvml.dll of the old driver stays mapped in this process: only a fresh Kelvin sees the new one
                ui.BeginInvoke(new Action(() => App.Current.RestartAfterDriver()));
                return;
            }
            ApplyReplay();
        }
        readonly ProcessList procs = new ProcessList();
        readonly Dispatcher ui;
        readonly Timer timer;
        int tick;
        volatile bool disposed;

        public bool Elevated { get; } = Native.IsElevated();
        public volatile bool UiVisible, OverlayArmed, OverlayShowing;
        /// <summary>Set while the task list is on screen: refresh the process table every tick.</summary>
        public volatile bool WantProcessesLive;
        /// <summary>Windows power slider, refreshed in the background (the API takes ~0.7 s).</summary>
        public int WinPowerMode { get; private set; } = -1;
        public Snapshot Last { get; private set; } = new Snapshot();
        public List<ProcInfo> Processes { get; private set; } = new List<ProcInfo>();
        public bool GameInFocus { get; private set; }
        public string ActiveGame { get; private set; }
        public readonly HashSet<string> DetectedGames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        public string Status { get; private set; } = "";

        /// <summary>Raised on the UI thread after every tick.</summary>
        public event Action<Snapshot> Sampled;
        public event Action<string> Notice;

        bool? lastAc;
        int restoreMode = -1, restoreWinPower = -1;
        readonly HashSet<int> tunedPids = new HashSet<int>();

        public Core(Dispatcher dispatcher)
        {
            I = this;
            ui = dispatcher;
            S = Settings.Load();
            if (S.AsusMode < 0) armouryMode = ReadArmouryMode();
            timer = new Timer(Tick, null, 300, Timeout.Infinite);
        }

        /// <summary>Re-applies the user's choices; ASUS firmware forgets some of them on reboot.</summary>
        public void ApplyStartupState()
        {
            if (!Sensors.Acpi.Connected) return;   // not an ASUS laptop: nothing to restore
            ThreadPool.QueueUserWorkItem(_ =>
            {
                if (S.AsusMode >= 0) SetMode(S.AsusMode, save: false);
                if (S.BatteryLimit > 0 && S.BatteryLimit < 100) Sensors.Acpi.SetBatteryLimit(S.BatteryLimit);
            });
        }

        void Tick(object _)
        {
            if (disposed) return;
            bool active = UiVisible || OverlayShowing;
            try
            {
                var snap = Sensors.Read(withGpu: active && !gpuPaused);

                bool wantFps = Elevated && (UiVisible || OverlayArmed);
                if (wantFps && !Fps.Running && Fps.Error == null) Fps.Start();
                else if (!wantFps && Fps.Running) Fps.Stop();

                // The full process table is only needed by the window and by game profiles.
                bool needList = (UiVisible && WantProcessesLive) || ((UiVisible || S.Games.Count > 0) && tick % 4 == 0);
                var list = needList ? procs.Read() : null;
                if (list != null) Processes = list;
                ReadFps(snap, list);
                if (list != null) WatchGames(list);
                WatchPowerSource(snap);
                if (UiVisible && tick % 5 == 0) WinPowerMode = WinPower.Get();
                if (tick % 30 == 0) Fps.Prune();

                Last = snap;
                ui.BeginInvoke(new Action(() => Sampled?.Invoke(snap)));
            }
            catch (Exception ex) { Status = ex.Message; }
            tick++;
            if (!disposed) timer.Change(active ? 1000 : OverlayArmed ? 1500 : 3000, Timeout.Infinite);
        }

        void ReadFps(Snapshot s, List<ProcInfo> list)
        {
            GameInFocus = false;
            IntPtr fg = Native.GetForegroundWindow();
            Native.GetWindowThreadProcessId(fg, out int pid);
            if (!Fps.Running)
            {
                // No FPS without admin: guess "game" from a fullscreen window that is not the desktop or a browser.
                string name = NameOf(pid, list);
                GameInFocus = pid != 0 && name.Length > 0 && !IsShell(name) && CoversMonitor(fg);
                return;
            }
            if (pid == 0 || !Fps.Get(pid, out double fps, out double low, out double ms)) return;
            s.FpsPid = pid;
            s.FpsProcess = NameOf(pid, list);
            s.Fps = fps; s.FpsLow1 = low; s.FrameMs = ms;
            Sensors.Fps.Add(fps);
            GameInFocus = CoversMonitor(fg);
            if (GameInFocus && s.FpsProcess.Length > 0 && !IsShell(s.FpsProcess)) DetectedGames.Add(s.FpsProcess);
        }

        int namePid; string nameCache = "";
        string NameOf(int pid, List<ProcInfo> list)
        {
            if (pid == 0) return "";
            var hit = list?.FirstOrDefault(p => p.Pid == pid)?.Name;
            if (hit != null) return hit;
            if (pid != namePid)
            {
                namePid = pid;
                string path = Native.ProcessPath(pid);
                nameCache = path == null ? "" : System.IO.Path.GetFileName(path);
            }
            return nameCache;
        }

        static bool IsShell(string exe) =>
            new[] { "explorer.exe", "dwm.exe", "chrome.exe", "msedge.exe", "firefox.exe", "Kelvin.exe", "ApplicationFrameHost.exe", "opera.exe", "brave.exe" }
                .Contains(exe, StringComparer.OrdinalIgnoreCase);

        /// <summary>Fullscreen or borderless window filling its monitor.</summary>
        static bool CoversMonitor(IntPtr hwnd)
        {
            if (hwnd == IntPtr.Zero || hwnd == Native.GetShellWindow() || hwnd == Native.GetDesktopWindow()) return false;
            if (!Native.GetWindowRect(hwnd, out var r)) return false;
            var mi = new Native.MONITORINFO { cbSize = System.Runtime.InteropServices.Marshal.SizeOf(typeof(Native.MONITORINFO)) };
            if (!Native.GetMonitorInfo(Native.MonitorFromWindow(hwnd, 2), ref mi)) return false;
            return r.Left <= mi.rcMonitor.Left && r.Top <= mi.rcMonitor.Top && r.Right >= mi.rcMonitor.Right && r.Bottom >= mi.rcMonitor.Bottom;
        }

        // ---------- game profiles ----------
        void WatchGames(List<ProcInfo> list)
        {
            var running = S.Games.Where(g => g.Enabled && !string.IsNullOrEmpty(g.Exe))
                .Select(g => (g, p: list.FirstOrDefault(p => string.Equals(p.Name, g.Exe, StringComparison.OrdinalIgnoreCase))))
                .Where(x => x.p != null).ToList();

            if (running.Count == 0)
            {
                if (ActiveGame != null) EndGame(list);
                return;
            }

            var (game, proc) = running[0];
            if (ActiveGame == null)
            {
                ActiveGame = game.Name.Length > 0 ? game.Name : game.Exe;
                restoreMode = -1; restoreWinPower = -1;
                if (game.AsusMode >= 0 && game.AsusMode != EffectiveMode)
                {
                    restoreMode = EffectiveMode;
                    SetMode(game.AsusMode, save: false, remember: false);
                }
                if (game.WinPower >= 0)
                {
                    restoreWinPower = WinPowerMode >= 0 ? WinPowerMode : WinPower.Get();
                    WinPower.Set(game.WinPower);
                }
                Say(ActiveGame + " algılandı, profil uygulandı");
            }
            if (game.Priority != 0 && tunedPids.Add(proc.Pid))
                Log.Write($"priority {game.Exe} pid {proc.Pid} -> {ProcessList.SetPriority(proc.Pid, game.Priority) ?? "ok"}");
        }

        void EndGame(List<ProcInfo> list)
        {
            // Profile deleted or switched off while the game still runs: give back its normal priority.
            foreach (int pid in tunedPids)
                if (list.Any(p => p.Pid == pid)) ProcessList.SetPriority(pid, 0x20);
            tunedPids.Clear();
            string name = ActiveGame;
            ActiveGame = null;
            if (restoreMode >= 0) SetMode(restoreMode, save: false);
            if (restoreWinPower >= 0) WinPower.Set(restoreWinPower);
            restoreMode = restoreWinPower = -1;
            Say(name + ": ayarlar geri alındı");
        }

        void WatchPowerSource(Snapshot s)
        {
            if (!s.HasBattery) { if (lastAc == null) { lastAc = true; ApplyReplay(s); } return; }
            bool ac = s.OnAc;
            if (lastAc == ac) return;
            bool first = lastAc == null;
            lastAc = ac;
            ApplyReplay(s);
            if (first || ActiveGame != null) return;
            int mode = ac ? S.AutoModeAc : S.AutoModeBattery;
            if (mode >= 0) { SetMode(mode); Say(ac ? "Şarja takıldı" : "Pile geçildi"); }
        }

        /// <summary>Starts or stops instant replay to match the settings and the power source.</summary>
        public void ApplyReplay(Snapshot s = null)
        {
            s = s ?? Last;
            bool want = S.ReplayOn && !gpuPaused && !(S.ReplayPauseOnBattery && s.HasBattery && !s.OnAc);
            var st = Replay.Now;
            if (want && (st == Rec.Replay.State.Off || st == Rec.Replay.State.Failed)) ThreadPool.QueueUserWorkItem(_ => Replay.Start(S));
            else if (!want && st != Rec.Replay.State.Off) ThreadPool.QueueUserWorkItem(_ => Replay.Stop());
        }

        /// <summary>Clip name: the game in front, else "Masaüstü".</summary>
        public string ClipLabel()
        {
            if (ActiveGame != null) return ActiveGame;
            if (GameInFocus)
            {
                Native.GetWindowThreadProcessId(Native.GetForegroundWindow(), out int pid);
                string n = NameOf(pid, Processes);
                if (n.Length > 0) return System.IO.Path.GetFileNameWithoutExtension(n);
            }
            return "Masaüstü";
        }

        void Say(string msg)
        {
            Log.Write(msg);
            Status = msg;
            ui.BeginInvoke(new Action(() => Notice?.Invoke(msg)));
        }

        // ---------- actions ----------
        public int CurrentMode => S.AsusMode;

        /// <summary>ASUS firmware channel present (fan modes, battery limit).</summary>
        public bool IsAsus => Sensors.Acpi.Connected;

        public bool SetMode(int mode, bool save = true, bool remember = true)
        {
            if (!IsAsus) return false;
            bool ok = Sensors.Acpi.SetMode(mode);
            Log.Write($"mode {mode} ({(remember ? "user" : "game profile")}) -> {(ok ? "ok" : "FAILED")}");
            if (ok)
            {
                if (S.SyncWindowsPower && WinPower.Set(WinPower.FromAsusMode(mode))) WinPowerMode = WinPower.FromAsusMode(mode);
                if (remember) { S.AsusMode = mode; modeOverride = -1; if (save) S.Save(); }
                else modeOverride = mode;
            }
            ui.BeginInvoke(new Action(() => ModeChanged?.Invoke()));
            return ok;
        }

        /// <summary>Mode switch off the UI thread: the Windows power call can take most of a second.</summary>
        public System.Threading.Tasks.Task<bool> SetModeAsync(int mode) => System.Threading.Tasks.Task.Run(() => SetMode(mode));

        int modeOverride = -1, armouryMode = -1;
        /// <summary>The mode actually active now (a game profile may override the user's pick).</summary>
        public int EffectiveMode => modeOverride >= 0 && ActiveGame != null ? modeOverride : S.AsusMode >= 0 ? S.AsusMode : armouryMode;

        /// <summary>Until the user picks a mode in Kelvin, trust what Armoury Crate last stored.</summary>
        static int ReadArmouryMode()
        {
            try
            {
                using (var k = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(@"SOFTWARE\ASUS\Armoury Crate Service\ThrottlePlugin\ROG ATKStatus"))
                {
                    bool ac = System.Windows.Forms.SystemInformation.PowerStatus.PowerLineStatus != System.Windows.Forms.PowerLineStatus.Offline;
                    if (k?.GetValue(ac ? "ThrottleModeOnAC" : "ThrottleModeOnDC") is int m && m >= 0 && m <= 2) return m;
                }
            }
            catch { }
            return -1;
        }
        public event Action ModeChanged;

        public void Dispose()
        {
            disposed = true;
            timer.Dispose();
            Record.Dispose();   // finishes the MP4 cleanly
            Replay.Dispose();
            Fps.Dispose();
            Sensors.Dispose();
        }
    }
}
