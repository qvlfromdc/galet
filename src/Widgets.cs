using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Linq;
using System.Net;
using System.Runtime.InteropServices;
using System.Web.Script.Serialization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using Microsoft.Win32;

namespace Galet
{
    /// <summary>
    /// Widgets posés sur le bureau (au-dessus du fond d'écran, avec les icônes) : horloge, météo, calendrier,
    /// processeur / mémoire, musique en cours. Déplaçables à la souris ; leur position est mémorisée.
    /// </summary>
    class WidgetManager
    {
        readonly Native.RECT mon;
        readonly List<Widget> widgets = new List<Widget>();
        DispatcherTimer tick, watchdog;

        public WidgetManager(Native.RECT primary) { mon = primary; }

        public void Start()
        {
            var cfg = Shell.Cfg;
            var wanted = new List<Widget>();
            if (cfg.WidgetClock) wanted.Add(new ClockWidget());
            if (cfg.WidgetWeather) wanted.Add(new WeatherWidget());
            if (cfg.WidgetCalendar) wanted.Add(new CalendarWidget());
            if (cfg.WidgetSystem) wanted.Add(new SystemWidget());
            if (cfg.WidgetNetwork) wanted.Add(new NetworkWidget());
            if (cfg.WidgetDevices) wanted.Add(new DevicesWidget());
            // (La musique en cours est affichée dans le dock, plus dans un widget.)

            Widget.K = Math.Max(0.7, Math.Min(1.5, cfg.WidgetScale));
            Widget.Free = cfg.WidgetLayout == "free";
            Widget.Style = string.IsNullOrEmpty(cfg.WidgetStyle) ? "actuel" : cfg.WidgetStyle;
            Widget.Snapper = Snap;

            var column = ColumnLayout(wanted);
            for (int i = 0; i < wanted.Count; i++)
            {
                var w = wanted[i];
                int px = column[i].X, py = column[i].Y;
                string saved;
                if (Widget.Free && cfg.WidgetPositions.TryGetValue(w.Id, out saved))
                {
                    var p = saved.Split(',');
                    int sx, sy;
                    if (p.Length == 2 && int.TryParse(p[0], out sx) && int.TryParse(p[1], out sy)) { px = sx; py = sy; }
                }
                // Toujours entièrement sur l'écran principal.
                px = Math.Max(mon.left, Math.Min(mon.right - w.PxW(mon), px));
                py = Math.Max(mon.top, Math.Min(mon.bottom - w.PxH(mon), py));
                w.Create(mon, px, py);
                widgets.Add(w);
            }

            tick = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
            tick.Tick += delegate { foreach (var w in widgets) w.Tick(); };
            tick.Start();

            // L'Explorateur peut recréer le bureau : on se raccroche.
            watchdog = new DispatcherTimer { Interval = TimeSpan.FromSeconds(3) };
            watchdog.Tick += delegate
            {
                // L'Explorateur a redémarré : nos fenêtres sont parties avec le bureau, on les recrée.
                if (widgets.Any(w => w.Gone)) { watchdog.Stop(); Shell.RebuildExtras(); return; }
                foreach (var w in widgets) w.EnsureAttached();
            };
            watchdog.Start();
        }

        public void Close()
        {
            if (tick != null) tick.Stop();
            if (watchdog != null) watchdog.Stop();
            foreach (var w in widgets) w.Close();
            widgets.Clear();
        }

        public List<Native.RECT> Rects() { return widgets.Select(w => new Native.RECT { left = w.X, top = w.Y, right = w.X + w.PxW(mon), bottom = w.Y + w.PxH(mon) }).ToList(); }

        public void OnPreferenceChanged() { foreach (var w in widgets) w.RefreshGlass(); }

        // ------------------------------------------------------------------ Disposition

        struct Pos { public int X, Y; }

        int Margin { get { return (int)Math.Round(24 * Monitors.Scale(mon)); } }

