using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Media.Imaging;
using Microsoft.Win32;

namespace Galet
{
    /// <summary>
    /// Verre dépoli : on floute la portion du fond d'écran qui se trouve derrière le dock.
    /// (Le flou acrylique natif de Windows 11 ne sait pas faire de coins arrondis sur mesure.)
    /// </summary>
    static class Glass
    {
        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        static extern bool SystemParametersInfo(uint action, uint param, StringBuilder sb, uint winIni);

        static BitmapSource wallpaper;
        static string wallpaperKey;
        static Color backColor = Colors.Black;
        static string style = "10";

        static void LoadWallpaper(int monitorWidthPx)
        {
            string path = null;
            try
            {
                var sb = new StringBuilder(1024);
                if (SystemParametersInfo(0x0073 /*SPI_GETDESKWALLPAPER*/, (uint)sb.Capacity, sb, 0)) path = sb.ToString();
            }
            catch { }
            string transcoded = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), @"Microsoft\Windows\Themes\TranscodedWallpaper");
            if (string.IsNullOrEmpty(path) || !File.Exists(path)) path = File.Exists(transcoded) ? transcoded : null;

            try
            {
                using (var k = Registry.CurrentUser.OpenSubKey(@"Control Panel\Desktop"))
                    if (k != null) style = (k.GetValue("WallpaperStyle") as string) ?? "10";
                using (var k = Registry.CurrentUser.OpenSubKey(@"Control Panel\Colors"))
                {
                    var s = k == null ? null : k.GetValue("Background") as string;
                    if (s != null)
                    {
                        var p = s.Split(' ');
                        if (p.Length == 3) backColor = Color.FromRgb(byte.Parse(p[0]), byte.Parse(p[1]), byte.Parse(p[2]));
                    }
                }
            }
            catch { }

            string key = path == null ? "none" : path + "|" + File.GetLastWriteTimeUtc(path).Ticks + "|" + style;
            if (key == wallpaperKey) return;
            wallpaperKey = key;
            wallpaper = null;
            if (path == null) return;
            try
            {
                var bi = new BitmapImage();
                bi.BeginInit();
                bi.CacheOption = BitmapCacheOption.OnLoad;
                bi.CreateOptions = BitmapCreateOptions.IgnoreImageCache;
                bi.UriSource = new Uri(path);
                // Le verre est flouté à 35 % de sa taille : la moitié des pixels suffit (sauf image « centrée », affichée à sa taille).
                bi.DecodePixelWidth = Math.Max(800, style == "0" ? monitorWidthPx : monitorWidthPx / 2);
                bi.EndInit();
                bi.Freeze();
                wallpaper = bi;
            }
            catch (Exception ex) { Log.Write("Fond d'écran illisible : " + ex.Message); }
        }

        public static void Invalidate() { wallpaperKey = null; }

        /// <summary>Construit l'image floutée de la zone <paramref name="area"/> (pixels écran) du moniteur <paramref name="monitor"/>.</summary>
        public static ImageSource Build(Int32Rect monitor, Int32Rect area, double blurRadius)
        {
            LoadWallpaper(monitor.Width);
            const int pad = 64;
            int w = area.Width + pad * 2, h = area.Height + pad * 2;
            if (area.Width <= 0 || area.Height <= 0) return null;

            var canvas = new Canvas { Width = w, Height = h, ClipToBounds = true, Background = new SolidColorBrush(backColor) };
            if (wallpaper != null)
            {
                double iw = wallpaper.PixelWidth, ih = wallpaper.PixelHeight;
                double sx, sy;
                switch (style)
                {
                    case "2": sx = monitor.Width / iw; sy = monitor.Height / ih; break;                          // étirer
                    case "6": sx = sy = Math.Min(monitor.Width / iw, monitor.Height / ih); break;                // ajuster
                    case "0": sx = sy = 1; break;                                                                // centrer
                    default: sx = sy = Math.Max(monitor.Width / iw, monitor.Height / ih); break;                 // remplir / étendre
                }
                double dw = iw * sx, dh = ih * sy;
                double offX = (monitor.Width - dw) / 2, offY = (monitor.Height - dh) / 2;
                // Fond recadré sur cet écran : le verre montre la même partie de l'image.
                var crop = Shell.Live.CropFor(new Native.RECT { left = monitor.X, top = monitor.Y, right = monitor.X + monitor.Width, bottom = monitor.Y + monitor.Height });
                if (crop != null)
                {
                    var r = WallCrop.Place(crop, iw / ih, monitor.Width, monitor.Height);
                    dw = r.Width; dh = r.Height; offX = r.X; offY = r.Y;
                }
                var img = new Image { Source = wallpaper, Stretch = Stretch.Fill, Width = dw, Height = dh };
                RenderOptions.SetBitmapScalingMode(img, BitmapScalingMode.HighQuality);
                Canvas.SetLeft(img, offX - (area.X - monitor.X) + pad);
                Canvas.SetTop(img, offY - (area.Y - monitor.Y) + pad);
                canvas.Children.Add(img);
            }

            // Flou calculé en image réduite (environ 1/3) puis agrandi par la carte graphique : invisible une fois flouté,
            // mais 20 fois moins de travail. En taille réelle, ce calcul figeait le dock 0,2 s à chaque changement de taille.
            const double f = 0.35;
            int sw = Math.Max(1, (int)Math.Round(w * f)), sh = Math.Max(1, (int)Math.Round(h * f));
            canvas.LayoutTransform = new ScaleTransform(f, f);
            var host = new Grid { Width = sw, Height = sh, ClipToBounds = true, Effect = new BlurEffect { Radius = blurRadius * f, KernelType = KernelType.Gaussian } };
            host.Children.Add(canvas);
            host.Measure(new Size(sw, sh));
            host.Arrange(new Rect(0, 0, sw, sh));
            host.UpdateLayout();

            var rtb = new RenderTargetBitmap(sw, sh, 96, 96, PixelFormats.Pbgra32);
            rtb.Render(host);
            int cx = (int)Math.Round(pad * f), cy = (int)Math.Round(pad * f);
            var cropped = new CroppedBitmap(rtb, new Int32Rect(cx, cy, Math.Max(1, Math.Min(sw - cx, (int)Math.Round(area.Width * f))), Math.Max(1, Math.Min(sh - cy, (int)Math.Round(area.Height * f)))));
            cropped.Freeze();
            return cropped;
        }
    }
}
