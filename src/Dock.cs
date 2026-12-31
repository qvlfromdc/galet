using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Linq;
using System.Net.NetworkInformation;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Threading;
using Microsoft.Win32;
using Forms = System.Windows.Forms;

namespace Galet
{
    enum ItemKind { Launcher, Separator, App, Status, Media, Claude, Trash }

    class DockItem
    {
        public ItemKind Kind;
        public string Key;
        public PinnedApp Pinned;
        public string ExePath;
        public string Name;
        public List<AppWindow> Windows = new List<AppWindow>();

        public FrameworkElement Visual;
        public ScaleTransform Scale;
        public Border Badge;
        public TextBlock BadgeText;
        public Grid Ring;
        public System.Windows.Shapes.Path RingArc;
        public double RingValue = -2;
        public Border Indicator;
        public LiveIcon Live; // icône qui bouge au survol (Galet)

        public double Width;
        public double BaseCenter;
        public double X;
        public double S = 1, Target = 1;
        public double BounceT = -1;
        public RotateTransform Rot;
        public double IndW, IndTarget;   // largeur du point sous l'icône (animée)
        public double HopT = -1;         // petit sautillement de notification
        public int LastBadgeKey = -1;
        public bool Active;
    }

    /// <summary>Couleurs du thème clair / sombre.</summary>
    class Palette
    {
        public bool Dark;
        public uint AcrylicTint; // AABBGGRR
        public Color Ink, Hairline, Highlight, Accent, OpenDot, Separator, LauncherTile, PanelTint;
        /// <summary>Fond des panneaux qui s'ouvrent au-dessus du dock (volume, menu, notifications…).</summary>
        public Color PanelBg;
        public Color TooltipBg, TooltipBorder, LauncherCenter, MenuBg, MenuBorder, MenuHover;
        public double ShadowOpacity;

        static Color C(byte r, byte g, byte b, double a) { return Color.FromArgb((byte)Math.Round(a * 255), r, g, b); }

        public static Palette Light()
        {
            return new Palette
            {
                Dark = false,
                AcrylicTint = 0x55FFFFFF, PanelBg = Color.FromArgb(140, 250, 250, 252),
                Ink = C(28, 28, 34, 1), Hairline = C(0, 0, 0, .08), Highlight = C(255, 255, 255, .75),
                Accent = C(47, 107, 255, 1), OpenDot = C(0, 0, 0, .55), Separator = C(0, 0, 0, .10),
                LauncherTile = C(255, 255, 255, .55), PanelTint = C(255, 255, 255, .40),
                TooltipBg = C(250, 250, 252, .94), TooltipBorder = C(0, 0, 0, .06), LauncherCenter = C(255, 255, 255, 1),
                MenuBg = C(249, 249, 251, .98), MenuBorder = C(0, 0, 0, .08), MenuHover = C(0, 0, 0, .06),
                ShadowOpacity = .22
            };
        }

        public static Palette DarkMode()
        {
            return new Palette
            {
                Dark = true,
                AcrylicTint = 0x99201616, PanelBg = Color.FromArgb(150, 22, 22, 26),
                Ink = C(242, 242, 247, 1), Hairline = C(255, 255, 255, .10), Highlight = C(255, 255, 255, .10),
                Accent = C(138, 180, 255, 1), OpenDot = C(255, 255, 255, .75), Separator = C(255, 255, 255, .14),
                LauncherTile = C(255, 255, 255, .08), PanelTint = C(18, 18, 28, .52),
                TooltipBg = C(38, 38, 48, .96), TooltipBorder = C(255, 255, 255, .10), LauncherCenter = C(27, 27, 38, 1),
                MenuBg = C(36, 36, 46, .98), MenuBorder = C(255, 255, 255, .10), MenuHover = C(255, 255, 255, .08),
                ShadowOpacity = .5
            };
        }
    }

    partial class Dock : Heartbeat.IPatient
    {
        // ---- Dimensions (en pixels logiques)
        const double Slot = 52, IconSize = 48, Gap = 10, PadX = 12, PadTop = 9, IndGap = 5, IndH = 4, PadBottom = 5;
        const double Radius = 24, SideMargin = 40, OverlayH = 170, BottomGap = 12, StatusWidth = 116;
        static double PanelH { get { return PadTop + Slot + IndGap + IndH + PadBottom; } }

        const string IconFont = "Segoe Fluent Icons, Segoe MDL2 Assets";
        static readonly FontFamily UiFont = new FontFamily("Segoe UI Variable Display, Segoe UI");

        readonly Application app;
        static GaletConfig cfg { get { return Shell.Cfg; } }
        Palette P;
        readonly Native.RECT targetMonitor;
        public bool FullscreenHidden { get { return fullscreenHidden; } }

        /// <summary>Comme la barre des tâches Windows : caché tant qu'une appli est en plein écran sur CET écran.</summary>
        public void ApplyFullscreen(IntPtr fullscreenMonitor)
        {
            if (overlay == null) return;
            bool hide = fullscreenMonitor != IntPtr.Zero && fullscreenMonitor == FullscreenWatch.MonitorOf(targetMonitor);
            if (hide == fullscreenHidden) return;
            fullscreenHidden = hide;
            if (hide) { ClosePreview(); overlay.Visibility = Visibility.Hidden; }
            else
            {
                overlay.Visibility = Visibility.Visible;
                // Un jeu a pu passer au-dessus de tout : on se remet au premier plan, sans prendre le focus.
                overlay.Topmost = false;
                overlay.Topmost = true;
                PositionAppBar();
            }
        }

        /// <summary>
        /// Le dock doit toujours être là : si une fenêtre l'a fait passer derrière, ou si Windows l'a masqué (bureau affiché,
        /// Explorateur, pilote graphique…), il revient tout seul, sans prendre le focus.
        /// </summary>
        System.Windows.Shapes.Rectangle pulse;
        static readonly SolidColorBrush PulseOn = Frozen(Color.FromArgb(1, 255, 0, 0)), PulseOff = Frozen(Color.FromArgb(1, 0, 0, 255));

        public IntPtr Beat(bool phase)
        {
            if (pulse == null || fullscreenHidden || overlay == null || !overlay.IsVisible) return IntPtr.Zero;
            pulse.Fill = phase ? PulseOn : PulseOff;
            return backHwnd;
        }

        void StayOnTop()
        {
            if (overlay == null || fullscreenHidden || backHwnd == IntPtr.Zero) return;
            bool visible = Native.IsWindowVisible(backHwnd), top = (Native.GetWindowLong(backHwnd, Native.GWL_EXSTYLE) & 8 /*TOPMOST*/) != 0;
            if (visible && top && !Native.IsIconic(backHwnd)) return;
            Log.Write("Dock remis en place (" + (visible ? "" : "masqué ") + (top ? "" : "passé derrière") + ").");
            if (Native.IsIconic(backHwnd)) Native.ShowWindow(backHwnd, 4 /*SHOWNOACTIVATE*/);
            overlay.Visibility = Visibility.Visible;
            Native.SetWindowPos(backHwnd, new IntPtr(-1) /*TOPMOST*/, 0, 0, 0, 0, 0x1 | 0x2 | 0x10 | 0x40 /*NOSIZE|NOMOVE|NOACTIVATE|SHOWWINDOW*/);
        }

        Window overlay;
        IntPtr backHwnd;
        Canvas root, itemsLayer;
        Grid shadowHost;
        Border shadowRect, glassLayer, panelFrame, panelHighlight, tooltip;
        Native.RECT monitorPx;
        string glassKey;
        TextBlock tooltipText;

        List<DockItem> items = new List<DockItem>();
        string signature = "";
        double panelW, panelTop;

        double mouseX;
        bool mouseInside;
        DockItem hovered;
        LiveIcon liveIcon; // celle qui bouge en ce moment

        // Glisser-déposer pour réorganiser les icônes
        DockItem dragCandidate, dragItem;
        Point dragStart;
        double dragOffset;
        bool dragging;
        double settle; // durée restante pendant laquelle les icônes glissent vers leur place
        bool rendering;
        TimeSpan lastFrame = TimeSpan.Zero;

        DispatcherTimer refreshTimer, clockTimer;
        uint appBarMsg;
        bool appBarRegistered, fullscreenHidden;
        int dockBottomPx, dockCenterPx;

        TextBlock wifiGlyph, batteryGlyph;
        Run timeRun, dateRun;

        public Dock(Application app, Native.RECT monitor)
        {
            this.app = app;
            targetMonitor = monitor;
            monitorPx = monitor;
            P = ResolveTheme();
        }

        // ================================================================== Démarrage / arrêt

        public void Start()
        {
            ApplyMenuResources();

            BuildOverlay();
            overlay.Show();
            RegisterAppBar();

            Refresh();

            refreshTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(400) };
            refreshTimer.Tick += delegate { StayOnTop(); Refresh(); };
            refreshTimer.Start();

            clockTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
            clockTimer.Tick += delegate { UpdateStatus(); };
            clockTimer.Start();

            NowPlaying.Changed += OnNowPlayingChanged;
            ClaudeUsage.Changed += OnClaudeChanged;
            Heartbeat.Add(this);
        }

        /// <summary>Ferme ce dock (Galet continue de tourner sur les autres écrans).</summary>
        public void Close()
        {
            Heartbeat.Remove(this);
            try
            {
                if (refreshTimer != null) refreshTimer.Stop();
                if (clockTimer != null) clockTimer.Stop();
                NowPlaying.Changed -= OnNowPlayingChanged;
                ClaudeUsage.Changed -= OnClaudeChanged;
                CloseVolume();
                CloseStart();
                CloseTray();
                CloseQuick();
                CloseNotifs();
                CloseClipboard();
                CloseFolder();
                if (previewTimer != null) previewTimer.Stop();
                ClosePreview();
                if (rendering) { CompositionTarget.Rendering -= OnFrame; rendering = false; }
                UnregisterAppBar();
                if (overlay != null) overlay.Close();
            }
            catch (Exception ex) { Log.Write("Fermeture du dock : " + ex); }
        }

        /// <summary>Appelé par Shell quand un réglage Windows change (fond d'écran, thème).</summary>
        public void OnPreferenceChanged(UserPreferenceCategory category)
        {
            if (category == UserPreferenceCategory.Desktop || category == UserPreferenceCategory.General)
            {
                Glass.Invalidate();
                glassKey = null;
                UpdateGlass();
            }
            var np = ResolveTheme();
            if (np.Dark == P.Dark && np.Accent == P.Accent && np.PanelTint == P.PanelTint) return;
            P = np;
            ApplyMenuResources();
            ApplyPanelColors();
            Invalidate();
        }

