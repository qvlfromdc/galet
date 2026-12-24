using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Shapes;

namespace Galet
{
    /// <summary>
    /// Le dock en réduction, posé sur l'écran dessiné : mêmes proportions et mêmes calculs que le vrai (src\Dock.cs),
    /// loupe et animations de lancement comprises. Ne calcule rien tant que rien ne bouge.
    /// </summary>
    sealed class DockPreview : Canvas
    {
        const double Slot = 52, Icon = 48, Gap = 10, PadX = 12, PadTop = 9, Foot = 14;

        sealed class Item
        {
            public FrameworkElement El, Dot;
            public double Base, W, S = 1, Bounce = -1;
            public bool App;
            public ScaleTransform Scale;
            public RotateTransform Turn;
            public TranslateTransform Move;
        }

        readonly List<Item> items = new List<Item>();
        readonly Border plate = new Border(), tint = new Border(), zone = new Border { Background = Brushes.Transparent };
        double u = 1, width, sw, sh, mag, range, mouseX, smoothX;
        string anim;
        bool inside, wasInside, rendering;
        DateTime last;

        /// <summary>Vrai sur la page Dock : la loupe et les clics répondent.</summary>
        public bool Live { get { return zone.IsHitTestVisible; } set { zone.IsHitTestVisible = value; IsHitTestVisible = value; } }

        public DockPreview()
        {
            zone.MouseMove += delegate (object s, MouseEventArgs e) { mouseX = e.GetPosition(this).X - Left0; inside = true; Wake(); };
            zone.MouseLeave += delegate { inside = false; Wake(); };
            zone.MouseLeftButtonDown += delegate (object s, MouseButtonEventArgs e)
            {
                double x = e.GetPosition(this).X - Left0;
                foreach (var it in items) if (it.App && Math.Abs(it.Base * u - x) < Slot * u / 2) { it.Bounce = 0; Wake(); }
            };
            zone.Cursor = Cursors.Hand;
            Unloaded += delegate { Sleep(); };
        }

        double Left0 { get { return (sw - width * u) / 2; } }

        /// <param name="unit">Pixels d'aperçu pour un pixel du vrai dock.</param>
        public void Build(GaletConfig cfg, double unit, double screenW, double screenH, List<KeyValuePair<FrameworkElement, bool>> apps,
                          Brush blurred, Color veil, Color line, Color accent, bool dark)
        {
            Children.Clear(); items.Clear();
            sw = screenW; sh = screenH; Width = sw; Height = sh;
            mag = Math.Max(0, cfg.Magnification);
            range = cfg.ZoomRange >= 1.6 && cfg.ZoomRange <= 4 ? cfg.ZoomRange : 2.6;
            anim = cfg.LaunchAnim ?? "rebond";

            double x = PadX;
            Action<FrameworkElement, double, bool, bool> add = (el, w, app, open) =>
            {
                var it = new Item { El = el, W = w, App = app, Base = x + w / 2 };
                x += w + (app ? 0 : Gap);
                if (app)
                {
                    it.Scale = new ScaleTransform(); it.Turn = new RotateTransform(); it.Move = new TranslateTransform();
                    var g = new TransformGroup();
                    g.Children.Add(it.Scale); g.Children.Add(it.Turn); g.Children.Add(it.Move);
                    el.RenderTransform = g;
                    el.RenderTransformOrigin = new Point(0.5, 1);
                    if (open) it.Dot = new Ellipse { Fill = new SolidColorBrush(dark ? Colors.White : Color.FromRgb(30, 30, 34)), Opacity = .85 };
                }
                items.Add(it);
            };
            if (cfg.DockMedia) { add(Media(accent, dark), 148, false, false); add(Bar(dark), 1, false, false); }
            foreach (var a in apps) add(a.Key, Slot, true, a.Value);
            if (cfg.DockClaude || cfg.DockTrash) { x += Gap; add(Bar(dark), 1, false, false); }
            if (cfg.DockClaude) add(Gauge(accent, dark), 44, false, false);
            if (cfg.DockTrash) add(Trash(dark), Slot, true, false);
            width = x + PadX - (items.Count > 0 && !items[items.Count - 1].App ? Gap : 0);
            u = Math.Min(unit, sw * 0.94 / width);

            double h = (PadTop + Slot + Foot) * u, top = sh - h - 10 * u;
            plate.CornerRadius = tint.CornerRadius = new CornerRadius(22 * u);
            plate.Background = blurred; tint.Background = new SolidColorBrush(veil);
            tint.BorderBrush = new SolidColorBrush(line); tint.BorderThickness = new Thickness(1);
            foreach (var b in new[] { plate, tint }) { b.Width = width * u; b.Height = h; SetLeft(b, Left0); SetTop(b, top); Children.Add(b); }
            zone.Width = width * u; zone.Height = h + Slot * u * 0.5;
            SetLeft(zone, Left0); SetTop(zone, top - Slot * u * 0.5);

            foreach (var it in items)
            {
                if (it.App) { it.El.Width = it.El.Height = Icon * u; SetTop(it.El, top + (PadTop + (Slot - Icon)) * u); }
                else { it.El.LayoutTransform = new ScaleTransform(u, u); SetTop(it.El, top + PadTop * u); }
                it.El.IsHitTestVisible = false;
                Children.Add(it.El);
                if (it.Dot != null)
                {
                    it.Dot.Width = it.Dot.Height = Math.Max(2, 4 * u);
                    SetTop(it.Dot, top + (PadTop + Slot + 5) * u);
                    Children.Add(it.Dot);
                }
            }
            Children.Add(zone);
            Place(0);
        }

