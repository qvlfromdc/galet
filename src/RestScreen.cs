using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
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
    /// <summary>La météo du moment, notée par le widget météo quand il est affiché (vide sinon).</summary>
    static class WeatherNow { public static string Text = ""; }

    /// <summary>
    /// Écran de repos : après quelques minutes sans toucher au PC, le fond d'écran passe en plein écran avec une grande
    /// horloge fine, la date et la météo. Bouger la souris ou appuyer sur une touche le referme.
    /// Ce n'est pas l'écran de verrouillage de Windows (Win + L), que seul Windows peut afficher ; en option, Galet
    /// lui donne la même image que le fond d'écran pour que les deux se ressemblent.
    /// </summary>
    static class RestScreen
    {
        [StructLayout(LayoutKind.Sequential)] struct LASTINPUTINFO { public uint cbSize, dwTime; }
        [DllImport("user32.dll")] static extern bool GetLastInputInfo(ref LASTINPUTINFO info);
        [DllImport("powrprof.dll")] static extern uint CallNtPowerInformation(int level, IntPtr inBuf, uint inLen, out uint state, uint outLen);

        static DispatcherTimer timer, clock;
        static readonly List<Window> windows = new List<Window>();
        static TextBlock time, date, weather;
        static Native.POINT shownAt;
        static DateTime shownTime;
        static bool closing;
        static IntPtr before;   // fenêtre active avant l'écran de repos : elle reprend la main ensuite
        static readonly CultureInfo Fr = CultureInfo.GetCultureInfo("fr-FR");

        public static bool IsOpen { get { return windows.Count > 0; } }

        public static void Start()
        {
            if (timer != null) return;
            timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(5) };
            timer.Tick += delegate { Check(); };
            timer.Start();
            SyncLockImage();
        }

        public static void Stop()
        {
            if (timer != null) { timer.Stop(); timer = null; }
            Close(true);
        }

        static double IdleSeconds()
        {
            var i = new LASTINPUTINFO { cbSize = (uint)Marshal.SizeOf(typeof(LASTINPUTINFO)) };
            if (!GetLastInputInfo(ref i)) return 0;
            return unchecked((uint)Environment.TickCount - i.dwTime) / 1000.0;
        }

        /// <summary>Une appli demande-t-elle de garder l'écran allumé ? (film, visio, présentation)</summary>
        static bool DisplayRequired()
        {
            try
            {
                uint state;
                if (CallNtPowerInformation(16 /*SystemExecutionState*/, IntPtr.Zero, 0, out state, 4) != 0) return false;
                return (state & 0x2 /*ES_DISPLAY_REQUIRED*/) != 0;
            }
            catch { return false; }
        }

        static void Check()
        {
            try
            {
                var cfg = Shell.Cfg;
                if (cfg == null || !cfg.RestScreen || IsOpen) return;
                int minutes = cfg.RestMinutes < 1 ? 5 : cfg.RestMinutes;
                if (IdleSeconds() < minutes * 60) return;
                if (FullscreenWatch.Monitor != IntPtr.Zero || DisplayRequired()) return;
                Show();
            }
            catch (Exception ex) { Log.Write("Écran de repos : " + ex.Message); }
        }

        public static void Show()
        {
            if (IsOpen) return;
            closing = false;
            ImageSource wall = null;
            try
            {
                string file = LiveWallpaper.GetWindowsWallpaper();
                if (!string.IsNullOrEmpty(file) && File.Exists(file))
                {
                    var bi = new BitmapImage();
                    bi.BeginInit(); bi.CacheOption = BitmapCacheOption.OnLoad; bi.UriSource = new Uri(file); bi.EndInit();
                    bi.Freeze();
                    wall = bi;
                }
            }
            catch { }

            before = Native.GetForegroundWindow();
            Native.GetCursorPos(out shownAt);
            shownTime = DateTime.Now;
            bool first = true;
            foreach (var m in Monitors.All())
            {
                var w = Build(wall, first, Shell.Live.CropFor(m));
                var rect = m;
                w.SourceInitialized += delegate
                {
                    var h = new WindowInteropHelper(w).Handle;
                    Native.SetWindowLong(h, -20, Native.GetWindowLong(h, -20) | 0x80 /*TOOLWINDOW*/);
                };
                windows.Add(w);
                w.Show();
                // Après l'affichage : la fenêtre couvre exactement cet écran (en pixels).
                Native.SetWindowPos(new WindowInteropHelper(w).Handle, new IntPtr(-1) /*TOPMOST*/, rect.left, rect.top, rect.right - rect.left, rect.bottom - rect.top, 0x0010 /*NOACTIVATE*/);
                ((UIElement)w.Content).BeginAnimation(UIElement.OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(900)));
                first = false;
            }
            if (windows.Count > 0) windows[0].Activate();
            Tick();
            clock = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(400) };
            clock.Tick += delegate { Tick(); };
            clock.Start();
        }

        static Window Build(ImageSource wall, bool main, WallCrop crop)
        {
            var root = new Grid { Background = Brushes.Black, ClipToBounds = true, Opacity = 0 };
            if (wall != null)
            {
                var zoom = new ScaleTransform(1, 1);
                var img = new Image { Source = wall, Stretch = Stretch.Fill };
                RenderOptions.SetBitmapScalingMode(img, BitmapScalingMode.HighQuality);
                Action place;
                var framed = WallCrop.Host(img, delegate { return wall.Width / wall.Height; }, delegate { return crop; }, out place);
                framed.RenderTransformOrigin = new Point(0.5, 0.5);
                framed.RenderTransform = zoom;
                root.Children.Add(framed);
                // Le fond respire : un zoom très lent, aller et retour.
                var breathe = new DoubleAnimation(1, 1.08, TimeSpan.FromSeconds(45)) { AutoReverse = true, RepeatBehavior = RepeatBehavior.Forever, EasingFunction = new SineEase { EasingMode = EasingMode.EaseInOut } };
                zoom.BeginAnimation(ScaleTransform.ScaleXProperty, breathe);
                zoom.BeginAnimation(ScaleTransform.ScaleYProperty, breathe);
            }
            root.Children.Add(new Border
            {
                Background = new LinearGradientBrush(Color.FromArgb(120, 0, 0, 0), Color.FromArgb(60, 0, 0, 0), 90)
            });
            if (main)
            {
                var shadow = new DropShadowEffect { BlurRadius = 30, ShadowDepth = 0, Opacity = .45, Color = Colors.Black };
                var stack = new StackPanel { HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, 110, 0, 0), Effect = shadow };
                date = new TextBlock { FontSize = 26, FontWeight = FontWeights.Medium, Foreground = new SolidColorBrush(Color.FromArgb(235, 255, 255, 255)), HorizontalAlignment = HorizontalAlignment.Center };
                time = new TextBlock { FontFamily = new FontFamily("Segoe UI Variable Display, Segoe UI"), FontSize = 190, FontWeight = FontWeights.Light, Foreground = Brushes.White, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, -22, 0, -10) };
                weather = new TextBlock { FontSize = 21, Foreground = new SolidColorBrush(Color.FromArgb(215, 255, 255, 255)), HorizontalAlignment = HorizontalAlignment.Center };
                stack.Children.Add(date);
                stack.Children.Add(time);
                stack.Children.Add(weather);
                root.Children.Add(stack);
            }
            var w = new Window
            {
                WindowStyle = WindowStyle.None, ResizeMode = ResizeMode.NoResize, ShowInTaskbar = false, Topmost = true, Background = Brushes.Black,
                Content = root, Title = "Galet — repos", Cursor = Cursors.None,
                FontFamily = new FontFamily("Segoe UI Variable Text, Segoe UI"), Left = -30000, Top = -30000, Width = 100, Height = 100
            };
            w.KeyDown += delegate { Close(false); };
            w.MouseDown += delegate { Close(false); };
            return w;
        }

        static void Tick()
        {
            if (!IsOpen) return;
            var now = DateTime.Now;
            if (time != null)
            {
                time.Text = now.ToString("HH:mm");
                string d = now.ToString("dddd d MMMM", Fr);
                date.Text = char.ToUpper(d[0], Fr) + d.Substring(1);
                weather.Text = WeatherNow.Text ?? "";
            }
            // Souris bougée (au-delà d'un frôlement) : on referme. Une demi-seconde de grâce à l'ouverture.
            if ((now - shownTime).TotalMilliseconds < 600) return;
            Native.POINT p; Native.GetCursorPos(out p);
            if (Math.Abs(p.x - shownAt.x) > 12 || Math.Abs(p.y - shownAt.y) > 12 || IdleSeconds() < 0.35) Close(false);
        }

        public static void Close(bool now)
        {
            if (!IsOpen || (closing && !now)) return;
            closing = true;
            if (clock != null) { clock.Stop(); clock = null; }
            var list = new List<Window>(windows);
            windows.Clear();
            time = date = weather = null;
            foreach (var w in list)
            {
                try { w.Close(); } catch { }
            }
            try { if (before != IntPtr.Zero && Native.IsWindow(before)) Native.SetForegroundWindow(before); } catch { }
            before = IntPtr.Zero;
        }

        // ------------------------------------------------------------------ Image de l'écran de verrouillage Windows

        /// <summary>Si l'option est activée, l'écran de verrouillage de Windows reçoit la même image que le fond d'écran.</summary>
        public static void SyncLockImage()
        {
            try
            {
                if (Shell.Cfg == null || !Shell.Cfg.LockScreenSync) return;
                string file = LiveWallpaper.GetWindowsWallpaper();
                if (string.IsNullOrEmpty(file) || !File.Exists(file) || file == lastLock) return;
                lastLock = file;
                SetLock(file);
            }
            catch (Exception ex) { Log.Write("Image de verrouillage : " + ex.Message); }
        }
        static string lastLock;

#if WINRT
        static async void SetLock(string file)
        {
            try
            {
                var sf = await Windows.Storage.StorageFile.GetFileFromPathAsync(file);
                await Windows.System.UserProfile.LockScreen.SetImageFileAsync(sf);
                Log.Write("Écran de verrouillage : même image que le fond d'écran.");
            }
            catch (Exception ex) { Log.Write("Image de verrouillage : " + ex.Message); }
        }
#else
        static void SetLock(string file) { }
#endif
    }
}
