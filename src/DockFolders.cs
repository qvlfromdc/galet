using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Effects;

namespace Galet
{
    /// <summary>
    /// Dossiers du dock, comme sur l'écran d'accueil d'un téléphone : une tuile avec les applis en miniature,
    /// qui s'ouvre en panneau au-dessus du dock. On en crée en déposant une appli sur une autre.
    /// </summary>
    partial class Dock
    {
        Window folderPopup;
        PinnedApp folderShown;
        DateTime folderClosedAt = DateTime.MinValue;
        PinnedApp folderClosed;

        const double CellW = 88, CellIcon = 56;

        // ================================================================== Ouvrir / fermer

        void ToggleFolder(DockItem it, bool rename = false)
        {
            var folder = it.Pinned;
            // Le clic qui ferme le panneau (en cliquant ailleurs) ne doit pas le rouvrir aussitôt.
            if (folderClosed == folder && (DateTime.Now - folderClosedAt).TotalMilliseconds < 350 && !rename) return;
            if (folderPopup != null) { bool same = folderShown == folder; CloseFolder(); if (same && !rename) return; }
            OpenFolder(it, rename);
        }

        public void CloseFolder()
        {
            if (folderPopup == null) return;
            var w = folderPopup;
            folderPopup = null;
            folderClosed = folderShown;
            folderClosedAt = DateTime.Now;
            folderShown = null;
            try { w.Close(); } catch { }
        }

        void OpenFolder(DockItem it, bool rename, bool big = false)
        {
            var folder = it.Pinned;
            folderShown = folder;
            double s = Monitors.Scale(targetMonitor);

            var ink = new SolidColorBrush(P.Ink);
            var sub = new SolidColorBrush(Color.FromArgb(170, P.Ink.R, P.Ink.G, P.Ink.B));

            // Titre modifiable (cliquer pour renommer)
            var title = new TextBox
            {
                Text = folder.Name, FontSize = 19, FontWeight = FontWeights.SemiBold, Foreground = ink, CaretBrush = ink,
                Background = Brushes.Transparent, BorderThickness = new Thickness(0), TextAlignment = TextAlignment.Center,
                HorizontalAlignment = HorizontalAlignment.Stretch, Margin = new Thickness(0, 0, 0, 14), Padding = new Thickness(6, 3, 6, 3),
                FontFamily = new FontFamily("Segoe UI Variable Display, Segoe UI"), ToolTip = "Renommer"
            };
            var titleBox = new Border { CornerRadius = new CornerRadius(8), Child = title, Background = Brushes.Transparent };
            title.GotKeyboardFocus += delegate { titleBox.Background = new SolidColorBrush(P.Dark ? Color.FromArgb(30, 255, 255, 255) : Color.FromArgb(18, 0, 0, 0)); };
            Action commit = () =>
            {
                string n = (title.Text ?? "").Trim();
                if (n.Length > 0 && n != folder.Name && cfg.Pinned.Contains(folder)) { folder.Name = n; cfg.Save(); Shell.ConfigChanged(); }
                else title.Text = folder.Name;
            };
            title.LostKeyboardFocus += delegate { titleBox.Background = Brushes.Transparent; commit(); };
            title.KeyDown += delegate (object o, KeyEventArgs e)
            {
                if (e.Key == Key.Enter) { commit(); folderPopup.Focus(); e.Handled = true; }
                else if (e.Key == Key.Escape) { title.Text = folder.Name; folderPopup.Focus(); e.Handled = true; }
            };

            // Grille des applis
            int cols = Math.Max(3, Math.Min(4, folder.Items.Count));
            var grid = new WrapPanel { Width = cols * CellW };
            foreach (var child in folder.Items) grid.Children.Add(FolderCell(folder, child, ink));
            var body = new StackPanel();
            body.Children.Add(titleBox);
            if (folder.Items.Count == 0)
                body.Children.Add(new TextBlock { Text = "Dépose des applis sur ce dossier dans le dock.", Foreground = sub, FontSize = 13, Width = cols * CellW, TextAlignment = TextAlignment.Center, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 6, 0, 10) });
            else body.Children.Add(grid);
            if (big) body.LayoutTransform = new ScaleTransform(FolderPanel.BigScale, FolderPanel.BigScale); // tout juste créé : bien visible

