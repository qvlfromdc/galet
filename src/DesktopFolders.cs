using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Effects;
using System.Windows.Threading;
using Microsoft.Win32;

namespace Galet
{
    /// <summary>
    /// Dossiers posés sur le bureau, comme sur l'écran d'accueil d'un téléphone : une tuile avec les raccourcis en miniature
    /// et un nom. On y glisse des raccourcis du bureau ; un clic l'ouvre en grille. Déplaçable à la souris.
    /// </summary>
    class DesktopFolderManager
    {
        readonly Native.RECT mon;
        readonly List<DesktopFolderTile> tiles = new List<DesktopFolderTile>();
        DispatcherTimer watchdog;
        public static string KeyOf(GaletConfig c)
        {
            return string.Join(";", c.DesktopFolders.Select(f => f.Id + "=" + f.Name + "@" + f.X + "," + f.Y + ":" + string.Join(",", f.Items.Select(e => e.Path).ToArray())).ToArray())
                + "|" + c.IconStyle + Accent.Key(c.AccentColor) + c.Theme + "|" + c.FolderSize + c.FolderGrid;
        }

        public DesktopFolderManager(Native.RECT primary) { mon = primary; }

        // ---- Grille invisible (comme les icônes du bureau) : chaque dossier occupe une case.
        public static double K { get { double k = Shell.Cfg.FolderSize; return k < 0.7 || k > 1.6 ? 1 : k; } }
        public const double BaseW = 96, BaseH = 108;
        public static int CellW(Native.RECT m) { return (int)Math.Round((BaseW * K + 12) * Monitors.Scale(m)); }
        public static int CellH(Native.RECT m) { return (int)Math.Round((BaseH * K + 12) * Monitors.Scale(m)); }
        public static int Margin(Native.RECT m) { return (int)Math.Round(16 * Monitors.Scale(m)); }

        /// <summary>Case libre la plus proche de (x, y) : les dossiers ne se chevauchent jamais.</summary>
        public static void SnapToGrid(Native.RECT m, string selfId, ref int x, ref int y)
        {
            int cw = CellW(m), ch = CellH(m), mg = Margin(m);
            // La dernière rangée s'arrête au-dessus du dock : un dossier caché dessous serait inaccessible.
            int dock = (int)Math.Round(100 * Monitors.Scale(m) * (Shell.Cfg.DockSize <= 0 ? 1 : Shell.Cfg.DockSize));
            int cols = Math.Max(1, (m.right - m.left - mg * 2) / cw), rows = Math.Max(1, (m.bottom - m.top - mg * 2 - dock) / ch);
            int cx = Math.Max(0, Math.Min(cols - 1, (int)Math.Round((double)(x - m.left - mg) / cw)));
            int cy = Math.Max(0, Math.Min(rows - 1, (int)Math.Round((double)(y - m.top - mg) / ch)));
            var taken = new HashSet<int>();
            foreach (var f in Shell.Cfg.DesktopFolders)
            {
                if (f.Id == selfId || f.X < 0) continue;
                int fx = (int)Math.Round((double)(f.X - m.left - mg) / cw), fy = (int)Math.Round((double)(f.Y - m.top - mg) / ch);
                taken.Add(fy * 1000 + fx);
            }
            // Une case sous un widget compte comme prise : le dossier y serait invisible.
            foreach (var w in Shell.WidgetRects())
                for (int r = 0; r < rows; r++)
                    for (int c = 0; c < cols; c++)
                    {
                        int l = m.left + mg + c * cw, t = m.top + mg + r * ch;
                        if (l < w.right && l + cw > w.left && t < w.bottom && t + ch > w.top) taken.Add(r * 1000 + c);
                    }
            // Spirale autour de la case visée jusqu'à une case libre.
            for (int r = 0; r < Math.Max(cols, rows); r++)
                for (int dy = -r; dy <= r; dy++)
                    for (int dx = -r; dx <= r; dx++)
                    {
                        if (Math.Max(Math.Abs(dx), Math.Abs(dy)) != r) continue;
                        int nx = cx + dx, ny = cy + dy;
                        if (nx < 0 || ny < 0 || nx >= cols || ny >= rows || taken.Contains(ny * 1000 + nx)) continue;
                        x = m.left + mg + nx * cw + (cw - (int)Math.Round(BaseW * K * Monitors.Scale(m))) / 2;
                        y = m.top + mg + ny * ch;
                        return;
                    }
        }