        /// <summary>La configuration a changé (ordre, épinglage…) : on reconstruit le contenu.</summary>
        public void Invalidate()
        {
            if (root != null && Math.Abs(WantedZoom - chosenZoom) > 0.001)
            {
                ApplyZoom();
                glassKey = null;
                PositionAppBar(); // nouvelle hauteur réservée en bas de l'écran
            }
            signature = "";
            Refresh();
        }

        public void Reposition(bool askSystem) { if (askSystem) PositionAppBar(); else Reposition(); }

        Palette ResolveTheme()
        {
            var p = ResolveBaseTheme();
            p.Accent = Accent.Get(cfg.AccentColor, p.Dark); // couleur d'accent choisie (ou celle de Windows)
            if (cfg.WallpaperTint) TintFromWallpaper(p);
            return p;
        }

        /// <summary>Le verre du dock et des panneaux prend la teinte dominante du fond d'écran (assombrie ou éclaircie selon le thème).</summary>
        static void TintFromWallpaper(Palette p)
        {
            Color[] wp = null;
            try { wp = Accent.WallpaperColors(); } catch { }
            if (wp == null || wp.Length == 0) return;
            Color w = p.Dark ? Accent.Mix(wp[0], Colors.Black, 0.74) : Accent.Mix(wp[0], Colors.White, 0.80);
            double k = p.Dark ? 0.62 : 0.55;
            Color t = Accent.Mix(p.PanelTint, w, k); t.A = p.PanelTint.A; p.PanelTint = t;
            Color b = Accent.Mix(p.PanelBg, w, k); b.A = p.PanelBg.A; p.PanelBg = b;
            uint a = p.AcrylicTint >> 24;
            Color old = Color.FromRgb((byte)(p.AcrylicTint & 0xFF), (byte)((p.AcrylicTint >> 8) & 0xFF), (byte)((p.AcrylicTint >> 16) & 0xFF));
            Color ac = Accent.Mix(old, w, k);
            p.AcrylicTint = (a << 24) | ((uint)ac.B << 16) | ((uint)ac.G << 8) | ac.R;
        }