            // Panneau en verre (même flou que le dock), posé juste au-dessus du dossier
            var glass = new Border { CornerRadius = new CornerRadius(24) };
            var panel = new Border
            {
                CornerRadius = new CornerRadius(24), Padding = new Thickness(18, 16, 18, 14),
                Background = new SolidColorBrush(P.PanelBg),
                BorderBrush = new SolidColorBrush(P.Hairline), BorderThickness = new Thickness(1), Child = body
            };
            var shell = new Grid { Margin = new Thickness(24, 24, 24, 30) };
            shell.Children.Add(new Border { CornerRadius = new CornerRadius(24), Background = Brushes.Black, Opacity = P.ShadowOpacity * 0.8, Effect = new BlurEffect { Radius = 30 }, Margin = new Thickness(0, 8, 0, -8), IsHitTestVisible = false });
            shell.Children.Add(new Border { CornerRadius = new CornerRadius(24), ClipToBounds = true, Child = glass });
            shell.Children.Add(panel);

            var scale = new ScaleTransform(0.92, 0.92);
            shell.RenderTransformOrigin = new Point(0.5, 1);
            shell.RenderTransform = scale;
            shell.Opacity = 0;

            var w = new Window
            {
                WindowStyle = WindowStyle.None, AllowsTransparency = true, Background = Brushes.Transparent, ResizeMode = ResizeMode.NoResize,
                ShowInTaskbar = false, Focusable = true, Topmost = true, SizeToContent = SizeToContent.WidthAndHeight, Title = "Galet — " + folder.Name,
                Left = targetMonitor.left / s + 40, Top = targetMonitor.top / s + 40, Content = shell,
                FontFamily = new FontFamily("Segoe UI Variable Text, Segoe UI")
            };
            TextOptions.SetTextFormattingMode(w, TextFormattingMode.Display);
            w.SourceInitialized += delegate
            {
                var h = new WindowInteropHelper(w).Handle;
                long ex = Native.GetWindowLong(h, -20 /*GWL_EXSTYLE*/);
                Native.SetWindowLong(h, -20, ex | 0x80 /*WS_EX_TOOLWINDOW : pas dans Alt+Tab*/);
            };
            var born = DateTime.UtcNow;
            w.Deactivated += delegate
            {
                if (folderPopup != w) return;
                // Le menu qui vient de se fermer reprend parfois la main une fraction de seconde : ce n'est pas un clic ailleurs.
                if ((DateTime.UtcNow - born).TotalMilliseconds < 400) { w.Dispatcher.BeginInvoke(new Action(delegate { if (folderPopup == w) w.Activate(); }), System.Windows.Threading.DispatcherPriority.Background); return; }
                CloseFolder();
            };
            w.KeyDown += delegate (object o, KeyEventArgs e) { if (e.Key == Key.Escape && !title.IsKeyboardFocused) CloseFolder(); };
            w.ContentRendered += delegate
            {
                PlaceFolder(w, it, glass, big);
                var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
                var d = new Duration(TimeSpan.FromMilliseconds(160));
                scale.BeginAnimation(ScaleTransform.ScaleXProperty, new DoubleAnimation(0.92, 1, d) { EasingFunction = ease });
                scale.BeginAnimation(ScaleTransform.ScaleYProperty, new DoubleAnimation(0.92, 1, d) { EasingFunction = ease });
                shell.BeginAnimation(UIElement.OpacityProperty, new DoubleAnimation(0, 1, d));
                if (rename) { title.Focus(); title.SelectAll(); }
            };
            folderPopup = w;
            w.Show();
            w.Activate();
        }

        /// <summary>Centre le panneau au-dessus du dossier, sans dépasser de l'écran, et prépare son fond en verre.</summary>
        /// <summary>Rectangle à l'écran (pixels) de l'icône de cette fenêtre dans le dock ; à défaut, le milieu du dock.</summary>
        public bool IconRect(IntPtr hwnd, out Native.RECT r)
        {
            r = new Native.RECT();
            Native.RECT dr;
            if (backHwnd == IntPtr.Zero || !Native.GetWindowRect(backHwnd, out dr) || items.Count == 0) return false;
            DockItem it = null;
            foreach (var i in items) if (i.Kind == ItemKind.App && i.Windows.Any(w => w.Handle == hwnd)) { it = i; break; }
            var sc = Scale();
            double x = it != null ? it.X : items[items.Count / 2].X;
            int cx = dr.left + (int)Math.Round(x * sc.X);
            int top = dr.top + (int)Math.Round((panelTop + PadTop) * sc.Y);
            int half = (int)Math.Round(Slot * sc.X / 2), size = (int)Math.Round(Slot * sc.Y);
            r = new Native.RECT { left = cx - half, top = top, right = cx + half, bottom = top + size };
            return true;
        }