        /// <summary>Joue l'animation de lancement choisie sur l'icône du milieu.</summary>
        public void Demo()
        {
            var apps = items.FindAll(i => i.App);
            if (apps.Count == 0 || anim == "aucune") return;
            apps[apps.Count / 2].Bounce = 0;
            Wake();
        }

        void Wake()
        {
            if (rendering) return;
            rendering = true;
            last = DateTime.UtcNow;
            CompositionTarget.Rendering += Frame;
        }

        void Sleep()
        {
            if (!rendering) return;
            rendering = false;
            CompositionTarget.Rendering -= Frame;
        }

        void Frame(object s, EventArgs e)
        {
            var now = DateTime.UtcNow;
            double dt = Math.Min(0.05, (now - last).TotalSeconds);
            last = now;
            if (dt > 0 && !Place(dt)) Sleep();
        }

        bool Place(double dt)
        {
            if (items.Count == 0) return false;
            bool busy = false;
            double mx = mouseX / u, R = Slot * range;
            if (inside && !wasInside) smoothX = mx;
            wasInside = inside;
            smoothX += (mx - smoothX) * (1 - Math.Exp(-dt * 26));
            if (inside && Math.Abs(mx - smoothX) > 0.25) busy = true;

            double extraAll = 0;
            foreach (var it in items)
            {
                if (!it.App) continue;
                double t = 1, d = Math.Abs(smoothX - it.Base);
                if (inside && d < R) t = 1 + mag * (Math.Cos(Math.PI * d / R) + 1) / 2;
                it.S += (t - it.S) * (1 - Math.Exp(-dt * 16));
                if (Math.Abs(it.S - t) < 0.0008) it.S = t; else busy = true;
                if (it.Bounce >= 0) { it.Bounce += dt; if (it.Bounce > 1.3) it.Bounce = -1; else busy = true; }
                extraAll += (it.S - 1) * Slot;
            }

            // Comme le vrai dock : les extrémités restent fixes, les icônes s'écartent entre elles.
            double first = items[0].Base, end = items[items.Count - 1].Base, cum = 0;
            foreach (var it in items)
            {
                double extra = (it.S - 1) * Slot, frac = end > first ? (it.Base - first) / (end - first) : 0;
                double cx = Left0 + (it.Base + cum + extra / 2 - extraAll * frac) * u;
                cum += extra;
                SetLeft(it.El, cx - (it.App ? Icon : it.W) * u / 2);
                if (it.Dot != null) SetLeft(it.Dot, cx - it.Dot.Width / 2);
                if (!it.App) continue;
                double jump = 0, pulse = 0, turn = 0;
                if (it.Bounce >= 0) Motionize(it.Bounce, out jump, out pulse, out turn);
                it.Scale.ScaleX = it.Scale.ScaleY = it.S * (1 + pulse);
                it.Turn.Angle = turn >= 359.9 ? 0 : turn;
                it.Move.Y = -jump * u;
            }
            return busy;
        }

