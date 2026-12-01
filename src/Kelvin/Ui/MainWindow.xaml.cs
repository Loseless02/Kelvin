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
            toastTimer.Tick += (s, e) => { toastTimer.Stop(); Motion.Fade(ToastBox, 0, 220); };
            SourceInitialized += (s, e) => DarkTitleBar();
            Loaded += (s, e) => { L.Translate(this); Show("overview"); UpdateMode(); OnSample(Core.I.Last); };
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

        void DarkTitleBar() => Themes.TitleBar(this);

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
                Tips.Attach((FrameworkElement)page);
                L.Translate((FrameworkElement)page);
                pages[key] = page;
            }
            current = page;
            Core.I.WantProcessesLive = page is TasksPage;
            Host.Content = page;
            Motion.Enter((FrameworkElement)page);
            ShowPageTip(page.GetType().Name);
            PageTitle.Text = page.Title;
            PageSub.Text = page.Sub;
            page.Update(Core.I.Last);
        }

        void OnSample(Snapshot s)
        {
            if (!IsVisible || WindowState == WindowState.Minimized) return;
            ElevateBtn.Visibility = Core.I.Elevated || Core.I.Driver.Busy ? Visibility.Collapsed : Visibility.Visible;
            RailTemps.Text = "CPU " + Fmt.Deg(s.CpuTemp) + "   GPU " + Fmt.Deg(s.GpuTemp);
            current?.Update(s);
            L.Translate(this);   // texts set from code this tick (no-op in Turkish)
        }

        void UpdateMode()
        {
            int m = Core.I.EffectiveMode;
            ModeText.Text = Fmt.ModeName(m) + (Core.I.ActiveGame != null && m != Core.I.S.AsusMode ? " · oyun" : "");
            ModeDot.Fill = Fmt.ModeBrush(m);
        }

        void ShowPageTip(string pageType)
        {
            TipHost.Content = null;
            string tip = Tips.PageTip(pageType);
            if (tip == null) return;
            var card = Tips.Card(tip, () => { Tips.MarkSeen(pageType); TipHost.Content = null; });
            card.MaxWidth = 380;
            TipHost.Content = card;
            Motion.Pop(card);
            // page tips step aside by themselves so they never sit on a control for long
            var t = new DispatcherTimer { Interval = TimeSpan.FromSeconds(8) };
            t.Tick += (o, e) => { t.Stop(); if (TipHost.Content == card) { Motion.Fade(card, 0, 300); var t2 = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(320) }; t2.Tick += (o2, e2) => { t2.Stop(); if (TipHost.Content == card) TipHost.Content = null; }; t2.Start(); } };
            t.Start();
            Tips.MarkSeen(pageType); // once is enough, even if not closed by hand
        }

        public void ShowApplied(string what) => Note(L.T(what) + (what.EndsWith(".") ? "" : " · " + L.T("uygulandı")), true);

        public void ShowToast(string msg) => Note(msg, false);

        void Note(string msg, bool done)
        {
            Toast.Text = L.T(msg);
            ToastMark.Visibility = done ? Visibility.Visible : Visibility.Collapsed;
            Motion.Fade(ToastBox, 1, 160);
            toastTimer.Stop(); toastTimer.Start();
        }

        void Elevate_Click(object sender, RoutedEventArgs e) => App.RestartElevated("--page " + (current is OverviewPage ? "overview" : "overlay"));
    }
}
