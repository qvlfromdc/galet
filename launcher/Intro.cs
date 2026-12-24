using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace Galet
{
    /// <summary>
    /// Animation d'ouverture en caractères (ASCII) : l'image du fond d'écran est dessinée avec des lettres sur du noir.
    /// La partie la plus lumineuse apparaît d'abord en scintillant, un brouillard de caractères dérive au fond,
    /// puis le reste de l'image se révèle depuis le sujet vers les bords.
    /// </summary>
    class AsciiIntro
    {
        public const double Duration = 5.4;      // + 0,6 s de fondu = 6 s en tout
        const string Ramp = " .'`:,;-~=+*xoX#%@";
        readonly int w, h, cols, rows, cw, ch;
        readonly byte[][] atlas;                 // un masque alpha par caractère de la rampe
        readonly double[] lum, delay, dist, phase;
        double[] level, alphaBase;               // densité de lettre et opacité de chaque case
        readonly byte[] r, g, b;
        readonly bool[] subject;
        readonly int[] pixels;
        readonly Random rnd = new Random(7);
        readonly int[] shimmer;                  // décalage de caractère qui scintille
        double tint;                             // part de la couleur posée derrière chaque lettre (0 : noir)
        bool[] bgCell;                           // case du fond détouré : rien n'y est dessiné
        public Color BackColor = Colors.Black;               // couleur du fond de l'animation
        int Back { get { return unchecked((int)0xFF000000) | (BackColor.R << 16) | (BackColor.G << 8) | BackColor.B; } }

        /// <summary>Mélange une couleur sur le fond de l'animation (a de 0 à 255).</summary>
        int Over(int cr, int cg, int cb, int a)
        {
            int r0 = BackColor.R, g0 = BackColor.G, b0 = BackColor.B;
            return unchecked((int)0xFF000000) | ((r0 + (cr - r0) * a / 255) << 16) | ((g0 + (cg - g0) * a / 255) << 8) | (b0 + (cb - b0) * a / 255);
        }
        public readonly WriteableBitmap Bitmap;

        /// <param name="w">largeur en pixels réels</param><param name="h">hauteur en pixels réels</param>
        public AsciiIntro(int w, int h, double dpi, BitmapSource source)
        {
            this.w = w; this.h = h;
            ch = Math.Max(7, (int)Math.Round(8.5 * dpi)); // petites lettres : beaucoup de cases, donc beaucoup de détails
            cw = Math.Max(4, (int)Math.Round(ch * 0.58));
            cols = w / cw; rows = h / ch;
            Bitmap = new WriteableBitmap(w, h, 96, 96, PixelFormats.Pbgra32, null);
            BuildCaption(dpi);
            pixels = new int[w * h];

            // Atlas : chaque caractère rendu une fois en blanc, on garde son alpha.
            atlas = new byte[Ramp.Length][];
            var face = new Typeface(new FontFamily("Consolas, Cascadia Mono, Courier New"), FontStyles.Normal, FontWeights.SemiBold, FontStretches.Normal);
            for (int i = 0; i < Ramp.Length; i++)
            {
                var dv = new DrawingVisual();
                using (var dc = dv.RenderOpen())
                {
                    var ft = new FormattedText(Ramp[i].ToString(), System.Globalization.CultureInfo.InvariantCulture, FlowDirection.LeftToRight, face, ch * 0.92, Brushes.White, 1.0);
                    dc.DrawText(ft, new Point((cw - ft.Width) / 2, (ch - ft.Height) / 2));
                }
                var rtb = new RenderTargetBitmap(cw, ch, 96, 96, PixelFormats.Pbgra32);
                rtb.Render(dv);
                var px = new byte[cw * ch * 4];
                rtb.CopyPixels(px, cw * 4, 0);
                atlas[i] = new byte[cw * ch];
                for (int p = 0; p < cw * ch; p++) atlas[i][p] = px[p * 4 + 3];
            }

            // Image source réduite à une case par caractère (couleur moyenne de chaque case).
            int n = cols * rows;
            lum = new double[n]; delay = new double[n]; dist = new double[n]; phase = new double[n];
            r = new byte[n]; g = new byte[n]; b = new byte[n]; subject = new bool[n]; shimmer = new int[n];
            var small = new RenderTargetBitmap(cols, rows, 96, 96, PixelFormats.Pbgra32);
            var sv = new DrawingVisual();
            byte er = 0, eg = 0, eb = 0;             // couleur du bord de l'image (son fond)
            using (var dc = sv.RenderOpen())
            {
                dc.DrawRectangle(Brushes.Black, null, new Rect(0, 0, cols, rows));
                if (source != null)
                {
                    // L'image entière tient dans l'écran (rien n'est coupé), avec une petite marge ; autour, la couleur de son fond.
                    double sw = source.PixelWidth, sh = source.PixelHeight;
                    double hImg = h - band;              // une bande est réservée en haut pour le texte
                    double s = Math.Min((double)w / sw, hImg / sh) * 0.94;
                    double dw = sw * s / cw, dh = sh * s / ch;
                    var avg = new RenderTargetBitmap(1, 1, 96, 96, PixelFormats.Pbgra32);
                    var av = new DrawingVisual();
                    RenderOptions.SetBitmapScalingMode(av, BitmapScalingMode.HighQuality);
                    // Couleur du bord haut de l'image (le fond), pas la moyenne : le sujet ne doit pas déborder sur les côtés.
                    var edge = new CroppedBitmap(source, new Int32Rect(0, 0, source.PixelWidth, Math.Max(1, source.PixelHeight / 25)));
                    using (var adc = av.RenderOpen()) adc.DrawImage(edge, new Rect(0, 0, 1, 1));
                    avg.Render(av);
                    var ap = new byte[4];
                    avg.CopyPixels(ap, 4, 0);
                    er = ap[2]; eg = ap[1]; eb = ap[0];
                    BackColor = Color.FromRgb(er, eg, eb); // le fond de l'animation reprend celui de l'image

                    // Recadrage centré sur le sujet (ce qui s'écarte de la couleur du fond), pas sur le milieu de l'image.
                    const int P = 48;
                    var probe = new RenderTargetBitmap(P, P, 96, 96, PixelFormats.Pbgra32);
                    var pv = new DrawingVisual();
                    RenderOptions.SetBitmapScalingMode(pv, BitmapScalingMode.HighQuality);
                    using (var pdc = pv.RenderOpen()) pdc.DrawImage(source, new Rect(0, 0, P, P));
                    probe.Render(pv);
                    var pp = new byte[P * P * 4];
                    probe.CopyPixels(pp, P * 4, 0);
                    double fx = 0, fy = 0, fw = 0;
                    for (int i = 0; i < P * P; i++)
                    {
                        double d = Math.Abs(pp[i * 4 + 2] - er) + Math.Abs(pp[i * 4 + 1] - eg) + Math.Abs(pp[i * 4] - eb);
                        double wgt = d * d;
                        fx += (i % P + 0.5) / P * wgt; fy += (i / P + 0.5) / P * wgt; fw += wgt;
                    }
                    if (fw > 0) { fx /= fw; fy /= fw; } else { fx = fy = 0.5; }
                    double ox = dw <= cols ? (cols - dw) / 2 : Math.Max(cols - dw, Math.Min(0, cols / 2.0 - fx * dw));
                    double oy = dh <= hImg / ch ? rows - dh :      // posée sur le bas de l'écran : le sujet ne flotte pas
                                      Math.Max(rows - dh, Math.Min(0, rows / 2.0 - fy * dh));

                    dc.DrawRectangle(new SolidColorBrush(Color.FromRgb(ap[2], ap[1], ap[0])), null, new Rect(0, 0, cols, rows));
                    RenderOptions.SetBitmapScalingMode(sv, BitmapScalingMode.HighQuality);
                    dc.DrawImage(source, new Rect(ox, oy, dw, dh));
                }
            }
            small.Render(sv);
            var sp = new byte[n * 4];
            small.CopyPixels(sp, cols * 4, 0);

            // Détourage : le fond (couleur du bord de l'image) est retiré, seul le sujet est dessiné.
            // Remplissage depuis les bords, case par case : les parties claires à l'intérieur du sujet restent.
            bgCell = new bool[n];
            if (source != null)
            {
                Func<int, int> dist0 = i => Math.Abs(sp[i * 4 + 2] - er) + Math.Abs(sp[i * 4 + 1] - eg) + Math.Abs(sp[i * 4] - eb);
                var border = new List<int>();
                for (int x = 0; x < cols; x++) { border.Add(x); border.Add((rows - 1) * cols + x); }
                for (int y = 0; y < rows; y++) { border.Add(y * cols); border.Add(y * cols + cols - 1); }
                var bd = border.Select(dist0).OrderBy(v => v).ToArray();
                int limit = Math.Max(45, Math.Min(110, (int)(bd[(int)(bd.Length * 0.9)] * 1.25)));
                // Même teinte que le fond (pas seulement même clarté) : les gris du sujet ne sont pas pris pour du bleu.
                Func<int, bool> like = i => dist0(i) <= limit
                    && Math.Abs((sp[i * 4] - sp[i * 4 + 2]) - (eb - er)) < 34 && Math.Abs((sp[i * 4 + 1] - sp[i * 4 + 2]) - (eg - er)) < 34;
                var stack = new Stack<int>();
                foreach (var i in border) if (like(i) && !bgCell[i]) { bgCell[i] = true; stack.Push(i); }
                while (stack.Count > 0)
                {
                    int i = stack.Pop(), x = i % cols, y = i / cols;
                    foreach (var j in new[] { x > 0 ? i - 1 : -1, x < cols - 1 ? i + 1 : -1, y > 0 ? i - cols : -1, y < rows - 1 ? i + cols : -1 })
                        if (j >= 0 && !bgCell[j] && like(j)) { bgCell[j] = true; stack.Push(j); }
                }
                // Débris isolés (grains clairs du fond) : on ne garde que la grande forme du sujet.
                var comp = new int[n];
                int label = 0, bestLabel = 0, bestSize = 0;
                for (int s0 = 0; s0 < n; s0++)
                {
                    if (bgCell[s0] || comp[s0] != 0) continue;
                    label++;
                    int size = 0;
                    var st = new Stack<int>();
                    st.Push(s0); comp[s0] = label;
                    while (st.Count > 0)
                    {
                        int i = st.Pop(), x = i % cols, y = i / cols; size++;
                        foreach (var j in new[] { x > 0 ? i - 1 : -1, x < cols - 1 ? i + 1 : -1, y > 0 ? i - cols : -1, y < rows - 1 ? i + cols : -1 })
                            if (j >= 0 && !bgCell[j] && comp[j] == 0) { comp[j] = label; st.Push(j); }
                    }
                    if (size > bestSize) { bestSize = size; bestLabel = label; }
                }
                if (bestSize > 0) for (int i = 0; i < n; i++) if (!bgCell[i] && comp[i] != bestLabel) bgCell[i] = true;
                // Rien de détouré (fond trop proche du sujet) : on garde l'image entière.
                if (bgCell.Count(v => v) > n * 0.9) bgCell = new bool[n];
            }

            // Le texte se place juste au-dessus du haut du sujet , pas en haut de l'écran.
            int topRow = -1;
            for (int i = 0; i < n && topRow < 0; i++) if (!bgCell[i] && source != null) topRow = i / cols;
            if (topRow < 0) topRow = rows - (int)((h - band) / (double)ch);
            capY = Math.Max(8, topRow * ch - capH - (int)(capH * 1.1));
            subjTop = topRow;
            subjBottom = rows - 1;
            for (int i = n - 1; i >= 0; i--) if (!bgCell[i]) { subjBottom = i / cols; break; }

            // Niveaux automatiques : un fond très sombre garde des lettres lisibles.
            var raw = new double[n];
            for (int i = 0; i < n; i++) raw[i] = (0.2126 * sp[i * 4 + 2] + 0.7152 * sp[i * 4 + 1] + 0.0722 * sp[i * 4]) / 255.0;
            var fg = Enumerable.Range(0, n).Where(i => !bgCell[i]).Select(i => raw[i]).ToArray();
            var sorted = (fg.Length > 0 ? fg : raw).OrderBy(x => x).ToArray();
            int sn = sorted.Length;
            double hi = Math.Max(0.08, sorted[(int)(sn * 0.995)]);
            double subjectCut = Math.Max(0.30, sorted[(int)(sn * 0.93)] / hi);

            // Fond clair (sujet sombre, comme une silhouette sur du rouge) : on inverse, le sujet devient lumineux.
            // Le sujet, c'est ce qui s'écarte le plus de la couleur du fond : s'il est plus sombre que le fond, on inverse.
            double median = sorted[sn / 2] / hi;
            double edgeLum = (0.2126 * er + 0.7152 * eg + 0.0722 * eb) / 255.0 / hi;
            var far = Enumerable.Range(0, n).Where(i => !bgCell[i]).DefaultIfEmpty(0).OrderByDescending(i => Math.Abs(sp[i * 4 + 2] - er) + Math.Abs(sp[i * 4 + 1] - eg) + Math.Abs(sp[i * 4] - eb)).Take(Math.Max(1, n / 6)).ToArray();
            double subjLum = far.Average(i => Math.Min(1, raw[i] / hi));
            bool silhouette = edgeLum > 0.3 && subjLum < edgeLum - 0.08;
            tint = edgeLum > 0.3 ? 0.34 : 0.1;
            if (bgCell.Any(v => v) && (er + eg + eb) > 90) tint = 0.7; // fond coloré : la case prend surtout la couleur du sujet, pour qu'il ressorte // image claire : la couleur remplit aussi la case, pour garder les nuances
            if (silhouette) median = Math.Max(median, edgeLum);
            var ink = new double[n];
            if (silhouette)
            {
                for (int i = 0; i < n; i++) ink[i] = Clamp((median - Math.Min(1, raw[i] / hi)) / Math.Max(0.1, median) * 1.35);
                var si = ink.OrderBy(x => x).ToArray();
                subjectCut = Math.Max(0.35, si[(int)(n * 0.90)]);
            }
            level = new double[n]; alphaBase = new double[n];

            double cx = 0, cy = 0, cwt = 0;
            for (int i = 0; i < n; i++)
            {
                double l = Math.Min(1, raw[i] / hi);
                lum[i] = Math.Pow(l, 0.75);
                double m = Math.Max(sp[i * 4 + 2], Math.Max(sp[i * 4 + 1], sp[i * 4]));
                double boost = m > 0 ? (90 + 165 * lum[i]) / m : 0; // couleur d'origine, éclaircie selon la lumière
                r[i] = (byte)Math.Min(255, sp[i * 4 + 2] * boost);
                g[i] = (byte)Math.Min(255, sp[i * 4 + 1] * boost);
                b[i] = (byte)Math.Min(255, sp[i * 4] * boost);
                double weight;
                if (silhouette && ink[i] > 0.06)
                {
                    // Le sujet en lettres claires, à peine chaudes ; ses traînées floues en lettres plus légères.
                    double k = ink[i];
                    level[i] = Math.Pow(k, 0.8);
                    alphaBase[i] = 0.3 + 0.7 * k;
                    r[i] = (byte)(170 + 85 * k); g[i] = (byte)(150 + 80 * k); b[i] = (byte)(140 + 75 * k);
                    subject[i] = k >= subjectCut;
                    weight = k;
                }
                else if (silhouette)
                {
                    // Le fond coloré, plus aéré et plus discret que le sujet.
                    level[i] = lum[i] * 0.78;
                    alphaBase[i] = 0.5 + 0.45 * lum[i];
                    subject[i] = false;
                    weight = 0;
                }
                else if (edgeLum > 0.3)
                {
                    // Image claire et colorée (peinture, illustration) : vraies couleurs, lettres bien opaques.
                    level[i] = 0.25 + 0.75 * lum[i];
                    alphaBase[i] = 0.62 + 0.38 * lum[i];
                    double mm = Math.Max(sp[i * 4 + 2], Math.Max(sp[i * 4 + 1], sp[i * 4]));
                    double k = mm > 0 ? Math.Max(1.0, (120 + 120 * lum[i]) / mm) : 0;
                    r[i] = (byte)Math.Min(255, sp[i * 4 + 2] * k); g[i] = (byte)Math.Min(255, sp[i * 4 + 1] * k); b[i] = (byte)Math.Min(255, sp[i * 4] * k);
                    subject[i] = l >= subjectCut;
                    weight = l;
                }
                else
                {
                    level[i] = lum[i];
                    alphaBase[i] = 0.35 + 0.65 * lum[i];
                    subject[i] = l >= subjectCut;
                    weight = l;
                }
                if (subject[i]) { int x = i % cols, y = i / cols; cx += x * weight; cy += y * weight; cwt += weight; }
                phase[i] = rnd.NextDouble() * Math.PI * 2;
            }
            if (cwt > 0) { cx /= cwt; cy /= cwt; } else { cx = cols / 2.0; cy = rows / 2.0; }

            // Distance au sujet (cases ≈ 2 fois plus hautes que larges), bord irrégulier.
            double maxD = 0;
            for (int i = 0; i < n; i++)
            {
                double dx = (i % cols - cx) * cw, dy = (i / cols - cy) * ch;
                dist[i] = Math.Sqrt(dx * dx + dy * dy);
                maxD = Math.Max(maxD, dist[i]);
            }
            for (int i = 0; i < n; i++)
            {
                double x = i % cols, y = i / cols;
                double wobble = 0.06 * Math.Sin(x * 0.23 + y * 0.11) + 0.05 * Math.Sin(y * 0.31 - x * 0.07) + 0.05 * rnd.NextDouble();
                dist[i] = dist[i] / Math.Max(1, maxD) + wobble;
                delay[i] = subject[i] ? Math.Min(1, dist[i] * 2.2 + rnd.NextDouble() * 0.45) : 0;
            }
        }

        // ------------------------------------------------------------------ Texte au-dessus du sujet

        public const string Caption = "GALET";
        const double RiseStart = 0.4, RiseTime = 2.8;          // montée du sujet depuis le sol
        const double CaptionStart = 2.6, CaptionStep = 0.07; // début de la frappe, délai entre deux lettres
        int band;                                            // hauteur réservée en bas pour le texte (pixels)
        int subjTop, subjBottom;                             // première et dernière ligne du sujet
        byte[] captionMask;
        int capW, capH, capX, capY;
        double capCharW;

        /// <summary>Prépare le texte une fois : un masque alpha, centré au-dessus du sujet.</summary>
        void BuildCaption(double dpi)
        {
            double size = Math.Max(14, Math.Round(h * 0.034));
            band = (int)Math.Round(size * 3.0);
            var face = new Typeface(new FontFamily("Consolas, Cascadia Mono, Courier New"), FontStyles.Normal, FontWeights.SemiBold, FontStretches.Normal);
            // Lettres espacées : un espace fin entre chaque caractère.
            var ft = new FormattedText(Caption, System.Globalization.CultureInfo.InvariantCulture, FlowDirection.LeftToRight, face, size, Brushes.White, 1.0);
            double spacing = size * 0.35;
            capCharW = ft.WidthIncludingTrailingWhitespace / Caption.Length + spacing;
            capW = (int)Math.Ceiling(capCharW * Caption.Length);
            capH = (int)Math.Ceiling(ft.Height);
            var dv = new DrawingVisual();
            using (var dc = dv.RenderOpen())
            {
                for (int k = 0; k < Caption.Length; k++)
                {
                    var one = new FormattedText(Caption[k].ToString(), System.Globalization.CultureInfo.InvariantCulture, FlowDirection.LeftToRight, face, size, Brushes.White, 1.0);
                    dc.DrawText(one, new Point(k * capCharW + spacing / 2, 0));
                }
            }
            var rtb = new RenderTargetBitmap(Math.Max(1, capW), Math.Max(1, capH), 96, 96, PixelFormats.Pbgra32);
            rtb.Render(dv);
            var px = new byte[capW * capH * 4];
            rtb.CopyPixels(px, capW * 4, 0);
            captionMask = new byte[capW * capH];
            for (int p = 0; p < captionMask.Length; p++) captionMask[p] = px[p * 4 + 3];
            capX = Math.Max(0, (w - capW) / 2);
            capY = Math.Max(8, band / 2 - capH / 2); // provisoire, recalé au-dessus du sujet
        }

        /// <summary>Le texte se tape lettre par lettre une fois le sujet apparu ; chaque lettre grésille en arrivant.</summary>
        void DrawCaption(double t)
        {
            if (captionMask == null || t < CaptionStart) return;
            // Fondu doux en montant légèrement, toutes les lettres ensemble.
            double a = Smooth((t - CaptionStart) / 0.8) * 0.95;
            int dy = (int)Math.Round((1 - Smooth((t - CaptionStart) / 0.9)) * capH * 0.7);
            int ia = (int)(a * 256);
            for (int y = 0; y < capH; y++)
            {
                int py = capY + dy + y;
                if (py < 0 || py >= h) continue;
                for (int x = 0; x < capW && capX + x < w; x++)
                {
                    int m = captionMask[y * capW + x] * ia >> 8;
                    if (m == 0) continue;
                    pixels[py * w + capX + x] = Over(248, 246, 240, m);
                }
            }
        }

        static double Clamp(double v) { return v < 0 ? 0 : v > 1 ? 1 : v; }
        static double Smooth(double v) { v = Clamp(v); return v * v * (3 - 2 * v); }

        /// <summary>Dessine l'image à l'instant <paramref name="t"/> (secondes depuis l'ouverture).</summary>
        public void Render(double t)
        {
            Array.Clear(pixels, 0, pixels.Length);
            int back = Back;
            for (int k = 0; k < pixels.Length; k++) pixels[k] = back;

            // Le scintillement change quelques lettres à chaque image.
            // (Plus de lettres qui changent toutes seules : l'image reste stable, seul le mouvement compte.)

            double front = (t - 2.0) / 2.0;            // vague de révélation du reste de l'image
            for (int y = 0; y < rows; y++)
                for (int x = 0; x < cols; x++)
                {
                    int i = y * cols + x;
                    if (bgCell[i]) continue; // fond retiré : noir
                    // Sortie du sol : une ligne monte du bas du sujet jusqu'en haut ; sous elle tout est dessiné,
                    // sur elle les lettres arrivent plus pâles et grésillent un instant.
                    double p = Clamp((t - RiseStart) / RiseTime);
                    double eased = 1 - Math.Pow(1 - p, 3);                 // rapide au départ, ralentit en arrivant
                    double rise = subjBottom + 1 - eased * (subjBottom - subjTop + 7);
                    double vis = Smooth((y - rise) / 5.0);                // bord doux sur cinq lignes, sans clignotement

                    double fog = 0; // version minimaliste : pas de brouillard de lettres

                    int ci; byte cr, cg, cb; double alpha;
                    double l = level[i] * vis;
                    if (l >= fog && vis > 0.01)
                    {
                        ci = (int)Math.Round(level[i] * (Ramp.Length - 1)) + shimmer[i];
                        ci = Math.Max(level[i] > 0.04 ? 1 : 0, Math.Min(Ramp.Length - 1, ci));
                        cr = r[i]; cg = g[i]; cb = b[i];
                        alpha = vis * alphaBase[i];
                        if (level[i] < 0.06) { ci = Math.Max(ci, 1); alpha = vis * 0.18; cr = cg = cb = 120; } // le noir garde un grain de points
                    }
                    else if (fog > 0.02)
                    {
                        ci = fog > 0.12 ? 4 : fog > 0.06 ? 2 : 1;
                        cr = cg = cb = 150; alpha = fog;
                    }
                    else continue;
                    if (ci <= 0 || alpha <= 0.01) continue;
                    Blit(x * cw, y * ch, atlas[ci], cr, cg, cb, alpha, l >= fog ? tint : 0);
                }

            DrawCaption(t);
            Bitmap.WritePixels(new Int32Rect(0, 0, w, h), pixels, w * 4, 0);
        }

        void Blit(int ox, int oy, byte[] mask, byte cr, byte cg, byte cb, double alpha, double bg)
        {
            int ia = (int)(alpha * 256);
            int ba = (int)(alpha * bg * 255); // fond teinté de la case, sous la lettre
            for (int yy = 0; yy < ch; yy++)
            {
                int row = (oy + yy) * w + ox, mrow = yy * cw;
                for (int xx = 0; xx < cw; xx++)
                {
                    int a = mask[mrow + xx] * ia >> 8;
                    a = ba + (255 - ba) * a / 255;
                    if (a == 0) continue;
                    // fond noir opaque : la couleur est simplement atténuée par l'alpha
                    pixels[row + xx] = Over(cr, cg, cb, a);
                }
            }
        }

        // ================================================================== Image de départ

        /// <summary>Le fond d'écran actuel (pour un fond animé, son image fixe), sinon le logo Galet en grand.</summary>
        public static BitmapSource Source(string chosen = null)
        {
            try
            {
                // Image choisie dans les réglages, sinon une image posée dans « intro » à côté de Galet, sinon le fond d'écran.
                string file = chosen != null && File.Exists(chosen) ? chosen : null;
                string dir = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "intro");
                if (file == null && Directory.Exists(dir))
                    file = Directory.GetFiles(dir).Where(f => new[] { ".png", ".jpg", ".jpeg", ".bmp", ".webp" }.Contains(Path.GetExtension(f).ToLowerInvariant()))
                                 .OrderBy(f => f).FirstOrDefault();
                if (file == null) file = Accent.WallpaperFile();
                if (file != null && File.Exists(file))
                {
                    using (var fs = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                    {
                        var bi = new BitmapImage();
                        bi.BeginInit();
                        bi.CacheOption = BitmapCacheOption.OnLoad;
                        bi.StreamSource = fs;
                        bi.DecodePixelWidth = 640;
                        bi.EndInit();
                        bi.Freeze();
                        return bi;
                    }
                }
            }
            catch { }
            // Logo : anneau lumineux centré sur du noir.
            var dv = new DrawingVisual();
            using (var dc = dv.RenderOpen())
            {
                dc.DrawRectangle(Brushes.Black, null, new Rect(0, 0, 640, 360));
                dc.DrawImage(LauncherWindow.Logo(200), new Rect(220, 80, 200, 200));
            }
            var rtb = new RenderTargetBitmap(640, 360, 96, 96, PixelFormats.Pbgra32);
            rtb.Render(dv);
            rtb.Freeze();
            return rtb;
        }

        /// <summary>Enregistre des images de l'animation (vérification sans rien afficher).</summary>
        public static void CaptureFrames(string folder, int w, int h)
        {
            Directory.CreateDirectory(folder);
            var intro = new AsciiIntro(w, h, 1.0, Source());
            for (double t = 0; t <= Duration + 0.01; t += 0.6)
            {
                intro.Render(t);
                var enc = new PngBitmapEncoder();
                enc.Frames.Add(BitmapFrame.Create(intro.Bitmap));
                using (var fs = File.Create(Path.Combine(folder, string.Format("intro-{0:00.0}s.png", t).Replace(',', '.'))))
                    enc.Save(fs);
            }
        }
    }

    partial class LauncherWindow
    {
        void RefreshIntroNote()
        {
            string dir = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "intro");
            bool own = !string.IsNullOrEmpty(cfg.IntroImage) && File.Exists(cfg.IntroImage);
            bool folder = !own && Directory.Exists(dir) && Directory.GetFiles(dir).Length > 0;
            El<TextBlock>("IntroNote").Text = IsIntroVideo(cfg.IntroImage) ? Path.GetFileName(cfg.IntroImage) + ". Un clic la passe."
                : own ? Path.GetFileName(cfg.IntroImage) + " dessinée en caractères. Un clic la passe."
                : folder ? "Ton image dessinée en caractères. Un clic la passe."
                : "Ton fond d'écran dessiné en caractères. Un clic la passe.";
        }

        const double VideoSeconds = 6; // durée de l'ouverture en vidéo, fondu compris

        /// <summary>La vidéo d'ouverture : celle choisie, sinon celle livrée avec l'appli. Null si une image a été choisie.</summary>
        string OpeningVideo()
        {
            string own = cfg.IntroImage;
            if (IsIntroVideo(own)) return own;
            if (!string.IsNullOrEmpty(own) && File.Exists(own)) return null;
            string ours = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "intro", "ouverture.mp4");
            return File.Exists(ours) ? ours : null;
        }

        static bool IsIntroVideo(string file)
        {
            return !string.IsNullOrEmpty(file) && File.Exists(file)
                && new[] { ".mp4", ".m4v", ".mov", ".wmv" }.Contains(Path.GetExtension(file).ToLowerInvariant());
        }

        /// <summary>Joue une vidéo en guise d'animation d'ouverture. Un clic ou une touche la passe ; si elle est illisible, on ouvre sans attendre.</summary>
        void PlayIntroVideo(Grid host, string file, Action done)
        {
            var layer = new Grid { Background = Brushes.Black, Cursor = Cursors.Hand, ClipToBounds = true };
            var video = new MediaElement
            {
                LoadedBehavior = MediaState.Manual, UnloadedBehavior = MediaState.Manual, Stretch = Stretch.UniformToFill,
                HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, Opacity = 0,
                IsMuted = !cfg.UiSounds, Volume = cfg.SoundVolume
            };
            layer.Children.Add(video);

            // Nom de l'appli : les lettres arrivent une à une sous le galet, d'abord floues puis nettes.
            double size = Math.Max(30, Math.Min(96, host.ActualHeight * 0.092));
            var letters = new StackPanel
            {
                Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Top,
                Margin = new Thickness(0, host.ActualHeight * 0.725, 0, 0), IsHitTestVisible = false
            };
            foreach (char l in "Galet")
                letters.Children.Add(new TextBlock
                {
                    Text = l.ToString(), Foreground = new SolidColorBrush(Color.FromRgb(0xEC, 0xEB, 0xE8)), Opacity = 0, FontSize = size,
                    FontFamily = new FontFamily("Segoe UI Variable Display, Segoe UI"), FontWeight = FontWeights.SemiBold,
                    RenderTransform = new TranslateTransform(0, size * .38), Effect = new System.Windows.Media.Effects.BlurEffect { Radius = size * .22 }
                });
            layer.Children.Add(letters);
            Grid.SetColumnSpan(layer, 2);
            host.Children.Add(layer);

            bool finishing = false, playing = false;
            var started = DateTime.UtcNow;
            var watch = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(50) };
            KeyEventHandler key = null;
            Action finish = () =>
            {
                if (finishing) return;
                finishing = true;
                watch.Stop();
                PreviewKeyDown -= key;
                double volume = video.Volume;
                var fade = new DoubleAnimation(1, 0, new Duration(TimeSpan.FromMilliseconds(600))) { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseInOut } };
                fade.Completed += delegate { video.Stop(); video.Close(); host.Children.Remove(layer); };
                layer.BeginAnimation(UIElement.OpacityProperty, fade);
                var push = new ScaleTransform(1, 1); // on traverse l'image pour arriver dans l'appli
                layer.RenderTransformOrigin = new Point(.5, .45); layer.RenderTransform = push;
                var grow = new DoubleAnimation(1, 1.09, new Duration(TimeSpan.FromMilliseconds(600))) { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseIn } };
                push.BeginAnimation(ScaleTransform.ScaleXProperty, grow); push.BeginAnimation(ScaleTransform.ScaleYProperty, grow);
                video.BeginAnimation(MediaElement.VolumeProperty, new DoubleAnimation(volume, 0, new Duration(TimeSpan.FromMilliseconds(500)))); // le son s'éteint avec l'image
                done();
            };
            video.MediaOpened += delegate
            {
                playing = true;
                Log.Write("Vidéo d'ouverture : " + video.NaturalVideoWidth + "×" + video.NaturalVideoHeight);
                video.BeginAnimation(UIElement.OpacityProperty, new DoubleAnimation(0, 1, new Duration(TimeSpan.FromMilliseconds(350))));
                var ease = new QuinticEase { EasingMode = EasingMode.EaseOut };
                for (int i = 0; i < letters.Children.Count; i++)
                {
                    var l = (TextBlock)letters.Children[i];
                    var wait = TimeSpan.FromMilliseconds(3350 + i * 85); // la lumière vient de traverser le galet
                    var take = new Duration(TimeSpan.FromMilliseconds(1100));
                    l.BeginAnimation(UIElement.OpacityProperty, new DoubleAnimation(0, 1, take) { BeginTime = wait, EasingFunction = ease });
                    l.RenderTransform.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(size * .38, 0, take) { BeginTime = wait, EasingFunction = ease });
                    var clear = new DoubleAnimation(size * .22, 0, take) { BeginTime = wait, EasingFunction = ease };
                    clear.Completed += delegate { l.Effect = null; }; // texte parfaitement net une fois posé
                    l.Effect.BeginAnimation(System.Windows.Media.Effects.BlurEffect.RadiusProperty, clear);
                }
            };
            video.MediaFailed += (s, e) => { Log.Write("Vidéo d'ouverture illisible : " + e.ErrorException.Message); finish(); };
            video.MediaEnded += delegate { finish(); };
            watch.Tick += delegate
            {
                // Le fondu commence juste avant la dernière image ; une vidéo qui ne démarre pas ne bloque jamais le lanceur.
                if (!playing) { if ((DateTime.UtcNow - started).TotalSeconds > 6) finish(); }
                else if (video.Position.TotalSeconds >= VideoSeconds - 0.6 || (video.NaturalDuration.HasTimeSpan && video.Position.TotalSeconds >= video.NaturalDuration.TimeSpan.TotalSeconds - 0.6)) finish();
            };
            layer.MouseLeftButtonDown += delegate { finish(); };
            layer.IsVisibleChanged += delegate { if (!layer.IsVisible) finish(); }; // fenêtre fermée ou cachée : plus de son
            key = delegate { finish(); };
            PreviewKeyDown += key;
            video.Source = new Uri(file);
            video.Play();
            watch.Start();
        }

        /// <summary>Joue l'animation par-dessus le lanceur, puis s'efface. Un clic ou une touche la passe.</summary>
        void PlayIntro(Action done)
        {
            var host = ui as Grid;
            if (host == null) { done(); return; }
            string opening = OpeningVideo();
            if (opening != null) { PlayIntroVideo(host, opening, done); return; }
            var dpi = VisualTreeHelper.GetDpi(this);
            int pw = Math.Max(200, (int)(host.ActualWidth * dpi.DpiScaleX)), ph = Math.Max(200, (int)(host.ActualHeight * dpi.DpiScaleY));
            AsciiIntro intro;
            try { intro = new AsciiIntro(pw, ph, dpi.DpiScaleX, AsciiIntro.Source(cfg.IntroImage)); }
            catch (Exception ex) { Log.Write("Animation d'ouverture : " + ex.Message); done(); return; }

            var img = new Image { Source = intro.Bitmap, Stretch = Stretch.Fill };
            RenderOptions.SetBitmapScalingMode(img, BitmapScalingMode.NearestNeighbor);
            var layer = new Grid { Background = new SolidColorBrush(intro.BackColor), Cursor = Cursors.Hand };
            layer.Children.Add(img);
            Grid.SetColumnSpan(layer, 2);
            host.Children.Add(layer);

            var start = DateTime.UtcNow;
            bool finishing = false;
            EventHandler frame = null;
            KeyEventHandler key = null;
            Action finish = () =>
            {
                if (finishing) return;
                finishing = true;
                PreviewKeyDown -= key; // plus besoin d'écouter le clavier une fois l'animation finie
                var fade = new DoubleAnimation(1, 0, new Duration(TimeSpan.FromMilliseconds(600))) { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseInOut } };
                fade.Completed += delegate
                {
                    CompositionTarget.Rendering -= frame;
                    host.Children.Remove(layer);
                };
                layer.BeginAnimation(UIElement.OpacityProperty, fade);
                done();
            };
            double lastDraw = -1;
            frame = delegate
            {
                double t = (DateTime.UtcNow - start).TotalSeconds;
                if (t - lastDraw >= 1 / 60.0) { intro.Render(t); lastDraw = t; } // 60 images/s : mouvement fluide
                if (t >= AsciiIntro.Duration) finish();
            };
            CompositionTarget.Rendering += frame;
            layer.MouseLeftButtonDown += delegate { finish(); };
            key = delegate { finish(); };
            PreviewKeyDown += key;
        }
    }
}
