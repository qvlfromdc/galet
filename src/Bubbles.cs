using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Effects;
using System.Windows.Threading;

namespace Galet
{
    /// <summary>
    /// Notifications en bulles de verre, en haut à droite de l'écran, à la place des rectangles de Windows.
    /// Les notifications sont lues dans le centre de notifications (accès à accorder une fois) ; la bannière de Windows
    /// est poussée hors de l'écran tant que les bulles sont actives, et revient d'elle-même quand on les désactive.
    /// </summary>
    static class Bubbles
    {
        delegate void WinEventProc(IntPtr hook, uint ev, IntPtr hwnd, int idObject, int idChild, uint thread, uint time);
        [DllImport("user32.dll")] static extern IntPtr SetWinEventHook(uint min, uint max, IntPtr mod, WinEventProc proc, uint pid, uint thread, uint flags);
        [DllImport("user32.dll")] static extern bool UnhookWinEvent(IntPtr hook);

        const int MaxShown = 4;
        const double BubbleW = 360, Gap = 10, Edge = 14;

        static DispatcherTimer timer;
        static bool reading, primed, asked;
        static readonly HashSet<uint> known = new HashSet<uint>();
        static readonly List<Bubble> shown = new List<Bubble>();
        static readonly Queue<NotifItem> waiting = new Queue<NotifItem>();
        static WinEventProc proc;
        static IntPtr hook, banner;
        static Native.RECT bannerHome; static bool bannerMoved;
        static uint bannerPid;

        class Bubble { public Window Win; public NotifItem Item; public DispatcherTimer Life; public double Y; public bool Closing, Hover;
            public List<NotifItem> All; public StackPanel Words; public Border Under; public Color Ink; public Grid Root; public TranslateTransform Slide; }

        public static void Start()
        {
            if (timer != null) return;
            timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(1200) };
            timer.Tick += delegate { Poll(); };
            Apply();
        }

        public static void Stop()
        {
            if (timer != null) timer.Stop();
            Unhook();
            QuietWindows.Off();
            foreach (var b in shown.ToList()) try { b.Win.Close(); } catch { }
            shown.Clear(); waiting.Clear();
        }

        public static void Apply()
        {
            if (timer == null) return;
            bool on = Shell.Cfg != null && Shell.Cfg.NotifBubbles;
            if (on) { if (!timer.IsEnabled) { primed = false; known.Clear(); timer.Start(); } }
            else { timer.Stop(); Unhook(); }
            if (!on || !Shell.Cfg.MuteWindowsNotifs) QuietWindows.Off();
        }

        static async void Poll()
        {
            if (reading) return;
            reading = true;
            try
            {
                if (!Notifs.Allowed)
                {
                    // Une seule demande : Windows affiche sa propre fenêtre d'autorisation, à toi de répondre.
                    if (asked) return;
                    asked = true;
                    await Notifs.Read();
                    if (!Notifs.Allowed) { Log.Write("Bulles de notification : accès aux notifications non accordé."); return; }
                }
                var list = await Notifs.Read();
                if (Shell.Cfg.MuteWindowsNotifs && timer.IsEnabled) QuietWindows.On(); // seulement si les bulles peuvent prendre le relais
                if (!primed)
                {
                    foreach (var n in list) known.Add(n.Id);   // ce qui était déjà là n'est pas réaffiché
                    primed = true;
                    HookBanner();
                    return;
                }
                if (FullscreenWatch.Monitor != IntPtr.Zero) { foreach (var n in list) known.Add(n.Id); return; } // jeu, film : rien
                foreach (var n in list.OrderBy(i => i.Time))
                {
                    if (!known.Add(n.Id)) continue;
                    waiting.Enqueue(n);
                }
                if (known.Count > 2000) { known.Clear(); foreach (var n in list) known.Add(n.Id); }
                Pump();
                if (banner == IntPtr.Zero || !Native.IsWindow(banner)) HookBanner();
            }
            catch (Exception ex) { Log.Write("Bulles de notification : " + ex.Message); }
            finally { reading = false; }
        }

        static void Pump()
        {
            while (waiting.Count > 0 && shown.Count(b => !b.Closing) < MaxShown) Show(waiting.Dequeue());
        }

        // ------------------------------------------------------------------ Une bulle

