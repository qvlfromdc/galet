using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Effects;
using System.Windows.Threading;
#if WINRT
using Windows.UI.Notifications;
using Windows.UI.Notifications.Management;
#endif

namespace Galet
{
    class NotifItem
    {
        public uint Id;
        public string App, AppId, Title, Body;
        public DateTime Time;
    }

    /// <summary>Les notifications du centre de notifications de Windows : lecture, effacement une à une ou toutes.</summary>
    static class Notifs
    {
#if WINRT
        // Détails déjà lus, par numéro de notification : relire l'appli et le texte de chaque notification coûte cher.
        static readonly Dictionary<uint, NotifItem> details = new Dictionary<uint, NotifItem>();

        /// <summary>
        /// Lit les notifications. La demande d'accès éventuelle se fait ici ; la lecture elle-même, lente (jusqu'à 0,3 s),
        /// se fait hors de l'interface : avant, elle figeait le dock et ses animations plus d'une fois par seconde.
        /// </summary>
        public static async Task<List<NotifItem>> Read()
        {
            try
            {
                var l = UserNotificationListener.Current;
                if (l.GetAccessStatus() != UserNotificationListenerAccessStatus.Allowed &&
                    await l.RequestAccessAsync() != UserNotificationListenerAccessStatus.Allowed) return new List<NotifItem>();
            }
            catch (Exception ex) { Log.Write("Notifications : " + ex.Message); return new List<NotifItem>(); }
            return await Task.Run(() => ReadNow());
        }

        static async Task<List<NotifItem>> ReadNow()
        {
            var list = new List<NotifItem>();
            try
            {
                var all = await UserNotificationListener.Current.GetNotificationsAsync(NotificationKinds.Toast);
                lock (details)
                {
                    var alive = new HashSet<uint>();
                    foreach (var n in all)
                    {
                        try
                        {
                            uint id = n.Id;
                            alive.Add(id);
                            NotifItem item;
                            if (!details.TryGetValue(id, out item))
                            {
                                item = new NotifItem { Id = id, Time = n.CreationTime.LocalDateTime, App = "Application", AppId = "" };
                                try { item.App = n.AppInfo.DisplayInfo.DisplayName; item.AppId = n.AppInfo.AppUserModelId ?? ""; } catch { }
                                var b = n.Notification.Visual.GetBinding(KnownNotificationBindings.ToastGeneric);
                                if (b != null)
                                {
                                    var texts = b.GetTextElements().Select(t => (t.Text ?? "").Trim()).Where(t => t.Length > 0).ToList();
                                    if (texts.Count > 0) item.Title = texts[0];
                                    if (texts.Count > 1) item.Body = string.Join("\n", texts.Skip(1));
                                }
                                details[id] = item;
                            }
                            if (string.IsNullOrEmpty(item.Title) && string.IsNullOrEmpty(item.Body)) continue;
                            list.Add(item);
                        }
                        catch { }
                    }
                    foreach (var gone in details.Keys.Where(k => !alive.Contains(k)).ToList()) details.Remove(gone);
                }
            }
            catch (Exception ex) { Log.Write("Notifications : " + ex.Message); }
            return list.OrderByDescending(i => i.Time).ToList();
        }

        /// <summary>L'accès aux notifications a-t-il déjà été accordé ? (ne demande rien à l'écran)</summary>
        public static bool Allowed
        {
            get { try { return UserNotificationListener.Current.GetAccessStatus() == UserNotificationListenerAccessStatus.Allowed; } catch { return false; } }
        }

        public static void Remove(uint id)
        {
            try { UserNotificationListener.Current.RemoveNotification(id); } catch (Exception ex) { Log.Write("Notification : " + ex.Message); }
        }

        public static void Clear()
        {
            try { UserNotificationListener.Current.ClearNotifications(); } catch (Exception ex) { Log.Write("Notifications : " + ex.Message); }
        }
#else
        public static Task<List<NotifItem>> Read() { return Task.FromResult(new List<NotifItem>()); }
        public static bool Allowed { get { return false; } }
        public static void Remove(uint id) { }
        public static void Clear() { }
#endif
    }

