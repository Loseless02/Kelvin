using System;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Threading;
using Kelvin.Hw;
using Kelvin.Ui;
using WinForms = System.Windows.Forms;

namespace Kelvin
{
    public partial class App : Application
    {
        public static new App Current => (App)Application.Current;

        Mutex single;
        EventWaitHandle showSignal;
        Core core;
        MainWindow main;
        readonly System.Collections.Generic.List<OverlayWindow> overlays = new System.Collections.Generic.List<OverlayWindow>();
        WinForms.NotifyIcon tray;
        HwndSource hotkeys;
        bool overlayToggledOff, overlayForcedOn;
        /// <summary>Hotkey actions Windows refused because another program owns that key.</summary>
        public readonly System.Collections.Generic.HashSet<string> HotkeyTaken = new System.Collections.Generic.HashSet<string>();

        [System.Runtime.InteropServices.DllImport("kernel32.dll")] static extern uint SetErrorMode(uint mode);

        protected override void OnStartup(StartupEventArgs e)
        {
            base.OnStartup(e);
            // Inherited by ffmpeg: if a helper fails to load, no Windows error box over the game.
            SetErrorMode(0x0001 | 0x0002 | 0x8000);
            var args = e.Args;
            if (args.Length > 0 && args[0] == "--selftest") { Shutdown(SelfTest.Run(args)); return; }

            if (args.Length > 0 && args[0] == "--shots")
            {
                core = new Core(Dispatcher);
                Themes.Apply(core.S);
                L.Load(core.S.Language);
                Screenshots.Run(args.Length > 1 ? args[1] : ".", Dispatcher, () => Shutdown());
                return;
            }

            single = new Mutex(true, "Kelvin.SingleInstance", out bool first);
            showSignal = new EventWaitHandle(false, EventResetMode.AutoReset, "Kelvin.Show");
            if (!first)
            {
                showSignal.Set();
                Shutdown();
                return;
            }
            new Thread(() => { while (showSignal.WaitOne()) Dispatcher.BeginInvoke(new Action(() => OpenMain(null))); }) { IsBackground = true }.Start();

            DispatcherUnhandledException += (s, ex) => { ex.Handled = true; LogCrash(ex.Exception); };
            Log.Write($"start {typeof(App).Assembly.GetName().Version} elevated={Native.IsElevated()} args={string.Join(" ", args)}");

            core = new Core(Dispatcher);
            Themes.Apply(core.S);
            L.Load(core.S.Language);
            core.ApplyStartupState();
            core.Sampled += OnSample;
            core.ModeChanged += UpdateTrayMenu;
            core.Record.Changed += OnRecordChanged;
            CreateTray();
            CreateHotkeys();
            RefreshOverlay();

            string page = null;
            int pi = Array.IndexOf(args, "--page");
            if (pi >= 0 && pi + 1 < args.Length) page = args[pi + 1];
            if (!args.Contains("--tray")) OpenMain(page);
        }

        static void LogCrash(Exception ex)
        {
            try
            {
                System.IO.Directory.CreateDirectory(Sys.Settings.Dir);
                System.IO.File.AppendAllText(System.IO.Path.Combine(Sys.Settings.Dir, "errors.log"), DateTime.Now.ToString("s") + " " + ex + Environment.NewLine);
            }
            catch { }
        }

        // ---------- main window ----------
        public void OpenMain(string page)
        {
            if (main == null)
            {
                main = new MainWindow();
                main.Closing += (s, e) =>
                {
                    // Mid-download/install the window only hides, so the progress is still there when reopened.
                    if (core.Driver.Busy) { e.Cancel = true; main.Hide(); core.UiVisible = false; }
                };
                main.Closed += (s, e) =>
                {
                    main = null;
                    core.UiVisible = false;
                    if (!core.S.CloseToTray) ExitApp();
                    else GC.Collect(); // give the window's memory back while we sit in the tray
                };
                main.StateChanged += (s, e) => core.UiVisible = main.WindowState != WindowState.Minimized;
                main.Show();
            }
            if (!main.IsVisible) main.Show();
            if (main.WindowState == WindowState.Minimized) main.WindowState = WindowState.Normal;
            main.Activate();
            core.UiVisible = true;
            if (page != null) main.Navigate(page);
        }