        void PlaceFolder(Window w, DockItem it, Border glass, bool middle = false)
        {
            var h = new WindowInteropHelper(w).Handle;
            Native.RECT wr, dr;
            if (!Native.GetWindowRect(h, out wr) || !Native.GetWindowRect(backHwnd, out dr)) return;
            var sc = Scale();
            int pw = wr.right - wr.left, ph = wr.bottom - wr.top;
            int cx = dr.left + (int)Math.Round(it.X * sc.X);
            int top = dr.top + (int)Math.Round((panelTop - 4) * sc.Y);
            var mon = targetMonitor;
            int x = Math.Max(mon.left + 4, Math.Min(mon.right - pw - 4, cx - pw / 2));
            int y = Math.Max(mon.top + 4, top - ph);
            if (middle) { x = (mon.left + mon.right - pw) / 2; y = (mon.top + mon.bottom - ph) / 2; }
            Native.SetWindowPos(h, IntPtr.Zero, x, y, 0, 0, 0x0001 /*NOSIZE*/ | 0x0004 /*NOZORDER*/);

            try
            {
                // Fond : le fond d'écran flouté à l'endroit exact du panneau (marges du cadre déduites).
                double s = Monitors.Scale(targetMonitor);
                int ml = (int)Math.Round(24 * s), mt = (int)Math.Round(24 * s), mb = (int)Math.Round(30 * s);
                var img = Glass.Build(new Int32Rect(mon.left, mon.top, mon.right - mon.left, mon.bottom - mon.top),
                    new Int32Rect(x + ml, y + mt, pw - ml * 2, ph - mt - mb), 46 * s);
                if (img != null) glass.Background = new ImageBrush(img) { Stretch = Stretch.Fill };
            }
            catch (Exception ex) { Log.Write("Verre du dossier : " + ex.Message); }
        }

        FrameworkElement FolderCell(PinnedApp folder, PinnedApp child, Brush ink)
        {
            var icon = MiniIcon(child, CellIcon);
            icon.HorizontalAlignment = HorizontalAlignment.Center;
            icon.Effect = new DropShadowEffect { BlurRadius = 8, ShadowDepth = 2, Direction = 270, Opacity = P.Dark ? .4 : .18 };
            var name = new TextBlock
            {
                Text = child.Name, Foreground = ink, FontSize = 12, TextAlignment = TextAlignment.Center,
                TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(2, 6, 2, 0)
            };
            var stack = new StackPanel();
            stack.Children.Add(icon);
            stack.Children.Add(name);
            var holder = new Grid();
            holder.Children.Add(stack);

            // Appli ouverte : une petite croix apparaît au survol, un clic dessus ferme l'appli.
            var wins = ChildWindows(child);
            Border close = null;
            if (wins.Count > 0)
            {
                var idle = new SolidColorBrush(Color.FromArgb(225, 48, 48, 52));
                var hot = new SolidColorBrush(Color.FromRgb(232, 17, 35));
                close = new Border
                {
                    Width = 20, Height = 20, CornerRadius = new CornerRadius(10), BorderThickness = new Thickness(1),
                    BorderBrush = new SolidColorBrush(Color.FromArgb(110, 255, 255, 255)), Background = idle,
                    HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Top,
                    Margin = new Thickness(0, -4, 10, 0), Visibility = Visibility.Hidden, Cursor = Cursors.Hand, ToolTip = "Fermer " + child.Name,
                    Child = new TextBlock
                    {
                        Text = "\uE711", FontFamily = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"), FontSize = 9,
                        Foreground = Brushes.White, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center
                    }
                };
                close.MouseEnter += delegate { close.Background = hot; };
                close.MouseLeave += delegate { close.Background = idle; };
                close.MouseLeftButtonDown += delegate (object o, MouseButtonEventArgs e) { e.Handled = true; };
                close.MouseLeftButtonUp += delegate (object o, MouseButtonEventArgs e)
                {
                    e.Handled = true;
                    foreach (var w in wins) Native.PostMessage(w.Handle, Native.WM_CLOSE, IntPtr.Zero, IntPtr.Zero);
                    wins.Clear();
                    close.Visibility = Visibility.Collapsed;
                    SoonRefresh();
                };
                holder.Children.Add(close);
            }

            var cell = new Border
            {
                Width = CellW - 4, Margin = new Thickness(2), Padding = new Thickness(0, 8, 0, 8), CornerRadius = new CornerRadius(12),
                Background = Brushes.Transparent, Child = holder, Cursor = Cursors.Hand
            };
            var hover = new SolidColorBrush(P.Dark ? Color.FromArgb(26, 255, 255, 255) : Color.FromArgb(16, 0, 0, 0));
            cell.MouseEnter += delegate { cell.Background = hover; if (close != null && wins.Count > 0) close.Visibility = Visibility.Visible; };
            cell.MouseLeave += delegate { cell.Background = Brushes.Transparent; if (close != null && wins.Count > 0) close.Visibility = Visibility.Hidden; };
            cell.MouseLeftButtonUp += delegate { CloseFolder(); OpenChild(child); };
            cell.MouseRightButtonUp += delegate (object o, MouseButtonEventArgs e)
            {
                var menu = new ContextMenu();
                menu.Items.Add(new MenuItem { Header = child.Name, FontWeight = FontWeights.SemiBold, IsHitTestVisible = false });
                menu.Items.Add(MenuSep());
                menu.Items.Add(Item("Ouvrir", delegate { CloseFolder(); OpenChild(child); }));
                if (wins.Count > 0)
                    menu.Items.Add(Item("Fermer", delegate
                    {
                        foreach (var w in wins) Native.PostMessage(w.Handle, Native.WM_CLOSE, IntPtr.Zero, IntPtr.Zero);
                        wins.Clear();
                        if (close != null) close.Visibility = Visibility.Collapsed;
                        SoonRefresh();
                    }));
                menu.Items.Add(Item("Sortir du dossier", delegate { CloseFolder(); TakeOut(folder, child, true); }));
                menu.Items.Add(Item("Retirer du dock", delegate { CloseFolder(); TakeOut(folder, child, false); }));
                menu.PlacementTarget = cell;
                menu.IsOpen = true;
                e.Handled = true;
            };
            return cell;
        }

