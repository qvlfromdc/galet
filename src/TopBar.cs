using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Linq;
using System.Net.NetworkInformation;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using Microsoft.Win32;
using Forms = System.Windows.Forms;

namespace Galet
{
    /// <summary>
    /// Barre du haut façon macOS, sur l'écran principal : logo (menu Démarrer), nom de l'appli active et son menu,
    /// menus classiques de l'appli (Fichier, Édition…) quand elle en a ; à droite musique en cours, réseau, son,
    /// batterie, date et heure. Réserve sa place en haut de l'écran comme une vraie barre système.
    /// </summary>
    class TopBar
    {
        const double BarH = 30;
        const string IconFont = "Segoe Fluent Icons, Segoe MDL2 Assets";

        [DllImport("user32.dll")] static extern IntPtr GetMenu(IntPtr hWnd);
        [DllImport("user32.dll")] static extern int GetMenuItemCount(IntPtr hMenu);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int GetMenuString(IntPtr hMenu, uint id, StringBuilder sb, int max, uint flags);
        [DllImport("user32.dll")] static extern IntPtr GetSubMenu(IntPtr hMenu, int pos);
        [DllImport("user32.dll")] static extern int TrackPopupMenuEx(IntPtr hMenu, uint flags, int x, int y, IntPtr hwnd, IntPtr tpm);

        readonly Application app;
        readonly Native.RECT mon;
        Window win;
        IntPtr hwnd;
        uint appBarMsg;
        bool registered;
        Border glass;
        Border bg;
        StackPanel left, menus, right;
        TextBlock appName, clock, wifi, battery, mediaText, mediaGlyph;
        Border mediaBox;
        DispatcherTimer timer;
        IntPtr target;          // fenêtre de l'appli active (hors Galet)
        string targetExe;
        IntPtr shownMenu;
        bool dark;
        string glassKey;

        public TopBar(Application app, Native.RECT monitor)
        {
            this.app = app;
            mon = monitor;
        }

        double Scale { get { return Monitors.Scale(mon); } }

        public void Start()
        {
            dark = IsDark();
            win = new Window
            {
                WindowStyle = WindowStyle.None, AllowsTransparency = true, Background = Brushes.Transparent, ResizeMode = ResizeMode.NoResize,
                ShowInTaskbar = false, Topmost = true, ShowActivated = false, Title = "Galet — barre",
                Left = mon.left / Scale + 10, Top = mon.top / Scale + 10, Width = 400, Height = BarH,
                FontFamily = new FontFamily("Segoe UI Variable Text, Segoe UI")
            };
            TextOptions.SetTextFormattingMode(win, TextFormattingMode.Display);
            win.SourceInitialized += delegate
            {
                hwnd = new WindowInteropHelper(win).Handle;
                Native.MakeToolWindow(hwnd);
                HwndSource.FromHwnd(hwnd).AddHook(WndProc);
            };
            Build();
            win.Show();
            RegisterAppBar();

            timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(400) };
            timer.Tick += delegate { Tick(); };
            timer.Start();
            NowPlaying.Changed += UpdateMedia;
            Tick();
            UpdateMedia();
        }

        public void Close()
        {
            try
            {
                if (timer != null) timer.Stop();
                NowPlaying.Changed -= UpdateMedia;
                if (registered) { var a = Native.NewAppBarData(hwnd); Native.SHAppBarMessage(Native.ABM_REMOVE, ref a); registered = false; }
                if (win != null) win.Close();
            }
            catch (Exception ex) { Log.Write("Barre du haut : " + ex.Message); }
        }

        // ------------------------------------------------------------------ Construction

        Brush Ink { get { return new SolidColorBrush(dark ? Color.FromRgb(242, 242, 247) : Color.FromRgb(24, 24, 30)); } }
        Brush Sub { get { return new SolidColorBrush(dark ? Color.FromArgb(170, 242, 242, 247) : Color.FromArgb(160, 24, 24, 30)); } }

        void Build()
        {
            var root = new Grid { UseLayoutRounding = true };
            glass = new Border();
            bg = new Border
            {
                Background = new SolidColorBrush(dark ? Color.FromArgb(150, 16, 16, 24) : Color.FromArgb(120, 255, 255, 255)),
                BorderBrush = new SolidColorBrush(dark ? Color.FromArgb(28, 255, 255, 255) : Color.FromArgb(20, 0, 0, 0)),
                BorderThickness = new Thickness(0, 0, 0, 1)
            };
            root.Children.Add(glass);
            root.Children.Add(bg);

            var row = new DockPanel { LastChildFill = true, Margin = new Thickness(10, 0, 12, 0) };
            left = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            right = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Right };
            DockPanel.SetDock(left, System.Windows.Controls.Dock.Left);
            DockPanel.SetDock(right, System.Windows.Controls.Dock.Right);
            row.Children.Add(left);
            row.Children.Add(right);
            row.Children.Add(new Border()); // espace central
            root.Children.Add(row);

