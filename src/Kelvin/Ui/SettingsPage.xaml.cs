using System.Diagnostics;
using System.IO;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using Kelvin.Hw;
using Kelvin.Sys;

namespace Kelvin.Ui
{
    public partial class SettingsPage : UserControl, IPage
    {
        public string Title => "Ayarlar";
        public string Sub => "Başlangıç, tepsi ve hakkında.";

        public SettingsPage()
        {
            InitializeComponent();
            Tray.IsChecked = Core.I.S.CloseToTray;
            var v = typeof(App).Assembly.GetName().Version;
            About.Text = $"Kelvin {v.Major}.{v.Minor}.{v.Build} · {Core.I.Sensors.CpuName} · {(Core.I.Elevated ? "yönetici" : "normal kullanıcı")} olarak çalışıyor";
            Loaded += async (s, e) => Autostart.IsChecked = await Task.Run(() => Sys.Autostart.Enabled());
        }

        public void Update(Snapshot s) { }

        async void Autostart_Click(object sender, RoutedEventArgs e)
        {
            bool want = Autostart.IsChecked == true;
            Autostart.IsEnabled = false;
            bool ok = await Task.Run(() => Sys.Autostart.Set(want));
            Autostart.IsChecked = await Task.Run(() => Sys.Autostart.Enabled());
            Autostart.IsEnabled = true;
            Result.Text = ok ? "" : "Değiştirilemedi (yönetici izni verilmedi).";
        }

        void Tray_Click(object sender, RoutedEventArgs e)
        {
            Core.I.S.CloseToTray = Tray.IsChecked == true;
            Core.I.S.Save();
        }

        void Reset_Click(object sender, RoutedEventArgs e) => Core.I.Sensors.ResetStats();

        void Github_Click(object sender, RoutedEventArgs e) => Rec.Shell.Open("https://github.com/Loseless02/Kelvin");

        void Folder_Click(object sender, RoutedEventArgs e)
        {
            Directory.CreateDirectory(Settings.Dir);
            Process.Start("explorer.exe", "\"" + Settings.Dir + "\"");
        }
    }
}
