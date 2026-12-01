using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using Kelvin.Hw;
using Kelvin.Nv;
using Kelvin.Sys;

namespace Kelvin.Ui
{
    public sealed class ProfileItem
    {
        public GameProfile G { get; set; }
        public string Name => G.Name;
        public string Exe => G.Exe;
        public string Detail => string.IsNullOrEmpty(G.Source) ? G.Exe : G.Source + " · " + G.Exe;
        public string RemoveLabel => G.Name + " profilini kaldır";
    }

    public partial class GamesPage : UserControl, IPage
    {
        public string Title => "Oyunlar";
        public string Sub => "Her oyun için mod, öncelik ve NVIDIA ayarları. Oyun açılınca kendiliğinden uygulanır.";

        GameProfile cur;
        bool loading;
        string detectedKey = "";
        DateTime deleteArmed;

        static readonly (string, int)[] Modes = { ("Değiştirme", -1), ("Sessiz", AsusAcpi.Silent), ("Dengeli", AsusAcpi.Balanced), ("Turbo", AsusAcpi.Turbo) };
        static readonly (string, int)[] Win = { ("Değiştirme", -1), ("Verimlilik", 0), ("Dengeli", 1), ("En iyi performans", 2) };
        static readonly (string, int)[] Prio = { ("Değiştirme", 0), ("Normalin üstü", 0x8000), ("Yüksek", 0x80) };
        static readonly (string, int)[] Caps = { ("Kapalı", 0), ("30", 30), ("45", 45), ("60", 60), ("75", 75), ("90", 90), ("120", 120), ("144", 144) };
        static readonly (string, int)[] Vsync = { ("Oyun seçsin", -1), ("Kapalı", 0), ("Açık", 1) };

        public GamesPage()
        {
            InitializeComponent();
            Reload(null);
        }

        void Reload(GameProfile select)
        {
            var items = Core.I.S.Games.Select(g => new ProfileItem { G = g }).ToList();
            List.ItemsSource = items;
            Empty.Visibility = items.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
            var pick = items.FirstOrDefault(i => i.G == select) ?? items.FirstOrDefault();
            List.SelectedItem = pick;
            if (pick == null) { cur = null; Editor.Visibility = Visibility.Collapsed; Intro.Visibility = Visibility.Visible; }
            RefreshDetected(true);
            int hidden = Core.I.S.IgnoredGames.Count;
            Unhide.Content = $"Kaldırılanları geri getir ({hidden})";
            Unhide.Visibility = hidden > 0 ? Visibility.Visible : Visibility.Collapsed;
        }

        async void Scan_Click(object sender, RoutedEventArgs e)
        {
            ScanBtn.IsEnabled = false;
            ScanBtn.Content = "Taranıyor…";
            try
            {
                var found = await Task.Run(() => GameScanner.Scan());
                var S = Core.I.S;
                int added = 0;
                GameProfile first = null;
                foreach (var f in found)
                {
                    if (S.Games.Any(g => string.Equals(g.Exe, f.Exe, StringComparison.OrdinalIgnoreCase))) continue;
                    if (S.IgnoredGames.Contains(f.Exe, StringComparer.OrdinalIgnoreCase)) continue;
                    var g = new GameProfile { Exe = f.Exe, Path = f.Path, Name = f.Name, Source = f.Source, AsusMode = AsusAcpi.Turbo, Priority = 0x8000 };
                    S.Games.Add(g);
                    first = first ?? g;
                    added++;
                }
                S.Games.Sort((a, b) => string.Compare(a.Name, b.Name, StringComparison.CurrentCultureIgnoreCase));
                S.Save();
                Reload(first ?? cur);
                Note(added == 0 ? $"Yeni oyun yok ({found.Count} oyun zaten listede ya da kaldırılmış)."
                                : $"{added} oyun eklendi. Açılınca Turbo ve öncelik devrede; NVIDIA ayarları için oyunu seçip Kaydet. Yanlış olanı × ile kaldır.");
            }
            catch (Exception ex) { Note("Tarama başarısız: " + ex.Message); }
            finally { ScanBtn.IsEnabled = true; ScanBtn.Content = "Oyunları otomatik bul"; }
        }

        void Note(string msg) { if (Window.GetWindow(this) is MainWindow w) w.ShowToast(msg); }

        /// <summary>One click, no question: a wrong detection should be cheap to throw away.</summary>
        void Remove_Click(object sender, RoutedEventArgs e)
        {
            if (!((sender as FrameworkElement)?.Tag is ProfileItem item)) return;
            e.Handled = true;
            var S = Core.I.S;
            if (!S.IgnoredGames.Contains(item.G.Exe, StringComparer.OrdinalIgnoreCase)) S.IgnoredGames.Add(item.G.Exe);
            RemoveProfile(item.G);
        }

