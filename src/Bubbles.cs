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

        class Bubble { public Window Win; public NotifItem Item; public DispatcherTimer Life; public double Y; public bool Closing; }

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

        static void Show(NotifItem n)
        {
            bool dark = true;
            try { dark = (Shell.Cfg.Theme ?? "auto") != "light"; } catch { }
            var ink = dark ? Color.FromRgb(244, 244, 248) : Color.FromRgb(26, 26, 32);
            var sub = Color.FromArgb(170, ink.R, ink.G, ink.B);

            var icon = new Image { Width = 34, Height = 34, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, 2, 12, 0) };
            RenderOptions.SetBitmapScalingMode(icon, BitmapScalingMode.HighQuality);
            var text = new StackPanel();
            var head = new DockPanel { LastChildFill = true };
            var when = new TextBlock { Text = "maintenant", FontSize = 11.5, Foreground = new SolidColorBrush(sub), Margin = new Thickness(8, 0, 0, 0) };
            DockPanel.SetDock(when, System.Windows.Controls.Dock.Right);
            head.Children.Add(when);
            head.Children.Add(new TextBlock { Text = (n.App ?? "").ToUpperInvariant(), FontSize = 11, FontWeight = FontWeights.SemiBold, Foreground = new SolidColorBrush(sub), TextTrimming = TextTrimming.CharacterEllipsis });
            text.Children.Add(head);
            if (!string.IsNullOrEmpty(n.Title))
                text.Children.Add(new TextBlock { Text = n.Title, FontSize = 14, FontWeight = FontWeights.SemiBold, Foreground = new SolidColorBrush(ink), TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(0, 3, 0, 0) });
            if (!string.IsNullOrEmpty(n.Body))
                text.Children.Add(new TextBlock { Text = n.Body, FontSize = 13, Foreground = new SolidColorBrush(Color.FromArgb(215, ink.R, ink.G, ink.B)), TextWrapping = TextWrapping.Wrap, MaxHeight = 54, TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(0, 2, 0, 0) });

            var row = new DockPanel();
            DockPanel.SetDock(icon, System.Windows.Controls.Dock.Left);
            row.Children.Add(icon);
            row.Children.Add(text);
            var win = Open(row, dark, 5.5, n).Win;
            // Icône de l'appli, chargée à part (COM du shell).
            if (!string.IsNullOrEmpty(n.AppId))
            {
                var ui = win.Dispatcher;
                var t = new Thread(delegate ()
                {
                    try
                    {
                        var img = StartApps.LoadIcon(n.AppId, 96);
                        if (img != null) ui.BeginInvoke(new Action(delegate { icon.Source = img; }));
                    }
                    catch { }
                });
                t.IsBackground = true; t.SetApartmentState(ApartmentState.STA); t.Start();
            }
        }

        /// <summary>Ouvre une bulle autour d'un contenu quelconque, sous celles qui sont déjà là.</summary>
        static Bubble Open(UIElement content, bool dark, double seconds, NotifItem n)
        {
            var slide = new TranslateTransform(60, 0);
            var card = new Border
            {
                Width = BubbleW, Margin = new Thickness(18, 10, 18, 18), Padding = new Thickness(14, 12, 16, 14), CornerRadius = new CornerRadius(18),
                Background = new LinearGradientBrush(
                    dark ? Color.FromArgb(226, 46, 48, 60) : Color.FromArgb(232, 252, 252, 255),
                    dark ? Color.FromArgb(226, 30, 31, 40) : Color.FromArgb(232, 240, 241, 246), 90),
                BorderBrush = new SolidColorBrush(dark ? Color.FromArgb(52, 255, 255, 255) : Color.FromArgb(30, 0, 0, 0)), BorderThickness = new Thickness(1),
                Effect = new DropShadowEffect { BlurRadius = 22, ShadowDepth = 5, Direction = 270, Opacity = .32 },
                Child = content, RenderTransform = slide, Opacity = 0, Cursor = System.Windows.Input.Cursors.Hand
            };
            TextOptions.SetTextFormattingMode(card, TextFormattingMode.Display);

            var win = new Window
            {
                WindowStyle = WindowStyle.None, AllowsTransparency = true, Background = Brushes.Transparent, ResizeMode = ResizeMode.NoResize,
                ShowInTaskbar = false, Topmost = true, ShowActivated = false, Focusable = false, SizeToContent = SizeToContent.WidthAndHeight,
                Content = card, FontFamily = new FontFamily("Segoe UI Variable Text, Segoe UI"), Title = "Galet — notification", Left = -30000, Top = -30000
            };
            var b = new Bubble { Win = win, Item = n };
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
                var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
                slide.BeginAnimation(TranslateTransform.XProperty, new DoubleAnimation(60, 0, TimeSpan.FromMilliseconds(260)) { EasingFunction = ease });
                card.BeginAnimation(UIElement.OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(200)));
            };
            b.Life = new DispatcherTimer { Interval = TimeSpan.FromSeconds(seconds) };
            b.Life.Tick += delegate { Dismiss(b); };
            card.MouseEnter += delegate { b.Life.Stop(); };
            card.MouseLeave += delegate { if (!b.Closing) b.Life.Start(); };
            card.MouseLeftButtonUp += delegate { Dismiss(b); };
            shown.Add(b);
            win.Show();
            b.Life.Start();
            UiSound.Play("notify");
            return b;
        }

        /// <summary>Une question avec une image et des boutons. Chaque bouton ferme la bulle puis fait son travail.</summary>
        public static void Ask(string title, string text, ImageSource picture, double seconds, params KeyValuePair<string, Action>[] buttons)
        {
            bool dark = true;
            Color accent = Color.FromRgb(235, 235, 235);
            try { dark = (Shell.Cfg.Theme ?? "auto") != "light"; accent = Accent.Get(Shell.Cfg.AccentColor, dark); } catch { }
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
            var card = (Border)b.Win.Content;
            var fade = new DoubleAnimation(0, TimeSpan.FromMilliseconds(180));
            fade.Completed += delegate
            {
                try { b.Win.Close(); } catch { }
                shown.Remove(b);
                Restack();
                Pump();
            };
            ((TranslateTransform)card.RenderTransform).BeginAnimation(TranslateTransform.XProperty, new DoubleAnimation(40, TimeSpan.FromMilliseconds(180)));
            card.BeginAnimation(UIElement.OpacityProperty, fade);
        }

        /// <summary>Une bulle est partie : celles du dessous remontent en douceur.</summary>
        static void Restack()
        {
            double y = SystemParameters.WorkArea.Top + Edge - 10;
            foreach (var b in shown.Where(o => !o.Closing))
            {
                if (Math.Abs(b.Y - y) > 0.5)
                {
                    b.Win.BeginAnimation(Window.TopProperty, new DoubleAnimation(b.Win.Top, y, TimeSpan.FromMilliseconds(200)) { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } });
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
