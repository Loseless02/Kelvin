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
        public string Title => "Kayıt ve anlık tekrar";
        public string Sub => "İstediğin an kaydet ya da son dakikaları hep hafızada tut. Masaüstü ve oyun, sesli.";

        static readonly (string, int)[] Lengths = { ("30 sn", 30), ("1 dk", 60), ("2 dk", 120), ("5 dk", 300), ("10 dk", 600) };
        static readonly (string, int)[] Resolutions = { ("Ekranın kendisi", 0), ("1440p (2K)", 1440), ("1080p", 1080), ("720p", 720), ("480p", 480) };
        readonly Rec.LevelMeter outMeter = new Rec.LevelMeter(), micMeter = new Rec.LevelMeter();

        readonly DispatcherTimer restart = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(900) };
        bool loading = true;
        CancellationTokenSource dl;

        Sys.Settings S => Core.I.S;

        public ReplayPage()
        {
            InitializeComponent();
            On.IsChecked = S.ReplayOn;
            Segments.Build(LenSeg, Lengths, S.ReplaySeconds, v => { S.ReplaySeconds = v; Changed(); }, "Süre");
            Segments.Build(QualSeg, Resolutions, S.ReplayHeight, v => { S.ReplayHeight = v; Changed(); }, "Çözünürlük");
            Segments.Build(FpsSeg, new[] { ("30 FPS", 30), ("60 FPS", 60), ("120 FPS", 120) }, S.ReplayFps <= 30 ? 30 : S.ReplayFps >= 120 ? 120 : 60, v => { S.ReplayFps = v; Changed(); }, "Kare hızı");
            Unloaded += (s, e) => { outMeter.Stop(); micMeter.Stop(); };
            Segments.Build(CamCornerSeg, new[] { ("Sol üst", 0), ("Sağ üst", 1), ("Sol alt", 2), ("Sağ alt", 3) }, S.CamCorner, v => { S.CamCorner = v; CamChanged(); }, "Kamera köşesi");
            Segments.Build(CamSizeSeg, new[] { ("Küçük", 0), ("Orta", 1), ("Büyük", 2) }, S.CamSize, v => { S.CamSize = v; CamChanged(); }, "Kamera boyutu");
            CamMirror.IsChecked = S.CamMirror;
            CamRecord.IsChecked = S.CamInRecord;
            CamReplay.IsChecked = S.CamInReplay;
            Core.I.Record.Changed += OnReplayChanged;
            Unloaded += (s, e) => Core.I.Record.Changed -= OnReplayChanged;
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

            var cams = await Task.Run(() => Webcams.List());
            var camItems = new[] { ("Kapalı", 0) }.Concat(cams.Select((c, i) => (c, i + 1))).ToArray();
            int camCur = string.IsNullOrEmpty(S.CamDevice) ? 0 : cams.IndexOf(S.CamDevice) + 1;
            Segments.Build(CamSeg, camItems, camCur, i => { S.CamDevice = i == 0 ? "" : cams[i - 1]; CamChanged(); }, "Kamera");
            if (cams.Count == 0) CamSeg.Children.Add(new TextBlock { Text = L.T("Kamera bulunamadı"), Foreground = Fmt.Res("Text3"), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(4, 0, 0, 6) });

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
            int h = S.ReplayHeight > 0 ? S.ReplayHeight : 1080;
            double mb = Replay.Kbps(h * 16 / 9, h, S.ReplayFps) / 1000.0 * S.ReplaySeconds / 8.0;
            CostText.Text = $"Yaklaşık {mb:0} MB geçici alan kullanır (kendi kendine döner, dolmaz). Kayıt ekran kartında kodlanır; oyuna etkisi çok küçük."
                + (S.ReplayHeight > 0 ? " " + "Küçültme işlemcide yapılır: 'Ekranın kendisi'ne göre biraz daha fazla CPU kullanır." : "");
            CostText.Margin = new Thickness(0, 4, 0, 0);
        }

        void OnReplayChanged() => Dispatcher.BeginInvoke(new Action(RefreshStatus));

        void RefreshStatus()
        {
            var r = Core.I.Replay;
            bool hasFfmpeg = FfmpegTool.FindCached() != null;
            FfmpegCard.Visibility = hasFfmpeg ? Visibility.Collapsed : Visibility.Visible;
            string save = HotkeyActions.Keys(S, "replay.save"), toggle = HotkeyActions.Keys(S, "replay.toggle");
            KeyHint.Text = (save.Length > 0 ? $"{save} ile kaydet" : "Kaydetme kısayolu yok") + (toggle.Length > 0 ? $", {toggle} ile aç/kapat" : "") + ". Kısayolları Ayarlar'dan değiştirebilirsin.";
            KeyWarn.Visibility = App.Current.HotkeyTaken.Contains("replay.save") ? Visibility.Visible : Visibility.Collapsed;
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

        public void Update(Snapshot s) { RefreshStatus(); RefreshRecord(); }

        void RefreshRecord()
        {
            var r = Core.I.Record;
            bool on = App.Current.Recording;
            RecBtn.Content = L.T(on ? "Kaydı durdur" : "Kaydı başlat");
            RecDot.Fill = on ? Fmt.Res("Hot") : Fmt.Res("Text3");
            var took = DateTime.Now - r.RecordStarted;
            RecTime.Text = on ? $"{(int)took.TotalHours:0}:{took.Minutes:00}:{took.Seconds:00}" : "";
            string key = HotkeyActions.Keys(S, "record.toggle");
            RecHint.Text = on ? System.IO.Path.GetFileName(r.RecordFile ?? "") + (r.CameraFailed ? " · " + L.T("kamera açılamadı") : "")
                : (key.Length > 0 ? L.F("{0} ile başlat/durdur.", key) + " " : "") + L.T("Aşağıdaki çözünürlük, ses ve kamera ayarlarını kullanır.");
        }

        void Rec_Click(object sender, RoutedEventArgs e) { App.Current.ToggleRecording(); RefreshRecord(); }

        void CamChanged()
        {
            S.Save();
            if (S.ReplayOn && S.CamInReplay) { restart.Stop(); restart.Start(); }
        }

        void Cam_Click(object sender, RoutedEventArgs e)
        {
            S.CamMirror = CamMirror.IsChecked == true;
            S.CamInRecord = CamRecord.IsChecked == true;
            bool replayChanged = S.CamInReplay != (CamReplay.IsChecked == true);
            S.CamInReplay = CamReplay.IsChecked == true;
            S.Save();
            if (S.ReplayOn && (replayChanged || S.CamInReplay)) { restart.Stop(); restart.Start(); }
            Applied.Show(L.T("Kamera ayarları"));
        }

        void On_Click(object sender, RoutedEventArgs e)
        {
            S.ReplayOn = On.IsChecked == true;
            S.Save();
            Core.I.ApplyReplay();
            Applied.Show(S.ReplayOn ? "Anlık tekrar açıldı" : "Anlık tekrar kapandı");
            RefreshStatus();
        }

        void SaveNow_Click(object sender, RoutedEventArgs e) => App.Current.SaveReplay();

        void TestOut_Click(object sender, RoutedEventArgs e)
        {
            Meter(outMeter, OutMeter, TestOut, S.ReplayAudioOut, true);
            MeterHint.Text = "Bir şey çal (müzik, video): çubuk oynuyorsa bu ses kayda girer.";
            if (string.IsNullOrEmpty(S.ReplayAudioOut))
                try { using (var sp = new System.Media.SoundPlayer(@"C:\Windows\Media\Windows Notify System Generic.wav")) sp.Play(); } catch { }
        }

        void TestMic_Click(object sender, RoutedEventArgs e)
        {
            Meter(micMeter, MicMeter, TestMic, S.ReplayMic, false);
            MeterHint.Text = "Konuş: çubuk oynuyorsa mikrofon kayda girer.";
        }

        void Meter(Rec.LevelMeter m, ProgressBar bar, Button btn, string device, bool loopback)
        {
            if (device == "-") { MeterHint.Text = "Bu kaynak kapalı."; MeterHint.Visibility = Visibility.Visible; return; }
            bar.Visibility = MeterHint.Visibility = Visibility.Visible;
            btn.IsEnabled = false;
            m.Start(device, loopback, 12,
                v => Dispatcher.BeginInvoke(new Action(() =>
                {
                    if (double.IsNaN(v)) { MeterHint.Text = "Cihaz açılamadı."; return; }
                    bar.Value = Math.Sqrt(v); // perceptual: quiet sounds still move the bar
                    bar.Foreground = v > 0.95 ? Fmt.Res("Hot") : Fmt.Res("Accent");
                })),
                () => Dispatcher.BeginInvoke(new Action(() => { btn.IsEnabled = true; bar.Visibility = Visibility.Collapsed; })));
        }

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
            using (var dlg = new System.Windows.Forms.FolderBrowserDialog { Description = L.T("Kayıtların kaydedileceği klasör"), SelectedPath = Core.I.Replay.Folder, ShowNewFolderButton = true })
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

        void Cursor_Click(object sender, RoutedEventArgs e) { S.ReplayCursor = ShowCursor.IsChecked == true; Changed(); Applied.Show(S.ReplayCursor ? "İmleç kayda girer" : "İmleç kayda girmez"); }

        void Battery_Click(object sender, RoutedEventArgs e)
        {
            S.ReplayPauseOnBattery = Battery.IsChecked == true;
            S.Save();
            Applied.Show(S.ReplayPauseOnBattery ? "Pilde duraklar" : "Pilde de kaydeder");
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
