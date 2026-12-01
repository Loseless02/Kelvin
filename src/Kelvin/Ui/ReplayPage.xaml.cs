using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using Kelvin.Hw;
using Kelvin.Rec;

namespace Kelvin.Ui
{
    public partial class ReplayPage : UserControl, IPage
    {
        public string Title => "Anlık tekrar";
        public string Sub => "Son dakikaları hep hafızada tut, kısayolla kaydet. Masaüstü ve oyun, sesli.";

        static readonly (string, int)[] Lengths = { ("30 sn", 30), ("1 dk", 60), ("2 dk", 120), ("5 dk", 300), ("10 dk", 600) };
        static readonly (string, int)[] Qualities = { ("Düşük", 0), ("Orta", 1), ("Yüksek", 2), ("Çok yüksek", 3) };
        static readonly int[] QualMbps = { 8, 15, 25, 40 };

        readonly DispatcherTimer restart = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(900) };
        bool loading = true;
        CancellationTokenSource dl;

        Sys.Settings S => Core.I.S;

        public ReplayPage()
        {
            InitializeComponent();
            On.IsChecked = S.ReplayOn;
            Segments.Build(LenSeg, Lengths, S.ReplaySeconds, v => { S.ReplaySeconds = v; Changed(); }, "Süre");
            Segments.Build(QualSeg, Qualities, S.ReplayQuality, v => { S.ReplayQuality = v; Changed(); }, "Kalite");
            Segments.Build(FpsSeg, new[] { ("30 FPS", 30), ("60 FPS", 60) }, S.ReplayFps <= 30 ? 30 : 60, v => { S.ReplayFps = v; Changed(); }, "Kare hızı");
            Segments.Build(KeySeg, App.ReplayKeys.Select((k, i) => (k.Label, i)).ToArray(), S.ReplayHotkey, v =>
            {
                S.ReplayHotkey = v; S.Save();
                App.Current.RegisterReplayHotkeys();
                RefreshStatus();
            }, "Kısayol");
            SysVol.Value = S.ReplaySysVolume;
            MicVol.Value = S.ReplayMicVolume;
            ShowCursor.IsChecked = S.ReplayCursor;
            Battery.IsChecked = S.ReplayPauseOnBattery;
            FolderText.Text = Core.I.Replay.Folder;
            restart.Tick += (s, e) => { restart.Stop(); ThreadPool.QueueUserWorkItem(_ => Core.I.Replay.Restart(S)); };
            Core.I.Replay.Changed += OnReplayChanged;
            App.Current.ClipSaved += OnClip;
            Unloaded += (s, e) => { Core.I.Replay.Changed -= OnReplayChanged; App.Current.ClipSaved -= OnClip; };
            Loaded += async (s, e) => await LoadDevices();
            if (App.Current.LastClip != null) OnClip(App.Current.LastClip);
            loading = false;
            RefreshStatus();
        }

        async Task LoadDevices()
        {
            var displays = await Task.Run(() => Displays.List());
            int dispIndex = Math.Max(0, displays.FindIndex(d => d.Device == S.ReplayDisplay));
            Segments.Build(DispSeg, displays.Select((d, i) => (d.Label, i)).ToArray(), displays.Count == 0 ? -1 : dispIndex, i =>
            {
                S.ReplayDisplay = displays[i].Device; Changed();
            }, "Ekran");

            var outs = await Task.Run(() => Wasapi.List(Wasapi.Render));
            var mics = await Task.Run(() => Wasapi.List(Wasapi.Capture));
            BuildDevices(OutSeg, outs, S.ReplayAudioOut, id => { S.ReplayAudioOut = id; Changed(); }, "Bilgisayar sesi");
            BuildDevices(MicSeg, mics, S.ReplayMic, id => { S.ReplayMic = id; Changed(); }, "Mikrofon");
            UpdateCost();
        }

        static void BuildDevices(Panel host, System.Collections.Generic.List<AudioDevice> devs, string current, Action<string> pick, string name)
        {
            var ids = new System.Collections.Generic.List<string> { "-", "" };
            var labels = new System.Collections.Generic.List<string> { "Kapalı", "Windows varsayılanı" + (devs.FirstOrDefault(d => d.IsDefault) is AudioDevice def ? " (" + Short(def.Name) + ")" : "") };
            foreach (var d in devs) { ids.Add(d.Id); labels.Add(Short(d.Name)); }
            int cur = Math.Max(0, ids.IndexOf(current ?? ""));
            Segments.Build(host, labels.Select((l, i) => (l, i)).ToArray(), cur, i => pick(ids[i]), name);
        }

        static string Short(string n) => n.Length > 42 ? n.Substring(0, 40) + "…" : n;

        void Changed()
        {
            if (loading) return;
            S.Save();
            UpdateCost();
            if (S.ReplayOn) { restart.Stop(); restart.Start(); }
        }

        void UpdateCost()
        {
            double mb = QualMbps[Math.Max(0, Math.Min(3, S.ReplayQuality))] * (S.ReplayFps <= 30 ? 0.65 : 1) * S.ReplaySeconds / 8.0;
            CostText.Text = $"1080p'de yaklaşık {mb:0} MB geçici alan kullanır (kendi kendine döner, dolmaz). Kayıt ekran kartında kodlanır; oyuna etkisi çok küçük.";
            CostText.Margin = new Thickness(0, 4, 0, 0);
        }

