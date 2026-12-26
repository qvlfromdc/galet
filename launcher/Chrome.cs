using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Media.Imaging;
using System.Windows.Shell;
using System.Windows.Threading;

namespace Galet
{
    /// <summary>Habillage de la fenêtre : cadre sans barre de titre, navigation, sélecteurs, dialogues, notifications, clair et sombre.</summary>
    partial class LauncherWindow
    {
        // nom de page, icône, libellé
        static readonly string[][] PageList =
        {
            new[] { "Library", "", "Fonds d’écran" }, new[] { "Dock", "", "Dock" }, new[] { "Widgets", "", "Bureau" },
            new[] { "Home", "", "Général" }
        };
        static readonly string[] PageNames = PageList.Select(p => p[0]).ToArray();

        // ------------------------------------------------------------------ Cadre

        void WireChrome()
        {
            WindowChrome.SetWindowChrome(this, new WindowChrome { CaptionHeight = 44, ResizeBorderThickness = new Thickness(6), GlassFrameThickness = new Thickness(-1), CornerRadius = new CornerRadius(0), UseAeroCaptionButtons = false });
            foreach (var b in new[] { "BtnMin", "BtnMax", "BtnClose" }) WindowChrome.SetIsHitTestVisibleInChrome(El<Button>(b), true);
            foreach (var n in new[] { "Inspector", "Toast", "Modal" }) WindowChrome.SetIsHitTestVisibleInChrome(El<FrameworkElement>(n), true);
            El<Button>("BtnMin").Click += delegate { SystemCommands.MinimizeWindow(this); };
            El<Button>("BtnMax").Click += delegate { if (WindowState == WindowState.Maximized) SystemCommands.RestoreWindow(this); else SystemCommands.MaximizeWindow(this); };
            El<Button>("BtnClose").Click += delegate { Close(); };
            StateChanged += delegate
            {
                SleepStage(WindowState == WindowState.Minimized);
                bool max = WindowState == WindowState.Maximized;
                El<Button>("BtnMax").Content = max ? "" : "";
                // Agrandie, Windows fait déborder le cadre invisible hors de l'écran : on le compense.
                ui.Margin = max ? new Thickness(SystemParameters.WindowResizeBorderThickness.Left + 4) : new Thickness(0);
            };
            SourceInitialized += delegate { FrameColors(); };
        }

        void FrameColors()
        {
            var h = new WindowInteropHelper(this).Handle;
            if (h == IntPtr.Zero) return;
            int on = dark ? 1 : 0, round = 2;
            Native.DwmSetWindowAttribute(h, 20, ref on, 4);    // cadre clair ou sombre
            Native.DwmSetWindowAttribute(h, 33, ref round, 4); // coins arrondis de Windows 11
        }

        // ------------------------------------------------------------------ Clair et sombre

        bool WantsDark() { return cfg.WallpaperLook || cfg.Theme == "dark" || (cfg.Theme != "light" && IsDarkMode()); }

        void WireTheme()
        {
            Microsoft.Win32.UserPreferenceChangedEventHandler changed = delegate (object s, Microsoft.Win32.UserPreferenceChangedEventArgs e)
            {
                if (e.Category == Microsoft.Win32.UserPreferenceCategory.General) Dispatcher.BeginInvoke(new Action(SwitchTheme));
            };
            Microsoft.Win32.SystemEvents.UserPreferenceChanged += changed;
            Closed += delegate { Microsoft.Win32.SystemEvents.UserPreferenceChanged -= changed; };
        }

        string lookKey;
        Color[] testColors; // essais de capture : un autre fond que celui du PC
        bool readingColors;

        Color[] WallColors() { return testColors ?? Accent.WallpaperColors(); }

        string LookKey(bool darkNow, Color[] colors)
        {
            return (darkNow ? "sombre" : "clair") + (!cfg.WallpaperLook ? "" : "|fond" + (colors == null ? "" : Hex(colors[0]) + Hex(colors[1])));
        }