        // Fenêtres ouvertes, lues une seule fois pour toutes les applis du dossier.
        List<AppWindow> folderWins; DateTime folderWinsAt;

        List<AppWindow> ChildWindows(PinnedApp child)
        {
            if (folderWins == null || (DateTime.UtcNow - folderWinsAt).TotalSeconds > 1)
            {
                try { folderWins = WindowTracker.GetWindows(); } catch { folderWins = new List<AppWindow>(); }
                folderWinsAt = DateTime.UtcNow;
            }
            string exe = WindowTracker.ResolveTarget(child.Path);
            var list = new List<AppWindow>();
            foreach (var w in folderWins) if (Native.IsWindow(w.Handle) && SameApp(exe, w.ExePath)) list.Add(w);
            return list;
        }

        /// <summary>Ouvre l'appli (ou ramène sa fenêtre si elle est déjà ouverte).</summary>
        void OpenChild(PinnedApp child)
        {
            var tmp = new DockItem { Kind = ItemKind.App, Pinned = child, ExePath = WindowTracker.ResolveTarget(child.Path), Name = child.Name };
            try { foreach (var w in WindowTracker.GetWindows()) if (SameApp(tmp.ExePath, w.ExePath)) tmp.Windows.Add(w); } catch { }
            ClickApp(tmp);
        }

        // ================================================================== Modifier les dossiers

        /// <summary>Retire une appli d'un dossier : remise dans le dock juste après le dossier, ou retirée.
        /// Comme sur un téléphone, un dossier qui n'a plus qu'une appli disparaît.</summary>
        void TakeOut(PinnedApp folder, PinnedApp child, bool keepInDock)
        {
            folder.Items.Remove(child);
            int at = cfg.Pinned.IndexOf(folder);
            if (keepInDock) { if (at < 0) cfg.Pinned.Add(child); else cfg.Pinned.Insert(at + 1, child); }
            Tidy(folder);
            cfg.Save();
            Shell.ConfigChanged();
        }

        void Tidy(PinnedApp folder)
        {
            int at = cfg.Pinned.IndexOf(folder);
            if (at < 0) return;
            if (folder.Items.Count == 1) { cfg.Pinned[at] = folder.Items[0]; }
            else if (folder.Items.Count == 0) cfg.Pinned.RemoveAt(at);
        }