        void OnReplayChanged() => Dispatcher.BeginInvoke(new Action(RefreshStatus));

        void RefreshStatus()
        {
            var r = Core.I.Replay;
            bool hasFfmpeg = FfmpegTool.FindCached() != null;
            FfmpegCard.Visibility = hasFfmpeg ? Visibility.Collapsed : Visibility.Visible;
            var key = App.ReplayKeys[Math.Max(0, Math.Min(App.ReplayKeys.Length - 1, S.ReplayHotkey))];
            KeyHint.Text = $"{key.Label} ile kaydet, {key.ToggleLabel} ile aç/kapat";
            KeyWarn.Visibility = App.Current.ReplayHotkeyOk ? Visibility.Collapsed : Visibility.Visible;
            On.IsChecked = S.ReplayOn;
            SaveNow.IsEnabled = r.Now == Replay.State.Running;
            switch (r.Now)
            {
                case Replay.State.Running: Dot.Fill = Fmt.Res("Hot"); Status.Text = "Kayıtta · " + r.Info + " · " + r.DisplayLabel; break;
                case Replay.State.Starting: Dot.Fill = Fmt.Res("Warm"); Status.Text = r.Info; break;
                case Replay.State.Failed: Dot.Fill = Fmt.Res("Hot"); Status.Text = "Hata: " + r.Info; break;
                default:
                    Dot.Fill = Fmt.Res("Text3");
                    Status.Text = !S.ReplayOn ? "Kapalı" : S.ReplayPauseOnBattery && Core.I.Last.HasBattery && !Core.I.Last.OnAc ? "Pildeyken duraklatıldı" : "Kapalı";
                    break;
            }
        }

        public void Update(Snapshot s) => RefreshStatus();

        void On_Click(object sender, RoutedEventArgs e)
        {
            S.ReplayOn = On.IsChecked == true;
            S.Save();
            Core.I.ApplyReplay();
            RefreshStatus();
        }

        void SaveNow_Click(object sender, RoutedEventArgs e) => App.Current.SaveReplay();

        void OnClip(string file)
        {
            LastBtn.Content = "Son kayıt: " + Path.GetFileName(file);
            LastBtn.Tag = file;
            LastBtn.Visibility = Visibility.Visible;
        }

        void Last_Click(object sender, RoutedEventArgs e)
        {
            if (LastBtn.Tag is string f && File.Exists(f)) Process.Start("explorer.exe", "/select,\"" + f + "\"");
        }

        void OpenFolder_Click(object sender, RoutedEventArgs e)
        {
            Directory.CreateDirectory(Core.I.Replay.Folder);
            Process.Start("explorer.exe", "\"" + Core.I.Replay.Folder + "\"");
        }

        void Folder_Click(object sender, RoutedEventArgs e)
        {
            using (var dlg = new System.Windows.Forms.FolderBrowserDialog { Description = "Kayıtların kaydedileceği klasör", SelectedPath = Core.I.Replay.Folder, ShowNewFolderButton = true })
            {
                if (dlg.ShowDialog() != System.Windows.Forms.DialogResult.OK) return;
                S.ReplayFolder = dlg.SelectedPath;
                S.Save();
                FolderText.Text = Core.I.Replay.Folder;
            }
        }

        void Vol_Changed(object sender, RoutedPropertyChangedEventArgs<double> e)
        {
            if (SysVolText == null || MicVolText == null) return;
            SysVolText.Text = $"%{SysVol.Value:0}";
            MicVolText.Text = $"%{MicVol.Value:0}";
            if (loading) return;
            S.ReplaySysVolume = (int)SysVol.Value;
            S.ReplayMicVolume = (int)MicVol.Value;
            Changed();
        }

        void Cursor_Click(object sender, RoutedEventArgs e) { S.ReplayCursor = ShowCursor.IsChecked == true; Changed(); }

        void Battery_Click(object sender, RoutedEventArgs e)
        {
            S.ReplayPauseOnBattery = Battery.IsChecked == true;
            S.Save();
            Core.I.ApplyReplay();
        }

        async void GetFfmpeg_Click(object sender, RoutedEventArgs e)
        {
            GetFfmpeg.IsEnabled = false;
            FfmpegBar.Visibility = Visibility.Visible;
            dl = new CancellationTokenSource();
            try
            {
                await Task.Run(() => FfmpegTool.Download(p => Dispatcher.BeginInvoke(new Action(() => { FfmpegBar.Value = p; FfmpegText.Text = $"%{p * 100:0}"; })), dl.Token));
                FfmpegText.Text = "Hazır";
                if (S.ReplayOn) Core.I.ApplyReplay();
            }
            catch (Exception ex) { FfmpegText.Text = ex.Message; }
            finally { GetFfmpeg.IsEnabled = true; FfmpegBar.Visibility = Visibility.Collapsed; RefreshStatus(); }
        }
    }
}
