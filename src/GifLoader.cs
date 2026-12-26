using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Galet
{
    /// <summary>Décode un GIF animé en images complètes, en résolution native (gère les calques partiels et la transparence).</summary>
    static class GifLoader
    {
        const long MaxBytes = 1400L * 1024 * 1024;

        public static void Load(string file, int largestScreen, out List<BitmapSource> frames, out List<TimeSpan> delays, long maxBytes = MaxBytes)
        {
            frames = new List<BitmapSource>();
            delays = new List<TimeSpan>();
            var dec = new GifBitmapDecoder(new Uri(file), BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad);
            if (dec.Frames.Count == 0) return;

            int W = Meta(dec.Metadata, "/logscrdesc/Width", dec.Frames[0].PixelWidth);
            int H = Meta(dec.Metadata, "/logscrdesc/Height", dec.Frames[0].PixelHeight);
            // Résolution native ; on ne réduit que si le GIF dépasse largement l'écran ou ne tiendrait pas en mémoire.
            double scale = Math.Min(1.0, (double)Math.Max(1280, largestScreen) / Math.Max(W, H));
            double bytes = (double)W * H * 4 * scale * scale * dec.Frames.Count;
            if (bytes > maxBytes) scale *= Math.Sqrt(maxBytes / bytes);
            int w = Math.Max(1, (int)Math.Round(W * scale)), h = Math.Max(1, (int)Math.Round(H * scale));
            if (scale < 1) Log.Write("GIF réduit à " + w + "×" + h + " pour tenir en mémoire.");

            BitmapSource baseImg = null;
            foreach (var f in dec.Frames)
            {
                var md = f.Metadata as BitmapMetadata;
                int left = Meta(md, "/imgdesc/Left", 0), top = Meta(md, "/imgdesc/Top", 0);
                int delay = Meta(md, "/grctlext/Delay", 10) * 10;
                int disposal = Meta(md, "/grctlext/Disposal", 0);
                var rect = new Rect(left * scale, top * scale, f.PixelWidth * scale, f.PixelHeight * scale);

                var dv = new DrawingVisual();
                RenderOptions.SetBitmapScalingMode(dv, BitmapScalingMode.HighQuality);
                using (var dc = dv.RenderOpen())
                {
                    dc.DrawRectangle(Brushes.Transparent, null, new Rect(0, 0, w, h));
                    if (baseImg != null) dc.DrawImage(baseImg, new Rect(0, 0, w, h));
                    dc.DrawImage(f, rect);
                }
                var rtb = new RenderTargetBitmap(w, h, 96, 96, PixelFormats.Pbgra32);
                rtb.Render(dv);
                rtb.Freeze();
                frames.Add(rtb);
                delays.Add(TimeSpan.FromMilliseconds(delay < 20 ? 100 : delay));

                if (disposal == 2) baseImg = ClearRect(rtb, rect);   // effacer la zone
                else if (disposal == 3) { /* revenir à l'image précédente : baseImg inchangé */ }
                else baseImg = rtb;
            }
        }

        static BitmapSource ClearRect(BitmapSource src, Rect r)
        {
            var wb = new WriteableBitmap(src);
            int x0 = Math.Max(0, (int)Math.Floor(r.X)), y0 = Math.Max(0, (int)Math.Floor(r.Y));
            int x1 = Math.Min(wb.PixelWidth, (int)Math.Ceiling(r.Right)), y1 = Math.Min(wb.PixelHeight, (int)Math.Ceiling(r.Bottom));
            if (x1 > x0 && y1 > y0)
            {
                var zeros = new byte[(x1 - x0) * 4 * (y1 - y0)];
                wb.WritePixels(new Int32Rect(x0, y0, x1 - x0, y1 - y0), zeros, (x1 - x0) * 4, 0);
            }
            wb.Freeze();
            return wb;
        }

        static int Meta(ImageMetadata m, string query, int def)
        {
            var bm = m as BitmapMetadata;
            if (bm == null) return def;
            try
            {
                object v = bm.GetQuery(query);
                if (v == null) return def;
                return Convert.ToInt32(v);
            }
            catch { return def; }
        }
    }
}