        /// <summary>Dossier hors de l'écran (résolution changée) ou caché sous un widget : même sans grille, on le ramène.</summary>
        static bool Lost(DesktopFolder f, Native.RECT m)
        {
            int cx = f.X + CellW(m) / 2, cy = f.Y + CellH(m) / 2;
            if (cx < m.left || cx > m.right || cy < m.top || cy > m.bottom) return true;
            return Shell.WidgetRects().Any(w => cx > w.left && cx < w.right && cy > w.top && cy < w.bottom);
        }

        /// <summary>Dossier vide tout juste créé (ici ou dans les réglages) : à ouvrir en grand au milieu de l'écran.</summary>
        public string Fresh;

        public void Start()
        {
            bool placed = false;
            foreach (var f in Shell.Cfg.DesktopFolders)
            {
                if (f.X < 0 || f.Y < 0)
                {
                    // Nouveau dossier : au milieu de l'écran, ou dans la case libre la plus proche. On le range ensuite où on veut.
                    int x = (mon.left + mon.right - CellW(mon)) / 2, y = (mon.top + mon.bottom - CellH(mon)) / 2;
                    if (f.Items.Count == 0) Fresh = f.Id;
                    SnapToGrid(mon, f.Id, ref x, ref y);
                    f.X = x; f.Y = y;
                    placed = true;
                }
                else if (Shell.Cfg.FolderGrid || Lost(f, mon))
                {
                    int x = f.X, y = f.Y;
                    SnapToGrid(mon, f.Id, ref x, ref y);
                    if (x != f.X || y != f.Y) { f.X = x; f.Y = y; placed = true; }
                }
                var t = new DesktopFolderTile(f.Id, mon);
                t.Create();
                tiles.Add(t);
            }
            if (placed) Shell.Cfg.Save();
            watchdog = new DispatcherTimer { Interval = TimeSpan.FromSeconds(3) };
            watchdog.Tick += delegate
            {
                // L'Explorateur a redémarré : nos fenêtres sont parties avec le bureau, on les recrée.
                if (tiles.Any(t => t.Gone)) { watchdog.Stop(); Shell.RebuildFolders(); return; }
                foreach (var t in tiles) t.EnsureAttached();
            };
            watchdog.Start();
        }

        /// <summary>Ouvre le dossier tout juste créé, en grand au milieu, prêt à être nommé.</summary>
        public void OpenFresh() { if (Fresh != null) FolderPanel.Open(Fresh, mon, IntPtr.Zero, true, true); Fresh = null; }

        public void Close()
        {
            if (watchdog != null) watchdog.Stop();
            foreach (var t in tiles) t.Close();
            tiles.Clear();
        }
    }

    class DesktopFolderTile
    {
        const double TileW = DesktopFolderManager.BaseW, TileH = DesktopFolderManager.BaseH, Icon = 64;
        static double K { get { return DesktopFolderManager.K; } }
        readonly string id;
        readonly Native.RECT mon;
        Window win;
        IntPtr hwnd, parent;
        Border tile;
        ScaleTransform tileScale;
        int sx, sy;
        bool pressed, dragging;
        Native.POINT pressAt;
        int pressX, pressY;

        static GaletConfig cfg { get { return Shell.Cfg; } }
        DesktopFolder Folder { get { return cfg.DesktopFolders.FirstOrDefault(f => f.Id == id); } }

        public string Id { get { return id; } }
        public bool Gone { get { return hwnd != IntPtr.Zero && !Native.IsWindow(hwnd); } }
        public DesktopFolderTile(string id, Native.RECT monitor) { this.id = id; mon = monitor; }

        int PxW { get { return (int)Math.Round(TileW * K * Monitors.Scale(mon)); } }
        int PxH { get { return (int)Math.Round(TileH * K * Monitors.Scale(mon)); } }