        public static void RestartElevated(string args)
        {
            var app = Current;
            if (app.core.Driver.Busy) { app.main?.ShowToast("Sürücü işi bitene kadar Kelvin yeniden başlatılmaz."); return; }
            string exe = Process.GetCurrentProcess().MainModule.FileName;
            app.single?.ReleaseMutex(); app.single?.Dispose(); app.single = null;
            try
            {
                Process.Start(new ProcessStartInfo(exe, args) { UseShellExecute = true, Verb = "runas" });
                app.ExitApp();
            }
            catch (System.ComponentModel.Win32Exception)
            {
                app.single = new Mutex(true, "Kelvin.SingleInstance", out _); // UAC declined: keep running
            }
        }

        /// <summary>New language: rebuild the tray menu and reopen the window on the same page.</summary>
        public void Relocalize()
        {
            tray.ContextMenuStrip.Items.Clear();
            BuildTrayMenu(tray.ContextMenuStrip);
            if (main == null) return;
            var old = main;
            main = null;
            old.Closed += (s, e) => OpenMain("settings");
            core.UiVisible = false;
            old.Close();
        }

        /// <summary>A few seconds after a successful driver install: same rights, same page.</summary>
        public void RestartAfterDriver()
        {
            Toast.Show("Sürücü kuruldu", "Kelvin yeni sürücüyle yeniden açılıyor");
            var t = new DispatcherTimer { Interval = TimeSpan.FromSeconds(3) };
            t.Tick += (s, e) =>
            {
                t.Stop();
                string exe = Process.GetCurrentProcess().MainModule.FileName;
                try { single?.ReleaseMutex(); } catch { }
                single?.Dispose(); single = null;
                try { Process.Start(new ProcessStartInfo(exe, (main != null ? "--page driver" : "--tray")) { UseShellExecute = false }); } catch { }
                ExitApp();
            };
            t.Start();
        }

        public void ExitApp()
        {
            if (core != null && core.Driver.State == Nv.DriverJob.St.Installing)
            {
                Toast.Show("Sürücü kuruluyor", "Kelvin kurulum bitince kapanabilir.");
                return;
            }
            if (tray != null) { tray.Visible = false; tray.Dispose(); tray = null; }
            if (hotkeys != null) { for (int i = 0; i < HotkeyActions.All.Length; i++) Native.UnregisterHotKey(hotkeys.Handle, i + 1); hotkeys.Dispose(); }
            foreach (var o in overlays) o.Close();
            overlays.Clear();
            main?.Close();
            core?.Dispose();
            try { single?.ReleaseMutex(); } catch { }
            Shutdown();
        }

        // ---------- overlay ----------
        public void RefreshOverlay()
        {
            int mode = core.S.OverlayMode;
            if (mode != 0) overlayForcedOn = false;
            bool armed = (mode != 0 || overlayForcedOn) && !overlayToggledOff;
            bool show = armed && (mode == 2 || overlayForcedOn || core.GameInFocus);
            core.OverlayArmed = armed;
            core.OverlayShowing = show;
            var screens = show ? OverlayScreens() : new System.Drawing.Rectangle[0];
            while (overlays.Count > screens.Length) { overlays[overlays.Count - 1].Close(); overlays.RemoveAt(overlays.Count - 1); }
            while (overlays.Count < screens.Length) { var o = new OverlayWindow(); o.Show(); overlays.Add(o); }
            for (int i = 0; i < screens.Length; i++) overlays[i].Apply(core.Last, core.S, screens[i]);
        }

        /// <summary>Monitor rectangles (device pixels) the overlay goes on.</summary>
        System.Drawing.Rectangle[] OverlayScreens()
        {
            var all = WinForms.Screen.AllScreens;
            string pick = core.S.OverlayScreen ?? "";
            if (pick == "*") return all.Select(s => s.Bounds).ToArray();
            var named = all.FirstOrDefault(s => s.DeviceName == pick);
            if (named != null) return new[] { named.Bounds };
            IntPtr fg = Native.GetForegroundWindow();
            return new[] { (fg != IntPtr.Zero ? WinForms.Screen.FromHandle(fg) : WinForms.Screen.PrimaryScreen).Bounds };
        }

        void ToggleOverlay()
        {
            if (core.S.OverlayMode == 0) { overlayForcedOn = !overlayForcedOn; overlayToggledOff = false; }
            else overlayToggledOff = !overlayToggledOff;
            RefreshOverlay();
        }

