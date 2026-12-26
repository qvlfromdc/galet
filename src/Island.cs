using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Effects;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace Galet
{
    /// <summary>
    /// L'encoche : une forme noire collée en haut de l'écran principal, qui s'étire pour montrer ce qui se passe
    /// (musique, téléchargement, limite Claude). Un clic l'ouvre en grand.
    /// Quand une fenêtre occupe le haut de l'écran, elle se réduit à un trait fin pour ne pas couvrir ses onglets.
    /// </summary>
    class Island
    {
        enum Kind { Rest, Music, Download, DownloadDone, Claude, Headset, Volume }

        const double WinW = 560, WinH = 520, CompactH = 32, ThinH = 6, BigW = 364, Pad = 22, ArtBig = 60, ArtSmall = 22, FloatGap = 8;
        const string IconFont = "Segoe Fluent Icons, Segoe MDL2 Assets";
        static readonly Color Blue = Color.FromRgb(0x0A, 0x84, 0xFF), Clay = Color.FromRgb(0xD9, 0x77, 0x57), Green = Color.FromRgb(0x30, 0xD1, 0x58), Red = Color.FromRgb(0xFF, 0x45, 0x3A);
        static readonly FontFamily Face = new FontFamily("Segoe UI Variable Display, Segoe UI");

        [DllImport("user32.dll")] static extern IntPtr WindowFromPoint(Native.POINT p);
        [DllImport("user32.dll")] static extern short GetAsyncKeyState(int key);

        // ------------------------------------------------------------------ Forme

        /// <summary>La forme noire : collée au bord de l'écran (raccords creux en haut) ou flottante (pilule).</summary>
        class Shape : FrameworkElement
        {
            public Geometry Geo = Geometry.Empty;
            public double Line; public Color LineColor; // trait fin : avancée en couleur
            double lineW, lineH;
            public static readonly Pen Edge = MakePen();
            static Pen MakePen() { var p = new Pen(new SolidColorBrush(Color.FromArgb(22, 255, 255, 255)), 1); p.Freeze(); return p; }

            public void Set(double w, double h, bool floating)
            {
                double cx = WinW / 2, l = cx - w / 2, r = cx + w / 2, grow = Math.Max(0, Math.Min(1, (h - CompactH) / 90));
                double round = Math.Min(h * .5, 16 + grow * 24), k = .40; // courbe plus longue qu'un quart de cercle, comme chez Apple
                double ear = Math.Min(9, h * .45), top = floating ? Gap(h) : 0, b = top + h, run = Math.Min(h * .5, round * 1.12);
                var g = new StreamGeometry();
                using (var c = g.Open())
                {
                    if (floating)
                    {
                        c.BeginFigure(new Point(l + run, top), true, true);
                        c.LineTo(new Point(r - run, top), true, true);
                        c.BezierTo(new Point(r - run * k, top), new Point(r, top + run * k), new Point(r, top + run), true, true);
                    }
                    else
                    {
                        c.BeginFigure(new Point(l - ear, -2), true, true);
                        c.LineTo(new Point(r + ear, -2), false, false);
                        c.LineTo(new Point(r + ear, 0), false, false);
                        c.BezierTo(new Point(r + ear * k, 0), new Point(r, ear * k), new Point(r, ear), true, true);
                    }
                    c.LineTo(new Point(r, b - run), true, true);
                    c.BezierTo(new Point(r, b - run * k), new Point(r - run * k, b), new Point(r - run, b), true, true);
                    c.LineTo(new Point(l + run, b), true, true);
                    c.BezierTo(new Point(l + run * k, b), new Point(l, b - run * k), new Point(l, b - run), true, true);
                    if (floating)
                    {
                        c.LineTo(new Point(l, top + run), true, true);
                        c.BezierTo(new Point(l, top + run * k), new Point(l + run * k, top), new Point(l + run, top), true, true);
                    }
                    else
                    {
                        c.LineTo(new Point(l, ear), true, true);
                        c.BezierTo(new Point(l, ear * k), new Point(l - ear * k, 0), new Point(l - ear, 0), true, true);
                    }
                }
                g.Freeze();
                Geo = g; lineW = w; lineH = h; lineY = top;
                InvalidateVisual();
            }
            double lineY;
            /// <summary>Écart avec le bord de l'écran quand elle flotte ; nul quand elle est réduite à un trait.</summary>
            public static double Gap(double h) { return FloatGap * Math.Max(0, Math.Min(1, (h - ThinH) / (CompactH - ThinH))); }

            protected override void OnRender(DrawingContext dc)
            {
                dc.DrawGeometry(Brushes.Black, Edge, Geo);
                if (Line > 0 && lineH < 12)
                {
                    double full = lineW - 12, x = WinW / 2 - full / 2;
                    dc.PushOpacity(Math.Min(1, (12 - lineH) / 4));
                    dc.DrawRoundedRectangle(new SolidColorBrush(LineColor), null, new Rect(x, lineY + 1.5, Math.Max(2, full * Math.Min(1, Line)), 2), 1, 1);
                    dc.Pop();
                }
            }
        }

        /// <summary>Le petit rond qui se détache à droite quand deux choses se passent : une goutte, reliée tant qu'elle est proche.</summary>
        class Drop : FrameworkElement
        {
            static readonly Pen edge = Shape.Edge;
            Geometry geo; bool free;
            public void Set(double from, double cx, double cy, double r, double q)
            {
                if (q <= .01) { if (geo != null) { geo = null; InvalidateVisual(); } return; }
                Geometry g = new EllipseGeometry(new Point(cx, cy), r, r);
                const double cut = .72;
                if (q < cut)
                {
                    double p = q / cut, thin = r * .8 * (1 - p), a = r * (.95 - .5 * p), mid = (from + cx - r * p) / 2;
                    var n = new StreamGeometry();
                    using (var c = n.Open())
                    {
                        c.BeginFigure(new Point(from - 6, cy - a), true, true);
                        c.QuadraticBezierTo(new Point(mid, cy - thin), new Point(cx, cy - r * .85), true, true);
                        c.LineTo(new Point(cx, cy + r * .85), true, true);
                        c.QuadraticBezierTo(new Point(mid, cy + thin), new Point(from - 6, cy + a), true, true);
                    }
                    g = Geometry.Combine(g, n, GeometryCombineMode.Union, null);
                }
                g.Freeze(); geo = g; free = q >= cut;
                InvalidateVisual();
            }
            protected override void OnRender(DrawingContext dc) { if (geo != null) dc.DrawGeometry(Brushes.Black, free ? edge : null, geo); }
        }

        // ------------------------------------------------------------------ État

        readonly Native.RECT mon;
        Window win;
        IntPtr hwnd;
        Shape shape;
        Canvas host;
        Grid compact, root;
        Border art; FrameworkElement wave;            // la pochette et les barres de son voyagent de la petite à la grande forme
        readonly ScaleTransform artScale = new ScaleTransform(1, 1), waveScale = new ScaleTransform(1, 1), zoom = new ScaleTransform(1, 1);
        readonly BlurEffect soft = new BlurEffect { Radius = 0, RenderingBias = RenderingBias.Performance };
        string artKey; Color tone = Colors.White; bool floating; double size = 1, wide = 1; DateTime showUntil;
        StackPanel big;
        readonly ScaleTransform bigScale = new ScaleTransform(1, 1);
        DispatcherTimer tick, away;
        readonly List<Action> live = new List<Action>(); // chiffres à rafraîchir dans le panneau ouvert

        double w = 126, h = CompactH, vw, vh, goalW = 126, goalH = CompactH, openness, freshness = 1;
        bool moving, open, hover, tight, hidden, closed;
        TimeSpan last;
        string compactKey = "", bigKey = "";
        DateTime hoverAt, leftAt, flashUntil, pausedAt;
        double bigH = 200;
        Drop drop; Grid dropIn; Ring dropRing; bool two; double apart, vapart; // le petit rond : 0 dans l'encoche, 1 détaché
        Batteries.Device headset; bool headsetKnown, headsetBusy; int headsetGone; DateTime headsetNext;
        DateTime volUntil; Level volBar; TextBlock volText, volIcon;
        bool seeking;
        Kind flash;
        string flashText = "", lastTrack;
        double lastClaude = -1;

        class Job { public string Name; public double First, Value; public DateTime Since; public int Seen; }
        readonly Dictionary<string, Job> jobs = new Dictionary<string, Job>();

        public Island(Native.RECT monitor) { mon = monitor; }

        public void Start()
        {
            double s = Monitors.Scale(mon);
            shape = new Shape { Width = WinW, Height = WinH };
            host = new Canvas { Width = WinW, Height = WinH };
            compact = new Grid { Height = CompactH };
            art = new Border { Width = ArtBig, Height = ArtBig, CornerRadius = new CornerRadius(14), RenderTransform = artScale, Visibility = Visibility.Collapsed, IsHitTestVisible = false };
            RenderOptions.SetBitmapScalingMode(art, BitmapScalingMode.HighQuality);
            big = new StackPanel { Width = BigW, Opacity = 0, Visibility = Visibility.Collapsed, RenderTransform = bigScale, RenderTransformOrigin = new Point(.5, 0) };
            Canvas.SetLeft(big, (WinW - BigW) / 2);
            host.Children.Add(compact);
            host.Children.Add(big);
            host.Children.Add(art);
            root = new Grid { Width = WinW, Height = WinH, HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top, LayoutTransform = zoom };
            root.Children.Add(shape);
            drop = new Drop { Width = WinW, Height = WinH };
            dropRing = new Ring(20, 2.6, Blue);
            var arrow = Glyph("\uE896", 8.5, Blue); arrow.HorizontalAlignment = HorizontalAlignment.Center;
            dropIn = new Grid { Width = 20, Height = 20, IsHitTestVisible = false, HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top, Opacity = 0, Children = { dropRing, arrow } };
            root.Children.Insert(0, drop); // derrière l'encoche : la goutte en sort
            root.Children.Add(dropIn);
            root.Children.Add(host);
            root.MouseEnter += delegate { hover = true; hoverAt = DateTime.UtcNow; Update(); };
            root.MouseLeave += delegate { hover = false; leftAt = DateTime.UtcNow; Update(); };
            root.MouseLeftButtonUp += delegate { Click(); };
            root.MouseRightButtonUp += delegate { Menu(); };
            root.MouseWheel += delegate (object o, MouseWheelEventArgs e) { e.Handled = true; Wheel(e.Delta); };

            win = new Window
            {
                WindowStyle = WindowStyle.None, AllowsTransparency = true, Background = Brushes.Transparent, ResizeMode = ResizeMode.NoResize,
                ShowInTaskbar = false, ShowActivated = false, Focusable = false, Topmost = true, Title = "Galet — encoche", Content = root,
                Left = mon.left / s + 10, Top = mon.top / s, Width = WinW, Height = WinH, FontFamily = Face,
                Foreground = Brushes.White, FontSize = 12.5
            };
            TextOptions.SetTextFormattingMode(win, TextFormattingMode.Ideal); // net à toutes les tailles, comme sur Mac
            win.SourceInitialized += delegate
            {
                hwnd = new WindowInteropHelper(win).Handle;
                Native.SetWindowLong(hwnd, -20, Native.GetWindowLong(hwnd, -20) | 0x80 /*TOOLWINDOW*/ | 0x08000000 /*NOACTIVATE*/);
            };
            win.Show();
            Read();
            Place();

            lastTrack = Track(); // la musique déjà en cours ne s'annonce pas au démarrage
            NowPlaying.Changed += OnMedia;
            ClaudeUsage.Changed += OnClaude;
            tick = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(250) };
            tick.Tick += delegate { Update(); };
            tick.Start();
            away = new DispatcherTimer(DispatcherPriority.Input) { Interval = TimeSpan.FromMilliseconds(30) };
            away.Tick += delegate { if (!open) away.Stop(); else if (Pressed() && !Inside() && !seeking) { open = false; Update(); } };
            Draw();
            Update();
        }

        void Read()
        {
            var c = Shell.Cfg;
            size = Math.Max(.7, Math.Min(1.6, c.IslandSize <= 0 ? 1 : c.IslandSize));
            wide = Math.Max(.7, Math.Min(1.6, c.IslandWidth <= 0 ? 1 : c.IslandWidth));
            floating = c.IslandShape == "pilule";
            zoom.ScaleX = zoom.ScaleY = size;
        }

        /// <summary>La fenêtre transparente, centrée en haut de l'écran.</summary>
        void Place()
        {
            double s = Monitors.Scale(mon) * size;
            int pw = (int)Math.Round(WinW * s), ph = (int)Math.Round(WinH * s);
            Native.SetWindowPos(hwnd, new IntPtr(-1), (mon.left + mon.right - pw) / 2, mon.top, pw, ph, 0x0010 /*NOACTIVATE*/);
        }

        /// <summary>Taille, largeur ou forme changées dans les réglages : appliquées sur place, et l'encoche se montre un instant.</summary>
        public void Apply()
        {
            double a = size, b = wide; bool f = floating;
            Read();
            if (a == size && b == wide && f == floating) { artKey = null; compactKey = bigKey = ""; Update(); return; } // la couleur a pu changer
            Place();
            showUntil = DateTime.UtcNow.AddSeconds(2.5);
            Draw();
            Update();
        }

        public void Close()
        {
            closed = true;
            if (tick != null) tick.Stop();
            if (away != null) away.Stop();
            NowPlaying.Changed -= OnMedia;
            ClaudeUsage.Changed -= OnClaude;
            Stop();
            compact.Children.Clear(); big.Children.Clear();
            if (win != null) win.Close();
        }

        /// <summary>Jeu ou film en plein écran sur cet écran : l'encoche s'efface.</summary>
        public void ApplyFullscreen(IntPtr screen)
        {
            bool hide = screen != IntPtr.Zero && screen == FullscreenWatch.MonitorOf(mon);
            if (hide == hidden) return;
            hidden = hide;
            if (hide) { open = false; Update(); win.Hide(); }
            else { win.Show(); Native.SetWindowPos(hwnd, new IntPtr(-1), 0, 0, 0, 0, 0x0010 | 1 | 2 /*NOSIZE NOMOVE*/); compactKey = ""; Update(); }
        }

        // ------------------------------------------------------------------ Ce qui se passe

        static bool HasMusic { get { return NowPlaying.Available && !string.IsNullOrEmpty(NowPlaying.Title); } }
        static string Track() { return HasMusic ? NowPlaying.Title + "|" + NowPlaying.Artist : null; }
        static bool HasClaude { get { return ClaudeUsage.Available && !ClaudeUsage.Stale && ClaudeUsage.Session >= 0; } }

        void Flash(Kind k, string text, double seconds)
        {
            flash = k; flashText = text; flashUntil = DateTime.UtcNow.AddSeconds(seconds);
        }

        void OnMedia()
        {
            if (closed) return;
            if (!NowPlaying.IsPlaying) { if (pausedAt == DateTime.MinValue) pausedAt = DateTime.UtcNow; }
            else
            {
                pausedAt = DateTime.MinValue;
                string t = Track();
                if (t != null && t != lastTrack) { lastTrack = t; Flash(Kind.Music, NowPlaying.Title, 3.5); }
            }
            Update();
        }

        void OnClaude()
        {
            if (closed) return;
            double now = HasClaude ? ClaudeUsage.Session : -1;
            foreach (double step in new[] { 95.0, 80.0 })
                if (lastClaude >= 0 && lastClaude < step && now >= step) { Flash(Kind.Claude, "Claude", 5); break; }
            lastClaude = now;
            Update();
        }

        // ---- Volume (molette sur l'encoche)

        int wheel;
        void Wheel(int delta)
        {
            wheel += delta; // pavés tactiles : beaucoup de petits pas
            if (Math.Abs(wheel) < 60) return;
            AudioMixer.Nudge(wheel); wheel = 0;
            ShowVolume();
        }

        void ShowVolume()
        {
            volUntil = DateTime.UtcNow.AddSeconds(1.8);
            if (!open) Flash(Kind.Volume, "", 1.8);
            Update();
            ReadVolume();
        }

        void ReadVolume()
        {
            if (volBar == null) return;
            float v = AudioMixer.MasterVolume; bool off = AudioMixer.MasterMuted;
            if (v < 0) return;
            volBar.Set(off ? 0 : v); volText.Text = Math.Round(v * 100) + " %"; volIcon.Text = AudioMixer.Glyph(v, off);
        }

        FrameworkElement VolumeRow()
        {
            var row = new DockPanel();
            volIcon = Glyph("", 15, Colors.White); volIcon.Width = 26; DockPanel.SetDock(volIcon, System.Windows.Controls.Dock.Left);
            volText = Text("", 13, 1, true); volText.Width = 46; volText.TextAlignment = TextAlignment.Right; DockPanel.SetDock(volText, System.Windows.Controls.Dock.Right);
            volBar = new Level { Height = 6, VerticalAlignment = VerticalAlignment.Center };
            row.Children.Add(volIcon); row.Children.Add(volText); row.Children.Add(volBar);
            ReadVolume();
            return row;
        }

        // ---- Casque Bluetooth

        void WatchHeadset()
        {
            if (headsetBusy || DateTime.UtcNow < headsetNext) return;
            headsetBusy = true;
            System.Threading.Tasks.Task.Run(() => { try { return Batteries.Headsets(); } catch (Exception ex) { Log.Write("Casque : " + ex.Message); return null; } })
                .ContinueWith(t => { headsetBusy = false; headsetNext = DateTime.UtcNow.AddSeconds(3); if (!closed && t.Result != null) OnHeadset(t.Result); }, System.Threading.Tasks.TaskScheduler.FromCurrentSynchronizationContext());
        }

        void OnHeadset(List<Batteries.Device> list)
        {
            var before = headset;
            // Le nouveau venu d'abord, sinon celui qu'on suivait déjà.
            var now = list.FirstOrDefault(d => !headsets.Contains(d.Name)) ?? list.FirstOrDefault(d => before != null && d.Name == before.Name) ?? list.FirstOrDefault();
            if (now == null && before != null && ++headsetGone < 2) return; // une lecture ratée n'est pas une déconnexion
            headsetGone = 0;
            bool fresh = now != null && !headsets.Contains(now.Name);
            headsets.Clear(); foreach (var d in list) headsets.Add(d.Name);
            headset = now;
            if (headsetKnown && fresh) { Flash(Kind.Headset, now.Clean, 6); UiSound.Play("open"); }
            else if (now != null && before != null && now.Name == before.Name && now.Percent >= 0)
            {
                if (before.Percent < 0 && headsetKnown && now.Percent <= 20) Flash(Kind.Headset, now.Clean, 5);
                foreach (int low in new[] { 20, 10 }) if (before.Percent > low && now.Percent <= low) Flash(Kind.Headset, now.Clean, 5);
            }
            headsetKnown = true; // déjà branché au démarrage : pas d'annonce
            Update();
        }
        readonly HashSet<string> headsets = new HashSet<string>();
        static Color Charge(int percent) { return percent >= 0 && percent <= 20 ? Red : Green; }

        void WatchJobs()
        {
            var seen = new HashSet<string>();
            foreach (var e in TaskProgress.Current)
            {
                string id = (e.AppId ?? "") + "|" + e.Name;
                if (!seen.Add(id)) continue;
                Job j;
                if (!jobs.TryGetValue(id, out j)) { if (e.Value >= .999) continue; jobs[id] = j = new Job { First = e.Value, Since = DateTime.UtcNow }; }
                j.Name = (e.Name ?? "").Replace("Navigateur ", ""); j.Seen++;
                if (e.Value < j.Value - .02) { j.First = e.Value; j.Since = DateTime.UtcNow; } // un nouveau fichier commence
                j.Value = e.Value;
            }
            foreach (var id in jobs.Keys.ToList())
            {
                var j = jobs[id];
                if (seen.Contains(id) && j.Value < .999) continue;
                jobs.Remove(id);
                if (j.Seen > 1 && j.Value >= .85) Flash(Kind.DownloadDone, j.Name, 4);
            }
        }

        /// <summary>Une fenêtre touche-t-elle le haut de l'écran sous l'encoche ? (On regarde juste en dessous d'elle.)</summary>
        bool Covered()
        {
            double s = Monitors.Scale(mon) * size;
            IntPtr under = WindowFromPoint(new Native.POINT { x = (mon.left + mon.right) / 2, y = mon.top + (int)(((floating ? FloatGap : 0) + CompactH + 6) * s) });
            under = WindowTracker.RootOf(under);
            if (under == IntPtr.Zero) return false;
            uint pid; Native.GetWindowThreadProcessId(under, out pid);
            if (pid == (uint)System.Diagnostics.Process.GetCurrentProcess().Id) return false;
            string cls = WindowTracker.ClassOf(under);
            if (cls == "Progman" || cls == "WorkerW") return false;
            Native.RECT r;
            return Native.GetWindowRect(under, out r) && r.top < mon.top + 24 * Monitors.Scale(mon);
        }

        Kind Pick()
        {
            var now = DateTime.UtcNow;
            if (now < flashUntil) return flash;
            if (HasMusic && (NowPlaying.IsPlaying || pausedAt != DateTime.MinValue && (now - pausedAt).TotalSeconds < 8)) return Kind.Music;
            if (jobs.Values.Any(j => j.Seen > 1)) return Kind.Download;
            return Kind.Rest;
        }

        void Update()
        {
            if (closed) return;
            try
            {
                var now = DateTime.UtcNow;
                WatchJobs();
                WatchHeadset();
                if (hidden) return;
                if (open && !hover && !seeking && (now - leftAt).TotalSeconds > 12) open = false; // oubliée ouverte
                if (!open) tight = Covered();

                var kind = Pick();
                bool event_ = now < flashUntil || now < showUntil;
                bool near = hover ? (now - hoverAt).TotalMilliseconds > 110 || !tight : (now - leftAt).TotalMilliseconds < 350;
                bool thin = tight && !event_ && !near && !open;

                var job = jobs.Values.Where(j => j.Seen > 1).OrderByDescending(j => j.Value).FirstOrDefault();
                double line = job != null ? Math.Max(.02, job.Value) : 0;
                var lineColor = Blue;
                if (Math.Abs(line - shape.Line) > .002 || lineColor != shape.LineColor) { shape.Line = line; shape.LineColor = lineColor; if (h < 12) shape.InvalidateVisual(); }

                two = job != null && !open && !thin && kind != Kind.Download && kind != Kind.DownloadDone; // la musique garde l'encoche, le téléchargement se détache
                if (two) dropRing.Set(job.Value);
                double cw = BuildCompact(kind, job, hover || near && tight);
                if (open) BuildBig(); else if (openness <= 0 && big.Children.Count > 0) { big.Children.Clear(); live.Clear(); bigKey = ""; big.Visibility = Visibility.Collapsed; }

                if (open) { goalW = BigW; goalH = bigH = big.DesiredSize.Height; }
                else if (thin) { goalW = 110 * wide; goalH = ThinH; }
                else { goalW = Math.Min(WinW - (two ? 110 : 40), cw * wide) + (hover ? 8 : 0); goalH = CompactH + (hover ? 2 : 0); }
                foreach (var a in live.ToArray()) a();
                if (Math.Abs(goalW - w) > .2 || Math.Abs(goalH - h) > .2 || Math.Abs((open ? 1 : 0) - openness) > .001 || freshness < 1 || Math.Abs((two ? 1 : 0) - apart) > .001) Go();
            }
            catch (Exception ex) { Log.Write("Encoche : " + ex.Message); }
        }

        void Click()
        {
            open = !open;
            if (open) { hover = true; flashUntil = DateTime.MinValue; UiSound.Play("open"); Pressed(); away.Start(); }
            Update();
        }

        /// <summary>Un bouton de souris a-t-il servi depuis le dernier appel ? (L'encoche ne prend jamais le focus : Windows ne la prévient pas d'un clic ailleurs.)</summary>
        static bool Pressed()
        {
            bool any = false;
            foreach (int k in new[] { 1, 2, 4 }) if (GetAsyncKeyState(k) != 0) any = true;
            return any;
        }

        bool Inside()
        {
            Native.POINT p; Native.GetCursorPos(out p);
            double s = Monitors.Scale(mon) * size, x = (p.x - (mon.left + mon.right) / 2.0) / s, y = (p.y - mon.top) / s;
            return Math.Abs(x) <= w / 2 + 2 && y <= h + (floating ? FloatGap : 0) + 2 && y >= -2;
        }

        void Menu()
        {
            var cm = new ContextMenu();
            var set = new MenuItem { Header = "Réglages de Galet…" };
            set.Click += delegate { Shell.OpenSettings(); };
            var off = new MenuItem { Header = "Enlever l'encoche" };
            off.Click += delegate { Shell.Cfg.Island = false; Shell.Cfg.Save(); Shell.RebuildExtras(); };
            cm.Items.Add(set); cm.Items.Add(off);
            cm.IsOpen = true;
        }

        // ------------------------------------------------------------------ Mouvement (ressort)

        void Go() { if (moving) return; moving = true; last = TimeSpan.Zero; CompositionTarget.Rendering += Frame; }
        void Stop() { if (!moving) return; moving = false; CompositionTarget.Rendering -= Frame; }

        void Frame(object o, EventArgs e)
        {
            var t = ((RenderingEventArgs)e).RenderingTime;
            if (t == last) return;
            double dt = last == TimeSpan.Zero ? 1 / 120.0 : Math.Min(.05, (t - last).TotalSeconds);
            last = t;
            Step(dt);
        }

        void Step(double dt)
        {
            double k = open ? 235 : 290, c = open ? 23.5 : 29; // ressort d'Apple : départ vif, un seul léger dépassement
            for (double left = dt; left > 0; left -= 1 / 480.0)
            {
                double d = Math.Min(left, 1 / 480.0);
                vw += (k * (goalW - w) - c * vw) * d; w += vw * d;
                vh += (k * (goalH - h) - c * vh) * d; h += vh * d;
                vapart += ((two ? 150 : 260) * ((two ? 1 : 0) - apart) - (two ? 18.5 : 30) * vapart) * d; apart += vapart * d;
            }
            openness += ((open ? 1 : 0) - openness) * (1 - Math.Exp(-dt * (open ? 11 : 18)));
            freshness = Math.Min(1, freshness + dt * 5);
            bool still = Math.Abs(goalW - w) < .15 && Math.Abs(goalH - h) < .15 && Math.Abs(vw) < 2 && Math.Abs(vh) < 2 && Math.Abs((two ? 1 : 0) - apart) < .002 && Math.Abs(vapart) < .02 && Math.Abs((open ? 1 : 0) - openness) < .004 && freshness >= 1;
            if (still) { apart = two ? 1 : 0; vapart = 0; w = goalW; h = goalH; vw = vh = 0; openness = open ? 1 : 0; }
            Draw();
            if (still) { Stop(); if (!open && big.Children.Count > 0) { big.Children.Clear(); live.Clear(); bigKey = ""; big.Visibility = Visibility.Collapsed; } }
        }

        void Draw()
        {
            double hh = Math.Max(3, h), top = floating ? Shape.Gap(hh) : 0;
            shape.Set(w, hh, floating);
            host.Clip = shape.Geo;
            double q2 = Math.Max(0, apart), r2 = (floating ? 16 : 13) * Math.Min(1, .55 + .45 * q2), edge = (WinW + w) / 2;
            double x2 = edge - r2 + q2 * (2 * r2 + (floating ? 7 : 14)), y2 = top + CompactH / 2;
            drop.Set(edge, x2, y2, r2, Math.Min(hh, CompactH) < 20 ? 0 : q2);
            dropIn.Margin = new Thickness(x2 - 10, y2 - 10, 0, 0);
            dropIn.Opacity = Math.Max(0, Math.Min(1, (q2 - .5) / .4)) * (hh < 20 ? 0 : 1);
            double shy = Math.Max(0, Math.Min(1, (hh - 14) / 14)); // rien ne dépasse quand elle est réduite à un trait
            compact.Width = w; Canvas.SetLeft(compact, (WinW - w) / 2); Canvas.SetTop(compact, top + Math.Min(0, hh - CompactH) * .6 + (openness <= 0 ? Math.Max(0, hh - CompactH) / 2 : 0));
            compact.Opacity = Math.Max(0, 1 - openness * 3.5) * freshness * shy;
            compact.IsHitTestVisible = false;
            Canvas.SetTop(big, top);
            big.Opacity = Math.Max(0, Math.Min(1, (openness - .25) / .65));
            big.IsHitTestVisible = open;
            bigScale.ScaleX = bigScale.ScaleY = .86 + .14 * openness;
            soft.Radius = (1 - openness) * 14; // le contenu arrive flou puis devient net
            big.Effect = openness > .985 || openness < .02 ? null : soft;

            // Pochette et barres : une seule pièce qui voyage, suivant le ressort de la forme.
            double q = open || openness > 0 ? Math.Max(0, Math.Min(1.06, (hh - CompactH) / Math.Max(1, bigH - CompactH))) : 0;
            double left = (WinW - w) / 2, small = Math.Max(0, (Math.Min(hh, CompactH + 4) - ArtSmall) / 2);
            double side = ArtSmall + (ArtBig - ArtSmall) * q;
            artScale.ScaleX = artScale.ScaleY = side / ArtBig;
            Canvas.SetLeft(art, left + 8 + (Pad - 8) * q); Canvas.SetTop(art, top + small + (Pad - small) * q);
            art.Opacity = shy;
            if (wave == null) return;
            double ws = .62 + .38 * q, wx = 11 + (Pad - 11) * q;
            waveScale.ScaleX = waveScale.ScaleY = ws;
            Canvas.SetLeft(wave, left + w - wx - WaveW * ws);
            Canvas.SetTop(wave, top + (Math.Min(hh, CompactH + 4) - WaveH * ws) / 2 * (1 - q) + (Pad + (ArtBig - WaveH) / 2) * q);
            wave.Opacity = shy;
        }
        const double WaveW = 27, WaveH = 24;

        /// <summary>Prépare la pochette et les barres (la musique est-elle à montrer, dans la petite ou la grande forme ?).</summary>
        void Media(bool show)
        {
            string key = !show ? "" : Track() + "|" + NowPlaying.IsPlaying + (NowPlaying.Cover != null ? NowPlaying.Cover.GetHashCode() : 0);
            if (key == artKey) return;
            artKey = key;
            art.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
            if (wave != null) { host.Children.Remove(wave); wave = null; }
            if (!show) return;
            tone = Tone(NowPlaying.Cover);
            art.Child = null;
            if (NowPlaying.Cover != null) art.Background = new ImageBrush(NowPlaying.Cover) { Stretch = Stretch.UniformToFill };
            else
            {
                art.Background = new SolidColorBrush(Color.FromRgb(0x2C, 0x2C, 0x2E));
                var g = Glyph("\uEC4F", 28, Colors.White); g.HorizontalAlignment = HorizontalAlignment.Center; art.Child = g;
            }
            wave = Bars(NowPlaying.IsPlaying, tone);
            wave.RenderTransform = waveScale; wave.IsHitTestVisible = false;
            host.Children.Add(wave);
            Draw();
        }

        /// <summary>La couleur vive de la pochette, éclaircie pour rester lisible sur le noir (blanc si elle est grise).</summary>
        static Color Tone(ImageSource cover)
        {
            var src = cover as BitmapSource;
            if (src == null) return Colors.White;
            try
            {
                var small = new FormatConvertedBitmap(new TransformedBitmap(src, new ScaleTransform(24.0 / src.PixelWidth, 24.0 / src.PixelHeight)), PixelFormats.Bgr32, null, 0);
                int n = small.PixelWidth, m = small.PixelHeight; var px = new byte[n * m * 4];
                small.CopyPixels(px, n * 4, 0);
                double r = 0, g = 0, b = 0, sum = 0;
                for (int i = 0; i < px.Length; i += 4)
                {
                    double hi = Math.Max(px[i], Math.Max(px[i + 1], px[i + 2])), lo = Math.Min(px[i], Math.Min(px[i + 1], px[i + 2]));
                    if (hi < 40) continue;
                    double k = Math.Pow((hi - lo) / hi, 2) * hi;
                    r += px[i + 2] * k; g += px[i + 1] * k; b += px[i] * k; sum += k;
                }
                if (sum < 255 * 6) return Colors.White;
                r /= sum; g /= sum; b /= sum;
                double up = 255 / Math.Max(r, Math.Max(g, b)), light = .25;
                r *= up; g *= up; b *= up;
                return Color.FromRgb((byte)(r + (255 - r) * light), (byte)(g + (255 - g) * light), (byte)(b + (255 - b) * light));
            }
            catch { return Colors.White; }
        }

        // ------------------------------------------------------------------ Petite forme

        double BuildCompact(Kind kind, Job job, bool near)
        {
            string right = "", left = ""; double width = 126;
            switch (kind)
            {
                case Kind.Music: bool title = DateTime.UtcNow < flashUntil; left = title ? flashText : ""; width = title ? 290 : 182; break;
                case Kind.Download: left = job == null ? "" : job.Name; width = 200; break;
                case Kind.DownloadDone: left = flashText; right = "Terminé"; width = 240; break;
                case Kind.Claude: left = "Claude"; right = Math.Round(ClaudeUsage.Session) + " %"; width = 196; break;
                case Kind.Headset: left = flashText; right = headset != null && headset.Percent >= 0 ? headset.Percent + " %" : "Connecté"; width = right == "Connecté" ? 240 : 256; break;
                case Kind.Volume: width = 226; break;
                default: right = near ? DateTime.Now.ToString("HH:mm") : ""; break;
            }
            Media(kind == Kind.Music || open && HasMusic || openness > .02 && HasMusic && artKey != "");
            if (kind == Kind.Download && ring != null && job != null) ring.Set(job.Value);
            string key = kind + "|" + left + "|" + right;
            if (key == compactKey) return width;
            compactKey = key;
            freshness = 0;
            compact.Children.Clear();
            ring = null;
            if (kind == Kind.Rest) { var t = Text(right, 13, .95, true); t.HorizontalAlignment = HorizontalAlignment.Center; compact.Children.Add(t); return width; }

            if (kind == Kind.Volume) { var v = VolumeRow(); v.Margin = new Thickness(13, 0, 13, 0); compact.Children.Add(v); return width; }
            var row = new DockPanel { Margin = new Thickness(11, 0, 11, 0) };
            FrameworkElement start = null, end = null;
            if (kind == Kind.Download) { start = Glyph("\uE896", 14, Blue); end = ring = new Ring(18, 2.6, Blue); if (job != null) ring.Set(job.Value); }
            if (kind == Kind.DownloadDone) start = Check(18);
            if (kind == Kind.Claude) { start = ClaudeMark(17); var pc = new Ring(18, 2.6, Clay); pc.Set(ClaudeUsage.Session / 100); end = pc; }
            var paint = kind == Kind.Claude ? Clay : kind == Kind.Headset && headset != null ? Charge(headset.Percent) : Green;
            if (kind == Kind.Headset)
            {
                start = Glyph("\uE7F6", 16, Colors.White);
                Pop(start);
                if (headset != null && headset.Percent >= 0) { var r = new Ring(20, 2.8, paint); r.Fill(headset.Percent / 100.0); end = r; }
            }
            if (kind == Kind.DownloadDone || kind == Kind.Claude || kind == Kind.Headset)
            {
                var t = Text(right, 13, 1, true); t.Foreground = new SolidColorBrush(paint);
                if (end == null) end = t; else { var both = new StackPanel { Orientation = Orientation.Horizontal }; t.Margin = new Thickness(0, 0, 7, 0); both.Children.Add(t); both.Children.Add(end); end = both; }
            }
            if (start != null) { DockPanel.SetDock(start, System.Windows.Controls.Dock.Left); row.Children.Add(start); }
            if (end != null) { end.VerticalAlignment = VerticalAlignment.Center; DockPanel.SetDock(end, System.Windows.Controls.Dock.Right); row.Children.Add(end); }
            var mid = Text(left, 13, 1, true); mid.Margin = kind == Kind.Music ? new Thickness(27, 0, 26, 0) : new Thickness(8, 0, 8, 0);
            row.Children.Add(mid);
            compact.Children.Add(row);
            return width;
        }
        Ring ring;

        // ------------------------------------------------------------------ Grande forme

        void BuildBig()
        {
            var list = jobs.Where(j => j.Value.Seen > 1).Take(2).ToList();
            string key = Track() + "|" + NowPlaying.IsPlaying + (NowPlaying.Cover != null ? NowPlaying.Cover.GetHashCode() : 0) + "|" + string.Join(",", list.Select(j => j.Key).ToArray()) + "|" + HasClaude + "|" + (headset == null ? "" : headset.Name + (headset.Percent < 0) + Charge(headset.Percent)) + "|" + (DateTime.UtcNow < volUntil);
            if (key == bigKey) return;
            bigKey = key;
            live.Clear();
            big.Children.Clear();
            big.Visibility = Visibility.Visible;
            if (HasMusic) Add(MusicPart()); else if (list.Count == 0) Add(DatePart());
            foreach (var j in list) Add(JobPart(j.Key));
            if (headset != null) Add(HeadsetPart());
            if (HasClaude) Add(ClaudePart());
            if (DateTime.UtcNow < volUntil) Add(VolumeRow());
            big.Children.Add(new Border { Height = Pad });
            foreach (var a in live) a();
            big.Measure(new Size(BigW, 2000));
        }

        void Add(FrameworkElement part)
        {
            part.Margin = new Thickness(Pad, big.Children.Count == 0 ? Pad : 20, Pad, 0);
            big.Children.Add(part);
        }

        FrameworkElement DatePart()
        {
            var row = new DockPanel();
            var c = Text("", 40, 1, true); c.Margin = new Thickness(0, -8, 0, -6);
            live.Add(delegate { c.Text = DateTime.Now.ToString("HH:mm"); });
            DockPanel.SetDock(c, System.Windows.Controls.Dock.Right);
            row.Children.Add(c);
            var fr = CultureInfo.GetCultureInfo("fr-FR");
            string d = DateTime.Now.ToString("dddd", fr);
            var names = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            names.Children.Add(Text(char.ToUpper(d[0]) + d.Substring(1), 16, 1, true));
            names.Children.Add(Text(DateTime.Now.ToString("d MMMM", fr), 14, .55, false));
            row.Children.Add(names);
            return row;
        }

        FrameworkElement MusicPart()
        {
            var all = new StackPanel();
            var names = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(ArtBig + 14, 0, WaveW + 14, 0) };
            names.Children.Add(Text(NowPlaying.Title, 16, 1, true));
            var by = Text(string.IsNullOrEmpty(NowPlaying.Artist) ? NowPlaying.App : NowPlaying.Artist, 14, .55, false); by.Margin = new Thickness(0, 1, 0, 0);
            names.Children.Add(by);
            all.Children.Add(new Grid { Height = ArtBig, Children = { names } });

            var line = new Grid { Margin = new Thickness(0, 6, 0, -8), Height = 30 };
            line.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(42) });
            line.ColumnDefinitions.Add(new ColumnDefinition());
            line.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(46) });
            var from = Text("", 12, .5, true); var to = Text("", 12, .5, true); to.HorizontalAlignment = HorizontalAlignment.Right;
            var bar = SeekBar(line, from, to);
            Grid.SetColumn(bar, 1); Grid.SetColumn(to, 2);
            line.Children.Add(from); line.Children.Add(bar); line.Children.Add(to);
            all.Children.Add(line);
            live.Add(delegate
            {
                double len = NowPlaying.Length, at = Math.Max(0, Math.Min(len, NowPlaying.Position));
                line.Visibility = len > 0 ? Visibility.Visible : Visibility.Collapsed;
                if (len <= 0 || seeking) return;
                ((Level)((Grid)bar).Children[0]).Set(at / len);
                from.Text = Clock(at); to.Text = "-" + Clock(len - at);
            });

            var keys = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 8, 0, -8) };
            keys.Children.Add(Key("M13,1 L13,17 L1.5,9 Z M26,1 L26,17 L14.5,9 Z", 27, NowPlaying.Previous, "Précédent"));
            keys.Children.Add(Key(NowPlaying.IsPlaying ? "M3,2 L3,24 M13,2 L13,24" : "M3,2 L3,24 L21,13 Z", NowPlaying.IsPlaying ? 16 : 23, NowPlaying.PlayPause, "Lecture / pause"));
            keys.Children.Add(Key("M1,1 L1,17 L12.5,9 Z M14,1 L14,17 L25.5,9 Z", 27, NowPlaying.Next, "Suivant"));
            all.Children.Add(keys);
            return all;
        }

        /// <summary>La barre du morceau : un clic y saute, on peut aussi la tenir et glisser. Elle grossit sous la souris.</summary>
        FrameworkElement SeekBar(Grid line, TextBlock from, TextBlock to)
        {
            var bar = new Level { Height = 6, VerticalAlignment = VerticalAlignment.Center };
            var hit = new Grid { Background = Brushes.Transparent, Children = { bar } };
            System.Windows.Automation.AutomationProperties.SetName(hit, "Avancer dans le morceau");
            Action<double> grow = v => bar.BeginAnimation(FrameworkElement.HeightProperty, new DoubleAnimation(v, new Duration(TimeSpan.FromMilliseconds(180))) { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } });
            double at = 0;
            Action<MouseEventArgs> move = e =>
            {
                double len = NowPlaying.Length;
                at = Math.Max(0, Math.Min(1, e.GetPosition(hit).X / Math.Max(1, hit.ActualWidth)));
                bar.Set(at); from.Text = Clock(at * len); to.Text = "-" + Clock(len - at * len);
            };
            hit.MouseEnter += delegate { hit.Cursor = NowPlaying.CanSeek ? Cursors.Hand : null; if (NowPlaying.CanSeek) grow(10); };
            hit.MouseLeave += delegate { if (!seeking) grow(6); };
            hit.MouseLeftButtonDown += delegate (object o, MouseButtonEventArgs e) { e.Handled = true; if (!NowPlaying.CanSeek) return; seeking = true; hit.CaptureMouse(); move(e); };
            hit.MouseMove += delegate (object o, MouseEventArgs e) { if (seeking) move(e); };
            hit.MouseLeftButtonUp += delegate (object o, MouseButtonEventArgs e)
            {
                e.Handled = true;
                if (!seeking) return;
                move(e); NowPlaying.Seek(at * NowPlaying.Length);
                hit.ReleaseMouseCapture();
            };
            hit.LostMouseCapture += delegate { seeking = false; Pressed(); if (!hit.IsMouseOver) grow(6); };
            return hit;
        }

        static string Clock(double seconds)
        {
            var t = TimeSpan.FromSeconds(Math.Floor(seconds));
            return t.TotalHours >= 1 ? (int)t.TotalHours + ":" + t.Minutes.ToString("00") + ":" + t.Seconds.ToString("00") : t.Minutes + ":" + t.Seconds.ToString("00");
        }

        FrameworkElement JobPart(string id)
        {
            var r = new Ring(46, 4.5, Blue) { VerticalAlignment = VerticalAlignment.Center };
            var pc = Text("", 13, 1, true); pc.HorizontalAlignment = HorizontalAlignment.Center;
            var sub = Text("", 14, .55, false);
            Job first; jobs.TryGetValue(id, out first);
            live.Add(delegate
            {
                Job j; if (!jobs.TryGetValue(id, out j)) return;
                double spent = (DateTime.UtcNow - j.Since).TotalSeconds, did = j.Value - j.First;
                double sec = spent > 4 && did > .03 ? spent * (1 - j.Value) / did : -1;
                sub.Text = sec < 0 || sec > 36000 ? "En cours" : sec < 60 ? "Moins d'une minute" : sec < 5400 ? "Encore " + Math.Round(sec / 60) + " min" : "Encore " + Math.Round(sec / 3600) + " h";
                pc.Text = Math.Round(j.Value * 100).ToString();
                r.Set(j.Value);
            });
            return Ringed(r, pc, first == null ? "" : first.Name, sub);
        }

        static FrameworkElement Ringed(Ring r, FrameworkElement inside, string title, TextBlock sub)
        {
            var row = new DockPanel();
            var left = new Grid { Width = 46, Height = 46 };
            left.Children.Add(r); left.Children.Add(inside);
            DockPanel.SetDock(left, System.Windows.Controls.Dock.Left);
            row.Children.Add(left);
            var names = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(13, 0, 0, 0) };
            names.Children.Add(Text(title, 15, 1, true)); names.Children.Add(sub);
            row.Children.Add(names);
            return row;
        }

        FrameworkElement HeadsetPart()
        {
            var r = new Ring(46, 4.5, Charge(headset.Percent)) { VerticalAlignment = VerticalAlignment.Center };
            var icon = Glyph("\uE7F6", 18, Colors.White); icon.HorizontalAlignment = HorizontalAlignment.Center;
            var sub = Text("", 14, .55, false);
            live.Add(delegate { if (headset == null) return; r.Set(headset.Percent / 100.0); sub.Text = headset.Percent < 0 ? "Connecté" : headset.Percent + " %"; });
            return Ringed(r, icon, headset.Clean, sub);
        }

        FrameworkElement ClaudePart()
        {
            var row = new Grid();
            foreach (bool week in new[] { false, true })
            {
                bool wk = week;
                if (wk && ClaudeUsage.Week < 0) continue;
                row.ColumnDefinitions.Add(new ColumnDefinition());
                var r = new Ring(46, 4.5, Clay); var mark = ClaudeMark(19); mark.HorizontalAlignment = HorizontalAlignment.Center;
                var sub = Text("", 14, .55, false);
                live.Add(delegate { double v = Math.Max(0, Math.Min(100, wk ? ClaudeUsage.Week : ClaudeUsage.Session)); r.Set(v / 100); sub.Text = Math.Round(v) + " %"; });
                var one = Ringed(r, mark, wk ? "Semaine" : "Session", sub);
                Grid.SetColumn(one, wk ? 1 : 0);
                row.Children.Add(one);
            }
            return row;
        }

        // ------------------------------------------------------------------ Petites pièces

        static TextBlock Text(string s, double size, double opacity, bool strong)
        {
            return new TextBlock
            {
                Text = s ?? "", FontSize = size, FontWeight = strong ? FontWeights.SemiBold : FontWeights.Normal, TextTrimming = TextTrimming.CharacterEllipsis,
                Foreground = new SolidColorBrush(Color.FromArgb((byte)(255 * opacity), 255, 255, 255)), VerticalAlignment = VerticalAlignment.Center
            }.Digits();
        }

        static TextBlock Glyph(string ch, double size, Color c)
        {
            return new TextBlock { Text = ch, FontFamily = new FontFamily(IconFont), FontSize = size, Foreground = new SolidColorBrush(c), VerticalAlignment = VerticalAlignment.Center };
        }

        /// <summary>Barre de niveau arrondie (volume, avancée du morceau).</summary>
        class Level : FrameworkElement
        {
            static readonly Brush back = Ink(52), front = Ink(235);
            static Brush Ink(byte a) { var b = new SolidColorBrush(Color.FromArgb(a, 255, 255, 255)); b.Freeze(); return b; }
            double value;
            public void Set(double v) { v = Math.Max(0, Math.Min(1, v)); if (Math.Abs(v - value) < .0005) return; value = v; InvalidateVisual(); }
            protected override void OnRender(DrawingContext dc)
            {
                double w = ActualWidth, h = ActualHeight, r = h / 2;
                var all = new RectangleGeometry(new Rect(0, 0, w, h), r, r); all.Freeze();
                dc.PushClip(all);
                dc.DrawRectangle(back, null, new Rect(0, 0, w, h));
                if (value > 0) dc.DrawRoundedRectangle(front, null, new Rect(-h, 0, w * value + h, h), r, r);
                dc.Pop();
            }
        }

        /// <summary>L'icône arrive avec un petit rebond.</summary>
        static void Pop(FrameworkElement e)
        {
            var s = new ScaleTransform(1, 1); e.RenderTransform = s; e.RenderTransformOrigin = new Point(.5, .5);
            var a = new DoubleAnimation(.3, 1, new Duration(TimeSpan.FromMilliseconds(520))) { EasingFunction = new BackEase { Amplitude = .7, EasingMode = EasingMode.EaseOut } };
            s.BeginAnimation(ScaleTransform.ScaleXProperty, a); s.BeginAnimation(ScaleTransform.ScaleYProperty, a);
        }

        /// <summary>Anneau de progression, comme les jauges d'iOS.</summary>
        class Ring : FrameworkElement
        {
            readonly double thick; readonly Pen track, pen; double value = -1;
            public Ring(double size, double thick, Color c)
            {
                Width = Height = size; this.thick = thick;
                track = new Pen(new SolidColorBrush(Color.FromArgb(70, c.R, c.G, c.B)), thick); track.Freeze();
                pen = new Pen(new SolidColorBrush(c), thick) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round }; pen.Freeze();
            }
            public void Set(double v) { v = Math.Max(0, Math.Min(1, v)); if (Math.Abs(v - value) < .002) return; value = v; InvalidateVisual(); }
            /// <summary>L'anneau se remplit de zéro jusqu'à la valeur.</summary>
            public void Fill(double v)
            {
                BeginAnimation(AmountProperty, new DoubleAnimation(0, v, new Duration(TimeSpan.FromMilliseconds(900))) { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } });
            }
            static readonly DependencyProperty AmountProperty = DependencyProperty.Register("Amount", typeof(double), typeof(Ring), new PropertyMetadata(-1.0, (d, e) => ((Ring)d).Set((double)e.NewValue)));
            protected override void OnRender(DrawingContext dc)
            {
                double r = (Width - thick) / 2, m = Width / 2;
                dc.DrawEllipse(null, track, new Point(m, m), r, r);
                if (value >= .999) { dc.DrawEllipse(null, pen, new Point(m, m), r, r); return; }
                if (value <= 0) return;
                double a = value * 2 * Math.PI;
                var g = new StreamGeometry();
                using (var c = g.Open()) { c.BeginFigure(new Point(m, m - r), false, false); c.ArcTo(new Point(m + r * Math.Sin(a), m - r * Math.Cos(a)), new Size(r, r), 0, value > .5, SweepDirection.Clockwise, true, true); }
                g.Freeze();
                dc.DrawGeometry(null, pen, g);
            }
        }

        static FrameworkElement Check(double size)
        {
            var g = new Grid { Width = size, Height = size, VerticalAlignment = VerticalAlignment.Center };
            g.Children.Add(new System.Windows.Shapes.Ellipse { Fill = new SolidColorBrush(Green) });
            g.Children.Add(new System.Windows.Shapes.Path { Data = Geometry.Parse("M5,9.3 L8,12.2 L13,6.4"), Stroke = Brushes.Black, StrokeThickness = 2, StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round, StrokeLineJoin = PenLineJoin.Round });
            return g;
        }

        static FrameworkElement ClaudeMark(double size)
        {
            if (ClaudeUsage.Logo != null) return new Image { Source = ClaudeUsage.Logo, Width = size, Height = size, VerticalAlignment = VerticalAlignment.Center };
            return new System.Windows.Shapes.Ellipse { Width = size * .7, Height = size * .7, Fill = new SolidColorBrush(Clay), VerticalAlignment = VerticalAlignment.Center };
        }

        /// <summary>Petites barres de son, de la couleur de la pochette : elles dansent pendant la lecture, à plat en pause.</summary>
        static FrameworkElement Bars(bool playing, Color c)
        {
            var row = new StackPanel { Orientation = Orientation.Horizontal, Height = WaveH, Width = WaveW };
            var ink = new SolidColorBrush(c); ink.Freeze();
            double[] speed = { 430, 360, 520, 400, 470, 390 }, low = { .22, .35, .3, .42, .25, .2 }, top = { .55, .85, 1, .8, .95, .5 };
            for (int i = 0; i < 6; i++)
            {
                var st = new ScaleTransform(1, playing ? .5 : .13);
                row.Children.Add(new Border { Width = 2.8, Height = WaveH, CornerRadius = new CornerRadius(1.4), Background = ink, Margin = new Thickness(i == 0 ? 0 : 2, 0, 0, 0), RenderTransform = st, RenderTransformOrigin = new Point(.5, .5) });
                if (!playing) continue;
                var a = new DoubleAnimation(low[i], top[i], new Duration(TimeSpan.FromMilliseconds(speed[i]))) { AutoReverse = true, RepeatBehavior = RepeatBehavior.Forever, BeginTime = TimeSpan.FromMilliseconds(-170 * i), EasingFunction = new SineEase { EasingMode = EasingMode.EaseInOut } };
                Timeline.SetDesiredFrameRate(a, 30); // discret : inutile de dessiner à 144 images/s
                st.BeginAnimation(ScaleTransform.ScaleYProperty, a);
            }
            return row;
        }

        /// <summary>Touche de lecture : symbole plein aux angles doux, qui s'enfonce sous le clic.</summary>
        FrameworkElement Key(string path, double width, Action act, string tip)
        {
            bool bars = !path.Contains("Z");
            var icon = new System.Windows.Shapes.Path
            {
                Data = Geometry.Parse(path), Fill = bars ? null : Brushes.White, Stroke = Brushes.White, StrokeThickness = bars ? 5.5 : 2.4, StrokeLineJoin = PenLineJoin.Round,
                StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, Width = width
            };
            var push = new ScaleTransform(1, 1);
            var b = new Border { Width = 46, Height = 46, CornerRadius = new CornerRadius(23), Background = Brushes.Transparent, Child = icon, Margin = new Thickness(13, 0, 13, 0), Cursor = Cursors.Hand, RenderTransform = push, RenderTransformOrigin = new Point(.5, .5) };
            System.Windows.Automation.AutomationProperties.SetName(b, tip);
            var hot = new SolidColorBrush(Color.FromArgb(32, 255, 255, 255));
            Action<double, int> to = (v, ms) => { var a = new DoubleAnimation(v, new Duration(TimeSpan.FromMilliseconds(ms))) { EasingFunction = new BackEase { Amplitude = v < 1 ? 0 : .5, EasingMode = EasingMode.EaseOut } }; push.BeginAnimation(ScaleTransform.ScaleXProperty, a); push.BeginAnimation(ScaleTransform.ScaleYProperty, a); };
            b.MouseEnter += delegate { b.Background = hot; };
            b.MouseLeave += delegate { b.Background = Brushes.Transparent; to(1, 200); };
            b.MouseLeftButtonDown += delegate { to(.84, 90); };
            b.MouseLeftButtonUp += delegate (object o, MouseButtonEventArgs e) { e.Handled = true; to(1, 320); act(); Update(); };
            return b;
        }
    }

    static class IslandText
    {
        /// <summary>Chiffres de même largeur : un pourcentage ou une heure qui change ne fait pas trembler le texte.</summary>
        public static TextBlock Digits(this TextBlock t) { Typography.SetNumeralAlignment(t, FontNumeralAlignment.Tabular); return t; }
    }
}
