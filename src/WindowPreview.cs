using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Threading;

namespace Galet
{
    /// <summary>
    /// Panneau d'aperçus au-dessus du dock : une miniature en direct par fenêtre, dessinée par Windows lui-même
    /// (aucune copie d'image de notre côté). Il ne prend jamais le focus.
    /// </summary>
    class WindowPreview
    {
        [StructLayout(LayoutKind.Sequential)]
        struct THUMBPROPS
        {
            public uint dwFlags; public Native.RECT rcDestination, rcSource; public byte opacity;
            [MarshalAs(UnmanagedType.Bool)] public bool fVisible;
            [MarshalAs(UnmanagedType.Bool)] public bool fSourceClientAreaOnly;
        }
        [StructLayout(LayoutKind.Sequential)] struct SIZE { public int cx, cy; }
        [DllImport("dwmapi.dll")] static extern int DwmRegisterThumbnail(IntPtr dest, IntPtr src, out IntPtr thumb);
        [DllImport("dwmapi.dll")] static extern int DwmUnregisterThumbnail(IntPtr thumb);
        [DllImport("dwmapi.dll")] static extern int DwmUpdateThumbnailProperties(IntPtr thumb, ref THUMBPROPS props);
        [DllImport("dwmapi.dll")] static extern int DwmQueryThumbnailSourceSize(IntPtr thumb, out SIZE size);

        class Card { public AppWindow Win; public IntPtr Thumb; public Border Area; public FrameworkElement Icon; public TextBlock Title; }

        /// <summary>Marge autour du panneau (ombre). Petite en bas, pour ne pas couvrir les icônes du dock.</summary>
        const double Side = 16, Bottom = 12, Gap = 6, Pad = 8;
        const double FullWidth = 216, MinWidth = 132;

        readonly List<Card> cards = new List<Card>();
        Window window;
        IntPtr handle;
        Grid shell;
        double fade;
        TimeSpan fadeStart;
        bool fading;

        public Action<AppWindow> Chosen, Closing;
        public Func<AppWindow, double, FrameworkElement> IconOf;
        public bool IsOpen { get { return window != null; } }

        public bool Contains(Native.POINT p)
        {
            Native.RECT r;
            return window != null && Native.GetWindowRect(handle, out r) && p.x >= r.left && p.x < r.right && p.y >= r.top && p.y < r.bottom;
        }
        public Native.RECT Bounds { get { Native.RECT r; Native.GetWindowRect(handle, out r); return r; } }
        public bool Shows(IList<AppWindow> wins) { return cards.Select(c => c.Win.Handle).SequenceEqual(wins.Select(w => w.Handle)); }

        /// <summary>Affiche ces fenêtres, centrées sur centerX, le bas du panneau posé sur bottomY (pixels de l'écran).</summary>
        public void Show(IList<AppWindow> wins, Palette p, Native.RECT mon, int centerX, int bottomY)
        {
            double s = Monitors.Scale(mon);
            Release();

            double room = (mon.right - mon.left) / s - 2 * Side - 2 * Pad - 16;
            int count = Math.Min(wins.Count, Math.Max(1, (int)(room / (MinWidth + Gap))));
            double width = Math.Max(MinWidth, Math.Min(FullWidth, room / count - Gap));

            var row = new StackPanel { Orientation = Orientation.Horizontal };
            foreach (var w in wins.Take(count)) row.Children.Add(MakeCard(w, p, width));
            Present(row, new Thickness(Pad - Gap / 2, Pad, Pad - Gap / 2, Pad), p, mon, centerX, bottomY);
        }

        /// <summary>Le même panneau, avec autre chose que des fenêtres (la corbeille).</summary>
        public void ShowContent(FrameworkElement content, Palette p, Native.RECT mon, int centerX, int bottomY)
        {
            Release();
            Present(content, new Thickness(Pad), p, mon, centerX, bottomY);
        }