        /// <summary>Zone utilisable : sous la barre du haut, au-dessus du dock ; à gauche, on laisse la place des icônes.</summary>
        void Area(out int left, out int top, out int right, out int bottom)
        {
            double s = Monitors.Scale(mon);
            left = mon.left + Margin + (Shell.Cfg.WidgetSide == "left" ? (int)(96 * s) : 0);
            right = mon.right - Margin;
            top = mon.top + (Shell.Cfg.ShowTopBar ? (int)(30 * s) : 0) + Margin;
            double dock = Shell.Cfg.DockSize <= 0 ? 1 : Math.Max(0.6, Math.Min(1.5, Shell.Cfg.DockSize));
            bottom = mon.bottom - (int)(100 * s * dock) - Margin;
        }

        /// <summary>Colonne alignée (côté, hauteur et espacement réglables) ; passe à une 2e colonne si l'écran est trop petit.</summary>
        List<Pos> ColumnLayout(List<Widget> list)
        {
            var cfg = Shell.Cfg;
            double s = Monitors.Scale(mon);
            int gap = (int)Math.Round(cfg.WidgetSpacing * s);
            int aL, aT, aR, aB;
            Area(out aL, out aT, out aR, out aB);
            bool right = cfg.WidgetSide != "left";

            // Découpe en colonnes qui tiennent dans la hauteur disponible.
            var columns = new List<List<Widget>>();
            var cur = new List<Widget>();
            int h = 0;
            foreach (var w in list)
            {
                int wh = w.PxH(mon);
                if (cur.Count > 0 && h + gap + wh > aB - aT) { columns.Add(cur); cur = new List<Widget>(); h = 0; }
                h += (cur.Count > 0 ? gap : 0) + wh;
                cur.Add(w);
            }
            if (cur.Count > 0) columns.Add(cur);

            var result = new Dictionary<Widget, Pos>();
            int colW = list.Count > 0 ? list[0].PxW(mon) : 0;
            for (int c = 0; c < columns.Count; c++)
            {
                var col = columns[c];
                int total = col.Sum(w => w.PxH(mon)) + gap * (col.Count - 1);
                int y = aT;
                if (cfg.WidgetVAlign == "center") y = aT + Math.Max(0, (aB - aT - total) / 2);
                else if (cfg.WidgetVAlign == "bottom") y = Math.Max(aT, aB - total);
                int x = right ? aR - colW - c * (colW + gap) : aL + c * (colW + gap);
                foreach (var w in col)
                {
                    result[w] = new Pos { X = x, Y = y };
                    y += w.PxH(mon) + gap;
                }
            }
            return list.Select(w => result[w]).ToList();
        }

        /// <summary>Grille magnétique (mode libre) : colle aux bords des autres widgets, aux marges de l'écran, sinon grille de 8 px.</summary>
        int[] Snap(Widget me, int x, int y)
        {
            if (!Shell.Cfg.WidgetSnap) return new[] { x, y };
            double s = Monitors.Scale(mon);
            int th = (int)Math.Round(14 * s), gap = (int)Math.Round(Shell.Cfg.WidgetSpacing * s);
            int w = me.PxW(mon), h = me.PxH(mon);
            int aL, aT, aR, aB;
            Area(out aL, out aT, out aR, out aB);

            var xs = new List<int> { aL, aR - w, mon.left + (mon.right - mon.left - w) / 2 };
            var ys = new List<int> { aT, aB - h, mon.top + (mon.bottom - mon.top - h) / 2 };
            foreach (var o in widgets)
            {
                if (o == me) continue;
                xs.Add(o.X); xs.Add(o.X + o.PxW(mon) - w);            // bords alignés
                xs.Add(o.X + o.PxW(mon) + gap); xs.Add(o.X - gap - w); // côte à côte
                ys.Add(o.Y); ys.Add(o.Y + o.PxH(mon) - h);
                ys.Add(o.Y + o.PxH(mon) + gap); ys.Add(o.Y - gap - h); // l'un sous l'autre
            }
            int grid = Math.Max(1, (int)Math.Round(8 * s));
            int bx = (int)(Math.Round((double)x / grid) * grid), by = (int)(Math.Round((double)y / grid) * grid);
            int best = th + 1;
            foreach (var c in xs) if (Math.Abs(c - x) < best) { best = Math.Abs(c - x); bx = c; }
            best = th + 1;
            foreach (var c in ys) if (Math.Abs(c - y) < best) { best = Math.Abs(c - y); by = c; }
            return new[] { bx, by };
        }
    }

    // ===================================================================== Base commune

    abstract class Widget
    {
        public const double W = 300;
        public abstract string Id { get; }
        public abstract double H { get; }

