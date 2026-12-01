using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;

namespace Kelvin.Ui
{
    /// <summary>
    /// Kelvin the character, living on a transparent layer over the window. It rests in the
    /// bottom-right corner, glides to whatever the mouse is resting on, says its line next to it,
    /// then glides home and fades. Never takes clicks.
    /// </summary>
    public sealed class MascotLayer : Canvas
    {
        readonly Image face = new Image { Width = 36, Height = 36 };
        readonly Border bubble;
        readonly TextBlock text = new TextBlock { TextWrapping = TextWrapping.Wrap, MaxWidth = 260, FontSize = 12.5 };
        readonly DispatcherTimer hideTimer = new DispatcherTimer();
        readonly TranslateTransform hop = new TranslateTransform();
        bool visible;
        /// <summary>Bumped by every Say/GoHome: callbacks of an older move are ignored (fixes stuck bubbles).</summary>
        int gen;
        /// <summary>The control being explained; null for page tips.</summary>
        public FrameworkElement Target { get; private set; }

        public MascotLayer()
        {
            IsHitTestVisible = false;
            ClipToBounds = true;
            face.Source = Tips.Mascot;
            face.RenderTransform = hop;
            RenderOptions.SetEdgeMode(face, EdgeMode.Aliased);
            text.SetResourceReference(TextBlock.ForegroundProperty, "Text");
            bubble = new Border
            {
                Child = text, Padding = new Thickness(11, 8, 11, 8), CornerRadius = new CornerRadius(10), BorderThickness = new Thickness(1),
                Effect = new System.Windows.Media.Effects.DropShadowEffect { BlurRadius = 16, ShadowDepth = 3, Opacity = 0.4, Color = Colors.Black },
                Opacity = 0,
            };
            bubble.SetResourceReference(Border.BackgroundProperty, "Surface3");
            bubble.SetResourceReference(Border.BorderBrushProperty, "Line");
            face.Opacity = 0;
            Children.Add(bubble);
            Children.Add(face);
            hideTimer.Tick += (s, e) => { hideTimer.Stop(); GoHome(); };
            SizeChanged += (s, e) => { if (!visible) PlaceAt(Home); };
        }

        Point Home => new Point(Math.Max(0, ActualWidth - 64), Math.Max(0, ActualHeight - 64));

        void PlaceAt(Point p) { StopMove(); SetLeft(face, p.X); SetTop(face, p.Y); }

        void StopMove()
        {
            face.BeginAnimation(LeftProperty, null);
            face.BeginAnimation(TopProperty, null);
        }

        /// <summary>Glide to target (null = stay in the corner) and say text there.</summary>
        public void Say(string line, Point? target, double seconds, FrameworkElement about = null)
        {
            hideTimer.Stop();
            int my = ++gen;
            Target = about;
            text.Text = line;
            var from = new Point(GetLeft(face) is double l && !double.IsNaN(l) ? l : Home.X, GetTop(face) is double t && !double.IsNaN(t) ? t : Home.Y);
            if (!visible) { from = Home; PlaceAt(from); Motion.Fade(face, 1, 160); visible = true; }

            // land just below-right of the pointer, kept inside the window
            var to = target.HasValue
                ? new Point(Clamp(target.Value.X + 18, 0, ActualWidth - 40), Clamp(target.Value.Y + 18, 0, ActualHeight - 40))
                : Home;
            bubble.BeginAnimation(OpacityProperty, null);
            bubble.Opacity = 0;

            double dist = Math.Sqrt((to.X - from.X) * (to.X - from.X) + (to.Y - from.Y) * (to.Y - from.Y));
            if (!Motion.On || dist < 4) { PlaceAt(to); Arrived(to, seconds, my); return; }

            var dur = TimeSpan.FromMilliseconds(Math.Min(700, 260 + dist * 0.6));
            var ease = new CubicEase { EasingMode = EasingMode.EaseInOut };
            var ax = new DoubleAnimation(from.X, to.X, dur) { EasingFunction = ease };
            var ay = new DoubleAnimation(from.Y, to.Y, dur) { EasingFunction = ease };
            ay.Completed += (s, e) => Arrived(to, seconds, my);
            face.BeginAnimation(LeftProperty, ax);
            face.BeginAnimation(TopProperty, ay);
            // little hops on the way, like it's walking
            int hops = Math.Max(1, (int)(dur.TotalMilliseconds / 170));
            hop.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(0, -5, TimeSpan.FromMilliseconds(dur.TotalMilliseconds / hops / 2))
            { AutoReverse = true, RepeatBehavior = new RepeatBehavior(hops), EasingFunction = new QuadraticEase { EasingMode = EasingMode.EaseOut } });
        }

        void Arrived(Point at, double seconds, int my)
        {
            if (my != gen) return;   // a newer Say/GoHome took over meanwhile
            bubble.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            var size = bubble.DesiredSize;
            // bubble on the side with room, vertically centred on the face
            double x = at.X + 44 + size.Width < ActualWidth ? at.X + 44 : at.X - size.Width - 8;
            double y = Clamp(at.Y + 18 - size.Height / 2, 4, ActualHeight - size.Height - 4);
            SetLeft(bubble, Math.Max(4, x));
            SetTop(bubble, y);
            Motion.Fade(bubble, 1, 160);
            hideTimer.Interval = TimeSpan.FromSeconds(seconds);
            hideTimer.Start();
        }

        /// <summary>Bubble goes, the character walks back to its corner and fades.</summary>
        public void GoHome()
        {
            hideTimer.Stop();
            int my = ++gen;
            Target = null;
            Motion.Fade(bubble, 0, 120);   // always: the bubble never outlives its moment
            if (!visible) return;
            var from = new Point(GetLeft(face), GetTop(face));
            var home = Home;
            if (!Motion.On) { PlaceAt(home); face.Opacity = 0; bubble.Opacity = 0; visible = false; return; }
            var dur = TimeSpan.FromMilliseconds(420);
            var ax = new DoubleAnimation(from.X, home.X, dur) { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseInOut } };
            var ay = new DoubleAnimation(from.Y, home.Y, dur) { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseInOut } };
            ay.Completed += (s, e) => { if (my == gen) { Motion.Fade(face, 0, 200); visible = false; } };
            face.BeginAnimation(LeftProperty, ax);
            face.BeginAnimation(TopProperty, ay);
        }

        static double Clamp(double v, double lo, double hi) => Math.Max(lo, Math.Min(Math.Max(lo, hi), v));
    }
}