        Palette ResolveBaseTheme()
        {
            string t = (cfg.Theme ?? "auto").ToLowerInvariant();
            if (t == "dark") return Palette.DarkMode();
            if (t == "light") return Palette.Light();
            try
            {
                using (var k = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize"))
                {
                    object v = k == null ? null : k.GetValue("AppsUseLightTheme");
                    if (v is int && (int)v == 0) return Palette.DarkMode();
                }
            }
            catch { }
            return Palette.Light();
        }

        void ApplyMenuResources()
        {
            app.Resources["MenuBg"] = Frozen(P.MenuBg);
            app.Resources["MenuBorder"] = Frozen(P.MenuBorder);
            app.Resources["MenuInk"] = Frozen(P.Ink);
            app.Resources["MenuHover"] = Frozen(P.MenuHover);
            app.Resources["MenuSep"] = Frozen(P.Separator);
        }

        static SolidColorBrush Frozen(Color c)
        {
            var b = new SolidColorBrush(c);
            b.Freeze();
            return b;
        }

        // ================================================================== Fenêtre des icônes (au-dessus du flou)

        void BuildOverlay()
        {
            overlay = new Window
            {
                WindowStyle = WindowStyle.None, AllowsTransparency = true, Background = Brushes.Transparent,
                ResizeMode = ResizeMode.NoResize, ShowInTaskbar = false, Topmost = true, ShowActivated = false,
                // Créée directement sur son écran (évite un changement de DPI au premier placement).
                Left = targetMonitor.left / Monitors.Scale(targetMonitor) + 20, Top = targetMonitor.top / Monitors.Scale(targetMonitor) + 20,
                Width = 300, Height = OverlayH, Title = "Galet",
                FontFamily = UiFont
            };
            overlay.SourceInitialized += delegate
            {
                backHwnd = new WindowInteropHelper(overlay).Handle;
                Native.MakeToolWindow(backHwnd);
                HwndSource.FromHwnd(backHwnd).AddHook(WndProc);
            };
            overlay.DpiChanged += delegate { app.Dispatcher.BeginInvoke(new Action(Reposition), DispatcherPriority.Background); };

            root = new Canvas();
            // Netteté : positions alignées sur les pixels de l'écran et texte rendu pour l'affichage.
            root.UseLayoutRounding = true;
            root.SnapsToDevicePixels = true;
            TextOptions.SetTextFormattingMode(root, TextFormattingMode.Display);
            TextOptions.SetTextRenderingMode(root, TextRenderingMode.Grayscale);
            overlay.Content = root;
            ApplyZoom();

            // Point témoin, presque transparent, dans le coin vide de la fenêtre (voir Heartbeat).
            pulse = new System.Windows.Shapes.Rectangle { Width = 5, Height = 5, IsHitTestVisible = false, Fill = PulseOff };
            root.Children.Add(pulse);

            // Ombre portée, découpée pour ne jamais recouvrir le verre.
            shadowHost = new Grid { IsHitTestVisible = false };
            shadowRect = new Border { CornerRadius = new CornerRadius(Radius), Background = Brushes.Black, Effect = new BlurEffect { Radius = 34 } };
            var shadowCanvas = new Canvas();
            shadowCanvas.Children.Add(shadowRect);
            shadowHost.Children.Add(shadowCanvas);
            root.Children.Add(shadowHost);

            glassLayer = new Border { CornerRadius = new CornerRadius(Radius), IsHitTestVisible = false };
            root.Children.Add(glassLayer);
            panelFrame = new Border { CornerRadius = new CornerRadius(Radius), BorderThickness = new Thickness(1) };
            panelHighlight = new Border { CornerRadius = new CornerRadius(Radius), BorderThickness = new Thickness(0, 1, 0, 0), IsHitTestVisible = false, Margin = new Thickness(1) };
            root.Children.Add(panelFrame);
            root.Children.Add(panelHighlight);

            itemsLayer = new Canvas();
            root.Children.Add(itemsLayer);

            tooltipText = new TextBlock { FontSize = 13, FontWeight = FontWeights.Medium };
            tooltip = new Border
            {
                CornerRadius = new CornerRadius(8), Padding = new Thickness(12, 5, 12, 6), BorderThickness = new Thickness(1),
                Child = tooltipText, Visibility = Visibility.Hidden, IsHitTestVisible = false,
                Effect = new DropShadowEffect { BlurRadius = 18, ShadowDepth = 3, Opacity = .18, Direction = 270 }
            };
            root.Children.Add(tooltip);

            ApplyPanelColors();

            overlay.MouseMove += OnMouseMove;
            overlay.MouseLeave += delegate { mouseInside = false; StartAnimating(); };
            overlay.MouseLeftButtonDown += OnLeftDown;
            overlay.MouseLeftButtonUp += OnLeftClick;
            overlay.LostMouseCapture += delegate { if (dragging) EndDrag(); dragCandidate = null; };
            overlay.MouseRightButtonUp += OnRightClick;
            overlay.MouseWheel += delegate (object o, MouseWheelEventArgs e)
            {
                var it = HitTest(e.GetPosition(root).X);
                if (it != null && it.Kind == ItemKind.Status) { WheelVolume(e.Delta); e.Handled = true; }
            };
        }

        void ApplyPanelColors()
        {
            shadowRect.Opacity = P.ShadowOpacity;
            panelFrame.Background = new SolidColorBrush(P.PanelTint);
            panelFrame.BorderBrush = new SolidColorBrush(P.Hairline);
            panelHighlight.BorderBrush = new SolidColorBrush(P.Highlight);
            tooltip.Background = new SolidColorBrush(P.TooltipBg);
            tooltip.BorderBrush = new SolidColorBrush(P.TooltipBorder);
            tooltipText.Foreground = new SolidColorBrush(P.Ink);
        }

        // ================================================================== AppBar : réserve l'espace en bas de l'écran

        void RegisterAppBar()
        {
            appBarMsg = Native.RegisterWindowMessage("GaletAppBarMessage");
            var abd = Native.NewAppBarData(backHwnd);
            abd.uCallbackMessage = appBarMsg;
            Native.SHAppBarMessage(Native.ABM_NEW, ref abd);
            appBarRegistered = true;
            PositionAppBar();
        }

        void UnregisterAppBar()
        {
            if (!appBarRegistered) return;
            var abd = Native.NewAppBarData(backHwnd);
            Native.SHAppBarMessage(Native.ABM_REMOVE, ref abd);
            appBarRegistered = false;
        }

        void PositionAppBar()
        {
            if (backHwnd == IntPtr.Zero) return;
            double sy = Monitors.Scale(targetMonitor) * WantedZoom; // bande fixe : elle ne bouge pas quand un dock trop plein rétrécit
            var mon = targetMonitor;

            // Réserve une bande en bas de CET écran : les fenêtres agrandies s'arrêtent au-dessus du dock.
            int reserve = (int)Math.Ceiling((PanelH + BottomGap + 4) * sy);
            var abd = Native.NewAppBarData(backHwnd);
            abd.uEdge = Native.ABE_BOTTOM;
            abd.rc = mon;
            abd.rc.top = abd.rc.bottom - reserve;
            if (appBarRegistered)
            {
                Native.SHAppBarMessage(Native.ABM_QUERYPOS, ref abd);
                abd.rc.top = abd.rc.bottom - reserve;
                Native.SHAppBarMessage(Native.ABM_SETPOS, ref abd);
            }
            dockBottomPx = abd.rc.bottom;
            dockCenterPx = (mon.left + mon.right) / 2;
            monitorPx = mon;
            Reposition();
        }

        static readonly uint TaskbarCreatedMsg = Native.RegisterWindowMessage("TaskbarCreated");

        IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
        {
            if (msg == (int)TaskbarCreatedMsg)
            {
                // L'Explorateur a redémarré : il a oublié notre réservation d'espace et réaffiché sa barre.
                app.Dispatcher.BeginInvoke(new Action(delegate
                {
                    Log.Write("Explorateur redémarré : Galet se remet en place.");
                    appBarRegistered = false;
                    RegisterAppBar();
                    Shell.OnExplorerRestarted();
                }), DispatcherPriority.Background);
                return IntPtr.Zero;
            }
            if (appBarMsg != 0 && msg == (int)appBarMsg)
            {
                int code = wParam.ToInt32();
                if (code == 1) PositionAppBar(); // ABN_POSCHANGED
                // ABN_FULLSCREENAPP (code 2) volontairement ignoré : peu fiable (voir FullscreenWatch).
            }
            return IntPtr.Zero;
        }

        /// <summary>Échelle d'affichage de l'écran de ce dock (1 = 100 %, 1.5 = 150 %…).</summary>
        Vector Scale()
        {
            double s = Monitors.Scale(targetMonitor) * zoom;
            return new Vector(s, s);
        }

        /// <summary>Taille du dock choisie dans les réglages : tout le dock (icônes, verre, zoom, espace réservé) est agrandi d'un bloc.</summary>
        double zoom = 1, chosenZoom = 1;

        static double WantedZoom { get { double z = cfg.DockSize; return z <= 0 ? 1 : Math.Max(0.6, Math.Min(1.5, z)); } }

        void ApplyZoom()
        {
            chosenZoom = WantedZoom;
            // Trop d'applis pour la largeur de l'écran : le dock rétrécit juste ce qu'il faut, et reprend sa taille ensuite.
            zoom = Fitting(chosenZoom, panelW, (monitorPx.right - monitorPx.left) / Monitors.Scale(targetMonitor));
            root.RenderTransform = Math.Abs(zoom - 1) < 0.001 ? Transform.Identity : new ScaleTransform(zoom, zoom);
            // Le texte reste net une fois agrandi.
            TextOptions.SetTextFormattingMode(root, Math.Abs(zoom - 1) < 0.001 ? TextFormattingMode.Display : TextFormattingMode.Ideal);
        }

        /// <summary>Taille du dock pour qu'il tienne en entier dans l'écran (largeurs en points).</summary>
        internal static double Fitting(double wanted, double panel, double screen)
        {
            if (panel <= 0 || screen <= 0) return wanted;
            return Math.Min(wanted, Math.Max(0.25, (screen - 24) / panel));
        }

        void Reposition()
        {
            if (dockBottomPx == 0 || panelW <= 0 || backHwnd == IntPtr.Zero) return;
            double fit = Fitting(WantedZoom, panelW, (monitorPx.right - monitorPx.left) / Monitors.Scale(targetMonitor));
            if (Math.Abs(fit - zoom) > 0.001) { ApplyZoom(); glassKey = null; }
            var sc = Scale();
            double ow = panelW + SideMargin * 2;
            panelTop = OverlayH - BottomGap - PanelH;

            // Placement en pixels physiques : net et exact sur chaque écran, quelle que soit sa mise à l'échelle.
            int wPx = (int)Math.Round(ow * sc.X), hPx = (int)Math.Round(OverlayH * sc.Y);
            Native.SetWindowPos(backHwnd, IntPtr.Zero, dockCenterPx - wPx / 2, dockBottomPx - hPx, wPx, hPx,
                0x0010 /*NOACTIVATE*/ | 0x0004 /*NOZORDER*/);

            glassLayer.Width = panelW; glassLayer.Height = PanelH;
            Canvas.SetLeft(glassLayer, SideMargin); Canvas.SetTop(glassLayer, panelTop);
            UpdateGlass();

            var panelRect = new Rect(SideMargin, panelTop, panelW, PanelH);
            shadowHost.Width = ow; shadowHost.Height = OverlayH;
            shadowHost.Clip = new CombinedGeometry(GeometryCombineMode.Exclude,
                new RectangleGeometry(new Rect(0, 0, ow, OverlayH)),
                new RectangleGeometry(panelRect, Radius, Radius));
            shadowRect.Width = panelW; shadowRect.Height = PanelH;
            Canvas.SetLeft(shadowRect, SideMargin); Canvas.SetTop(shadowRect, panelTop + 8);

            foreach (var b in new[] { panelFrame, panelHighlight })
            {
                b.Width = panelW; b.Height = PanelH;
                Canvas.SetLeft(b, SideMargin); Canvas.SetTop(b, panelTop);
            }
            panelHighlight.Width = panelW - 2; panelHighlight.Height = PanelH - 2;
            Canvas.SetLeft(panelHighlight, SideMargin); Canvas.SetTop(panelHighlight, panelTop);

            Layout(0);
        }

        /// <summary>Met à jour le verre dépoli (fond d'écran flouté derrière le panneau).</summary>
        void UpdateGlass()
        {
            if (panelW <= 0 || dockBottomPx == 0) return;
            var sc = Scale();
            int wPx = (int)Math.Round(panelW * sc.X), hPx = (int)Math.Round(PanelH * sc.Y);
            int xPx = dockCenterPx - wPx / 2;
            int yPx = dockBottomPx - (int)Math.Round((BottomGap + PanelH) * sc.Y);
            string key = xPx + "," + yPx + "," + wPx + "," + hPx;
            if (key == glassKey && glassLayer.Background != null) return;
            glassKey = key;
            try
            {
                var mon = new Int32Rect(monitorPx.left, monitorPx.top, monitorPx.right - monitorPx.left, monitorPx.bottom - monitorPx.top);
                var img = Glass.Build(mon, new Int32Rect(xPx, yPx, wPx, hPx), 46 * sc.X);
                glassLayer.Background = img == null ? null : new ImageBrush(img) { Stretch = Stretch.Fill };
            }
            catch (Exception ex) { Log.Write("Verre : " + ex.Message); }
        }

        // ================================================================== Contenu du dock

        static readonly List<string> runOrder = new List<string>(); // applis ouvertes, dans l'ordre où elles sont apparues

        void Refresh()
        {
            if (dragging) return; // pas de reconstruction pendant un glisser-déposer
            List<AppWindow> wins;
            try { wins = WindowTracker.GetWindows(); }
            catch (Exception ex) { Log.Write("Fenêtres : " + ex.Message); return; }

            var list = new List<DockItem>();
            list.Add(new DockItem { Kind = ItemKind.Launcher, Key = "launcher", Width = Slot });
            list.Add(new DockItem { Kind = ItemKind.Separator, Key = "sep1", Width = 1 });

            var used = new HashSet<IntPtr>();
            var seen = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < cfg.Pinned.Count; i++)
            {
                var p = cfg.Pinned[i];
                string psig = p.Signature();
                int n; seen.TryGetValue(psig, out n); seen[psig] = n + 1;
                var it = new DockItem
                {
                    Kind = ItemKind.App, Key = psig + "#" + n, Pinned = p,
                    ExePath = p.IsFolder() ? null : WindowTracker.ResolveTarget(p.Path), Name = p.Name, Width = Slot
                };
                if (p.IsFolder())
                {
                    // Un dossier : les fenêtres de ses applis lui appartiennent (point sous l'icône).
                    foreach (var child in p.Items)
                    {
                        string exe = WindowTracker.ResolveTarget(child.Path);
                        foreach (var w in wins)
                            if (!used.Contains(w.Handle) && SameApp(exe, w.ExePath)) { it.Windows.Add(w); used.Add(w.Handle); }
                    }
                }
                else
                    foreach (var w in wins)
                        if (!used.Contains(w.Handle) && SameApp(it.ExePath, w.ExePath)) { it.Windows.Add(w); used.Add(w.Handle); }
                list.Add(it);
            }

            if (cfg.ShowRunningApps)
            {
                var running = new List<DockItem>();
                var byKey = new Dictionary<string, DockItem>();
                foreach (var w in wins)
                {
                    if (used.Contains(w.Handle)) continue;
                    DockItem it;
                    if (!byKey.TryGetValue(w.Key, out it))
                    {
                        it = new DockItem
                        {
                            Kind = ItemKind.App, Key = "run:" + w.Key, ExePath = w.ExePath, Width = Slot,
                            Name = WindowTracker.FriendlyName(w.ExePath, w.Title)
                        };
                        byKey[w.Key] = it;
                        running.Add(it);
                    }
                    it.Windows.Add(w);
                }
                // Windows donne les fenêtres de la plus récemment utilisée à la plus ancienne : sans cet ordre gardé,
                // les icônes échangeaient leur place à chaque clic dans une fenêtre.
                foreach (var it in running) if (!runOrder.Contains(it.Key)) runOrder.Add(it.Key);
                runOrder.RemoveAll(k => !running.Any(r => r.Key == k));
                running = running.OrderBy(r => runOrder.IndexOf(r.Key)).ToList();
                if (running.Count > 0)
                {
                    list.Add(new DockItem { Kind = ItemKind.Separator, Key = "sep2", Width = 1 });
                    list.AddRange(running);
                }
            }

            // Applis qui téléchargent sans fenêtre ni icône dans le dock (lanceur de jeux réduit près de l'horloge…) :
            // elles reçoivent une icône le temps du téléchargement, pour que l'anneau de progression ait où s'afficher.
            foreach (var e in TaskProgress.Current)
            {
                string id = e.AppId;
                if (string.IsNullOrEmpty(id) || id.IndexOf('\\') < 0 || !System.IO.File.Exists(id)) continue;
                bool present = false;
                foreach (var it in list)
                {
                    if (it.Kind != ItemKind.App) continue;
                    if (it.Pinned != null && it.Pinned.IsFolder()) continue;
                    string target = it.Pinned != null ? WindowTracker.ResolveTarget(it.Pinned.Path) : null;
                    if (TaskProgress.Matches(e, it.ExePath, target, it.Pinned != null ? it.Pinned.Name : it.Name, it.Windows)) { present = true; break; }
                }
                if (present) continue;
                if (!list.Any(x => x.Key == "sep2")) list.Add(new DockItem { Kind = ItemKind.Separator, Key = "sep2", Width = 1 });
                list.Add(new DockItem { Kind = ItemKind.App, Key = "prog:" + id.ToLowerInvariant(), ExePath = id, Width = Slot, Name = WindowTracker.FriendlyName(id, e.Name) });
            }

            if (cfg.DockMedia && NowPlaying.Available)
            {
                list.Add(new DockItem { Kind = ItemKind.Separator, Key = "sepm", Width = 1 });
                list.Add(new DockItem { Kind = ItemKind.Media, Key = "media", Width = MediaWidth });
            }
            if (cfg.DockClaude && ClaudeUsage.Available)
            {
                list.Add(new DockItem { Kind = ItemKind.Separator, Key = "sepc", Width = 1 });
                list.Add(new DockItem { Kind = ItemKind.Claude, Key = "claude", Width = ClaudeWidth });
            }
            if (cfg.DockTrash)
            {
                list.Add(new DockItem { Kind = ItemKind.Separator, Key = "sept", Width = 1 });
                list.Add(new DockItem { Kind = ItemKind.Trash, Key = "trash", Width = Slot });
            }
            list.Add(new DockItem { Kind = ItemKind.Separator, Key = "sep3", Width = 1 });
            list.Add(new DockItem { Kind = ItemKind.Status, Key = "status", Width = StatusWidth });

            string sig = string.Join("|", list.Select(x => x.Key).ToArray());
            if (sig != signature)
            {
                signature = sig;
                Rebuild(list);
            }
            else
            {
                for (int i = 0; i < list.Count; i++) items[i].Windows = list[i].Windows;
            }
            UpdateIndicators();
            UpdateTrash();
        }