        /// <summary>Taille réglable (1 = 100 %). Le contenu est redessiné à la bonne taille : toujours net.</summary>
        public static double K = 1.0;
        /// <summary>Mode libre : déplaçable à la souris. Sinon, la colonne alignée décide de la place.</summary>
        public static bool Free;
        public static Func<Widget, int, int, int[]> Snapper;

        public int PxW(Native.RECT m) { return (int)Math.Round(W * K * Monitors.Scale(m)); }
        public int PxH(Native.RECT m) { return (int)Math.Round(H * K * Monitors.Scale(m)); }
        public int X { get { return sx; } }
        public int Y { get { return sy; } }

        protected Window win;
        protected bool dark;
        IntPtr hwnd, parent;
        public bool Gone { get { return hwnd != IntPtr.Zero && !Native.IsWindow(hwnd); } }
        Border glass;
        Native.RECT mon;
        int sx, sy;                 // position à l'écran (pixels)
        bool dragging;
        Point dragStart;
        int dragX, dragY;

        protected Brush Ink { get { return new SolidColorBrush(dark ? Color.FromRgb(245, 245, 250) : Color.FromRgb(22, 22, 28)); } }
        protected Brush Sub { get { return new SolidColorBrush(dark ? Color.FromArgb(175, 245, 245, 250) : Color.FromArgb(165, 22, 22, 28)); } }
        protected Brush Accent { get { return new SolidColorBrush(Galet.Accent.Get(Shell.Cfg.AccentColor, dark)); } }
        protected Brush Track { get { return new SolidColorBrush(dark ? Color.FromArgb(40, 255, 255, 255) : Color.FromArgb(30, 0, 0, 0)); } }
        /// <summary>Rendu choisi : « actuel » (verre sombre), « verre » (verre clair), « nu » (sans carte), « terminal ».</summary>
        public static string Style = "actuel";
        protected static bool Terminal { get { return Style == "terminal"; } }
        static readonly FontFamily DisplayFont = new FontFamily("Segoe UI Variable Display, Segoe UI");
        static readonly FontFamily MonoFont = new FontFamily("Cascadia Mono, Consolas, Courier New");
        protected static FontFamily Display { get { return Terminal ? MonoFont : DisplayFont; } }
        protected static readonly FontFamily Icons = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets");

        protected abstract FrameworkElement Build();
        public virtual void Tick() { }
        /// <summary>Clic simple sur le widget (sans le déplacer).</summary>
        protected virtual void OnClick() { }
        protected Native.RECT Monitor { get { return mon; } }
        /// <summary>Place du widget à l'écran, en pixels.</summary>
        protected Native.RECT ScreenRect { get { return new Native.RECT { left = sx, top = sy, right = sx + PxW(mon), bottom = sy + PxH(mon) }; } }
        Point pressAt;
        bool pressed;

