using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Threading;
using Kelvin.Hw;

namespace Kelvin.Ui
{
    public interface IPage
    {
        string Title { get; }
        string Sub { get; }
        void Update(Snapshot s);
    }

    public partial class MainWindow : Window
    {
        readonly Dictionary<string, IPage> pages = new Dictionary<string, IPage>();
        IPage current;
        readonly DispatcherTimer toastTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(6) };

        public MainWindow()
        {
            InitializeComponent();
            FitToWorkArea();
            ElevateBtn.Visibility = Core.I.Elevated ? Visibility.Collapsed : Visibility.Visible;
            Core.I.Sampled += OnSample;
            Core.I.ModeChanged += UpdateMode;
            Core.I.Notice += ShowToast;
            toastTimer.Tick += (s, e) => { Toast.Text = ""; toastTimer.Stop(); };
            SourceInitialized += (s, e) => DarkTitleBar();
            Loaded += (s, e) => { Show("overview"); UpdateMode(); OnSample(Core.I.Last); };
            Closed += (s, e) => { Core.I.Sampled -= OnSample; Core.I.ModeChanged -= UpdateMode; Core.I.Notice -= ShowToast; };
        }

        /// <summary>A 1080p laptop at 150-175% has fewer pixels than the default size.</summary>
        void FitToWorkArea()
        {
            var wa = SystemParameters.WorkArea;
            Width = Math.Min(Width, wa.Width - 24);
            Height = Math.Min(Height, wa.Height - 24);
            MinWidth = Math.Min(MinWidth, Width);
            MinHeight = Math.Min(MinHeight, Height);
        }

        [DllImport("dwmapi.dll")] static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int value, int size);

        void DarkTitleBar()
        {
            var h = new WindowInteropHelper(this).Handle;
            int on = 1;
            DwmSetWindowAttribute(h, 20, ref on, 4);           // immersive dark mode
            int caption = 0x00140E0B;                          // COLORREF of #0B0E14 (BGR)
            DwmSetWindowAttribute(h, 35, ref caption, 4);      // caption color, Windows 11
        }

        void Nav_Checked(object sender, RoutedEventArgs e)
        {
            if (!IsLoaded) return;
            var rb = (RadioButton)sender;
            Show(rb.Name.Substring(3).ToLowerInvariant());
        }

        public void Navigate(string page)
        {
            foreach (var child in NavList.Children)
                if (child is RadioButton rb && rb.Name.Equals("Nav" + page, StringComparison.OrdinalIgnoreCase)) rb.IsChecked = true;
        }

        void Show(string key)
        {
            if (!pages.TryGetValue(key, out var page))
            {
                switch (key)
                {
                    case "overview": page = new OverviewPage(); break;
                    case "power": page = new PowerPage(); break;
                    case "tasks": page = new TasksPage(); break;
                    case "games": page = new GamesPage(); break;
                    case "overlay": page = new OverlayPage(); break;
                    case "driver": page = new DriverPage(); break;
                    case "replay": page = new ReplayPage(); break;
                    default: page = new SettingsPage(); break;
                }
                pages[key] = page;
            }
            current = page;
            Core.I.WantProcessesLive = page is TasksPage;
            Host.Content = page;
            PageTitle.Text = page.Title;
            PageSub.Text = page.Sub;
            page.Update(Core.I.Last);
        }

        void OnSample(Snapshot s)
        {
            if (!IsVisible || WindowState == WindowState.Minimized) return;
            RailTemps.Text = "CPU " + Fmt.Deg(s.CpuTemp) + "   GPU " + Fmt.Deg(s.GpuTemp);
            current?.Update(s);
        }

        void UpdateMode()
        {
            int m = Core.I.EffectiveMode;
            ModeText.Text = Fmt.ModeName(m) + (Core.I.ActiveGame != null && m != Core.I.S.AsusMode ? " · oyun" : "");
            ModeDot.Fill = Fmt.ModeBrush(m);
        }

        public void ShowToast(string msg)
        {
            Toast.Text = msg;
            toastTimer.Stop(); toastTimer.Start();
        }

        void Elevate_Click(object sender, RoutedEventArgs e) => App.RestartElevated("--page " + (current is OverviewPage ? "overview" : "overlay"));
    }
}