        void Present(FrameworkElement content, Thickness padding, Palette p, Native.RECT mon, int centerX, int bottomY)
        {
            double s = Monitors.Scale(mon);
            bool fresh = window == null;
            if (fresh) Create(mon, s);
            else StopFade();
            var glass = new Border { CornerRadius = new CornerRadius(18) };
            shell = new Grid { Margin = new Thickness(Side, Side, Side, Bottom), Opacity = fresh ? 0 : 1 };
            shell.Children.Add(new Border { CornerRadius = new CornerRadius(18), Background = Brushes.Black, Opacity = p.ShadowOpacity, Effect = new BlurEffect { Radius = 14 }, Margin = new Thickness(0, 2, 0, -2) });
            shell.Children.Add(glass);
            shell.Children.Add(new Border
            {
                CornerRadius = new CornerRadius(18), Padding = padding, Child = content,
                Background = new SolidColorBrush(Color.FromArgb((byte)(p.Dark ? 185 : 215), p.PanelBg.R, p.PanelBg.G, p.PanelBg.B)), BorderBrush = new SolidColorBrush(p.Hairline), BorderThickness = new Thickness(1)
            });
            window.Content = shell;
            if (fresh) window.Show();
            window.UpdateLayout();

            // Taille calculée ici : le cadre et les miniatures bougent ensemble, sans attendre la fenêtre.
            shell.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            int pw = (int)Math.Ceiling(shell.DesiredSize.Width * s), ph = (int)Math.Ceiling(shell.DesiredSize.Height * s);
            int x = Math.Max(mon.left, Math.Min(mon.right - pw, centerX - pw / 2)), y = Math.Max(mon.top, bottomY - ph);
            Native.SetWindowPos(handle, new IntPtr(-1) /*TOPMOST*/, x, y, pw, ph, 0x0010 /*NOACTIVATE*/);
            window.UpdateLayout();
            try
            {
                int m = (int)Math.Round(Side * s), mb = (int)Math.Round(Bottom * s);
                var img = Glass.Build(new Int32Rect(mon.left, mon.top, mon.right - mon.left, mon.bottom - mon.top),
                    new Int32Rect(x + m, y + m, Math.Max(1, pw - 2 * m), Math.Max(1, ph - m - mb)), 46 * s);
                if (img != null) glass.Background = new ImageBrush(img) { Stretch = Stretch.Fill };
            }
            catch (Exception ex) { Log.Write("Verre des aperçus : " + ex.Message); }
            // Fond d'écran illisible : une couleur pleine, sinon l'ombre noire se voit à travers.
            if (glass.Background == null) glass.Background = new SolidColorBrush(p.Dark ? Color.FromRgb(44, 44, 50) : Color.FromRgb(244, 244, 248));

            foreach (var c in cards)
                if (DwmRegisterThumbnail(handle, c.Win.Handle, out c.Thumb) != 0) c.Thumb = IntPtr.Zero;
            fade = fresh ? 0 : 1;
            Place();
            if (fresh) { fading = true; fadeStart = TimeSpan.Zero; CompositionTarget.Rendering += Fade; }
        }

        void Create(Native.RECT mon, double s)
        {
            window = new Window
            {
                WindowStyle = WindowStyle.None, AllowsTransparency = true, Background = Brushes.Transparent, ResizeMode = ResizeMode.NoResize,
                ShowInTaskbar = false, ShowActivated = false, Focusable = false, Topmost = true, Title = "Galet — aperçus",
                Left = mon.left / s + 40, Top = mon.top / s + 40, Width = 10, Height = 10,
                FontFamily = new FontFamily("Segoe UI Variable Text, Segoe UI")
            };
            TextOptions.SetTextFormattingMode(window, TextFormattingMode.Display);
            var w = window;
            w.SourceInitialized += delegate
            {
                handle = new WindowInteropHelper(w).Handle;
                Native.SetWindowLong(handle, -20, Native.GetWindowLong(handle, -20) | 0x80 /*TOOLWINDOW*/ | 0x08000000 /*NOACTIVATE*/);
            };
        }