        /// <summary>Thème « Fond » : le fond a pu changer (ici, par une bulle ou depuis le dock). Ses couleurs sont lues hors de l'interface.</summary>
        void FollowWallpaperLook()
        {
            if (!cfg.WallpaperLook || readingColors || capturing) return;
            if (WindowState == WindowState.Minimized || modalFrame != null || picking || Mouse.LeftButton == MouseButtonState.Pressed) return;
            readingColors = true;
            System.Threading.ThreadPool.QueueUserWorkItem(delegate
            {
                try { Accent.WallpaperColors(); } catch { }
                Dispatcher.BeginInvoke(new Action(() => { readingColors = false; SwitchTheme(); }));
            });
        }

        /// <summary>Passe en clair ou en sombre par un fondu : l'ancienne image s'efface sur la nouvelle.</summary>
        void SwitchTheme()
        {
            bool want = WantsDark();
            var colors = cfg.WallpaperLook ? WallColors() : null;
            string key = LookKey(want, colors);
            if (key == lookKey) return;
            lookKey = key;
            dark = want;
            Image old = null;
            var host = (Grid)ui;
            if (IsLoaded && !Motion.Still && ui.ActualWidth > 0)
            {
                var dpi = VisualTreeHelper.GetDpi(this);
                var shot = new RenderTargetBitmap((int)(ui.ActualWidth * dpi.DpiScaleX), (int)(ui.ActualHeight * dpi.DpiScaleY), 96 * dpi.DpiScaleX, 96 * dpi.DpiScaleY, PixelFormats.Pbgra32);
                shot.Render(ui);
                old = new Image { Source = shot, Stretch = Stretch.Fill, IsHitTestVisible = false };
                host.Children.Add(old);
            }
            shimmering = false;
            Look.Apply(this, dark, cfg.WallpaperLook, colors);
            Background = (Brush)Resources["Bg"];
            FrameColors();
            LoadIntoUi(); // les éléments construits par le code reprennent les nouvelles couleurs
            Shimmer();
            if (old != null) Motion.To(old, OpacityProperty, 0, Motion.Page, 1, () => host.Children.Remove(old));
        }

        // ------------------------------------------------------------------ Navigation

        readonly Dictionary<string, FrameworkElement> navLabels = new Dictionary<string, FrameworkElement>();
        readonly Dictionary<string, double> navWidths = new Dictionary<string, double>();
        const double NavItem = 48; // icône et marges (l'écart est compté avec le nom)

        void BuildNav()
        {
            var bar = El<StackPanel>("Nav");
            foreach (var p in PageList)
            {
                var label = new TextBlock { Text = p[2], Margin = new Thickness(10, 0, 2, 0), VerticalAlignment = VerticalAlignment.Center };
                var content = new StackPanel { Orientation = Orientation.Horizontal };
                content.Children.Add(new TextBlock { Text = p[1], FontFamily = Look.Icons, FontSize = 18, Width = 20, TextAlignment = TextAlignment.Center, FontWeight = FontWeights.Normal, VerticalAlignment = VerticalAlignment.Center });
                content.Children.Add(label);
                var rb = new RadioButton { Style = (Style)FindResource("Nav"), Tag = p[0], Content = content };
                System.Windows.Automation.AutomationProperties.SetName(rb, p[2]);
                WindowChrome.SetIsHitTestVisibleInChrome(rb, true);
                bar.Children.Add(rb);
                label.FontFamily = Look.Text; label.FontSize = 14; label.FontWeight = FontWeights.SemiBold;
                label.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
                navWidths[p[0]] = Math.Ceiling(label.DesiredSize.Width);
                string name = p[0];
                rb.Checked += delegate { ShowPage(name); };
            }
            PreviewKeyDown += delegate (object s, KeyEventArgs e)
            {
                if ((Keyboard.Modifiers & ModifierKeys.Control) == 0 || modalFrame != null) return;
                int i = e.Key - Key.D1;
                if (i < 0 || i >= PageNames.Length) return;
                GoTo(PageNames[i]);
                e.Handled = true;
            };
        }

        void GoTo(string page)
        {
            foreach (RadioButton nav in El<StackPanel>("Nav").Children) if ((string)nav.Tag == page) nav.IsChecked = true;
        }

