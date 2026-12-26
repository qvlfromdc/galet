using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;

namespace Galet
{
    /// <summary>
    /// Magnétisme des fenêtres : pendant qu'on déplace une fenêtre, l'amener contre un bord de l'écran montre un aperçu
    /// de la place qu'elle prendra, et la relâcher l'y cale.
    ///   bord gauche / droit : moitié de l'écran ; coins : quart ; bord du haut : plein écran ; bord du bas : tiers.
    /// En haut de l'écran, une palette propose aussi des dispositions toutes faites (moitiés, tiers, deux tiers, quarts).
    /// Tant que c'est actif, l'ancrage « glisser vers un bord » de Windows est mis en pause (pour cette session seulement,
    /// sinon les deux aperçus se superposent) et remis à l'arrêt. Win + flèches continue de fonctionner comme avant.
    /// </summary>
    static class Snap
    {
        delegate void WinEventProc(IntPtr hook, uint ev, IntPtr hwnd, int idObject, int idChild, uint thread, uint time);
        [DllImport("user32.dll")] static extern IntPtr SetWinEventHook(uint min, uint max, IntPtr mod, WinEventProc proc, uint pid, uint thread, uint flags);
        [DllImport("user32.dll")] static extern bool UnhookWinEvent(IntPtr hook);
        [DllImport("user32.dll")] static extern IntPtr MonitorFromPoint(Native.POINT p, uint flags);
        [DllImport("user32.dll")] static extern short GetAsyncKeyState(int vk);
        [DllImport("user32.dll", EntryPoint = "SystemParametersInfoW")] static extern bool SpiGet(uint action, uint param, out int value, uint winIni);
        [DllImport("user32.dll", EntryPoint = "SystemParametersInfoW")] static extern bool SpiSet(uint action, uint param, IntPtr value, uint winIni);
        [DllImport("dwmapi.dll")] static extern int DwmGetWindowAttribute(IntPtr h, int attr, out Native.RECT r, int size);

        const uint EVENT_SYSTEM_MOVESIZESTART = 0x000A, EVENT_SYSTEM_MOVESIZEEND = 0x000B;
        const uint SPI_GETDOCKMOVING = 0x0090, SPI_SETDOCKMOVING = 0x0091;
        const long WS_THICKFRAME = 0x00040000, WS_MAXIMIZEBOX = 0x00010000;

        static WinEventProc proc;      // gardé en vie
        static IntPtr hook;
        static DispatcherTimer timer;
        static bool active;            // le réglage est activé et l'ancrage de Windows est en pause
        static bool windowsDockWasOn;

        static IntPtr moving;          // fenêtre en cours de déplacement
        static int startW, startH;
        static Zone zone;              // place visée (null = aucune)
        static Window preview;
        static Border previewBox;

        /// <summary>Une place possible : son rectangle à l'écran (pixels), ou tout l'espace de travail (agrandir).</summary>
        public class Zone
        {
            public Native.RECT Rect;
            public bool Maximize;
            public string Name;
            public int Group = -1, Cell = -1;   // case de la palette de dispositions (-1 : bord de l'écran)
        }

        // ------------------------------------------------------------------ Palette de dispositions
        // Elle apparaît en haut de l'écran pendant qu'on déplace une fenêtre : survoler une case montre la place,
        // relâcher dessus y cale la fenêtre. Chaque case : x, y, largeur, hauteur en fractions de l'espace de travail.
        const double T3 = 1 / 3.0;
        public static readonly double[][][] Layouts =
        {
            new[] { new[] { 0, 0, .5, 1 }, new[] { .5, 0, .5, 1 } },
            new[] { new[] { 0, 0, 2 * T3, 1 }, new[] { 2 * T3, 0, T3, 1 } },
            new[] { new[] { 0, 0, T3, 1 }, new[] { T3, 0, T3, 1 }, new[] { 2 * T3, 0, T3, 1 } },
            new[] { new[] { 0, 0, .5, 1 }, new[] { .5, 0, .5, .5 }, new[] { .5, .5, .5, .5 } },
            new[] { new[] { 0, 0, .5, .5 }, new[] { .5, 0, .5, .5 }, new[] { 0, .5, .5, .5 }, new[] { .5, .5, .5, .5 } },
        };
        const double ThumbW = 96, ThumbH = 60, ThumbGap = 14, PalPad = 13, PalTop = 16, PalZone = 170; // en points (96 ppp)
        static double PalW { get { return PalPad * 2 + Layouts.Length * ThumbW + (Layouts.Length - 1) * ThumbGap; } }
        static double PalH { get { return PalPad * 2 + ThumbH; } }
        static Window palette;
        static Border[][] paletteCells;
        static bool paletteShown;
        static int litGroup = -1, litCell = -1;
        // La palette ne s'arme qu'une fois la souris passée sous sa zone : déplacer un peu une fenêtre déjà en haut de
        // l'écran ne la fait donc pas apparaître (ni caler la fenêtre par accident).
        static bool paletteArmed;