        public void Create(Native.RECT monitor, int x, int y)
        {
            mon = monitor;
            dark = Style == "actuel" ? IsDark() : true; // les autres rendus sont faits pour du texte clair sur le fond d'écran
            sx = x; sy = y;
            double s = Monitors.Scale(mon);
            win = new Window
            {
                WindowStyle = WindowStyle.None, AllowsTransparency = true, Background = Brushes.Transparent, ResizeMode = ResizeMode.NoResize,
                ShowInTaskbar = false, ShowActivated = false, Title = "Galet — widget " + Id,
                Left = -30000, Top = -30000, Width = W * K, Height = H * K, FontFamily = Terminal ? MonoFont : new FontFamily("Segoe UI Variable Text, Segoe UI")
            };
            TextOptions.SetTextFormattingMode(win, TextFormattingMode.Display);
            win.SourceInitialized += delegate
            {
                hwnd = new WindowInteropHelper(win).Handle;
                Native.MakeToolWindow(hwnd);
            };

            var root = new Grid { UseLayoutRounding = true, Width = W, Height = H };
            root.LayoutTransform = new ScaleTransform(K, K); // agrandit / réduit tout le widget, texte compris, sans flou
            double radius = Terminal ? 6 : 20;
            var clip = new RectangleGeometry(new Rect(0, 0, W, H), radius, radius);
            glass = new Border { CornerRadius = new CornerRadius(radius) };
            if (Style != "nu")
            {
                root.Children.Add(new Border { Clip = clip, Child = glass }); // fond d'écran flouté derrière la carte
                Color bg, line;
                if (Style == "verre") { bg = Color.FromArgb(46, 255, 255, 255); line = Color.FromArgb(80, 255, 255, 255); }           // verre clair
                else if (Terminal) { bg = Color.FromArgb(150, 10, 12, 20); line = Color.FromArgb(40, 255, 255, 255); }             // terminal
                else { bg = dark ? Color.FromArgb(120, 14, 14, 22) : Color.FromArgb(110, 255, 255, 255); line = dark ? Color.FromArgb(30, 255, 255, 255) : Color.FromArgb(60, 255, 255, 255); }
                root.Children.Add(new Border { CornerRadius = new CornerRadius(radius), BorderThickness = new Thickness(1), Background = new SolidColorBrush(bg), BorderBrush = new SolidColorBrush(line) });
            }
            else root.Background = Brushes.Transparent; // sans carte : seul le texte se voit (le fond reste cliquable pour déplacer)
            var content = Build();
            if (Style == "nu") content.Effect = new System.Windows.Media.Effects.DropShadowEffect { BlurRadius = 10, ShadowDepth = 1, Direction = 270, Opacity = 0.6, Color = Colors.Black };
            content.Margin = new Thickness(20, 16, 20, 16);
            root.Children.Add(content);
            win.Content = root;

            // Clic simple (la souris n'a presque pas bougé entre l'appui et le relâchement)
            root.PreviewMouseLeftButtonDown += delegate (object o, MouseButtonEventArgs e) { pressed = true; pressAt = PointToScreenPx(e); };
            root.PreviewMouseLeftButtonUp += delegate (object o, MouseButtonEventArgs e)
            {
                if (!pressed) return;
                pressed = false;
                var p = PointToScreenPx(e);
                if (Math.Abs(p.X - pressAt.X) < 5 && Math.Abs(p.Y - pressAt.Y) < 5) OnClick();
            };

            // Déplacement à la souris (glisser le widget)
            if (Free) root.Cursor = Cursors.SizeAll;
            root.MouseLeftButtonDown += delegate (object o, MouseButtonEventArgs e)
            {
                if (!Free) return; // colonne alignée : la place est automatique
                if (e.OriginalSource is FrameworkElement && ((FrameworkElement)e.OriginalSource).Tag as string == "button") return;
                dragging = true;
                dragStart = PointToScreenPx(e);
                dragX = sx; dragY = sy;
                root.CaptureMouse();
            };
            root.MouseMove += delegate (object o, MouseEventArgs e)
            {
                if (!dragging) return;
                var p = PointToScreenPx(e);
                int nx = dragX + (int)(p.X - dragStart.X), ny = dragY + (int)(p.Y - dragStart.Y);
                if (Snapper != null) { var sn = Snapper(this, nx, ny); nx = sn[0]; ny = sn[1]; } // grille magnétique
                sx = nx; sy = ny;
                Place();
            };
            root.MouseLeftButtonUp += delegate
            {
                if (!dragging) return;
                dragging = false;
                root.ReleaseMouseCapture();
                // Le widget reste entièrement sur l'écran principal.
                sx = Math.Max(mon.left, Math.Min(mon.right - PxW(mon), sx));
                sy = Math.Max(mon.top, Math.Min(mon.bottom - PxH(mon), sy));
                Place();
                Shell.Cfg.WidgetPositions[Id] = sx + "," + sy;
                Shell.Cfg.Save();
                RefreshGlass();
            };

            win.Show();
            EnsureAttached(true);
            Tick();
            RefreshGlass();
            // Windows finit d'accrocher la fenêtre au bureau un peu après : on la replace une fois que c'est fait.
            var again = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(400) };
            again.Tick += delegate { again.Stop(); Place(); };
            again.Start();
        }

        static Point PointToScreenPx(MouseEventArgs e)
        {
            Native.POINT p;
            Native.GetCursorPos(out p);
            return new Point(p.x, p.y);
        }

