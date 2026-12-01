using System;
using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace Kelvin.Ui
{
    /// <summary>
    /// `Kelvin.exe --shots <dir> [WxH]`: renders every page off-screen with live data to PNGs.
    /// Never takes focus, so it can run while a game is in front.
    /// </summary>
    static class Screenshots
    {
        static readonly string[] Pages = { "overview", "power", "tasks", "games", "overlay", "replay", "driver", "settings" };

        public static void Run(string dir, Dispatcher d, Action done)
        {
            Directory.CreateDirectory(dir);
            var args = Environment.GetCommandLineArgs();
            double w = 1100, h = 720;
            if (args.Length > 3 && args[3].Contains("x"))
            {
                var p = args[3].Split('x');
                w = double.Parse(p[0]); h = double.Parse(p[1]);
            }
            Core.I.UiVisible = true;
            var win = new MainWindow
            {
                ShowInTaskbar = false, ShowActivated = false, WindowStartupLocation = WindowStartupLocation.Manual,
                Left = -30000, Top = -30000, Width = w, Height = h,
            };
            win.Show();

            int i = -1;
            var t = new DispatcherTimer { Interval = TimeSpan.FromSeconds(4) };
            t.Tick += (s, e) =>
            {
                if (i >= 0) Save(win, Path.Combine(dir, $"{i + 1}-{Pages[i]}.png"));
                i++;
                if (i >= Pages.Length)
                {
                    t.Stop();
                    // the "working" bar used while a driver installs, frozen mid-sweep
                    var host = new System.Windows.Controls.Border { Width = 600, Height = 40, HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top, Padding = new Thickness(16), Background = (Brush)Application.Current.Resources["Surface"] };
                    var bar = new System.Windows.Controls.ProgressBar { Style = (Style)Application.Current.Resources["Bar"], IsIndeterminate = true };
                    host.Child = bar;
                    win.Content = host;
                    var t2 = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(700) };
                    t2.Tick += (o2, e2) => { t2.Stop(); Save(win, Path.Combine(dir, "9-working-bar.png")); win.Close(); done(); };
                    t2.Start();
                    return;
                }
                win.Navigate(Pages[i]);
                t.Interval = TimeSpan.FromSeconds(Pages[i] == "driver" ? 5 : 1.5);
            };
            t.Start();
        }

        static void Save(Window win, string file)
        {
            var root = (FrameworkElement)win.Content;
            var rtb = new RenderTargetBitmap((int)root.ActualWidth, (int)root.ActualHeight, 96, 96, PixelFormats.Pbgra32);
            var bg = new DrawingVisual();
            using (var dc = bg.RenderOpen()) dc.DrawRectangle((Brush)Application.Current.Resources["Bg"], null, new Rect(0, 0, root.ActualWidth, root.ActualHeight));
            rtb.Render(bg);
            rtb.Render(root);
            var enc = new PngBitmapEncoder();
            enc.Frames.Add(BitmapFrame.Create(rtb));
            using (var f = File.Create(file)) enc.Save(f);
        }
    }
}

