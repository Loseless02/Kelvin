using System;
using System.Globalization;
using System.Windows;
using System.Windows.Media;

namespace Kelvin.Ui
{
    /// <summary>Tiny line chart drawn straight to the visual layer; redraws only when fed.</summary>
    public sealed class Spark : FrameworkElement
    {
        double[] data = new double[0];
        public Brush Stroke { get; set; } = Brushes.White;
        public double Floor { get; set; } = double.NaN;   // fixed min, NaN = auto
        public double Ceil { get; set; } = double.NaN;    // fixed max, NaN = auto

        public void Set(double[] values, Brush stroke = null)
        {
            data = values ?? new double[0];
            if (stroke != null) Stroke = stroke;
            InvalidateVisual();
        }

        protected override void OnRender(DrawingContext dc)
        {
            double w = ActualWidth, h = ActualHeight;
            dc.DrawRectangle(Brushes.Transparent, null, new Rect(0, 0, w, h));
            if (data.Length < 2 || w < 4 || h < 4) return;

            double min = Floor, max = Ceil;
            if (double.IsNaN(min) || double.IsNaN(max))
            {
                double lo = double.MaxValue, hi = double.MinValue;
                foreach (var v in data) { if (v < lo) lo = v; if (v > hi) hi = v; }
                double pad = Math.Max(1, (hi - lo) * 0.15);
                if (double.IsNaN(min)) min = lo - pad;
                if (double.IsNaN(max)) max = hi + pad;
            }
            if (max - min < 1e-6) max = min + 1;

            int n = data.Length;
            double step = w / (Math.Max(n, 60) - 1);
            double x0 = w - (n - 1) * step;
            var line = new StreamGeometry();
            var fill = new StreamGeometry();
            using (var g = line.Open())
            using (var f = fill.Open())
            {
                for (int i = 0; i < n; i++)
                {
                    var p = new Point(x0 + i * step, h - 1 - (Math.Max(min, Math.Min(max, data[i])) - min) / (max - min) * (h - 2));
                    if (i == 0) { g.BeginFigure(p, false, false); f.BeginFigure(new Point(p.X, h), true, true); f.LineTo(p, false, false); }
                    else { g.LineTo(p, true, true); f.LineTo(p, false, false); }
                }
                f.LineTo(new Point(x0 + (n - 1) * step, h), false, false);
            }
            line.Freeze(); fill.Freeze();
            var c = (Stroke as SolidColorBrush)?.Color ?? Colors.White;
            var grad = new LinearGradientBrush(Color.FromArgb(56, c.R, c.G, c.B), Color.FromArgb(0, c.R, c.G, c.B), 90);
            grad.Freeze();
            dc.DrawGeometry(grad, null, fill);
            var pen = new Pen(Stroke, 1.6) { LineJoin = PenLineJoin.Round };
            pen.Freeze();
            dc.DrawGeometry(null, pen, line);
        }
    }


    /// <summary>Fills a WrapPanel with segmented radio buttons.</summary>
    public static class Segments
    {
        static int groups;
        static bool selecting;

        /// <param name="confirm">Show "✓ name: label" when picked (off where a separate Save button applies it).</param>
        public static void Build(System.Windows.Controls.Panel host, (string Label, int Value)[] items, int current, Action<int> pick, string name = null, bool confirm = true)
        {
            host.Children.Clear();
            string group = "seg" + (++groups);
            foreach (var (label, value) in items)
            {
                var rb = new System.Windows.Controls.RadioButton
                {
                    Content = label, GroupName = group, IsChecked = value == current,
                    Style = (Style)Application.Current.Resources["Seg"], Tag = value,
                };
                if (name != null) System.Windows.Automation.AutomationProperties.SetName(rb, name + ": " + label);
                host.Children.Add(rb);
                string text = label;
                rb.Checked += (s, e) =>
                {
                    if (selecting) return;   // handler is attached after IsChecked init: no echo
                    pick(value);
                    if (confirm && name != null) Applied.Show(name + ": " + text);
                };
            }
        }

        public static void Select(System.Windows.Controls.Panel host, int value)
        {
            selecting = true;
            foreach (var c in host.Children)
                if (c is System.Windows.Controls.RadioButton rb) rb.IsChecked = (int)rb.Tag == value;
            selecting = false;
        }
    }

    /// <summary>Visible proof that a setting took effect (settings apply instantly, no Save needed).</summary>
    public static class Applied
    {
        public static void Show(string what)
        {
            foreach (Window w in Application.Current.Windows)
                if (w is MainWindow m && m.IsVisible) { m.ShowApplied(what); return; }
        }
    }

    /// <summary>Formatting and color rules shared by the window and the overlay.</summary>
    public static class Fmt
    {
        static CultureInfo Tr => L.Culture;

        public static Brush Res(string key) => (Brush)Application.Current.Resources[key];

        public static Brush TempBrush(double c, double warn = 75, double hot = 88) =>
            double.IsNaN(c) ? Res("Text3") : c >= hot ? Res("Hot") : c >= warn ? Res("Warm") : Res("Cool");

        public static Brush LoadBrush(double pct) =>
            double.IsNaN(pct) ? Res("Text3") : pct >= 90 ? Res("Hot") : pct >= 70 ? Res("Warm") : Res("Accent");

        public static string Deg(double c) => double.IsNaN(c) ? "—" : Math.Round(c).ToString("0", Tr) + "°";
        public static string Pct(double p) => double.IsNaN(p) ? "—" : Math.Round(p).ToString("0", Tr) + "%";
        public static string Mhz(double m) => double.IsNaN(m) ? "—" : m >= 1000 ? (m / 1000).ToString("0.00", Tr) + " GHz" : m.ToString("0", Tr) + " MHz";
        public static string Gb(double mb) => double.IsNaN(mb) ? "—" : (mb / 1024).ToString("0.0", Tr) + " GB";
        public static string W(double w) => double.IsNaN(w) ? "—" : w.ToString("0.0", Tr) + " W";
        public static string Rpm(int r) => r < 0 ? "—" : r.ToString("N0", Tr) + " rpm";
        public static string N0(double v) => double.IsNaN(v) ? "—" : Math.Round(v).ToString("0", Tr);
        public static string Int(double v) => double.IsNaN(v) ? "—" : v.ToString("N0", Tr);
        public static string Dec(double v, int digits) => double.IsNaN(v) ? "—" : v.ToString("N" + digits, Tr);
        public static string CpuShort(string name) => System.Text.RegularExpressions.Regex.Replace(name ?? "", @"\s*@.*$", "");
        public static string N1(double v) => double.IsNaN(v) ? "—" : v.ToString("0.0", Tr);
        public static string Range(Hw.Stat s, Func<double, string> f) =>
            double.IsNaN(s.Min) ? "—" : f(s.Min) + " – " + f(s.Max);

        public static string ModeName(int m) => L.T(m == Hw.AsusAcpi.Silent ? "Sessiz" : m == Hw.AsusAcpi.Turbo ? "Turbo" : m == Hw.AsusAcpi.Balanced ? "Dengeli" : "—");
        public static Brush ModeBrush(int m) => m == Hw.AsusAcpi.Silent ? Res("Silent") : m == Hw.AsusAcpi.Turbo ? Res("Turbo") : m == Hw.AsusAcpi.Balanced ? Res("Balanced") : Res("Text3");
    }
}
