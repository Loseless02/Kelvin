using System;
using System.Collections.Generic;
using System.IO;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Kelvin.Ui
{
    /// <summary>Program icons from their exe, cached by path (frozen, so any thread may use them).</summary>
    public static class Icons
    {
        static readonly Dictionary<string, ImageSource> cache = new Dictionary<string, ImageSource>(StringComparer.OrdinalIgnoreCase);
        static readonly object gate = new object();

        [System.Runtime.InteropServices.DllImport("user32.dll")] static extern bool DestroyIcon(IntPtr h);

        public static ImageSource Get(string exePath)
        {
            if (string.IsNullOrEmpty(exePath)) return null;
            lock (gate) if (cache.TryGetValue(exePath, out var hit)) return hit;
            ImageSource img = null;
            try
            {
                if (File.Exists(exePath))
                    using (var ico = System.Drawing.Icon.ExtractAssociatedIcon(exePath))
                    {
                        var src = Imaging.CreateBitmapSourceFromHIcon(ico.Handle, Int32Rect.Empty, BitmapSizeOptions.FromWidthAndHeight(32, 32));
                        src.Freeze();
                        img = src;
                    }
            }
            catch { }
            lock (gate) cache[exePath] = img;
            return img;
        }
    }
}