        /// <summary>Calcul pur : la case de la palette sous la souris (m = écran, wk = espace de travail), ou null.</summary>
        public static Zone PaletteZone(int x, int y, Native.RECT m, Native.RECT wk, double scale)
        {
            double px = (x - (m.left + (m.right - m.left) / 2.0)) / scale + PalW / 2, py = (y - m.top) / scale - PalTop;
            px -= PalPad; py -= PalPad;
            if (py < 0 || py > ThumbH || px < 0) return null;
            int g = (int)(px / (ThumbW + ThumbGap));
            if (g >= Layouts.Length) return null;
            double lx = px - g * (ThumbW + ThumbGap);
            if (lx > ThumbW) return null; // entre deux vignettes
            double fx = lx / ThumbW, fy = py / ThumbH;
            var cells = Layouts[g];
            for (int c = 0; c < cells.Length; c++)
            {
                var r = cells[c];
                if (fx < r[0] || fx > r[0] + r[2] || fy < r[1] || fy > r[1] + r[3]) continue;
                int W = wk.right - wk.left, H = wk.bottom - wk.top;
                var z = Make("disposition " + (g + 1) + "." + (c + 1),
                    wk.left + (int)Math.Round(W * r[0]), wk.top + (int)Math.Round(H * r[1]),
                    wk.left + (int)Math.Round(W * (r[0] + r[2])), wk.top + (int)Math.Round(H * (r[1] + r[3])));
                z.Group = g; z.Cell = c;
                return z;
            }
            return null;
        }

        static bool MonitorAt(int x, int y, out Native.RECT m, out Native.RECT wk, out double scale)
        {
            m = wk = new Native.RECT(); scale = 1;
            IntPtr mon = MonitorFromPoint(new Native.POINT { x = x, y = y }, 2 /*NEAREST*/);
            var mi = new Native.MONITORINFO { cbSize = Marshal.SizeOf(typeof(Native.MONITORINFO)) };
            if (!Native.GetMonitorInfo(mon, ref mi)) return false;
            m = mi.rcMonitor; wk = mi.rcWork; scale = Monitors.Scale(mi.rcMonitor);
            return true;
        }

        static void BuildPalette()
        {
            var canvas = new Canvas { Width = PalW, Height = PalH };
            canvas.Children.Add(new Border
            {
                Width = PalW, Height = PalH, CornerRadius = new CornerRadius(18), BorderThickness = new Thickness(1),
                Background = new SolidColorBrush(Color.FromArgb(232, 26, 28, 36)), BorderBrush = new SolidColorBrush(Color.FromArgb(46, 255, 255, 255))
            });
            paletteCells = new Border[Layouts.Length][];
            for (int g = 0; g < Layouts.Length; g++)
            {
                paletteCells[g] = new Border[Layouts[g].Length];
                double ox = PalPad + g * (ThumbW + ThumbGap);
                for (int c = 0; c < Layouts[g].Length; c++)
                {
                    var r = Layouts[g][c];
                    var b = new Border { Width = ThumbW * r[2] - 3, Height = ThumbH * r[3] - 3, CornerRadius = new CornerRadius(5) };
                    Canvas.SetLeft(b, ox + ThumbW * r[0] + 1.5); Canvas.SetTop(b, PalPad + ThumbH * r[1] + 1.5);
                    canvas.Children.Add(b);
                    paletteCells[g][c] = b;
                }
            }
            palette = new Window
            {
                WindowStyle = WindowStyle.None, AllowsTransparency = true, Background = Brushes.Transparent, ResizeMode = ResizeMode.NoResize,
                ShowInTaskbar = false, ShowActivated = false, Topmost = true, Focusable = false, IsHitTestVisible = false,
                Title = "Galet — dispositions", Left = -30000, Top = -30000, Width = 10, Height = 10, Opacity = 0,
                Content = new Viewbox { Stretch = Stretch.Fill, Child = canvas }
            };
            palette.SourceInitialized += delegate
            {
                var h = new WindowInteropHelper(palette).Handle;
                Native.SetWindowLong(h, -20, Native.GetWindowLong(h, -20) | 0x80 /*TOOLWINDOW*/ | 0x20 /*TRANSPARENT*/ | 0x08000000 /*NOACTIVATE*/);
            };
            palette.Show();
        }

