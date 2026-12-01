using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;

namespace Kelvin.Ui
{
    /// <summary>
    /// Themes swap the colors of the app-wide brushes in place, so every StaticResource user
    /// updates live. Text colors belong to the theme and are never user-picked; the accent the
    /// user picks is nudged until text on it and next to it still reads at 4.5:1 or better.
    /// </summary>
    public static class Themes
    {
        public sealed class Palette
        {
            public string Id, Name;
            public string Bg, Rail, Surface, Surface2, Surface3, Line, Text, Text2, Text3;
        }

        public static readonly Palette[] All =
        {
            new Palette { Id = "night", Name = "Gece", Bg = "#0B0E14", Rail = "#0E121A", Surface = "#131822", Surface2 = "#1A2130", Surface3 = "#222B3D", Line = "#232B3A", Text = "#E7EBF3", Text2 = "#A3AEC2", Text3 = "#8792A6" },
            new Palette { Id = "black", Name = "Simsiyah", Bg = "#000000", Rail = "#000000", Surface = "#0A0A0B", Surface2 = "#141416", Surface3 = "#1D1D21", Line = "#1E1E22", Text = "#EDEDEF", Text2 = "#ABABB2", Text3 = "#8E8E97" },
            new Palette { Id = "graphite", Name = "Grafit", Bg = "#16171A", Rail = "#1A1B1F", Surface = "#202226", Surface2 = "#282B30", Surface3 = "#31343A", Line = "#34373D", Text = "#EEEFF1", Text2 = "#B3B7BE", Text3 = "#989EA7" },
            new Palette { Id = "ocean", Name = "Okyanus", Bg = "#06111B", Rail = "#091520", Surface = "#0D1C2A", Surface2 = "#132637", Surface3 = "#1A3045", Line = "#1D3449", Text = "#E6EEF5", Text2 = "#A8BACB", Text3 = "#8AA2B7" },
        };

        public static readonly string[] Swatches =
        {
            "#34D399", "#22D3EE", "#60A5FA", "#818CF8", "#A78BFA", "#F472B6", "#FB7185", "#FB923C", "#FBBF24", "#A3E635", "#E7EBF3",
        };

        public static void Apply(Sys.Settings s)
        {
            var p = Array.Find(All, x => x.Id == s.Theme) ?? All[0];
            var res = Application.Current.Resources;
            Set(res, "Bg", p.Bg); Set(res, "Rail", p.Rail); Set(res, "Surface", p.Surface); Set(res, "Surface2", p.Surface2);
            Set(res, "Surface3", p.Surface3); Set(res, "Line", p.Line); Set(res, "Text", p.Text); Set(res, "Text2", p.Text2); Set(res, "Text3", p.Text3);
            Set(res, "Focus", p.Text);

            Color surface = Parse(p.Surface), surface2 = Parse(p.Surface2);
            Color a1 = Readable(Parse(s.Accent1, "#34D399"), surface2);
            Color a2 = string.IsNullOrEmpty(s.Accent2) ? a1 : Readable(Parse(s.Accent2, s.Accent1), surface2);

            // Text on the accent fill: whichever of near-black / near-white reads better on both ends.
            Color dark = Color.FromRgb(0x06, 0x12, 0x10), light = Colors.White;
            Color on = Math.Min(Contrast(dark, a1), Contrast(dark, a2)) >= Math.Min(Contrast(light, a1), Contrast(light, a2)) ? dark : light;

            SetColor(res, "Accent", a1);
            SetColor(res, "OnAccent", on);
            SetColor(res, "AccentDim", Color.FromArgb(0x22, a1.R, a1.G, a1.B));
            var fill = new LinearGradientBrush(a1, a2, new Point(0, 0), new Point(1, 1));
            fill.Freeze();
            res["AccentFill"] = fill;
            SetColor(res, "Balanced", a1 == Parse("#34D399") ? a1 : Parse("#34D399"));

            foreach (Window w in Application.Current.Windows) TitleBar(w);
        }

        /// <summary>Caption bar in the theme's background (Windows 11).</summary>
        public static void TitleBar(Window w)
        {
            var h = new WindowInteropHelper(w).Handle;
            if (h == IntPtr.Zero || !(Application.Current.Resources["Bg"] is SolidColorBrush b)) return;
            int on = 1, color = b.Color.R | (b.Color.G << 8) | (b.Color.B << 16);
            DwmSetWindowAttribute(h, 20, ref on, 4);
            DwmSetWindowAttribute(h, 35, ref color, 4);
        }

        [System.Runtime.InteropServices.DllImport("dwmapi.dll")] static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int value, int size);

        static void Set(ResourceDictionary res, string key, string hex) => SetColor(res, key, Parse(hex));

        /// <summary>A new brush per change: every UI reference is a DynamicResource and follows it.</summary>
        static void SetColor(ResourceDictionary res, string key, Color c)
        {
            var b = new SolidColorBrush(c);
            b.Freeze();
            res[key] = b;
        }

        public static Color Parse(string hex, string fallback = "#34D399")
        {
            try { return (Color)ColorConverter.ConvertFromString(string.IsNullOrEmpty(hex) ? fallback : hex); }
            catch { return (Color)ColorConverter.ConvertFromString(fallback); }
        }

        /// <summary>Lightens a too-dark accent until it reads at 4.5:1 on the darkest surface it sits on.</summary>
        static Color Readable(Color c, Color bg)
        {
            for (int i = 0; i < 20 && Contrast(c, bg) < 4.5; i++)
                c = Color.FromRgb((byte)(c.R + (255 - c.R) * 0.12), (byte)(c.G + (255 - c.G) * 0.12), (byte)(c.B + (255 - c.B) * 0.12));
            return c;
        }

        static double Lum(Color c)
        {
            double L(byte v) { double x = v / 255.0; return x <= 0.03928 ? x / 12.92 : Math.Pow((x + 0.055) / 1.055, 2.4); }
            return 0.2126 * L(c.R) + 0.7152 * L(c.G) + 0.0722 * L(c.B);
        }

        public static double Contrast(Color a, Color b)
        {
            double la = Lum(a), lb = Lum(b);
            return (Math.Max(la, lb) + 0.05) / (Math.Min(la, lb) + 0.05);
        }
    }
}
