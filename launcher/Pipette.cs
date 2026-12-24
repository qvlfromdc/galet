using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;

namespace Galet
{
    /// <summary>La pipette : on prend une couleur directement dans le fond affiché sur la scène, avec une loupe, et le dock la porte.</summary>
    partial class LauncherWindow
    {
        const double LoupeSize = 112;
        bool picking;
        Color pickedColor;
        Grid loupe;
        Ellipse loupeGlass, loupeRing;
        TextBlock loupeText;
        Border pickBar;

        void WirePicker()
        {
            PreviewKeyDown += delegate (object o, KeyEventArgs e) { if (picking && e.Key == Key.Escape) { StopPicking(); e.Handled = true; } };
            var area = El<Grid>("StageArea");

            loupeGlass = new Ellipse { Margin = new Thickness(7) };
            loupeRing = new Ellipse { StrokeThickness = 7 };
            loupeText = new TextBlock { FontSize = 13, FontWeight = FontWeights.SemiBold, HorizontalAlignment = HorizontalAlignment.Center };
            loupeText.SetResourceReference(TextBlock.ForegroundProperty, "Ink");
            var tag = new Border { Child = loupeText, CornerRadius = new CornerRadius(8), Padding = new Thickness(10, 4, 10, 5), HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Bottom };
            tag.SetResourceReference(Border.BackgroundProperty, "Pop");
            var round = new Grid { Width = LoupeSize, Height = LoupeSize, VerticalAlignment = VerticalAlignment.Top };
            round.Children.Add(loupeGlass);
            round.Children.Add(loupeRing);
            round.Children.Add(new Ellipse { Stroke = Brushes.White, StrokeThickness = 1.5 });
            round.Children.Add(new Ellipse { Width = 12, Height = 12, Stroke = Brushes.Black, StrokeThickness = 3, Opacity = .45 });
            round.Children.Add(new Ellipse { Width = 11, Height = 11, Stroke = Brushes.White, StrokeThickness = 1.5 });
            loupe = new Grid { Width = LoupeSize, Height = LoupeSize + 36, HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top, IsHitTestVisible = false, Visibility = Visibility.Collapsed };
            loupe.Children.Add(round);
            loupe.Children.Add(tag);

            var line = new StackPanel { Orientation = Orientation.Horizontal };
            var text = new TextBlock { Text = "Clique sur une couleur de ton fond", FontSize = 14, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(20, 0, 18, 0) };
            text.SetResourceReference(TextBlock.ForegroundProperty, "Ink");
            var cancel = new Button { Content = "Annuler", Style = (Style)FindResource("Btn"), VerticalAlignment = VerticalAlignment.Center };
            cancel.Click += delegate { StopPicking(); };
            line.Children.Add(text);
            line.Children.Add(cancel);
            pickBar = new Border { Child = line, Height = 52, CornerRadius = new CornerRadius(16), Padding = new Thickness(0, 0, 8, 0), HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(0, 0, 0, 98), Visibility = Visibility.Collapsed };
            pickBar.SetResourceReference(Border.BackgroundProperty, "Panel");
            area.Children.Add(pickBar);
            area.Children.Add(loupe);
        }

        void StartPicking()
        {
            if (picking) { StopPicking(); return; }
            if (picture == null || !(picture.Full is BitmapSource)) { Toast("L’image du fond n’est pas encore prête"); return; }
            picking = true;
            dock.Live = false;
            Motion.To(dock, OpacityProperty, 0, Motion.Press); // le dock s'efface : on peut aussi prendre ce qu'il cache
            screens[0].View.Cursor = Cursors.Cross;
            Motion.In(pickBar);
            BuildSwatches();
        }

        void StopPicking()
        {
            if (!picking) return;
            picking = false;
            loupe.Visibility = Visibility.Collapsed;
            Motion.Hide(pickBar);
            dock.Live = currentPage == "Dock";
            Motion.To(dock, OpacityProperty, 1, Motion.Press);
            RefreshRings(); // le pointeur redevient normal
            BuildSwatches();
        }

        /// <summary>Gestes de la pipette sur un écran de la scène : ils passent avant le dock et le cadrage.</summary>
        void WirePickerOn(ScreenView s)
        {
            s.View.PreviewMouseMove += delegate (object o, MouseEventArgs e) { if (picking) { PickAt(s, e.GetPosition(s.View)); e.Handled = true; } };
            s.View.MouseLeave += delegate { if (picking) loupe.Visibility = Visibility.Collapsed; };
            s.View.PreviewMouseLeftButtonDown += delegate (object o, MouseButtonEventArgs e)
            {
                if (!picking) return;
                e.Handled = true;
                if (PickAt(s, e.GetPosition(s.View))) TakePicked();
            };
        }

        /// <summary>Lit la couleur sous le pointeur (moyenne d'un petit carré, pour ne pas tomber sur un pixel isolé) et place la loupe.</summary>
        bool PickAt(ScreenView s, Point p)
        {
            var img = picture == null ? null : picture.Full as BitmapSource;
            if (img == null || !(s.Front.Width > 0)) return false;
            double u = (p.X - Canvas.GetLeft(s.Front)) / s.Front.Width, v = (p.Y - Canvas.GetTop(s.Front)) / s.Front.Height;
            if (u < 0 || v < 0 || u > 1 || v > 1) return false;
            const int Side = 5;
            int w = Math.Min(Side, img.PixelWidth), h = Math.Min(Side, img.PixelHeight);
            int x = Math.Max(0, Math.Min(img.PixelWidth - w, (int)(u * img.PixelWidth) - w / 2));
            int y = Math.Max(0, Math.Min(img.PixelHeight - h, (int)(v * img.PixelHeight) - h / 2));
            var px = new byte[w * h * 4];
            new FormatConvertedBitmap(new CroppedBitmap(img, new Int32Rect(x, y, w, h)), PixelFormats.Bgr32, null, 0).CopyPixels(px, w * 4, 0);
            int r = 0, g = 0, b = 0, n = w * h;
            for (int i = 0; i < px.Length; i += 4) { b += px[i]; g += px[i + 1]; r += px[i + 2]; }
            pickedColor = Color.FromRgb((byte)(r / n), (byte)(g / n), (byte)(b / n));

            const double Seen = 26; // la loupe montre 26 points du fond, agrandis quatre fois
            loupeGlass.Fill = new ImageBrush(img) { Stretch = Stretch.Fill, Viewbox = new Rect(u - Seen / 2 / s.Front.Width, v - Seen / 2 / s.Front.Height, Seen / s.Front.Width, Seen / s.Front.Height) };
            loupeRing.Stroke = new SolidColorBrush(pickedColor);
            loupeText.Text = Hex(pickedColor);
            var at = s.View.TranslatePoint(p, El<Grid>("StageArea"));
            double top = at.Y - loupe.Height - 22;
            if (top < 8) top = at.Y + 26; // trop près du haut : la loupe passe dessous
            loupe.Margin = new Thickness(at.X - LoupeSize / 2, top, 0, 0);
            loupe.Visibility = Visibility.Visible;
            return true;
        }

        void TakePicked()
        {
            cfg.AccentColor = cfg.CustomAccent = Hex(pickedColor);
            StopPicking();
            Save();
            Sounds.Play(Sounds.Tick);
            BuildSwatches();
        }

        static string Hex(Color c) { return "#" + c.R.ToString("X2") + c.G.ToString("X2") + c.B.ToString("X2"); }
    }
}