        /// <summary>La pastille blanche glisse jusqu'à la page choisie.</summary>
        void MoveNav(string page, bool animate)
        {
            double x = 0;
            foreach (var p in PageNames)
            {
                double w = NavItem + navWidths[p];
                if (p == page)
                {
                    var pill = El<Border>("NavPill");
                    if (animate) { Motion.To(pill, Canvas.LeftProperty, x, Motion.Page); Motion.To(pill, WidthProperty, w, Motion.Page); }
                    else { Motion.Set(pill, Canvas.LeftProperty, x); Motion.Set(pill, WidthProperty, w); }
                }
                x += w;
            }
        }

        // ------------------------------------------------------------------ Sélecteurs

        /// <summary>Branche chaque sélecteur : sa pastille glisse sous le choix actif.</summary>
        void WireSegments(DependencyObject root)
        {
            foreach (var child in LogicalTreeHelper.GetChildren(root).OfType<DependencyObject>())
            {
                var b = child as Border;
                if (b != null && (b.Tag as string) == "seg") WireSegment(b);
                else WireSegments(child);
            }
        }

        void WireSegment(Border box)
        {
            var grid = (Grid)box.Child;
            var thumb = (Border)grid.Children[0];
            var panel = (Panel)grid.Children[1];
            var move = new TranslateTransform();
            thumb.RenderTransform = move;
            Action<bool> place = animate =>
            {
                var rb = panel.Children.OfType<RadioButton>().FirstOrDefault(r => r.IsChecked == true);
                if (rb == null || rb.ActualWidth <= 0) return;
                double x = rb.TranslatePoint(new Point(), grid).X;
                if (animate && panel.IsVisible) { Motion.To(move, TranslateTransform.XProperty, x, Motion.Toggle); Motion.To(thumb, WidthProperty, rb.ActualWidth, Motion.Toggle); }
                else { Motion.Set(move, TranslateTransform.XProperty, x); Motion.Set(thumb, WidthProperty, rb.ActualWidth); }
            };
            panel.SizeChanged += delegate { place(false); };
            foreach (var rb in panel.Children.OfType<RadioButton>())
            {
                rb.Checked += delegate { place(true); };
                rb.Click += delegate { Sounds.Play(Sounds.Tick); };
            }
        }

        // ------------------------------------------------------------------ Dialogues

        DispatcherFrame modalFrame;
        int modalAnswer;
        IInputElement modalFocus;

        /// <summary>Question dans la fenêtre. Renvoie le numéro du bouton choisi (0 = premier), ou -1 si on annule.</summary>
        int Ask(string title, string text, bool danger, params string[] buttons)
        {
            return Ask(title, new TextBlock { Text = text, FontSize = 14, LineHeight = 21, TextWrapping = TextWrapping.Wrap, Foreground = (Brush)Resources["SubInk"] }, danger, true, buttons);
        }

        int Ask(string title, FrameworkElement body, bool danger, bool cancel, params string[] buttons)
        {
            if (modalFrame != null || capturing && !captureModal) return -1;
            var modal = El<Grid>("Modal");
            var card = El<Border>("ModalCard");
            El<TextBlock>("ModalTitle").Text = title;
            El<ContentControl>("ModalBody").Content = body;
            var row = El<StackPanel>("ModalButtons");
            row.Children.Clear();
            modalAnswer = -1;
            if (cancel) row.Children.Add(ModalButton("Annuler", "Btn", -1));
            for (int i = buttons.Length - 1; i >= 0; i--)
                row.Children.Add(ModalButton(buttons[i], i == 0 ? (danger ? "DangerBtn" : "PrimaryBtn") : "Btn", i));
            ((Button)row.Children[row.Children.Count - 1]).IsDefault = true;

            modalFocus = Keyboard.FocusedElement;
            modal.Visibility = Visibility.Visible;
            var shell = El<Grid>("Shell");
            var blur = new BlurEffect { Radius = 0, RenderingBias = RenderingBias.Performance };
            shell.Effect = blur;
            shell.IsEnabled = false;
            Motion.To(blur, BlurEffect.RadiusProperty, 9, Motion.Dialog);
            Motion.To(modal, OpacityProperty, 1, Motion.Toggle, 0);
            var scale = El<ScaleTransform>("ModalScale");
            Motion.To(scale, ScaleTransform.ScaleXProperty, 1, Motion.Dialog, 0.965);
            Motion.To(scale, ScaleTransform.ScaleYProperty, 1, Motion.Dialog, 0.965);
            ((Button)row.Children[row.Children.Count - 1]).Focus();

            modalFrame = new DispatcherFrame();
            if (!capturing) Dispatcher.PushFrame(modalFrame);
            if (capturing) return -1;
            CloseModal();
            return modalAnswer;
        }

