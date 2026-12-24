using System;
using System.Collections.Generic;
using System.Diagnostics;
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
using Windows.Devices.Radios;
using Windows.Networking.Connectivity;
using Windows.Networking.NetworkOperators;
#endif

namespace Galet
{
    /// <summary>État des connexions pour le panneau « réglages rapides » de Galet (Wi-Fi, Bluetooth, point d'accès).</summary>
    class QuickState
    {
        public bool HasWifi, WifiOn, HasBluetooth, BluetoothOn, HotspotAvailable, HotspotOn;
        public string Network;     // nom du réseau connecté (Wi-Fi ou câble), ou null
    }

    static class Quick
    {
#if WINRT
        static async Task<IReadOnlyList<Radio>> Radios()
        {
            try { await Radio.RequestAccessAsync(); } catch { }
            return await Radio.GetRadiosAsync();
        }

        public static async Task<QuickState> Read()
        {
            var s = new QuickState();
            try
            {
                foreach (var r in await Radios())
                {
                    if (r.Kind == RadioKind.WiFi) { s.HasWifi = true; s.WifiOn |= r.State == RadioState.On; }
                    else if (r.Kind == RadioKind.Bluetooth) { s.HasBluetooth = true; s.BluetoothOn |= r.State == RadioState.On; }
                }
            }
            catch (Exception ex) { Log.Write("Réglages rapides (radios) : " + ex.Message); }
            try
            {
                var p = NetworkInformation.GetInternetConnectionProfile();
                if (p != null)
                {
                    s.Network = p.ProfileName;
                    var cap = NetworkOperatorTetheringManager.GetTetheringCapabilityFromConnectionProfile(p);
                    if (cap == TetheringCapability.Enabled)
                    {
                        s.HotspotAvailable = true;
                        s.HotspotOn = NetworkOperatorTetheringManager.CreateFromConnectionProfile(p).TetheringOperationalState == TetheringOperationalState.On;
                    }
                }
            }
            catch (Exception ex) { Log.Write("Réglages rapides (réseau) : " + ex.Message); }
            return s;
        }

        public static async Task SetRadio(bool wifi, bool on)
        {
            try
            {
                foreach (var r in await Radios())
                    if (r.Kind == (wifi ? RadioKind.WiFi : RadioKind.Bluetooth))
                        await r.SetStateAsync(on ? RadioState.On : RadioState.Off);
            }
            catch (Exception ex) { Log.Write("Réglages rapides (" + (wifi ? "Wi-Fi" : "Bluetooth") + ") : " + ex.Message); }
        }

        public static async Task<bool> SetHotspot(bool on)
        {
            try
            {
                var p = NetworkInformation.GetInternetConnectionProfile();
                if (p == null) return false;
                var m = NetworkOperatorTetheringManager.CreateFromConnectionProfile(p);
                var r = on ? await m.StartTetheringAsync() : await m.StopTetheringAsync();
                return r.Status == TetheringOperationStatus.Success;
            }
            catch (Exception ex) { Log.Write("Réglages rapides (point d'accès) : " + ex.Message); return false; }
        }
#else
        public static Task<QuickState> Read() { return Task.FromResult(new QuickState()); }
        public static Task SetRadio(bool wifi, bool on) { return Task.FromResult(0); }
        public static Task<bool> SetHotspot(bool on) { return Task.FromResult(false); }
#endif

        public static void OpenSettings(string page)
        {
            try { Process.Start(new ProcessStartInfo("explorer.exe", "ms-settings:" + page) { UseShellExecute = false }); }
            catch (Exception ex) { Log.Write("Paramètres " + page + " : " + ex.Message); }
        }
    }

    /// <summary>Une tuile du panneau : pastille (pleine = activé) et libellé dessous.</summary>
    class QuickTile
    {
        public readonly FrameworkElement Root;
        readonly Border pill;
        readonly TextBlock glyph, label;
        readonly Brush ink, onInk, soft, softHover, fill;
        bool on, hover;
        public Action Click = delegate { };
        public Action More;          // clic droit : ouvrir la page de réglages Windows correspondante