        void Motionize(double t, out double jump, out double pulse, out double turn)
        {
            jump = pulse = turn = 0;
            double fade = Math.Max(0, 1 - t / 1.3);
            switch (anim)
            {
                case "aucune": break;
                case "saut": jump = t < 0.5 ? 30 * Math.Sin(Math.PI * t / 0.5) : t < 0.8 ? 9 * Math.Sin(Math.PI * (t - 0.5) / 0.3) : 0; break;
                case "pulse": pulse = 0.17 * Math.Abs(Math.Sin(Math.PI * t / 0.36)) * fade; break;
                case "bascule": turn = 15 * Math.Sin(2 * Math.PI * t / 0.32) * fade; break;
                case "tour":
                    double k = Math.Min(1, t / 0.7);
                    turn = 360 * (k < 0.5 ? 2 * k * k : 1 - Math.Pow(-2 * k + 2, 2) / 2);
                    jump = 10 * Math.Sin(Math.PI * k);
                    break;
                default: jump = 16 * Math.Abs(Math.Sin(Math.PI * t / 0.43)) * fade; break;
            }
        }

        // ------------------------------------------------------------------ Éléments qui ne sont pas des applis

        static Brush Ink(bool dark, byte a) { return new SolidColorBrush(dark ? Color.FromArgb(a, 255, 255, 255) : Color.FromArgb(a, 20, 20, 24)); }

        static FrameworkElement Bar(bool dark)
        {
            return new Border { Width = 1, Height = 40, Margin = new Thickness(0, 6, 0, 0), Background = Ink(dark, 70) };
        }

        static FrameworkElement Media(Color accent, bool dark)
        {
            var g = new StackPanel { Orientation = Orientation.Horizontal, Width = 148, Height = Slot };
            g.Children.Add(new Border
            {
                Width = 44, Height = 44, CornerRadius = new CornerRadius(10), Background = new SolidColorBrush(accent),
                Child = new TextBlock { Text = "", FontFamily = Look.Icons, FontSize = 20, Foreground = Brushes.White, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center }
            });
            var lines = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(11, 0, 0, 0) };
            lines.Children.Add(new Border { Width = 70, Height = 7, CornerRadius = new CornerRadius(3.5), Background = Ink(dark, 210), HorizontalAlignment = HorizontalAlignment.Left });
            lines.Children.Add(new Border { Width = 46, Height = 6, CornerRadius = new CornerRadius(3), Background = Ink(dark, 110), HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 8, 0, 0) });
            g.Children.Add(lines);
            return g;
        }

        static FrameworkElement Gauge(Color accent, bool dark)
        {
            var g = new Grid { Width = 44, Height = Slot };
            g.Children.Add(new Ellipse { Width = 36, Height = 36, Stroke = Ink(dark, 55), StrokeThickness = 5 });
            var arc = new StreamGeometry();
            using (var c = arc.Open()) { c.BeginFigure(new Point(18, 2.5), false, false); c.ArcTo(new Point(18, 33.5), new Size(15.5, 15.5), 0, false, SweepDirection.Clockwise, true, false); }
            arc.Freeze();
            g.Children.Add(new Path { Data = arc, Width = 36, Height = 36, Stroke = new SolidColorBrush(accent), StrokeThickness = 5, StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round });
            return g;
        }

        static FrameworkElement Trash(bool dark)
        {
            return new Viewbox
            {
                Child = new Grid
                {
                    Width = 48, Height = 48,
                    Children =
                    {
                        new Border { CornerRadius = new CornerRadius(12), Background = new LinearGradientBrush(Color.FromRgb(250, 250, 252), Color.FromRgb(218, 220, 227), 90) },
                        new TextBlock { Text = "", FontFamily = Look.Icons, FontSize = 24, Foreground = new SolidColorBrush(Color.FromRgb(110, 112, 122)), HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center }
                    }
                }
            };
        }
    }
}
