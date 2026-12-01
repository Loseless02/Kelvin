using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using Kelvin.Hw;
using Kelvin.Sys;

namespace Kelvin.Ui
{
    public partial class PowerPage : UserControl, IPage
    {
        public string Title => "Fan ve güç";
        public string Sub => "Mod, otomatik geçiş, pil sınırı ve Armoury Crate'in arka planı.";

        static readonly (string, int)[] Modes = { ("Kapalı", -1), ("Sessiz", AsusAcpi.Silent), ("Dengeli", AsusAcpi.Balanced), ("Turbo", AsusAcpi.Turbo) };
        int tick;

        public PowerPage()
        {
            InitializeComponent();
            var s = Core.I.S;
            SyncWin.IsChecked = s.SyncWindowsPower;
            Segments.Build(AcSeg, Modes, s.AutoModeAc, v => { s.AutoModeAc = v; s.Save(); }, "Prize takılınca");
            Segments.Build(BatSeg, Modes, s.AutoModeBattery, v => { s.AutoModeBattery = v; s.Save(); }, "Pile geçince");
            Segments.Build(LimitSeg, new[] { ("%60", 60), ("%80", 80), ("%100 (sınırsız)", 100) }, s.BatteryLimit, SetLimit, "Şarj sınırı");
            CurveNote.Visibility = Core.I.IsAsus && !Core.I.Sensors.Acpi.SupportsFanCurves() ? Visibility.Visible : Visibility.Collapsed;
            LimitSeg.IsEnabled = AcSeg.IsEnabled = BatSeg.IsEnabled = Core.I.IsAsus;
            if (!Core.I.IsAsus) LimitResult.Text = "ASUS dizüstülerinde çalışır.";
            RefreshServices();
            Loaded += async (s2, e2) => await LoadPlan();
            IsVisibleChanged += async (s2, e2) => { if (IsVisible) await LoadPlan(); };
        }

        async Task LoadPlan()
        {
            var plans = await Task.Run(() => PowerPlans.List());
            var active = plans.Find(p => p.Active);
            PlanText.Text = active == null ? "Aktif plan okunamadı."
                : $"Aktif: {active.Name}." + (System.Text.RegularExpressions.Regex.IsMatch(active.Name, "saver|tasarruf", System.Text.RegularExpressions.RegexOptions.IgnoreCase)
                    ? " Bu plan oyunda işlemciyi kısabilir." : "");
        }

        void PowerOptions_Click(object sender, RoutedEventArgs e) => Rec.Shell.Run("control.exe", "/name Microsoft.PowerOptions");

        void SetLimit(int pct)
        {
            bool ok = Core.I.Sensors.Acpi.SetBatteryLimit(pct);
            if (ok) { Core.I.S.BatteryLimit = pct; Core.I.S.Save(); }
            LimitResult.Text = ok ? (pct < 100 ? $"Pil %{pct}'de şarjı durduracak. Kelvin her açılışta sınırı yeniden uygular." : "Sınır kaldırıldı.") : "Bu model şarj sınırını kabul etmedi.";
            LimitResult.Margin = new Thickness(0, 4, 0, 0);
        }

        void SyncWin_Click(object sender, RoutedEventArgs e)
        {
            Core.I.S.SyncWindowsPower = SyncWin.IsChecked == true;
            Core.I.S.Save();
            Applied.Show(Core.I.S.SyncWindowsPower ? "Windows güç modu Kelvin'in moduyla değişecek" : "Windows güç moduna dokunulmayacak");
            int m = Core.I.EffectiveMode;
            if (Core.I.S.SyncWindowsPower && m >= 0) Task.Run(() => WinPower.Set(WinPower.FromAsusMode(m)));
        }

        public void Update(Snapshot s)
        {
            int w = Core.I.WinPowerMode;
            WinModeText.Text = "Şu an Windows: " + (w == 0 ? "En iyi güç verimliliği" : w == 2 ? "En iyi performans" : w == 1 ? "Dengeli" : "bilinmiyor");
            if (++tick % 10 == 0) RefreshServices();
        }

        void RefreshServices()
        {
            var list = AsusServices.List();
            int n = list.Count(x => x.Running);
            SvcText.Text = list.Count == 0 ? "Bu bilgisayarda ASUS servisi yok." : n == 0 ? "ASUS servislerinin hiçbiri çalışmıyor." : $"{n} ASUS servisi arka planda çalışıyor:";
            SvcList.ItemsSource = list.Select(x => new
            {
                x.Display, Desc = L.T(x.Desc),
                State = L.T(x.Running ? "çalışıyor" : x.Manual ? "durduruldu" : "kapalı"),
                Dot = x.Running ? Fmt.Res("Warm") : Fmt.Res("Text3"),
            }).ToList();
            SvcStop.IsEnabled = n > (KeepFn.IsChecked == true && list.Any(x => x.Running && x.Name == "ASUSOptimization") ? 1 : 0);
        }

        async void SvcStop_Click(object sender, RoutedEventArgs e) => await ToggleServices(true);
        async void SvcStart_Click(object sender, RoutedEventArgs e) => await ToggleServices(false);

        async Task ToggleServices(bool disable)
        {
            SvcStop.IsEnabled = SvcStart.IsEnabled = false;
            SvcText.Text = disable ? "Durduruluyor… (yönetici izni istenecek)" : "Başlatılıyor… (yönetici izni istenecek)";
            bool keep = KeepFn.IsChecked == true;
            bool ok = await Task.Run(() => AsusServices.Toggle(disable, keep));
            SvcStart.IsEnabled = true;
            RefreshServices();
            if (!ok) SvcText.Text += " İzin verilmedi.";
        }
    }
}