        FrameworkElement MakeCard(AppWindow win, Palette p, double width)
        {
            var ink = new SolidColorBrush(p.Ink);
            var card = new Card { Win = win };
            card.Title = new TextBlock { Text = win.Title, Foreground = ink, FontSize = 12, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(6, 0, 4, 0) };

            var idle = Brushes.Transparent;
            var hot = new SolidColorBrush(Color.FromRgb(232, 17, 35));
            var cross = new TextBlock { Text = "\uE711", FontFamily = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"), FontSize = 9, Foreground = ink, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
            var close = new Border { Width = 20, Height = 20, CornerRadius = new CornerRadius(10), Background = idle, Child = cross, Opacity = 0 };
            close.MouseEnter += delegate { close.Background = hot; cross.Foreground = Brushes.White; };
            close.MouseLeave += delegate { close.Background = idle; cross.Foreground = ink; };
            close.MouseLeftButtonUp += delegate (object o, MouseButtonEventArgs e) { e.Handled = true; if (Closing != null) Closing(win); };

            var head = new DockPanel { Height = 24, Margin = new Thickness(2, 0, 0, 4) };
            var small = IconOf == null ? null : IconOf(win, 16);
            if (small != null) { DockPanel.SetDock(small, System.Windows.Controls.Dock.Left); head.Children.Add(small); }
            DockPanel.SetDock(close, System.Windows.Controls.Dock.Right);
            head.Children.Add(close);
            head.Children.Add(card.Title);

            card.Icon = IconOf == null ? null : IconOf(win, 48);
            if (card.Icon != null) { card.Icon.HorizontalAlignment = HorizontalAlignment.Center; card.Icon.VerticalAlignment = VerticalAlignment.Center; card.Icon.Visibility = Visibility.Hidden; }
            card.Area = new Border { Height = Math.Round((width - 12) * 0.6), Child = card.Icon };
            var body = new StackPanel();
            body.Children.Add(head);
            body.Children.Add(card.Area);
            var frame = new Border { Width = width, Margin = new Thickness(Gap / 2, 0, Gap / 2, 0), Padding = new Thickness(6), CornerRadius = new CornerRadius(12), Background = Brushes.Transparent, Child = body, Cursor = Cursors.Hand };
            var hover = new SolidColorBrush(p.Dark ? Color.FromArgb(34, 255, 255, 255) : Color.FromArgb(22, 0, 0, 0));
            frame.MouseEnter += delegate { frame.Background = hover; close.Opacity = 1; };
            frame.MouseLeave += delegate { frame.Background = Brushes.Transparent; close.Opacity = 0; };
            frame.MouseLeftButtonUp += delegate { if (Chosen != null) Chosen(win); };
            frame.MouseUp += delegate (object o, MouseButtonEventArgs e) { if (e.ChangedButton == MouseButton.Middle && Closing != null) Closing(win); };
            cards.Add(card);
            return frame;
        }

        /// <summary>Titres et proportions à jour (une fenêtre a pu changer de taille ou d'onglet).</summary>
        public void Update(IList<AppWindow> wins)
        {
            foreach (var c in cards)
            {
                var now = wins.FirstOrDefault(w => w.Handle == c.Win.Handle);
                if (now != null && c.Title.Text != now.Title) c.Title.Text = now.Title;
            }
            Place();
        }

        void Place()
        {
            if (window == null) return;
            var src = PresentationSource.FromVisual(window);
            if (src == null) return;
            var m = src.CompositionTarget.TransformToDevice;
            foreach (var c in cards)
            {
                SIZE z = new SIZE();
                // Une fenêtre réduite depuis longtemps ne donne parfois qu'une barre de titre : on montre alors son icône.
                bool ok = c.Thumb != IntPtr.Zero && DwmQueryThumbnailSourceSize(c.Thumb, out z) == 0 && z.cx > 0 && z.cy > 0 && !(Native.IsIconic(c.Win.Handle) && z.cy < 60);
                if (c.Icon != null) c.Icon.Visibility = ok ? Visibility.Hidden : Visibility.Visible;
                if (c.Thumb == IntPtr.Zero) continue;
                var props = new THUMBPROPS { dwFlags = 0x8 /*VISIBLE*/, fVisible = false };
                if (ok)
                {
                    var a = m.Transform(c.Area.TranslatePoint(new Point(0, 0), window));
                    double aw = c.Area.ActualWidth * m.M11, ah = c.Area.ActualHeight * m.M22;
                    double k = Math.Min(1, Math.Min(aw / z.cx, ah / z.cy)), w = z.cx * k, h = z.cy * k;
                    int l = (int)Math.Round(a.X + (aw - w) / 2), t = (int)Math.Round(a.Y + (ah - h) / 2);
                    props = new THUMBPROPS
                    {
                        dwFlags = 0x1 | 0x4 | 0x8, fVisible = true, opacity = (byte)Math.Round(255 * fade),
                        rcDestination = new Native.RECT { left = l, top = t, right = l + (int)Math.Round(w), bottom = t + (int)Math.Round(h) }
                    };
                }
                DwmUpdateThumbnailProperties(c.Thumb, ref props);
            }
        }

        void Fade(object sender, EventArgs e)
        {
            var now = ((RenderingEventArgs)e).RenderingTime;
            if (fadeStart == TimeSpan.Zero) fadeStart = now;
            double t = Math.Min(1, (now - fadeStart).TotalMilliseconds / 130);
            fade = 1 - (1 - t) * (1 - t);
            shell.Opacity = fade;
            Place();
            if (t >= 1) StopFade();
        }
        void StopFade() { if (fading) { CompositionTarget.Rendering -= Fade; fading = false; } }

        void Release()
        {
            foreach (var c in cards) if (c.Thumb != IntPtr.Zero) DwmUnregisterThumbnail(c.Thumb);
            cards.Clear();
        }

        public void Close()
        {
            if (window == null) return;
            StopFade();
            Release();
            var w = window;
            window = null; shell = null; handle = IntPtr.Zero;
            try { w.Close(); } catch { }
        }
    }