        void Unhide_Click(object sender, RoutedEventArgs e)
        {
            Core.I.S.IgnoredGames.Clear();
            Core.I.S.Save();
            Reload(cur);
            Note("Kaldırılanlar bir sonraki taramada yeniden bulunur.");
        }

        void List_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            cur = (List.SelectedItem as ProfileItem)?.G;
            Editor.Visibility = cur == null ? Visibility.Collapsed : Visibility.Visible;
            Intro.Visibility = cur == null ? Visibility.Visible : Visibility.Collapsed;
            if (cur == null) return;
            loading = true;
            GameName.Text = cur.Name;
            GamePath.Text = string.IsNullOrEmpty(cur.Path) ? cur.Exe + " · dosya yolu bilinmiyor" : cur.Path;
            Enabled.IsChecked = cur.Enabled;
            Segments.Build(ModeSeg, Modes, cur.AsusMode, v => { cur.AsusMode = v; Changed(null, null); }, "Performans modu");
            Segments.Build(WinSeg, Win, cur.WinPower, v => { cur.WinPower = v; Changed(null, null); }, "Windows güç modu");
            Segments.Build(PrioSeg, Prio, (int)cur.Priority, v => { cur.Priority = (uint)v; Changed(null, null); }, "Öncelik");
            Segments.Build(CapSeg, Caps, cur.FpsCap, v => { cur.FpsCap = v; Changed(null, null); }, "FPS sınırı");
            Segments.Build(VsyncSeg, Vsync, cur.VSync, v => { cur.VSync = v; Changed(null, null); }, "V-Sync");
            HighPerf.IsChecked = cur.GpuHighPerf;
            HighPerf.IsEnabled = !string.IsNullOrEmpty(cur.Path);
            HighPerf.ToolTip = HighPerf.IsEnabled ? null : "Dosya yolu gerekli: oyunu 'Dosyadan ekle' ile ekle.";
            LowLat.IsChecked = cur.LowLatency;
            MaxPower.IsChecked = cur.MaxPower;
            Status.Text = "";
            DeleteBtn.Content = "Profili sil";
            loading = false;
        }

        void Changed(object sender, RoutedEventArgs e)
        {
            if (loading || cur == null) return;
            cur.Enabled = Enabled.IsChecked == true;
            cur.GpuHighPerf = HighPerf.IsChecked == true;
            cur.LowLatency = LowLat.IsChecked == true;
            cur.MaxPower = MaxPower.IsChecked == true;
            Status.Text = "Kaydedilmedi";
        }

        async void Save_Click(object sender, RoutedEventArgs e)
        {
            if (cur == null) return;
            var g = cur;
            Core.I.S.Save();
            SaveBtn.IsEnabled = false;
            Status.Text = "Uygulanıyor…";
            string err = await Task.Run(() =>
            {
                try
                {
                    if (!string.IsNullOrEmpty(g.Path)) GpuPreference.Set(g.Path, g.GpuHighPerf);
                    if (!string.IsNullOrEmpty(Core.I.Last.GpuName))
                        NvDrs.Apply(g.Exe,
                            (NvDrs.FpsLimit, g.FpsCap > 0 ? (uint?)g.FpsCap : null),
                            (NvDrs.PreRender, g.LowLatency ? (uint?)1 : null),
                            (NvDrs.PowerMode, g.MaxPower ? (uint?)1 : null),
                            (NvDrs.VSync, g.VSync < 0 ? null : (uint?)(g.VSync == 0 ? NvDrs.VSyncOff : NvDrs.VSyncOn)));
                    return null;
                }
                catch (Exception ex) { return ex.Message; }
            });
            SaveBtn.IsEnabled = true;
            Status.Text = err == null ? "Kaydedildi" : "Kaydedildi, NVIDIA ayarı yazılamadı: " + err;
            if (Core.I.ActiveGame != null && err == null) Status.Text += ". Mod/öncelik bir sonraki açılışta.";
        }

        void Delete_Click(object sender, RoutedEventArgs e)
        {
            if (cur == null) return;
            if ((DateTime.Now - deleteArmed).TotalSeconds > 4) { deleteArmed = DateTime.Now; DeleteBtn.Content = "Emin misin? Tekrar tıkla"; return; }
            RemoveProfile(cur);
        }

        async void RemoveProfile(GameProfile g)
        {
            Core.I.S.Games.Remove(g);
            Core.I.S.Save();
            Reload(cur == g ? null : cur);
            await Task.Run(() =>
            {
                try
                {
                    if (g.GpuHighPerf && !string.IsNullOrEmpty(g.Path)) GpuPreference.Set(g.Path, false);
                    NvDrs.Apply(g.Exe, (NvDrs.FpsLimit, null), (NvDrs.PreRender, null), (NvDrs.PowerMode, null), (NvDrs.VSync, null));
                    NvDrs.RemoveOwnProfile(g.Exe);
                }
                catch { }
            });
        }

