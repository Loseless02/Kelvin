using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Threading;

namespace Kelvin.Ui
{
    /// <summary>
    /// Kelvin's mascot: a small pixel-art ice cube. Rest the mouse on a control for a moment and
    /// it pops up next to the pointer to say what the control does, before you click.
    /// Each control explains itself once per session; Settings can switch it all off.
    /// </summary>
    public static class Tips
    {
        // ---- what each control does (page class -> x:Name -> text) ----
        static readonly Dictionary<string, (string El, string Text)[]> Hover = new Dictionary<string, (string, string)[]>
        {
            ["OverviewPage"] = new[]
            {
                ("Modes", "Turbo fanları açar ve güç sınırını yükseltir. Film ya da ders için Sessiz yeter."),
                ("FpsSpark", "Oyun öndeyken son iki dakikanın FPS'i burada çizilir."),
            },
            ["PowerPage"] = new[]
            {
                ("SyncWin", "Açıkken Turbo seçince Windows da 'En iyi performans'a geçer, Sessiz'de verimliliğe."),
                ("LimitSeg", "Laptop hep prizdeyse %80 seç: pil yıllarca daha sağlıklı kalır."),
                ("AcSeg", "Şarjı takınca hangi moda geçsin? Kapalı: dokunma."),
                ("SvcStop", "Armoury Crate'in arka plan servislerini durdurur. 'Geri aç' her şeyi eski haline getirir."),
                ("KeepFn", "Açık kalsın: Fn+F5 ve parlaklık tuşları çalışmaya devam eder."),
            },
            ["TasksPage"] = new[]
            {
                ("Kill", "Seçili programı hemen kapatır. Kaydedilmemiş işler gider!"),
                ("Group", "Açıkken aynı programın parçaları tek satırda toplanır (Chrome gibi)."),
                ("Prio", "Yüksek öncelik oyuna işlemciyi önce verir. Sistem programlarına dokunma."),
            },
            ["GamesPage"] = new[]
            {
                ("ScanBtn", "Steam, Epic, GOG ve diğerlerindeki oyunları bulur. Yanlış bulduğunu × ile at."),
                ("CapSeg", "FPS'i ekranın Hz'ine sınırlamak ısıyı ve fan sesini ciddi düşürür."),
                ("LowLat", "Nişan daha çabuk tepki verir. Rekabetçi oyunlarda aç."),
                ("SaveBtn", "NVIDIA ayarlarını sürücüye yazar. Mod ve öncelik oyun açılınca devreye girer."),
            },
            ["OverlayPage"] = new[]
            {
                ("ScreenSeg", "'Oyunun ekranı': gösterge, oyun hangi monitördeyse orada çıkar."),
                ("Compact", "Tek satır: sadece FPS ve sıcaklıklar, ekranda daha az yer kaplar."),
            },
            ["ReplayPage"] = new[]
            {
                ("On", "Açıkken son dakikalar hep hafızada tutulur; kısayolla kaydedersin."),
                ("TestMic", "Konuş: çubuk oynuyorsa mikrofon kayda girer."),
                ("TestOut", "Bir şey çal: çubuk oynuyorsa oyun sesi kayda girer."),
                ("QualSeg", "Düşük çözünürlük daha küçük dosya demek. Kayıt GPU'da yapılır, FPS'e etkisi azdır."),
            },
            ["DriverPage"] = new[]
            {
                ("BothBtn", "İndirir, NVIDIA imzasını kontrol eder ve sessizce kurar. Ekran birkaç kez kararır."),
                ("DownloadBtn", "Sadece indirir. Bitince düğme 'Kur' olur; istediğin zaman kurarsın."),
                ("Clean", "Sorun yoksa kapalı bırak: tüm NVIDIA ayarlarını sıfırlar."),
            },
            ["SettingsPage"] = new[]
            {
                ("Autostart", "Windows açılınca Kelvin tepside sessizce başlar, pencere açılmaz."),
                ("Tray", "Kapatınca tepside kalır; oyun profilleri ve kısayollar çalışmaya devam eder."),
            },
        };

