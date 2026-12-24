using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.Net;
using System.Web.Script.Serialization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Effects;

namespace Galet
{
    class WeatherHour { public DateTime Time; public double Temp; public int Code, Rain; public bool Day; }
    class WeatherDay { public DateTime Date; public double Min, Max; public int Code, Rain; }

    /// <summary>Prévisions détaillées (Open-Meteo, gratuit, sans compte) : les 12 prochaines heures et 7 jours.</summary>
    class WeatherForecast
    {
        public string City;
        public double Now;
        public int NowCode;
        public bool NowDay;
        public List<WeatherHour> Hours = new List<WeatherHour>();
        public List<WeatherDay> Days = new List<WeatherDay>();

        public static WeatherForecast Fetch(string city, string lat, string lon)
        {
            ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12;
            string body;
            using (var web = new WebClient { Encoding = System.Text.Encoding.UTF8 })
            {
                web.Headers[HttpRequestHeader.UserAgent] = "Galet";
                body = web.DownloadString("https://api.open-meteo.com/v1/forecast?latitude=" + lat + "&longitude=" + lon +
                    "&current=temperature_2m,weather_code,is_day" +
                    "&hourly=temperature_2m,weather_code,precipitation_probability,is_day" +
                    "&daily=weather_code,temperature_2m_max,temperature_2m_min,precipitation_probability_max" +
                    "&timezone=auto&forecast_days=7");
            }
            return Parse(city, body);
        }

        public static WeatherForecast Parse(string city, string body)
        {
            var f = new JavaScriptSerializer().Deserialize<Dictionary<string, object>>(body);
            var w = new WeatherForecast { City = city };
            var cur = (Dictionary<string, object>)f["current"];
            w.Now = Convert.ToDouble(cur["temperature_2m"]);
            w.NowCode = Convert.ToInt32(cur["weather_code"]);
            w.NowDay = Convert.ToInt32(cur["is_day"]) == 1;
            DateTime now = Date(cur["time"]);

            var h = (Dictionary<string, object>)f["hourly"];
            ArrayList ht = (ArrayList)h["time"], hT = (ArrayList)h["temperature_2m"], hC = (ArrayList)h["weather_code"],
                      hR = (ArrayList)h["precipitation_probability"], hD = (ArrayList)h["is_day"];
            for (int i = 0; i < ht.Count && w.Hours.Count < 12; i++)
            {
                DateTime t = Date(ht[i]);
                if (t < now.AddMinutes(-59)) continue;
                w.Hours.Add(new WeatherHour { Time = t, Temp = Num(hT[i]), Code = (int)Num(hC[i]), Rain = (int)Num(hR[i]), Day = (int)Num(hD[i]) == 1 });
            }

            var d = (Dictionary<string, object>)f["daily"];
            ArrayList dt = (ArrayList)d["time"], dC = (ArrayList)d["weather_code"], dMax = (ArrayList)d["temperature_2m_max"],
                      dMin = (ArrayList)d["temperature_2m_min"], dR = (ArrayList)d["precipitation_probability_max"];
            for (int i = 0; i < dt.Count; i++)
                w.Days.Add(new WeatherDay { Date = Date(dt[i]), Code = (int)Num(dC[i]), Max = Num(dMax[i]), Min = Num(dMin[i]), Rain = (int)Num(dR[i]) });
            return w;
        }

        static double Num(object o) { return o == null ? 0 : Convert.ToDouble(o, CultureInfo.InvariantCulture); }
        static DateTime Date(object o) { return DateTime.Parse(Convert.ToString(o), CultureInfo.InvariantCulture); }

        public static string Describe(int code)
        {
            if (code == 0) return "Ciel dégagé";
            if (code <= 2) return "Peu nuageux";
            if (code == 3) return "Couvert";
            if (code == 45 || code == 48) return "Brouillard";
            if (code >= 51 && code <= 57) return "Bruine";
            if (code >= 61 && code <= 67) return "Pluie";
            if (code >= 71 && code <= 77) return "Neige";
            if (code >= 80 && code <= 82) return "Averses";
            if (code == 85 || code == 86) return "Averses de neige";
            if (code >= 95) return "Orages";
            return "—";
        }