        /// <summary>Défait le dossier : ses applis reprennent sa place dans le dock.</summary>
        void Ungroup(PinnedApp folder)
        {
            int at = cfg.Pinned.IndexOf(folder);
            if (at < 0) return;
            cfg.Pinned.RemoveAt(at);
            cfg.Pinned.InsertRange(at, folder.Items);
            cfg.Save();
            Shell.ConfigChanged();
        }

        /// <summary>Range l'appli dans un dossier du dock.</summary>
        void MoveToFolder(PinnedApp app, PinnedApp folder)
        {
            cfg.Pinned.Remove(app);
            folder.Items.Add(app);
            cfg.Save();
            Shell.ConfigChanged();
        }

        /// <summary>Dépose une appli sur une autre : elles forment un dossier (ou l'appli entre dans le dossier visé).</summary>
        void MergeInto(PinnedApp dragged, PinnedApp target)
        {
            if (dragged == target || dragged.IsFolder() || !cfg.Pinned.Contains(target)) return;
            cfg.Pinned.Remove(dragged);
            if (target.IsFolder()) target.Items.Add(dragged);
            else
            {
                int at = cfg.Pinned.IndexOf(target);
                var folder = PinnedApp.NewFolder(NewFolderName());
                folder.Items.Add(target);
                folder.Items.Add(dragged);
                cfg.Pinned[at] = folder;
            }
            cfg.Save();
            Shell.ConfigChanged();
        }

        static string NewFolderName()
        {
            var names = new HashSet<string>(Shell.Cfg.Pinned.Where(p => p.IsFolder()).Select(p => p.Name), StringComparer.OrdinalIgnoreCase);
            if (!names.Contains("Dossier")) return "Dossier";
            for (int i = 2; ; i++) if (!names.Contains("Dossier " + i)) return "Dossier " + i;
        }

        // ================================================================== Menus

        void FillFolderMenu(ContextMenu menu, DockItem it)
        {
            var folder = it.Pinned;
            menu.Items.Add(new MenuItem { Header = folder.Name, FontWeight = FontWeights.SemiBold, IsHitTestVisible = false });
            menu.Items.Add(MenuSep());
            menu.Items.Add(Item("Ouvrir", delegate { ToggleFolder(it); }));
            menu.Items.Add(Item("Renommer…", delegate { ToggleFolder(it, true); }));
            menu.Items.Add(MenuSep());
            menu.Items.Add(Item("Défaire le dossier", delegate { Ungroup(folder); }));
            menu.Items.Add(Item("Retirer du dock", delegate { cfg.Pinned.Remove(folder); cfg.Save(); Shell.ConfigChanged(); }));
        }

        /// <summary>Choix de rangement d'une appli : chaque dossier du dock, ou un nouveau.</summary>
        void AddFolderChoices(ContextMenu menu, DockItem it)
        {
            var app = it.Pinned ?? (string.IsNullOrEmpty(it.ExePath) ? null : new PinnedApp { Name = it.Name, Path = it.ExePath });
            if (app == null) return;
            menu.Items.Add(MenuSep());
            foreach (var f in cfg.Pinned.Where(p => p.IsFolder()).Take(8).ToList())
            {
                var folder = f;
                menu.Items.Add(Item("Ranger dans « " + folder.Name + " »", delegate { MoveToFolder(app, folder); }));
            }
            menu.Items.Add(Item("Ranger dans un nouveau dossier", delegate { NewFolder(app); }));
        }

        /// <summary>Crée un dossier dans le dock (vide, ou avec cette appli) et l'ouvre, prêt à être nommé.</summary>
        void NewFolder(PinnedApp first)
        {
            var folder = PinnedApp.NewFolder(NewFolderName());
            int at = first == null ? -1 : cfg.Pinned.IndexOf(first);
            if (first != null) folder.Items.Add(first);
            if (at >= 0) cfg.Pinned[at] = folder; else cfg.Pinned.Add(folder);
            cfg.Save();
            Shell.ConfigChanged();
            OpenNew(folder);
        }

        /// <summary>Dossier tout juste créé : ouvert en grand au milieu de l'écran, prêt à être nommé.</summary>
        public void OpenNew(PinnedApp folder)
        {
            app.Dispatcher.BeginInvoke(new Action(delegate
            {
                var created = items.FirstOrDefault(i => i.Pinned == folder);
                if (created != null) OpenFolder(created, true, true);
            }), System.Windows.Threading.DispatcherPriority.Background);
        }
    }
}
