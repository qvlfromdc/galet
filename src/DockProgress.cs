using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;

namespace Galet
{
    /// <summary>Anneau de progression en bas à droite d'une icône du dock (téléchargement, copie, installation…).</summary>
    partial class Dock
    {
        const double RingSize = 24, RingRadius = 7.6, RingStroke = 3;

        void AddRing(Grid g, DockItem it)
        {
            var ink = P.Ink;
            var ring = new Grid
            {
                Width = RingSize, Height = RingSize, HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Bottom,
                Margin = new Thickness(0, 0, -6, -6), IsHitTestVisible = false, Visibility = Visibility.Collapsed
            };
            ring.Children.Add(new Ellipse
            {
                Fill = new SolidColorBrush(P.Dark ? Color.FromRgb(28, 28, 36) : Colors.White),
                Stroke = new SolidColorBrush(P.Dark ? Color.FromArgb(40, 255, 255, 255) : Color.FromArgb(30, 0, 0, 0)), StrokeThickness = 0.5
            });
            ring.Children.Add(new Ellipse
            {
                Width = RingRadius * 2, Height = RingRadius * 2, Stroke = new SolidColorBrush(Color.FromArgb(50, ink.R, ink.G, ink.B)), StrokeThickness = RingStroke
            });
            it.RingArc = new Path
            {
                Stroke = new SolidColorBrush(P.Accent), StrokeThickness = RingStroke,
                StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round
            };
            ring.Children.Add(it.RingArc);
            it.Ring = ring;
            it.RingValue = -2;
            g.Children.Add(ring);
        }

        void UpdateRing(DockItem it)
        {
            if (it.Ring == null) return;
            string target = it.Pinned != null && !it.Pinned.IsFolder() ? WindowTracker.ResolveTarget(it.Pinned.Path) : null;
            double v = TaskProgress.For(it.ExePath, target, it.Pinned != null ? it.Pinned.Name : it.Name, it.Windows);
            if (Math.Abs(v - it.RingValue) < 0.004) return;
            it.RingValue = v;
            if (v < 0) { it.Ring.Visibility = Visibility.Collapsed; return; }
            it.Ring.Visibility = Visibility.Visible;
            it.RingArc.Data = Arc(Math.Max(0.04, v)); // un début d'arc reste visible à 0 % (préparation du téléchargement)
        }

        /// <summary>Arc de cercle partant du haut, dans le sens des aiguilles d'une montre.</summary>
        static Geometry Arc(double v)
        {
            double c = RingSize / 2;
            if (v >= 0.999) return new EllipseGeometry(new Point(c, c), RingRadius, RingRadius);
            double a = v * 2 * Math.PI;
            var start = new Point(c, c - RingRadius);
            var end = new Point(c + RingRadius * Math.Sin(a), c - RingRadius * Math.Cos(a));
            var fig = new PathFigure { StartPoint = start, IsClosed = false, IsFilled = false };
            fig.Segments.Add(new ArcSegment(end, new Size(RingRadius, RingRadius), 0, v > 0.5, SweepDirection.Clockwise, true));
            var geo = new PathGeometry();
            geo.Figures.Add(fig);
            geo.Freeze();
            return geo;
        }
    }
}
