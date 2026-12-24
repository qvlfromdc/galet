using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;

namespace Galet
{
    /// <summary>Icônes de lecture dessinées pour Galet : formes pleines aux coins légèrement arrondis (grille 24 × 24).</summary>
    static class MediaIcons
    {
        public const string Play = "M7 4.9v14.2a1.3 1.3 0 0 0 2 1.1l11-7.1a1.3 1.3 0 0 0 0-2.2L9 3.8a1.3 1.3 0 0 0-2 1.1z";
        public const string Pause =
            "M7.4 4h1.2a1.4 1.4 0 0 1 1.4 1.4v13.2a1.4 1.4 0 0 1-1.4 1.4h-1.2a1.4 1.4 0 0 1-1.4-1.4V5.4A1.4 1.4 0 0 1 7.4 4z" +
            "M15.4 4h1.2a1.4 1.4 0 0 1 1.4 1.4v13.2a1.4 1.4 0 0 1-1.4 1.4h-1.2a1.4 1.4 0 0 1-1.4-1.4V5.4A1.4 1.4 0 0 1 15.4 4z";
        public const string Previous =
            "M4.3 5a1.3 1.3 0 0 1 1.3 1.3v11.4a1.3 1.3 0 0 1-2.6 0V6.3A1.3 1.3 0 0 1 4.3 5z" +
            "M20 6.2v11.6a1.2 1.2 0 0 1-1.9 1L9.6 13a1.2 1.2 0 0 1 0-2l8.5-5.8a1.2 1.2 0 0 1 1.9 1z";
        public const string Next =
            "M19.7 5a1.3 1.3 0 0 1 1.3 1.3v11.4a1.3 1.3 0 0 1-2.6 0V6.3A1.3 1.3 0 0 1 19.7 5z" +
            "M4 6.2v11.6a1.2 1.2 0 0 0 1.9 1l8.5-5.8a1.2 1.2 0 0 0 0-2L5.9 5.2A1.2 1.2 0 0 0 4 6.2z";

        /// <summary>Une icône de <paramref name="size"/> px dans une case de <paramref name="cell"/> px.</summary>
        public static Border Make(string data, Brush fill, double size, double cell)
        {
            var path = new Path { Data = Geometry.Parse(data), Fill = fill };
            var canvas = new Canvas { Width = 24, Height = 24 };
            canvas.Children.Add(path);
            var box = new Viewbox { Width = size, Height = size, Child = canvas, Stretch = Stretch.Uniform };
            return new Border { Width = cell, Height = cell, Child = box, Background = Brushes.Transparent, VerticalAlignment = VerticalAlignment.Center };
        }

        /// <summary>Change la forme d'une icône créée par <see cref="Make"/> (lecture ↔ pause).</summary>
        public static void Set(Border icon, string data)
        {
            var path = (Path)((Canvas)((Viewbox)icon.Child).Child).Children[0];
            path.Data = Geometry.Parse(data);
        }
    }
}