        /// <summary>Petit dessin du temps (police de symboles de Windows).</summary>
        public static string Symbol(int code, bool day)
        {
            if (code == 0) return day ? "☀" : "🌙";
            if (code <= 2) return day ? "⛅" : "☁";
            if (code == 3) return "☁";
            if (code == 45 || code == 48) return "☁";   // pas de dessin de brouillard lisible dans la police
            if (code >= 51 && code <= 57) return "🌦";
            if (code >= 61 && code <= 67) return "🌧";
            if (code >= 71 && code <= 77) return "🌨";
            if (code >= 80 && code <= 82) return "🌦";
            if (code == 85 || code == 86) return "🌨";
            if (code >= 95) return "⛈";
            return "☁";
        }
    }

    /// <summary>Le panneau de météo détaillée qui s'ouvre au clic sur le widget.</summary>
    static class WeatherDetail
    {
        static Window open;
        static DateTime closedAt;
        static readonly FontFamily Symbols = new FontFamily("Segoe UI Emoji, Segoe UI Symbol");
        static readonly CultureInfo Fr = CultureInfo.GetCultureInfo("fr-FR");
        const double PanelW = 400;

        public static void Close()
        {
            if (open == null) return;
            var w = open; open = null; closedAt = DateTime.UtcNow;
            try { w.Close(); } catch { }
        }

        /// <summary>Ouvre (ou referme) le panneau près du widget. anchor : le widget à l'écran, en pixels.</summary>
        public static void Toggle(string city, string lat, string lon, Native.RECT anchor, Native.RECT monitor, bool dark)
        {
            if (open != null) { Close(); return; }
            if ((DateTime.UtcNow - closedAt).TotalMilliseconds < 250) return;   // le clic qui vient de le fermer
            var ui = System.Windows.Threading.Dispatcher.CurrentDispatcher;
            System.Threading.Tasks.Task.Run(delegate
            {
                WeatherForecast f = null;
                string error = null;
                try { f = WeatherForecast.Fetch(city, lat, lon); }
                catch (Exception ex) { error = ex.Message; Log.Write("Météo détaillée : " + ex.Message); }
                ui.BeginInvoke(new Action(delegate { Show(f, error, city, anchor, monitor, dark); }));
            });
        }

        static void Show(WeatherForecast f, string error, string city, Native.RECT anchor, Native.RECT monitor, bool dark)
        {
            if (open != null) return;
            var content = f != null ? Build(f, dark) : Message(city, "Prévisions indisponibles (pas d'Internet ?)", dark);
            var shell = new Grid { Margin = new Thickness(24), RenderTransformOrigin = new Point(0.5, 0), RenderTransform = new ScaleTransform(0.96, 0.96), Opacity = 0 };
            shell.Children.Add(new Border
            {
                CornerRadius = new CornerRadius(22), Background = Brushes.Black, Opacity = dark ? .5 : .25,
                Effect = new BlurEffect { Radius = 24 }, Margin = new Thickness(4, 8, 4, 0)
            });
            shell.Children.Add(new Border
            {
                CornerRadius = new CornerRadius(22), BorderThickness = new Thickness(1),
                Background = new SolidColorBrush(dark ? Color.FromArgb(238, 24, 24, 30) : Color.FromArgb(242, 248, 248, 251)),
                BorderBrush = new SolidColorBrush(dark ? Color.FromArgb(34, 255, 255, 255) : Color.FromArgb(26, 0, 0, 0)),
                Padding = new Thickness(20, 18, 20, 18), Child = content
            });

            var w = new Window
            {
                WindowStyle = WindowStyle.None, AllowsTransparency = true, Background = Brushes.Transparent, ResizeMode = ResizeMode.NoResize,
                ShowInTaskbar = false, Topmost = true, Title = "Galet — météo", SizeToContent = SizeToContent.Height, Width = PanelW + 48,
                Left = -30000, Top = -30000, Content = shell, FontFamily = new FontFamily("Segoe UI Variable Text, Segoe UI")
            };
            TextOptions.SetTextFormattingMode(w, TextFormattingMode.Display);
            w.SourceInitialized += delegate { Native.MakeToolWindow(new WindowInteropHelper(w).Handle); };
            w.Deactivated += delegate { if (open == w) Close(); };
            w.KeyDown += delegate (object o, System.Windows.Input.KeyEventArgs e) { if (e.Key == System.Windows.Input.Key.Escape) Close(); };
            open = w;
            w.Show();

            // À côté du widget : dessous s'il y a la place, sinon dessus ; toujours dans l'écran.
            double s = Monitors.Scale(monitor);
            double ww = w.ActualWidth * s, wh = w.ActualHeight * s;
            double x = (anchor.left + anchor.right) / 2.0 - ww / 2;
            double y = anchor.bottom - 12 * s;
            if (y + wh > monitor.bottom) y = anchor.top - wh + 12 * s;
            x = Math.Max(monitor.left, Math.Min(monitor.right - ww, x));
            y = Math.Max(monitor.top, Math.Min(monitor.bottom - wh, y));
            Native.SetWindowPos(new WindowInteropHelper(w).Handle, IntPtr.Zero, (int)x, (int)y, 0, 0, 0x0001 | 0x0004);
            w.Activate();

            var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
            var dur = TimeSpan.FromMilliseconds(170);
            shell.BeginAnimation(UIElement.OpacityProperty, new DoubleAnimation(1, dur));
            ((ScaleTransform)shell.RenderTransform).BeginAnimation(ScaleTransform.ScaleXProperty, new DoubleAnimation(1, dur) { EasingFunction = ease });
            ((ScaleTransform)shell.RenderTransform).BeginAnimation(ScaleTransform.ScaleYProperty, new DoubleAnimation(1, dur) { EasingFunction = ease });
        }

