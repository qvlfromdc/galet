using System;
using System.Collections.Generic;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace Galet
{
    /// <summary>
    /// Cadrage d'un fond sur un écran : quelle partie de l'image est montrée. Enregistré par fond et par écran.
    /// X et Y vont de 0 (bord gauche / haut) à 1 (bord droit / bas) ; Zoom vaut 1 quand l'image remplit juste l'écran.
    /// </summary>
    sealed class WallCrop
    {
        public const double MaxZoom = 4;
        public double X = 0.5, Y = 0.5, Zoom = 1;

        static string Key(string file, Native.RECT r)
        {
            return (file ?? "").ToLowerInvariant() + "|" + r.left + "," + r.top + "," + (r.right - r.left) + "x" + (r.bottom - r.top);
        }

        /// <summary>Cadrage choisi, ou null : le fond se place tout seul (centré, rempli).</summary>
        public static WallCrop Of(GaletConfig cfg, string file, Native.RECT screen)
        {
            string s;
            if (cfg == null || file == null || cfg.WallpaperCrops == null || !cfg.WallpaperCrops.TryGetValue(Key(file, screen), out s) || s == null) return null;
            var p = s.Split(';');
            double x, y, z;
            if (p.Length != 3 || !Num(p[0], out x) || !Num(p[1], out y) || !Num(p[2], out z)) return null;
            return new WallCrop { X = Clamp(x, 0, 1), Y = Clamp(y, 0, 1), Zoom = Clamp(z, 1, MaxZoom) };
        }

        public static void Set(GaletConfig cfg, string file, Native.RECT screen, WallCrop crop)
        {
            if (cfg.WallpaperCrops == null) cfg.WallpaperCrops = new Dictionary<string, string>();
            if (crop == null) cfg.WallpaperCrops.Remove(Key(file, screen));
            else cfg.WallpaperCrops[Key(file, screen)] = string.Format(CultureInfo.InvariantCulture, "{0:0.####};{1:0.####};{2:0.###}", crop.X, crop.Y, crop.Zoom);
        }

        static bool Num(string s, out double v)
        {
            return double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out v) && !double.IsNaN(v) && !double.IsInfinity(v);
        }

        public static double Clamp(double v, double min, double max) { return v < min ? min : v > max ? max : v; }

        /// <summary>Partie visible de l'image (fractions de 0 à 1) pour un écran donné, sans jamais déformer ni laisser de vide.</summary>
        public static Rect Visible(WallCrop crop, double imageAspect, double screenAspect)
        {
            var c = crop ?? new WallCrop();
            double w = 1, h = 1;
            if (imageAspect > screenAspect) w = screenAspect / imageAspect; else h = imageAspect / screenAspect;
            w /= c.Zoom; h /= c.Zoom;
            return new Rect(c.X * (1 - w), c.Y * (1 - h), w, h);
        }

        /// <summary>Emplacement de l'image entière autour de l'écran (mêmes unités que sw et sh).</summary>
        public static Rect Place(WallCrop crop, double imageAspect, double sw, double sh)
        {
            var v = Visible(crop, imageAspect, sw / sh);
            double w = sw / v.Width, h = sh / v.Height;
            return new Rect(-v.X * w, -v.Y * h, w, h);
        }

        /// <summary>Pose un élément (image, vidéo) cadré dans une fenêtre. « replace » reçoit l'action à rappeler quand le cadrage change.</summary>
        public static FrameworkElement Host(FrameworkElement content, Func<double> aspect, Func<WallCrop> crop, out Action replace)
        {
            var root = new Canvas { ClipToBounds = true, Background = Brushes.Black };
            root.Children.Add(content);
            Action place = delegate
            {
                double w = root.ActualWidth, h = root.ActualHeight, a = aspect();
                if (w <= 0 || h <= 0 || !(a > 0)) return;
                var r = Place(crop(), a, w, h);
                content.Width = r.Width; content.Height = r.Height;
                Canvas.SetLeft(content, r.X); Canvas.SetTop(content, r.Y);
            };
            root.SizeChanged += delegate { place(); };
            replace = place;
            return root;
        }
    }

    /// <summary>Liste des écrans (rectangles en pixels physiques), écran principal en premier.</summary>
    static class Monitors
    {
        delegate bool MonitorEnumProc(IntPtr hMon, IntPtr hdc, ref Native.RECT rc, IntPtr data);
        [DllImport("user32.dll")] static extern bool EnumDisplayMonitors(IntPtr hdc, IntPtr clip, MonitorEnumProc cb, IntPtr data);
        [DllImport("user32.dll")] static extern IntPtr MonitorFromRect(ref Native.RECT rc, uint flags);
        [DllImport("shcore.dll")] static extern int GetDpiForMonitor(IntPtr hMon, int type, out uint dpiX, out uint dpiY);

        /// <summary>Mise à l'échelle Windows de l'écran (1 = 100 %, 1.25 = 125 %…).</summary>
        public static double Scale(Native.RECT monitor)
        {
            try
            {
                var r = monitor;
                IntPtr h = MonitorFromRect(ref r, 2 /*NEAREST*/);
                uint x, y;
                if (GetDpiForMonitor(h, 0 /*EFFECTIVE*/, out x, out y) == 0 && x > 0) return x / 96.0;
            }
            catch { }
            return 1.0;
        }

        public static List<Native.RECT> All()
        {
            var list = new List<Native.RECT>();
            EnumDisplayMonitors(IntPtr.Zero, IntPtr.Zero, delegate (IntPtr h, IntPtr dc, ref Native.RECT rc, IntPtr d)
            {
                var mi = new Native.MONITORINFO();
                mi.cbSize = Marshal.SizeOf(typeof(Native.MONITORINFO));
                if (Native.GetMonitorInfo(h, ref mi))
                {
                    if ((mi.dwFlags & 1) != 0) list.Insert(0, mi.rcMonitor); else list.Add(mi.rcMonitor);
                }
                return true;
            }, IntPtr.Zero);
            return list;
        }
    }
}