        /// <summary>Montre ou cache la palette selon la souris, allume la case survolée, et renvoie la place correspondante.</summary>
        static Zone UpdatePalette(int x, int y)
        {
            Native.RECT m, wk; double scale;
            bool near = MonitorAt(x, y, out m, out wk, out scale) && y <= m.top + PalZone * scale;
            if (!near) { paletteArmed = true; HidePalette(); return null; }
            if (!paletteArmed) return null;
            try
            {
                if (palette == null) BuildPalette();
                var z = PaletteZone(x, y, m, wk, scale);
                int g = z == null ? -1 : z.Group, c = z == null ? -1 : z.Cell;
                if (!paletteShown || g != litGroup || c != litCell)
                {
                    bool dark = true;
                    try { dark = Shell.Cfg == null || (Shell.Cfg.Theme ?? "auto") != "light"; } catch { }
                    Color a = Accent.Get(Shell.Cfg == null ? "auto" : Shell.Cfg.AccentColor, dark);
                    var idle = new SolidColorBrush(Color.FromArgb(58, 255, 255, 255));
                    var same = new SolidColorBrush(Color.FromArgb(105, 255, 255, 255));
                    var lit = new SolidColorBrush(a);
                    for (int i = 0; i < paletteCells.Length; i++)
                        for (int j = 0; j < paletteCells[i].Length; j++)
                            paletteCells[i][j].Background = i == g && j == c ? lit : i == g ? same : idle;
                    litGroup = g; litCell = c;
                }
                if (!paletteShown)
                {
                    int w = (int)Math.Round(PalW * scale), h = (int)Math.Round(PalH * scale);
                    var hwnd = new WindowInteropHelper(palette).Handle;
                    Native.SetWindowPos(hwnd, new IntPtr(-1) /*TOPMOST*/, m.left + (m.right - m.left - w) / 2, m.top + (int)Math.Round(PalTop * scale), w, h, 0x0010 /*NOACTIVATE*/ | 0x0040 /*SHOWWINDOW*/);
                    palette.BeginAnimation(UIElement.OpacityProperty, new DoubleAnimation(1, TimeSpan.FromMilliseconds(130)));
                    paletteShown = true;
                }
                return z;
            }
            catch (Exception ex) { Log.Write("Magnétisme (palette) : " + ex.Message); return null; }
        }

        static void HidePalette()
        {
            if (palette == null || !paletteShown) return;
            paletteShown = false;
            FadeOut(palette, 110, delegate { return paletteShown; });
        }

        public static void Start()
        {
            if (hook != IntPtr.Zero) return;
            proc = OnEvent;
            hook = SetWinEventHook(EVENT_SYSTEM_MOVESIZESTART, EVENT_SYSTEM_MOVESIZEEND, IntPtr.Zero, proc, 0, 0, 0);
            timer = new DispatcherTimer(DispatcherPriority.Input) { Interval = TimeSpan.FromMilliseconds(7) };
            timer.Tick += delegate { Track(); };
            Apply();
        }

        public static void Stop()
        {
            if (hook != IntPtr.Zero) { UnhookWinEvent(hook); hook = IntPtr.Zero; }
            if (timer != null) timer.Stop();
            HidePreview(); HidePalette();
            moving = IntPtr.Zero;
            SetActive(false);
        }

