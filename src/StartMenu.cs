using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Effects;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using System.Windows.Threading;

namespace Galet
{
    /// <summary>Une appli du menu : son nom et son identifiant dans « shell:AppsFolder » (chemin ou AUMID).</summary>
    class StartApp
    {
        public string Name, Id;
    }

    /// <summary>
    /// Toutes les applis installées, telles que Windows les liste (classiques et du Store), avec leurs icônes.
    /// La liste et les icônes sont gardées en mémoire : la deuxième ouverture du menu est immédiate.
    /// </summary>
    static class StartApps
    {
        static List<StartApp> cached;
        static DateTime cachedAt;
        static readonly Dictionary<string, ImageSource> icons = new Dictionary<string, ImageSource>(StringComparer.OrdinalIgnoreCase);
        static readonly object gate = new object();

        static readonly string[] JunkWords = { "uninstall", "désinstaller", "desinstaller", "readme", "lisez-moi", "release notes", "website", "site web", "documentation", "license", "licence", "help", "aide de " };
        static readonly string[] JunkExt = { ".url", ".txt", ".chm", ".htm", ".html", ".pdf", ".ini", ".rtf", ".msc" };

        /// <summary>À appeler depuis un fil STA (COM du shell).</summary>
        public static List<StartApp> All()
        {
            lock (gate)
            {
                if (cached != null && (DateTime.UtcNow - cachedAt).TotalSeconds < 120) return cached;
                var list = new List<StartApp>();
                try
                {
                    dynamic shell = Activator.CreateInstance(Type.GetTypeFromProgID("Shell.Application"));
                    dynamic folder = shell.NameSpace("shell:AppsFolder");
                    foreach (dynamic item in folder.Items())
                    {
                        string name = item.Name, id = item.Path;
                        if (string.IsNullOrWhiteSpace(name) || string.IsNullOrWhiteSpace(id)) continue;
                        string low = name.ToLowerInvariant(), lowId = id.ToLowerInvariant();
                        if (JunkWords.Any(w => low.Contains(w)) || JunkExt.Any(x => lowId.EndsWith(x))) continue;
                        list.Add(new StartApp { Name = name.Trim(), Id = id });
                    }
                }
                catch (Exception ex) { Log.Write("Liste des applis : " + ex.Message); }
                cached = list.GroupBy(a => a.Name, StringComparer.CurrentCultureIgnoreCase).Select(g => g.First())
                             .OrderBy(a => a.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
                cachedAt = DateTime.UtcNow;
                return cached;
            }
        }

        public static void Launch(StartApp a)
        {
            if (string.Equals(a.Id, "Microsoft.Windows.Explorer", StringComparison.OrdinalIgnoreCase)) { WindowTracker.OpenFiles(); return; }
            try { Process.Start(new ProcessStartInfo("explorer.exe", "shell:AppsFolder\\" + a.Id) { UseShellExecute = false }); }
            catch (Exception ex) { Log.Write("Lancement de " + a.Name + " : " + ex.Message); }
        }

        public static ImageSource CachedIcon(string id)
        {
            ImageSource s;
            lock (icons) return icons.TryGetValue(id, out s) ? s : null;
        }

        // ---- Icône d'un élément du shell (marche aussi pour les applis du Store, sans fichier .exe)
        [ComImport, Guid("bcc18b79-ba16-442f-80c4-8a59c30c463b"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IShellItemImageFactory { [PreserveSig] int GetImage(SIZE size, int flags, out IntPtr hbm); }
        [StructLayout(LayoutKind.Sequential)] struct SIZE { public int cx, cy; }
        [StructLayout(LayoutKind.Sequential)]
        struct BITMAP { public int bmType, bmWidth, bmHeight, bmWidthBytes; public short bmPlanes, bmBitsPixel; public IntPtr bmBits; }
        [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
        static extern int SHCreateItemFromParsingName(string path, IntPtr pbc, ref Guid riid, [MarshalAs(UnmanagedType.Interface)] out IShellItemImageFactory f);
        [DllImport("gdi32.dll")] static extern int GetObject(IntPtr h, int size, out BITMAP bm);
        [DllImport("gdi32.dll")] static extern bool DeleteObject(IntPtr h);

        /// <summary>Charge (et garde) l'icône. À appeler depuis un fil d'arrière-plan STA.</summary>
        public static ImageSource LoadIcon(string id, int px)
        {
            ImageSource done = CachedIcon(id);
            if (done != null) return done;
            var result = ShellImage("shell:AppsFolder\\" + id, px, 0x4 /*SIIGBF_ICONONLY*/);
            if (result != null) lock (icons) icons[id] = result;
            return result;
        }

        [DllImport("gdi32.dll")] static extern IntPtr CreateCompatibleDC(IntPtr dc);
        [DllImport("gdi32.dll")] static extern bool DeleteDC(IntPtr dc);
        [DllImport("gdi32.dll")] static extern int GetDIBits(IntPtr dc, IntPtr bmp, int start, int lines, [Out] byte[] bits, [In, Out] byte[] info, int usage);

        /// <summary>L'image que Windows donne à un élément (icône, ou miniature selon « flags »). Fil d'arrière-plan STA.</summary>
        public static ImageSource ShellImage(string path, int px, int flags)
        {
            ImageSource result = null;
            IntPtr hbm = IntPtr.Zero;
            try
            {
                Guid iid = typeof(IShellItemImageFactory).GUID;
                IShellItemImageFactory f;
                if (SHCreateItemFromParsingName(path, IntPtr.Zero, ref iid, out f) != 0 || f == null) return null;
                int hr = f.GetImage(new SIZE { cx = px, cy = px }, flags, out hbm);
                Marshal.ReleaseComObject(f);
                if (hr != 0 || hbm == IntPtr.Zero) return null;
                BITMAP bm;
                if (GetObject(hbm, Marshal.SizeOf(typeof(BITMAP)), out bm) == 0 || bm.bmBits == IntPtr.Zero || bm.bmBitsPixel != 32) return null;
                int w = bm.bmWidth, h = Math.Abs(bm.bmHeight), stride = w * 4;
                // Rangée de haut en bas ou de bas en haut selon les cas, et son en-tête ne le dit pas : GDI, lui, le sait.
                var px4 = new byte[stride * h];
                var head = new byte[40];   // BITMAPINFOHEADER, hauteur négative = de haut en bas
                BitConverter.GetBytes(40).CopyTo(head, 0);
                BitConverter.GetBytes(w).CopyTo(head, 4);
                BitConverter.GetBytes(-h).CopyTo(head, 8);
                head[12] = 1; head[14] = 32;
                IntPtr dc = CreateCompatibleDC(IntPtr.Zero);
                int lines = GetDIBits(dc, hbm, 0, h, px4, head, 0);
                DeleteDC(dc);
                if (lines == 0) return null;
                bool anyAlpha = false;
                for (int i = 3; i < px4.Length; i += 4) if (px4[i] != 0) { anyAlpha = true; break; }
                if (!anyAlpha) for (int i = 3; i < px4.Length; i += 4) px4[i] = 255;   // icône sans transparence
                var bs = BitmapSource.Create(w, h, 96, 96, PixelFormats.Pbgra32, null, px4, stride);
                bs.Freeze();
                result = bs;
            }
            catch (Exception ex) { Log.Write("Icône de " + path + " : " + ex.Message); }
            finally { if (hbm != IntPtr.Zero) DeleteObject(hbm); }
            return result;
        }
    }

    /// <summary>Le contenu du menu Démarrer de Galet : recherche, grille des applis, compte et alimentation.</summary>
    class StartPanel
    {
        public readonly FrameworkElement Root;
        public readonly TextBox Search;
        public Action Close = delegate { };

        readonly Palette P;
        readonly WrapPanel grid;
        readonly TextBlock count, empty;
        readonly ScrollViewer scroll;
        readonly Dictionary<string, Image> images = new Dictionary<string, Image>(StringComparer.OrdinalIgnoreCase);
        List<StartApp> apps = new List<StartApp>();
        List<StartApp> shown = new List<StartApp>();
        int selected;
        readonly List<Border> cells = new List<Border>();

        const double CellW = 100, CellH = 96, Cols = 6, IconPx = 44;
        static readonly FontFamily IconFont = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets");

        Brush Ink(double a) { return new SolidColorBrush(Color.FromArgb((byte)Math.Round(a * 255), P.Ink.R, P.Ink.G, P.Ink.B)); }
        Brush Soft { get { return new SolidColorBrush(P.Dark ? Color.FromArgb(26, 255, 255, 255) : Color.FromArgb(18, 0, 0, 0)); } }
        Brush Hover { get { return new SolidColorBrush(P.Dark ? Color.FromArgb(34, 255, 255, 255) : Color.FromArgb(22, 0, 0, 0)); } }

        public StartPanel(Palette palette, string userName)
        {
            P = palette;
            var body = new StackPanel { Width = CellW * Cols };

            // ---- Recherche
            Search = new TextBox
            {
                Background = Brushes.Transparent, BorderThickness = new Thickness(0), Foreground = Ink(1), CaretBrush = Ink(1),
                FontSize = 14, VerticalContentAlignment = VerticalAlignment.Center, Padding = new Thickness(0), Margin = new Thickness(40, 0, 16, 0)
            };
            var hint = new TextBlock { Text = "Rechercher une appli", Foreground = Ink(.5), FontSize = 14, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(42, 0, 0, 0), IsHitTestVisible = false };
            var glyph = new TextBlock { Text = "", FontFamily = IconFont, FontSize = 14, Foreground = Ink(.6), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(16, 0, 0, 0), IsHitTestVisible = false };
            var searchBox = new Grid();
            searchBox.Children.Add(glyph); searchBox.Children.Add(hint); searchBox.Children.Add(Search);
            body.Children.Add(new Border { Height = 40, CornerRadius = new CornerRadius(20), Background = Soft, Child = searchBox, Margin = new Thickness(6, 0, 6, 0) });
            Search.TextChanged += delegate { hint.Visibility = Search.Text.Length == 0 ? Visibility.Visible : Visibility.Hidden; Filter(); };
            Search.PreviewKeyDown += OnKey;

            // ---- En-tête de la grille
            var head = new Grid { Margin = new Thickness(14, 18, 14, 8) };
            head.Children.Add(new TextBlock { Text = "Applications", FontSize = 12.5, FontWeight = FontWeights.SemiBold, Foreground = Ink(.92) });
            count = new TextBlock { FontSize = 12, Foreground = Ink(.5), HorizontalAlignment = HorizontalAlignment.Right };
            head.Children.Add(count);
            body.Children.Add(head);

            // ---- Grille (molette pour défiler, pas de barre visible)
            grid = new WrapPanel { Width = CellW * Cols };
            empty = new TextBlock { Text = "Aucune appli trouvée", Foreground = Ink(.5), FontSize = 13, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, Visibility = Visibility.Collapsed };
            scroll = new ScrollViewer { Height = CellH * 4, VerticalScrollBarVisibility = ScrollBarVisibility.Hidden, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, Content = grid, Focusable = false };
            var gridHost = new Grid();
            gridHost.Children.Add(scroll); gridHost.Children.Add(empty);
            body.Children.Add(gridHost);

            // ---- Pied : compte à gauche, actions à droite
            body.Children.Add(new Border { Height = 1, Background = new SolidColorBrush(P.Separator), Margin = new Thickness(6, 12, 6, 12) });
            var foot = new Grid { Margin = new Thickness(8, 0, 6, 0) };
            var who = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            string initial = string.IsNullOrEmpty(userName) ? "?" : userName.Substring(0, 1).ToUpperInvariant();
            who.Children.Add(new Border
            {
                Width = 30, Height = 30, CornerRadius = new CornerRadius(15), Background = Soft,
                Child = new TextBlock { Text = initial, FontSize = 13, FontWeight = FontWeights.SemiBold, Foreground = Ink(.95), HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center }
            });
            who.Children.Add(new TextBlock { Text = userName, FontSize = 13, Foreground = Ink(.92), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(10, 0, 0, 0) });
            foot.Children.Add(who);
            var actions = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
            actions.Children.Add(Round("", "Réglages de Galet", delegate { Close(); Shell.OpenSettings(); }));
            actions.Children.Add(Round("", "Paramètres Windows", delegate { Close(); Run("explorer.exe", "ms-settings:"); }));
            actions.Children.Add(Round("", "Verrouiller", delegate { Close(); LockWorkStation(); }));
            Border power = null;
            power = Round("", "Marche / arrêt", delegate { PowerMenu(power); });
            actions.Children.Add(power);
            foot.Children.Add(actions);
            body.Children.Add(foot);

            Root = body;
        }

        // ------------------------------------------------------------------ Données

        public void SetApps(List<StartApp> list)
        {
            apps = list ?? new List<StartApp>();
            Filter();
        }

        public void SetIcon(string id, ImageSource src)
        {
            Image img;
            if (src != null && images.TryGetValue(id, out img)) img.Source = src;
        }

        static string Fold(string s)
        {
            // « é » = « e » : on cherche sans accents ni majuscules.
            var sb = new StringBuilder();
            foreach (char c in s.Normalize(NormalizationForm.FormD))
                if (System.Globalization.CharUnicodeInfo.GetUnicodeCategory(c) != System.Globalization.UnicodeCategory.NonSpacingMark) sb.Append(char.ToLowerInvariant(c));
            return sb.ToString();
        }

        void Filter()
        {
            string q = Fold(Search.Text.Trim());
            if (q.Length == 0) shown = apps;
            else
                shown = apps.Where(a => Fold(a.Name).Contains(q))
                            .OrderBy(a => Fold(a.Name).StartsWith(q) ? 0 : 1).ThenBy(a => a.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
            grid.Children.Clear(); cells.Clear(); images.Clear();
            foreach (var a in shown) grid.Children.Add(Cell(a));
            count.Text = apps.Count == 0 ? "Chargement…" : shown.Count + (shown.Count > 1 ? " applis" : " appli");
            empty.Visibility = apps.Count > 0 && shown.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
            scroll.ScrollToTop();
            selected = q.Length > 0 && shown.Count > 0 ? 0 : -1;
            Highlight();
        }

        FrameworkElement Cell(StartApp a)
        {
            var img = new Image { Width = IconPx, Height = IconPx, Source = StartApps.CachedIcon(a.Id), Stretch = Stretch.Uniform };
            RenderOptions.SetBitmapScalingMode(img, BitmapScalingMode.HighQuality);
            img.Effect = new DropShadowEffect { BlurRadius = 8, ShadowDepth = 2, Direction = 270, Opacity = P.Dark ? .35 : .16 };
            images[a.Id] = img;
            var name = new TextBlock
            {
                Text = a.Name, FontSize = 11.5, Foreground = Ink(.92), TextAlignment = TextAlignment.Center, TextWrapping = TextWrapping.Wrap,
                TextTrimming = TextTrimming.CharacterEllipsis, MaxHeight = 30, LineHeight = 14.5, LineStackingStrategy = LineStackingStrategy.BlockLineHeight,
                Margin = new Thickness(4, 7, 4, 0)
            };
            var sp = new StackPanel { VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, 9, 0, 0) };
            sp.Children.Add(img); sp.Children.Add(name);
            var cell = new Border { Width = CellW - 6, Height = CellH - 6, Margin = new Thickness(3), CornerRadius = new CornerRadius(14), Background = Brushes.Transparent, Child = sp, ToolTip = null, Cursor = Cursors.Hand };
            int index = cells.Count;
            cell.MouseEnter += delegate { selected = index; Highlight(); };
            cell.MouseLeave += delegate { if (selected == index && Search.Text.Length == 0) { selected = -1; Highlight(); } };
            cell.MouseLeftButtonUp += delegate { Open(a); };
            cells.Add(cell);
            return cell;
        }

        void Highlight()
        {
            for (int i = 0; i < cells.Count; i++) cells[i].Background = i == selected ? Hover : Brushes.Transparent;
        }

        void Open(StartApp a)
        {
            Close();
            StartApps.Launch(a);
        }

        void OnKey(object s, KeyEventArgs e)
        {
            int n = shown.Count;
            if (e.Key == Key.Enter) { if (n > 0) Open(shown[Math.Max(0, selected)]); e.Handled = true; return; }
            int step = e.Key == Key.Right ? 1 : e.Key == Key.Left && Search.CaretIndex == 0 ? -1 : e.Key == Key.Down ? (int)Cols : e.Key == Key.Up ? -(int)Cols : 0;
            if (e.Key == Key.Right && Search.CaretIndex < Search.Text.Length) step = 0;   // on déplace d'abord le curseur du texte
            if (step == 0 || n == 0) return;
            selected = selected < 0 ? 0 : Math.Max(0, Math.Min(n - 1, selected + step));
            Highlight();
            cells[selected].BringIntoView();
            e.Handled = true;
        }

        // ------------------------------------------------------------------ Pied

        Border Round(string glyph, string tip, Action act)
        {
            var b = new Border
            {
                Width = 34, Height = 34, CornerRadius = new CornerRadius(17), Background = Brushes.Transparent, Margin = new Thickness(4, 0, 0, 0), Cursor = Cursors.Hand, ToolTip = tip,
                Child = new TextBlock { Text = glyph, FontFamily = IconFont, FontSize = 15, Foreground = Ink(.9), HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center }
            };
            b.MouseEnter += delegate { b.Background = Hover; };
            b.MouseLeave += delegate { b.Background = Brushes.Transparent; };
            b.MouseLeftButtonUp += delegate { act(); };
            return b;
        }

        [DllImport("user32.dll")] static extern bool LockWorkStation();

        static void Run(string exe, string args)
        {
            try { Process.Start(new ProcessStartInfo(exe, args) { UseShellExecute = false, CreateNoWindow = true }); }
            catch (Exception ex) { Log.Write(exe + " : " + ex.Message); }
        }

        void PowerMenu(FrameworkElement anchor)
        {
            var menu = new ContextMenu { PlacementTarget = anchor, Placement = System.Windows.Controls.Primitives.PlacementMode.Top };
            Action<string, Action> add = delegate (string text, Action act)
            {
                var m = new MenuItem { Header = text };
                m.Click += delegate { Close(); act(); };
                menu.Items.Add(m);
            };
            add("Mettre en veille", delegate { System.Windows.Forms.Application.SetSuspendState(System.Windows.Forms.PowerState.Suspend, false, false); });
            add("Redémarrer", delegate { Run("shutdown.exe", "/r /t 0"); });
            add("Arrêter", delegate { Run("shutdown.exe", "/s /t 0"); });
            menu.IsOpen = true;
        }
    }

    partial class Dock
    {
        Window startPopup;
        DateTime startClosedAt;

        [DllImport("secur32.dll", CharSet = CharSet.Unicode)] static extern bool GetUserNameEx(int format, StringBuilder name, ref int size);

        static string UserDisplayName()
        {
            try
            {
                var sb = new StringBuilder(256); int n = sb.Capacity;
                if (GetUserNameEx(3 /*NameDisplay*/, sb, ref n) && sb.Length > 0) return sb.ToString();
            }
            catch { }
            return Environment.UserName;
        }

        public bool OnMonitor(int x, int y)
        {
            return x >= targetMonitor.left && x < targetMonitor.right && y >= targetMonitor.top && y < targetMonitor.bottom;
        }

        /// <summary>Touche Windows : ouvre ou ferme le menu, ancré sur le logo du dock.</summary>
        public void ToggleStartFromKey()
        {
            if (startPopup != null) { CloseStart(); return; }
            var it = items.FirstOrDefault(i => i.Kind == ItemKind.Launcher) ?? items.FirstOrDefault();
            if (it != null) OpenStart(it);
        }

        void ToggleStart(DockItem it)
        {
            if ((DateTime.Now - startClosedAt).TotalMilliseconds < 350) return; // le clic qui l'a fermé
            if (startPopup != null) { CloseStart(); return; }
            OpenStart(it);
        }

        [DllImport("user32.dll")] static extern bool AttachThreadInput(uint a, uint b, bool attach);
        [DllImport("kernel32.dll")] static extern uint GetCurrentThreadId();

        /// <summary>Windows refuse le premier plan à une appli en arrière-plan : on se rattache un instant à la fenêtre active.</summary>
        static void ForceForeground(IntPtr h)
        {
            try
            {
                uint dummy, fg = Native.GetWindowThreadProcessId(Native.GetForegroundWindow(), out dummy), me = GetCurrentThreadId();
                if (fg != 0 && fg != me)
                {
                    AttachThreadInput(me, fg, true);
                    Native.SetForegroundWindow(h);
                    AttachThreadInput(me, fg, false);
                }
                else Native.SetForegroundWindow(h);
            }
            catch { }
        }

        void CloseStart()
        {
            if (startPopup == null) return;
            var w = startPopup;
            startPopup = null;
            startClosedAt = DateTime.Now;
            try { w.Close(); } catch { }
        }

        void OpenStart(DockItem it)
        {
            var content = new StartPanel(P, UserDisplayName());
            content.Close = CloseStart;

            var glass = new Border { CornerRadius = new CornerRadius(26) };
            var panel = new Border
            {
                CornerRadius = new CornerRadius(26), Padding = new Thickness(16, 18, 16, 14),
                Background = new SolidColorBrush(P.PanelBg),
                BorderBrush = new SolidColorBrush(P.Hairline), BorderThickness = new Thickness(1), Child = content.Root
            };
            var shell = new Grid { Margin = new Thickness(24, 24, 24, 30) };
            shell.Children.Add(new Border { CornerRadius = new CornerRadius(26), Background = Brushes.Black, Opacity = P.ShadowOpacity * 0.8, Effect = new BlurEffect { Radius = 30 }, Margin = new Thickness(0, 8, 0, -8), IsHitTestVisible = false });
            shell.Children.Add(new Border { CornerRadius = new CornerRadius(26), ClipToBounds = true, Child = glass });
            shell.Children.Add(panel);
            var scale = new ScaleTransform(0.94, 0.94);
            shell.RenderTransformOrigin = new Point(0.5, 1);
            shell.RenderTransform = scale;
            shell.Opacity = 0;

            double s = Monitors.Scale(targetMonitor);
            var w = new Window
            {
                WindowStyle = WindowStyle.None, AllowsTransparency = true, Background = Brushes.Transparent, ResizeMode = ResizeMode.NoResize,
                ShowInTaskbar = false, Topmost = true, SizeToContent = SizeToContent.WidthAndHeight, Title = "Galet — Menu",
                Left = targetMonitor.left / s + 40, Top = targetMonitor.top / s + 40, Content = shell,
                FontFamily = new FontFamily("Segoe UI Variable Text, Segoe UI")
            };
            TextOptions.SetTextFormattingMode(w, TextFormattingMode.Display);
            w.SourceInitialized += delegate
            {
                var h = new WindowInteropHelper(w).Handle;
                Native.SetWindowLong(h, -20, Native.GetWindowLong(h, -20) | 0x80 /*WS_EX_TOOLWINDOW*/);
            };
            // Le menu d'alimentation prend le focus un instant : on ne ferme que si le focus part vraiment ailleurs.
            w.Deactivated += delegate
            {
                app.Dispatcher.BeginInvoke(new Action(delegate
                {
                    if (startPopup == w && !w.IsActive && !w.IsKeyboardFocusWithin) CloseStart();
                }), DispatcherPriority.Background);
            };
            w.PreviewKeyDown += delegate (object o, KeyEventArgs e) { if (e.Key == Key.Escape) { CloseStart(); e.Handled = true; } };
            w.ContentRendered += delegate
            {
                PlaceFolder(w, it, glass);
                var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
                var d = new Duration(TimeSpan.FromMilliseconds(180));
                scale.BeginAnimation(ScaleTransform.ScaleXProperty, new DoubleAnimation(0.94, 1, d) { EasingFunction = ease });
                scale.BeginAnimation(ScaleTransform.ScaleYProperty, new DoubleAnimation(0.94, 1, d) { EasingFunction = ease });
                shell.BeginAnimation(UIElement.OpacityProperty, new DoubleAnimation(0, 1, d));
            };

            startPopup = w;
            w.Show();
            ForceForeground(new WindowInteropHelper(w).Handle);
            w.Activate();
            content.Search.Focus();
            Keyboard.Focus(content.Search);

            // Liste des applis puis icônes, en arrière-plan : le menu s'ouvre tout de suite.
            int px = (int)Math.Round(48 * Math.Max(1, s));
            var t = new Thread(delegate ()
            {
                var list = StartApps.All();
                app.Dispatcher.BeginInvoke(new Action(delegate { if (startPopup == w) content.SetApps(list); }));
                foreach (var a in list)
                {
                    if (startPopup != w) return;
                    if (StartApps.CachedIcon(a.Id) != null) continue;
                    var icon = StartApps.LoadIcon(a.Id, px);
                    string id = a.Id;
                    if (icon != null) app.Dispatcher.BeginInvoke(new Action(delegate { if (startPopup == w) content.SetIcon(id, icon); }), DispatcherPriority.Background);
                }
            });
            t.IsBackground = true;
            t.SetApartmentState(ApartmentState.STA);
            t.Start();
        }
    }
}