    /// <summary>Contenu du panneau : notifications groupées par appli, puis calendrier du mois.</summary>
    class NotifPanel
    {
        public readonly FrameworkElement Root;
        public Action Close = delegate { };
        public Action<string> NeedIcon = delegate { };      // demande l'icône d'une appli (chargée en arrière-plan)

        readonly Palette P;
        readonly StackPanel list;
        readonly ScrollViewer scroll;
        readonly TextBlock empty;
        readonly Border clearAll;
        readonly Dictionary<string, List<Image>> iconSlots = new Dictionary<string, List<Image>>(StringComparer.OrdinalIgnoreCase);
        List<NotifItem> items = new List<NotifItem>();

        readonly TextBlock monthTitle;
        readonly Grid days;
        DateTime month;

        const double Width = 360;
        static readonly CultureInfo Fr = new CultureInfo("fr-FR");
        static readonly FontFamily IconFont = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets");

        Brush Ink(double a) { return new SolidColorBrush(Color.FromArgb((byte)Math.Round(a * 255), P.Ink.R, P.Ink.G, P.Ink.B)); }
        Brush Soft { get { return new SolidColorBrush(P.Dark ? Color.FromArgb(22, 255, 255, 255) : Color.FromArgb(16, 0, 0, 0)); } }
        Brush Hover { get { return new SolidColorBrush(P.Dark ? Color.FromArgb(40, 255, 255, 255) : Color.FromArgb(28, 0, 0, 0)); } }

        public NotifPanel(Palette palette)
        {
            P = palette;
            var body = new StackPanel { Width = Width };

            // ---- Notifications
            var head = new Grid { Margin = new Thickness(4, 0, 2, 10) };
            head.Children.Add(new TextBlock { Text = "Notifications", FontSize = 20, FontWeight = FontWeights.SemiBold, Foreground = Ink(1), FontFamily = new FontFamily("Segoe UI Variable Display, Segoe UI"), VerticalAlignment = VerticalAlignment.Center });
            clearAll = Pill("Tout effacer", delegate { Notifs.Clear(); Show(new List<NotifItem>()); });
            clearAll.HorizontalAlignment = HorizontalAlignment.Right;
            clearAll.Visibility = Visibility.Collapsed;
            head.Children.Add(clearAll);
            body.Children.Add(head);

            list = new StackPanel();
            scroll = new ScrollViewer { MaxHeight = 380, VerticalScrollBarVisibility = ScrollBarVisibility.Hidden, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, Content = list, Focusable = false };
            empty = new TextBlock { Text = "Chargement…", FontSize = 12.5, Foreground = Ink(.55), Margin = new Thickness(4, 4, 4, 8) };
            body.Children.Add(empty);
            body.Children.Add(scroll);

            // ---- Calendrier
            body.Children.Add(new Border { Height = 1, Background = new SolidColorBrush(P.Separator), Margin = new Thickness(2, 12, 2, 14) });
            DateTime today = DateTime.Today;
            string full = today.ToString("dddd d MMMM", Fr);
            body.Children.Add(new TextBlock { Text = char.ToUpper(full[0], Fr) + full.Substring(1), FontSize = 13, FontWeight = FontWeights.SemiBold, Foreground = Ink(.95), Margin = new Thickness(4, 0, 0, 10) });

            var nav = new Grid { Margin = new Thickness(4, 0, 0, 8) };
            monthTitle = new TextBlock { FontSize = 12.5, Foreground = Ink(.7), VerticalAlignment = VerticalAlignment.Center };
            nav.Children.Add(monthTitle);
            var arrows = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
            arrows.Children.Add(Round("", delegate { month = month.AddMonths(-1); BuildMonth(); }));
            arrows.Children.Add(Round("", delegate { month = month.AddMonths(1); BuildMonth(); }));
            nav.Children.Add(arrows);
            monthTitle.Cursor = Cursors.Hand;
            monthTitle.MouseLeftButtonUp += delegate { month = new DateTime(DateTime.Today.Year, DateTime.Today.Month, 1); BuildMonth(); };
            body.Children.Add(nav);

            days = new Grid();
            for (int c = 0; c < 7; c++) days.ColumnDefinitions.Add(new ColumnDefinition());
            for (int r = 0; r < 7; r++) days.RowDefinitions.Add(new RowDefinition { Height = new GridLength(r == 0 ? 24 : 34) });
            body.Children.Add(days);
            month = new DateTime(today.Year, today.Month, 1);
            BuildMonth();

            Root = body;
        }

