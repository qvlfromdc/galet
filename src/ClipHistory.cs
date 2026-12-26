using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Effects;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace Galet
{
    /// <summary>Un élément copié : du texte ou une image.</summary>
    class ClipEntry
    {
        public string Text;
        public BitmapSource Image;
        public DateTime At;
    }

    /// <summary>
    /// Historique du presse-papiers : les derniers textes et images copiés, gardés en mémoire seulement
    /// (rien n'est écrit sur le disque, tout est oublié quand Galet se ferme).
    /// </summary>
    static class ClipHistory
    {
        [DllImport("user32.dll", SetLastError = true)] static extern bool AddClipboardFormatListener(IntPtr h);
        [DllImport("user32.dll")] static extern bool RemoveClipboardFormatListener(IntPtr h);
        const int WM_CLIPBOARDUPDATE = 0x031D, Max = 30;
        static readonly IntPtr HWND_MESSAGE = new IntPtr(-3);

        public static readonly List<ClipEntry> Items = new List<ClipEntry>();
        public static event Action Changed;
        static HwndSource source;
        static DateTime ignoreUntil;

        public static void Start()
        {
            if (source != null) return;
            try
            {
                source = new HwndSource(new HwndSourceParameters("Galet presse-papiers") { ParentWindow = HWND_MESSAGE, WindowStyle = 0 });
                source.AddHook(Hook);
                if (!AddClipboardFormatListener(source.Handle)) Log.Write("Presse-papiers : écoute refusée (" + Marshal.GetLastWin32Error() + ")");
            }
            catch (Exception ex) { Log.Write("Presse-papiers : " + ex.Message); }
        }

        public static void Stop()
        {
            if (source == null) return;
            try { RemoveClipboardFormatListener(source.Handle); source.Dispose(); } catch { }
            source = null;
        }

        static IntPtr Hook(IntPtr h, int msg, IntPtr w, IntPtr l, ref bool handled)
        {
            if (msg == WM_CLIPBOARDUPDATE && Shell.Cfg != null && Shell.Cfg.ClipboardHistory && DateTime.UtcNow > ignoreUntil) { tries = 0; Capture(); }
            return IntPtr.Zero;
        }

        static int tries;
        static DispatcherTimer again;

        /// <summary>Une autre appli tient le presse-papiers : on repasse un peu plus tard, quelques fois.</summary>
        static void Later(string why)
        {
            if (++tries > 6) { Log.Write("Presse-papiers : " + why); return; }
            if (again == null)
            {
                again = new DispatcherTimer();
                again.Tick += delegate { again.Stop(); if (source != null && Shell.Cfg != null && Shell.Cfg.ClipboardHistory) Capture(); };
            }
            again.Stop();
            again.Interval = TimeSpan.FromMilliseconds(60 * tries);
            again.Start();
        }

        static void Capture()
        {
            try
            {
                var data = Clipboard.GetDataObject();
                if (data == null) return;
                // Gestionnaires de mots de passe : ils marquent ce qu'ils copient pour qu'on ne le garde pas.
                if (data.GetDataPresent("ExcludeClipboardContentFromMonitorProcessing") || data.GetDataPresent("Clipboard Viewer Ignore")) return;
                ClipEntry e = null;
                if (Clipboard.ContainsText())
                {
                    string t = Clipboard.GetText();
                    if (string.IsNullOrWhiteSpace(t) || t.Length > 200000) return;
                    Items.RemoveAll(x => x.Text == t);            // recopié : il remonte en tête
                    e = new ClipEntry { Text = t };
                }
                else if (Clipboard.ContainsImage())
                {
                    var img = Clipboard.GetImage();
                    if (img == null || (long)img.PixelWidth * img.PixelHeight > 40000000L) return;
                    var frozen = new FormatConvertedBitmap(img, PixelFormats.Bgra32, null, 0);
                    var copy = new WriteableBitmap(frozen);
                    copy.Freeze();
                    e = new ClipEntry { Image = copy };
                }
                if (e == null) return;
                e.At = DateTime.Now;
                Items.Insert(0, e);
                while (Items.Count > Max) Items.RemoveAt(Items.Count - 1);
                var ch = Changed; if (ch != null) ch();
            }
            catch (ExternalException ex) { Later(ex.Message); }   // presse-papiers occupé par une autre appli
            catch (Exception ex) { Log.Write("Presse-papiers : " + ex.Message); }
        }

        /// <summary>Remet l'élément dans le presse-papiers (et en tête de l'historique).</summary>
        public static bool Put(ClipEntry e)
        {
            try
            {
                ignoreUntil = DateTime.UtcNow.AddMilliseconds(400);
                if (e.Text != null) Clipboard.SetDataObject(e.Text, true);
                else Clipboard.SetImage(e.Image);
                Items.Remove(e);
                Items.Insert(0, e);
                return true;
            }
            catch (Exception ex) { Log.Write("Presse-papiers : " + ex.Message); return false; }
        }

        public static void Remove(ClipEntry e) { Items.Remove(e); var ch = Changed; if (ch != null) ch(); }
        public static void Clear() { Items.Clear(); var ch = Changed; if (ch != null) ch(); }
    }

    /// <summary>Le contenu du panneau : liste des éléments copiés.</summary>
    class ClipPanel
    {
        public readonly FrameworkElement Root;
        public Action<ClipEntry> Pick = delegate { };
        readonly Palette P;
        readonly StackPanel list;
        readonly TextBlock empty;
        readonly Border clearAll;
        const double Width = 360;
        static readonly FontFamily IconFont = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets");

        Brush Ink(double a) { return new SolidColorBrush(Color.FromArgb((byte)Math.Round(a * 255), P.Ink.R, P.Ink.G, P.Ink.B)); }
        Brush Soft { get { return new SolidColorBrush(P.Dark ? Color.FromArgb(22, 255, 255, 255) : Color.FromArgb(16, 0, 0, 0)); } }
        Brush Hover { get { return new SolidColorBrush(P.Dark ? Color.FromArgb(44, 255, 255, 255) : Color.FromArgb(30, 0, 0, 0)); } }

        public ClipPanel(Palette palette)
        {
            P = palette;
            var body = new StackPanel { Width = Width };
            var head = new Grid { Margin = new Thickness(4, 0, 2, 10) };
            head.Children.Add(new TextBlock { Text = "Presse-papiers", FontSize = 17, FontWeight = FontWeights.SemiBold, Foreground = Ink(1), FontFamily = new FontFamily("Segoe UI Variable Display, Segoe UI"), VerticalAlignment = VerticalAlignment.Center });
            clearAll = new Border
            {
                CornerRadius = new CornerRadius(11), Padding = new Thickness(10, 4, 10, 4), Background = Soft, HorizontalAlignment = HorizontalAlignment.Right, Cursor = Cursors.Hand,
                Child = new TextBlock { Text = "Tout effacer", FontSize = 11.5, Foreground = Ink(.85) }
            };
            clearAll.MouseEnter += delegate { clearAll.Background = Hover; };
            clearAll.MouseLeave += delegate { clearAll.Background = Soft; };
            clearAll.MouseLeftButtonUp += delegate (object o, MouseButtonEventArgs e) { ClipHistory.Clear(); e.Handled = true; };
            head.Children.Add(clearAll);
            body.Children.Add(head);

            list = new StackPanel();
            empty = new TextBlock { Text = "Rien de copié pour l'instant.\nCe que tu copies (Ctrl + C) apparaîtra ici.", FontSize = 12.5, Foreground = Ink(.55), Margin = new Thickness(4, 4, 4, 8), TextWrapping = TextWrapping.Wrap };
            body.Children.Add(empty);
            body.Children.Add(new ScrollViewer { MaxHeight = 420, VerticalScrollBarVisibility = ScrollBarVisibility.Hidden, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, Content = list, Focusable = false });
            body.Children.Add(new TextBlock { Text = "Clic : coller  ·  Win + V : ouvrir  ·  rien n'est enregistré sur le disque", FontSize = 10.5, Foreground = Ink(.45), Margin = new Thickness(4, 10, 0, 0) });
            Root = body;
            Refresh();
        }

        public void Refresh()
        {
            list.Children.Clear();
            var items = ClipHistory.Items.ToList();
            empty.Visibility = items.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
            clearAll.Visibility = items.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
            foreach (var e in items) list.Children.Add(Card(e));
        }

        FrameworkElement Card(ClipEntry e)
        {
            var g = new Grid();
            g.ColumnDefinitions.Add(new ColumnDefinition());
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            FrameworkElement what;
            if (e.Text != null)
            {
                string t = e.Text.Trim();
                if (t.Length > 400) t = t.Substring(0, 400) + "…";
                what = new TextBlock { Text = t, FontSize = 12.5, Foreground = Ink(.95), TextWrapping = TextWrapping.Wrap, MaxHeight = 54, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center };
            }
            else
            {
                var img = new Image { Source = e.Image, MaxHeight = 96, MaxWidth = Width - 70, Stretch = Stretch.Uniform, HorizontalAlignment = HorizontalAlignment.Left };
                RenderOptions.SetBitmapScalingMode(img, BitmapScalingMode.HighQuality);
                var sp = new StackPanel();
                sp.Children.Add(new Border { CornerRadius = new CornerRadius(8), ClipToBounds = true, Child = img, HorizontalAlignment = HorizontalAlignment.Left });
                sp.Children.Add(new TextBlock { Text = "Image " + e.Image.PixelWidth + " × " + e.Image.PixelHeight, FontSize = 10.5, Foreground = Ink(.5), Margin = new Thickness(0, 4, 0, 0) });
                what = sp;
            }
            g.Children.Add(what);

            var x = new TextBlock { Text = "", FontFamily = IconFont, FontSize = 10, Foreground = Ink(.6), VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Center };
            var del = new Border { Width = 22, Height = 22, CornerRadius = new CornerRadius(11), Background = Brushes.Transparent, Child = x, Margin = new Thickness(8, 0, 0, 0), VerticalAlignment = VerticalAlignment.Top, Opacity = 0, ToolTip = "Retirer de l'historique" };
            del.MouseEnter += delegate { del.Background = Hover; };
            del.MouseLeave += delegate { del.Background = Brushes.Transparent; };
            del.MouseLeftButtonUp += delegate (object o, MouseButtonEventArgs a) { ClipHistory.Remove(e); a.Handled = true; };
            Grid.SetColumn(del, 1);
            g.Children.Add(del);

            var card = new Border { CornerRadius = new CornerRadius(12), Background = Soft, Padding = new Thickness(12, 9, 8, 9), Margin = new Thickness(0, 0, 0, 6), Child = g, Cursor = Cursors.Hand };
            card.MouseEnter += delegate { card.Background = Hover; del.Opacity = 1; };
            card.MouseLeave += delegate { card.Background = Soft; del.Opacity = 0; };
            card.MouseLeftButtonUp += delegate { Pick(e); };
            return card;
        }
    }

    partial class Dock
    {
        // ================================================================== Presse-papiers (Win + V)

        Window clipPopup;
        DateTime clipClosedAt;
        IntPtr clipTarget;      // la fenêtre où coller

        public void ToggleClipboard()
        {
            if (clipPopup != null) { CloseClipboard(); return; }
            if ((DateTime.Now - clipClosedAt).TotalMilliseconds < 250) return;
            clipTarget = Native.GetForegroundWindow();
            var it = items.Count > 0 ? items[items.Count / 2] : null;
            if (it == null) return;
            CloseVolume(); CloseStart(); CloseTray(); CloseQuick(); CloseNotifs();
            OpenClipboard(it);
        }

        void CloseClipboard()
        {
            if (clipPopup == null) return;
            var w = clipPopup;
            clipPopup = null;
            clipClosedAt = DateTime.Now;
            try { w.Close(); } catch { }
        }

        void OpenClipboard(DockItem it)
        {
            var content = new ClipPanel(P);
            var glass = new Border { CornerRadius = new CornerRadius(24) };
            var panel = new Border
            {
                CornerRadius = new CornerRadius(24), Padding = new Thickness(14, 16, 14, 14), Background = new SolidColorBrush(P.PanelBg),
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
                ShowInTaskbar = false, Topmost = true, SizeToContent = SizeToContent.WidthAndHeight, Title = "Galet — Presse-papiers",
                Left = targetMonitor.left / s + 40, Top = targetMonitor.top / s + 40, Content = shell,
                FontFamily = new FontFamily("Segoe UI Variable Text, Segoe UI")
            };
            TextOptions.SetTextFormattingMode(w, TextFormattingMode.Display);
            w.SourceInitialized += delegate
            {
                var h = new WindowInteropHelper(w).Handle;
                Native.SetWindowLong(h, -20, Native.GetWindowLong(h, -20) | 0x80 /*WS_EX_TOOLWINDOW*/);
            };
            CloseWhenLeft(w, () => clipPopup == w, CloseClipboard);
            w.KeyDown += delegate (object o, KeyEventArgs e) { if (e.Key == Key.Escape) CloseClipboard(); };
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
            w.SizeChanged += delegate { if (placed) PlaceFolder(w, it, glass); };

            Action changed = delegate { if (clipPopup == w) content.Refresh(); };
            ClipHistory.Changed += changed;
            w.Closed += delegate { ClipHistory.Changed -= changed; };

            // Clic sur un élément : il retourne dans le presse-papiers, le panneau se ferme et on colle dans la fenêtre d'avant.
            content.Pick = delegate (ClipEntry e)
            {
                if (!ClipHistory.Put(e)) return;
                IntPtr target = clipTarget;
                CloseClipboard();
                var t = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(120) };
                t.Tick += delegate
                {
                    t.Stop();
                    if (target == IntPtr.Zero || !Native.IsWindow(target)) return;
                    ForceForeground(target);
                    var t2 = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(90) };
                    t2.Tick += delegate { t2.Stop(); if (Native.GetForegroundWindow() == target) Native.PressKeys(0x11 /*Ctrl*/, 0x56 /*V*/); };
                    t2.Start();
                };
                t.Start();
            };

            clipPopup = w;
            w.Show();
            ForceForeground(new WindowInteropHelper(w).Handle);
            w.Activate();
        }
    }
}
