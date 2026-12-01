using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using Kelvin.Hw;
using Kelvin.Sys;

namespace Kelvin.Ui
{
    public sealed class ProcRow : INotifyPropertyChanged
    {
        public string Key { get; set; }
        public string Name { get; set; }
        public List<int> Pids { get; set; } = new List<int>();
        public double CpuV { get; private set; }
        public double MemV { get; private set; }
        public string Cpu { get; private set; }
        public string Mem { get; private set; }
        public string Info { get; private set; }
        public Brush CpuBrush { get; private set; }
        public ImageSource Icon { get; private set; }
        public void SetIcon(ImageSource img) { Icon = img; Raise(nameof(Icon)); }
        public event PropertyChangedEventHandler PropertyChanged;

        public void Set(double cpu, double mem, string info)
        {
            string c = cpu < 0.05 ? "0" : Fmt.Dec(cpu, cpu < 10 ? 1 : 0), m = Fmt.Int(mem) + " MB";
            if (Math.Abs(cpu - CpuV) > 0.01) { CpuV = cpu; Raise(nameof(CpuV)); }
            if (Math.Abs(mem - MemV) > 0.01) { MemV = mem; Raise(nameof(MemV)); }
            if (c != Cpu) { Cpu = c; Raise(nameof(Cpu)); var b = cpu >= 25 ? Fmt.Res("Warm") : Fmt.Res("Text"); if (b != CpuBrush) { CpuBrush = b; Raise(nameof(CpuBrush)); } }
            if (m != Mem) { Mem = m; Raise(nameof(Mem)); }
            if (info != Info) { Info = info; Raise(nameof(Info)); }
        }