        // ------------------------------------------------------------------ Notifications

        public void Show(List<NotifItem> all)
        {
            items = all ?? new List<NotifItem>();
            list.Children.Clear();
            iconSlots.Clear();
            empty.Text = "Aucune notification";
            empty.Visibility = items.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
            clearAll.Visibility = items.Count == 0 ? Visibility.Collapsed : Visibility.Visible;

            // Une pile par appli, la plus récente en premier. Un clic sur la pile la déplie.
            foreach (var g in items.GroupBy(i => i.App).OrderByDescending(g => g.Max(i => i.Time)))
            {
                var all2 = g.OrderByDescending(i => i.Time).ToList();
                string app = g.Key;
                if (all2.Count == 1) { list.Children.Add(Card(all2, false)); continue; }
                if (!opened.Contains(app)) { list.Children.Add(Card(all2, true)); continue; }

                var head = new Grid { Margin = new Thickness(6, list.Children.Count == 0 ? 0 : 8, 2, 7) };
                head.Children.Add(new TextBlock { Text = app, FontSize = 13.5, FontWeight = FontWeights.SemiBold, Foreground = Ink(.9), VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(0, 0, 90, 0) });
                var less = Pill("Réduire", delegate { opened.Remove(app); Show(items); });
                less.HorizontalAlignment = HorizontalAlignment.Right;
                head.Children.Add(less);
                list.Children.Add(head);
                foreach (var n in all2) list.Children.Add(Card(new List<NotifItem> { n }, false));
            }
        }

        readonly HashSet<string> opened = new HashSet<string>();

        public void SetIcon(string appId, ImageSource src)
        {
            List<Image> slots;
            if (src != null && iconSlots.TryGetValue(appId, out slots)) foreach (var i in slots) i.Source = src;
        }

        static string When(DateTime t)
        {
            DateTime today = DateTime.Today;
            double min = (DateTime.Now - t).TotalMinutes;
            if (min >= 0 && min < 1) return "maintenant";
            if (min >= 0 && min < 60) return "il y a " + (int)min + " min";
            if (t.Date == today) return t.ToString("HH:mm");
            if (t.Date == today.AddDays(-1)) return "hier " + t.ToString("HH:mm");
            return t.ToString("ddd d MMM", Fr);
        }

        Image AppIcon(string id)
        {
            var img = new Image { Width = 34, Height = 34, Source = StartApps.CachedIcon(id), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(12, 0, 0, 0) };
            RenderOptions.SetBitmapScalingMode(img, BitmapScalingMode.HighQuality);
            List<Image> slots;
            bool first = !iconSlots.TryGetValue(id, out slots);
            if (first) iconSlots[id] = slots = new List<Image>();
            slots.Add(img);
            if (first && img.Source == null && id.Length > 0) NeedIcon(id);
            return img;
        }

