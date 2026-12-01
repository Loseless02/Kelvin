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
            CurveNote.Visibility = Core.I.Sensors.Acpi.SupportsFanCurves() ? Visibility.Collapsed : Visibility.Visible;
            RefreshServices();
            Loaded += async (s2, e2) => await LoadPlans();
        }

        System.Collections.Generic.List<PowerPlans.Plan> plans = new System.Collections.Generic.List<PowerPlans.Plan>();

        async Task LoadPlans()
        {
            plans = await Task.Run(() => PowerPlans.List());
            var items = new (string, int)[plans.Count];
            int active = -1;
            for (int i = 0; i < plans.Count; i++) { items[i] = (plans[i].Name, i); if (plans[i].Active) active = i; }
            Segments.Build(PlanSeg, items, active, async i =>
            {
                var id = plans[i].Id;
                bool ok = await Task.Run(() => PowerPlans.Activate(id));
                if (!ok && Window.GetWindow(this) is MainWindow w) w.ShowToast("Plan değiştirilemedi");
                await LoadPlans();
            }, "Güç planı");
        }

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
            int n = AsusServices.Running();
            SvcText.Text = n == 0 ? "ASUS servislerinin hiçbiri çalışmıyor." : $"{n} ASUS servisi arka planda çalışıyor.";
            SvcStop.IsEnabled = n > 0;
        }

        async void SvcStop_Click(object sender, RoutedEventArgs e) => await ToggleServices(true);
        async void SvcStart_Click(object sender, RoutedEventArgs e) => await ToggleServices(false);

        async Task ToggleServices(bool disable)
        {
            SvcStop.IsEnabled = SvcStart.IsEnabled = false;
            SvcText.Text = disable ? "Durduruluyor… (yönetici izni istenecek)" : "Başlatılıyor… (yönetici izni istenecek)";
            bool ok = await Task.Run(() => AsusServices.Toggle(disable));
            SvcStart.IsEnabled = true;
            RefreshServices();
            if (!ok) SvcText.Text += " İzin verilmedi.";
        }
    }
}