            // ---- Gauche : logo Windows, appli active, menus de l'appli
            var logo = Pill(new Image { Source = IconStyle.Apply(WindowsMark(), IconStyle.Current, Galet.Accent.Get(Shell.Cfg.AccentColor, dark)), Width = 14, Height = 14 }, delegate { Native.PressKeys(0x5B); });
            left.Children.Add(logo);
            appName = new TextBlock { FontSize = 13, FontWeight = FontWeights.Bold, Foreground = Ink, VerticalAlignment = VerticalAlignment.Center };
            left.Children.Add(Pill(appName, delegate { ShowAppMenu(); }));
            menus = new StackPanel { Orientation = Orientation.Horizontal };
            left.Children.Add(menus);

            // ---- Droite : musique, réseau, son, batterie, date et heure
            mediaGlyph = new TextBlock { FontFamily = new FontFamily(IconFont), FontSize = 11, Foreground = new SolidColorBrush(Galet.Accent.Get(Shell.Cfg.AccentColor, dark)), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 6, 0) };
            mediaText = new TextBlock { FontSize = 12.5, Foreground = Ink, MaxWidth = 260, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center };
            var mediaRow = new StackPanel { Orientation = Orientation.Horizontal };
            mediaRow.Children.Add(mediaGlyph);
            mediaRow.Children.Add(mediaText);
            mediaBox = Pill(mediaRow, delegate { NowPlaying.PlayPause(); });
            mediaBox.ToolTip = "Lecture / pause";
            right.Children.Add(mediaBox);

            var sys = new StackPanel { Orientation = Orientation.Horizontal };
            wifi = Glyph("");
            battery = Glyph("");
            sys.Children.Add(wifi);
            sys.Children.Add(Glyph(""));
            sys.Children.Add(battery);
            right.Children.Add(Pill(sys, delegate { Native.PressKeys(0x5B, 0x41); }));   // Win+A : réglages rapides

            clock = new TextBlock { FontSize = 13, FontWeight = FontWeights.Medium, Foreground = Ink, VerticalAlignment = VerticalAlignment.Center };
            right.Children.Add(Pill(clock, delegate { Native.PressKeys(0x5B, 0x4E); })); // Win+N : notifications et calendrier

            win.Content = root;
        }

        TextBlock Glyph(string ch)
        {
            return new TextBlock { Text = ch, FontFamily = new FontFamily(IconFont), FontSize = 13, Foreground = Ink, Margin = new Thickness(5, 0, 5, 0), VerticalAlignment = VerticalAlignment.Center };
        }

        /// <summary>Zone cliquable arrondie qui s'éclaire au survol, comme dans la barre de macOS.</summary>
        Border Pill(UIElement content, Action click)
        {
            var b = new Border
            {
                Child = content, CornerRadius = new CornerRadius(6), Padding = new Thickness(8, 3, 8, 3), Margin = new Thickness(1, 0, 1, 0),
                Background = Brushes.Transparent, VerticalAlignment = VerticalAlignment.Center
            };
            var hover = new SolidColorBrush(dark ? Color.FromArgb(40, 255, 255, 255) : Color.FromArgb(28, 0, 0, 0));
            b.MouseEnter += delegate { b.Background = hover; };
            b.MouseLeave += delegate { b.Background = Brushes.Transparent; };
            b.MouseLeftButtonUp += delegate { click(); };
            return b;
        }

        static ImageSource WindowsMark()
        {
            const double size = 24, gap = 1.6, half = (size - gap) / 2;
            var grad = new LinearGradientBrush { StartPoint = new Point(0, 0), EndPoint = new Point(1, 1) };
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

        // ------------------------------------------------------------------ Mise à jour

        void Tick()
        {
            var now = DateTime.Now;
            clock.Text = now.ToString("ddd d MMM  HH:mm", CultureInfo.CurrentCulture);

            bool online = false;
            try { online = NetworkInterface.GetIsNetworkAvailable(); } catch { }
            wifi.Opacity = online ? 1 : .35;
            try
            {
                var ps = Forms.SystemInformation.PowerStatus;
                if ((ps.BatteryChargeStatus & Forms.BatteryChargeStatus.NoSystemBattery) != 0 || ps.BatteryChargeStatus == Forms.BatteryChargeStatus.Unknown)
                    battery.Visibility = Visibility.Collapsed;
                else
                {
                    battery.Visibility = Visibility.Visible;
                    int lvl = (int)Math.Round(ps.BatteryLifePercent * 10);
                    battery.Text = lvl >= 10 ? "" : ((char)(0xE850 + Math.Max(0, lvl))).ToString();
                }
            }
            catch { }

            // Appli active (on ignore Galet lui-même : la barre et le dock ne prennent jamais le focus)
            IntPtr fg = WindowTracker.RootOf(Native.GetForegroundWindow());
            uint pid;
            Native.GetWindowThreadProcessId(fg, out pid);
            if (fg != IntPtr.Zero && pid != (uint)Process.GetCurrentProcess().Id)
            {
                string cls = WindowTracker.ClassOf(fg);
                if (cls == "Progman" || cls == "WorkerW" || cls == "Shell_TrayWnd")
                {
                    target = IntPtr.Zero; targetExe = null;
                    appName.Text = "Bureau";
                }
                else if (fg != target)
                {
                    target = fg;
                    targetExe = WindowTracker.ProcessPath(pid);
                    var sb = new StringBuilder(256);
                    Native.GetWindowText(fg, sb, 256);
                    string title = sb.ToString();
                    // Les applis du Store tournent dans « ApplicationFrameHost » : leur titre est leur vrai nom.
                    bool frameHost = targetExe != null && System.IO.Path.GetFileName(targetExe).Equals("ApplicationFrameHost.exe", StringComparison.OrdinalIgnoreCase);
                    appName.Text = frameHost && title.Length > 0 ? title : WindowTracker.FriendlyName(targetExe, title);
                    if (frameHost) targetExe = null; // « Nouvelle fenêtre » / « Quitter » n'ont pas de sens ici
                }
            }
            UpdateClassicMenus();
            UpdateGlass();
        }

        void UpdateMedia()
        {
            bool show = NowPlaying.Available && !string.IsNullOrEmpty(NowPlaying.Title);
            mediaBox.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
            if (!show) return;
            mediaGlyph.Text = NowPlaying.IsPlaying ? "" : "";
            mediaText.Text = string.IsNullOrEmpty(NowPlaying.Artist) ? NowPlaying.Title : NowPlaying.Title + " — " + NowPlaying.Artist;
        }

        /// <summary>Menus classiques de l'appli (Fichier, Édition, Affichage…) quand elle en a, comme sur macOS.</summary>
        void UpdateClassicMenus()
        {
            IntPtr menu = target == IntPtr.Zero ? IntPtr.Zero : GetMenu(target);
            if (menu == shownMenu) return;
            shownMenu = menu;
            menus.Children.Clear();
            if (menu == IntPtr.Zero) return;
            int n = Math.Min(12, GetMenuItemCount(menu));
            for (int i = 0; i < n; i++)
            {
                var sb = new StringBuilder(128);
                GetMenuString(menu, (uint)i, sb, sb.Capacity, 0x400 /*MF_BYPOSITION*/);
                string title = sb.ToString().Replace("&", "");
                int tab = title.IndexOf('\t'); if (tab >= 0) title = title.Substring(0, tab);
                if (title.Trim().Length == 0) continue;
                int index = i;
                IntPtr owner = target, m = menu;
                var label = new TextBlock { Text = title, FontSize = 13, Foreground = Ink, VerticalAlignment = VerticalAlignment.Center };
                Border pill = null;
                pill = Pill(label, delegate { OpenClassicMenu(owner, m, index, pill); });
                menus.Children.Add(pill);
            }
        }

        void OpenClassicMenu(IntPtr owner, IntPtr menu, int index, FrameworkElement anchor)
        {
            IntPtr sub = GetSubMenu(menu, index);
            if (sub == IntPtr.Zero) return;
            var pt = anchor.PointToScreen(new Point(0, anchor.ActualHeight + 4));
            // Le menu appartient à l'appli : on l'affiche, puis on lui envoie la commande choisie.
            Native.SetForegroundWindow(hwnd);
            int cmd = TrackPopupMenuEx(sub, 0x0100 /*RETURNCMD*/ | 0x0080 /*NONOTIFY*/, (int)pt.X, (int)pt.Y, hwnd, IntPtr.Zero);
            WindowTracker.Activate(owner);
            if (cmd != 0) Native.PostMessage(owner, 0x0111 /*WM_COMMAND*/, new IntPtr(cmd), IntPtr.Zero);
        }

        /// <summary>Menu de l'appli active (clic sur son nom).</summary>
        void ShowAppMenu()
        {
            var cm = new ContextMenu { Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom, PlacementTarget = appName, HorizontalOffset = -8, VerticalOffset = 6 };
            IntPtr t = target;
            string exe = targetExe;
            if (t == IntPtr.Zero)
            {
                cm.Items.Add(Item("Ouvrir l'Explorateur", delegate { Process.Start("explorer.exe"); }));
                cm.Items.Add(Item("Paramètres Windows", delegate { Process.Start(new ProcessStartInfo("ms-settings:") { UseShellExecute = true }); }));
                cm.Items.Add(Item("Réglages de Galet…", delegate { Shell.OpenSettings(); }));
            }
            else
            {
                cm.Items.Add(new MenuItem { Header = appName.Text, FontWeight = FontWeights.SemiBold, IsHitTestVisible = false });
                cm.Items.Add(Sep());
                if (!string.IsNullOrEmpty(exe))
                    cm.Items.Add(Item("Nouvelle fenêtre", delegate { try { Process.Start(new ProcessStartInfo(exe) { UseShellExecute = true }); } catch { } }));
                cm.Items.Add(Item("Réduire", delegate { Native.ShowWindow(t, Native.SW_MINIMIZE); }));
                cm.Items.Add(Item(Native.IsZoomed(t) ? "Restaurer la taille" : "Agrandir", delegate
                {
                    Native.ShowWindow(t, Native.IsZoomed(t) ? Native.SW_RESTORE : 3 /*SW_MAXIMIZE*/);
                    WindowTracker.Activate(t);
                }));
                cm.Items.Add(Sep());
                cm.Items.Add(Item("Fermer la fenêtre", delegate { Native.PostMessage(t, Native.WM_CLOSE, IntPtr.Zero, IntPtr.Zero); }));
                if (!string.IsNullOrEmpty(exe))
                    cm.Items.Add(Item("Quitter " + appName.Text, delegate
                    {
                        foreach (var w in WindowTracker.GetWindows())
                            if (string.Equals(w.ExePath, exe, StringComparison.OrdinalIgnoreCase))
                                Native.PostMessage(w.Handle, Native.WM_CLOSE, IntPtr.Zero, IntPtr.Zero);
                    }));
            }
            cm.IsOpen = true;
        }

        static MenuItem Item(string header, RoutedEventHandler click)
        {
            var m = new MenuItem { Header = header };
            m.Click += click;
            return m;
        }
        Separator Sep() { return new Separator { Style = (Style)app.Resources["GaletSep"] }; }

        // ------------------------------------------------------------------ Place réservée en haut de l'écran

        void RegisterAppBar()
        {
            appBarMsg = Native.RegisterWindowMessage("GaletTopBarMessage");
            var abd = Native.NewAppBarData(hwnd);
            abd.uCallbackMessage = appBarMsg;
            Native.SHAppBarMessage(Native.ABM_NEW, ref abd);
            registered = true;
            Position();
        }

        void Position()
        {
            if (hwnd == IntPtr.Zero) return;
            int h = (int)Math.Round(BarH * Scale);
            var abd = Native.NewAppBarData(hwnd);
            abd.uEdge = 1; // ABE_TOP
            abd.rc = mon;
            abd.rc.bottom = mon.top + h;
            if (registered)
            {
                Native.SHAppBarMessage(Native.ABM_QUERYPOS, ref abd);
                abd.rc.bottom = abd.rc.top + h;
                Native.SHAppBarMessage(Native.ABM_SETPOS, ref abd);
            }
            Native.SetWindowPos(hwnd, IntPtr.Zero, mon.left, abd.rc.top, mon.right - mon.left, h, 0x0010 | 0x0004);
            glassKey = null;
            UpdateGlass();
        }

        void UpdateGlass()
        {
            int w = mon.right - mon.left, h = (int)Math.Round(BarH * Scale);
            string key = w + "x" + h;
            if (key == glassKey && glass.Background != null) return;
            glassKey = key;
            try
            {
                var img = Glass.Build(new Int32Rect(mon.left, mon.top, w, mon.bottom - mon.top), new Int32Rect(mon.left, mon.top, w, h), 40 * Scale);
                glass.Background = img == null ? null : new ImageBrush(img) { Stretch = Stretch.Fill };
            }
            catch { }
        }

        public void OnPreferenceChanged()
        {
            glassKey = null;
            bool d = IsDark();
            if (d != dark)
            {
                dark = d;
                Build();
                shownMenu = IntPtr.Zero;
                Tick();
                UpdateMedia();
            }
            UpdateGlass();
        }

        static readonly uint TaskbarCreatedMsg = Native.RegisterWindowMessage("TaskbarCreated");

        IntPtr WndProc(IntPtr h, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
        {
            if (msg == (int)TaskbarCreatedMsg)
            {
                app.Dispatcher.BeginInvoke(new Action(delegate { registered = false; RegisterAppBar(); }), DispatcherPriority.Background);
            }
            else if (appBarMsg != 0 && msg == (int)appBarMsg)
            {
                int code = wParam.ToInt32();
                if (code == 1) Position();
                else if (code == 2) win.Visibility = lParam != IntPtr.Zero ? Visibility.Hidden : Visibility.Visible; // plein écran
            }
            return IntPtr.Zero;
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
    }
}