        public void Create()
        {
            var f = Folder;
            if (f == null) return;
            sx = f.X; sy = f.Y;
            double s = Monitors.Scale(mon);
            win = new Window
            {
                WindowStyle = WindowStyle.None, AllowsTransparency = true, Background = Brushes.Transparent, ResizeMode = ResizeMode.NoResize,
                ShowInTaskbar = false, ShowActivated = false, Title = "Galet — dossier " + f.Name, AllowDrop = true,
                Left = -30000, Top = -30000, Width = TileW * K, Height = TileH * K, FontFamily = new FontFamily("Segoe UI Variable Text, Segoe UI")
            };
            TextOptions.SetTextFormattingMode(win, TextFormattingMode.Display);
            win.SourceInitialized += delegate { hwnd = new WindowInteropHelper(win).Handle; Native.MakeToolWindow(hwnd); };

            var root = new StackPanel { Background = Brushes.Transparent, Width = TileW, Height = TileH, LayoutTransform = new ScaleTransform(K, K) };
            tile = new Border
            {
                Width = Icon, Height = Icon, CornerRadius = new CornerRadius(16), Margin = new Thickness(0, 6, 0, 0),
                HorizontalAlignment = HorizontalAlignment.Center, ClipToBounds = true
            };
            tileScale = new ScaleTransform(1, 1);
            tile.RenderTransformOrigin = new Point(0.5, 0.5);
            tile.RenderTransform = tileScale;
            var label = new TextBlock
            {
                Text = f.Name, Foreground = Brushes.White, FontSize = 12.5, TextAlignment = TextAlignment.Center, TextWrapping = TextWrapping.Wrap,
                MaxHeight = 34, TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(4, 5, 4, 0),
                Effect = new DropShadowEffect { BlurRadius = 4, ShadowDepth = 1, Direction = 270, Opacity = 0.9, Color = Colors.Black }
            };
            root.Children.Add(tile);
            root.Children.Add(label);
            win.Content = root;
            DrawTile();

            root.MouseLeftButtonDown += delegate (object o, MouseButtonEventArgs e)
            {
                pressed = true; dragging = false;
                Native.GetCursorPos(out pressAt);
                pressX = sx; pressY = sy;
                root.CaptureMouse();
            };
            root.MouseMove += delegate
            {
                if (!pressed) return;
                Native.POINT p; Native.GetCursorPos(out p);
                if (!dragging && (Math.Abs(p.x - pressAt.x) > 6 || Math.Abs(p.y - pressAt.y) > 6)) dragging = true;
                if (!dragging) return;
                sx = pressX + p.x - pressAt.x; sy = pressY + p.y - pressAt.y;
                Place();
            };
            root.MouseLeftButtonUp += delegate
            {
                if (!pressed) return;
                pressed = false;
                root.ReleaseMouseCapture();
                if (dragging)
                {
                    dragging = false;
                    sx = Math.Max(mon.left, Math.Min(mon.right - PxW, sx));
                    sy = Math.Max(mon.top, Math.Min(mon.bottom - PxH, sy));
                    if (cfg.FolderGrid) DesktopFolderManager.SnapToGrid(mon, id, ref sx, ref sy); // case de la grille la plus proche
                    Place();
                    var ff = Folder;
                    if (ff != null) { ff.X = sx; ff.Y = sy; cfg.Save(); }
                    DrawTile();
                    return;
                }
                FolderPanel.Open(id, mon, hwnd, false);
            };
            root.MouseRightButtonUp += delegate (object o, MouseButtonEventArgs e) { Menu(root).IsOpen = true; e.Handled = true; };

            // Glisser des raccourcis du bureau sur le dossier pour les ranger
            win.DragEnter += delegate (object o, DragEventArgs e) { e.Effects = Files(e).Count > 0 ? DragDropEffects.Move : DragDropEffects.None; Hover(e.Effects != DragDropEffects.None); e.Handled = true; };
            win.DragOver += delegate (object o, DragEventArgs e) { e.Effects = Files(e).Count > 0 ? DragDropEffects.Move : DragDropEffects.None; e.Handled = true; };
            win.DragLeave += delegate { Hover(false); };
            win.Drop += delegate (object o, DragEventArgs e)
            {
                Hover(false);
                var files = Files(e);
                if (files.Count == 0) return;
                FolderPanel.AddFiles(id, files);
                e.Handled = true;
            };

            win.Show();
            EnsureAttached(true);
            var again = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(400) };
            again.Tick += delegate { again.Stop(); Place(); DrawTile(); };
            again.Start();
        }

        static List<string> Files(DragEventArgs e)
        {
            if (!e.Data.GetDataPresent(DataFormats.FileDrop)) return new List<string>();
            var arr = e.Data.GetData(DataFormats.FileDrop) as string[];
            return arr == null ? new List<string>() : arr.Where(FolderStore.CanAdd).ToList();
        }