        // ---- shown once, the first time a page opens ----
        static readonly Dictionary<string, string> PageTips = new Dictionary<string, string>
        {
            ["OverviewPage"] = "Merhaba! Ben Kelvin. Fareyle bir şeyin üstünde biraz bekle, ne işe yaradığını söylerim.",
            ["PowerPage"] = "Fn tuşu yerine Ctrl+Shift+M ile modlar arasında geçebilirsin. Ayarlar › Kısayollar'dan değiştir.",
            ["TasksPage"] = "Bir satırı seçip Delete'e basmak da görevi kapatır.",
            ["GamesPage"] = "'Oyunları otomatik bul' ile başla; sonra oyuna tıklayıp FPS sınırını ayarla.",
            ["OverlayPage"] = "FPS sayısı için Kelvin'e bir kez yönetici izni vermen yeterli.",
            ["ReplayPage"] = "NVIDIA uygulamasında anlık tekrar açıksa Alt+F10'u o kapar; burada başka tuş seç.",
            ["DriverPage"] = "İndirme yarıda kalırsa dert etme, kaldığı yerden devam eder.",
            ["SettingsPage"] = "Simsiyah tema OLED ekranlarda pil de kazandırır.",
        };

        static readonly HashSet<FrameworkElement> explained = new HashSet<FrameworkElement>();
        static readonly DispatcherTimer wait = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(850) };
        static FrameworkElement pending;
        static string pendingText;

        /// <summary>The character's layer in the main window (set by the window).</summary>
        public static MascotLayer Layer;

        static bool Enabled => Core.I?.S.Tips ?? true;

        static Tips()
        {
            wait.Tick += (s, e) =>
            {
                wait.Stop();
                if (pending == null || !pending.IsMouseOver || !Enabled || Layer == null) return;
                explained.Add(pending);
                Layer.Say(pendingText, System.Windows.Input.Mouse.GetPosition(Layer), 5, pending);
            };
        }

        /// <summary>Hooks the hover tips of a freshly created page.</summary>
        public static void Attach(FrameworkElement page)
        {
            if (!Hover.TryGetValue(page.GetType().Name, out var list)) return;
            foreach (var (el, text) in list)
                if (page.FindName(el) is FrameworkElement f) Hook(f, text);
        }

        static void Hook(FrameworkElement f, string text)
        {
            f.MouseEnter += (s, e) =>
            {
                if (!Enabled || explained.Contains(f)) return;
                pending = f; pendingText = L.T(text);
                wait.Stop(); wait.Start();
            };
            f.MouseLeave += (s, e) =>
            {
                if (pending == f) { wait.Stop(); pending = null; }
                if (Layer?.Target == f) Layer.GoHome();   // pointer left: the explanation goes too
            };
            // a control that disappears under the pointer (button hidden after a click) never gets MouseLeave
            f.IsVisibleChanged += (s, e) => { if (!f.IsVisible && Layer?.Target == f) Layer.GoHome(); };
            f.PreviewMouseDown += (s, e) => { wait.Stop(); Layer?.GoHome(); };
        }

        /// <summary>First visit of a page: the character says hello from its corner.</summary>
        public static void PageTip(string pageType)
        {
            if (!Enabled || Layer == null || !PageTips.TryGetValue(pageType, out var t) || Core.I.S.TipsSeen.Contains(pageType)) return;
            Core.I.S.TipsSeen.Add(pageType);
            Core.I.S.Save();
            Layer.Say(L.T(t), null, 7);
        }

        // ---- the mascot, 12x12 pixels ----
        static readonly string[] Pixels =
        {
            "..oooooooo..",
            ".obbbbbbbbo.",
            "obllbbbbbbbo",
            "oblbbbbbbbbo",
            "obbbebbbebbo",
            "obbbebbbebbo",
            "obcbbbbbbcbo",
            "obbbbmmbbbbo",
            "obbbbbbbbbbo",
            "oobbbbbbbboo",
            ".oooooooooo.",
            "..s......s..",
        };

        static ImageSource mascot;
        public static ImageSource Mascot => mascot ?? (mascot = Draw());

        static ImageSource Draw()
        {
            var colors = new Dictionary<char, Color>
            {
                ['o'] = Color.FromRgb(0x1E, 0x4E, 0x6E), ['b'] = Color.FromRgb(0x9B, 0xE7, 0xFF), ['l'] = Colors.White,
                ['e'] = Color.FromRgb(0x0B, 0x1A, 0x26), ['m'] = Color.FromRgb(0x0B, 0x1A, 0x26), ['c'] = Color.FromRgb(0xFF, 0x9E, 0xB5),
                ['s'] = Color.FromArgb(0x80, 0x9B, 0xE7, 0xFF),
            };
            var g = new DrawingGroup();
            for (int y = 0; y < Pixels.Length; y++)
                for (int x = 0; x < Pixels[y].Length; x++)
                    if (colors.TryGetValue(Pixels[y][x], out var c))
                    {
                        var b = new SolidColorBrush(c); b.Freeze();
                        g.Children.Add(new GeometryDrawing(b, null, new RectangleGeometry(new Rect(x, y, 1, 1))));
                    }
            g.Freeze();
            var img = new DrawingImage(g);
            img.Freeze();
            return img;
        }
    }
}