        /// <summary>Accroche le widget au bureau (avec les icônes) : il reste visible quand on affiche le bureau.</summary>
        public void EnsureAttached(bool force = false)
        {
            if (hwnd == IntPtr.Zero) return;
            if (!force && parent != IntPtr.Zero && Native.IsWindow(parent) && Native.IsWindow(hwnd))
            {
                // Toujours accroché : on vérifie qu'il est à sa place et au-dessus des icônes du bureau.
                Native.RECT wr;
                if (!dragging && Native.GetWindowRect(hwnd, out wr) && (wr.left != sx || wr.top != sy)) Place();
                else if (!dragging)
                    Native.SetWindowPos(hwnd, IntPtr.Zero /*HWND_TOP*/, 0, 0, 0, 0, 0x0001 /*NOSIZE*/ | 0x0002 /*NOMOVE*/ | 0x0010 /*NOACTIVATE*/);
                return;
            }
            parent = DesktopHost();
            if (parent == IntPtr.Zero) return;
            // Vraie fenêtre enfant du bureau : coordonnées relatives au bureau, cohérentes pour Windows.
            long style = Native.GetWindowLong(hwnd, -16 /*GWL_STYLE*/);
            style = (style & ~0x80000000L /*WS_POPUP*/) | 0x40000000L /*WS_CHILD*/;
            Native.SetWindowLong(hwnd, -16, style);
            Native.SetParent(hwnd, parent);
            Place();
        }

        void Place()
        {
            if (hwnd == IntPtr.Zero || parent == IntPtr.Zero) return;
            double s = Monitors.Scale(mon);
            // Coordonnées relatives à la fenêtre du bureau (qui commence au bord gauche de l'écran le plus à gauche).
            Native.RECT pr;
            Native.GetWindowRect(parent, out pr);
            Native.SetWindowPos(hwnd, IntPtr.Zero /*HWND_TOP*/, sx - pr.left, sy - pr.top, PxW(mon), PxH(mon),
                0x0010 /*NOACTIVATE*/ | 0x0040 /*SHOWWINDOW*/);
        }

        /// <summary>La fenêtre de l'Explorateur qui contient les icônes du bureau.</summary>
        static IntPtr DesktopHost()
        {
            IntPtr host = IntPtr.Zero;
            Native.EnumWindows(delegate (IntPtr h, IntPtr l)
            {
                if (Native.FindWindowEx(h, IntPtr.Zero, "SHELLDLL_DefView", null) != IntPtr.Zero) { host = h; return false; }
                return true;
            }, IntPtr.Zero);
            return host;
        }

        public void RefreshGlass()
        {
            try
            {
                double s = Monitors.Scale(mon);
                var img = Glass.Build(new Int32Rect(mon.left, mon.top, mon.right - mon.left, mon.bottom - mon.top),
                    new Int32Rect(sx, sy, PxW(mon), PxH(mon)), 40 * s * K);
                glass.Background = img == null ? null : new ImageBrush(img) { Stretch = Stretch.Fill };
            }
            catch { }
        }

        public void Close()
        {
            try { if (win != null) win.Close(); } catch { }
        }

        static bool IsDark()
        {
            string t = (Shell.Cfg.Theme ?? "auto").ToLowerInvariant();
            if (t == "dark") return true;
            if (t == "light") return false;
            try
            {
                using (var k = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize"))
                {
                    object v = k == null ? null : k.GetValue("AppsUseLightTheme");
                    return v is int && (int)v == 0;
                }
            }
            catch { return true; }
        }

        protected TextBlock Text(string s, double size, Brush b, FontWeight w)
        {
            return new TextBlock { Text = s, FontSize = size, Foreground = b, FontWeight = w, TextTrimming = TextTrimming.CharacterEllipsis };
        }

        protected Border Bar(out Border fill)
        {
            double r = Terminal ? 0 : 3; // jauges carrées en rendu terminal
            fill = new Border { CornerRadius = new CornerRadius(r), Background = Terminal ? Ink : Accent, HorizontalAlignment = HorizontalAlignment.Left, Width = 0 };
            return new Border { Height = 6, CornerRadius = new CornerRadius(r), Background = Track, Child = fill, Margin = new Thickness(0, 6, 0, 0) };
        }

        protected TextBlock Button(string glyph, double size, Action click)
        {
            var t = new TextBlock
            {
                Text = glyph, FontFamily = Icons, FontSize = size, Foreground = Ink, Width = 44, Height = 36, Tag = "button",
                TextAlignment = TextAlignment.Center, Padding = new Thickness(0, (36 - size) / 2 - 1, 0, 0), Cursor = Cursors.Hand,
                Background = Brushes.Transparent
            };
            t.MouseLeftButtonUp += delegate (object o, MouseButtonEventArgs e) { click(); e.Handled = true; };
            t.MouseEnter += delegate { t.Opacity = 0.7; };
            t.MouseLeave += delegate { t.Opacity = 1; };
            return t;
        }
    }

