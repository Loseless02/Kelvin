using System;
using System.IO;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using Kelvin.Hw;
using Kelvin.Nv;

namespace Kelvin.Ui
{
    public partial class DriverPage : UserControl, IPage
    {
        public string Title => "Sürücü";
        public string Sub => "NVIDIA ekran kartı sürücüsünü kontrol et, indir ve kur.";

        const string NvidiaApp = @"C:\Program Files\NVIDIA Corporation\NVIDIA App\CEF\NVIDIA App.exe";
        const string ControlPanel = @"shell:AppsFolder\NVIDIACorp.NVIDIAControlPanel_56jybvy8sckqj!NVIDIACorp.NVIDIAControlPanel";

        DriverJob Job => Core.I.Driver;
        bool checking;

        public DriverPage()
        {
            InitializeComponent();
            Studio.IsChecked = Core.I.S.StudioDriver;
            OpenApp.Visibility = File.Exists(NvidiaApp) ? Visibility.Visible : Visibility.Collapsed;
            Loaded += (s, e) =>
            {
                Job.Changed += OnJob;
                if (Job.Info == null && !Job.Busy) Check_Click(null, null); else Render();
            };
            Unloaded += (s, e) => Job.Changed -= OnJob;
        }

        public void Update(Snapshot s)
        {
            var nv = Core.I.Sensors.Nvml;
            if (Job.State == DriverJob.St.Installing)
            {
                Installed.Text = "…";
                Gpu.Text = L.T("Kurulum sürüyor");
            }
            else
            {
                Installed.Text = string.IsNullOrEmpty(nv?.DriverVersion) ? "—" : nv.DriverVersion;
                Gpu.Text = string.IsNullOrEmpty(s.GpuName) ? "NVIDIA kartı bulunamadı" : s.GpuName.Replace("NVIDIA ", "") + (s.HasBattery ? " · dizüstü" : "");
            }
            Render();   // every tick too: never stuck on a missed event
        }

        void OnJob() => Dispatcher.BeginInvoke(new Action(Render));

        /// <summary>Buttons follow the job, so reopening the window shows exactly where it is.</summary>
        void Render()
        {
            var info = Job.Info;
            var st = Job.State;
            string installed = Core.I.Sensors.Nvml?.DriverVersion;
            bool newer = info != null && DriverUpdate.IsNewer(info.Version, installed);

            if (info != null)
            {
                Latest.Text = info.Version;
                LatestInfo.Text = $"{TrDate(info.Date)} · {info.Size}";
                NotesBtn.Visibility = Visibility.Visible;
                Verdict.Text = st == DriverJob.St.Done ? "Sürücü kuruldu" : newer ? $"Yeni sürüm var: {info.Version}" : "Sürücü güncel";
                VerdictSub.Text = st == DriverJob.St.Done ? "" : newer
                    ? $"Kurulu {installed}. İndirme {info.Size}, kurulum birkaç dakika sürer."
                    : "Kurulu sürüm NVIDIA'nın en yenisiyle aynı. İstersen yine de indirip yeniden kurabilirsin.";
            }

            bool idle = st == DriverJob.St.Idle || st == DriverJob.St.Failed || st == DriverJob.St.Done;
            BothBtn.Visibility = info != null && idle ? Visibility.Visible : Visibility.Collapsed;
            DownloadBtn.Visibility = info != null && idle ? Visibility.Visible : Visibility.Collapsed;
            InstallBtn.Visibility = st == DriverJob.St.Ready ? Visibility.Visible : Visibility.Collapsed;
            CancelBtn.Visibility = st == DriverJob.St.Downloading ? Visibility.Visible : Visibility.Collapsed;
            CheckBtn.IsEnabled = !Job.Busy && !checking;
            Studio.IsEnabled = Clean.IsEnabled = !Job.Busy;

            Progress.Visibility = Job.Busy ? Visibility.Visible : Visibility.Collapsed;
            Progress.IsIndeterminate = st == DriverJob.St.Installing;
            Progress.Value = Job.Progress;
            if (st == DriverJob.St.Installing)
            {
                var took = DateTime.Now - Job.InstallStarted;
                ProgressText.Text = L.T(Job.Phase) + " · " + $"{(int)took.TotalMinutes}:{took.Seconds:00}" + " · " + L.T("genelde 3–8 dakika sürer, ekran birkaç kez kararabilir");
            }
            else ProgressText.Text = st == DriverJob.St.Downloading ? $"İndiriliyor… %{Job.Progress * 100:0}" : Job.Message;
        }

        async void Check_Click(object sender, RoutedEventArgs e)
        {
            if (Job.Busy) { Render(); return; }
            Core.I.Sensors.EnsureGpu();
            var nv = Core.I.Sensors.Nvml;
            if (nv == null || !nv.Ok) { Verdict.Text = "NVIDIA ekran kartı bulunamadı"; VerdictSub.Text = "Sürücü güncelleme sadece NVIDIA kartlarda çalışır."; return; }
            checking = true;
            CheckBtn.IsEnabled = false;
            Verdict.Text = "Kontrol ediliyor…";
            bool notebook = Core.I.Last.HasBattery, studio = Studio.IsChecked == true;
            string name = nv.Name;
            try
            {
                var info = await Task.Run(() => DriverUpdate.Latest(name, notebook, studio));
                Job.SetInfo(info);
                Core.I.S.LastDriverCheck = DateTime.Now.ToString("s");
                Core.I.S.Save();
            }
            catch (Exception ex)
            {
                Verdict.Text = "Kontrol edilemedi";
                VerdictSub.Text = ex is System.Net.WebException ? "İnternet bağlantısını kontrol et." : ex.Message;
            }
            finally { checking = false; Render(); }
        }

        async void Download_Click(object sender, RoutedEventArgs e) => await Job.Download(false, Clean.IsChecked == true);
        async void Both_Click(object sender, RoutedEventArgs e) => await Job.Download(true, Clean.IsChecked == true);
        async void Install_Click(object sender, RoutedEventArgs e) => await Job.Install(Clean.IsChecked == true);
        void Cancel_Click(object sender, RoutedEventArgs e) => Job.Cancel();

        void Notes_Click(object sender, RoutedEventArgs e)
        {
            var url = Job.Info?.DetailsUrl;
            if (url?.StartsWith("https://www.nvidia.com/") == true) Rec.Shell.Open(url);
        }

        void OpenApp_Click(object sender, RoutedEventArgs e) => Rec.Shell.Open(NvidiaApp);
        void OpenPanel_Click(object sender, RoutedEventArgs e) => Rec.Shell.Open(ControlPanel);

        static string TrDate(string nvidiaDate)
        {
            return DateTime.TryParseExact(nvidiaDate, "ddd MMM dd, yyyy", System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out var d)
                ? d.ToString("d MMMM yyyy", L.Culture) : nvidiaDate;
        }

        void Studio_Click(object sender, RoutedEventArgs e)
        {
            Core.I.S.StudioDriver = Studio.IsChecked == true;
            Core.I.S.Save();
            Applied.Show(Core.I.S.StudioDriver ? "Studio sürücüsü aranacak" : "Game Ready sürücüsü aranacak");
            Check_Click(null, null);
        }
    }
}
