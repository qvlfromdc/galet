using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Effects;
using System.Windows.Threading;

namespace Galet
{
    // ================================================================== Son de Windows (WASAPI)

    [ComImport, Guid("BCDE0395-E52F-467C-8E3D-C4579291692E")] class MMDeviceEnumeratorCom { }

    [ComImport, Guid("A95664D2-9614-4F35-A746-DE8DB63617E6"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IMMDeviceEnumerator
    {
        void EnumAudioEndpoints(int dataFlow, int stateMask, out IntPtr devices);
        void GetDefaultAudioEndpoint(int dataFlow, int role, out IMMDevice device);
    }

    [ComImport, Guid("D666063F-1587-4E43-81F1-B948E807363F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IMMDevice
    {
        void Activate(ref Guid iid, int clsCtx, IntPtr activationParams, [MarshalAs(UnmanagedType.IUnknown)] out object iface);
    }

    [ComImport, Guid("77AA99A0-1BD6-484F-8BC7-2C654C9A9B6F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IAudioSessionManager2
    {
        void GetAudioSessionControl(IntPtr sessionGuid, int flags, out IntPtr control);
        void GetSimpleAudioVolume(IntPtr sessionGuid, int flags, out IntPtr volume);
        void GetSessionEnumerator(out IAudioSessionEnumerator sessions);
    }

    [ComImport, Guid("E2F5BB11-0570-40CA-ACDD-3AA01277DEE8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IAudioSessionEnumerator
    {
        void GetCount(out int count);
        void GetSession(int index, out IAudioSessionControl2 session);
    }

    [ComImport, Guid("BFB7FF88-7239-4FC9-8FA2-07C950BE9C6D"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IAudioSessionControl2
    {
        void GetState(out int state);
        void GetDisplayName([MarshalAs(UnmanagedType.LPWStr)] out string name);
        void _SetDisplayName();
        void GetIconPath([MarshalAs(UnmanagedType.LPWStr)] out string path);
        void _SetIconPath();
        void _GetGroupingParam();
        void _SetGroupingParam();
        void _RegisterAudioSessionNotification();
        void _UnregisterAudioSessionNotification();
        void GetSessionIdentifier([MarshalAs(UnmanagedType.LPWStr)] out string id);
        void GetSessionInstanceIdentifier([MarshalAs(UnmanagedType.LPWStr)] out string id);
        void GetProcessId(out uint pid);
        [PreserveSig] int IsSystemSoundsSession();
    }

    [ComImport, Guid("87CE5498-68D6-44E5-9215-6DA47EF883D8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface ISimpleAudioVolume
    {
        void SetMasterVolume(float level, ref Guid context);
        void GetMasterVolume(out float level);
        void SetMute([MarshalAs(UnmanagedType.Bool)] bool mute, ref Guid context);
        void GetMute([MarshalAs(UnmanagedType.Bool)] out bool mute);
    }

    [ComImport, Guid("C02216F6-8C67-4B5B-9D00-D008E73E0064"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IAudioMeterInformation
    {
        void GetPeakValue(out float peak);
    }

    [ComImport, Guid("5CDF2C82-841E-4546-9722-0CF74078229A"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IAudioEndpointVolume
    {
        void _RegisterControlChangeNotify();
        void _UnregisterControlChangeNotify();
        void GetChannelCount(out uint count);
        void SetMasterVolumeLevel(float db, ref Guid context);
        void SetMasterVolumeLevelScalar(float level, ref Guid context);
        void GetMasterVolumeLevel(out float db);
        void GetMasterVolumeLevelScalar(out float level);
        void _SetChannelVolumeLevel();
        void _SetChannelVolumeLevelScalar();
        void _GetChannelVolumeLevel();
        void _GetChannelVolumeLevelScalar();
        void SetMute([MarshalAs(UnmanagedType.Bool)] bool mute, ref Guid context);
        void GetMute([MarshalAs(UnmanagedType.Bool)] out bool mute);
    }

    /// <summary>Une appli qui joue du son (toutes ses sessions audio regroupées).</summary>
    class AudioApp
    {
        public string Key, Name, Path;
        public bool IsSystem;
        public readonly List<ISimpleAudioVolume> Volumes = new List<ISimpleAudioVolume>();
        public readonly List<IAudioMeterInformation> Meters = new List<IAudioMeterInformation>();

        public float Volume
        {
            get { float v = 0; try { Volumes[0].GetMasterVolume(out v); } catch { } return v; }
            set { var g = Guid.Empty; foreach (var x in Volumes) try { x.SetMasterVolume(Math.Max(0, Math.Min(1, value)), ref g); } catch { } }
        }

        public bool Muted
        {
            get { bool m = false; try { Volumes[0].GetMute(out m); } catch { } return m; }
            set { var g = Guid.Empty; foreach (var x in Volumes) try { x.SetMute(value, ref g); } catch { } }
        }

        public float Peak
        {
            get { float best = 0; foreach (var m in Meters) try { float p; m.GetPeakValue(out p); best = Math.Max(best, p); } catch { } return best; }
        }
    }

    /// <summary>Volume général et volume de chaque appli, sur la sortie audio par défaut.</summary>
    static class AudioMixer
    {
        static readonly Dictionary<string, string> names = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        static IMMDevice DefaultDevice()
        {
            var en = (IMMDeviceEnumerator)new MMDeviceEnumeratorCom();
            IMMDevice dev;
            en.GetDefaultAudioEndpoint(0 /*eRender*/, 1 /*eMultimedia*/, out dev);
            return dev;
        }

        static T Activate<T>(IMMDevice dev)
        {
            var iid = typeof(T).GUID;
            object o;
            dev.Activate(ref iid, 0x17 /*CLSCTX_ALL*/, IntPtr.Zero, out o);
            return (T)o;
        }

        // Connexion à la sortie audio gardée quelques secondes (le panneau lit le niveau 16 fois par seconde).
        static IAudioEndpointVolume cachedEndpoint;
        static IAudioMeterInformation cachedMeter;
        static DateTime cachedAt;

        static void EnsureDevice()
        {
            if (cachedEndpoint != null && (DateTime.UtcNow - cachedAt).TotalSeconds < 3) return;
            var dev = DefaultDevice(); // relu régulièrement : la sortie par défaut peut changer (casque branché…)
            cachedEndpoint = Activate<IAudioEndpointVolume>(dev);
            cachedMeter = Activate<IAudioMeterInformation>(dev);
            cachedAt = DateTime.UtcNow;
        }

        static void Forget() { cachedEndpoint = null; cachedMeter = null; }

        static IAudioEndpointVolume Endpoint() { EnsureDevice(); return cachedEndpoint; }

        public static float MasterVolume
        {
            get { try { float v; Endpoint().GetMasterVolumeLevelScalar(out v); return v; } catch { Forget(); return -1; } }
            set { try { var g = Guid.Empty; Endpoint().SetMasterVolumeLevelScalar(Math.Max(0, Math.Min(1, value)), ref g); } catch { } }
        }

        public static bool MasterMuted
        {
            get { try { bool m; Endpoint().GetMute(out m); return m; } catch { Forget(); return false; } }
            set { try { var g = Guid.Empty; Endpoint().SetMute(value, ref g); } catch { } }
        }

        public static float MasterPeak
        {
            get { try { EnsureDevice(); float p; cachedMeter.GetPeakValue(out p); return p; } catch { Forget(); return 0; } }
        }

        /// <summary>Applis qui ont une session audio ouverte (sons système en dernier).</summary>
        public static List<AudioApp> Apps()
        {
            var list = new List<AudioApp>();
            try
            {
                var mgr = Activate<IAudioSessionManager2>(DefaultDevice());
                IAudioSessionEnumerator en;
                mgr.GetSessionEnumerator(out en);
                int n;
                en.GetCount(out n);
                for (int i = 0; i < n; i++)
                {
                    try
                    {
                        IAudioSessionControl2 s;
                        en.GetSession(i, out s);
                        int state; s.GetState(out state);
                        if (state == 2 /*expirée*/) continue;
                        bool sys = s.IsSystemSoundsSession() == 0;
                        uint pid = 0;
                        try { s.GetProcessId(out pid); } catch { }
                        string path = sys ? null : WindowTracker.ProcessPath(pid);
                        string key = sys ? "*system" : path ?? ("pid:" + pid);
                        var app = list.FirstOrDefault(a => a.Key == key);
                        if (app == null)
                        {
                            string display = null;
                            try { s.GetDisplayName(out display); } catch { }
                            app = new AudioApp { Key = key, Path = path, IsSystem = sys, Name = sys ? "Sons système" : NameOf(path, display, pid) };
                            list.Add(app);
                        }
                        app.Volumes.Add((ISimpleAudioVolume)s);
                        app.Meters.Add((IAudioMeterInformation)s);
                    }
                    catch { }
                }
            }
            catch (Exception ex) { Log.Write("Mélangeur : " + ex.Message); }
            return list.Where(a => a.Volumes.Count > 0).OrderBy(a => a.IsSystem).ThenBy(a => a.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
        }

        static string NameOf(string path, string display, uint pid)
        {
            if (path == null) return string.IsNullOrEmpty(display) || display.StartsWith("@") ? "Appli " + pid : display;
            string n;
            if (names.TryGetValue(path, out n)) return n;
            if (System.IO.Path.GetFileName(path).StartsWith("Galet", StringComparison.OrdinalIgnoreCase)) return "Galet";
            try { n = FileVersionInfo.GetVersionInfo(path).FileDescription; } catch { }
            if (string.IsNullOrWhiteSpace(n) || n.Length > 40) n = !string.IsNullOrEmpty(display) && !display.StartsWith("@") ? display : System.IO.Path.GetFileNameWithoutExtension(path);
            n = n.Trim();
            if (n.Length > 0) n = char.ToUpper(n[0]) + n.Substring(1);
            names[path] = n;
            return n;
        }

        /// <summary>Un cran de molette : volume général ±4 %.</summary>
        public static void Nudge(int delta)
        {
            float v = MasterVolume;
            if (v < 0) return;
            if (MasterMuted && delta > 0) MasterMuted = false;
            MasterVolume = (float)Math.Round((v + Math.Sign(delta) * 0.04) * 50) / 50f;
        }

        /// <summary>Glyphe du haut-parleur selon le niveau.</summary>
        public static string Glyph(float level, bool muted)
        {
            if (muted || level <= 0.001) return "";
            if (level < 0.34) return "";
            if (level < 0.67) return "";
            return "";
        }
    }

    // ================================================================== Panneau du dock

    partial class Dock
    {
        Window volumePopup;
        DateTime volumeClosedAt = DateTime.MinValue;
        DispatcherTimer volumeTimer;
        TextBlock speakerGlyph, chevronGlyph;

        /// <summary>Flèche du dock : le panneau des icônes cachées de Windows, posé au-dessus d'elle.</summary>
        // ------------------------------------------------------------------ Icônes cachées (panneau Galet)

        Window trayPopup;
        DateTime trayClosedAt;
        bool trayLoading;

        void CloseTray()
        {
            if (trayPopup == null) return;
            var w = trayPopup;
            trayPopup = null;
            trayClosedAt = DateTime.Now;
            try { w.Close(); } catch { }
        }

        /// <summary>Flèche du dock : les icônes cachées de Windows, dans un panneau au style de Galet.</summary>
        void OpenTrayOverflow(DockItem it)
        {
            if ((DateTime.Now - trayClosedAt).TotalMilliseconds < 350) return; // le clic qui l'a fermé
            if (trayPopup != null) { CloseTray(); return; }
            if (trayLoading) return;
            trayLoading = true;
            bool dark = P.Dark;
            double scale = Monitors.Scale(targetMonitor);
            var t = new System.Threading.Thread(delegate ()
            {
                List<TrayIcon> icons = TrayOverflow.Read(dark, scale);
                app.Dispatcher.BeginInvoke(new Action(delegate { trayLoading = false; ShowTray(it, icons); }));
            });
            t.IsBackground = true;
            t.SetApartmentState(System.Threading.ApartmentState.MTA);
            t.Start();
        }

        void ShowTray(DockItem it, List<TrayIcon> icons)
        {
            if (trayPopup != null) return;
            Brush hover = new SolidColorBrush(P.Dark ? Color.FromArgb(34, 255, 255, 255) : Color.FromArgb(22, 0, 0, 0));
            const double Cell = 44;
            int cols = Math.Max(1, Math.Min(5, icons.Count));
            FrameworkElement body;
            if (icons.Count == 0)
                body = new TextBlock { Text = "Aucune icône cachée", FontSize = 12.5, Foreground = new SolidColorBrush(Color.FromArgb(160, P.Ink.R, P.Ink.G, P.Ink.B)), Margin = new Thickness(10, 6, 10, 6) };
            else
            {
                var grid = new WrapPanel { Width = Cell * cols };
                foreach (var ic in icons)
                {
                    var icon = ic;
                    var img = new Image { Source = icon.Image, Width = icon.Size, Height = icon.Size, Stretch = Stretch.Fill, SnapsToDevicePixels = true };
                    RenderOptions.SetBitmapScalingMode(img, BitmapScalingMode.NearestNeighbor);   // image prise pixel pour pixel
                    FrameworkElement content = img;
                    if (icon.Tile) content = new Border { Width = icon.Size, Height = icon.Size, CornerRadius = new CornerRadius(8), ClipToBounds = true, Child = img, Clip = new RectangleGeometry(new Rect(0, 0, icon.Size, icon.Size), 8, 8) };
                    content.HorizontalAlignment = HorizontalAlignment.Center; content.VerticalAlignment = VerticalAlignment.Center;
                    var cell = new Border { Width = Cell - 4, Height = Cell - 4, Margin = new Thickness(2), CornerRadius = new CornerRadius(12), Background = Brushes.Transparent, Child = content, ToolTip = string.IsNullOrEmpty(icon.Name) ? null : icon.Name, Cursor = Cursors.Hand };
                    cell.MouseEnter += delegate { cell.Background = hover; };
                    cell.MouseLeave += delegate { cell.Background = Brushes.Transparent; };
                    cell.MouseLeftButtonUp += delegate
                    {
                        CloseTray();
                        System.Threading.Tasks.Task.Run(delegate { TrayOverflow.Click(icon); });
                    };
                    cell.MouseRightButtonUp += delegate
                    {
                        Native.POINT pt; Native.GetCursorPos(out pt);
                        CloseTray();
                        System.Threading.Tasks.Task.Run(delegate { TrayOverflow.Menu(icon, pt.x, pt.y); });
                    };
                    grid.Children.Add(cell);
                }
                body = grid;
            }

            var glass = new Border { CornerRadius = new CornerRadius(22) };
            var panel = new Border
            {
                CornerRadius = new CornerRadius(22), Padding = new Thickness(10),
                Background = new SolidColorBrush(P.PanelBg),
                BorderBrush = new SolidColorBrush(P.Hairline), BorderThickness = new Thickness(1), Child = body
            };
            var shell = new Grid { Margin = new Thickness(24, 24, 24, 30) };
            shell.Children.Add(new Border { CornerRadius = new CornerRadius(22), Background = Brushes.Black, Opacity = P.ShadowOpacity * 0.8, Effect = new BlurEffect { Radius = 30 }, Margin = new Thickness(0, 8, 0, -8), IsHitTestVisible = false });
            shell.Children.Add(new Border { CornerRadius = new CornerRadius(22), ClipToBounds = true, Child = glass });
            shell.Children.Add(panel);
            var scaleT = new ScaleTransform(0.92, 0.92);
            shell.RenderTransformOrigin = new Point(0.5, 1);
            shell.RenderTransform = scaleT;
            shell.Opacity = 0;

            double s = Monitors.Scale(targetMonitor);
            var w = new Window
            {
                WindowStyle = WindowStyle.None, AllowsTransparency = true, Background = Brushes.Transparent, ResizeMode = ResizeMode.NoResize,
                ShowInTaskbar = false, Topmost = true, SizeToContent = SizeToContent.WidthAndHeight, Title = "Galet — Icônes cachées",
                Left = targetMonitor.left / s + 40, Top = targetMonitor.top / s + 40, Content = shell,
                FontFamily = new FontFamily("Segoe UI Variable Text, Segoe UI")
            };
            TextOptions.SetTextFormattingMode(w, TextFormattingMode.Display);
            w.SourceInitialized += delegate
            {
                var h = new WindowInteropHelper(w).Handle;
                Native.SetWindowLong(h, -20, Native.GetWindowLong(h, -20) | 0x80 /*WS_EX_TOOLWINDOW*/);
            };
            CloseWhenLeft(w, () => trayPopup == w, CloseTray);
            w.KeyDown += delegate (object o, KeyEventArgs e) { if (e.Key == Key.Escape) CloseTray(); };
            w.ContentRendered += delegate
            {
                PlaceFolder(w, it, glass);
                var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
                var d = new Duration(TimeSpan.FromMilliseconds(160));
                scaleT.BeginAnimation(ScaleTransform.ScaleXProperty, new DoubleAnimation(0.92, 1, d) { EasingFunction = ease });
                scaleT.BeginAnimation(ScaleTransform.ScaleYProperty, new DoubleAnimation(0.92, 1, d) { EasingFunction = ease });
                shell.BeginAnimation(UIElement.OpacityProperty, new DoubleAnimation(0, 1, d));
            };
            trayPopup = w;
            w.Show();
            ForceForeground(new WindowInteropHelper(w).Handle);
            w.Activate();
        }

        void ToggleVolume(DockItem it)
        {
            if ((DateTime.Now - volumeClosedAt).TotalMilliseconds < 350) return; // le clic qui l'a fermé
            if (volumePopup != null) { CloseVolume(); return; }
            OpenVolume(it);
        }

        void CloseVolume()
        {
            if (volumeTimer != null) { volumeTimer.Stop(); volumeTimer = null; }
            if (volumePopup == null) return;
            var w = volumePopup;
            volumePopup = null;
            volumeClosedAt = DateTime.Now;
            try { w.Close(); } catch { }
        }

        /// <summary>Molette sur l'heure ou le son : volume général ±4 %.</summary>
        void WheelVolume(int delta)
        {
            AudioMixer.Nudge(delta);
            UpdateSpeaker();
        }

        /// <summary>Le clic tombe-t-il sur le haut-parleur de la zone d'état (marge généreuse autour) ?</summary>
        bool OverSpeaker(Point p) { return OverGlyph(speakerGlyph, p); }

        bool OverGlyph(FrameworkElement g, Point p)
        {
            if (g == null || !g.IsVisible) return false;
            try
            {
                var r = g.TransformToAncestor(root).TransformBounds(new Rect(g.RenderSize));
                r.Inflate(5, 8);
                return r.Contains(p);
            }
            catch { return false; }
        }

        void UpdateSpeaker()
        {
            if (speakerGlyph == null) return;
            float v = AudioMixer.MasterVolume;
            if (v < 0) return;
            bool muted = AudioMixer.MasterMuted;
            speakerGlyph.Text = AudioMixer.Glyph(v, muted);
            speakerGlyph.ToolTip = muted ? "Son coupé" : "Volume " + (int)Math.Round(v * 100) + " %";
        }

        void OpenVolume(DockItem it)
        {
            var ink = new SolidColorBrush(P.Ink);
            var sub = new SolidColorBrush(Color.FromArgb(160, P.Ink.R, P.Ink.G, P.Ink.B));
            var accent = new SolidColorBrush(P.Accent);
            var track = new SolidColorBrush(P.Dark ? Color.FromArgb(40, 255, 255, 255) : Color.FromArgb(28, 0, 0, 0));
            const double Width = 340;

            var body = new StackPanel { Width = Width };
            var header = new Grid { Margin = new Thickness(2, 0, 2, 12) };
            header.Children.Add(new TextBlock { Text = "Son", FontSize = 17, FontWeight = FontWeights.SemiBold, Foreground = ink, FontFamily = new FontFamily("Segoe UI Variable Display, Segoe UI") });
            var more = new TextBlock { Text = "Réglages du son", FontSize = 12, Foreground = sub, HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Center, Cursor = Cursors.Hand };
            more.MouseEnter += delegate { more.Foreground = accent; };
            more.MouseLeave += delegate { more.Foreground = sub; };
            more.MouseLeftButtonUp += delegate { CloseVolume(); try { Process.Start(new ProcessStartInfo("ms-settings:apps-volume") { UseShellExecute = true }); } catch { } };
            header.Children.Add(more);
            body.Children.Add(header);

            // Volume général
            var masterRow = new VolumeRow(null, "Volume général", null, ink, sub, accent, track, P.Dark, true);
            masterRow.Get = () => AudioMixer.MasterVolume;
            masterRow.GetMuted = () => AudioMixer.MasterMuted;
            masterRow.GetPeak = () => AudioMixer.MasterPeak;
            masterRow.Set = v => { AudioMixer.MasterVolume = (float)v; UpdateSpeaker(); };
            masterRow.SetMuted = m => { AudioMixer.MasterMuted = m; UpdateSpeaker(); };
            masterRow.Sync();
            body.Children.Add(masterRow.Root);

            body.Children.Add(new Border { Height = 1, Background = new SolidColorBrush(P.Separator), Margin = new Thickness(2, 12, 2, 10) });
            var appsLabel = new TextBlock { Text = "Applis", FontSize = 12, FontWeight = FontWeights.SemiBold, Foreground = sub, Margin = new Thickness(2, 0, 0, 6) };
            body.Children.Add(appsLabel);
            var appsPanel = new StackPanel();
            body.Children.Add(appsPanel);

            var rows = new List<VolumeRow>();
            string shownKey = null;
            Action rebuild = () =>
            {
                var apps = AudioMixer.Apps();
                string key = string.Join("|", apps.Select(a => a.Key).ToArray());
                if (key == shownKey)
                {
                    // Mêmes applis : on garde les lignes, on reprend juste les nouvelles sessions.
                    for (int i = 0; i < rows.Count && i < apps.Count; i++) rows[i].App = apps[i];
                    return;
                }
                shownKey = key;
                rows.Clear();
                appsPanel.Children.Clear();
                foreach (var a in apps)
                {
                    var app = a;
                    ImageSource icon = app.Path != null ? IconHelper.FromPath(app.Path) : null;
                    if (icon != null && (cfg.IconStyle ?? "default") != "default") icon = IconStyle.Apply(icon, cfg.IconStyle, P.Accent);
                    var row = new VolumeRow(icon, app.Name, app.IsSystem ? "" : null, ink, sub, accent, track, P.Dark, false) { App = app };
                    row.Get = () => row.App.Volume;
                    row.GetMuted = () => row.App.Muted;
                    row.GetPeak = () => row.App.Peak;
                    row.Set = v => row.App.Volume = (float)v;
                    row.SetMuted = m => row.App.Muted = m;
                    row.Sync();
                    rows.Add(row);
                    appsPanel.Children.Add(row.Root);
                }
                if (apps.Count == 0)
                    appsPanel.Children.Add(new TextBlock { Text = "Aucune appli ne joue de son pour l'instant.", FontSize = 12.5, Foreground = sub, Margin = new Thickness(2, 2, 0, 4) });
            };
            rebuild();

            var glass = new Border { CornerRadius = new CornerRadius(24) };
            var panel = new Border
            {
                CornerRadius = new CornerRadius(24), Padding = new Thickness(18, 16, 18, 16),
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

            double s = Monitors.Scale(targetMonitor);
            var w = new Window
            {
                WindowStyle = WindowStyle.None, AllowsTransparency = true, Background = Brushes.Transparent, ResizeMode = ResizeMode.NoResize,
                ShowInTaskbar = false, Topmost = true, SizeToContent = SizeToContent.WidthAndHeight, Title = "Galet — Son",
                Left = targetMonitor.left / s + 40, Top = targetMonitor.top / s + 40, Content = shell,
                FontFamily = new FontFamily("Segoe UI Variable Text, Segoe UI")
            };
            TextOptions.SetTextFormattingMode(w, TextFormattingMode.Display);
            w.SourceInitialized += delegate
            {
                var h = new WindowInteropHelper(w).Handle;
                Native.SetWindowLong(h, -20, Native.GetWindowLong(h, -20) | 0x80 /*WS_EX_TOOLWINDOW*/);
            };
            w.Deactivated += delegate { if (volumePopup == w) CloseVolume(); };
            w.KeyDown += delegate (object o, KeyEventArgs e) { if (e.Key == Key.Escape) CloseVolume(); };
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
            // Une appli qui se met à jouer (ou s'arrête) change la hauteur : on recolle le panneau au dock.
            w.SizeChanged += delegate { if (placed) PlaceFolder(w, it, glass); };

            // Niveaux en direct ; liste des applis relue chaque seconde.
            int ticks = 0;
            volumeTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(60) };
            volumeTimer.Tick += delegate
            {
                if (volumePopup != w) return;
                masterRow.Tick();
                foreach (var r in rows) r.Tick();
                if (++ticks % 17 == 0)
                {
                    rebuild();
                    masterRow.Sync();
                    foreach (var r in rows) r.Sync();
                }
            };
            volumeTimer.Start();

            volumePopup = w;
            w.Show();
            w.Activate();
        }

        /// <summary>Une ligne du mélangeur : icône (clic = couper le son), nom, curseur, pourcentage et niveau en direct.</summary>
        class VolumeRow
        {
            public readonly FrameworkElement Root;
            public AudioApp App;
            public Func<float> Get;
            public Func<bool> GetMuted;
            public Func<float> GetPeak;
            public Action<double> Set;
            public Action<bool> SetMuted;

            readonly Border fill, meter, thumbDot, iconBox;
            readonly Grid bar;
            readonly TextBlock percent, glyph;
            readonly FrameworkElement iconImage;
            readonly bool master;
            double value, shownPeak;
            bool muted, dragging;

            public VolumeRow(ImageSource icon, string name, string sysGlyph, Brush ink, Brush sub, Brush accent, Brush track, bool dark, bool master)
            {
                this.master = master;
                const string Font = "Segoe Fluent Icons, Segoe MDL2 Assets";
                double iconSize = master ? 34 : 30;

                iconBox = new Border { Width = iconSize, Height = iconSize, CornerRadius = new CornerRadius(9), Cursor = Cursors.Hand, ToolTip = "Couper / remettre le son", VerticalAlignment = VerticalAlignment.Center };
                var iconGrid = new Grid();
                if (icon != null)
                {
                    var img = new Image { Source = icon, Width = iconSize, Height = iconSize };
                    RenderOptions.SetBitmapScalingMode(img, BitmapScalingMode.HighQuality);
                    iconImage = img;
                    iconGrid.Children.Add(img);
                }
                else
                {
                    iconBox.Background = new SolidColorBrush(dark ? Color.FromArgb(34, 255, 255, 255) : Color.FromArgb(20, 0, 0, 0));
                    var tb = new TextBlock { Text = master ? "" : sysGlyph ?? "", FontFamily = new FontFamily(Font), FontSize = master ? 16 : 14, Foreground = ink, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
                    iconImage = tb;
                    iconGrid.Children.Add(tb);
                }
                // Petit badge « son coupé » en bas à droite de l'icône
                glyph = new TextBlock { Text = "", FontFamily = new FontFamily(Font), FontSize = 9, Foreground = Brushes.White, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
                var badge = new Border
                {
                    Width = 16, Height = 16, CornerRadius = new CornerRadius(8), Background = new SolidColorBrush(Color.FromRgb(255, 69, 58)),
                    HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(0, 0, -4, -4), Child = glyph, Visibility = Visibility.Collapsed
                };
                iconGrid.Children.Add(badge);
                iconBox.Child = iconGrid;
                iconBox.Tag = badge;
                iconBox.MouseLeftButtonUp += delegate { muted = !muted; SetMuted(muted); Show(); };

                var title = new TextBlock { Text = name, FontSize = master ? 13.5 : 12.5, FontWeight = master ? FontWeights.SemiBold : FontWeights.Normal, Foreground = ink, TextTrimming = TextTrimming.CharacterEllipsis };
                percent = new TextBlock { FontSize = 12, Foreground = sub, HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Center };
                var top = new Grid();
                top.ColumnDefinitions.Add(new ColumnDefinition());
                top.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                top.Children.Add(title);
                Grid.SetColumn(percent, 1);
                top.Children.Add(percent);

                // Curseur : piste, niveau en direct (discret), remplissage d'accent, pastille.
                bar = new Grid { Height = 18, Background = Brushes.Transparent, Cursor = Cursors.Hand, Margin = new Thickness(0, 3, 0, 0) };
                bar.Children.Add(new Border { Height = 6, CornerRadius = new CornerRadius(3), Background = track, VerticalAlignment = VerticalAlignment.Center });
                meter = new Border { Height = 6, CornerRadius = new CornerRadius(3), Background = accent, Opacity = 0.28, HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Center, Width = 0 };
                fill = new Border { Height = 6, CornerRadius = new CornerRadius(3), Background = accent, HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Center, Width = 0 };
                thumbDot = new Border
                {
                    Width = 14, Height = 14, CornerRadius = new CornerRadius(7), Background = Brushes.White, HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Center,
                    BorderBrush = new SolidColorBrush(Color.FromArgb(40, 0, 0, 0)), BorderThickness = new Thickness(0.5),
                    Effect = new DropShadowEffect { BlurRadius = 6, ShadowDepth = 1, Direction = 270, Opacity = 0.3 }
                };
                bar.Children.Add(meter);
                bar.Children.Add(fill);
                bar.Children.Add(thumbDot);
                bar.SizeChanged += delegate { Show(); };
                bar.MouseLeftButtonDown += delegate (object o, MouseButtonEventArgs e) { dragging = true; bar.CaptureMouse(); FromMouse(e.GetPosition(bar).X); e.Handled = true; };
                bar.MouseMove += delegate (object o, MouseEventArgs e) { if (dragging) FromMouse(e.GetPosition(bar).X); };
                bar.MouseLeftButtonUp += delegate { dragging = false; bar.ReleaseMouseCapture(); };
                bar.LostMouseCapture += delegate { dragging = false; };

                var right = new StackPanel { Margin = new Thickness(12, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
                right.Children.Add(top);
                right.Children.Add(bar);

                var row = new Grid { Margin = new Thickness(0, master ? 0 : 5, 0, master ? 0 : 5), Background = Brushes.Transparent };
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                row.ColumnDefinitions.Add(new ColumnDefinition());
                row.Children.Add(iconBox);
                Grid.SetColumn(right, 1);
                row.Children.Add(right);
                row.MouseWheel += delegate (object o, MouseWheelEventArgs e)
                {
                    Apply(Math.Round((value + Math.Sign(e.Delta) * 0.04) * 50) / 50);
                    e.Handled = true;
                };
                Root = row;
            }

            void FromMouse(double x)
            {
                double w = Math.Max(1, bar.ActualWidth - 14);
                Apply((x - 7) / w);
            }

            void Apply(double v)
            {
                value = Math.Max(0, Math.Min(1, v));
                if (muted && value > 0) { muted = false; SetMuted(false); }
                Set(value);
                Show();
            }

            /// <summary>Relit le volume réel (il a pu changer ailleurs, par ex. dans le jeu).</summary>
            public void Sync()
            {
                if (dragging) return;
                float v = Get();
                if (v < 0) return;
                value = v;
                muted = GetMuted();
                Show();
            }

            public void Tick()
            {
                float p = GetPeak();
                shownPeak = p > shownPeak ? p : shownPeak * 0.82; // monte vite, retombe doucement
                double w = Math.Max(0, bar.ActualWidth - 14);
                meter.Width = muted ? 0 : 7 + w * Math.Min(value, shownPeak);
            }

            void Show()
            {
                double w = Math.Max(0, bar.ActualWidth - 14);
                fill.Width = 7 + w * value;
                fill.Opacity = muted ? 0.35 : 1;
                thumbDot.Margin = new Thickness(w * value, 0, 0, 0);
                percent.Text = muted ? "Coupé" : (int)Math.Round(value * 100) + " %";
                ((Border)iconBox.Tag).Visibility = muted ? Visibility.Visible : Visibility.Collapsed;
                iconImage.Opacity = muted ? 0.5 : 1;
                if (master)
                {
                    var tb = iconImage as TextBlock;
                    if (tb != null) tb.Text = AudioMixer.Glyph((float)value, muted);
                }
            }
        }
    }
}