    // ===================================================================== Horloge

    class ClockWidget : Widget
    {
        public override string Id { get { return "clock"; } }
        public override double H { get { return 150; } }
        TextBlock time, date;

        protected override FrameworkElement Build()
        {
            var sp = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            time = new TextBlock { FontFamily = Display, FontSize = 64, FontWeight = FontWeights.Light, Foreground = Ink, Margin = new Thickness(0, -6, 0, 0) };
            date = Text("", 15, Sub, FontWeights.Normal);
            sp.Children.Add(time);
            sp.Children.Add(date);
            return sp;
        }

        public override void Tick()
        {
            var now = DateTime.Now;
            time.Text = now.ToString("HH:mm", CultureInfo.CurrentCulture);
            string d = now.ToString("dddd d MMMM", CultureInfo.CurrentCulture);
            date.Text = d.Length > 0 ? char.ToUpper(d[0]) + d.Substring(1) : d;
        }
    }

    // ===================================================================== Calendrier

    class CalendarWidget : Widget
    {
        public override string Id { get { return "calendar"; } }
        public override double H { get { return 268; } }
        TextBlock title;
        UniformGrid days;
        int shownDay = -1;

        protected override FrameworkElement Build()
        {
            var sp = new StackPanel();
            title = Text("", 16, Ink, FontWeights.SemiBold);
            sp.Children.Add(title);
            var head = new UniformGrid { Columns = 7, Margin = new Thickness(0, 10, 0, 4) };
            foreach (var d in new[] { "L", "M", "M", "J", "V", "S", "D" })
                head.Children.Add(new TextBlock { Text = d, FontSize = 11.5, FontWeight = FontWeights.SemiBold, Foreground = Sub, TextAlignment = TextAlignment.Center });
            sp.Children.Add(head);
            days = new UniformGrid { Columns = 7 };
            sp.Children.Add(days);
            return sp;
        }

        public override void Tick()
        {
            var today = DateTime.Today;
            if (today.Day == shownDay) return;
            shownDay = today.Day;
            string m = today.ToString("MMMM yyyy", CultureInfo.CurrentCulture);
            title.Text = char.ToUpper(m[0]) + m.Substring(1);
            days.Children.Clear();
            var first = new DateTime(today.Year, today.Month, 1);
            int offset = ((int)first.DayOfWeek + 6) % 7; // lundi en premier
            for (int i = 0; i < offset; i++) days.Children.Add(new Border());
            int count = DateTime.DaysInMonth(today.Year, today.Month);
            for (int d = 1; d <= count; d++)
            {
                bool isToday = d == today.Day;
                var tb = new TextBlock
                {
                    Text = d.ToString(), FontSize = 12.5, TextAlignment = TextAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
                    Foreground = isToday ? Brushes.White : Ink, FontWeight = isToday ? FontWeights.Bold : FontWeights.Normal
                };
                days.Children.Add(new Border
                {
                    Width = 28, Height = 26, CornerRadius = new CornerRadius(13), Margin = new Thickness(0, 1, 0, 1),
                    Background = isToday ? Accent : Brushes.Transparent, Child = tb
                });
            }
        }
    }

    // ===================================================================== Processeur / mémoire

    class SystemWidget : Widget
    {
        public override string Id { get { return "system"; } }
        public override double H { get { return 150; } }
        TextBlock cpuText, ramText;
        Border cpuFill, ramFill;
        long idle0, all0;
        double barW = W - 40;