        /// <summary>Le réglage a pu changer : on met en pause (ou on rend) l'ancrage de Windows.</summary>
        public static void Apply() { SetActive(hook != IntPtr.Zero && Shell.Cfg != null && Shell.Cfg.WindowSnap); }

        static void SetActive(bool on)
        {
            if (on == active) return;
            try
            {
                if (on)
                {
                    int cur;
                    windowsDockWasOn = !SpiGet(SPI_GETDOCKMOVING, 0, out cur, 0) || cur != 0;
                    if (windowsDockWasOn) SpiSet(SPI_SETDOCKMOVING, 0, IntPtr.Zero, 0);            // session seulement, rien d'écrit dans les réglages
                }
                else if (windowsDockWasOn) SpiSet(SPI_SETDOCKMOVING, 1, IntPtr.Zero, 0);
            }
            catch (Exception ex) { Log.Write("Magnétisme : " + ex.Message); }
            active = on;
        }

        static void OnEvent(IntPtr h, uint ev, IntPtr hwnd, int idObject, int idChild, uint thread, uint time)
        {
            try
            {
                if (ev == EVENT_SYSTEM_MOVESIZESTART)
                {
                    moving = IntPtr.Zero; zone = null;
                    if (!active || hwnd == IntPtr.Zero || FullscreenWatch.Monitor != IntPtr.Zero) return;
                    uint pid; Native.GetWindowThreadProcessId(hwnd, out pid);
                    if (pid == (uint)System.Diagnostics.Process.GetCurrentProcess().Id) return;    // widgets et panneaux de Galet
                    long style = Native.GetWindowLong(hwnd, -16);
                    if ((style & WS_THICKFRAME) == 0 || (style & WS_MAXIMIZEBOX) == 0) return;     // fenêtre de taille fixe
                    Native.RECT r;
                    if (!Native.GetWindowRect(hwnd, out r)) return;
                    moving = hwnd; startW = r.right - r.left; startH = r.bottom - r.top; sizeChanges = 0; paletteArmed = false;
                    timer.Start();
                }
                else if (ev == EVENT_SYSTEM_MOVESIZEEND)
                {
                    timer.Stop();
                    var z = zone; var w = moving;
                    zone = null; moving = IntPtr.Zero;
                    HidePreview(); HidePalette();
                    if (z != null && w != IntPtr.Zero && w == hwnd) Place(w, z);
                }
            }
            catch (Exception ex) { Log.Write("Magnétisme : " + ex.Message); }
        }

        static void Track()
        {
            if (moving == IntPtr.Zero) { timer.Stop(); return; }
            Native.RECT r;
            if (!Native.IsWindow(moving) || !Native.GetWindowRect(moving, out r) || (GetAsyncKeyState(0x01) & 0x8000) == 0)
            { zone = null; HidePreview(); HidePalette(); return; }
            // La taille change image après image : c'est un redimensionnement, pas un déplacement. (Une fenêtre agrandie
            // reprend sa taille normale au début du glissement : un ou deux changements sont donc tolérés.)
            int w = r.right - r.left, h = r.bottom - r.top;
            if (w != startW || h != startH) { startW = w; startH = h; sizeChanges++; }
            if (sizeChanges > 2) { zone = null; HidePreview(); HidePalette(); moving = IntPtr.Zero; return; }
            if (Native.IsZoomed(moving)) { zone = null; HidePreview(); HidePalette(); return; }
            Native.POINT p; Native.GetCursorPos(out p);
            var z = UpdatePalette(p.x, p.y) ?? ZoneAt(p.x, p.y);
            if (z == null) { zone = null; HidePreview(); return; }
            if (zone == null || zone.Name != z.Name || zone.Rect.left != z.Rect.left || zone.Rect.top != z.Rect.top) ShowPreview(z);
            zone = z;
        }
        static int sizeChanges;

        /// <summary>La place qui correspond à la position de la souris, ou null si elle n'est contre aucun bord.</summary>
        public static Zone ZoneAt(int x, int y)
        {
            var pt = new Native.POINT { x = x, y = y };
            IntPtr mon = MonitorFromPoint(pt, 2 /*NEAREST*/);
            var mi = new Native.MONITORINFO { cbSize = Marshal.SizeOf(typeof(Native.MONITORINFO)) };
            if (!Native.GetMonitorInfo(mon, ref mi)) return null;
            return ZoneIn(x, y, mi.rcMonitor, mi.rcWork, Monitors.Scale(mi.rcMonitor), EdgeOpen);
        }

