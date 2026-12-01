using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;

namespace Kelvin.Ui
{
    /// <summary>Short click-through note in the bottom-right of the screen in front (works over games).</summary>
    public sealed class Toast : Window
    {
        static Toast current;
        readonly DispatcherTimer timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(3) };

        Toast(string title, string detail, Brush accent)
        {
            WindowStyle = WindowStyle.None; AllowsTransparency = true; Background = Brushes.Transparent;
            Topmost = true; ShowInTaskbar = false; ShowActivated = false; Focusable = false;
            SizeToContent = SizeToContent.WidthAndHeight; ResizeMode = ResizeMode.NoResize;
            var stack = new StackPanel();
            stack.Children.Add(new TextBlock { Text = title, Foreground = Brushes.White, FontSize = 15, FontWeight = FontWeights.SemiBold });
            if (!string.IsNullOrEmpty(detail))
                stack.Children.Add(new TextBlock { Text = detail, Foreground = new SolidColorBrush(Color.FromRgb(0xA3, 0xAE, 0xC2)), FontSize = 12, Margin = new Thickness(0, 2, 0, 0), MaxWidth = 360, TextTrimming = TextTrimming.CharacterEllipsis });
            Content = new Border
            {
                Background = new SolidColorBrush(Color.FromArgb(0xE8, 0x13, 0x18, 0x22)),
                BorderBrush = accent, BorderThickness = new Thickness(3, 0, 0, 0),
                CornerRadius = new CornerRadius(6), Padding = new Thickness(14, 10, 16, 10), Child = stack,
            };
            TextOptions.SetTextFormattingMode(this, TextFormattingMode.Display);
            FontFamily = new FontFamily("Segoe UI Variable Text, Segoe UI");
            SourceInitialized += (s, e) =>
            {
                var h = new WindowInteropHelper(this).Handle;
                Native.SetWindowLong(h, Native.GWL_EXSTYLE, Native.GetWindowLong(h, Native.GWL_EXSTYLE)
                    | Native.WS_EX_TRANSPARENT | Native.WS_EX_LAYERED | Native.WS_EX_TOOLWINDOW | Native.WS_EX_NOACTIVATE);
            };
            ContentRendered += (s, e) => Place();
            timer.Tick += (s, e) => { timer.Stop(); Close(); };
        }

        void Place()
        {
            var h = new WindowInteropHelper(this).Handle;
            IntPtr fg = Native.GetForegroundWindow();
            var mi = new Native.MONITORINFO { cbSize = System.Runtime.InteropServices.Marshal.SizeOf(typeof(Native.MONITORINFO)) };
            if (!Native.GetMonitorInfo(Native.MonitorFromWindow(fg != IntPtr.Zero ? fg : h, 2), ref mi)) return;
            var src = PresentationSource.FromVisual(this);
            double sx = src?.CompositionTarget?.TransformToDevice.M11 ?? 1, sy = src?.CompositionTarget?.TransformToDevice.M22 ?? 1;
            int w = (int)(ActualWidth * sx), hgt = (int)(ActualHeight * sy), m = (int)(24 * sx);
            Native.SetWindowPos(h, Native.HWND_TOPMOST, mi.rcMonitor.Right - w - m, mi.rcMonitor.Bottom - hgt - m - (int)(40 * sy), 0, 0, Native.SWP_NOSIZE | Native.SWP_NOACTIVATE | Native.SWP_SHOWWINDOW);
        }

        public static void Show(string title, string detail = null, bool error = false)
        {
            current?.Close();
            current = new Toast(L.T(title), L.T(detail), (Brush)Application.Current.Resources[error ? "Hot" : "Accent"]);
            current.Closed += (s, e) => { if (current == s) current = null; };
            current.Show();
            current.timer.Start();
        }
    }
}