        void CloseModal()
        {
            modalFrame = null;
            var shell = El<Grid>("Shell");
            shell.IsEnabled = true;
            var blur = shell.Effect as BlurEffect;
            if (blur != null) Motion.To(blur, BlurEffect.RadiusProperty, 0, Motion.Toggle, null, () => { if (modalFrame == null) shell.Effect = null; });
            Motion.Hide(El<Grid>("Modal"), Motion.Toggle);
            if (modalFocus != null) modalFocus.Focus();
        }

        Button ModalButton(string text, string style, int answer)
        {
            var b = new Button { Content = text, Style = (Style)FindResource(style), Margin = new Thickness(8, 0, 0, 0) };
            b.Click += delegate { modalAnswer = answer; if (modalFrame != null) modalFrame.Continue = false; };
            return b;
        }

        void WireModal()
        {
            PreviewKeyDown += delegate (object s, KeyEventArgs e)
            {
                if (e.Key != Key.Escape || modalFrame == null) return;
                modalAnswer = -1; modalFrame.Continue = false; e.Handled = true;
            };
            El<Border>("ModalShade").MouseLeftButtonDown += delegate { if (modalFrame != null) { modalAnswer = -1; modalFrame.Continue = false; } };
            Closing += delegate { if (modalFrame != null) { modalAnswer = -1; modalFrame.Continue = false; } };
        }

        // ------------------------------------------------------------------ Menus

        static MenuItem Entry(string icon, string text, Action click, bool enabled = true)
        {
            var m = new MenuItem { Header = text, Tag = icon, IsEnabled = enabled };
            if (click != null) m.Click += delegate { click(); };
            return m;
        }

        static void OpenMenu(ContextMenu menu, UIElement anchor)
        {
            menu.PlacementTarget = anchor;
            menu.Placement = anchor == null ? PlacementMode.MousePoint : PlacementMode.Bottom;
            menu.HorizontalOffset = -14; // l'ombre fait partie du menu
            menu.IsOpen = true;
        }

        // ------------------------------------------------------------------ Notification

        DispatcherTimer toastTimer;
        Action toastAction;

        void Toast(string text, bool success = false, string action = null, Action run = null)
        {
            if (capturing && !captureModal) return;
            var t = El<Border>("Toast");
            El<TextBlock>("ToastText").Text = text;
            El<TextBlock>("ToastIcon").Text = success ? "" : "";
            var btn = El<Button>("ToastAction");
            btn.Content = action; btn.Visibility = action == null ? Visibility.Collapsed : Visibility.Visible;
            toastAction = run;
            if (t.Visibility != Visibility.Visible || t.Opacity < 0.5) Motion.In(t, Motion.Menu, -12);
            else Motion.To(t, OpacityProperty, 1, Motion.Press);
            if (success) Sounds.Play(Sounds.Success);
            if (toastTimer == null)
            {
                toastTimer = new DispatcherTimer();
                toastTimer.Tick += delegate
                {
                    if (t.IsMouseOver) return; // on laisse le temps de lire et de cliquer
                    toastTimer.Stop();
                    Motion.Hide(t, Motion.Toggle);
                };
                btn.Click += delegate
                {
                    var go = toastAction;
                    toastTimer.Stop();
                    Motion.Hide(t, Motion.Press);
                    if (go != null) go();
                };
            }
            toastTimer.Interval = TimeSpan.FromSeconds(action == null ? 2.6 : 5);
            toastTimer.Stop(); toastTimer.Start();
        }
    }
}