        void Add(string exe, string path)
        {
            if (string.IsNullOrEmpty(exe)) return;
            var existing = Core.I.S.Games.FirstOrDefault(x => string.Equals(x.Exe, exe, StringComparison.OrdinalIgnoreCase));
            if (existing != null) { Reload(existing); return; }
            string name = Path.GetFileNameWithoutExtension(exe);
            try
            {
                if (!string.IsNullOrEmpty(path))
                {
                    var vi = FileVersionInfo.GetVersionInfo(path);
                    string pretty = !string.IsNullOrWhiteSpace(vi.ProductName) ? vi.ProductName : vi.FileDescription;
                    if (!string.IsNullOrWhiteSpace(pretty) && pretty.Length < 48) name = pretty.Trim();
                }
            }
            catch { }
            var g = new GameProfile { Exe = exe, Path = path ?? "", Name = name, AsusMode = AsusAcpi.Turbo, Priority = 0x8000, GpuHighPerf = !string.IsNullOrEmpty(path) };
            Core.I.S.Games.Add(g);
            Core.I.S.Save();
            Reload(g);
            Status.Text = "Eklendi; mod ve öncelik oyun açılınca devrede. NVIDIA ayarları için Kaydet.";
        }

        void AddFile_Click(object sender, RoutedEventArgs e)
        {
            var dlg = new Microsoft.Win32.OpenFileDialog { Filter = "Oyun (*.exe)|*.exe", Title = "Oyunun .exe dosyasını seç" };
            if (dlg.ShowDialog(Window.GetWindow(this)) == true) Add(Path.GetFileName(dlg.FileName), dlg.FileName);
        }

        static readonly string[] Boring = { "svchost.exe", "explorer.exe", "dwm.exe", "chrome.exe", "msedge.exe", "firefox.exe", "Kelvin.exe",
            "SearchHost.exe", "StartMenuExperienceHost.exe", "MsMpEng.exe", "TextInputHost.exe", "ShellExperienceHost.exe", "RuntimeBroker.exe", "Memory Compression",
            "System", "Registry", "csrss.exe", "WmiPrvSE.exe", "Code.exe", "Discord.exe", "Spotify.exe", "steamwebhelper.exe", "msedgewebview2.exe", "audiodg.exe" };

        void AddRunning_Click(object sender, RoutedEventArgs e)
        {
            int session = Process.GetCurrentProcess().SessionId;
            var known = Core.I.S.Games.Select(g => g.Exe).ToList();
            var windowed = Native.PidsWithWindows();
            var cands = Core.I.Processes.Where(p => p.Session == session && (windowed.Contains(p.Pid) || Core.I.DetectedGames.Contains(p.Name))
                    && !Boring.Contains(p.Name, StringComparer.OrdinalIgnoreCase) && !known.Contains(p.Name, StringComparer.OrdinalIgnoreCase))
                .GroupBy(p => p.Name).Select(g => g.OrderByDescending(p => p.PrivateMb).First())
                .OrderByDescending(p => Core.I.DetectedGames.Contains(p.Name)).ThenByDescending(p => p.PrivateMb).Take(14).ToList();
            var menu = new ContextMenu { PlacementTarget = AddRunning, Placement = System.Windows.Controls.Primitives.PlacementMode.Top };
            foreach (var p in cands)
            {
                var proc = p;
                var mi = new MenuItem { Header = $"{p.Name}   {p.PrivateMb:N0} MB" };
                mi.Click += (s2, e2) => Add(proc.Name, Native.ProcessPath(proc.Pid));
                menu.Items.Add(mi);
            }
            if (cands.Count == 0) menu.Items.Add(new MenuItem { Header = "Önce oyunu aç", IsEnabled = false });
            menu.IsOpen = true;
        }

        void RefreshDetected(bool force)
        {
            var known = Core.I.S.Games.Select(g => g.Exe).ToList();
            var list = Core.I.DetectedGames.Where(x => !known.Contains(x, StringComparer.OrdinalIgnoreCase)).OrderBy(x => x).ToList();
            string key = string.Join("|", list);
            if (!force && key == detectedKey) return;
            detectedKey = key;
            Detected.Children.Clear();
            foreach (var exe in list)
            {
                var b = new Button { Content = "+ " + exe, Style = (Style)FindResource("Btn"), Margin = new Thickness(0, 0, 6, 6) };
                b.Click += (s, e) =>
                {
                    var p = Core.I.Processes.FirstOrDefault(x => string.Equals(x.Name, exe, StringComparison.OrdinalIgnoreCase));
                    Add(exe, p == null ? null : Native.ProcessPath(p.Pid));
                };
                Detected.Children.Add(b);
            }
            DetectedBox.Visibility = list.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        }

        public void Update(Snapshot s) => RefreshDetected(false);
    }
}