        void OnSample(Snapshot s)
        {
            RefreshOverlay();
            if (tray != null)
            {
                string tip = (Recording ? "● REC · " : "") + $"Kelvin · CPU {Fmt.Deg(s.CpuTemp)} · GPU {Fmt.Deg(s.GpuTemp)} · {Fmt.ModeName(core.EffectiveMode)}";
                tray.Text = tip.Length > 63 ? tip.Substring(0, 63) : tip;
            }
        }

        // ---------- hotkeys ----------
        void CreateHotkeys()
        {
            var p = new HwndSourceParameters("Kelvin hotkeys") { ParentWindow = new IntPtr(-3), WindowStyle = 0 };
            hotkeys = new HwndSource(p);
            hotkeys.AddHook((IntPtr h, int msg, IntPtr w, IntPtr l, ref bool handled) =>
            {
                int i = w.ToInt32() - 1;
                if (msg == 0x0312 && i >= 0 && i < HotkeyActions.All.Length) { RunAction(HotkeyActions.All[i].Id); handled = true; }
                return IntPtr.Zero;
            });
            // 0.1 had three fixed choices for the replay key
            if (!core.S.Hotkeys.ContainsKey("replay.save") && core.S.ReplayHotkey > 0)
                core.S.Hotkeys["replay.save"] = core.S.ReplayHotkey == 1 ? "Ctrl+Alt+F10" : "Alt+Shift+S";
            RegisterHotkeys();
        }

        /// <summary>(Re)registers every action's hotkey; remembers which ones another program owns.</summary>
        public void RegisterHotkeys()
        {
            HotkeyTaken.Clear();
            var moved = new System.Collections.Generic.List<string>();
            for (int i = 0; i < HotkeyActions.All.Length; i++)
            {
                var a = HotkeyActions.All[i];
                Native.UnregisterHotKey(hotkeys.Handle, i + 1);
                string keys = HotkeyActions.Keys(core.S, a.Id);
                if (!HotkeyActions.Parse(keys, out uint mods, out uint vk)) continue;
                if (Native.RegisterHotKey(hotkeys.Handle, i + 1, mods | 0x4000, vk)) continue;
                // A default key another app owns (the NVIDIA overlay takes Alt+F9/F10): move it to Ctrl+ that key, once.
                bool isDefault = !core.S.Hotkeys.ContainsKey(a.Id);
                string alt = (mods & 0x2) == 0 ? "Ctrl+" + keys : null;
                if (isDefault && alt != null && HotkeyActions.Parse(alt, out uint m2, out uint v2) && Native.RegisterHotKey(hotkeys.Handle, i + 1, m2 | 0x4000, v2))
                {
                    core.S.Hotkeys[a.Id] = alt;
                    core.S.Save();
                    moved.Add(L.T(a.Label) + ": " + alt);
                    continue;
                }
                HotkeyTaken.Add(a.Id);
            }
            UpdateTrayMenu();
            if (moved.Count > 0) Toast.Show("Kısayol başka programdaydı", string.Join(" · ", moved));
        }

        public void RunAction(string id)
        {
            switch (id)
            {
                case "overlay": ToggleOverlay(); break;
                case "replay.save": SaveReplay(); break;
                case "replay.toggle": ToggleReplay(); break;
                case "record.toggle": ToggleRecording(); break;
                case "show": OpenMain(null); break;
                case "mode.silent": SwitchMode(AsusAcpi.Silent); break;
                case "mode.balanced": SwitchMode(AsusAcpi.Balanced); break;
                case "mode.turbo": SwitchMode(AsusAcpi.Turbo); break;
                case "mode.next":
                    int m = core.EffectiveMode;
                    SwitchMode(m == AsusAcpi.Silent ? AsusAcpi.Balanced : m == AsusAcpi.Balanced ? AsusAcpi.Turbo : AsusAcpi.Silent);
                    break;
            }
        }

        async void SwitchMode(int mode)
        {
            bool ok = await core.SetModeAsync(mode);
            Toast.Show(ok ? Fmt.ModeName(mode) + " mod" : "Mod değiştirilemedi", ok ? null : "ASUS sürücüsü yanıt vermedi", error: !ok);
        }