        public QuickTile(Palette P, string icon, string text, double width)
        {
            ink = new SolidColorBrush(P.Ink);
            onInk = new SolidColorBrush(P.Dark ? Color.FromRgb(28, 28, 34) : Colors.White);
            fill = new SolidColorBrush(P.Dark ? Color.FromArgb(240, 255, 255, 255) : Color.FromArgb(235, 28, 28, 34));
            soft = new SolidColorBrush(P.Dark ? Color.FromArgb(26, 255, 255, 255) : Color.FromArgb(18, 0, 0, 0));
            softHover = new SolidColorBrush(P.Dark ? Color.FromArgb(44, 255, 255, 255) : Color.FromArgb(32, 0, 0, 0));
            glyph = new TextBlock { Text = icon, FontFamily = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"), FontSize = 17, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
            pill = new Border { Height = 48, CornerRadius = new CornerRadius(16), Child = glyph, Cursor = Cursors.Hand };
            label = new TextBlock
            {
                Text = text, FontSize = 11.5, Foreground = new SolidColorBrush(Color.FromArgb(235, P.Ink.R, P.Ink.G, P.Ink.B)), TextAlignment = TextAlignment.Center, TextWrapping = TextWrapping.Wrap,
                TextTrimming = TextTrimming.CharacterEllipsis, MaxHeight = 30, LineHeight = 14.5, LineStackingStrategy = LineStackingStrategy.BlockLineHeight, Margin = new Thickness(0, 7, 0, 0)
            };
            var sp = new StackPanel { Width = width - 10, Margin = new Thickness(5, 0, 5, 12) };
            sp.Children.Add(pill); sp.Children.Add(label);
            Root = sp;
            pill.MouseEnter += delegate { hover = true; Paint(); };
            pill.MouseLeave += delegate { hover = false; Paint(); };
            pill.MouseLeftButtonUp += delegate { Click(); };
            pill.MouseRightButtonUp += delegate { if (More != null) More(); };
            Paint();
        }

        public bool On { get { return on; } set { on = value; Paint(); } }
        public string Text { set { label.Text = value; } }
        public bool Enabled { set { Root.Opacity = value ? 1 : .45; pill.IsHitTestVisible = value; } }

        void Paint()
        {
            pill.Background = on ? fill : hover ? softHover : soft;
            pill.Opacity = on && hover ? .88 : 1;
            glyph.Foreground = on ? onInk : ink;
        }
    }

    partial class Dock
    {
        Window quickPopup;
        DateTime quickClosedAt;
        DispatcherTimer quickTimer;

        void ToggleQuick(DockItem it)
        {
            if ((DateTime.Now - quickClosedAt).TotalMilliseconds < 350) return; // le clic qui l'a fermé
            if (quickPopup != null) { CloseQuick(); return; }
            OpenQuick(it);
        }

        void CloseQuick()
        {
            if (quickTimer != null) { quickTimer.Stop(); quickTimer = null; }
            if (quickPopup == null) return;
            var w = quickPopup;
            quickPopup = null;
            quickClosedAt = DateTime.Now;
            try { w.Close(); } catch { }
        }

