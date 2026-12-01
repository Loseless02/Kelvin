using System;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace Kelvin.Ui
{
    /// <summary>
    /// The few animations Kelvin has: short, ease-out, opacity/translate only (no layout work),
    /// and none at all when Windows' "animation effects" or Kelvin's own switch is off.
    /// </summary>
    public static class Motion
    {
        public static bool On => SystemParameters.ClientAreaAnimation && (Core.I?.S.Animations ?? true);

        static readonly IEasingFunction Out = new CubicEase { EasingMode = EasingMode.EaseOut };

        public static void Fade(UIElement e, double to, int ms)
        {
            if (!On) { e.BeginAnimation(UIElement.OpacityProperty, null); e.Opacity = to; return; }
            e.BeginAnimation(UIElement.OpacityProperty, new DoubleAnimation(to, TimeSpan.FromMilliseconds(ms)) { EasingFunction = Out });
        }

        /// <summary>New page: fades in while sliding up 8 px.</summary>
        public static void Enter(FrameworkElement e)
        {
            if (!On) return;
            var t = new TranslateTransform(0, 8);
            e.RenderTransform = t;
            e.Opacity = 0;
            e.BeginAnimation(UIElement.OpacityProperty, new DoubleAnimation(1, TimeSpan.FromMilliseconds(180)) { EasingFunction = Out });
            t.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(0, TimeSpan.FromMilliseconds(220)) { EasingFunction = Out });
        }

        /// <summary>Little pop for the mascot and tips.</summary>
        public static void Pop(FrameworkElement e)
        {
            if (!On) { e.Opacity = 1; return; }
            var s = new ScaleTransform(0.85, 0.85);
            e.RenderTransformOrigin = new Point(0.5, 1);
            e.RenderTransform = s;
            e.Opacity = 0;
            e.BeginAnimation(UIElement.OpacityProperty, new DoubleAnimation(1, TimeSpan.FromMilliseconds(160)));
            var spring = new BackEase { EasingMode = EasingMode.EaseOut, Amplitude = 0.4 };
            s.BeginAnimation(ScaleTransform.ScaleXProperty, new DoubleAnimation(1, TimeSpan.FromMilliseconds(260)) { EasingFunction = spring });
            s.BeginAnimation(ScaleTransform.ScaleYProperty, new DoubleAnimation(1, TimeSpan.FromMilliseconds(260)) { EasingFunction = spring });
        }
    }
}