        [StructLayout(LayoutKind.Sequential)]
        struct MEMORYSTATUSEX { public uint dwLength, dwMemoryLoad; public ulong ullTotalPhys, ullAvailPhys, ullTotalPageFile, ullAvailPageFile, ullTotalVirtual, ullAvailVirtual, ullAvailExtendedVirtual; }
        [DllImport("kernel32.dll")] static extern bool GlobalMemoryStatusEx(ref MEMORYSTATUSEX m);
        [DllImport("kernel32.dll")] static extern bool GetSystemTimes(out long idle, out long kernel, out long user);

        /// <summary>Occupation du processeur depuis l'appel précédent. Immédiat, contrairement aux compteurs de performance
        /// de Windows, dont l'ouverture peut figer le démarrage plusieurs secondes.</summary>
        internal static double CpuLoad(ref long idle0, ref long all0)
        {
            long idle, kernel, user;
            if (!GetSystemTimes(out idle, out kernel, out user)) return 0;
            long all = kernel + user, dAll = all - all0, dIdle = idle - idle0;   // le temps noyau comprend l'inactivité
            idle0 = idle; all0 = all;
            return dAll <= 0 ? 0 : Math.Max(0, Math.Min(100, 100.0 * (dAll - dIdle) / dAll));
        }

        protected override FrameworkElement Build()
        {
            var sp = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            sp.Children.Add(Row("", "Processeur", out cpuText));
            sp.Children.Add(Bar(out cpuFill));
            var ram = Row("", "Mémoire", out ramText);
            ram.Margin = new Thickness(0, 16, 0, 0);
            sp.Children.Add(ram);
            sp.Children.Add(Bar(out ramFill));
            CpuLoad(ref idle0, ref all0);
            return sp;
        }

        Grid Row(string glyph, string label, out TextBlock value)
        {
            var g = new Grid();
            var l = new StackPanel { Orientation = Orientation.Horizontal };
            l.Children.Add(new TextBlock { Text = glyph, FontFamily = Icons, FontSize = 14, Foreground = Sub, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 0) });
            l.Children.Add(Text(label, 14, Ink, FontWeights.SemiBold));
            g.Children.Add(l);
            value = Text("", 14, Sub, FontWeights.Normal);
            value.HorizontalAlignment = HorizontalAlignment.Right;
            g.Children.Add(value);
            return g;
        }