        void Hover(bool on)
        {
            var d = new Duration(TimeSpan.FromMilliseconds(120));
            tileScale.BeginAnimation(ScaleTransform.ScaleXProperty, new DoubleAnimation(on ? 1.12 : 1, d));
            tileScale.BeginAnimation(ScaleTransform.ScaleYProperty, new DoubleAnimation(on ? 1.12 : 1, d));
        }

        ContextMenu Menu(FrameworkElement target)
        {
            var f = Folder;
            var m = new ContextMenu { PlacementTarget = target };
            if (f == null) return m;
            Action<string, Action> add = (h, a) => { var mi = new MenuItem { Header = h }; mi.Click += delegate { a(); }; m.Items.Add(mi); };
            add("Ouvrir", () => FolderPanel.Open(id, mon, hwnd, false));
            add("Renommer…", () => FolderPanel.Open(id, mon, hwnd, true));
            m.Items.Add(new Separator());
            add("Nouveau dossier", () => Shell.NewDesktopFolder());
            m.Items.Add(new Separator());
            FolderPanel.AddDelete(m, f);
            return m;
        }

        /// <summary>Tuile en verre avec les 9 premiers raccourcis en miniature (3 × 3).</summary>
        void DrawTile()
        {
            var f = Folder;
            if (f == null || tile == null) return;
            var grid = new Grid();
            // Ni verre ni voile ni liseré : les mini-icônes du dossier sont posées directement sur le fond d'écran.
            // Fond quasi invisible (opacité 1/255) : sans lui, un clic entre deux mini-icônes traverserait le dossier.
            grid.Children.Add(new Border { Background = new SolidColorBrush(Color.FromArgb(1, 255, 255, 255)), CornerRadius = new CornerRadius(16) });
            const double pad = 9, gap = 4; double mini = (Icon - pad * 2 - gap * 2) / 3;
            var canvas = new Canvas();
            int i = 0;
            foreach (var e in f.Items.Take(9))
            {
                var img = new Image { Width = mini, Height = mini };
                FolderPanel.ShowIcon(img, e);
                RenderOptions.SetBitmapScalingMode(img, BitmapScalingMode.HighQuality);
                Canvas.SetLeft(img, pad + (i % 3) * (mini + gap));
                Canvas.SetTop(img, pad + (i / 3) * (mini + gap));
                canvas.Children.Add(img);
                i++;
            }
            grid.Children.Add(canvas);
            if (f.Items.Count == 0) // vide : sans ce dessin, on ne verrait que son nom
            {
                grid.Children.Add(new Border { Background = new SolidColorBrush(Color.FromArgb(90, 30, 30, 36)), BorderBrush = new SolidColorBrush(Color.FromArgb(70, 255, 255, 255)), BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(16), IsHitTestVisible = false });
                grid.Children.Add(new TextBlock
                {
                    Text = "\uE8B7", FontFamily = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"), FontSize = 38, Foreground = Brushes.White,
                    HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, IsHitTestVisible = false,
                    Effect = new DropShadowEffect { BlurRadius = 6, ShadowDepth = 1, Direction = 270, Opacity = 0.6, Color = Colors.Black }
                });
            }
            tile.Child = grid;
        }

        public void EnsureAttached(bool force = false)
        {
            if (hwnd == IntPtr.Zero) return;
            if (!force && parent != IntPtr.Zero && Native.IsWindow(parent))
            {
                Native.RECT wr;
                if (!dragging && Native.GetWindowRect(hwnd, out wr) && (wr.left != sx || wr.top != sy)) Place();
                else if (!dragging) Native.SetWindowPos(hwnd, IntPtr.Zero, 0, 0, 0, 0, 0x0001 | 0x0002 | 0x0010);
                return;
            }
            parent = DesktopHost();
            if (parent == IntPtr.Zero) return;
            long style = Native.GetWindowLong(hwnd, -16);
            style = (style & ~0x80000000L) | 0x40000000L; // WS_CHILD : vit avec les icônes du bureau
            Native.SetWindowLong(hwnd, -16, style);
            Native.SetParent(hwnd, parent);
            Place();
        }

        void Place()
        {
            if (hwnd == IntPtr.Zero || parent == IntPtr.Zero) return;
            Native.RECT pr;
            Native.GetWindowRect(parent, out pr);
            Native.SetWindowPos(hwnd, IntPtr.Zero, sx - pr.left, sy - pr.top, PxW, PxH, 0x0010 | 0x0040);
        }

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