        static bool SameApp(string a, string b)
        {
            if (string.IsNullOrEmpty(a) || string.IsNullOrEmpty(b)) return false;
            if (string.Equals(a, b, StringComparison.OrdinalIgnoreCase)) return true;
            return WindowTracker.SameProgram(a, b);
        }

        void Rebuild(List<DockItem> list)
        {
            var old = new Dictionary<string, DockItem>();
            foreach (var it in items) old[it.Key] = it;
            foreach (var it in list)
            {
                DockItem o;
                if (old.TryGetValue(it.Key, out o)) { it.S = o.S; it.BounceT = o.BounceT; it.IndW = o.IndW; it.IndTarget = o.IndTarget; it.HopT = o.HopT; it.LastBadgeKey = o.LastBadgeKey; }
            }

            items = list;
            itemsLayer.Children.Clear();
            trashImage = null;
            foreach (var it in items)
            {
                switch (it.Kind)
                {
                    case ItemKind.Launcher: it.Visual = MakeLauncher(); break;
                    case ItemKind.Separator:
                        it.Visual = new Border { Width = 1, Height = 40, Background = new SolidColorBrush(P.Separator) };
                        break;
                    case ItemKind.Status: it.Visual = MakeStatus(); break;
                    case ItemKind.Media: it.Visual = MakeMedia(); break;
                    case ItemKind.Claude: it.Visual = MakeClaude(); break;
                    case ItemKind.Trash: it.Visual = MakeTrash(); break;
                    case ItemKind.App:
                        MakeAppVisual(it);
                        // Icône gardée en image par la carte graphique : le zoom au survol l'agrandit sans la redessiner (plus fluide).
                        it.Visual.CacheMode = new BitmapCache { RenderAtScale = 3.0, SnapsToDevicePixels = true };
                        break;
                }
                itemsLayer.Children.Add(it.Visual);
                if (it.Indicator != null) itemsLayer.Children.Add(it.Indicator);
            }

            double x = SideMargin + PadX;
            foreach (var it in items)
            {
                it.BaseCenter = x + it.Width / 2;
                x += it.Width + Gap;
            }
            panelW = x - Gap + PadX - SideMargin;
            UpdateStatus();
            Reposition();
        }

        /// <summary>Zoom (depuis le bas de l'icône) puis rotation (autour de son centre) : pour la loupe et les animations.</summary>
        Transform IconTransform(DockItem it)
        {
            it.Scale = new ScaleTransform(1, 1, Slot / 2, Slot);
            it.Rot = new RotateTransform(0, Slot / 2, Slot / 2);
            var tg = new TransformGroup();
            tg.Children.Add(it.Rot);
            tg.Children.Add(it.Scale);
            return tg;
        }

        void MakeAppVisual(DockItem it)
        {
            if (it.Pinned != null && it.Pinned.IsFolder())
            {
                var fg = new Grid { Width = Slot, Height = Slot, Background = Brushes.Transparent };
                fg.Children.Add(FolderTile(it.Pinned, IconSize));
                AddBadge(fg, it);
                fg.RenderTransform = IconTransform(it);
                it.Visual = fg;
                it.Indicator = new Border { Height = IndH, CornerRadius = new CornerRadius(IndH / 2), Width = 0 };
                return;
            }
            if (it.Pinned != null && !string.IsNullOrEmpty(it.Pinned.Glyph))
            {
                var tile = GlyphTile(it.Pinned.Glyph, it.Pinned.Colors);
                if (tile != null)
                {
                    var gg = new Grid { Width = Slot, Height = Slot, Background = Brushes.Transparent };
                    gg.Children.Add(tile);
                    AddBadge(gg, it);
                    gg.RenderTransform = IconTransform(it);
                    it.Visual = gg;
                    it.Indicator = new Border { Height = IndH, CornerRadius = new CornerRadius(IndH / 2), Width = 0 };
                    return;
                }
            }

            ImageSource icon = null;
            if (it.Pinned != null) icon = IconHelper.FromPath(it.Pinned.Path);
            if (icon == null && it.ExePath != null) icon = IconHelper.FromPath(it.ExePath);
            if (icon == null && it.Windows.Count > 0) icon = IconHelper.FromWindow(it.Windows[0].Handle);
            icon = IconStyle.Apply(icon, IconStyle.Current, P.Accent); // sombre, teinté, transparent, monochrome…

            var g = new Grid { Width = Slot, Height = Slot, Background = Brushes.Transparent };
            if (icon != null)
            {
                var img = new Image
                {
                    Source = icon, Width = IconSize, Height = IconSize, Stretch = Stretch.Uniform,
                    HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
                    Effect = new DropShadowEffect { BlurRadius = 10, ShadowDepth = 2, Direction = 270, Opacity = P.Dark ? .45 : .22 }
                };
                RenderOptions.SetBitmapScalingMode(img, BitmapScalingMode.HighQuality);
                g.Children.Add(img);
                if (LiveIcon.IsOurs(it)) it.Live = new LiveIcon(g, IconSize, P.Accent);
            }
            else
            {
                Brush bg, fg; // sans icône : l'initiale, dans le style choisi comme les autres
                IconStyle.Tile(IconStyle.Current, Color.FromRgb(130, 177, 255), Color.FromRgb(61, 90, 254), P.Accent, P.Dark, out bg, out fg);
                g.Children.Add(new Border
                {
                    Width = IconSize, Height = IconSize, CornerRadius = new CornerRadius(12),
                    Background = bg,
                    Child = new TextBlock
                    {
                        Text = string.IsNullOrEmpty(it.Name) ? "?" : it.Name.Substring(0, 1).ToUpperInvariant(),
                        Foreground = fg, FontSize = 22, FontWeight = FontWeights.SemiBold,
                        HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center
                    }
                });
            }
            AddBadge(g, it);
            g.RenderTransform = IconTransform(it);
            it.Visual = g;
            it.Indicator = new Border { Height = IndH, CornerRadius = new CornerRadius(IndH / 2), Width = 0 };
        }

        /// <summary>Tuile de dossier : verre dépoli avec les 9 premières applis en miniature (3 × 3), comme sur un téléphone.</summary>
        FrameworkElement FolderTile(PinnedApp folder, double size)
        {
            int side = folder.Items.Count <= 4 ? 2 : 3;   // peu d'applis : miniatures plus grandes
            double pad = size * 0.14, gap = size * 0.06, mini = (size - pad * 2 - gap * (side - 1)) / side;
            double down = folder.Items.Count <= 2 && folder.Items.Count > 0 ? (mini + gap) / 2 : 0;   // une seule rangée : centrée
            var grid = new Canvas { Width = size, Height = size };
            if (folder.Items.Count == 0)
                grid.Children.Add(new TextBlock
                {
                    Text = "\uE8B7", FontFamily = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"), FontSize = size * .42, Width = size, TextAlignment = TextAlignment.Center,
                    Foreground = new SolidColorBrush(P.Ink), Opacity = .75, Margin = new Thickness(0, size * .28, 0, 0)
                });
            int i = 0;
            foreach (var child in folder.Items.Take(side * side))
            {
                var el = MiniIcon(child, mini);
                Canvas.SetLeft(el, pad + (folder.Items.Count == 1 ? (mini + gap) / 2 : 0) + (i % side) * (mini + gap));
                Canvas.SetTop(el, pad + down + (i / side) * (mini + gap));
                grid.Children.Add(el);
                i++;
            }
            return new Border
            {
                Width = size, Height = size, CornerRadius = new CornerRadius(size * .26),
                Background = new SolidColorBrush(P.Dark ? Color.FromArgb(70, 255, 255, 255) : Color.FromArgb(120, 255, 255, 255)),
                BorderBrush = new SolidColorBrush(P.Dark ? Color.FromArgb(40, 255, 255, 255) : Color.FromArgb(90, 255, 255, 255)),
                BorderThickness = new Thickness(1),
                Effect = new DropShadowEffect { BlurRadius = 10, ShadowDepth = 2, Direction = 270, Opacity = P.Dark ? .35 : .15 },
                Child = grid
            };
        }

        /// <summary>Icône d'une appli à une taille donnée (avec le style d'icônes choisi).</summary>
        FrameworkElement MiniIcon(PinnedApp p, double size)
        {
            if (!string.IsNullOrEmpty(p.Glyph))
            {
                var tile = GlyphTile(p.Glyph, p.Colors) as Border;
                if (tile != null)
                {
                    tile.Effect = null;
                    return new Viewbox { Width = size, Height = size, Child = tile };
                }
            }
            var icon = IconStyle.Apply(IconHelper.FromPath(p.Path), IconStyle.Current, P.Accent);
            var img = new Image { Source = icon, Width = size, Height = size, Stretch = Stretch.Uniform };
            RenderOptions.SetBitmapScalingMode(img, BitmapScalingMode.HighQuality);
            return img;
        }