        public override void Tick()
        {
            double c = CpuLoad(ref idle0, ref all0);
            cpuText.Text = Math.Round(c) + " %";
            cpuFill.Width = barW * c / 100;

            var m = new MEMORYSTATUSEX { dwLength = (uint)Marshal.SizeOf(typeof(MEMORYSTATUSEX)) };
            if (GlobalMemoryStatusEx(ref m))
            {
                double total = m.ullTotalPhys / 1073741824.0, used = (m.ullTotalPhys - m.ullAvailPhys) / 1073741824.0;
                ramText.Text = used.ToString("0.0") + " / " + total.ToString("0") + " Go";
                ramFill.Width = barW * used / total;
            }
        }
    }

    // ===================================================================== Météo (Open-Meteo, gratuit, sans compte)

    class WeatherWidget : Widget
    {
        public override string Id { get { return "weather"; } }
        public override double H { get { return 150; } }
        TextBlock city, temp, glyph, label, range;
        DateTime nextUpdate = DateTime.MinValue;
        string lastCity, placeName, placeLat, placeLon;
        bool loading;

        protected override void OnClick()
        {
            if (placeLat == null) return;   // pas encore de ville trouvée
            WeatherDetail.Toggle(placeName, placeLat, placeLon, ScreenRect, Monitor, dark);
        }

        protected override FrameworkElement Build()
        {
            var g = new Grid();
            var left = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            city = Text("", 14, Sub, FontWeights.SemiBold);
            temp = new TextBlock { FontFamily = Display, FontSize = 52, FontWeight = FontWeights.Light, Foreground = Ink, Margin = new Thickness(0, -4, 0, -4) };
            label = Text("", 13.5, Ink, FontWeights.Normal);
            range = Text("", 12.5, Sub, FontWeights.Normal);
            left.Children.Add(city);
            left.Children.Add(temp);
            left.Children.Add(label);
            left.Children.Add(range);
            g.Children.Add(left);
            glyph = new TextBlock { FontFamily = Icons, FontSize = 54, Foreground = Ink, HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 6, 0) };
            g.Children.Add(glyph);
            return g;
        }

        public override void Tick()
        {
            string c = (Shell.Cfg.WeatherCity ?? "").Trim();
            if (c.Length == 0)
            {
                city.Text = "Météo";
                temp.Text = "—";
                label.Text = "Indique ta ville dans les réglages";
                range.Text = "Galet → Bureau";
                glyph.Text = "";
                return;
            }
            if (c != lastCity) { lastCity = c; nextUpdate = DateTime.MinValue; }
            if (DateTime.Now < nextUpdate || loading) return;
            nextUpdate = DateTime.Now.AddMinutes(15);
            Load(c);
        }

        async void Load(string c)
        {
            loading = true;
            try
            {
                ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12;
                var json = new JavaScriptSerializer();
                using (var web = new WebClient { Encoding = System.Text.Encoding.UTF8 })
                {
                    web.Headers[HttpRequestHeader.UserAgent] = "Galet";
                    string geo = await web.DownloadStringTaskAsync("https://geocoding-api.open-meteo.com/v1/search?count=1&language=fr&name=" + Uri.EscapeDataString(c));
                    var g = json.Deserialize<Dictionary<string, object>>(geo);
                    object results;
                    if (!g.TryGetValue("results", out results) || !(results is System.Collections.ArrayList) || ((System.Collections.ArrayList)results).Count == 0)
                    {
                        city.Text = c; temp.Text = "—"; label.Text = "Ville introuvable"; range.Text = "Vérifie l'orthographe dans les réglages";
                        return;
                    }
                    var place = (Dictionary<string, object>)((System.Collections.ArrayList)results)[0];
                    string lat = Convert.ToDouble(place["latitude"]).ToString(CultureInfo.InvariantCulture);
                    string lon = Convert.ToDouble(place["longitude"]).ToString(CultureInfo.InvariantCulture);
                    string name = Convert.ToString(place["name"]);
                    placeName = name; placeLat = lat; placeLon = lon;

                    string fc = await web.DownloadStringTaskAsync("https://api.open-meteo.com/v1/forecast?latitude=" + lat + "&longitude=" + lon +
                        "&current=temperature_2m,weather_code,is_day&daily=temperature_2m_max,temperature_2m_min&timezone=auto&forecast_days=1");
                    var f = json.Deserialize<Dictionary<string, object>>(fc);
                    var cur = (Dictionary<string, object>)f["current"];
                    var daily = (Dictionary<string, object>)f["daily"];
                    double t = Convert.ToDouble(cur["temperature_2m"]);
                    int code = Convert.ToInt32(cur["weather_code"]);
                    bool day = Convert.ToInt32(cur["is_day"]) == 1;
                    double max = Convert.ToDouble(((System.Collections.ArrayList)daily["temperature_2m_max"])[0]);
                    double min = Convert.ToDouble(((System.Collections.ArrayList)daily["temperature_2m_min"])[0]);

                    city.Text = name;
                    temp.Text = Math.Round(t) + "°";
                    WeatherNow.Text = name + "  ·  " + Math.Round(t) + "°  ·  " + Describe(code);
                    label.Text = Describe(code);
                    range.Text = "Max. " + Math.Round(max) + "°  ·  Min. " + Math.Round(min) + "°";
                    glyph.Text = GlyphFor(code, day);
                }
            }
            catch (Exception ex)
            {
                Log.Write("Météo : " + ex.Message);
                label.Text = "Météo indisponible (pas d'Internet ?)";
                nextUpdate = DateTime.Now.AddMinutes(2);
            }
            finally { loading = false; }
        }

        static string Describe(int code)
        {
            if (code == 0) return "Ciel dégagé";
            if (code <= 2) return "Peu nuageux";
            if (code == 3) return "Couvert";
            if (code == 45 || code == 48) return "Brouillard";
            if (code >= 51 && code <= 57) return "Bruine";
            if (code >= 61 && code <= 67) return "Pluie";
            if (code >= 71 && code <= 77) return "Neige";
            if (code >= 80 && code <= 82) return "Averses";
            if (code == 85 || code == 86) return "Averses de neige";
            if (code >= 95) return "Orages";
            return "—";
        }

        static string GlyphFor(int code, bool day)
        {
            if (code == 0) return day ? "" : "";   // soleil / lune
            return "";                                     // nuage (pluie, neige… précisés dans le texte)
        }
    }
}