        /// <summary>Un autre écran se trouve-t-il juste derrière ce point ? (alors ce bord n'est pas un vrai bord)</summary>
        static bool EdgeOpen(int x, int y)
        {
            return MonitorFromPoint(new Native.POINT { x = x, y = y }, 0 /*NULL*/) != IntPtr.Zero;
        }

        /// <summary>Calcul pur (vérifiable sans écran) : m = écran entier, wk = espace de travail (sans le dock).</summary>
        public static Zone ZoneIn(int x, int y, Native.RECT m, Native.RECT wk, double scale, Func<int, int, bool> otherScreenAt)
        {
            int edge = (int)Math.Round(10 * scale), corner = (int)Math.Round(140 * scale);
            bool left = x <= m.left + edge && !otherScreenAt(m.left - 4, y);
            bool right = x >= m.right - 1 - edge && !otherScreenAt(m.right + 4, y);
            bool top = y <= m.top + edge && !otherScreenAt(x, m.top - 4);
            bool bottom = y >= m.bottom - 1 - edge && !otherScreenAt(x, m.bottom + 4);
            if (!left && !right && !top && !bottom) return null;

            int W = wk.right - wk.left, H = wk.bottom - wk.top, cx = wk.left + W / 2, cy = wk.top + H / 2;
            bool nearTop = y <= m.top + corner, nearBottom = y >= m.bottom - corner, nearLeft = x <= m.left + corner, nearRight = x >= m.right - corner;
            if ((left && nearTop) || (top && nearLeft)) return Make("quart haut gauche", wk.left, wk.top, cx, cy);
            if ((right && nearTop) || (top && nearRight)) return Make("quart haut droit", cx, wk.top, wk.right, cy);
            if (left && nearBottom) return Make("quart bas gauche", wk.left, cy, cx, wk.bottom);
            if (right && nearBottom) return Make("quart bas droit", cx, cy, wk.right, wk.bottom);
            if (left) return Make("moitié gauche", wk.left, wk.top, cx, wk.bottom);
            if (right) return Make("moitié droite", cx, wk.top, wk.right, wk.bottom);
            if (top) { var z = Make("plein écran", wk.left, wk.top, wk.right, wk.bottom); z.Maximize = true; return z; }
            // Bord du bas : trois tiers, selon l'endroit où se trouve la souris.
            int third = W / 3, i = Math.Max(0, Math.Min(2, (x - wk.left) / Math.Max(1, third)));
            return Make(i == 0 ? "tiers gauche" : i == 1 ? "tiers central" : "tiers droit", wk.left + i * third, wk.top, i == 2 ? wk.right : wk.left + (i + 1) * third, wk.bottom);
        }

        static Zone Make(string name, int l, int t, int r, int b)
        {
            return new Zone { Name = name, Rect = new Native.RECT { left = l, top = t, right = r, bottom = b } };
        }

        /// <summary>Cale la fenêtre. Sa bordure invisible (ombre de Windows) est compensée pour qu'elle touche vraiment les bords.</summary>
        static void Place(IntPtr w, Zone z)
        {
            // Après le relâchement, Windows finit son propre déplacement : on passe juste après.
            var t = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(40) };
            t.Tick += delegate
            {
                t.Stop();
                try
                {
                    if (!Native.IsWindow(w)) return;
                    UiSound.Play("snap");
                    if (z.Maximize) { Native.ShowWindow(w, 3 /*SW_MAXIMIZE*/); return; }
                    if (Native.IsZoomed(w)) Native.ShowWindow(w, Native.SW_RESTORE);
                    Native.RECT wr, fr;
                    int dl = 0, dt = 0, dr = 0, db = 0;
                    if (Native.GetWindowRect(w, out wr) && DwmGetWindowAttribute(w, 9 /*EXTENDED_FRAME_BOUNDS*/, out fr, Marshal.SizeOf(typeof(Native.RECT))) == 0)
                    { dl = fr.left - wr.left; dt = fr.top - wr.top; dr = wr.right - fr.right; db = wr.bottom - fr.bottom; }
                    Native.SetWindowPos(w, IntPtr.Zero, z.Rect.left - dl, z.Rect.top - dt,
                        z.Rect.right - z.Rect.left + dl + dr, z.Rect.bottom - z.Rect.top + dt + db, 0x0004 /*NOZORDER*/ | 0x0010 /*NOACTIVATE*/);
                }
                catch (Exception ex) { Log.Write("Magnétisme : " + ex.Message); }
            };
            t.Start();
        }