        /// <summary>Pastille rouge (nombre de messages non lus, ou simple point) en haut à droite de l'icône.</summary>
        void AddBadge(Grid g, DockItem it)
        {
            it.BadgeText = new TextBlock
            {
                Foreground = Brushes.White, FontSize = 11, FontWeight = FontWeights.Bold,
                HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(5, 0, 5, 1)
            };
            it.Badge = new Border
            {
                MinWidth = 20, Height = 20, CornerRadius = new CornerRadius(10), Background = new SolidColorBrush(Color.FromRgb(255, 59, 48)),
                BorderBrush = new SolidColorBrush(P.Dark ? Color.FromRgb(28, 28, 36) : Colors.White), BorderThickness = new Thickness(2),
                HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, -5, -5, 0),
                Child = it.BadgeText, Visibility = Visibility.Collapsed, IsHitTestVisible = false
            };
            g.Children.Add(it.Badge);
            AddRing(g, it);
        }

        void UpdateBadge(DockItem it)
        {
            if (it.Badge == null) return;
            Badges.Info info = null;
            if (cfg.ShowBadges && it.Pinned != null && it.Pinned.IsFolder())
            {
                // Dossier : total des messages non lus de ses applis.
                var sum = new Badges.Info();
                foreach (var c in it.Pinned.Items)
                {
                    var ci = Badges.For(WindowTracker.ResolveTarget(c.Path)) ?? Badges.For(c.Path);
                    if (ci != null) { sum.Count += ci.Count; sum.Dot |= ci.Dot; }
                }
                info = sum;
            }
            else if (cfg.ShowBadges)
            {
                info = Badges.For(it.ExePath);
                if (info == null && it.Pinned != null) info = Badges.For(it.Pinned.Path);
            }
            // Nouveau message (ou l'appli réclame l'attention) : petit sautillement, une seule fois.
            if (cfg.ShowBadges && it.Kind == ItemKind.App && (it.Pinned == null || !it.Pinned.IsFolder()))
                info = Badges.WithToasts(info, it.ExePath ?? (it.Pinned != null ? WindowTracker.ResolveTarget(it.Pinned.Path) : null), it.Name);
            int badgeKey = info == null ? 0 : Math.Min(1000, info.Count) * 2 + (info.Dot ? 1 : 0);
            if (it.LastBadgeKey >= 0 && badgeKey > it.LastBadgeKey && it.HopT < 0) { it.HopT = 0; StartAnimating(); UiSound.Play("notify"); }
            it.LastBadgeKey = badgeKey;
            if (info == null || (info.Count == 0 && !info.Dot)) { it.Badge.Visibility = Visibility.Collapsed; return; }
            it.Badge.Visibility = Visibility.Visible;
            if (info.Count > 0)
            {
                it.BadgeText.Text = info.Count > 99 ? "99+" : info.Count.ToString();
                it.BadgeText.Visibility = Visibility.Visible;
                it.Badge.Width = double.NaN; it.Badge.MinWidth = 20; it.Badge.Height = 20; // après un simple point, la largeur était restée bloquée
            }
            else
            {
                // Simple point : l'appli demande l'attention sans dire combien.
                it.BadgeText.Visibility = Visibility.Collapsed;
                it.Badge.MinWidth = 14; it.Badge.Width = 14; it.Badge.Height = 14;
            }
        }

        /// <summary>Tuile en dégradé avec un pictogramme blanc, dans le style des maquettes.</summary>
        FrameworkElement GlyphTile(string glyphHex, string colors)
        {
            int code;
            if (!int.TryParse(glyphHex, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out code)) return null;
            Color c1 = Color.FromRgb(130, 177, 255), c2 = Color.FromRgb(61, 90, 254);
            try
            {
                var parts = (colors ?? "").Split(',');
                if (parts.Length >= 2)
                {
                    c1 = (Color)ColorConverter.ConvertFromString(parts[0].Trim());
                    c2 = (Color)ColorConverter.ConvertFromString(parts[1].Trim());
                }
            }
            catch { }
            Brush bg, fg;
            IconStyle.Tile(IconStyle.Current, c1, c2, P.Accent, P.Dark, out bg, out fg); // style d'icônes choisi
            return new Border
            {
                Width = IconSize, Height = IconSize, CornerRadius = new CornerRadius(IconSize * .26), Background = bg,
                BorderBrush = new SolidColorBrush(Color.FromArgb(60, 255, 255, 255)), BorderThickness = new Thickness(0, 1, 0, 0),
                Effect = new DropShadowEffect { BlurRadius = 10, ShadowDepth = 2, Direction = 270, Opacity = P.Dark ? .45 : .22 },
                Child = new TextBlock
                {
                    Text = char.ConvertFromUtf32(code), FontFamily = new FontFamily(IconFont), FontSize = 24, Foreground = fg,
                    HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center
                }
            };
        }

        FrameworkElement MakeLauncher()
        {
            var tile = new Border
            {
                Width = Slot, Height = Slot, CornerRadius = new CornerRadius(Slot * .26),
                Background = new SolidColorBrush(P.LauncherTile),
                BorderBrush = new SolidColorBrush(P.Dark ? Color.FromArgb(20, 255, 255, 255) : Color.FromArgb(10, 0, 0, 0)),
                BorderThickness = new Thickness(1)
            };
            tile.Child = new Image { Source = IconStyle.Apply(WindowsMark(), IconStyle.Current, P.Accent), Width = 24, Height = 24 };
            tile.ToolTip = null;
            return tile;
        }

        /// <summary>Logo Windows : quatre carreaux bleus en dégradé.</summary>
        static ImageSource WindowsMark() { return windowsMark ?? (windowsMark = DrawWindowsMark()); }
        static ImageSource windowsMark;
        static ImageSource DrawWindowsMark()
        {
            const double size = 24, gap = 1.6, half = (size - gap) / 2;
            var grad = new LinearGradientBrush { StartPoint = new Point(0, 0), EndPoint = new Point(1, 1), MappingMode = BrushMappingMode.RelativeToBoundingBox };
            grad.GradientStops.Add(new GradientStop(Color.FromRgb(0x52, 0xC2, 0xFF), 0));
            grad.GradientStops.Add(new GradientStop(Color.FromRgb(0x0F, 0x7B, 0xE0), 0.55));
            grad.GradientStops.Add(new GradientStop(Color.FromRgb(0x05, 0x5B, 0xC2), 1));
            var geo = new GeometryGroup();
            geo.Children.Add(new RectangleGeometry(new Rect(0, 0, half, half), 1, 1));
            geo.Children.Add(new RectangleGeometry(new Rect(half + gap, 0, half, half), 1, 1));
            geo.Children.Add(new RectangleGeometry(new Rect(0, half + gap, half, half), 1, 1));
            geo.Children.Add(new RectangleGeometry(new Rect(half + gap, half + gap, half, half), 1, 1));
            var img = new DrawingImage(new GeometryDrawing(grad, null, geo));
            img.Freeze();
            return img;
        }

        /// <summary>Un anneau en dégradé conique.</summary>
        static ImageSource GaletMark(Color center)
        {
            var stops = new[] {
                Color.FromRgb(255, 122, 154), Color.FromRgb(255, 179, 107), Color.FromRgb(124, 215, 255),
                Color.FromRgb(143, 123, 255), Color.FromRgb(255, 122, 154) };
            var group = new DrawingGroup();
            const int n = 144; const double r = 13;
            for (int i = 0; i < n; i++)
            {
                double t = (double)i / n;
                double seg = t * (stops.Length - 1);
                int k = Math.Min((int)seg, stops.Length - 2);
                double f = seg - k;
                Color a = stops[k], b = stops[k + 1];
                var c = Color.FromRgb((byte)(a.R + (b.R - a.R) * f), (byte)(a.G + (b.G - a.G) * f), (byte)(a.B + (b.B - a.B) * f));
                double a0 = 2 * Math.PI * i / n + Math.PI * 7 / 6, a1 = 2 * Math.PI * (i + 1.6) / n + Math.PI * 7 / 6;
                var fig = new PathFigure { StartPoint = new Point(r, r), IsClosed = true };
                fig.Segments.Add(new LineSegment(new Point(r + r * Math.Cos(a0), r + r * Math.Sin(a0)), false));
                fig.Segments.Add(new ArcSegment(new Point(r + r * Math.Cos(a1), r + r * Math.Sin(a1)), new Size(r, r), 0, false, SweepDirection.Clockwise, false));
                var geo = new PathGeometry(); geo.Figures.Add(fig);
                group.Children.Add(new GeometryDrawing(new SolidColorBrush(c), null, geo));
            }
            group.Children.Add(new GeometryDrawing(new SolidColorBrush(center), null, new EllipseGeometry(new Point(r, r), 6, 6)));
            var img = new DrawingImage(group);
            img.Freeze();
            return img;
        }

        FrameworkElement MakeStatus()
        {
            var ink = new SolidColorBrush(P.Ink);
            var row1 = new StackPanel { Orientation = Orientation.Horizontal, Opacity = .85 };
            chevronGlyph = Glyph("\uE70E", ink);
            chevronGlyph.ToolTip = "Afficher les icônes cachées";
            row1.Children.Add(chevronGlyph);
            wifiGlyph = Glyph("", ink);
            row1.Children.Add(wifiGlyph);
            speakerGlyph = Glyph("", ink);
            row1.Children.Add(speakerGlyph);
            UpdateSpeaker();
            batteryGlyph = Glyph("", ink);
            row1.Children.Add(batteryGlyph);

            timeRun = new Run { FontSize = 15, FontWeight = FontWeights.SemiBold };
            dateRun = new Run { FontSize = 12.5 };
            var row2 = new TextBlock { Foreground = ink, Margin = new Thickness(0, 2, 0, 0) };
            row2.Inlines.Add(timeRun);
            row2.Inlines.Add(new Run(" "));
            var dateSpan = new Span(dateRun) { Foreground = new SolidColorBrush(Color.FromArgb(150, P.Ink.R, P.Ink.G, P.Ink.B)) };
            row2.Inlines.Add(dateSpan);

            var sp = new StackPanel { Width = StatusWidth, Height = Slot, VerticalAlignment = VerticalAlignment.Center, Background = Brushes.Transparent };
            var inner = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(4, 0, 0, 0) };
            inner.Children.Add(row1);
            inner.Children.Add(row2);
            var g = new Grid { Width = StatusWidth, Height = Slot, Background = Brushes.Transparent };
            g.Children.Add(inner);
            return g;
        }

        static TextBlock Glyph(string ch, Brush b)
        {
            return new TextBlock { Text = ch, FontFamily = new FontFamily(IconFont), FontSize = 13.5, Foreground = b, Margin = new Thickness(0, 0, 10, 0) };
        }

        void UpdateStatus()
        {
            if (timeRun == null) return;
            var now = DateTime.Now;
            timeRun.Text = now.ToString("HH:mm", CultureInfo.CurrentCulture);
            dateRun.Text = now.ToString("ddd d", CultureInfo.CurrentCulture);

            if (now.Second % 10 == 0 || wifiGlyph.Tag == null)
            {
                wifiGlyph.Tag = true;
                UpdateSpeaker();
                bool online = false;
                try { online = NetworkInterface.GetIsNetworkAvailable(); } catch { }
                wifiGlyph.Opacity = online ? 1 : .35;

                var ps = Forms.SystemInformation.PowerStatus;
                if ((ps.BatteryChargeStatus & Forms.BatteryChargeStatus.NoSystemBattery) != 0 || ps.BatteryChargeStatus == Forms.BatteryChargeStatus.Unknown)
                    batteryGlyph.Visibility = Visibility.Collapsed;
                else
                {
                    batteryGlyph.Visibility = Visibility.Visible;
                    int lvl = (int)Math.Round(ps.BatteryLifePercent * 10);
                    batteryGlyph.Text = lvl >= 10 ? "" : ((char)(0xE850 + Math.Max(0, lvl))).ToString();
                }
            }
        }

        void UpdateIndicators()
        {
            IntPtr fg = WindowTracker.RootOf(Native.GetForegroundWindow());
            foreach (var it in items)
            {
                if (it.Kind != ItemKind.App) continue;
                bool open = it.Windows.Count > 0;
                it.Active = open && it.Windows.Any(w => w.Handle == fg);
                if (open && it.BounceT >= 0 && it.BounceT > 0.3 && (cfg.LaunchAnim ?? "rebond") == "rebond") it.BounceT = -1;
                // Le point s'élargit, rétrécit ou s'efface en douceur (animé dans Layout).
                double target = it.Active ? 16 : open ? 4 : 0;
                if (target != it.IndTarget) { it.IndTarget = target; StartAnimating(); }
                var col = it.Active ? P.Accent : P.OpenDot;
                var cur = it.Indicator.Background as SolidColorBrush;
                if (target > 0 && (cur == null || cur.Color != col)) it.Indicator.Background = new SolidColorBrush(col);
                Canvas.SetLeft(it.Indicator, it.X - it.IndW / 2);
                UpdateBadge(it);
                UpdateRing(it);
            }
        }

        // ================================================================== Animation (zoom + rebond)

        /// <summary>Mesure la fluidité des animations du dock : une ligne dans le journal quand une animation a eu des à-coups.</summary>
        static class Smooth
        {
            static int frames, late, gc0 = -1; static double total, worst; static DateTime lastLog = DateTime.MinValue;
            static readonly System.Text.StringBuilder gaps = new System.Text.StringBuilder();
            public static readonly DateTime DiagUntil = DateTime.MinValue; // mettre une date future pour tout noter
            public static void Frame(double ms)
            {
                if (gc0 < 0) gc0 = GC.CollectionCount(0) + GC.CollectionCount(2) * 1000;
                frames++; total += ms; if (ms > worst) worst = ms;
                if (ms > 34) { late++; if (gaps.Length < 200) gaps.Append(" n" + frames + "=" + ms.ToString("0")); }
            }
            public static void End()
            {
                bool diag = DiagUntil > DateTime.UtcNow;
                int gc = GC.CollectionCount(0) + GC.CollectionCount(2) * 1000 - gc0;
                if (frames >= 20 && (diag || (worst > 100 && (DateTime.UtcNow - lastLog).TotalSeconds > 20)))
                {
                    lastLog = DateTime.UtcNow;
                    Log.Write("Animation du dock : " + frames + " images en " + (total / 1000).ToString("0.0") + " s (" + (frames * 1000 / Math.Max(1, total)).ToString("0") + "/s), " + late + " à-coup(s), pire " + worst.ToString("0") + " ms." + (diag ? " [" + gaps + " ] gc " + gc : ""));
                }
                frames = late = 0; total = worst = 0; gaps.Clear(); gc0 = -1;
            }
        }

        static readonly bool DebugFrames = Environment.GetEnvironmentVariable("GALET_DEBUG") == "1";
        double smoothX;          // position de la souris lissée : la vague de zoom glisse au lieu de sauter
        bool wasInside;

        void StartAnimating()
        {
            if (rendering) return;
            rendering = true;
            lastFrame = TimeSpan.Zero;
            CompositionTarget.Rendering += OnFrame;
        }

        void OnFrame(object sender, EventArgs e)
        {
            var re = e as RenderingEventArgs;
            TimeSpan now = re != null ? re.RenderingTime : TimeSpan.Zero;
            double dt = lastFrame == TimeSpan.Zero ? 1 / 60.0 : Math.Min(0.05, (now - lastFrame).TotalSeconds);
            if (dt <= 0) return;
            if (lastFrame != TimeSpan.Zero) Smooth.Frame((now - lastFrame).TotalMilliseconds);
            lastFrame = now;
            if (DebugFrames)
                Log.Write("frame dt=" + dt + " inside=" + mouseInside + " mx=" + mouseX + " S=" + string.Join(",", items.Where(i => i.Kind == ItemKind.App).Select(i => i.BaseCenter.ToString("0") + ":" + i.S.ToString("0.00"))));
            if (!Layout(dt))
            {
                CompositionTarget.Rendering -= OnFrame;
                rendering = false;
                Smooth.End();
            }
        }

        /// <summary>Calcule tailles et positions. Renvoie true tant qu'une animation est en cours.</summary>
        bool Layout(double dt)
        {
            if (items.Count == 0) return false;
            double R = Slot * (cfg.ZoomRange >= 1.6 && cfg.ZoomRange <= 4 ? cfg.ZoomRange : 2.6), mag = Math.Max(0, cfg.Magnification);
            double k = 1 - Math.Exp(-dt * 16);
            bool busy = false;
            if (mouseInside && !wasInside) smoothX = mouseX; // en entrant, on part de la souris (pas de balayage)
            wasInside = mouseInside;
            if (dt > 0) smoothX += (mouseX - smoothX) * (1 - Math.Exp(-dt * 26));
            if (Math.Abs(mouseX - smoothX) > 0.25) busy = true; else smoothX = mouseX;

            foreach (var it in items)
            {
                if (it.Kind != ItemKind.App) continue;
                double t = 1;
                if (dragging && it == mergeTarget) t = 1.22; // l'icône visée grossit : on va former un dossier
                else if (mouseInside && !dragging)
                {
                    double d = Math.Abs(smoothX - it.BaseCenter);
                    if (d < R) t = 1 + mag * (Math.Cos(Math.PI * d / R) + 1) / 2;
                }
                it.Target = t;
                if (dt > 0) it.S += (t - it.S) * k;
                if (Math.Abs(it.S - t) < 0.0008) it.S = t; else busy = true;
                if (it.BounceT >= 0)
                {
                    it.BounceT += dt;
                    if (it.BounceT > 1.3) it.BounceT = -1; else busy = true;
                }
                if (it.HopT >= 0)
                {
                    it.HopT += dt;
                    if (it.HopT > 0.75) it.HopT = -1; else busy = true;
                }
                if (Math.Abs(it.IndW - it.IndTarget) > 0.05) { it.IndW += (it.IndTarget - it.IndW) * (1 - Math.Exp(-dt * 14)); busy = true; }
                else it.IndW = it.IndTarget;
            }

            // Les icônes voisines s'écartent ; les extrémités restent fixes pour que le dock ne change pas de taille.
            double E = 0;
            foreach (var it in items) E += (it.S - 1) * Slot;
            double first = items[0].BaseCenter, last = items[items.Count - 1].BaseCenter, cum = 0;
            double kx = 1 - Math.Exp(-dt * 18);
            if (settle > 0) { settle -= dt; busy = true; }
            foreach (var it in items)
            {
                double extra = (it.S - 1) * Slot;
                double frac = last > first ? (it.BaseCenter - first) / (last - first) : 0;
                double target = it.BaseCenter + cum + extra / 2 - E * frac;
                cum += extra;

                if (dragging && it == dragItem)
                    it.X = Math.Max(first, Math.Min(last, mouseX - dragOffset)); // l'icône suit la souris
                else if (dt > 0 && (dragging || settle > 0))
                {
                    it.X += (target - it.X) * kx; // les autres glissent en douceur vers leur place
                    if (Math.Abs(target - it.X) < 0.3) it.X = target; else busy = true;
                }
                else it.X = target;
            }

            double slotTop = panelTop + PadTop;
            foreach (var it in items)
            {
                switch (it.Kind)
                {
                    case ItemKind.App:
                        double bounce = 0, pulse = 0, turn = 0;
                        if (it.BounceT >= 0)
                        {
                            double bt = it.BounceT, fade = Math.Max(0, 1 - bt / 1.3);
                            switch (cfg.LaunchAnim ?? "rebond")
                            {
                                case "aucune": break;
                                case "saut":    // un grand saut, puis un petit
                                    bounce = bt < 0.5 ? 30 * Math.Sin(Math.PI * bt / 0.5) : bt < 0.8 ? 9 * Math.Sin(Math.PI * (bt - 0.5) / 0.3) : 0;
                                    break;
                                case "pulse":   // l'icône bat comme un cœur
                                    pulse = 0.17 * Math.Abs(Math.Sin(Math.PI * bt / 0.36)) * fade;
                                    break;
                                case "bascule": // elle se dandine de gauche à droite
                                    turn = 15 * Math.Sin(2 * Math.PI * bt / 0.32) * fade;
                                    break;
                                case "tour":    // un tour complet, avec un petit saut
                                    double u = Math.Min(1, bt / 0.7);
                                    turn = 360 * (u < 0.5 ? 2 * u * u : 1 - Math.Pow(-2 * u + 2, 2) / 2);
                                    bounce = 10 * Math.Sin(Math.PI * u);
                                    break;
                                default:
                                    bounce = 16 * Math.Abs(Math.Sin(Math.PI * bt / 0.43)) * fade;
                                    break;
                            }
                        }
                        if (it.HopT >= 0) bounce += 9 * Math.Abs(Math.Sin(Math.PI * it.HopT / 0.3)) * Math.Max(0, 1 - it.HopT / 0.75); // deux petits bonds amortis
                        if (dragging && it == dragItem) bounce = 8; // légèrement soulevée pendant le déplacement
                        Canvas.SetLeft(it.Visual, it.X - Slot / 2);
                        Canvas.SetTop(it.Visual, slotTop - bounce);
                        it.Scale.ScaleX = it.Scale.ScaleY = it.S * (1 + pulse);
                        if (it.Rot != null && Math.Abs(it.Rot.Angle - turn) > 0.001) it.Rot.Angle = turn >= 359.9 ? 0 : turn;
                        it.Indicator.Width = it.IndW;
                        it.Indicator.Opacity = Math.Min(1, it.IndW / 4); // le point s'efface en rétrécissant
                        Canvas.SetLeft(it.Indicator, it.X - it.IndW / 2);
                        Canvas.SetTop(it.Indicator, slotTop + Slot + IndGap);
                        break;
                    case ItemKind.Separator:
                        Canvas.SetLeft(it.Visual, it.X - 0.5);
                        Canvas.SetTop(it.Visual, slotTop + (Slot - 40) / 2);
                        break;
                    default:
                        Canvas.SetLeft(it.Visual, it.X - it.Width / 2);
                        Canvas.SetTop(it.Visual, slotTop);
                        break;
                }
            }

            // Info-bulle au-dessus de l'icône survolée
            hovered = mouseInside && !dragging ? HitTest(mouseX) : null;
            LiveIcon.Hover(hovered == null ? null : hovered.Live, ref liveIcon);
            if (hovered != null && hovered.Kind == ItemKind.App && !PreviewOpen)
            {
                tooltipText.Text = hovered.Windows.Count > 1 ? hovered.Name + "  ·  " + hovered.Windows.Count + " fenêtres" : hovered.Name;
                if (hovered.RingValue >= 0) tooltipText.Text += "  ·  " + Math.Round(hovered.RingValue * 100) + " %";
                tooltip.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
                var sz = tooltip.DesiredSize;
                double ow = panelW + SideMargin * 2;
                double left = Math.Max(2, Math.Min(ow - sz.Width - 2, hovered.X - sz.Width / 2));
                Canvas.SetLeft(tooltip, left);
                Canvas.SetTop(tooltip, Math.Max(0, slotTop + Slot - Slot * hovered.S - 10 - sz.Height));
                tooltip.Visibility = Visibility.Visible;
            }
            else tooltip.Visibility = Visibility.Hidden;

            return busy;
        }

        DockItem HitTest(double x)
        {
            foreach (var it in items)
            {
                if (it.Kind == ItemKind.Separator) continue;
                double half = it.Kind == ItemKind.App ? Slot * it.S / 2 : it.Width / 2;
                if (Math.Abs(x - it.X) <= half + Gap / 2) return it;
            }
            return null;
        }

        // ================================================================== Souris

        void OnMouseMove(object sender, MouseEventArgs e)
        {
            var p = e.GetPosition(root);
            mouseX = p.X;
            mouseInside = p.Y >= panelTop - 28 && p.X >= SideMargin && p.X <= SideMargin + panelW;

            if (dragCandidate != null && !dragging && e.LeftButton == MouseButtonState.Pressed &&
                (Math.Abs(p.X - dragStart.X) > 6 || Math.Abs(p.Y - dragStart.Y) > 6))
            {
                CloseFolder();
                dragging = true;
                dragItem = dragCandidate;
                dragOffset = dragStart.X - dragItem.X;
                Panel.SetZIndex(dragItem.Visual, 10);
                dragItem.Visual.Opacity = 0.92;
            }
            if (dragging) ReorderWhileDragging();
            WatchPreview();
            StartAnimating();
        }

        // ================================================================== Réorganisation (glisser-déposer)

        void OnLeftDown(object sender, MouseButtonEventArgs e)
        {
            var p = e.GetPosition(root);
            if (p.Y < panelTop - 28) return;
            var it = HitTest(p.X);
            if (it != null && it.Kind == ItemKind.Trash) BlockPreview();
            if (it == null || it.Kind != ItemKind.App) return;
            BlockPreview();
            dragCandidate = it;
            dragStart = p;
            overlay.CaptureMouse();
        }

        /// <summary>Indices (dans items) de la zone des applis épinglées.</summary>
        void PinnedRange(out int firstIdx, out int count)
        {
            firstIdx = items.FindIndex(i => i.Pinned != null);
            count = items.Count(i => i.Pinned != null);
            if (firstIdx < 0) firstIdx = items.FindIndex(i => i.Kind == ItemKind.Separator) + 1; // aucune épinglée
        }

        /// <summary>Icône visée pendant un glisser : l'appli déposée dessus formera un dossier avec elle.</summary>
        DockItem mergeTarget;

        void ReorderWhileDragging()
        {
            int f, n;
            PinnedRange(out f, out n);
            mergeTarget = null;
            if (n < (dragItem.Pinned == null ? 1 : 2)) return;
            int cur = items.IndexOf(dragItem) - f;
            double x = mouseX - dragOffset;

            // Icône épinglée la plus proche : au centre, on vise un dossier ; au-delà, on passe de l'autre côté.
            DockItem near = null; double best = double.MaxValue;
            for (int i = f; i < f + n; i++)
            {
                if (items[i] == dragItem) continue;
                double d = Math.Abs(x - items[i].BaseCenter);
                if (d < best) { best = d; near = items[i]; }
            }
            if (near == null) return;
            double dx = x - near.BaseCenter, zone = Slot * 0.3;
            if (Math.Abs(dx) < zone)
            {
                if (dragItem.Pinned == null || !dragItem.Pinned.IsFolder()) mergeTarget = near; // un dossier ne va pas dans un autre
                return;
            }
            if (dragItem.Pinned == null) return; // une appli ouverte non épinglée se place au dépôt
            int j = items.IndexOf(near) - f;
            bool pass = (j > cur && dx > 0) || (j < cur && dx < 0);
            if (!pass) return;

            items.RemoveAt(f + cur);
            items.Insert(f + j, dragItem);
            cfg.Pinned.Remove(dragItem.Pinned);
            cfg.Pinned.Insert(j, dragItem.Pinned);
            RecomputeBaseCenters();
        }

        void RecomputeBaseCenters()
        {
            double x = SideMargin + PadX;
            foreach (var it in items)
            {
                it.BaseCenter = x + it.Width / 2;
                x += it.Width + Gap;
            }
            signature = string.Join("|", items.Select(i => i.Key).ToArray());
        }

        void EndDrag()
        {
            var it = dragItem;
            dragging = false;
            dragItem = null;
            dragCandidate = null;
            if (it == null) return;
            Panel.SetZIndex(it.Visual, 0);
            it.Visual.Opacity = 1;

            var target = mergeTarget;
            mergeTarget = null;
            var dropped = it.Pinned ?? (string.IsNullOrEmpty(it.ExePath) ? null : Pin(it));
            if (target != null && dropped != null && target.Pinned != null)
            {
                MergeInto(dropped, target.Pinned); // déposée sur une autre appli : dossier
                settle = 0.6;
                StartAnimating();
                return;
            }

            if (it.Pinned != null)
            {
                cfg.Save();
                Shell.ConfigChanged(this); // même ordre sur les docks des autres écrans
            }
            else if (!string.IsNullOrEmpty(it.ExePath))
            {
                // Une appli ouverte déposée parmi les épinglées y est ajoutée à cet endroit.
                int f, n;
                PinnedRange(out f, out n);
                double x = mouseX - dragOffset;
                double limit = n > 0 ? items[f + n - 1].BaseCenter + Slot : items[f].BaseCenter;
                if (x < limit)
                {
                    double slot0 = n > 0 ? items[f].BaseCenter : x;
                    int at = n == 0 ? 0 : Math.Max(0, Math.Min(n, (int)Math.Round((x - slot0) / (Slot + Gap))));
                    cfg.Pinned.Insert(at, dropped);
                    cfg.Save();
                    Shell.ConfigChanged();
                }
            }
            settle = 0.6;
            StartAnimating();
        }

        void OnLeftClick(object sender, MouseButtonEventArgs e)
        {
            if (overlay.IsMouseCaptured)
            {
                bool wasDragging = dragging;
                if (dragging) EndDrag();
                dragCandidate = null;
                overlay.ReleaseMouseCapture();
                if (wasDragging) return; // un glisser-déposer n'est pas un clic
            }
            var p = e.GetPosition(root);
            if (p.Y < panelTop - 28) return;
            var it = HitTest(p.X);
            if (it == null) return;

            switch (it.Kind)
            {
                case ItemKind.Launcher:
                    ToggleStart(it);        // menu Démarrer de Galet (la touche Windows ouvre toujours celui de Windows)
                    break;
                case ItemKind.Status:
                    if (OverSpeaker(p)) { ToggleVolume(it); break; }
                    if (OverGlyph(chevronGlyph, p)) { OpenTrayOverflow(it); break; }
                    if (p.Y < panelTop + PadTop + Slot / 2) ToggleQuick(it);              // réglages rapides de Galet
                    else ToggleNotifs(it);                                               // notifications et calendrier de Galet
                    break;
                case ItemKind.App:
                    ClickApp(it);
                    break;
                case ItemKind.Claude:
                    ClaudeUsage.Refresh(true);
                    break;
                case ItemKind.Trash:
                    RecycleBin.Open();
                    break;
                case ItemKind.Media:
                    // Les trois boutons sont à droite : précédent, lecture/pause, suivant.
                    double rel = p.X - (it.X - it.Width / 2);
                    double btnStart = it.Width - 3 * MediaBtn;
                    if (rel >= btnStart)
                    {
                        int b = (int)((rel - btnStart) / MediaBtn);
                        if (b == 0) NowPlaying.Previous(); else if (b == 1) NowPlaying.PlayPause(); else NowPlaying.Next();
                    }
                    else NowPlaying.PlayPause();
                    break;
            }
        }

        // ================================================================== Musique en cours (dans le dock)

        const double MediaWidth = 250, MediaBtn = 30;
        Image mediaCover;
        TextBlock mediaTitle, mediaArtist;
        Border mediaPlayGlyph;

        FrameworkElement MakeMedia()
        {
            var ink = new SolidColorBrush(P.Ink);
            var sub = new SolidColorBrush(Color.FromArgb(150, P.Ink.R, P.Ink.G, P.Ink.B));
            var g = new Grid { Width = MediaWidth, Height = Slot, Background = Brushes.Transparent };
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(44) });
            g.ColumnDefinitions.Add(new ColumnDefinition());
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(3 * MediaBtn) });

            mediaCover = new Image { Width = 40, Height = 40, Stretch = Stretch.UniformToFill, VerticalAlignment = VerticalAlignment.Center };
            RenderOptions.SetBitmapScalingMode(mediaCover, BitmapScalingMode.HighQuality);
            var coverFrame = new Border
            {
                Width = 40, Height = 40, CornerRadius = new CornerRadius(8), Background = new SolidColorBrush(P.LauncherTile),
                VerticalAlignment = VerticalAlignment.Center, Child = mediaCover,
                Clip = new RectangleGeometry(new Rect(0, 0, 40, 40), 8, 8)
            };
            g.Children.Add(coverFrame);

            var texts = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(6, 0, 4, 0) };
            mediaTitle = new TextBlock { Foreground = ink, FontSize = 12.5, FontWeight = FontWeights.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis };
            mediaArtist = new TextBlock { Foreground = sub, FontSize = 11, TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(0, 1, 0, 0) };
            texts.Children.Add(mediaTitle);
            texts.Children.Add(mediaArtist);
            Grid.SetColumn(texts, 1);
            g.Children.Add(texts);

            var btns = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            btns.Children.Add(MediaIcons.Make(MediaIcons.Previous, ink, 15, MediaBtn));
            mediaPlayGlyph = MediaIcons.Make(MediaIcons.Play, ink, 20, MediaBtn);
            btns.Children.Add(mediaPlayGlyph);
            btns.Children.Add(MediaIcons.Make(MediaIcons.Next, ink, 15, MediaBtn));
            Grid.SetColumn(btns, 2);
            g.Children.Add(btns);

            UpdateMedia();
            return g;
        }

        void UpdateMedia()
        {
            if (mediaTitle == null) return;
            mediaTitle.Text = NowPlaying.Title ?? "";
            mediaArtist.Text = string.IsNullOrEmpty(NowPlaying.Artist) ? (NowPlaying.App ?? "") : NowPlaying.Artist;
            mediaCover.Source = NowPlaying.Cover;
            MediaIcons.Set(mediaPlayGlyph, NowPlaying.IsPlaying ? MediaIcons.Pause : MediaIcons.Play);
        }

        void OnNowPlayingChanged()
        {
            UpdateMedia();
            bool shown = items.Any(i => i.Kind == ItemKind.Media);
            if (shown != (cfg.DockMedia && NowPlaying.Available)) Refresh();
        }

        void ClickApp(DockItem it)
        {
            if (it.Pinned != null && it.Pinned.IsFolder()) { ToggleFolder(it); return; }
            var wins = it.Windows.Where(w => Native.IsWindow(w.Handle)).ToList();
            // Une fenêtre de l'Explorateur Windows déjà ouverte ne doit pas prendre la place de celui de Galet.
            if (IsExplorer(it)) wins = wins.Where(w => w.Ours).ToList();
            if (wins.Count == 0)
            {
                Launch(it);
                return;
            }
            IntPtr fg = WindowTracker.RootOf(Native.GetForegroundWindow());
            int idx = wins.FindIndex(w => w.Handle == fg);
            if (idx >= 0)
            {
                if (wins.Count == 1) Native.ShowWindowAsync(fg, Native.SW_MINIMIZE);
                else WindowTracker.Activate(wins[wins.Count - 1].Handle); // fait défiler les fenêtres de l'appli
            }
            else
            {
                bool allMin = wins.All(w => Native.IsIconic(w.Handle));
                if (allMin) foreach (var w in wins.AsEnumerable().Reverse()) Native.ShowWindowAsync(w.Handle, Native.SW_RESTORE);
                WindowTracker.Activate(wins[0].Handle);
            }
            SoonRefresh();
        }

        /// <summary>L'icône « Explorateur de fichiers » ouvre celui de Galet ; celui de Windows reste dans son menu.</summary>
        static bool IsExplorer(DockItem it)
        {
            string p = it.Pinned != null ? (string.IsNullOrEmpty(it.Pinned.Launch) ? it.Pinned.Path : it.Pinned.Launch) : it.ExePath;
            return string.Equals(p, WindowTracker.ExplorerPath, StringComparison.OrdinalIgnoreCase) && (it.Pinned == null || string.IsNullOrEmpty(it.Pinned.Arguments));
        }

        /// <summary>L'appli ouverte, prête à être gardée dans le dock.</summary>
        static PinnedApp Pin(DockItem it) { return Pin(it.Name, it.ExePath); }

        internal static PinnedApp Pin(string name, string path)
        {
            return new PinnedApp { Name = name, Path = path, Launch = StoreId(path) };
        }

        static string StoreId(string path)
        {
            try { return GaletConfig.StoreLaunch(path, () => StartApps.All().Select(a => a.Id).ToList()); }
            catch (Exception ex) { Log.Write("Appli du Store : " + ex.Message); return null; }
        }

        void Launch(DockItem it) { Launch(it, false); }
        void Launch(DockItem it, bool windows)
        {
            if (it.Pinned != null && (it.Pinned.Path ?? "").IndexOf(":\\", StringComparison.Ordinal) == 1 && !System.IO.File.Exists(it.Pinned.Path) && !System.IO.Directory.Exists(it.Pinned.Path))
            {
                // Mise à jour pendant que le dock tournait : l'appli a changé de dossier.
                string before = it.Pinned.Path;
                GaletConfig.FollowUpdates(new List<PinnedApp> { it.Pinned });
                if (it.Pinned.Path != before)
                {
                    it.ExePath = it.Pinned.Path;
                    cfg.Save();
                    app.Dispatcher.BeginInvoke(new Action(Invalidate), DispatcherPriority.Background); // son icône revient aussi
                }
            }
            // Appli du Store gardée dans le dock par une ancienne version : on retrouve son identifiant, une fois pour toutes.
            if (it.Pinned != null && string.IsNullOrEmpty(it.Pinned.Launch) && string.IsNullOrEmpty(it.Pinned.Arguments))
            {
                string id = StoreId(it.Pinned.Path);
                if (id != null) { it.Pinned.Launch = id; cfg.Save(); }
            }
            string target = it.Pinned != null ? (string.IsNullOrEmpty(it.Pinned.Launch) ? it.Pinned.Path : it.Pinned.Launch) : it.ExePath;
            if (string.IsNullOrEmpty(target)) return;
            bool files = !windows && IsExplorer(it);
            try
            {
                var psi = files ? new ProcessStartInfo(WindowTracker.SelfPath, "--fichiers") { UseShellExecute = false } : new ProcessStartInfo(target) { UseShellExecute = true };
                if (it.Pinned != null && !string.IsNullOrEmpty(it.Pinned.Arguments)) psi.Arguments = it.Pinned.Arguments;
                Process.Start(psi);
                UiSound.Play("launch");
                it.BounceT = 0;
                StartAnimating();
            }
            catch (Exception ex)
            {
                Log.Write("Lancement " + target + " : " + ex.Message);
                var win = ex as System.ComponentModel.Win32Exception;
                if (win == null || win.NativeErrorCode != 1223 /*la personne a dit non à Windows*/)
                    app.Dispatcher.BeginInvoke(new Action(delegate { LaunchFailed(it); }), DispatcherPriority.Background);
            }
            SoonRefresh();
        }

        /// <summary>Plutôt que rien du tout : on dit que l'appli ne s'ouvre pas, et on propose de l'enlever si elle n'existe plus.</summary>
        void LaunchFailed(DockItem it)
        {
            var pin = it.Pinned;
            bool gone = pin != null && (pin.Path ?? "").IndexOf(":\\", StringComparison.Ordinal) == 1 && !System.IO.File.Exists(pin.Path) && !System.IO.Directory.Exists(pin.Path);
            if (!gone) { MessageBox.Show("Windows n'arrive pas à ouvrir « " + it.Name + " ».", "Galet", MessageBoxButton.OK, MessageBoxImage.Information); return; }
            if (MessageBox.Show("« " + it.Name + " » n'est plus sur ce PC.\n\nL'enlever du dock ?", "Galet", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;
            cfg.Pinned.Remove(pin); cfg.Save(); Shell.ConfigChanged();
        }

        void SoonRefresh()
        {
            var t = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(180) };
            t.Tick += delegate { t.Stop(); Refresh(); };
            t.Start();
        }

        // ================================================================== Menus contextuels

        void OnRightClick(object sender, MouseButtonEventArgs e)
        {
            var p = e.GetPosition(root);
            if (p.Y < panelTop - 28) return;
            var it = HitTest(p.X);
            if (it == null && (p.X < SideMargin || p.X > SideMargin + panelW || p.Y < panelTop)) return;

            BlockPreview();
            var menu = new ContextMenu { Placement = System.Windows.Controls.Primitives.PlacementMode.MousePoint };
            if (it == null) FillGaletMenu(menu);
            else if (it.Kind == ItemKind.App && it.Pinned != null && it.Pinned.IsFolder()) FillFolderMenu(menu, it);
            else if (it.Kind == ItemKind.App) FillAppMenu(menu, it);
            else if (it.Kind == ItemKind.Trash) FillTrashMenu(menu);
            else FillGaletMenu(menu);
            menu.IsOpen = true;
            e.Handled = true;
        }

        void FillAppMenu(ContextMenu menu, DockItem it)
        {
            menu.Items.Add(new MenuItem { Header = it.Name, FontWeight = FontWeights.SemiBold, IsHitTestVisible = false });
            menu.Items.Add(MenuSep());

            if (it.Windows.Count > 1)
            {
                foreach (var w in it.Windows.Take(8))
                {
                    var win = w;
                    string title = win.Title.Length > 48 ? win.Title.Substring(0, 47) + "…" : win.Title;
                    menu.Items.Add(Item(title, delegate { WindowTracker.Activate(win.Handle); }));
                }
                menu.Items.Add(MenuSep());
            }

            menu.Items.Add(Item(it.Windows.Count > 0 ? "Nouvelle fenêtre" : "Ouvrir", delegate { Launch(it); }));
            if (IsExplorer(it))
            {
                menu.Items.Add(Item("Ouvrir celui de Windows", delegate { Launch(it, true); }));
                var link = Item("Ouvrir tous les dossiers avec Galet", delegate
                {
                    cfg.FoldersInWindows = !cfg.FoldersInWindows; cfg.Save();
                    try { FolderLink.Apply(!cfg.FoldersInWindows); } catch (Exception ex) { Log.Write("Dossiers de Windows : " + ex.Message); }
                });
                link.IsChecked = !cfg.FoldersInWindows;
                menu.Items.Add(link);
            }

            if (it.Pinned != null)
            {
                menu.Items.Add(Item("Retirer du dock", delegate { cfg.Pinned.Remove(it.Pinned); cfg.Save(); Shell.ConfigChanged(); }));
            }
            else if (!string.IsNullOrEmpty(it.ExePath))
                menu.Items.Add(Item("Garder dans le dock", delegate
                {
                    cfg.Pinned.Add(Pin(it));
                    cfg.Save(); Shell.ConfigChanged();
                }));
            AddFolderChoices(menu, it);

            if (it.Windows.Count > 0)
            {
                menu.Items.Add(MenuSep());
                menu.Items.Add(Item(it.Windows.Count > 1 ? "Fermer toutes les fenêtres" : "Fermer", delegate
                {
                    foreach (var w in it.Windows) Native.PostMessage(w.Handle, Native.WM_CLOSE, IntPtr.Zero, IntPtr.Zero);
                    SoonRefresh();
                }));
            }
        }

        /// <summary>L'essentiel seulement : tout le reste est dans les réglages.</summary>
        void FillGaletMenu(ContextMenu menu)
        {
            if (Updater.Ready != null)
            {
                menu.Items.Add(Item("Relancer pour mettre à jour", delegate { Updater.Relaunch(); }));
                menu.Items.Add(MenuSep());
            }
            menu.Items.Add(Item("Créer un dossier dans le dock", delegate { NewFolder(null); }));
            menu.Items.Add(Item("Changer le fond d'écran", delegate { Shell.PickWallpaper(); }));
            menu.Items.Add(Item("Réglages", delegate { Shell.OpenSettings(); }));
            menu.Items.Add(MenuSep());
            menu.Items.Add(Item("Quitter Galet", delegate { Shell.Shutdown(); }));
        }

        static MenuItem Item(string header, RoutedEventHandler onClick)
        {
            var m = new MenuItem { Header = header };
            if (onClick != null) m.Click += onClick;
            return m;
        }

        Separator MenuSep()
        {
            return new Separator { Style = (Style)app.Resources["GaletSep"] };
        }
    }
}