        static FrameworkElement Message(string city, string text, bool dark)
        {
            var sp = new StackPanel { Width = PanelW };
            sp.Children.Add(new TextBlock { Text = city, FontSize = 17, FontWeight = FontWeights.SemiBold, Foreground = Ink(dark) });
            sp.Children.Add(new TextBlock { Text = text, FontSize = 13, Foreground = Sub(dark), Margin = new Thickness(0, 6, 0, 0) });
            return sp;
        }

        static Brush Ink(bool dark) { return new SolidColorBrush(dark ? Color.FromRgb(245, 245, 250) : Color.FromRgb(22, 22, 28)); }
        static Brush Sub(bool dark) { return new SolidColorBrush(dark ? Color.FromArgb(165, 245, 245, 250) : Color.FromArgb(160, 22, 22, 28)); }
        static readonly Color RainBlue = Color.FromRgb(100, 170, 255);

        /// <summary>Contenu du panneau (séparé de la fenêtre pour pouvoir le vérifier en image).</summary>
        public static FrameworkElement Build(WeatherForecast f, bool dark)
        {
            Brush ink = Ink(dark), sub = Sub(dark);
            var line = new SolidColorBrush(dark ? Color.FromArgb(28, 255, 255, 255) : Color.FromArgb(22, 0, 0, 0));
            var sp = new StackPanel { Width = PanelW };

            // ---- En-tête : ville, température, temps qu'il fait
            var head = new Grid();
            var left = new StackPanel();
            left.Children.Add(new TextBlock { Text = f.City, FontSize = 17, FontWeight = FontWeights.SemiBold, Foreground = ink });
            left.Children.Add(new TextBlock { Text = WeatherForecast.Describe(f.NowCode), FontSize = 13, Foreground = sub, Margin = new Thickness(0, 2, 0, 0) });
            if (f.Days.Count > 0)
                left.Children.Add(new TextBlock { Text = "Max. " + Math.Round(f.Days[0].Max) + "°  ·  Min. " + Math.Round(f.Days[0].Min) + "°", FontSize = 12.5, Foreground = sub, Margin = new Thickness(0, 2, 0, 0) });
            head.Children.Add(left);
            var right = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Center };
            right.Children.Add(new TextBlock { Text = WeatherForecast.Symbol(f.NowCode, f.NowDay), FontFamily = Symbols, FontSize = 30, Foreground = ink, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 10, 0) });
            right.Children.Add(new TextBlock { Text = Math.Round(f.Now) + "°", FontSize = 44, FontWeight = FontWeights.Light, Foreground = ink, FontFamily = new FontFamily("Segoe UI Variable Display, Segoe UI") });
            head.Children.Add(right);
            sp.Children.Add(head);

