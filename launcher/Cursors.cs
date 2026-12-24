using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using Microsoft.Win32;
using Path = System.IO.Path;

namespace Galet
{
    /// <summary>Un design de curseur : une forme, un remplissage, un contour, et parfois un halo lumineux.</summary>
    sealed class CursorDesign
    {
        public string Id, Name, Shape;
        public Func<Color, Brush> Fill;
        public Color Stroke;
        public double Width = 1.6;
        public Color? Glow;
    }

    /// <summary>
    /// Curseurs de souris dessinés par Galet. Trois curseurs par design (flèche, main des liens, barre de texte),
    /// générés en fichiers .cur (32, 48 et 64 pixels) puis déclarés à Windows pour l'utilisateur courant.
    /// Les curseurs d'origine sont mémorisés au premier changement et rétablis par « Windows » ou à la désinstallation.
    /// </summary>
    static class CursorThemes
    {
        static readonly string[] Roles = { "Arrow", "Hand", "IBeam" };
        static readonly string[] Files = { "fleche.cur", "main.cur", "texte.cur" };
        const string Key = @"Control Panel\Cursors";

        static Brush Solid(string hex) { var b = new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex)); b.Freeze(); return b; }
        static Brush Gradient(string top, string bottom)
        {
            var b = new LinearGradientBrush((Color)ColorConverter.ConvertFromString(top), (Color)ColorConverter.ConvertFromString(bottom), 60);
            b.Freeze();
            return b;
        }
        static Color Rgb(string hex) { return (Color)ColorConverter.ConvertFromString(hex); }

        public static readonly CursorDesign[] All =
        {
            new CursorDesign { Id = "noir", Name = "Noir", Shape = "classic", Fill = a => Solid("#111114"), Stroke = Colors.White },
            new CursorDesign { Id = "neon", Name = "Néon", Shape = "modern", Fill = a => Solid("#0B1020"), Stroke = Rgb("#35F0FF"), Width = 1.4, Glow = Rgb("#35F0FF") },
            new CursorDesign { Id = "sunset", Name = "Coucher de soleil", Shape = "classic", Fill = a => Gradient("#FFB347", "#FF5E8A"), Stroke = Colors.White },
            new CursorDesign { Id = "verre", Name = "Verre", Shape = "modern", Fill = a => Solid("#66FFFFFF"), Stroke = Colors.White },
            new CursorDesign { Id = "or", Name = "Or", Shape = "classic", Fill = a => Gradient("#FFE9A0", "#D99A1C"), Stroke = Rgb("#4A3208"), Width = 1.4 },
            new CursorDesign { Id = "lavande", Name = "Lavande", Shape = "modern", Fill = a => Gradient("#C9B6FF", "#8FD3FF"), Stroke = Colors.White },
            // Deuxième série, dans l'esprit des thèmes de curseurs les plus répandus.
            new CursorDesign { Id = "arrondi", Name = "Arrondi noir", Shape = "round", Fill = a => Solid("#16161A"), Stroke = Colors.White },
            new CursorDesign { Id = "arrondi-blanc", Name = "Arrondi blanc", Shape = "round", Fill = a => Solid("#FFFFFF"), Stroke = Rgb("#16161A"), Width = 1.4 },
            new CursorDesign { Id = "ambre", Name = "Ambre", Shape = "round", Fill = a => Gradient("#FFC04D", "#FF7A1A"), Stroke = Rgb("#2A1A08"), Width = 1.4 },
            new CursorDesign { Id = "menthe", Name = "Menthe pastel", Shape = "round", Fill = a => Gradient("#B8F2D8", "#8BD5F5"), Stroke = Rgb("#1E2030"), Width = 1.4 },
            new CursorDesign { Id = "dracula", Name = "Nuit violette", Shape = "modern", Fill = a => Solid("#282A36"), Stroke = Rgb("#BD93F9"), Width = 1.6 },
            new CursorDesign { Id = "arcenciel", Name = "Arc-en-ciel", Shape = "modern", Fill = a => Rainbow(), Stroke = Colors.White, Width = 1.5, Glow = Rgb("#FF4FD8") },
        };

        static Brush Rainbow()
        {
            var b = new LinearGradientBrush { StartPoint = new Point(0, 0), EndPoint = new Point(1, 1) };
            b.GradientStops.Add(new GradientStop(Rgb("#FF4FD8"), 0)); b.GradientStops.Add(new GradientStop(Rgb("#8B5CFF"), 0.35));
            b.GradientStops.Add(new GradientStop(Rgb("#35C8FF"), 0.7)); b.GradientStops.Add(new GradientStop(Rgb("#3DFFB0"), 1));
            b.Freeze();
            return b;
        }

        public static CursorDesign Find(string id)
        {
            foreach (var d in All) if (string.Equals(d.Id, id, StringComparison.OrdinalIgnoreCase)) return d;
            return null;
        }

        // ================================================================== Dessin (repère de 32 × 32)

        static Geometry Union(params Geometry[] parts)
        {
            Geometry g = parts[0];
            for (int i = 1; i < parts.Length; i++) g = new CombinedGeometry(GeometryCombineMode.Union, g, parts[i]);
            return g;
        }

        /// <summary>Dessin d'un curseur ; « hot » reçoit le point actif (la pointe).</summary>
        static Canvas Draw(CursorDesign d, int role, Color accent, out Point hot)
        {
            var canvas = new Canvas { Width = 32, Height = 32 };
            Brush fill = d.Fill(accent);
            var stroke = new SolidColorBrush(d.Stroke);
            stroke.Freeze();
            Geometry g;
            hot = new Point(16, 16);

            if (role == 2)
            {
                // Barre de texte : fine, avec deux empattements.
                g = Union(new RectangleGeometry(new Rect(15, 5, 2, 22)), new RectangleGeometry(new Rect(11.5, 4.5, 9, 2.2), 1, 1), new RectangleGeometry(new Rect(11.5, 25.3, 9, 2.2), 1, 1));
                canvas.Children.Add(Shape(g, d.Shape == "verre" ? fill : fill, stroke, Math.Min(1.2, d.Width), d));
                return canvas;
            }
            if (role == 1)
            {
                // Main des liens : index levé, paume et pouce.
                g = Union(new RectangleGeometry(new Rect(11, 4, 5, 16), 2.5, 2.5),
                          new RectangleGeometry(new Rect(15.2, 11.5, 4.2, 8), 2.1, 2.1), new RectangleGeometry(new Rect(18.6, 12.6, 4.2, 8), 2.1, 2.1),
                          new RectangleGeometry(new Rect(22, 13.9, 4, 8), 2, 2), // phalanges repliées
                          new RectangleGeometry(new Rect(11, 15, 15, 13), 5, 5), new RectangleGeometry(new Rect(6.5, 16, 6.5, 8.5), 3.2, 3.2));
                hot = new Point(13.5, 5);
                canvas.Children.Add(Shape(g, fill, stroke, d.Width, d));
                return canvas;
            }
            if (d.Shape == "round")
            {
                // Flèche aux angles bien ronds : le contour puis le remplissage sont tracés avec un trait épais arrondi.
                g = Geometry.Parse("M8.2,7.2 L23.2,14.3 L16.3,16.7 L13.7,23.8 Z");
                hot = new Point(6.5, 5.5);
                var outer = new System.Windows.Shapes.Path { Data = g, Fill = stroke, Stroke = stroke, StrokeThickness = 3.4 + d.Width * 2, StrokeLineJoin = PenLineJoin.Round };
                outer.Effect = new DropShadowEffect { Color = Colors.Black, BlurRadius = 2.5, ShadowDepth = 1, Direction = 270, Opacity = 0.35 };
                canvas.Children.Add(outer);
                canvas.Children.Add(new System.Windows.Shapes.Path { Data = g, Fill = fill, Stroke = fill, StrokeThickness = 3.4, StrokeLineJoin = PenLineJoin.Round });
                return canvas;
            }
            if (d.Shape == "modern")
            {
                g = Geometry.Parse("M6,5 L25.5,13.6 L16.2,16.6 L12.8,26 Z");
                hot = new Point(6, 5);
            }
            else
            {
                g = Geometry.Parse("M6,4 L6,25.5 L11.3,20.6 L14.9,28.6 L18.2,27.1 L14.7,19.4 L21.8,19.4 Z");
                hot = new Point(6, 4);
            }
            canvas.Children.Add(Shape(g, fill, stroke, d.Width, d));
            return canvas;
        }

        static UIElement Shape(Geometry g, Brush fill, Brush stroke, double width, CursorDesign d)
        {
            var p = new System.Windows.Shapes.Path { Data = g, Fill = fill, Stroke = stroke, StrokeThickness = width, StrokeLineJoin = PenLineJoin.Round };
            p.Effect = d.Glow.HasValue
                ? new DropShadowEffect { Color = d.Glow.Value, BlurRadius = 5, ShadowDepth = 0, Opacity = 0.95 }
                : new DropShadowEffect { Color = Colors.Black, BlurRadius = 2.5, ShadowDepth = 1, Direction = 270, Opacity = 0.35 };
            return p;
        }

        public static BitmapSource Render(CursorDesign d, int role, Color accent, int size, out Point hot)
        {
            var canvas = Draw(d, role, accent, out hot);
            double k = size / 32.0;
            canvas.LayoutTransform = new ScaleTransform(k, k);
            var host = new Border { Child = canvas, Width = size, Height = size };
            host.Measure(new Size(size, size));
            host.Arrange(new Rect(0, 0, size, size));
            host.UpdateLayout();
            var rtb = new RenderTargetBitmap(size, size, 96, 96, PixelFormats.Pbgra32);
            rtb.Render(host);
            rtb.Freeze();
            hot = new Point(hot.X * k, hot.Y * k);
            return rtb;
        }

        // ================================================================== Fichiers .cur

        static byte[] MakeCur(CursorDesign d, int role, Color accent)
        {
            int[] sizes = { 32, 48, 64 };
            var images = new List<byte[]>();
            var hots = new List<Point>();
            foreach (int size in sizes)
            {
                Point hot;
                var bmp = Render(d, role, accent, size, out hot);
                var px = new byte[size * size * 4];
                bmp.CopyPixels(px, size * 4, 0);
                int maskRow = (size + 31) / 32 * 4;
                using (var ms = new MemoryStream())
                using (var w = new BinaryWriter(ms))
                {
                    w.Write(40); w.Write(size); w.Write(size * 2); w.Write((short)1); w.Write((short)32);
                    w.Write(0); w.Write(size * size * 4 + maskRow * size); w.Write(0); w.Write(0); w.Write(0); w.Write(0);
                    var mask = new byte[maskRow * size];
                    for (int y = size - 1; y >= 0; y--) // lignes de bas en haut
                        for (int x = 0; x < size; x++)
                        {
                            int i = (y * size + x) * 4;
                            byte a = px[i + 3];
                            // Windows attend des couleurs non prémultipliées.
                            w.Write(a == 0 ? (byte)0 : (byte)Math.Min(255, px[i] * 255 / a));
                            w.Write(a == 0 ? (byte)0 : (byte)Math.Min(255, px[i + 1] * 255 / a));
                            w.Write(a == 0 ? (byte)0 : (byte)Math.Min(255, px[i + 2] * 255 / a));
                            w.Write(a);
                            if (a == 0) mask[(size - 1 - y) * maskRow + x / 8] |= (byte)(0x80 >> (x % 8));
                        }
                    w.Write(mask);
                    images.Add(ms.ToArray());
                }
                hots.Add(hot);
            }
            using (var ms = new MemoryStream())
            using (var w = new BinaryWriter(ms))
            {
                w.Write((short)0); w.Write((short)2); w.Write((short)sizes.Length);
                int offset = 6 + 16 * sizes.Length;
                for (int i = 0; i < sizes.Length; i++)
                {
                    w.Write((byte)sizes[i]); w.Write((byte)sizes[i]); w.Write((byte)0); w.Write((byte)0);
                    w.Write((short)Math.Round(hots[i].X)); w.Write((short)Math.Round(hots[i].Y));
                    w.Write(images[i].Length); w.Write(offset);
                    offset += images[i].Length;
                }
                foreach (var img in images) w.Write(img);
                return ms.ToArray();
            }
        }

        // ================================================================== Application à Windows

        [DllImport("user32.dll", SetLastError = true)] static extern bool SystemParametersInfo(uint action, uint param, IntPtr value, uint flags);
        const uint SPI_SETCURSORS = 0x0057;

        /// <summary>Installe un design : génère les fichiers, mémorise les curseurs d'origine (une seule fois) et prévient Windows.</summary>
        public static void Apply(GaletConfig cfg, CursorDesign d, Color accent)
        {
            string dir = Path.Combine(GaletConfig.Folder, "curseurs", d.Id);
            Directory.CreateDirectory(dir);
            using (var key = Registry.CurrentUser.CreateSubKey(Key))
            {
                if (cfg.CursorBackup == null || cfg.CursorBackup.Count == 0)
                {
                    var backup = new Dictionary<string, string>();
                    foreach (var role in Roles) backup[role] = key.GetValue(role, "", RegistryValueOptions.DoNotExpandEnvironmentNames) as string ?? "";
                    cfg.CursorBackup = backup;
                }
                for (int i = 0; i < Roles.Length; i++)
                {
                    string file = Path.Combine(dir, Files[i]);
                    File.WriteAllBytes(file, MakeCur(d, i, accent));
                    key.SetValue(Roles[i], file, RegistryValueKind.ExpandString);
                }
            }
            cfg.CursorTheme = d.Id;
            SystemParametersInfo(SPI_SETCURSORS, 0, IntPtr.Zero, 0x01 | 0x02);
        }

        /// <summary>Rend les curseurs que Windows avait avant Galet.</summary>
        public static void Restore(GaletConfig cfg)
        {
            if (cfg.CursorBackup != null && cfg.CursorBackup.Count > 0)
            {
                using (var key = Registry.CurrentUser.CreateSubKey(Key))
                    foreach (var kv in cfg.CursorBackup)
                        if (Array.IndexOf(Roles, kv.Key) >= 0) key.SetValue(kv.Key, kv.Value ?? "", RegistryValueKind.ExpandString);
                SystemParametersInfo(SPI_SETCURSORS, 0, IntPtr.Zero, 0x01 | 0x02);
            }
            cfg.CursorBackup = null;
            cfg.CursorTheme = "";
        }
    }

    partial class LauncherWindow
    {
        Color AccentColor()
        {
            var b = Resources["Accent"] as SolidColorBrush;
            return b != null ? b.Color : Color.FromRgb(10, 132, 255);
        }

        /// <summary>Grille des curseurs : « Windows » puis les designs de Galet. Un clic applique tout de suite.</summary>
        WrapPanel cursorGrid;

        void RefreshCursors()
        {
            string current = cfg.CursorTheme ?? "";
            var now = Array.Find(CursorThemes.All, x => string.Equals(x.Id, current, StringComparison.OrdinalIgnoreCase));
            El<TextBlock>("CursorName").Text = now == null ? "Windows" : now.Name;
            if (cursorGrid == null) return;
            cursorGrid.Children.Clear();
            cursorGrid.Children.Add(CursorTile(null, now == null));
            foreach (var d in CursorThemes.All) cursorGrid.Children.Add(CursorTile(d, d == now));
        }

        /// <summary>Choix du curseur dans un dialogue : un clic l'applique aussitôt.</summary>
        void ChooseCursor()
        {
            cursorGrid = new WrapPanel { Margin = new Thickness(0, 4, 0, 0) };
            RefreshCursors();
            var list = new ScrollViewer { Content = cursorGrid, Style = (Style)FindResource("Scroll"), Height = Math.Min(452, ui.ActualHeight - 230), Margin = new Thickness(-4, 0, -14, 0) };
            Motion.Smooth(list);
            Ask("Curseur", list, false, false, "Terminé");
            if (!capturing) cursorGrid = null;
        }

        readonly Dictionary<string, ImageSource[]> cursorImages = new Dictionary<string, ImageSource[]>();

        ImageSource[] CursorImages(CursorDesign d)
        {
            string key = d.Id + AccentColor();
            ImageSource[] r;
            if (cursorImages.TryGetValue(key, out r)) return r;
            r = new ImageSource[3];
            Point hot;
            for (int role = 0; role < 3; role++) r[role] = CursorThemes.Render(d, role, AccentColor(), 80, out hot);
            cursorImages[key] = r;
            return r;
        }

        FrameworkElement CursorTile(CursorDesign d, bool selected)
        {
            var preview = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
            if (d == null)
                preview.Children.Add(new TextBlock { Text = "Windows", FontSize = 14, FontWeight = FontWeights.SemiBold, Foreground = Brushes.White });
            else
                foreach (var src in CursorImages(d)) preview.Children.Add(new Image { Source = src, Width = 38, Height = 38, Margin = new Thickness(1, 0, 1, 0) });
            // Fond neutre : un curseur blanc comme un curseur noir y restent lisibles.
            var stage = new Border { Width = 154, Height = 74, CornerRadius = new CornerRadius(11), Child = preview, Background = new SolidColorBrush(Color.FromRgb(0x7C, 0x7F, 0x86)) };
            var frame = Ringed(stage, selected);
            var name = new TextBlock { Text = d == null ? "D’origine" : d.Name, FontSize = 12.5, Margin = new Thickness(5, 3, 4, 0), TextTrimming = TextTrimming.CharacterEllipsis, Foreground = (Brush)Resources[selected ? "Ink" : "SubInk"], FontWeight = selected ? FontWeights.SemiBold : FontWeights.Normal };
            var stack = new StackPanel { Width = 162 };
            stack.Children.Add(frame);
            stack.Children.Add(name);
            var tile = new Border { Child = stack, Margin = new Thickness(0, 0, 4, 12), Background = Brushes.Transparent, Cursor = Cursors.Hand };
            HoverRing(tile, frame, () => selected);
            tile.MouseLeftButtonDown += delegate
            {
                if (selected) return;
                try
                {
                    if (d == null) CursorThemes.Restore(cfg); else CursorThemes.Apply(cfg, d, AccentColor());
                    Sounds.Play(Sounds.Tick);
                    Save();
                }
                catch (Exception ex) { Toast("Curseur non appliqué : " + ex.Message); }
                RefreshCursors();
            };
            return tile;
        }

        /// <summary>Anneau de sélection, détaché de la vignette par un fin espace.</summary>
        Border Ringed(FrameworkElement content, bool selected)
        {
            var b = new Border { CornerRadius = new CornerRadius(14.5), BorderThickness = new Thickness(2), Padding = new Thickness(2), Child = content, HorizontalAlignment = HorizontalAlignment.Left };
            b.BorderBrush = selected ? (Brush)Resources["Accent"] : Brushes.Transparent;
            return b;
        }

        void HoverRing(FrameworkElement zone, Border ring, Func<bool> selected)
        {
            zone.MouseEnter += delegate { if (!selected()) ring.BorderBrush = (Brush)Resources["Track"]; };
            zone.MouseLeave += delegate { if (!selected()) ring.BorderBrush = Brushes.Transparent; };
        }
    }
}