        void Raise(string p) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(p));
    }

    public partial class TasksPage : UserControl, IPage
    {
        public string Title => "Görevler";
        public string Sub => "Neyin işlemciyi ve belleği yediğini gör, gerekeni kapat.";

        readonly ObservableCollection<ProcRow> rows = new ObservableCollection<ProcRow>();
        readonly Dictionary<string, ProcRow> byKey = new Dictionary<string, ProcRow>();
        readonly ListCollectionView view;
        string sortBy = nameof(ProcRow.CpuV);
        ListSortDirection sortDir = ListSortDirection.Descending;
        DateTime killArmed;
        readonly DispatcherTimer resultTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(5) };

        static readonly HashSet<string> Critical = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
            { "System", "Registry", "smss.exe", "csrss.exe", "wininit.exe", "winlogon.exe", "services.exe", "lsass.exe", "svchost.exe", "dwm.exe", "fontdrvhost.exe", "Memory Compression" };

        public TasksPage()
        {
            InitializeComponent();
            view = (ListCollectionView)CollectionViewSource.GetDefaultView(rows);
            view.IsLiveSorting = true;
            view.LiveSortingProperties.Add(nameof(ProcRow.CpuV));
            view.LiveSortingProperties.Add(nameof(ProcRow.MemV));
            view.Filter = o => Search.Text.Length == 0 || ((ProcRow)o).Name.IndexOf(Search.Text, StringComparison.OrdinalIgnoreCase) >= 0;
            ApplySort();
            List.ItemsSource = view;
            resultTimer.Tick += (s, e) => { Result.Text = ""; resultTimer.Stop(); };
            List.SizeChanged += (s, e) => ColName.Width = Math.Max(160, e.NewSize.Width - 90 - 110 - 90 - 28);
        }

        public void Update(Snapshot s)
        {
            var procs = Core.I.Processes;
            bool group = Group.IsChecked == true;
            var seen = new HashSet<string>();
            foreach (var g in group ? procs.GroupBy(p => p.Name) : procs.GroupBy(p => p.Name + "#" + p.Pid))
            {
                var first = g.First();
                string key = g.Key;
                seen.Add(key);
                if (!byKey.TryGetValue(key, out var row))
                {
                    row = new ProcRow { Key = key, Name = first.Name };
                    byKey[key] = row;
                    rows.Add(row);
                    LoadIcon(row, first.Pid);
                }
                row.Pids = g.Select(p => p.Pid).ToList();
                int n = row.Pids.Count;
                row.Set(g.Sum(p => p.Cpu), g.Sum(p => p.PrivateMb), group ? (n > 1 ? n.ToString() : "") : first.Pid.ToString());
            }
            foreach (var dead in byKey.Keys.Where(k => !seen.Contains(k)).ToList())
            {
                rows.Remove(byKey[dead]);
                byKey.Remove(dead);
            }
            Summary.Text = $"{procs.Count} süreç · CPU {Fmt.Pct(s.CpuLoad)} · Bellek {Fmt.Gb(s.RamUsedMb)} / {Fmt.Gb(s.RamTotalMb)}";
        }

        // Exe icons, looked up off the UI thread and cached per program name.
        static readonly Dictionary<string, ImageSource> iconByName = new Dictionary<string, ImageSource>(StringComparer.OrdinalIgnoreCase);

        void LoadIcon(ProcRow row, int pid)
        {
            lock (iconByName) if (iconByName.TryGetValue(row.Name, out var known)) { row.SetIcon(known); return; }
            System.Threading.ThreadPool.QueueUserWorkItem(_ =>
            {
                var img = Icons.Get(Native.ProcessPath(pid));
                lock (iconByName) iconByName[row.Name] = img;
                if (img != null) Dispatcher.BeginInvoke(new Action(() => row.SetIcon(img)));
            });
        }

        void TaskMgr_Click(object sender, RoutedEventArgs e) => Rec.Shell.Run("taskmgr.exe");

        void Group_Click(object sender, RoutedEventArgs e)
        {
            rows.Clear(); byKey.Clear();
            ColInfo.Content = Group.IsChecked == true ? "Adet" : "PID";
            Update(Core.I.Last);
        }

        void Search_TextChanged(object sender, TextChangedEventArgs e)
        {
            SearchHint.Visibility = Search.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
            view?.Refresh();
        }

        void Header_Click(object sender, RoutedEventArgs e)
        {
            if (!(e.OriginalSource is GridViewColumnHeader h) || h.Column == null) return;
            string prop = (h.Content as string) switch { "Ad" => nameof(ProcRow.Name), "Bellek" => nameof(ProcRow.MemV), "CPU" => nameof(ProcRow.CpuV), _ => null };
            if (prop == null) return;
            sortDir = prop == sortBy && sortDir == ListSortDirection.Descending ? ListSortDirection.Ascending
                : prop == nameof(ProcRow.Name) && prop != sortBy ? ListSortDirection.Ascending : ListSortDirection.Descending;
            sortBy = prop;
            ApplySort();
        }

        void ApplySort()
        {
            view.SortDescriptions.Clear();
            view.SortDescriptions.Add(new SortDescription(sortBy, sortDir));
            if (sortBy != nameof(ProcRow.Name)) view.SortDescriptions.Add(new SortDescription(nameof(ProcRow.Name), ListSortDirection.Ascending));
        }

        ProcRow Selected => List.SelectedItem as ProcRow;

        void List_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            bool any = Selected != null;
            Kill.IsEnabled = Prio.IsEnabled = Locate.IsEnabled = any;
            Kill.Content = "Görevi sonlandır";
            killArmed = DateTime.MinValue;
        }

        void List_KeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Delete && Selected != null) Kill_Click(sender, e);
        }

        void Say(string msg) { Result.Text = msg; resultTimer.Stop(); resultTimer.Start(); }

        void Kill_Click(object sender, RoutedEventArgs e)
        {
            var row = Selected;
            if (row == null) return;
            bool risky = Critical.Contains(row.Name) || row.Pids.Count > 1;
            if (risky && (DateTime.Now - killArmed).TotalSeconds > 4)
            {
                killArmed = DateTime.Now;
                Kill.Content = Critical.Contains(row.Name) ? "Sistem süreci! Yine de? Tekrar tıkla" : $"{row.Pids.Count} süreç kapanacak. Tekrar tıkla";
                return;
            }
            killArmed = DateTime.MinValue;
            Kill.Content = "Görevi sonlandır";
            int ok = 0; string err = null;
            foreach (int pid in row.Pids) { var r = ProcessList.Kill(pid); if (r == null) ok++; else err = r; }
            Say(ok == row.Pids.Count ? $"{row.Name} kapatıldı" : $"{ok}/{row.Pids.Count} kapatıldı. {err}");
        }

        void Prio_Click(object sender, RoutedEventArgs e)
        {
            var row = Selected;
            if (row == null) return;
            var menu = new ContextMenu { PlacementTarget = Prio, Placement = System.Windows.Controls.Primitives.PlacementMode.Top };
            foreach (var (label, cls) in ProcessList.Priorities)
            {
                var mi = new MenuItem { Header = L.T(label) };
                mi.Click += (s2, e2) =>
                {
                    string err = null;
                    foreach (int pid in row.Pids) err = ProcessList.SetPriority(pid, cls) ?? err;
                    Say(err == null ? $"{row.Name}: öncelik {label.ToLowerInvariant()}" : err);
                };
                menu.Items.Add(mi);
            }
            menu.IsOpen = true;
        }

        void Locate_Click(object sender, RoutedEventArgs e)
        {
            var row = Selected;
            string path = row == null ? null : Native.ProcessPath(row.Pids[0]);
            if (path == null) { Say("Konum okunamadı (korumalı süreç)"); return; }
            Process.Start("explorer.exe", "/select,\"" + path + "\"");
        }
    }
}