    partial class Dock
    {
        const int PreviewDelay = 380, PreviewSwitch = 110, PreviewGrace = 240;
        WindowPreview preview;
        DispatcherTimer previewTimer;
        string previewKey, previewWaiting, previewBlocked;
        DateTime previewSince, previewLeft, previewPlaced;

        bool PreviewOpen { get { return preview != null && preview.IsOpen; } }

        /// <summary>La souris bouge sur le dock : on surveille quelle icône elle regarde (rien ne tourne le reste du temps).</summary>
        void WatchPreview()
        {
            if (!cfg.WindowPreviews && !cfg.DockTrash || (previewTimer != null && previewTimer.IsEnabled)) return;
            if (previewTimer == null)
            {
                previewTimer = new DispatcherTimer(DispatcherPriority.Input) { Interval = TimeSpan.FromMilliseconds(50) };
                previewTimer.Tick += delegate { try { PreviewTick(); } catch (Exception ex) { Log.Write("Aperçus : " + ex.Message); ClosePreview(); } };
            }
            previewTimer.Start();
        }

        static List<AppWindow> Previewable(DockItem it)
        {
            // Ordre fixe : Windows trie par dernière utilisation, les miniatures échangeraient leur place.
            return it.Windows.Where(w => Native.IsWindow(w.Handle)).OrderBy(w => w.Handle.ToInt64()).ToList();
        }

