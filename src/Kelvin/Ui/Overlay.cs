using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Documents;
using System.Windows.Media;
using Kelvin.Hw;

namespace Kelvin.Ui
{
    [Flags]
    public enum OverlayItem
    {
        Fps = 1, Low = 2, FrameTime = 4, Cpu = 8, Gpu = 16, GpuPower = 32, Vram = 64, Ram = 128, Fans = 256,
    }

    /// <summary>The block of numbers drawn in games; also used as the live preview in settings.</summary>
    public sealed class OverlayView : Border
    {
        static readonly Brush LabelFps = Frozen(0xF8, 0x71, 0x71), LabelCpu = Frozen(0x38, 0xBD, 0xF8), LabelGpu = Frozen(0x34, 0xD3, 0x99),
            LabelMem = Frozen(0xC0, 0x84, 0xFC), LabelFan = Frozen(0xFB, 0xBF, 0x24), Value = Frozen(0xF3, 0xF5, 0xF9), Unit = Frozen(0xA3, 0xAE, 0xC2);

        static Brush Frozen(byte r, byte g, byte b) { var x = new SolidColorBrush(Color.FromRgb(r, g, b)); x.Freeze(); return x; }

        readonly Dictionary<string, TextBlock> cells = new Dictionary<string, TextBlock>();
        int builtItems = -1; bool builtCompact;

        public OverlayView()
        {
            Background = new SolidColorBrush(Color.FromArgb(0xC8, 0x0B, 0x0E, 0x14));
            CornerRadius = new CornerRadius(8);
            Padding = new Thickness(10, 7, 12, 7);
            TextOptions.SetTextFormattingMode(this, TextFormattingMode.Display);
            TextElement.SetFontFamily(this, new FontFamily("Segoe UI Variable Text, Segoe UI"));
        }

        void Build(int items, bool compact)
        {
            builtItems = items; builtCompact = compact;
            cells.Clear();
            var I = (OverlayItem)items;
            if (compact)
            {
                var line = new StackPanel { Orientation = Orientation.Horizontal };
                void Seg(string label, Brush c, params string[] keys)
                {
                    if (line.Children.Count > 0) line.Children.Add(Text("  ", Unit, 13));
                    line.Children.Add(Text(label + " ", c, 12, FontWeights.Bold));
                    foreach (var k in keys) line.Children.Add(cells[k] = Text("—", Value, 14, FontWeights.SemiBold));
                }
                if (I.HasFlag(OverlayItem.Fps)) Seg("FPS", LabelFps, "fps");
                if (I.HasFlag(OverlayItem.Cpu)) Seg("CPU", LabelCpu, "cpuT");
                if (I.HasFlag(OverlayItem.Gpu)) Seg("GPU", LabelGpu, "gpuT");
                if (I.HasFlag(OverlayItem.Ram)) Seg("RAM", LabelMem, "ram");
                Child = line;
                return;
            }

            var grid = new Grid();
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            for (int i = 0; i < 4; i++) grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            int row = 0;
            void Row(string label, Brush c, params (string key, double minWidth)[] vals)
            {
                grid.RowDefinitions.Add(new RowDefinition());
                var l = Text(label, c, 13, FontWeights.Bold);
                l.Margin = new Thickness(0, 1, 14, 1);
                Grid.SetRow(l, row); grid.Children.Add(l);
                for (int i = 0; i < vals.Length; i++)
                {
                    var t = Text("—", Value, 15, FontWeights.SemiBold);
                    t.MinWidth = vals[i].minWidth; t.TextAlignment = TextAlignment.Right; t.Margin = new Thickness(i == 0 ? 0 : 10, 0, 0, 0);
                    Grid.SetRow(t, row); Grid.SetColumn(t, i + 1); grid.Children.Add(t);
                    cells[vals[i].key] = t;
                }
                row++;
            }
            if (I.HasFlag(OverlayItem.Fps))
            {
                var v = new List<(string, double)> { ("fps", 36) };
                if (I.HasFlag(OverlayItem.Low)) v.Add(("low", 52));
                if (I.HasFlag(OverlayItem.FrameTime)) v.Add(("ms", 64));
                Row("FPS", LabelFps, v.ToArray());
            }
            if (I.HasFlag(OverlayItem.Cpu)) Row("CPU", LabelCpu, ("cpuT", 36), ("cpuL", 52), ("cpuM", 64));
            if (I.HasFlag(OverlayItem.Gpu))
            {
                var v = new List<(string, double)> { ("gpuT", 36), ("gpuL", 52) };
                if (I.HasFlag(OverlayItem.GpuPower)) { v.Add(("gpuM", 64)); v.Add(("gpuW", 50)); }
                Row("GPU", LabelGpu, v.ToArray());
            }
            if (I.HasFlag(OverlayItem.Vram)) Row("VRAM", LabelMem, ("vram", 42));
            if (I.HasFlag(OverlayItem.Ram)) Row("RAM", LabelMem, ("ram", 42));
            if (I.HasFlag(OverlayItem.Fans)) Row("FAN", LabelFan, ("fan", 42));
            Child = grid;
        }

