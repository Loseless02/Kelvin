using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Kelvin.Hw;

namespace Kelvin.Ui
{
    public partial class OverlayPage : UserControl, IPage
    {
        public string Title => "Oyun içi gösterge";
        public string Sub => "Oyunun köşesinde FPS, sıcaklık ve yük. Tıklamayı geçirir, odağı çalmaz.";

        readonly OverlayView preview = new OverlayView();
        bool loading = true;

        public OverlayPage()
        {
            InitializeComponent();
            var s = Core.I.S;
            Segments.Build(ModeSeg, new[] { ("Kapalı", 0), ("Sadece oyunda", 1), ("Her zaman", 2) }, s.OverlayMode, v => { s.OverlayMode = v; Changed(); }, "Gösterge");
            Segments.Build(CornerSeg, new[] { ("Sol üst", 0), ("Sağ üst", 1), ("Sol alt", 2), ("Sağ alt", 3) }, s.OverlayCorner, v => { s.OverlayCorner = v; Changed(); }, "Köşe");
            Scale.Value = s.OverlayScale;
            Compact.IsChecked = s.OverlayCompact;
            foreach (var cb in LogicalChecks(this)) cb.IsChecked = (s.OverlayItems & int.Parse((string)cb.Tag)) != 0;
            PreviewHost.Content = preview;
            preview.HorizontalAlignment = HorizontalAlignment.Left;
            preview.VerticalAlignment = VerticalAlignment.Top;
            AdminNote.Visibility = Core.I.Elevated ? Visibility.Collapsed : Visibility.Visible;
            ScaleText.Text = $"%{s.OverlayScale * 100:0}";
            loading = false;
        }

        static System.Collections.Generic.IEnumerable<CheckBox> LogicalChecks(DependencyObject root)
        {
            foreach (var c in LogicalTreeHelper.GetChildren(root).OfType<DependencyObject>())
            {
                if (c is CheckBox cb && cb.Tag is string) yield return cb;
                foreach (var x in LogicalChecks(c)) yield return x;
            }
        }

        void Changed()
        {
            if (loading) return;
            Core.I.S.Save();
            App.Current.RefreshOverlay();
            Update(Core.I.Last);
        }

        void Items_Click(object sender, RoutedEventArgs e)
        {
            int items = 0;
            foreach (var cb in LogicalChecks(this)) if (cb.IsChecked == true) items |= int.Parse((string)cb.Tag);
            Core.I.S.OverlayItems = items;
            Core.I.S.OverlayCompact = Compact.IsChecked == true;
            Changed();
        }

        void Scale_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
        {
            if (ScaleText == null) return;
            double v = System.Math.Round(e.NewValue / 0.05) * 0.05;
            ScaleText.Text = $"%{v * 100:0}";
            if (loading) return;
            Core.I.S.OverlayScale = v;
            Changed();
        }

        public void Update(Snapshot s)
        {
            var st = Core.I.S;
            preview.LayoutTransform = new ScaleTransform(st.OverlayScale, st.OverlayScale);
            preview.Update(s, st.OverlayItems, st.OverlayCompact);
        }
    }
}
