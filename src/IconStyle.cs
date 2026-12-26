using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Galet
{
    /// <summary>
    /// Styles d'icônes façon iOS : « default » (d'origine), « dark » (sombre), « tinted » (teinté de la couleur d'accent),
    /// « clear » (verre transparent) et « mono » (noir et blanc). Le calcul est fait une fois par icône puis gardé en mémoire.
    /// </summary>
    static class IconStyle
    {
        // Rangé avec l'image d'origine : quand elle ne sert plus, ses versions stylisées sont libérées avec elle.
        static readonly System.Runtime.CompilerServices.ConditionalWeakTable<ImageSource, Dictionary<string, ImageSource>> cache =
            new System.Runtime.CompilerServices.ConditionalWeakTable<ImageSource, Dictionary<string, ImageSource>>();

        static string current;
        /// <summary>Style en cours (fixé par le dock au démarrage et à chaque rechargement des réglages).</summary>
        public static string Current { get { return string.IsNullOrEmpty(current) ? "default" : current; } set { current = value; } }

        public static ImageSource Apply(ImageSource src, string style, Color accent)
        {
            if (src == null || string.IsNullOrEmpty(style) || style == "default") return src;
            string key = style + "|" + accent;
            var mine = cache.GetOrCreateValue(src);
            ImageSource done;
            lock (mine) if (mine.TryGetValue(key, out done)) return done;

            var bs = src as BitmapSource ?? Render(src, 256);
            if (bs == null) return src;
            done = Convert(bs, style, accent);
            lock (mine)
            {
                if (mine.Count >= 4) mine.Clear(); // on essaie des couleurs dans les réglages : les anciennes ne restent pas
                mine[key] = done;
            }
            return done;
        }

        /// <summary>L'icône déjà teintée si elle est en mémoire, sinon null.</summary>
        public static ImageSource Cached(ImageSource src, string style, Color accent)
        {
            if (src == null || string.IsNullOrEmpty(style) || style == "default") return src;
            ImageSource done;
            var mine = cache.GetOrCreateValue(src);
            lock (mine) return mine.TryGetValue(style + "|" + accent, out done) ? done : null;
        }

        /// <summary>Le calcul lui-même, sans mémoire.</summary>
        public static BitmapSource Convert(BitmapSource bs, string style, Color accent)
        {
            var conv = new FormatConvertedBitmap(bs, PixelFormats.Bgra32, null, 0);
            int w = conv.PixelWidth, h = conv.PixelHeight, stride = w * 4;
            var px = new byte[h * stride];
            conv.CopyPixels(px, stride, 0);

            double even = style == "tinted" ? Evenness(px) : 1;
            for (int i = 0; i < px.Length; i += 4)
            {
                double b = px[i] / 255.0, g = px[i + 1] / 255.0, r = px[i + 2] / 255.0, a = px[i + 3] / 255.0;
                if (a <= 0) continue;
                double lum = 0.299 * r + 0.587 * g + 0.114 * b;
                switch (style)
                {
                    case "dark":   // couleurs conservées mais assombries, contraste renforcé
                        r = Math.Pow(r, 1.35) * 0.78; g = Math.Pow(g, 1.35) * 0.78; b = Math.Pow(b, 1.35) * 0.78;
                        break;
                    case "tinted": // monochrome dans la couleur d'accent
                        double t = 0.18 + 0.95 * Math.Pow(lum, 0.85 * even);
                        r = Math.Min(1, accent.R / 255.0 * t * 1.15); g = Math.Min(1, accent.G / 255.0 * t * 1.15); b = Math.Min(1, accent.B / 255.0 * t * 1.15);
                        break;
                    case "clear":  // verre : blanc laiteux, légèrement transparent
                        double v = 0.62 + 0.38 * lum;
                        r = g = b = v;
                        a *= 0.72;
                        break;
                    case "mono":
                        r = g = b = lum;
                        break;
                }
                px[i] = (byte)(Math.Max(0, Math.Min(1, b)) * 255);
                px[i + 1] = (byte)(Math.Max(0, Math.Min(1, g)) * 255);
                px[i + 2] = (byte)(Math.Max(0, Math.Min(1, r)) * 255);
                px[i + 3] = (byte)(Math.Max(0, Math.Min(1, a)) * 255);
            }
            var wb = new WriteableBitmap(w, h, bs.DpiX > 0 ? bs.DpiX : 96, bs.DpiY > 0 ? bs.DpiY : 96, PixelFormats.Bgra32, null);
            wb.WritePixels(new Int32Rect(0, 0, w, h), px, stride, 0);
            wb.Freeze();
            return wb;
        }

        /// <summary>Icône sombre éclaircie, icône claire assombrie : une fois teintées, elles ont toutes la même force de couleur.</summary>
        static double Evenness(byte[] px)
        {
            double sum = 0, n = 0;
            for (int i = 0; i < px.Length; i += 4)
            {
                double a = px[i + 3] / 255.0;
                sum += a * (0.114 * px[i] + 0.587 * px[i + 1] + 0.299 * px[i + 2]) / 255.0; n += a;
            }
            if (n < 1) return 1;
            double mean = Math.Max(0.04, Math.Min(0.96, sum / n));
            return Math.Max(0.45, Math.Min(2.2, Math.Log(0.5) / Math.Log(mean)));
        }

        /// <summary>Couleurs d'une tuile dessinée par Galet (Bloc-notes, Paramètres…) selon le style.</summary>
        public static void Tile(string style, Color c1, Color c2, Color accent, bool dark, out Brush background, out Brush glyph)
        {
            switch (style)
            {
                case "dark":
                    background = Gradient(Accent.Mix(c1, Colors.Black, 0.55), Accent.Mix(c2, Colors.Black, 0.65));
                    glyph = new SolidColorBrush(Accent.Mix(c1, Colors.White, 0.35));
                    break;
                case "tinted":
                    background = Gradient(Accent.Mix(accent, Colors.Black, 0.28), Accent.Mix(accent, Colors.Black, 0.5));
                    glyph = new SolidColorBrush(Accent.Mix(accent, Colors.White, 0.55));
                    break;
                case "clear":
                    background = Gradient(Color.FromArgb(110, 255, 255, 255), Color.FromArgb(60, 255, 255, 255));
                    glyph = new SolidColorBrush(Color.FromArgb(235, 255, 255, 255));
                    break;
                case "mono":
                    background = Gradient(Gray(c1), Gray(c2));
                    glyph = Brushes.White;
                    break;
                default:
                    background = Gradient(c1, c2);
                    glyph = Brushes.White;
                    break;
            }
        }

        static Color Gray(Color c)
        {
            byte l = (byte)(0.299 * c.R + 0.587 * c.G + 0.114 * c.B);
            return Color.FromRgb(l, l, l);
        }

        static Brush Gradient(Color a, Color b)
        {
            var g = new LinearGradientBrush { StartPoint = new Point(0.3, 0), EndPoint = new Point(0.7, 1) };
            g.GradientStops.Add(new GradientStop(a, 0));
            g.GradientStops.Add(new GradientStop(b, 1));
            return g;
        }

        static BitmapSource Render(ImageSource src, int size)
        {
            try
            {
                var dv = new DrawingVisual();
                using (var dc = dv.RenderOpen()) dc.DrawImage(src, new Rect(0, 0, size, size));
                var rtb = new RenderTargetBitmap(size, size, 96, 96, PixelFormats.Pbgra32);
                rtb.Render(dv);
                rtb.Freeze();
                return rtb;
            }
            catch { return null; }
        }
    }
}