        // ---------- instant replay ----------
        public async void SaveReplay()
        {
            if (core.Replay.Now != Rec.Replay.State.Running)
            {
                Toast.Show("Anlık tekrar kapalı", core.S.ReplayOn ? core.Replay.Info : "Kelvin › Anlık tekrar'dan aç", error: true);
                return;
            }
            string label = core.ClipLabel();
            try
            {
                string file = await System.Threading.Tasks.Task.Run(() => core.Replay.Save(label));
                Toast.Show($"Son {Rec.Replay.Fmt(core.S.ReplaySeconds)} kaydedildi", System.IO.Path.GetFileName(file));
                LastClip = file;
                ClipSaved?.Invoke(file);
            }
            catch (Exception ex) { Toast.Show("Kaydedilemedi", ex.Message, error: true); }
        }

        // ---------- normal recording ----------
        public bool Recording => core.Record.Now == Rec.Replay.State.Starting || core.Record.Now == Rec.Replay.State.Running;

        public void ToggleRecording()
        {
            var r = core.Record;
            if (Recording)
            {
                var took = DateTime.Now - r.RecordStarted;
                string file = r.RecordFile;
                System.Threading.ThreadPool.QueueUserWorkItem(_ =>
                {
                    r.Stop();
                    Dispatcher.BeginInvoke(new Action(() => { LastClip = file; ClipSaved?.Invoke(file); }));
                });
                Toast.Show("Kayıt durduruldu", $"{(int)took.TotalMinutes}:{took.Seconds:00} · {System.IO.Path.GetFileName(file)}", kind: ToastKind.Stop);
                return;
            }
            if (Rec.FfmpegTool.Find() == null) { Toast.Show("Kayıt başlatılamadı", "Kelvin › Kayıt sayfasından ffmpeg'i indir", error: true); return; }
            string label = core.ClipLabel();
            System.Threading.ThreadPool.QueueUserWorkItem(_ => r.Start(core.S, label));
            string key = HotkeyActions.Keys(core.S, "record.toggle");
            Toast.Show("Kayıt başladı", key.Length > 0 ? L.F("{0} ile durdur", key) : null, kind: ToastKind.Rec);
        }

        void OnRecordChanged()
        {
            Dispatcher.BeginInvoke(new Action(() =>
            {
                var r = core.Record;
                if (r.Now == Rec.Replay.State.Failed) Toast.Show("Kayıt durdu", r.Info, error: true);
                else if (r.Now == Rec.Replay.State.Running && r.CameraFailed && !camWarned) { camWarned = true; Toast.Show("Kamera açılamadı", "Kamerasız kaydediliyor (başka bir program kullanıyor olabilir)", error: true); }
                if (r.Now == Rec.Replay.State.Off) camWarned = false;
                UpdateTrayMenu();
            }));
        }
        bool camWarned;

        public string LastClip { get; private set; }
        public event Action<string> ClipSaved;

        public void ToggleReplay()
        {
            core.S.ReplayOn = !core.S.ReplayOn;
            core.S.Save();
            core.ApplyReplay();
            string key = HotkeyActions.Keys(core.S, "replay.save");
            Toast.Show(core.S.ReplayOn ? "Anlık tekrar açık" : "Anlık tekrar kapalı", kind: core.S.ReplayOn ? ToastKind.Ok : ToastKind.Stop, detail:
                core.S.ReplayOn ? $"Son {Rec.Replay.Fmt(core.S.ReplaySeconds)} tutulur." + (key.Length > 0 ? $" {key} ile kaydet." : "") : null);
        }

        // ---------- tray ----------
        WinForms.ToolStripMenuItem trSilent, trBalanced, trTurbo, trRecord;

        void CreateTray()
        {
            System.Drawing.Icon icon;
            using (var st = GetResourceStream(new Uri("pack://application:,,,/kelvin.ico")).Stream)
                icon = new System.Drawing.Icon(st, WinForms.SystemInformation.SmallIconSize);

            var menu = new WinForms.ContextMenuStrip { Renderer = new DarkRenderer(), ShowImageMargin = false, Font = new System.Drawing.Font("Segoe UI", 9.5f) };
            BuildTrayMenu(menu);

            tray = new WinForms.NotifyIcon { Icon = icon, Text = "Kelvin", ContextMenuStrip = menu, Visible = true };
            tray.MouseClick += (s, e) => { if (e.Button == WinForms.MouseButtons.Left) OpenMain(null); };
            UpdateTrayMenu();
        }