        void PreviewTick()
        {
            var now = DateTime.UtcNow;
            bool allowed = !dragging && dragCandidate == null && !fullscreenHidden && folderPopup == null;
            var over = allowed && mouseInside ? HitTest(mouseX) : null;
            string key = over != null && (over.Kind == ItemKind.App && cfg.WindowPreviews || over.Kind == ItemKind.Trash) ? over.Key : null;
            if (key != previewBlocked) previewBlocked = null;
            if (key != previewWaiting) { previewWaiting = key; previewSince = now; }

            if (!allowed) { ClosePreview(); if (!mouseInside) previewTimer.Stop(); return; }

            if (key != null && key == previewBlocked) return;
            if (key != null && key != previewKey && (now - previewSince).TotalMilliseconds >= (PreviewOpen ? PreviewSwitch : PreviewDelay))
            {
                if (over.Kind == ItemKind.Trash) OpenTrash();
                else
                {
                    var wins = Previewable(over);
                    if (wins.Count > 0) OpenPreview(over, wins); else ClosePreview();
                }
            }

            if (!PreviewOpen && key != TrashKey) previewKey = null; // partie avant que la corbeille soit lue
            if (!PreviewOpen) { if (!mouseInside) previewTimer.Stop(); return; }

            // Reste ouvert tant que la souris est sur l'icône, sur le panneau, ou sur le chemin entre les deux.
            Native.POINT p;
            Native.GetCursorPos(out p);
            if (key == previewKey || preview.Contains(p) || OnTheWay(p)) previewLeft = now;
            else if ((now - previewLeft).TotalMilliseconds > PreviewGrace) { ClosePreview(); return; }

            if ((now - previewPlaced).TotalMilliseconds < 300) return;
            previewPlaced = now;
            if (previewKey == TrashKey) { if (trashCount != trashShown) OpenTrash(); return; } // vidée ou remplie entre-temps
            var it = items.FirstOrDefault(i => i.Key == previewKey);
            var current = it == null ? new List<AppWindow>() : Previewable(it);
            if (current.Count == 0) ClosePreview();
            else if (!previewList.SequenceEqual(current.Select(w => w.Handle))) OpenPreview(it, current); // une fenêtre s'est ouverte ou fermée
            else preview.Update(current);
        }
        List<IntPtr> previewList = new List<IntPtr>();

        bool OnTheWay(Native.POINT p)
        {
            Native.RECT dr;
            var b = preview.Bounds;
            return Native.GetWindowRect(backHwnd, out dr) && p.x >= b.left && p.x < b.right && p.y >= b.bottom && p.y < dr.top + panelTop * Scale().Y;
        }

        /// <summary>Où poser le panneau : au-dessus de l'icône agrandie, pour ne jamais la couvrir.</summary>
        bool PreviewSpot(DockItem it, out int x, out int bottom)
        {
            Native.RECT dr;
            x = bottom = 0;
            if (!Native.GetWindowRect(backHwnd, out dr)) return false;
            var sc = Scale();
            double iconTop = panelTop + PadTop - Slot * Math.Max(0, cfg.Magnification) - 2;
            bottom = dr.top + (int)Math.Round(Math.Min(iconTop, panelTop) * sc.Y);
            x = dr.left + (int)Math.Round(it.X * sc.X);
            return true;
        }

        void MakePreview()
        {
            if (preview == null)
                preview = new WindowPreview
                {
                    IconOf = PreviewIcon,
                    Chosen = w => { BlockPreview(); WindowTracker.Activate(w.Handle); SoonRefresh(); },
                    Closing = w => { Native.PostMessage(w.Handle, Native.WM_CLOSE, IntPtr.Zero, IntPtr.Zero); SoonRefresh(); }
                };
        }

        void OpenPreview(DockItem it, List<AppWindow> wins)
        {
            int x, bottom;
            if (!PreviewSpot(it, out x, out bottom)) return;
            MakePreview();
            previewKey = it.Key;
            previewList = wins.Select(w => w.Handle).ToList();
            previewLeft = previewPlaced = DateTime.UtcNow;
            preview.Show(wins, P, targetMonitor, x, bottom);
            StartAnimating(); // le nom au-dessus de l'icône s'efface
        }

        FrameworkElement PreviewIcon(AppWindow w, double size)
        {
            var it = items.FirstOrDefault(i => i.Key == previewKey);
            var app = it != null && it.Pinned != null && !it.Pinned.IsFolder() ? it.Pinned : new PinnedApp { Name = w.Title, Path = w.ExePath };
            try { return MiniIcon(app, size); } catch { return null; }
        }

        void ClosePreview()
        {
            previewKey = null;
            if (!PreviewOpen) return;
            preview.Close();
            StartAnimating();
        }

        /// <summary>Un clic : le panneau se ferme et ne revient pas tant que la souris reste sur la même icône.</summary>
        void BlockPreview()
        {
            var over = mouseInside ? HitTest(mouseX) : null;
            previewBlocked = over == null ? null : over.Key;
            ClosePreview();
        }
    }
}