            // ---- Heure par heure
            sp.Children.Add(Title("HEURE PAR HEURE", sub));
            var hours = new UniformGrid2(f.Hours.Count);
            for (int i = 0; i < f.Hours.Count; i++)
            {
                var h = f.Hours[i];
                var cell = new StackPanel { HorizontalAlignment = HorizontalAlignment.Center };
                cell.Children.Add(new TextBlock { Text = i == 0 ? "Maint." : h.Time.ToString("HH") + " h", FontSize = 10.5, Foreground = sub, HorizontalAlignment = HorizontalAlignment.Center });
                cell.Children.Add(new TextBlock { Text = WeatherForecast.Symbol(h.Code, h.Day), FontFamily = Symbols, FontSize = 16, Foreground = ink, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 5, 0, 3) });
                cell.Children.Add(new TextBlock { Text = Math.Round(h.Temp) + "°", FontSize = 12.5, FontWeight = FontWeights.SemiBold, Foreground = ink, HorizontalAlignment = HorizontalAlignment.Center });
                cell.Children.Add(new TextBlock
                {
                    Text = h.Rain >= 10 ? h.Rain + "%" : " ", FontSize = 9.5, Foreground = new SolidColorBrush(RainBlue),
                    HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 2, 0, 0)
                });
                hours.Add(cell);
            }
            sp.Children.Add(hours.Root);

            // ---- 7 jours : barre du minimum au maximum, sur l'échelle de la semaine
            sp.Children.Add(Title("7 JOURS", sub));
            double lo = double.MaxValue, hi = double.MinValue;
            foreach (var d in f.Days) { lo = Math.Min(lo, d.Min); hi = Math.Max(hi, d.Max); }
            double span = Math.Max(1, hi - lo);
            const double BarW = 120;
            for (int i = 0; i < f.Days.Count; i++)
            {
                var d = f.Days[i];
                var row = new Grid { Height = 30 };
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(92) });
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(30) });
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(40) });
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(36) });
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(BarW) });
                row.ColumnDefinitions.Add(new ColumnDefinition());
                string name = i == 0 ? "Aujourd'hui" : Fr.TextInfo.ToTitleCase(d.Date.ToString("dddd", Fr));
                Add(row, 0, new TextBlock { Text = name, FontSize = 13, Foreground = ink, VerticalAlignment = VerticalAlignment.Center });
                Add(row, 1, new TextBlock { Text = WeatherForecast.Symbol(d.Code, true), FontFamily = Symbols, FontSize = 15, Foreground = ink, VerticalAlignment = VerticalAlignment.Center });
                Add(row, 2, new TextBlock { Text = d.Rain >= 10 ? d.Rain + "%" : "", FontSize = 11, Foreground = new SolidColorBrush(RainBlue), VerticalAlignment = VerticalAlignment.Center });
                Add(row, 3, new TextBlock { Text = Math.Round(d.Min) + "°", FontSize = 13, Foreground = sub, VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 0, 8, 0) });
                var track = new Grid { Height = 5, VerticalAlignment = VerticalAlignment.Center };
                track.Children.Add(new Border { CornerRadius = new CornerRadius(2.5), Background = line });
                double a = (d.Min - lo) / span * BarW, b = (d.Max - lo) / span * BarW;
                track.Children.Add(new Border
                {
                    CornerRadius = new CornerRadius(2.5), HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(a, 0, 0, 0), Width = Math.Max(6, b - a),
                    Background = new LinearGradientBrush(Color.FromRgb(96, 190, 255), Color.FromRgb(255, 176, 64), 0)
                });
                Add(row, 4, track);
                Add(row, 5, new TextBlock { Text = Math.Round(d.Max) + "°", FontSize = 13, FontWeight = FontWeights.SemiBold, Foreground = ink, VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Right });
                sp.Children.Add(row);
                if (i < f.Days.Count - 1) sp.Children.Add(new Border { Height = 1, Background = line });
            }
            return sp;
        }

        static TextBlock Title(string text, Brush sub)
        {
            return new TextBlock { Text = text, FontSize = 10.5, FontWeight = FontWeights.SemiBold, Foreground = sub, Margin = new Thickness(0, 16, 0, 8) };
        }

        static void Add(Grid g, int col, FrameworkElement e) { Grid.SetColumn(e, col); g.Children.Add(e); }

        /// <summary>Une ligne de cases de même largeur.</summary>
        class UniformGrid2
        {
            public readonly Grid Root = new Grid();
            int next;
            public UniformGrid2(int n) { for (int i = 0; i < n; i++) Root.ColumnDefinitions.Add(new ColumnDefinition()); }
            public void Add(FrameworkElement e) { Grid.SetColumn(e, next++); Root.Children.Add(e); }
        }
    }
}