        void BuildTrayMenu(WinForms.ContextMenuStrip menu)
        {
            menu.Items.Add(L.T("Kelvin'i aç"), null, (s, e) => OpenMain(null));
            menu.Items.Add(new WinForms.ToolStripSeparator());
            trSilent = new WinForms.ToolStripMenuItem("", null, (s, e) => SwitchMode(AsusAcpi.Silent)) { Enabled = core.IsAsus };
            trBalanced = new WinForms.ToolStripMenuItem("", null, (s, e) => SwitchMode(AsusAcpi.Balanced)) { Enabled = core.IsAsus };
            trTurbo = new WinForms.ToolStripMenuItem("", null, (s, e) => SwitchMode(AsusAcpi.Turbo)) { Enabled = core.IsAsus };
            menu.Items.AddRange(new WinForms.ToolStripItem[] { trSilent, trBalanced, trTurbo });
            menu.Items.Add(new WinForms.ToolStripSeparator());
            menu.Items.Add(L.T("Göstergeyi aç/kapat"), null, (s, e) => ToggleOverlay());
            trRecord = new WinForms.ToolStripMenuItem("", null, (s, e) => ToggleRecording());
            menu.Items.Add(trRecord);
            menu.Items.Add(L.T("Anlık tekrarı kaydet"), null, (s, e) => SaveReplay());
            menu.Items.Add(L.T("Anlık tekrar aç/kapat"), null, (s, e) => ToggleReplay());
            menu.Items.Add(new WinForms.ToolStripSeparator());
            menu.Items.Add(L.T("Çıkış"), null, (s, e) => ExitApp());
            UpdateTrayMenu();
        }

        void UpdateTrayMenu()
        {
            if (tray == null) return;
            int m = core.EffectiveMode;
            trSilent.Checked = m == AsusAcpi.Silent;
            trBalanced.Checked = m == AsusAcpi.Balanced;
            trTurbo.Checked = m == AsusAcpi.Turbo;
            trSilent.Text = (trSilent.Checked ? "● " : "    ") + Fmt.ModeName(AsusAcpi.Silent);
            trBalanced.Text = (trBalanced.Checked ? "● " : "    ") + Fmt.ModeName(AsusAcpi.Balanced);
            trTurbo.Text = (trTurbo.Checked ? "● " : "    ") + Fmt.ModeName(AsusAcpi.Turbo);
            if (trRecord != null) trRecord.Text = L.T(Recording ? "Kaydı durdur" : "Kaydı başlat");
        }

        sealed class DarkRenderer : WinForms.ToolStripProfessionalRenderer
        {
            static readonly System.Drawing.Color Bg = System.Drawing.Color.FromArgb(0x1A, 0x21, 0x30), Hi = System.Drawing.Color.FromArgb(0x22, 0x2B, 0x3D),
                Fg = System.Drawing.Color.FromArgb(0xE7, 0xEB, 0xF3), Line = System.Drawing.Color.FromArgb(0x2C, 0x36, 0x48);

            public DarkRenderer() : base(new Colors()) { RoundedEdges = false; }

            protected override void OnRenderItemText(WinForms.ToolStripItemTextRenderEventArgs e) { e.TextColor = Fg; base.OnRenderItemText(e); }

            protected override void OnRenderSeparator(WinForms.ToolStripSeparatorRenderEventArgs e)
            {
                int y = e.Item.Height / 2;
                using (var p = new System.Drawing.Pen(Line)) e.Graphics.DrawLine(p, 8, y, e.Item.Width - 8, y);
            }

            sealed class Colors : WinForms.ProfessionalColorTable
            {
                public override System.Drawing.Color ToolStripDropDownBackground => Bg;
                public override System.Drawing.Color MenuBorder => Line;
                public override System.Drawing.Color MenuItemSelected => Hi;
                public override System.Drawing.Color MenuItemBorder => Hi;
                public override System.Drawing.Color ImageMarginGradientBegin => Bg;
                public override System.Drawing.Color ImageMarginGradientMiddle => Bg;
                public override System.Drawing.Color ImageMarginGradientEnd => Bg;
            }
        }
    }
}