        /// <summary>Une carte : la notification la plus récente du lot, et le bord d'une seconde carte dessous si c'est une pile.</summary>
        FrameworkElement Card(List<NotifItem> lot, bool pile)
        {
            var n = lot[0];
            bool titled = !string.IsNullOrEmpty(n.Title);
            var text = new StackPanel { Margin = new Thickness(12, 11, 14, 12), VerticalAlignment = VerticalAlignment.Center };
            var head = new DockPanel { LastChildFill = true };
            var when = new TextBlock { Text = When(n.Time), FontSize = 12, Foreground = Ink(.5), Margin = new Thickness(10, 1, 0, 0) };
            DockPanel.SetDock(when, System.Windows.Controls.Dock.Right);
            head.Children.Add(when);
            head.Children.Add(new TextBlock { Text = titled ? n.Title : n.App, FontSize = 13.5, FontWeight = FontWeights.SemiBold, Foreground = Ink(.98), TextTrimming = TextTrimming.CharacterEllipsis });
            text.Children.Add(head);
            if (!string.IsNullOrEmpty(n.Body))
                text.Children.Add(new TextBlock { Text = n.Body, FontSize = 13, LineHeight = 17, Foreground = Ink(.8), TextWrapping = TextWrapping.Wrap, TextTrimming = TextTrimming.CharacterEllipsis, MaxHeight = 51, Margin = new Thickness(0, 1, 0, 0) });
            int more = lot.Count - 1;
            string foot = pile ? (more == 1 ? "1 autre" : more + " autres") + " de " + n.App : titled && !string.Equals(n.Title, n.App, StringComparison.OrdinalIgnoreCase) ? n.App : null;
            if (!string.IsNullOrEmpty(foot))
                text.Children.Add(new TextBlock { Text = foot, FontSize = 12, Foreground = Ink(.5), Margin = new Thickness(0, 3, 0, 0), TextTrimming = TextTrimming.CharacterEllipsis });

            var x = new TextBlock { Text = "\uE711", FontFamily = IconFont, FontSize = 9, Foreground = Ink(.95), HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
            var solid = P.Dark ? Color.FromRgb(92, 92, 98) : Colors.White;
            var close = new Border
            {
                Width = 22, Height = 22, CornerRadius = new CornerRadius(11), Background = new SolidColorBrush(solid), BorderBrush = Ink(.14), BorderThickness = new Thickness(1), Child = x,
                HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(3, 3, 0, 0), Opacity = 0, Cursor = Cursors.Hand
            };
            System.Windows.Automation.AutomationProperties.SetName(close, "Effacer");
            var row = new DockPanel();
            var icon = AppIcon(n.AppId ?? "");
            DockPanel.SetDock(icon, System.Windows.Controls.Dock.Left);
            row.Children.Add(icon); row.Children.Add(text);

            var face = new Border { CornerRadius = new CornerRadius(16), Background = Soft, Child = row, Cursor = Cursors.Hand };
            var g = new Grid { Margin = new Thickness(0, 0, 0, pile ? 14 : 8), Background = Brushes.Transparent };
            if (pile) g.Children.Add(new Border { CornerRadius = new CornerRadius(0, 0, 14, 14), Background = Soft, Height = 6, VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(14, 0, 14, -7) });
            g.Children.Add(face); g.Children.Add(close);
            g.MouseEnter += delegate { face.Background = Hover; close.Opacity = 1; };
            g.MouseLeave += delegate { face.Background = Soft; close.Opacity = 0; };
            close.MouseLeftButtonUp += delegate (object s, MouseButtonEventArgs e)
            {
                e.Handled = true;
                foreach (var i in lot) Notifs.Remove(i.Id);
                Show(items.Where(i => !lot.Contains(i)).ToList());
            };
            // Clic : une pile se déplie ; une notification seule ouvre son appli et s'efface.
            face.MouseLeftButtonUp += delegate
            {
                if (pile) { opened.Add(n.App); Show(items); return; }
                Close();
                Notifs.Remove(n.Id);
                Bubbles.GoTo(n);
            };
            return g;
        }

        // ------------------------------------------------------------------ Calendrier

        void BuildMonth()
        {
            string title = month.ToString("MMMM yyyy", Fr);
            monthTitle.Text = char.ToUpper(title[0], Fr) + title.Substring(1);
            days.Children.Clear();
            string[] names = { "lu", "ma", "me", "je", "ve", "sa", "di" };
            for (int c = 0; c < 7; c++)
            {
                var t = new TextBlock { Text = names[c], FontSize = 11, Foreground = Ink(.5), HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
                Grid.SetColumn(t, c);
                days.Children.Add(t);
            }
            int offset = ((int)month.DayOfWeek + 6) % 7;                 // lundi = première colonne
            DateTime start = month.AddDays(-offset), today = DateTime.Today;
            for (int i = 0; i < 42; i++)
            {
                DateTime d = start.AddDays(i);
                bool inMonth = d.Month == month.Month, isToday = d == today;
                var t = new TextBlock
                {
                    Text = d.Day.ToString(), FontSize = 12, FontWeight = isToday ? FontWeights.SemiBold : FontWeights.Normal,
                    Foreground = isToday ? new SolidColorBrush(P.Dark ? Color.FromRgb(28, 28, 34) : Colors.White) : Ink(inMonth ? .92 : .32),
                    HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center
                };
                var cell = new Border
                {
                    Width = 30, Height = 30, CornerRadius = new CornerRadius(15), Child = t,
                    Background = isToday ? new SolidColorBrush(P.Dark ? Color.FromArgb(240, 255, 255, 255) : Color.FromArgb(235, 28, 28, 34)) : Brushes.Transparent
                };
                Grid.SetRow(cell, 1 + i / 7); Grid.SetColumn(cell, i % 7);
                days.Children.Add(cell);
            }
        }

        // ------------------------------------------------------------------ Petits boutons

        Border Pill(string text, Action act)
        {
            var b = new Border
            {
                CornerRadius = new CornerRadius(13), Height = 26, Padding = new Thickness(12, 0, 12, 0), Background = Soft, Cursor = Cursors.Hand, VerticalAlignment = VerticalAlignment.Center,
                Child = new TextBlock { Text = text, FontSize = 11.5, Foreground = Ink(.9), VerticalAlignment = VerticalAlignment.Center }
            };
            b.MouseEnter += delegate { b.Background = Hover; };
            b.MouseLeave += delegate { b.Background = Soft; };
            b.MouseLeftButtonUp += delegate { act(); };
            return b;
        }

        Border Round(string glyph, Action act)
        {
            var b = new Border
            {
                Width = 26, Height = 26, CornerRadius = new CornerRadius(13), Background = Brushes.Transparent, Margin = new Thickness(2, 0, 0, 0), Cursor = Cursors.Hand,
                Child = new TextBlock { Text = glyph, FontFamily = IconFont, FontSize = 10, Foreground = Ink(.85), HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center }
            };
            b.MouseEnter += delegate { b.Background = Hover; };
            b.MouseLeave += delegate { b.Background = Brushes.Transparent; };
            b.MouseLeftButtonUp += delegate { act(); };
            return b;
        }
    }

    partial class Dock
    {
        Window notifPopup;
        DateTime notifClosedAt;

        void ToggleNotifs(DockItem it)
        {
            if ((DateTime.Now - notifClosedAt).TotalMilliseconds < 350) return; // le clic qui l'a fermé
            if (notifPopup != null) { CloseNotifs(); return; }
            OpenNotifs(it);
        }

        void CloseNotifs()
        {
            if (notifPopup == null) return;
            var w = notifPopup;
            notifPopup = null;
            notifClosedAt = DateTime.Now;
            try { w.Close(); } catch { }
        }

        /// <summary>
        /// Fermeture d'un panneau quand on clique ailleurs. À l'ouverture, le focus peut rebondir un instant
        /// (clic sur le dock, panneau Windows qui se referme) : dans ce cas on reprend la main au lieu de fermer.
        /// </summary>
        void CloseWhenLeft(Window w, Func<bool> isCurrent, Action close)
        {
            DateTime opened = DateTime.UtcNow;
            w.Deactivated += delegate
            {
                app.Dispatcher.BeginInvoke(new Action(delegate
                {
                    if (!isCurrent() || w.IsActive) return;
                    if ((DateTime.UtcNow - opened).TotalMilliseconds < 700)
                    {
                        try { ForceForeground(new WindowInteropHelper(w).Handle); w.Activate(); } catch { }
                        return;
                    }
                    close();
                }), DispatcherPriority.Background);
            };
        }

        void OpenNotifs(DockItem it)
        {
            var content = new NotifPanel(P);
            content.Close = CloseNotifs;

            var glass = new Border { CornerRadius = new CornerRadius(24) };
            var panel = new Border
            {
                CornerRadius = new CornerRadius(24), Padding = new Thickness(14, 16, 14, 14),
                Background = new SolidColorBrush(P.PanelBg),
                BorderBrush = new SolidColorBrush(P.Hairline), BorderThickness = new Thickness(1), Child = content.Root
            };
            var shell = new Grid { Margin = new Thickness(24, 24, 24, 30) };
            shell.Children.Add(new Border { CornerRadius = new CornerRadius(24), Background = Brushes.Black, Opacity = P.ShadowOpacity * 0.8, Effect = new BlurEffect { Radius = 30 }, Margin = new Thickness(0, 8, 0, -8), IsHitTestVisible = false });
            shell.Children.Add(new Border { CornerRadius = new CornerRadius(24), ClipToBounds = true, Child = glass });
            shell.Children.Add(panel);
            var scale = new ScaleTransform(0.92, 0.92);
            shell.RenderTransformOrigin = new Point(0.5, 1);
            shell.RenderTransform = scale;
            shell.Opacity = 0;

            double s = Monitors.Scale(targetMonitor);
            var w = new Window
            {
                WindowStyle = WindowStyle.None, AllowsTransparency = true, Background = Brushes.Transparent, ResizeMode = ResizeMode.NoResize,
                ShowInTaskbar = false, Topmost = true, SizeToContent = SizeToContent.WidthAndHeight, Title = "Galet — Notifications",
                Left = targetMonitor.left / s + 40, Top = targetMonitor.top / s + 40, Content = shell,
                FontFamily = new FontFamily("Segoe UI Variable Text, Segoe UI")
            };
            TextOptions.SetTextFormattingMode(w, TextFormattingMode.Display);
            w.SourceInitialized += delegate
            {
                var h = new WindowInteropHelper(w).Handle;
                Native.SetWindowLong(h, -20, Native.GetWindowLong(h, -20) | 0x80 /*WS_EX_TOOLWINDOW*/);
            };
            CloseWhenLeft(w, () => notifPopup == w, CloseNotifs);
            w.KeyDown += delegate (object o, KeyEventArgs e) { if (e.Key == Key.Escape) CloseNotifs(); };
            bool placed = false;
            w.ContentRendered += delegate
            {
                PlaceFolder(w, it, glass);
                placed = true;
                var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
                var d = new Duration(TimeSpan.FromMilliseconds(160));
                scale.BeginAnimation(ScaleTransform.ScaleXProperty, new DoubleAnimation(0.92, 1, d) { EasingFunction = ease });
                scale.BeginAnimation(ScaleTransform.ScaleYProperty, new DoubleAnimation(0.92, 1, d) { EasingFunction = ease });
                shell.BeginAnimation(UIElement.OpacityProperty, new DoubleAnimation(0, 1, d));
            };
            // La liste arrive juste après l'ouverture et change la hauteur : on recolle le panneau au dock.
            w.SizeChanged += delegate { if (placed) PlaceFolder(w, it, glass); };

            // Icônes des applis, chargées en arrière-plan.
            const int px = 96;
            content.NeedIcon = delegate (string appId)
            {
                var t = new Thread(delegate ()
                {
                    var icon = StartApps.LoadIcon(appId, px);
                    if (icon != null) app.Dispatcher.BeginInvoke(new Action(delegate { if (notifPopup == w) content.SetIcon(appId, icon); }));
                });
                t.IsBackground = true;
                t.SetApartmentState(ApartmentState.STA);
                t.Start();
            };

            notifPopup = w;
            w.Show();
            ForceForeground(new WindowInteropHelper(w).Handle);
            w.Activate();

            Action load = async delegate
            {
                var items = await Notifs.Read();
                if (notifPopup == w) content.Show(items);
            };
            load();
        }
    }
}
