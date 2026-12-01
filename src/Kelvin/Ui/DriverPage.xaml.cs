using System;
using System.Diagnostics;
using System.IO;
using System.Threading;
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

        DriverInfo latest;
        CancellationTokenSource cts;
        bool busy;

        public DriverPage()
        {
            InitializeComponent();
            Studio.IsChecked = Core.I.S.StudioDriver;
            Loaded += (s, e) => { if (latest == null && !busy) Check_Click(null, null); };
        }

        public void Update(Snapshot s)
        {
            var nv = Core.I.Sensors.Nvml;
            Installed.Text = string.IsNullOrEmpty(nv?.DriverVersion) ? "—" : nv.DriverVersion;
            Gpu.Text = string.IsNullOrEmpty(s.GpuName) ? "NVIDIA kartı bulunamadı" : s.GpuName.Replace("NVIDIA ", "") + (s.HasBattery ? " · dizüstü" : "");
        }

        async void Check_Click(object sender, RoutedEventArgs e)
        {
            Core.I.Sensors.EnsureGpu();
            var nv = Core.I.Sensors.Nvml;
            if (nv == null || !nv.Ok) { Verdict.Text = "NVIDIA ekran kartı bulunamadı"; return; }
            busy = true;
            CheckBtn.IsEnabled = false;
            Verdict.Text = "Kontrol ediliyor…";
            bool notebook = Core.I.Last.HasBattery, studio = Studio.IsChecked == true;
            string name = nv.Name;
            try
            {
                latest = await Task.Run(() => DriverUpdate.Latest(name, notebook, studio));
                Latest.Text = latest.Version;
                LatestInfo.Text = $"{TrDate(latest.Date)} · {latest.Size}";
                NotesBtn.Visibility = Visibility.Visible;
                Core.I.S.LastDriverCheck = DateTime.Now.ToString("s");
                Core.I.S.Save();
                if (DriverUpdate.IsNewer(latest.Version, nv.DriverVersion))
                {
                    Verdict.Text = $"Yeni sürüm var: {latest.Version}";
                    VerdictSub.Text = $"Kurulu {nv.DriverVersion}. İndirme {latest.Size}, kurulum birkaç dakika sürer.";
                    InstallBtn.Visibility = Visibility.Visible;
                }
                else
                {
                    Verdict.Text = "Sürücü güncel";
                    VerdictSub.Text = "Kurulu sürüm NVIDIA'nın en yenisiyle aynı.";
                    InstallBtn.Visibility = Visibility.Collapsed;
                }
            }
            catch (Exception ex)
            {
                Verdict.Text = "Kontrol edilemedi";
                VerdictSub.Text = ex is System.Net.WebException ? "İnternet bağlantısını kontrol et." : ex.Message;
            }
            finally { CheckBtn.IsEnabled = true; busy = false; }
        }

        async void Install_Click(object sender, RoutedEventArgs e)
        {
            if (latest == null) return;
            busy = true;
            cts = new CancellationTokenSource();
            InstallBtn.IsEnabled = CheckBtn.IsEnabled = false;
            CancelBtn.Visibility = Progress.Visibility = Visibility.Visible;
            Progress.Value = 0;
            ProgressText.Text = "İndiriliyor…";
            var info = latest;
            bool clean = Clean.IsChecked == true;
            string file = null;
            try
            {
                file = await Task.Run(() => DriverUpdate.Download(info, p => Dispatcher.BeginInvoke(new Action(() =>
                {
                    Progress.Value = p;
                    ProgressText.Text = $"İndiriliyor… %{p * 100:0}";
                })), cts.Token));
                CancelBtn.Visibility = Visibility.Collapsed;
                ProgressText.Text = "İmza kontrol ediliyor ve kuruluyor… ekran birkaç kez kararabilir.";
                Progress.IsIndeterminate = true;
                int code = await Task.Run(() => DriverUpdate.Install(file, clean));
                Progress.IsIndeterminate = false;
                Progress.Visibility = Visibility.Collapsed;
                bool ok = code == 0 || code == 1; // 1 = done, reboot recommended
                ProgressText.Text = ok ? (code == 1 ? "Kuruldu. Yeniden başlatman önerilir." : "Kuruldu.") : "Kurulum hata kodu verdi: " + code;
                if (ok) { Verdict.Text = "Sürücü kuruldu: " + info.Version; InstallBtn.Visibility = Visibility.Collapsed; }
            }
            catch (OperationCanceledException) { ProgressText.Text = "İndirme iptal edildi."; }
            catch (System.ComponentModel.Win32Exception) { ProgressText.Text = "Yönetici izni verilmedi, kurulum yapılmadı."; }
            catch (Exception ex) { ProgressText.Text = ex.Message; }
            finally
            {
                if (file != null) try { File.Delete(file); } catch { }
                Progress.IsIndeterminate = false;
                if (!ProgressText.Text.StartsWith("Kuruldu")) Progress.Visibility = Visibility.Collapsed;
                CancelBtn.Visibility = Visibility.Collapsed;
                InstallBtn.IsEnabled = CheckBtn.IsEnabled = true;
                busy = false;
            }
        }

        static string TrDate(string nvidiaDate)
        {
            return DateTime.TryParseExact(nvidiaDate, "ddd MMM dd, yyyy", System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out var d)
                ? d.ToString("d MMMM yyyy", System.Globalization.CultureInfo.GetCultureInfo("tr-TR")) : nvidiaDate;
        }

        void Cancel_Click(object sender, RoutedEventArgs e) => cts?.Cancel();

        void Notes_Click(object sender, RoutedEventArgs e)
        {
            if (latest?.DetailsUrl?.StartsWith("https://www.nvidia.com/") == true) Rec.Shell.Open(latest.DetailsUrl);
        }

        void Studio_Click(object sender, RoutedEventArgs e)
        {
            Core.I.S.StudioDriver = Studio.IsChecked == true;
            Core.I.S.Save();
            latest = null;
            InstallBtn.Visibility = Visibility.Collapsed;
            Check_Click(null, null);
        }
    }
}
