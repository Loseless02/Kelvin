using System;
using System.Diagnostics;
using System.Linq;
using System.Windows.Media;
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
            BuildHotkeys();
            BuildLook();
        }

        void BuildLook()
        {
            var S = Core.I.S;
            Segments.Build(ThemeSeg, Themes.All.Select((t, i) => (t.Name, i)).ToArray(), Math.Max(0, Array.FindIndex(Themes.All, t => t.Id == S.Theme)), i =>
            {
                S.Theme = Themes.All[i].Id; S.Save(); Themes.Apply(S);
            }, "Tema");
            Swatches(Accent1Row, S.Accent1, false, c => { S.Accent1 = c; S.Save(); Themes.Apply(S); Applied.Show(L.T("Vurgu rengi")); });
            Swatches(Accent2Row, S.Accent2, true, c => { S.Accent2 = c; S.Save(); Themes.Apply(S); Applied.Show(c.Length == 0 ? L.T("Tek renk") : L.T("İki renkli geçiş")); });
            Anim.IsChecked = S.Animations;
            TipsOn.IsChecked = S.Tips;
            Segments.Build(LangSeg, new[] { ("Windows'a göre", 0), ("Türkçe", 1), ("English", 2) }, S.Language == "tr" ? 1 : S.Language == "en" ? 2 : 0, i =>
            {
                S.Language = i == 1 ? "tr" : i == 2 ? "en" : "";
                S.Save();
                L.Load(S.Language);
                App.Current.Relocalize();
            }, "Dil", confirm: false);
        }

        /// <summary>Round color swatches; with allowNone a first "none" swatch.</summary>
        void Swatches(Panel host, string current, bool allowNone, Action<string> pick)
        {
            host.Children.Clear();
            var all = (allowNone ? new[] { "" } : new string[0]).Concat(Themes.Swatches);
            foreach (var hex in all)
            {
                string h = hex;
                bool sel = string.Equals(h, current ?? "", StringComparison.OrdinalIgnoreCase);
                var dot = new Border
                {
                    Width = 26, Height = 26, CornerRadius = new CornerRadius(13),
                    Background = h.Length == 0 ? (Brush)Fmt.Res("Surface3") : new SolidColorBrush(Themes.Parse(h)),
                    BorderBrush = sel ? Fmt.Res("Text") : Fmt.Res("Line"), BorderThickness = new Thickness(sel ? 2 : 1),
                    Child = h.Length == 0 ? new TextBlock { Text = "—", Foreground = Fmt.Res("Text2"), HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center } : null,
                };
                var b = new Button { Content = dot, Margin = new Thickness(0, 0, 8, 6), Cursor = System.Windows.Input.Cursors.Hand, Padding = new Thickness(0), BorderThickness = new Thickness(0), Background = Brushes.Transparent };
                b.Template = (ControlTemplate)System.Windows.Markup.XamlReader.Parse(
                    "<ControlTemplate TargetType='Button' xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation'><ContentPresenter/></ControlTemplate>");
                b.FocusVisualStyle = (Style)Application.Current.Resources["FocusRing"];
                System.Windows.Automation.AutomationProperties.SetName(b, h.Length == 0 ? L.T("Geçiş yok") : h);
                b.Click += (s, e) => { pick(h); Swatches(host, h, allowNone, pick); };
                host.Children.Add(b);
            }
        }

        void Anim_Click(object sender, RoutedEventArgs e)
        {
            Core.I.S.Animations = Anim.IsChecked == true; Core.I.S.Save();
            Applied.Show(Core.I.S.Animations ? L.T("Animasyonlar açık") : L.T("Animasyonlar kapalı"));
        }

        void Tips_Click(object sender, RoutedEventArgs e)
        {
            Core.I.S.Tips = TipsOn.IsChecked == true;
            if (Core.I.S.Tips) Core.I.S.TipsSeen.Clear();
            Core.I.S.Save();
            Applied.Show(Core.I.S.Tips ? L.T("İpuçları açık") : L.T("İpuçları kapalı"));
        }

        void BuildHotkeys()
        {
            HotkeyRows.Children.Clear();
            foreach (var a in HotkeyActions.All)
            {
                var row = new DockPanel { Margin = new Thickness(0, 3, 0, 3) };
                var box = new HotkeyBox(HotkeyActions.Keys(Core.I.S, a.Id));
                System.Windows.Automation.AutomationProperties.SetName(box, a.Label + " kısayolu");
                var note = new TextBlock { Foreground = Fmt.Res("Warm"), FontSize = 12, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(12, 0, 0, 0) };
                note.Text = App.Current.HotkeyTaken.Contains(a.Id) ? "başka bir program kullanıyor" : "";
                DockPanel.SetDock(box, Dock.Right);
                DockPanel.SetDock(note, Dock.Right);
                row.Children.Add(box);
                row.Children.Add(note);
                row.Children.Add(new TextBlock { Text = a.Label, VerticalAlignment = VerticalAlignment.Center });
                string id = a.Id;
                box.Picked += keys =>
                {
                    Core.I.S.Hotkeys[id] = keys;
                    Core.I.S.Save();
                    App.Current.RegisterHotkeys();
                    note.Text = App.Current.HotkeyTaken.Contains(id) ? "başka bir program kullanıyor" : "";
                    Applied.Show(keys.Length == 0 ? a.Label + ": kısayol kaldırıldı" : a.Label + ": " + keys);
                };
                HotkeyRows.Children.Add(row);
            }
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
            if (ok) Applied.Show(Autostart.IsChecked == true ? "Windows ile tepside başlar" : "Windows ile başlamaz");
        }

        void Tray_Click(object sender, RoutedEventArgs e)
        {
            Core.I.S.CloseToTray = Tray.IsChecked == true;
            Core.I.S.Save();
            Applied.Show(Core.I.S.CloseToTray ? "Kapatınca tepside kalır" : "Kapatınca tamamen çıkar");
        }

        void Reset_Click(object sender, RoutedEventArgs e) { Core.I.Sensors.ResetStats(); Applied.Show("En düşük/yüksek değerler sıfırlandı"); }

        void Github_Click(object sender, RoutedEventArgs e) => Rec.Shell.Open("https://github.com/Loseless02/Kelvin");

        void Folder_Click(object sender, RoutedEventArgs e)
        {
            Directory.CreateDirectory(Settings.Dir);
            Process.Start("explorer.exe", "\"" + Settings.Dir + "\"");
        }
    }
}