        static bool Dark { get { try { return DesktopIcons.IsDark(); } catch { return true; } } }

        static bool SameApp(NotifItem a, NotifItem b)
        {
            return a != null && b != null && (string.IsNullOrEmpty(a.AppId) || string.IsNullOrEmpty(b.AppId) ? a.App == b.App : a.AppId == b.AppId);
        }

        static void Show(NotifItem n)
        {
            // Même appli déjà à l'écran : la bulle montre le dernier message et compte les autres, au lieu d'empiler.
            var same = shown.FirstOrDefault(o => !o.Closing && SameApp(o.Item, n));
            if (same != null) { Join(same, n); return; }

            bool dark = Dark;
            var ink = dark ? Color.FromRgb(245, 245, 247) : Color.FromRgb(29, 29, 31);
            var icon = new Image { Width = 40, Height = 40, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 12, 0) };
            RenderOptions.SetBitmapScalingMode(icon, BitmapScalingMode.HighQuality);

            var b = new Bubble { Ink = ink, All = new List<NotifItem> { n } };
            b.Words = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            Fill(b, n);

            var row = new DockPanel();
            DockPanel.SetDock(icon, System.Windows.Controls.Dock.Left);
            row.Children.Add(icon);
            row.Children.Add(b.Words);
            Open(b, row, dark, 6, n);
            LoadIcon(b.Win, icon, n.AppId);
        }

        /// <summary>Le texte d'une bulle : titre et heure, message, puis « + 2 autres » s'il y en a.</summary>
        static void Fill(Bubble b, NotifItem n)
        {
            var words = b.Words;
            words.Children.Clear();
            var soft = new SolidColorBrush(Color.FromArgb(150, b.Ink.R, b.Ink.G, b.Ink.B));
            bool titled = !string.IsNullOrEmpty(n.Title);

            var head = new DockPanel { LastChildFill = true };
            var when = new TextBlock { Text = Ago(n.Time), FontSize = 12, Foreground = soft, Margin = new Thickness(10, 1, 0, 0) };
            DockPanel.SetDock(when, System.Windows.Controls.Dock.Right);
            head.Children.Add(when);
            head.Children.Add(new TextBlock { Text = titled ? n.Title : n.App, FontSize = 14, FontWeight = FontWeights.SemiBold, Foreground = new SolidColorBrush(b.Ink), TextTrimming = TextTrimming.CharacterEllipsis });
            words.Children.Add(head);
            if (!string.IsNullOrEmpty(n.Body))
                words.Children.Add(new TextBlock { Text = n.Body, FontSize = 13.5, LineHeight = 18, Foreground = new SolidColorBrush(Color.FromArgb(222, b.Ink.R, b.Ink.G, b.Ink.B)), TextWrapping = TextWrapping.Wrap, MaxHeight = 54, TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(0, 1, 0, 0) });
            int more = b.All.Count - 1;
            string foot = more > 0 ? (more == 1 ? "1 autre" : more + " autres") + " de " + n.App : titled && !string.Equals(n.Title, n.App, StringComparison.OrdinalIgnoreCase) ? n.App : null;
            if (!string.IsNullOrEmpty(foot))
                words.Children.Add(new TextBlock { Text = foot, FontSize = 12, Foreground = soft, TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(0, 3, 0, 0) });
        }

        static string Ago(DateTime t)
        {
            double min = (DateTime.Now - t).TotalMinutes;
            return min < 1 ? "maintenant" : min < 60 ? "il y a " + (int)min + " min" : t.ToString("HH:mm");
        }

        static void Join(Bubble b, NotifItem n)
        {
            b.All.Add(n);
            b.Item = n;
            Fill(b, n);
            b.Under.Visibility = Visibility.Visible;
            var words = b.Words;
            words.BeginAnimation(UIElement.OpacityProperty, new DoubleAnimation(.15, 1, TimeSpan.FromMilliseconds(260)));
            b.Life.Stop();
            if (!b.Hover) b.Life.Start();
            UiSound.Play("notify");
        }

        /// <summary>Icône de l'appli, chargée à part (COM du shell).</summary>
        static void LoadIcon(Window win, Image icon, string appId)
        {
            if (string.IsNullOrEmpty(appId)) { icon.Visibility = Visibility.Collapsed; return; }
            var ui = win.Dispatcher;
            var t = new Thread(delegate ()
            {
                ImageSource img = null;
                try { img = StartApps.LoadIcon(appId, 96); } catch { }
                ui.BeginInvoke(new Action(delegate { if (img != null) icon.Source = img; else icon.Visibility = Visibility.Collapsed; }));
            });
            t.IsBackground = true; t.SetApartmentState(ApartmentState.STA); t.Start();
        }

        /// <summary>Clic : l'appli passe devant (ou s'ouvre), et ses notifications sont considérées comme lues.</summary>
        static void OpenApp(Bubble b)
        {
            var n = b.Item;
            foreach (var i in b.All) Notifs.Remove(i.Id);
            GoTo(n);
        }

        /// <summary>Amène l'appli d'une notification au premier plan, ou la lance.</summary>
        public static void GoTo(NotifItem n)
        {
            try
            {
                var w = WindowTracker.GetWindows().FirstOrDefault(o => string.Equals(WindowTracker.FriendlyName(o.ExePath, o.Title), n.App, StringComparison.OrdinalIgnoreCase));
                if (w != null) { WindowTracker.Activate(w.Handle); return; }
            }
            catch (Exception ex) { Log.Write("Ouverture depuis une notification : " + ex.Message); }
            if (!string.IsNullOrEmpty(n.AppId)) StartApps.Launch(new StartApp { Name = n.App, Id = n.AppId });
        }

        static Bubble Open(UIElement content, bool dark, double seconds, NotifItem n)
        {
            return Open(new Bubble(), content, dark, seconds, n);
        }

        /// <summary>Ouvre une bulle autour d'un contenu quelconque, sous celles qui sont déjà là.</summary>
        static Bubble Open(Bubble b, UIElement content, bool dark, double seconds, NotifItem n)
        {
            var radius = new CornerRadius(20);
            var top = dark ? Color.FromArgb(240, 50, 50, 54) : Color.FromArgb(244, 253, 253, 254);
            var bottom = dark ? Color.FromArgb(240, 38, 38, 42) : Color.FromArgb(244, 244, 244, 247);
            var line = new SolidColorBrush(dark ? Color.FromArgb(40, 255, 255, 255) : Color.FromArgb(24, 0, 0, 0));

            // L'ombre est à part et gardée en image : la carte peut glisser sans être recalculée à chaque pas.
            var shade = new Border
            {
                CornerRadius = radius, Background = new SolidColorBrush(Color.FromArgb(255, bottom.R, bottom.G, bottom.B)), Margin = new Thickness(1), IsHitTestVisible = false,
                Effect = new DropShadowEffect { BlurRadius = 24, ShadowDepth = 6, Direction = 270, Opacity = dark ? .42 : .22 }, CacheMode = new BitmapCache()
            };
            // Le bord d'une seconde carte qui dépasse dessous, quand l'appli a plusieurs messages.
            b.Under = new Border
            {
                CornerRadius = radius, Margin = new Thickness(14, 20, 14, -6), Background = new SolidColorBrush(Color.FromArgb(200, bottom.R, bottom.G, bottom.B)),
                BorderBrush = line, BorderThickness = new Thickness(1), Visibility = Visibility.Collapsed, IsHitTestVisible = false
            };
            var card = new Border
            {
                Padding = new Thickness(14, 13, 16, 14), CornerRadius = radius, Background = new LinearGradientBrush(top, bottom, 90),
                BorderBrush = line, BorderThickness = new Thickness(1), Child = content, Cursor = System.Windows.Input.Cursors.Hand
            };
            var cross = new Border
            {
                Width = 22, Height = 22, CornerRadius = new CornerRadius(11), Margin = new Thickness(-7, -7, 0, 0), HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top,
                Background = new SolidColorBrush(dark ? Color.FromRgb(92, 92, 98) : Color.FromRgb(255, 255, 255)), BorderBrush = line, BorderThickness = new Thickness(1),
                Opacity = 0, IsHitTestVisible = false, Cursor = System.Windows.Input.Cursors.Hand,
                Child = new System.Windows.Shapes.Path
                {
                    Data = Geometry.Parse("M0,0 L7,7 M7,0 L0,7"), Stroke = new SolidColorBrush(dark ? Colors.White : Color.FromRgb(70, 70, 76)), StrokeThickness = 1.6,
                    StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center
                }
            };
            var slide = new TranslateTransform(BubbleW, 0);
            var root = new Grid { Width = BubbleW, Margin = new Thickness(18, 10, 18, 18), RenderTransform = slide, Opacity = 0 };
            root.Children.Add(b.Under); root.Children.Add(shade); root.Children.Add(card); root.Children.Add(cross);
            TextOptions.SetTextFormattingMode(root, TextFormattingMode.Display);

            var win = new Window
            {
                WindowStyle = WindowStyle.None, AllowsTransparency = true, Background = Brushes.Transparent, ResizeMode = ResizeMode.NoResize,
                ShowInTaskbar = false, Topmost = true, ShowActivated = false, Focusable = false, SizeToContent = SizeToContent.WidthAndHeight,
                Content = root, FontFamily = new FontFamily("Segoe UI Variable Text, Segoe UI"), Title = "Galet — notification", Left = -30000, Top = -30000
            };
            b.Win = win; b.Item = n; b.Root = root; b.Slide = slide;
            win.SourceInitialized += delegate
            {
                var h = new WindowInteropHelper(win).Handle;
                Native.SetWindowLong(h, -20, Native.GetWindowLong(h, -20) | 0x80 /*TOOLWINDOW*/ | 0x08000000 /*NOACTIVATE*/);
            };
            win.Loaded += delegate
            {
                var wa = SystemParameters.WorkArea;
                win.Left = wa.Right - win.ActualWidth - Edge + 18;
                b.Y = wa.Top + Edge - 10 + shown.Where(o => o != b && !o.Closing).Sum(o => o.Win.ActualHeight - 28 + Gap);
                win.Top = b.Y;
                slide.BeginAnimation(TranslateTransform.XProperty, new DoubleAnimation(120, 0, TimeSpan.FromMilliseconds(460)) { EasingFunction = new BackEase { Amplitude = .22, EasingMode = EasingMode.EaseOut } });
                root.BeginAnimation(UIElement.OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(220)));
            };
            win.SizeChanged += delegate { if (win.IsLoaded && !b.Closing) Restack(); };

            b.Life = new DispatcherTimer { Interval = TimeSpan.FromSeconds(seconds) };
            b.Life.Tick += delegate { Dismiss(b); };
            root.MouseEnter += delegate
            {
                b.Hover = true; b.Life.Stop();
                cross.IsHitTestVisible = true;
                cross.BeginAnimation(UIElement.OpacityProperty, new DoubleAnimation(1, TimeSpan.FromMilliseconds(120)));
            };
            root.MouseLeave += delegate
            {
                b.Hover = false; if (!b.Closing) b.Life.Start();
                cross.IsHitTestVisible = false;
                cross.BeginAnimation(UIElement.OpacityProperty, new DoubleAnimation(0, TimeSpan.FromMilliseconds(120)));
            };
            cross.MouseLeftButtonUp += delegate (object s, System.Windows.Input.MouseButtonEventArgs e)
            {
                e.Handled = true;
                if (b.Closing) return;
                if (b.All != null) foreach (var i in b.All) Notifs.Remove(i.Id);
                Dismiss(b);
            };

            // Glisser vers la droite pour ranger, simple clic pour ouvrir l'appli.
            double from = 0; bool down = false, moved = false;
            card.MouseLeftButtonDown += delegate (object s, System.Windows.Input.MouseButtonEventArgs e)
            {
                if (b.Closing) return;
                down = true; moved = false; from = e.GetPosition(win).X;
                card.CaptureMouse();
            };
            card.MouseMove += delegate (object s, System.Windows.Input.MouseEventArgs e)
            {
                if (!down || b.Closing) return;
                double x = e.GetPosition(win).X - from;
                if (!moved && Math.Abs(x) < 6) return;
                moved = true;
                slide.BeginAnimation(TranslateTransform.XProperty, null);
                slide.X = x > 0 ? x : x / 6;       // vers la gauche, ça résiste
            };
            card.LostMouseCapture += delegate { if (down && moved && !b.Closing) Drop(b); down = false; };
            card.MouseLeftButtonUp += delegate
            {
                if (!down) return;
                bool drag = moved;
                if (!drag) down = false;
                card.ReleaseMouseCapture();        // après un glissement, la suite se fait dans LostMouseCapture
                if (drag || b.Closing) return;
                if (b.All != null) OpenApp(b);
                Dismiss(b);
            };

            shown.Add(b);
            win.Show();
            b.Life.Start();
            UiSound.Play("notify");
            return b;
        }

        /// <summary>Lâchée assez loin, la bulle part ; sinon elle revient en place.</summary>
        static void Drop(Bubble b)
        {
            if (b.Slide.X > 80) { Dismiss(b); return; }
            b.Slide.BeginAnimation(TranslateTransform.XProperty, new DoubleAnimation(b.Slide.X, 0, TimeSpan.FromMilliseconds(320)) { EasingFunction = new BackEase { Amplitude = .3, EasingMode = EasingMode.EaseOut } });
        }

        /// <summary>Une question avec une image et des boutons. Chaque bouton ferme la bulle puis fait son travail.</summary>
        public static void Ask(string title, string text, ImageSource picture, double seconds, params KeyValuePair<string, Action>[] buttons)
        {
            bool dark = true;
            Color accent = Color.FromRgb(235, 235, 235);
            try { dark = Dark; accent = Accent.Get(Shell.Cfg.AccentColor, dark); } catch { }
            var ink = dark ? Color.FromRgb(244, 244, 248) : Color.FromRgb(26, 26, 32);
            double lum = (accent.R * .299 + accent.G * .587 + accent.B * .114) / 255;

            var body = new StackPanel();
            if (picture != null)
                body.Children.Add(new Border
                {
                    Height = 176, CornerRadius = new CornerRadius(11), Margin = new Thickness(-2, 0, -4, 11),
                    Background = new ImageBrush(picture) { Stretch = Stretch.UniformToFill }
                });
            body.Children.Add(new TextBlock { Text = title, FontSize = 15, FontWeight = FontWeights.SemiBold, Foreground = new SolidColorBrush(ink) });
            body.Children.Add(new TextBlock { Text = text, FontSize = 13, Foreground = new SolidColorBrush(Color.FromArgb(190, ink.R, ink.G, ink.B)), TextWrapping = TextWrapping.Wrap, MaxHeight = 54, TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(0, 2, 0, 12) });
            var bar = new StackPanel { Orientation = Orientation.Horizontal };
            body.Children.Add(bar);

            Bubble b = null;
            for (int i = 0; i < buttons.Length; i++)
            {
                var go = buttons[i];
                bool main = i == 0;
                var face = new Border
                {
                    CornerRadius = new CornerRadius(9), Padding = new Thickness(14, 7, 14, 8),
                    Background = new SolidColorBrush(main ? accent : Color.FromArgb(30, ink.R, ink.G, ink.B)),
                    Child = new TextBlock { Text = go.Key, FontSize = 13, FontWeight = FontWeights.SemiBold, Foreground = new SolidColorBrush(!main ? ink : lum > .5 ? Color.FromRgb(24, 12, 18) : Colors.White) }
                };
                var template = new ControlTemplate(typeof(Button)) { VisualTree = new FrameworkElementFactory(typeof(ContentPresenter)) };
                var button = new Button { Content = face, Template = template, Margin = new Thickness(0, 0, 8, 0), Cursor = System.Windows.Input.Cursors.Hand, Focusable = false };
                System.Windows.Automation.AutomationProperties.SetName(button, go.Key);
                button.MouseEnter += delegate { face.Opacity = .85; };
                button.MouseLeave += delegate { face.Opacity = 1; };
                button.Click += delegate { if (b != null && b.Closing) return; Dismiss(b); if (go.Value != null) go.Value(); };
                bar.Children.Add(button);
            }
            b = Open(body, dark, seconds, null);
        }

        static void Dismiss(Bubble b)
        {
            if (b.Closing) return;
            b.Closing = true;
            b.Life.Stop();
            var fade = new DoubleAnimation(0, TimeSpan.FromMilliseconds(220));
            fade.Completed += delegate
            {
                try { b.Win.Close(); } catch { }
                shown.Remove(b);
                Restack();
                Pump();
            };
            b.Slide.BeginAnimation(TranslateTransform.XProperty, new DoubleAnimation(b.Slide.X, Math.Max(b.Slide.X, 0) + 140, TimeSpan.FromMilliseconds(220)) { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseIn } });
            b.Root.BeginAnimation(UIElement.OpacityProperty, fade);
        }

        /// <summary>Une bulle est partie : celles du dessous remontent en douceur.</summary>
        static void Restack()
        {
            double y = SystemParameters.WorkArea.Top + Edge - 10;
            foreach (var b in shown.Where(o => !o.Closing))
            {
                if (Math.Abs(b.Y - y) > 0.5)
                {
                    b.Win.BeginAnimation(Window.TopProperty, new DoubleAnimation(b.Win.Top, y, TimeSpan.FromMilliseconds(280)) { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } });
                    b.Y = y;
                }
                y += b.Win.ActualHeight - 28 + Gap;
            }
        }

        // ------------------------------------------------------------------ Bannière de Windows

        /// <summary>Repère la fenêtre où Windows affiche ses bannières et la pousse hors de l'écran dès qu'elle bouge.</summary>
        static void HookBanner()
        {
            try
            {
                Unhook();
                IntPtr found = IntPtr.Zero; uint pid = 0;
                Native.EnumWindows(delegate (IntPtr h, IntPtr l)
                {
                    var cls = new StringBuilder(64);
                    Native.GetClassName(h, cls, cls.Capacity);
                    if (cls.ToString() != "Windows.UI.Core.CoreWindow") return true;
                    var title = new StringBuilder(128);
                    Native.GetWindowText(h, title, title.Capacity);
                    string t = title.ToString();
                    if (t.IndexOf("notification", StringComparison.OrdinalIgnoreCase) < 0 || t.IndexOf("centre", StringComparison.OrdinalIgnoreCase) >= 0 || t.IndexOf("center", StringComparison.OrdinalIgnoreCase) >= 0) return true;
                    uint p; Native.GetWindowThreadProcessId(h, out p);
                    string path = WindowTracker.ProcessPath(p) ?? "";
                    if (!path.EndsWith("ShellExperienceHost.exe", StringComparison.OrdinalIgnoreCase)) return true;
                    found = h; pid = p;
                    return false;
                }, IntPtr.Zero);
                if (found == IntPtr.Zero) return;
                banner = found; bannerPid = pid;
                proc = OnBannerEvent;
                hook = SetWinEventHook(0x8002 /*SHOW*/, 0x800B /*LOCATIONCHANGE*/, IntPtr.Zero, proc, pid, 0, 0);
                PushAway();
            }
            catch (Exception ex) { Log.Write("Bannière Windows : " + ex.Message); }
        }

        static void OnBannerEvent(IntPtr hk, uint ev, IntPtr hwnd, int idObject, int idChild, uint thread, uint time)
        {
            if (hwnd == banner && idObject == 0 && (ev == 0x8002 || ev == 0x800B)) PushAway();
        }

        static void PushAway()
        {
            try
            {
                Native.RECT r;
                if (banner == IntPtr.Zero || !Native.GetWindowRect(banner, out r)) return;
                if (r.left <= -20000) return; // déjà dehors
                if (!bannerMoved) { bannerHome = r; bannerMoved = true; }
                Native.SetWindowPos(banner, IntPtr.Zero, -30000, -30000, 0, 0, 0x0001 /*NOSIZE*/ | 0x0004 /*NOZORDER*/ | 0x0010 /*NOACTIVATE*/);
            }
            catch { }
        }

        static void Unhook()
        {
            if (hook != IntPtr.Zero) { UnhookWinEvent(hook); hook = IntPtr.Zero; }
            // La bannière de Windows retrouve sa place.
            try
            {
                if (bannerMoved && banner != IntPtr.Zero && Native.IsWindow(banner))
                    Native.SetWindowPos(banner, IntPtr.Zero, bannerHome.left, bannerHome.top, 0, 0, 0x0001 /*NOSIZE*/ | 0x0004 /*NOZORDER*/ | 0x0010 /*NOACTIVATE*/);
            }
            catch { }
            bannerMoved = false;
            banner = IntPtr.Zero;
        }
    }
}