        public void Close() { try { if (win != null) win.Close(); } catch { } }
    }

    /// <summary>Le dossier ouvert : grille des raccourcis, nom modifiable, au-dessus de la tuile.</summary>
    static class FolderPanel
    {
        static Window open;
        static string openId;
        static DateTime closedAt = DateTime.MinValue;
        static string closedId;
        const double CellW = 92, CellIcon = 56;
        /// <summary>Agrandissement d'un dossier qui vient d'être créé.</summary>
        public const double BigScale = 1.6;

        static GaletConfig cfg { get { return Shell.Cfg; } }

        static bool IsDark()
        {
            string t = (cfg.Theme ?? "auto").ToLowerInvariant();
            if (t == "dark") return true;
            if (t == "light") return false;
            try
            {
                using (var k = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize"))
                { object v = k == null ? null : k.GetValue("AppsUseLightTheme"); return v is int && (int)v == 0; }
            }
            catch { return true; }
        }

        /// <summary>Met l'icône d'un raccourci dans l'image : tout de suite si elle est en mémoire, sinon dès qu'elle est lue, sans bloquer l'affichage.</summary>
        public static void ShowIcon(Image img, FolderEntry e)
        {
            string path = e.Path, style = cfg.IconStyle ?? "default";
            var accent = Accent.Get(cfg.AccentColor, IsDark());
            var known = IconStyle.Cached(IconHelper.Cached(path), style, accent);
            if (known != null) { img.Source = known; return; }
            var ui = img.Dispatcher;
            IconHelper.Worker.BeginInvoke(new Action(delegate
            {
                ImageSource icon = null;
                try { icon = IconStyle.Apply(IconHelper.FromPath(path), style, accent); }
                catch (Exception ex) { Log.Write("Icône du dossier " + path + " : " + ex.Message); }
                if (icon == null || !icon.IsFrozen) return;
                ui.BeginInvoke(new Action(delegate { img.Source = icon; }));
            }));
        }

        public static ImageSource IconOf(FolderEntry e)
        {
            var icon = IconHelper.FromPath(e.Path);
            if ((cfg.IconStyle ?? "default") != "default") icon = IconStyle.Apply(icon, cfg.IconStyle, Accent.Get(cfg.AccentColor, IsDark()));
            return icon;
        }

        public static void AddFiles(string id, List<string> files)
        {
            var f = cfg.DesktopFolders.FirstOrDefault(x => x.Id == id);
            if (f == null) return;
            int kept = 0;
            foreach (var file in files) if (!FolderStore.Add(f, file)) kept++;
            try { StoredIcons.Repair(cfg); } catch { } // un raccourci rangé avec une icône stylisée reprend la sienne
            if (files.Count > 0) UiSound.Play("store");
            if (kept > 0) Log.Write("Dossier du bureau : " + kept + " raccourci(s) commun(s) protégé(s) copiés (l'original reste sur le bureau).");
            Shell.SaveAndRefreshFolders();
        }

        /// <summary>Les choix de suppression, les mêmes au clic droit sur la tuile et dans le dossier ouvert.</summary>
        public static void AddDelete(ContextMenu m, DesktopFolder f)
        {
            Action<string, bool> add = (h, content) => { var mi = new MenuItem { Header = h }; mi.Click += delegate { Delete(f, content); }; m.Items.Add(mi); };
            if (f.Items.Count == 0) { add("Supprimer le dossier", false); return; }
            add("Supprimer le dossier, garder les raccourcis", false);
            add("Supprimer le dossier et ses raccourcis (Corbeille)", true);
        }

        /// <summary>Supprime le dossier. Ses raccourcis retournent sur le bureau, ou partent à la Corbeille si on l'a demandé.</summary>
        static void Delete(DesktopFolder f, bool content)
        {
            if (!cfg.DesktopFolders.Contains(f)) f = cfg.DesktopFolders.FirstOrDefault(x => x.Id == f.Id); // réglages relus entre-temps
            if (f == null) return;
            Close();
            if (content)
            {
                // Seulement ce qui est rangé chez nous : un programme ajouté par simple référence n'est jamais touché.
                var mine = f.Items.Where(e => e.Path != null && e.Path.StartsWith(FolderStore.Root + "\\", StringComparison.OrdinalIgnoreCase)).ToList();
                if (!ToBin.Send(mine.Select(e => e.Path)))
                    Log.Write("Dossier du bureau : des raccourcis n'ont pas pu aller à la Corbeille, ils retournent sur le bureau.");
                f.Items.RemoveAll(e => !mine.Contains(e) || !File.Exists(e.Path));
            }
            FolderStore.Dissolve(cfg, f);
            Shell.SaveAndRefreshFolders();
        }

        public static void Close()
        {
            if (open == null) return;
            var w = open;
            open = null;
            closedId = openId; closedAt = DateTime.Now; openId = null;
            try { w.Close(); } catch { }
        }

        public static void Open(string id, Native.RECT mon, IntPtr tileHwnd, bool rename, bool big = false)
        {
            if (closedId == id && (DateTime.Now - closedAt).TotalMilliseconds < 350 && !rename) return; // clic qui vient de le fermer
            if (open != null) { bool same = openId == id; Close(); if (same && !rename) return; }
            var f = cfg.DesktopFolders.FirstOrDefault(x => x.Id == id);
            if (f == null) return;
            UiSound.Play("open");
            bool dark = IsDark();
            double s = Monitors.Scale(mon);
            var ink = new SolidColorBrush(dark ? Color.FromRgb(242, 242, 247) : Color.FromRgb(28, 28, 32));
            var sub = new SolidColorBrush(dark ? Color.FromArgb(170, 242, 242, 247) : Color.FromArgb(160, 28, 28, 32));

            var title = new TextBox
            {
                Text = f.Name, FontSize = 20, FontWeight = FontWeights.SemiBold, Foreground = ink, CaretBrush = ink,
                Background = Brushes.Transparent, BorderThickness = new Thickness(0), TextAlignment = TextAlignment.Center,
                Padding = new Thickness(6, 3, 6, 3), FontFamily = new FontFamily("Segoe UI Variable Display, Segoe UI"), ToolTip = "Renommer"
            };
            var titleBox = new Border { CornerRadius = new CornerRadius(8), Child = title, Margin = new Thickness(0, 0, 0, 14), Background = Brushes.Transparent };
            title.GotKeyboardFocus += delegate { titleBox.Background = new SolidColorBrush(dark ? Color.FromArgb(30, 255, 255, 255) : Color.FromArgb(18, 0, 0, 0)); };
            Action commit = () =>
            {
                string n = (title.Text ?? "").Trim();
                var live = cfg.DesktopFolders.FirstOrDefault(x => x.Id == id); // réglages relus entre-temps
                if (n.Length > 0 && live != null && n != live.Name) { f.Name = live.Name = n; Shell.SaveAndRefreshFolders(); }
                else title.Text = f.Name;
            };
            title.LostKeyboardFocus += delegate { titleBox.Background = Brushes.Transparent; commit(); };
            title.KeyDown += delegate (object o, KeyEventArgs e)
            {
                if (e.Key == Key.Enter) { commit(); Keyboard.ClearFocus(); e.Handled = true; }
                else if (e.Key == Key.Escape) { title.Text = f.Name; Keyboard.ClearFocus(); e.Handled = true; }
            };

            int cols = Math.Max(3, Math.Min(5, f.Items.Count));
            var body = new StackPanel();
            body.Children.Add(titleBox);
            if (f.Items.Count == 0)
                body.Children.Add(new TextBlock
                {
                    Text = "Glisse des applis, des fichiers ou des dossiers ici.", Foreground = sub, FontSize = 13, Width = cols * CellW,
                    TextAlignment = TextAlignment.Center, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 4, 0, 12)
                });
            else
            {
                var grid = new WrapPanel { Width = cols * CellW };
                foreach (var e in f.Items.ToList()) grid.Children.Add(Cell(f, e, ink, dark));
                body.Children.Add(grid);
            }

            var del = new Border
            {
                CornerRadius = new CornerRadius(10), Background = Brushes.Transparent, Padding = new Thickness(12, 5, 12, 6), Margin = new Thickness(0, 8, 0, 0),
                HorizontalAlignment = HorizontalAlignment.Center, Cursor = Cursors.Hand,
                Child = new TextBlock { Text = "Supprimer le dossier", Foreground = sub, FontSize = 12.5 }
            };
            del.MouseEnter += delegate { del.Background = new SolidColorBrush(dark ? Color.FromArgb(26, 255, 255, 255) : Color.FromArgb(16, 0, 0, 0)); };
            del.MouseLeave += delegate { del.Background = Brushes.Transparent; };
            del.MouseLeftButtonUp += delegate (object o, MouseButtonEventArgs e)
            {
                e.Handled = true;
                if (f.Items.Count == 0) { Delete(f, false); return; }
                var menu = new ContextMenu { PlacementTarget = del, Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom };
                AddDelete(menu, f);
                menu.IsOpen = true;
            };
            body.Children.Add(del);
            if (big) body.LayoutTransform = new ScaleTransform(BigScale, BigScale); // tout juste créé : bien visible

            var glass = new Border { CornerRadius = new CornerRadius(26) };
            var panel = new Border
            {
                CornerRadius = new CornerRadius(26), Padding = new Thickness(18, 16, 18, 14), Child = body,
                Background = new SolidColorBrush(dark ? Color.FromArgb(150, 24, 24, 28) : Color.FromArgb(140, 250, 250, 252)),
                BorderBrush = new SolidColorBrush(dark ? Color.FromArgb(28, 255, 255, 255) : Color.FromArgb(20, 0, 0, 0)), BorderThickness = new Thickness(1)
            };
            var shellGrid = new Grid { Margin = new Thickness(26) };
            shellGrid.Children.Add(new Border { CornerRadius = new CornerRadius(26), Background = Brushes.Black, Opacity = dark ? .45 : .2, Effect = new BlurEffect { Radius = 30 }, Margin = new Thickness(0, 8, 0, -8), IsHitTestVisible = false });
            shellGrid.Children.Add(new Border { CornerRadius = new CornerRadius(26), ClipToBounds = true, Child = glass });
            shellGrid.Children.Add(panel);
            var scale = new ScaleTransform(0.9, 0.9);
            shellGrid.RenderTransformOrigin = new Point(0.5, 0.5);
            shellGrid.RenderTransform = scale;
            shellGrid.Opacity = 0;

            var w = new Window
            {
                WindowStyle = WindowStyle.None, AllowsTransparency = true, Background = Brushes.Transparent, ResizeMode = ResizeMode.NoResize,
                ShowInTaskbar = false, Topmost = true, SizeToContent = SizeToContent.WidthAndHeight, Title = "Galet — " + f.Name, AllowDrop = true,
                Left = mon.left / s + 40, Top = mon.top / s + 40, Content = shellGrid, FontFamily = new FontFamily("Segoe UI Variable Text, Segoe UI")
            };
            TextOptions.SetTextFormattingMode(w, TextFormattingMode.Display);
            w.SourceInitialized += delegate
            {
                var h = new WindowInteropHelper(w).Handle;
                Native.SetWindowLong(h, -20, Native.GetWindowLong(h, -20) | 0x80); // pas dans Alt+Tab
            };
            var born = DateTime.UtcNow;
            w.Deactivated += delegate
            {
                if (open != w) return;
                // Le menu qui vient de se fermer reprend parfois la main une fraction de seconde : ce n'est pas un clic ailleurs.
                if ((DateTime.UtcNow - born).TotalMilliseconds < 400) { w.Dispatcher.BeginInvoke(new Action(delegate { if (open == w) w.Activate(); }), DispatcherPriority.Background); return; }
                Close();
            };
            w.KeyDown += delegate (object o, KeyEventArgs e) { if (e.Key == Key.Escape && !title.IsKeyboardFocused) Close(); };
            w.DragOver += delegate (object o, DragEventArgs e) { e.Effects = e.Data.GetDataPresent(DataFormats.FileDrop) ? DragDropEffects.Move : DragDropEffects.None; e.Handled = true; };
            w.Drop += delegate (object o, DragEventArgs e)
            {
                var arr = e.Data.GetData(DataFormats.FileDrop) as string[];
                if (arr == null) return;
                Close();
                AddFiles(id, arr.Where(FolderStore.CanAdd).ToList());
            };
            w.ContentRendered += delegate
            {
                Place(w, mon, tileHwnd, glass);
                var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
                var d = new Duration(TimeSpan.FromMilliseconds(170));
                scale.BeginAnimation(ScaleTransform.ScaleXProperty, new DoubleAnimation(0.9, 1, d) { EasingFunction = ease });
                scale.BeginAnimation(ScaleTransform.ScaleYProperty, new DoubleAnimation(0.9, 1, d) { EasingFunction = ease });
                shellGrid.BeginAnimation(UIElement.OpacityProperty, new DoubleAnimation(0, 1, d));
                if (rename) { title.Focus(); title.SelectAll(); }
            };
            open = w; openId = id;
            w.Show();
            w.Activate();
        }

        /// <summary>Centré sur la tuile, sans dépasser de l'écran ; fond en verre (fond d'écran flouté).</summary>
        static void Place(Window w, Native.RECT mon, IntPtr tileHwnd, Border glass)
        {
            var h = new WindowInteropHelper(w).Handle;
            Native.RECT wr, tr;
            if (!Native.GetWindowRect(h, out wr)) return;
            int pw = wr.right - wr.left, ph = wr.bottom - wr.top;
            int cx = (mon.left + mon.right) / 2, cy = (mon.top + mon.bottom) / 2;
            if (tileHwnd != IntPtr.Zero && Native.GetWindowRect(tileHwnd, out tr)) { cx = (tr.left + tr.right) / 2; cy = (tr.top + tr.bottom) / 2; }
            int x = Math.Max(mon.left + 4, Math.Min(mon.right - pw - 4, cx - pw / 2));
            int y = Math.Max(mon.top + 4, Math.Min(mon.bottom - ph - 4, cy - ph / 2));
            Native.SetWindowPos(h, IntPtr.Zero, x, y, 0, 0, 0x0001 | 0x0004);
            try
            {
                double s = Monitors.Scale(mon);
                int m = (int)Math.Round(26 * s);
                var img = Glass.Build(new Int32Rect(mon.left, mon.top, mon.right - mon.left, mon.bottom - mon.top), new Int32Rect(x + m, y + m, pw - 2 * m, ph - 2 * m), 46 * s);
                if (img != null) glass.Background = new ImageBrush(img) { Stretch = Stretch.Fill };
            }
            catch (Exception ex) { Log.Write("Verre du dossier : " + ex.Message); }
        }

        static FrameworkElement Cell(DesktopFolder f, FolderEntry e, Brush ink, bool dark)
        {
            var img = new Image
            {
                Source = IconOf(e), Width = CellIcon, Height = CellIcon, HorizontalAlignment = HorizontalAlignment.Center,
                Effect = new DropShadowEffect { BlurRadius = 8, ShadowDepth = 2, Direction = 270, Opacity = dark ? .4 : .18 }
            };
            RenderOptions.SetBitmapScalingMode(img, BitmapScalingMode.HighQuality);
            var name = new TextBlock
            {
                Text = e.Name, Foreground = ink, FontSize = 12, TextAlignment = TextAlignment.Center,
                TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(2, 6, 2, 0)
            };
            var stack = new StackPanel();
            stack.Children.Add(img);
            stack.Children.Add(name);
            var cell = new Border
            {
                Width = CellW - 4, Margin = new Thickness(2), Padding = new Thickness(0, 8, 0, 8), CornerRadius = new CornerRadius(12),
                Background = Brushes.Transparent, Child = stack, Cursor = Cursors.Hand, ToolTip = e.Name
            };
            var hover = new SolidColorBrush(dark ? Color.FromArgb(26, 255, 255, 255) : Color.FromArgb(16, 0, 0, 0));
            cell.MouseEnter += delegate { cell.Background = hover; };
            cell.MouseLeave += delegate { cell.Background = Brushes.Transparent; };
            cell.MouseLeftButtonUp += delegate { Close(); Run(e); };
            cell.MouseRightButtonUp += delegate (object o, MouseButtonEventArgs ev)
            {
                var menu = new ContextMenu { PlacementTarget = cell };
                var openItem = new MenuItem { Header = "Ouvrir" };
                openItem.Click += delegate { Close(); Run(e); };
                bool stored = e.Path != null && e.Path.StartsWith(FolderStore.Root, StringComparison.OrdinalIgnoreCase);
                var outItem = new MenuItem { Header = stored ? "Remettre sur le bureau" : "Retirer du dossier" };
                outItem.Click += delegate
                {
                    Close();
                    var live = cfg.DesktopFolders.FirstOrDefault(x => x.Id == f.Id);
                    var item = live == null ? null : live.Items.FirstOrDefault(x => x.Path == e.Path);
                    if (item != null) FolderStore.TakeOut(live, item);
                    Shell.SaveAndRefreshFolders();
                };
                menu.Items.Add(openItem);
                menu.Items.Add(outItem);
                menu.IsOpen = true;
                ev.Handled = true;
            };
            return cell;
        }

        static void Run(FolderEntry e)
        {
            try { Process.Start(new ProcessStartInfo(e.Path) { UseShellExecute = true, WorkingDirectory = Path.GetDirectoryName(e.Path) }); }
            catch (Exception ex) { Log.Write("Dossier du bureau, ouverture de " + e.Path + " : " + ex.Message); }
        }
    }
}