        static TextBlock Text(string s, Brush b, double size, FontWeight? w = null)
        {
            var t = new TextBlock { Text = s, Foreground = b, FontSize = size, FontWeight = w ?? FontWeights.Normal, VerticalAlignment = VerticalAlignment.Center };
            Typography.SetNumeralAlignment(t, FontNumeralAlignment.Tabular);
            return t;
        }

        void Set(string key, string text) { if (cells.TryGetValue(key, out var t) && t.Text != text) t.Text = text; }

        public void Update(Snapshot s, int items, bool compact)
        {
            if (items != builtItems || compact != builtCompact) Build(items, compact);
            bool hasFps = !double.IsNaN(s.Fps);
            Set("fps", hasFps ? Fmt.N0(s.Fps) : "—");
            Set("low", hasFps ? "%1 " + Fmt.N0(s.FpsLow1) : "");
            Set("ms", hasFps ? Fmt.N1(s.FrameMs) + " ms" : "");
            Set("cpuT", Fmt.Deg(s.CpuTemp));
            Set("cpuL", Fmt.Pct(s.CpuLoad));
            Set("cpuM", Fmt.Mhz(s.CpuMhz));
            Set("gpuT", Fmt.Deg(s.GpuTemp));
            Set("gpuL", Fmt.Pct(s.GpuLoad));
            Set("gpuM", Fmt.Mhz(s.GpuCoreMhz));
            Set("gpuW", Fmt.W(s.GpuPowerW));
            Set("vram", Fmt.Gb(s.VramUsedMb));
            Set("ram", Fmt.Gb(s.RamUsedMb));
            Set("fan", Fmt.Rpm(s.CpuFanRpm));
            if (cells.TryGetValue("cpuT", out var ct)) ct.Foreground = TempColor(s.CpuTemp, 85, 95);
            if (cells.TryGetValue("gpuT", out var gt)) gt.Foreground = TempColor(s.GpuTemp, 80, 87);
        }

        static Brush TempColor(double c, double warn, double hot) =>
            double.IsNaN(c) || c < warn ? Value : c < hot ? Frozen(0xFB, 0xBF, 0x24) : Frozen(0xF8, 0x71, 0x71);
    }

    /// <summary>Click-through, never-focused, always-on-top window over the game.</summary>
    public sealed class OverlayWindow : Window
    {
        public readonly OverlayView View = new OverlayView();
        IntPtr hwnd;

        public OverlayWindow()
        {
            WindowStyle = WindowStyle.None;
            AllowsTransparency = true;
            Background = Brushes.Transparent;
            Topmost = true;
            ShowInTaskbar = false;
            ShowActivated = false;
            Focusable = false;
            ResizeMode = ResizeMode.NoResize;
            SizeToContent = SizeToContent.WidthAndHeight;
            Title = "Kelvin overlay";
            Content = new Viewbox { Child = View, Stretch = Stretch.None };
            SourceInitialized += (s, e) =>
            {
                hwnd = new WindowInteropHelper(this).Handle;
                int ex = Native.GetWindowLong(hwnd, Native.GWL_EXSTYLE);
                Native.SetWindowLong(hwnd, Native.GWL_EXSTYLE, ex | Native.WS_EX_TRANSPARENT | Native.WS_EX_LAYERED | Native.WS_EX_TOOLWINDOW | Native.WS_EX_NOACTIVATE | Native.WS_EX_TOPMOST);
            };
        }

        public void Apply(Snapshot s, Sys.Settings st)
        {
            View.LayoutTransform = new ScaleTransform(st.OverlayScale, st.OverlayScale);
            View.Update(s, st.OverlayItems, st.OverlayCompact);
            Place(st.OverlayCorner);
        }

        /// <summary>Corner of the monitor the game is on, in device pixels.</summary>
        void Place(int corner)
        {
            if (hwnd == IntPtr.Zero) return;
            IntPtr fg = Native.GetForegroundWindow();
            var mi = new Native.MONITORINFO { cbSize = System.Runtime.InteropServices.Marshal.SizeOf(typeof(Native.MONITORINFO)) };
            if (!Native.GetMonitorInfo(Native.MonitorFromWindow(fg != IntPtr.Zero ? fg : hwnd, 2), ref mi)) return;
            UpdateLayout();
            var src = PresentationSource.FromVisual(this);
            double sx = src?.CompositionTarget?.TransformToDevice.M11 ?? 1, sy = src?.CompositionTarget?.TransformToDevice.M22 ?? 1;
            int w = (int)Math.Ceiling(ActualWidth * sx), h = (int)Math.Ceiling(ActualHeight * sy);
            int m = (int)(14 * sx);
            var r = mi.rcMonitor;
            int x = corner == 1 || corner == 3 ? r.Right - w - m : r.Left + m;
            int y = corner >= 2 ? r.Bottom - h - m : r.Top + m;
            Native.SetWindowPos(hwnd, Native.HWND_TOPMOST, x, y, 0, 0, Native.SWP_NOSIZE | Native.SWP_NOACTIVATE | Native.SWP_SHOWWINDOW);
        }
    }
}