        void OpenQuick(DockItem it)
        {
            var ink = new SolidColorBrush(P.Ink);
            var sub = new SolidColorBrush(Color.FromArgb(160, P.Ink.R, P.Ink.G, P.Ink.B));
            var accent = new SolidColorBrush(P.Ink);
            var track = new SolidColorBrush(P.Dark ? Color.FromArgb(40, 255, 255, 255) : Color.FromArgb(28, 0, 0, 0));
            const double TileW = 112, Width = TileW * 3;

            var body = new StackPanel { Width = Width };
            var tiles = new WrapPanel { Width = Width, Margin = new Thickness(0, 2, 0, 0) };
            var wifi = new QuickTile(P, "", "Wi-Fi", TileW) { More = delegate { CloseQuick(); Quick.OpenSettings("network-wifi"); } };
            var bt = new QuickTile(P, "", "Bluetooth", TileW) { More = delegate { CloseQuick(); Quick.OpenSettings("bluetooth"); } };
            var plane = new QuickTile(P, "", "Mode Avion", TileW) { More = delegate { CloseQuick(); Quick.OpenSettings("network-airplanemode"); } };
            var night = new QuickTile(P, "", "Éclairage nocturne", TileW);
            var hotspot = new QuickTile(P, "", "Point d'accès", TileW) { More = delegate { CloseQuick(); Quick.OpenSettings("network-mobilehotspot"); } };
            var access = new QuickTile(P, "", "Accessibilité", TileW);
            foreach (var t in new[] { wifi, bt, plane, night, hotspot, access }) tiles.Children.Add(t.Root);
            body.Children.Add(tiles);

            // Windows ne permet pas de basculer ces deux-là depuis une autre appli : on ouvre leur page.
            night.Click = delegate { CloseQuick(); Quick.OpenSettings("nightlight"); };
            access.Click = delegate { CloseQuick(); Quick.OpenSettings("easeofaccess"); };

            QuickState state = null;
            bool busy = false;
            Action<QuickState> show = delegate (QuickState s)
            {
                state = s;
                wifi.Enabled = s.HasWifi; wifi.On = s.WifiOn;
                wifi.Text = s.WifiOn && !string.IsNullOrEmpty(s.Network) ? s.Network : "Wi-Fi";
                bt.Enabled = s.HasBluetooth; bt.On = s.BluetoothOn;
                bool anyRadio = s.HasWifi || s.HasBluetooth;
                plane.Enabled = anyRadio; plane.On = anyRadio && !s.WifiOn && !s.BluetoothOn;
                hotspot.On = s.HotspotOn;
            };
            Action refresh = null;
            refresh = async delegate
            {
                var w0 = quickPopup;
                var s = await Quick.Read();
                if (quickPopup == w0 && w0 != null && !busy) show(s);
            };
            // Bascule : l'affichage change tout de suite, puis on relit le vrai état.
            Func<Func<Task>, Task> run = async delegate (Func<Task> act)
            {
                if (busy) return;
                busy = true;
                try { await act(); } finally { busy = false; }
                refresh();
            };
            wifi.Click = delegate { if (state == null) return; bool on = !state.WifiOn; wifi.On = on; var _ = run(() => Quick.SetRadio(true, on)); };
            bt.Click = delegate { if (state == null) return; bool on = !state.BluetoothOn; bt.On = on; var _ = run(() => Quick.SetRadio(false, on)); };
            plane.Click = delegate
            {
                if (state == null) return;
                bool airplane = !plane.On;       // mode avion = toutes les radios coupées
                plane.On = airplane; wifi.On = !airplane && state.HasWifi; bt.On = !airplane && state.HasBluetooth;
                var _ = run(async delegate { await Quick.SetRadio(true, !airplane); await Quick.SetRadio(false, !airplane); });
            };
            hotspot.Click = delegate
            {
                if (state == null) return;
                if (!state.HotspotAvailable) { CloseQuick(); Quick.OpenSettings("network-mobilehotspot"); return; }
                bool on = !state.HotspotOn; hotspot.On = on;
                var _ = run(async delegate { await Quick.SetHotspot(on); });
            };

            // ---- Volume général
            body.Children.Add(new Border { Height = 1, Background = new SolidColorBrush(P.Separator), Margin = new Thickness(5, 0, 5, 10) });
            var master = new VolumeRow(null, "Volume", null, ink, sub, accent, track, P.Dark, true);
            master.Get = () => AudioMixer.MasterVolume;
            master.GetMuted = () => AudioMixer.MasterMuted;
            master.GetPeak = () => AudioMixer.MasterPeak;
            master.Set = v => { AudioMixer.MasterVolume = (float)v; UpdateSpeaker(); };
            master.SetMuted = m => { AudioMixer.MasterMuted = m; UpdateSpeaker(); };
            master.Sync();
            master.Root.Margin = new Thickness(5, 0, 5, 0);
            body.Children.Add(master.Root);

            // ---- Pied : tous les paramètres
            var foot = new Grid { Margin = new Thickness(5, 12, 5, 0) };
            var all = new TextBlock { Text = "Tous les paramètres", FontSize = 12, Foreground = sub, VerticalAlignment = VerticalAlignment.Center, Cursor = Cursors.Hand };
            all.MouseEnter += delegate { all.Foreground = ink; };
            all.MouseLeave += delegate { all.Foreground = sub; };
            all.MouseLeftButtonUp += delegate { CloseQuick(); Quick.OpenSettings(""); };
            foot.Children.Add(all);
            var mix = new TextBlock { Text = "Son par appli", FontSize = 12, Foreground = sub, HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Center, Cursor = Cursors.Hand };
            mix.MouseEnter += delegate { mix.Foreground = ink; };
            mix.MouseLeave += delegate { mix.Foreground = sub; };
            mix.MouseLeftButtonUp += delegate { CloseQuick(); volumeClosedAt = DateTime.MinValue; OpenVolume(it); };
            foot.Children.Add(mix);
            body.Children.Add(foot);

            var glass = new Border { CornerRadius = new CornerRadius(24) };
            var panel = new Border
            {
                CornerRadius = new CornerRadius(24), Padding = new Thickness(13, 16, 13, 14),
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

            double s2 = Monitors.Scale(targetMonitor);
            var w = new Window
            {
                WindowStyle = WindowStyle.None, AllowsTransparency = true, Background = Brushes.Transparent, ResizeMode = ResizeMode.NoResize,
                ShowInTaskbar = false, Topmost = true, SizeToContent = SizeToContent.WidthAndHeight, Title = "Galet — Réglages rapides",
                Left = targetMonitor.left / s2 + 40, Top = targetMonitor.top / s2 + 40, Content = shell,
                FontFamily = new FontFamily("Segoe UI Variable Text, Segoe UI")
            };
            TextOptions.SetTextFormattingMode(w, TextFormattingMode.Display);
            w.SourceInitialized += delegate
            {
                var h = new WindowInteropHelper(w).Handle;
                Native.SetWindowLong(h, -20, Native.GetWindowLong(h, -20) | 0x80 /*WS_EX_TOOLWINDOW*/);
            };
            CloseWhenLeft(w, () => quickPopup == w, CloseQuick);
            w.KeyDown += delegate (object o, KeyEventArgs e) { if (e.Key == Key.Escape) CloseQuick(); };
            w.ContentRendered += delegate
            {
                PlaceFolder(w, it, glass);
                var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
                var d = new Duration(TimeSpan.FromMilliseconds(160));
                scale.BeginAnimation(ScaleTransform.ScaleXProperty, new DoubleAnimation(0.92, 1, d) { EasingFunction = ease });
                scale.BeginAnimation(ScaleTransform.ScaleYProperty, new DoubleAnimation(0.92, 1, d) { EasingFunction = ease });
                shell.BeginAnimation(UIElement.OpacityProperty, new DoubleAnimation(0, 1, d));
            };

            // Niveau sonore en direct ; état des connexions relu toutes les 3 s.
            int ticks = 0;
            quickTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(60) };
            quickTimer.Tick += delegate
            {
                if (quickPopup != w) return;
                master.Tick();
                if (++ticks % 50 == 0) { master.Sync(); refresh(); }
            };
            quickTimer.Start();

            quickPopup = w;
            w.Show();
            ForceForeground(new WindowInteropHelper(w).Handle);
            w.Activate();
            refresh();
        }
    }
}