        // ------------------------------------------------------------------ Aperçu

        static void ShowPreview(Zone z)
        {
            try
            {
                if (preview == null)
                {
                    previewBox = new Border { CornerRadius = new CornerRadius(14), BorderThickness = new Thickness(1.5), Margin = new Thickness(8) };
                    preview = new Window
                    {
                        WindowStyle = WindowStyle.None, AllowsTransparency = true, Background = Brushes.Transparent, ResizeMode = ResizeMode.NoResize,
                        ShowInTaskbar = false, ShowActivated = false, Topmost = true, Focusable = false, IsHitTestVisible = false,
                        Title = "Galet — aperçu", Left = -30000, Top = -30000, Width = 10, Height = 10, Content = previewBox, Opacity = 0
                    };
                    preview.SourceInitialized += delegate
                    {
                        var h = new WindowInteropHelper(preview).Handle;
                        // ni cliquable, ni activable, absente de Alt+Tab
                        Native.SetWindowLong(h, -20, Native.GetWindowLong(h, -20) | 0x80 /*TOOLWINDOW*/ | 0x20 /*TRANSPARENT*/ | 0x08000000 /*NOACTIVATE*/);
                    };
                    preview.Show();
                }
                bool dark = true;
                try { dark = Shell.Cfg == null || (Shell.Cfg.Theme ?? "auto") != "light"; } catch { }
                Color a = Accent.Get(Shell.Cfg == null ? "auto" : Shell.Cfg.AccentColor, dark);
                previewBox.Background = new SolidColorBrush(Color.FromArgb(70, a.R, a.G, a.B));
                previewBox.BorderBrush = new SolidColorBrush(Color.FromArgb(190, a.R, a.G, a.B));
                var hwnd = new WindowInteropHelper(preview).Handle;
                Native.SetWindowPos(hwnd, IntPtr.Zero, z.Rect.left, z.Rect.top, z.Rect.right - z.Rect.left, z.Rect.bottom - z.Rect.top, 0x0004 /*NOZORDER*/ | 0x0010 /*NOACTIVATE*/ | 0x0040 /*SHOWWINDOW*/);
                if (!previewShown) preview.BeginAnimation(UIElement.OpacityProperty, new DoubleAnimation(1, TimeSpan.FromMilliseconds(110)));
                previewShown = true;
            }
            catch (Exception ex) { Log.Write("Magnétisme (aperçu) : " + ex.Message); }
        }

        static bool previewShown;

        static void HidePreview()
        {
            // Appelé 140 fois par seconde pendant qu'on déplace une fenêtre : on n'anime qu'au changement.
            if (preview == null || !previewShown) return;
            previewShown = false;
            FadeOut(preview, 90, delegate { return previewShown; }, true);
        }

        /// <summary>Fondu, puis fenêtre vraiment cachée : un grand calque transparent laissé au-dessus de tout coûte pour rien.</summary>
        static void FadeOut(Window w, int ms, Func<bool> shownAgain, bool shrink = false)
        {
            try
            {
                w.BeginAnimation(UIElement.OpacityProperty, new DoubleAnimation(0, TimeSpan.FromMilliseconds(ms)));
                var t = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(ms + 80) };
                t.Tick += delegate
                {
                    t.Stop();
                    if (shownAgain()) return;
                    var h = new WindowInteropHelper(w).Handle;
                    Native.ShowWindow(h, Native.SW_HIDE);
                    // Une fenêtre transparente garde son image en mémoire même cachée : on la réduit à rien.
                    if (shrink) Native.SetWindowPos(h, IntPtr.Zero, -30000, -30000, 10, 10, 0x0004 /*NOZORDER*/ | 0x0010 /*NOACTIVATE*/);
                };
                t.Start();
            }
            catch { }
        }
    }
}
