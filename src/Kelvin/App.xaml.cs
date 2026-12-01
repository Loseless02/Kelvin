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
        OverlayWindow overlay;
        WinForms.NotifyIcon tray;
        HwndSource hotkeys;
        bool overlayToggledOff, overlayForcedOn;
        const int HotkeyOverlay = 1, HotkeySave = 2, HotkeyToggle = 3;
        /// <summary>Save hotkey, and the toggle hotkey that goes with it.</summary>
        public static readonly (string Label, uint Mods, uint Vk, string ToggleLabel, uint ToggleMods, uint ToggleVk)[] ReplayKeys =
        {
            ("Alt+F10", 0x1, 0x79, "Alt+Shift+F10", 0x5, 0x79),
            ("Ctrl+Alt+F10", 0x3, 0x79, "Ctrl+Alt+Shift+F10", 0x7, 0x79),
            ("Alt+Shift+S", 0x5, 0x53, "Alt+Shift+R", 0x5, 0x52),
        };
        /// <summary>False when another program (often the NVIDIA overlay) owns the save hotkey.</summary>
        public bool ReplayHotkeyOk { get; private set; }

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
            core.ApplyStartupState();
            core.Sampled += OnSample;
            core.ModeChanged += UpdateTrayMenu;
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
            if (main.WindowState == WindowState.Minimized) main.WindowState = WindowState.Normal;
            main.Activate();
            core.UiVisible = true;
            if (page != null) main.Navigate(page);
        }

        public static void RestartElevated(string args)
        {
            var app = Current;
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

        public void ExitApp()
        {
            if (tray != null) { tray.Visible = false; tray.Dispose(); tray = null; }
            if (hotkeys != null) { Native.UnregisterHotKey(hotkeys.Handle, HotkeyOverlay); hotkeys.Dispose(); }
            overlay?.Close();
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
            if (show)
            {
                if (overlay == null) { overlay = new OverlayWindow(); overlay.Show(); }
                overlay.Apply(core.Last, core.S);
            }
            else if (overlay != null) { overlay.Close(); overlay = null; }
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
                string tip = $"Kelvin · CPU {Fmt.Deg(s.CpuTemp)} · GPU {Fmt.Deg(s.GpuTemp)} · {Fmt.ModeName(core.EffectiveMode)}";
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
                if (msg == 0x0312 && w.ToInt32() == HotkeyOverlay) { ToggleOverlay(); handled = true; }
                if (msg == 0x0312 && w.ToInt32() == HotkeySave) { SaveReplay(); handled = true; }
                if (msg == 0x0312 && w.ToInt32() == HotkeyToggle) { ToggleReplay(); handled = true; }
                return IntPtr.Zero;
            });
            Native.RegisterHotKey(hotkeys.Handle, HotkeyOverlay, 0x2 | 0x4 | 0x4000, 0x4F); // Ctrl+Shift+O, no repeat
            RegisterReplayHotkeys();
        }

        public void RegisterReplayHotkeys()
        {
            Native.UnregisterHotKey(hotkeys.Handle, HotkeySave);
            Native.UnregisterHotKey(hotkeys.Handle, HotkeyToggle);
            var k = ReplayKeys[Math.Max(0, Math.Min(ReplayKeys.Length - 1, core.S.ReplayHotkey))];
            ReplayHotkeyOk = Native.RegisterHotKey(hotkeys.Handle, HotkeySave, k.Mods | 0x4000, k.Vk);
            Native.RegisterHotKey(hotkeys.Handle, HotkeyToggle, k.ToggleMods | 0x4000, k.ToggleVk);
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

        public string LastClip { get; private set; }
        public event Action<string> ClipSaved;

        public void ToggleReplay()
        {
            core.S.ReplayOn = !core.S.ReplayOn;
            core.S.Save();
            core.ApplyReplay();
            Toast.Show(core.S.ReplayOn ? "Anlık tekrar açık" : "Anlık tekrar kapalı", core.S.ReplayOn ? $"Son {Rec.Replay.Fmt(core.S.ReplaySeconds)} tutulur. {ReplayKeys[core.S.ReplayHotkey].Label} ile kaydet." : null);
        }

        // ---------- tray ----------
        WinForms.ToolStripMenuItem trSilent, trBalanced, trTurbo;

        void CreateTray()
        {
            System.Drawing.Icon icon;
            using (var st = GetResourceStream(new Uri("pack://application:,,,/kelvin.ico")).Stream)
                icon = new System.Drawing.Icon(st, WinForms.SystemInformation.SmallIconSize);

            var menu = new WinForms.ContextMenuStrip { Renderer = new DarkRenderer(), ShowImageMargin = false, Font = new System.Drawing.Font("Segoe UI", 9.5f) };
            menu.Items.Add("Kelvin'i aç", null, (s, e) => OpenMain(null));
            menu.Items.Add(new WinForms.ToolStripSeparator());
            trSilent = new WinForms.ToolStripMenuItem("Sessiz", null, (s, e) => core.SetModeAsync(AsusAcpi.Silent));
            trBalanced = new WinForms.ToolStripMenuItem("Dengeli", null, (s, e) => core.SetModeAsync(AsusAcpi.Balanced));
            trTurbo = new WinForms.ToolStripMenuItem("Turbo", null, (s, e) => core.SetModeAsync(AsusAcpi.Turbo));
            menu.Items.AddRange(new WinForms.ToolStripItem[] { trSilent, trBalanced, trTurbo });
            menu.Items.Add(new WinForms.ToolStripSeparator());
            menu.Items.Add("Göstergeyi aç/kapat   Ctrl+Shift+O", null, (s, e) => ToggleOverlay());
            menu.Items.Add("Anlık tekrarı kaydet", null, (s, e) => SaveReplay());
            menu.Items.Add("Anlık tekrar aç/kapat", null, (s, e) => ToggleReplay());
            menu.Items.Add(new WinForms.ToolStripSeparator());
            menu.Items.Add("Çıkış", null, (s, e) => ExitApp());

            tray = new WinForms.NotifyIcon { Icon = icon, Text = "Kelvin", ContextMenuStrip = menu, Visible = true };
            tray.MouseClick += (s, e) => { if (e.Button == WinForms.MouseButtons.Left) OpenMain(null); };
            UpdateTrayMenu();
        }

        void UpdateTrayMenu()
        {
            if (tray == null) return;
            int m = core.EffectiveMode;
            trSilent.Checked = m == AsusAcpi.Silent;
            trBalanced.Checked = m == AsusAcpi.Balanced;
            trTurbo.Checked = m == AsusAcpi.Turbo;
            trSilent.Text = (trSilent.Checked ? "● " : "    ") + "Sessiz";
            trBalanced.Text = (trBalanced.Checked ? "● " : "    ") + "Dengeli";
            trTurbo.Text = (trTurbo.Checked ? "● " : "    ") + "Turbo";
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
