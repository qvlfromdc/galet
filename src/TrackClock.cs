using System;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Galet
{
    /// <summary>
    /// Où en est le morceau. Les lecteurs annoncent leur position rarement, parfois en retard, parfois celle du morceau d'avant :
    /// on tient donc notre propre horloge, et on ne se recale que sur une annonce nouvelle et plausible.
    /// </summary>
    class TrackClock
    {
        string key; bool playing, known;
        double at; DateTime read;
        double saidAt = -1; DateTime saidTime, freshTime = DateTime.MinValue, hold = DateTime.MinValue;

        /// <summary>Durée du morceau (0 : inconnue, la barre ne s'affiche pas).</summary>
        public double Length { get; private set; }

        public double Now(DateTime now)
        {
            double p = at + (playing ? Math.Max(0, (now - read).TotalSeconds) : 0);
            return Math.Max(0, Length > 0 ? Math.Min(Length, p) : p);
        }

        /// <summary>Annonce lue chez le lecteur : morceau, position, moment de l'annonce, durée.</summary>
        public void Read(string track, bool plays, double position, DateTime time, double length, DateTime now)
        {
            if (length <= 0 || double.IsNaN(length)) { key = track; playing = plays; Length = 0; at = 0; read = now; saidAt = -1; known = true; return; }
            bool first = !known, other = first || track != key;
            bool holding = now < hold && !other;
            bool fresh = !holding && (position != saidAt || time != saidTime || length != Length && Length > 0);

            double mine = Now(now);
            // Une annonce identique qui revient alors que le morceau a avancé n'apprend rien (sauf « 0 » : morceau relancé).
            bool echo = !other && plays && position == saidAt && position > 0 && length == Length && mine > position + 3;

            if (other && !fresh && (now - freshTime).TotalSeconds > 3)
            {
                // Le titre a changé mais le lecteur annonce encore le temps de l'ancien : on part de zéro, durée inconnue en attendant.
                at = 0; read = now; Length = 0; waiting = length;
            }
            else
            {
                if (!other || !fresh) { at = mine; read = now; }
                if (fresh && !echo)
                {
                    double age = plays ? (now - time).TotalSeconds : 0;
                    if (age < 0 || age > 6 * 3600) age = 0;                  // horloge du PC changée, ou date absente
                    double p = Math.Max(0, position) + age;
                    if (p > length + 1) p = Math.Max(0, Math.Min(length, position));  // annonce trop vieille : sa position, sans extrapoler
                    at = p; read = now; Length = length; waiting = 0;
                }
                else if (waiting == 0) Length = length;
                if (Length > 0 && plays && playing && !holding && at + .01 >= Length && !fresh)
                {
                    // Arrivé au bout et le même titre joue toujours : il tourne en boucle.
                    if (endAt == DateTime.MinValue) endAt = now;
                    else if ((now - endAt).TotalSeconds > 2) { at = (now - endAt).TotalSeconds; read = now; endAt = DateTime.MinValue; }
                }
                else endAt = DateTime.MinValue;
            }
            if (fresh) freshTime = now;
            if (!holding) { saidAt = position; saidTime = time; }
            key = track; playing = plays; known = true;
        }
        double waiting; DateTime endAt = DateTime.MinValue;

        /// <summary>On vient de se déplacer dans le morceau : le lecteur met un instant à l'annoncer.</summary>
        public void Seek(double seconds, DateTime now) { at = seconds; read = now; hold = now.AddSeconds(1.6); endAt = DateTime.MinValue; }
        public void Release() { hold = DateTime.MinValue; }

        // ------------------------------------------------------------------ Pochette

        /// <summary>
        /// Spotify colle sa pochette sur un fond avec son logo dessous (300 × 300, image utile de 234 en haut au milieu).
        /// On ne garde que l'image, et seulement si l'on reconnaît ce cadre.
        /// </summary>
        public static BitmapSource Trim(BitmapSource src)
        {
            try
            {
                int n = src.PixelWidth;
                if (n < 100 || Math.Abs(n - src.PixelHeight) > 1) return src;
                var flat = new FormatConvertedBitmap(src, PixelFormats.Bgra32, null, 0);
                int h = src.PixelHeight; var px = new byte[n * h * 4];
                flat.CopyPixels(px, n * 4, 0);
                int x0 = (int)Math.Round(n * 33 / 300.0), side = (int)Math.Round(n * 234 / 300.0), gap = Math.Max(2, n / 100);
                int o = (gap * n + gap) * 4;
                Func<int, int, bool> same = (x, y) =>
                {
                    int i = (y * n + x) * 4;
                    if (px[o + 3] < 12) return px[i + 3] < 12;
                    for (int c = 0; c < 4; c++) if (Math.Abs(px[i + c] - px[o + c]) > 10) return false;
                    return true;
                };
                for (int y = gap; y < h - gap; y += 3)
                    for (int x = gap; x < x0 - gap; x += 3) if (y < side && (!same(x, y) || !same(n - 1 - x, y))) return src;
                // Sous l'image : le même fond, avec un logo dedans.
                bool logo = false;
                for (int y = side + gap; y < h - gap; y++)
                {
                    if (!same(gap, y) || !same(n - 1 - gap, y)) return src;
                    for (int x = x0; x < n - x0 && !logo; x++) logo = !same(x, y);
                }
                if (!logo) return src;
                var cut = new CroppedBitmap(flat, new Int32Rect(x0, 0, side, side));
                cut.Freeze();
                return cut;
            }
            catch { return src; }
        }
    }
}
