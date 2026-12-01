using System.Windows;
using System.Windows.Controls;
using Kelvin.Hw;

namespace Kelvin.Ui
{
    public partial class ModePicker : UserControl
    {
        public ModePicker()
        {
            InitializeComponent();
            // each picker is its own radio group
            string g = "mode" + GetHashCode();
            Silent.GroupName = Balanced.GroupName = Turbo.GroupName = g;
            Loaded += (s, e) => { Core.I.ModeChanged += Refresh; Refresh(); };
            if (!Core.I.IsAsus) { NotAsus.Visibility = Visibility.Visible; Cards.IsEnabled = false; Cards.Opacity = 0.5; }
            Unloaded += (s, e) => Core.I.ModeChanged -= Refresh;
        }

        bool refreshing;

        void Refresh()
        {
            refreshing = true;
            int m = Core.I.EffectiveMode;
            Silent.IsChecked = m == AsusAcpi.Silent;
            Balanced.IsChecked = m == AsusAcpi.Balanced;
            Turbo.IsChecked = m == AsusAcpi.Turbo;
            refreshing = false;
        }

        // Checked (not Click) so keyboard, mouse and screen readers all switch the mode.
        async void Pick(object sender, RoutedEventArgs e)
        {
            if (refreshing || !IsLoaded) return;
            int mode = sender == Silent ? AsusAcpi.Silent : sender == Turbo ? AsusAcpi.Turbo : AsusAcpi.Balanced;
            bool ok = await Core.I.SetModeAsync(mode);
            if (!ok && Window.GetWindow(this) is MainWindow w) w.ShowToast("Mod değiştirilemedi: ASUS sürücüsü yanıt vermedi");
            else if (ok) Applied.Show(Fmt.ModeName(mode) + " mod" + (Core.I.S.SyncWindowsPower ? ", Windows güç modu da" : ""));
            Refresh();
        }
    }
}
