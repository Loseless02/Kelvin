using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Shapes;
using System.Windows.Threading;

namespace Kelvin.Ui
{
    public enum ToastKind { Ok, Rec, Stop, Error }

    /// <summary>
    /// Small note in the top-right corner of the main screen, over everything (games too):
    /// "Kayıt başladı", "Son 30 sn kaydedildi". Click-through, never takes focus, gone in ~2 s.
    /// </summary>
    public sealed class Toast : Window
    {
        static Toast current;
        readonly DispatcherTimer timer = new DispatcherTimer();

        Toast(string title, string detail, ToastKind kind)
        {
            WindowStyle = WindowStyle.None; AllowsTransparency = true; Background = Brushes.Transparent;
            Topmost = true; ShowInTaskbar = false; ShowActivated = false; Focusable = false;
            SizeToContent = SizeToContent.WidthAndHeight; ResizeMode = ResizeMode.NoResize;
            timer.Interval = TimeSpan.FromMilliseconds(kind == ToastKind.Error ? 3500 : 2200);

            Color mark = kind == ToastKind.Rec || kind == ToastKind.Error ? Color.FromRgb(0xF8, 0x71, 0x71)
                : kind == ToastKind.Stop ? Color.FromRgb(0xA3, 0xAE, 0xC2)
                : ((SolidColorBrush)Application.Current.Resources["Accent"]).Color;
            FrameworkElement icon = kind == ToastKind.Rec ? new Ellipse { Width = 10, Height = 10, Fill = new SolidColorBrush(mark) }
                : kind == ToastKind.Stop ? (FrameworkElement)new Rectangle { Width = 9, Height = 9, Fill = new SolidColorBrush(mark), RadiusX = 1.5, RadiusY = 1.5 }
                : new TextBlock { Text = kind == ToastKind.Error ? "!" : "✓", Foreground = new SolidColorBrush(mark), FontWeight = FontWeights.Bold, FontSize = 13 };
            icon.VerticalAlignment = VerticalAlignment.Center;
            icon.Margin = new Thickness(0, 0, 10, 0);

            var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            text.Children.Add(new TextBlock { Text = title, Foreground = Brushes.White, FontSize = 13, FontWeight = FontWeights.SemiBold });
            if (!string.IsNullOrEmpty(detail))
                text.Children.Add(new TextBlock { Text = detail, Foreground = new SolidColorBrush(Color.FromRgb(0xB8, 0xC0, 0xCF)), FontSize = 11.5, MaxWidth = 320, TextTrimming = TextTrimming.CharacterEllipsis });

            var row = new StackPanel { Orientation = Orientation.Horizontal };
            row.Children.Add(icon);
            row.Children.Add(text);
            Content = new Border
            {
                Background = new SolidColorBrush(Color.FromArgb(0xEE, 0x10, 0x14, 0x1C)),
                BorderBrush = new SolidColorBrush(Color.FromArgb(0x40, 0xFF, 0xFF, 0xFF)), BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(8), Padding = new Thickness(12, 8, 14, 8), Child = row,
            };
            TextOptions.SetTextFormattingMode(this, TextFormattingMode.Display);
            FontFamily = new FontFamily("Segoe UI Variable Text, Segoe UI");
            SourceInitialized += (s, e) =>
            {
                var h = new WindowInteropHelper(this).Handle;
                Native.SetWindowLong(h, Native.GWL_EXSTYLE, Native.GetWindowLong(h, Native.GWL_EXSTYLE)
                    | Native.WS_EX_TRANSPARENT | Native.WS_EX_LAYERED | Native.WS_EX_TOOLWINDOW | Native.WS_EX_NOACTIVATE);
            };
            ContentRendered += (s, e) => { Place(); Motion.Fade(this, 1, 140); };
            Opacity = 0;
            timer.Tick += (s, e) =>
            {
                timer.Stop();
                Motion.Fade(this, 0, 200);
                var t = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(220) };
                t.Tick += (o, a) => { t.Stop(); Close(); };
                t.Start();
            };
        }

        /// <summary>Top-right of the main (primary) screen, always the same place.</summary>
        void Place()
        {
            var h = new WindowInteropHelper(this).Handle;
            var r = System.Windows.Forms.Screen.PrimaryScreen.Bounds;
            var src = PresentationSource.FromVisual(this);
            double sx = src?.CompositionTarget?.TransformToDevice.M11 ?? 1;
            int w = (int)(ActualWidth * sx), m = (int)(16 * sx);
            Native.SetWindowPos(h, Native.HWND_TOPMOST, r.Right - w - m, r.Top + m, 0, 0, Native.SWP_NOSIZE | Native.SWP_NOACTIVATE | Native.SWP_SHOWWINDOW);
        }

        public static void Show(string title, string detail = null, bool error = false, ToastKind kind = ToastKind.Ok)
        {
            current?.Close();
            current = new Toast(L.T(title), L.T(detail), error ? ToastKind.Error : kind);
            current.Closed += (s, e) => { if (current == s) current = null; };
            current.Show();
            current.timer.Start();
        }
    }
}
