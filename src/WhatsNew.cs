using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Effects;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace Galet
{
    /// <summary>
    /// Fenêtre « Nouveautés », montrée une fois après une mise à jour. Le texte vient de ressources\nouveautes.txt :
    /// une ligne « # numéro | date » par version, puis « Titre : phrase ». Qui a sauté une version voit aussi ses nouveautés.
    /// </summary>
    static class WhatsNew
    {
        internal class Release { public long Number; public string Date; public List<string[]> Items = new List<string[]>(); }

        static Window open;
        static string SeenFile { get { return Path.Combine(GaletConfig.Folder, "version-vue.txt"); } }

        internal static List<Release> Parse(string text)
        {
            var all = new List<Release>();
            foreach (var raw in text.Replace("\r", "").Split('\n'))
            {
                string line = raw.Trim();
                if (line.Length == 0) continue;
                if (line[0] == '#')
                {
                    var p = line.Substring(1).Split('|');
                    long n; long.TryParse(p[0].Trim(), out n);
                    all.Add(new Release { Number = n, Date = p.Length > 1 ? p[1].Trim() : "" });
                }
                else if (all.Count > 0)
                {
                    int cut = line.IndexOf(" : ", StringComparison.Ordinal);
                    all[all.Count - 1].Items.Add(cut < 0 ? new[] { line, "" } : new[] { line.Substring(0, cut), line.Substring(cut + 3) });
                }
            }
            return all.OrderByDescending(r => r.Number).ToList();
        }

        static List<Release> All()
        {
            using (var s = Assembly.GetExecutingAssembly().GetManifestResourceStream("nouveautes.txt"))
                return s == null ? new List<Release>() : Parse(new StreamReader(s, Encoding.UTF8).ReadToEnd());
        }

        /// <summary>Ce qu'il faut montrer selon la dernière version vue. Première installation (« neuf ») : rien.</summary>
        internal static List<Release> Since(List<Release> all, string seen, string current)
        {
            seen = (seen ?? "").Trim();
            if (seen == "neuf" || seen == current) return new List<Release>();
            long n; long.TryParse(seen, out n);
            // Venu d'une version d'avant cette fenêtre : seulement les dernières nouveautés.
            return n == 0 ? all.Take(1).ToList() : all.Where(r => r.Number > n).Take(4).ToList();
        }

        /// <summary>Au démarrage du dock : montre les nouveautés si la version a changé, une fois l'écran libre.</summary>
        public static void AfterUpdate()
        {
            string seen = null;
            try { if (File.Exists(SeenFile)) seen = File.ReadAllText(SeenFile); } catch { }
            if (seen != null && seen.Trim() == Updater.Version) return;
            var list = Since(All(), seen, Updater.Version);
            if (list.Count == 0) { Remember(); return; }
            var t = new DispatcherTimer { Interval = TimeSpan.FromSeconds(3) };
            t.Tick += delegate
            {
                if (FullscreenWatch.Monitor != IntPtr.Zero) return; // jeu, film : plus tard
                t.Stop();
                try { Show(list); Remember(); } catch (Exception ex) { Log.Write("Nouveautés : " + ex.Message); }
            };
            t.Start();
        }

        static void Remember() { try { File.WriteAllText(SeenFile, Updater.Version); } catch { } }

        static void Show(List<Release> list)
        {
            if (open != null) return;
            open = Build(list, DesktopIcons.IsDark(), Accent.Get(Shell.Cfg.AccentColor, DesktopIcons.IsDark()));
            open.Closed += delegate { open = null; };
            open.Show();
            open.Activate();
        }

        internal static Window Build(List<Release> list, bool dark, Color accent)
        {
            var inkColor = dark ? Color.FromRgb(244, 244, 248) : Color.FromRgb(26, 26, 32);
            var ink = new SolidColorBrush(inkColor);
            var sub = new SolidColorBrush(Color.FromArgb(185, inkColor.R, inkColor.G, inkColor.B));
            double lum = (accent.R * .299 + accent.G * .587 + accent.B * .114) / 255;

            var head = new StackPanel { Margin = new Thickness(0, 0, 0, 20) };
            using (var s = Assembly.GetExecutingAssembly().GetManifestResourceStream("logo.png"))
                if (s != null)
                {
                    var logo = BitmapFrame.Create(s, BitmapCreateOptions.None, BitmapCacheOption.OnLoad);
                    var img = new Image { Source = logo, Width = 52, Height = 52, HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 0, 0, 14), Clip = new RectangleGeometry(new Rect(0, 0, 52, 52), 12, 12) };
                    RenderOptions.SetBitmapScalingMode(img, BitmapScalingMode.HighQuality);
                    head.Children.Add(img);
                }
            head.Children.Add(new TextBlock { Text = "Nouveautés de Galet", FontSize = 25, FontWeight = FontWeights.SemiBold, Foreground = ink, FontFamily = new FontFamily("Segoe UI Variable Display, Segoe UI") });

            var news = new StackPanel();
            foreach (var r in list)
            {
                news.Children.Add(new TextBlock { Text = r.Date, FontSize = 13, Foreground = sub, Margin = new Thickness(0, 0, 0, 12) });
                foreach (var i in r.Items)
                {
                    news.Children.Add(new TextBlock { Text = i[0], FontSize = 15, FontWeight = FontWeights.SemiBold, Foreground = ink, TextWrapping = TextWrapping.Wrap });
                    news.Children.Add(new TextBlock { Text = i[1], FontSize = 14, LineHeight = 20, Foreground = sub, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 2, 0, 15) });
                }
            }
            var scroll = new ScrollViewer { Content = news, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, MaxHeight = Math.Max(200, SystemParameters.WorkArea.Height - 340), Focusable = false };

            Window w = null;
            var face = new Border
            {
                CornerRadius = new CornerRadius(11), Background = new SolidColorBrush(accent), Padding = new Thickness(0, 11, 0, 12),
                Child = new TextBlock { Text = "Continuer", FontSize = 14.5, FontWeight = FontWeights.SemiBold, HorizontalAlignment = HorizontalAlignment.Center, Foreground = lum > .55 ? Brushes.Black : Brushes.White }
            };
            var button = new Button
            {
                Content = face, HorizontalContentAlignment = HorizontalAlignment.Stretch, Cursor = Cursors.Hand, IsDefault = true, IsCancel = true, Margin = new Thickness(0, 8, 0, 0),
                Template = new ControlTemplate(typeof(Button)) { VisualTree = new FrameworkElementFactory(typeof(ContentPresenter)) }
            };
            System.Windows.Automation.AutomationProperties.SetName(button, "Continuer");
            button.MouseEnter += delegate { face.Opacity = .88; };
            button.MouseLeave += delegate { face.Opacity = 1; };
            button.Click += delegate { w.Close(); };

            var body = new StackPanel();
            body.Children.Add(head); body.Children.Add(scroll); body.Children.Add(button);
            var card = new Border
            {
                Width = 440, Margin = new Thickness(34, 26, 34, 42), Padding = new Thickness(30, 28, 30, 28), CornerRadius = new CornerRadius(26),
                Background = new SolidColorBrush(dark ? Color.FromRgb(32, 32, 38) : Color.FromRgb(252, 252, 254)),
                BorderBrush = new SolidColorBrush(dark ? Color.FromArgb(48, 255, 255, 255) : Color.FromArgb(26, 0, 0, 0)), BorderThickness = new Thickness(1), Child = body
            };
            var shell = new Grid();
            shell.Children.Add(new Border { Margin = card.Margin, CornerRadius = card.CornerRadius, Background = Brushes.Black, Opacity = .34, Effect = new BlurEffect { Radius = 34 }, RenderTransform = new TranslateTransform(0, 10), IsHitTestVisible = false });
            shell.Children.Add(card);
            var scale = new ScaleTransform(.94, .94);
            shell.RenderTransformOrigin = new Point(.5, .5); shell.RenderTransform = scale; shell.Opacity = 0;

            w = new Window
            {
                WindowStyle = WindowStyle.None, AllowsTransparency = true, Background = Brushes.Transparent, ResizeMode = ResizeMode.NoResize, ShowInTaskbar = false, Topmost = true,
                SizeToContent = SizeToContent.WidthAndHeight, WindowStartupLocation = WindowStartupLocation.CenterScreen, Title = "Galet — Nouveautés",
                FontFamily = new FontFamily("Segoe UI Variable Text, Segoe UI"), Content = shell
            };
            card.MouseLeftButtonDown += delegate { try { w.DragMove(); } catch { } };
            w.Loaded += delegate
            {
                var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
                shell.BeginAnimation(UIElement.OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(220)));
                scale.BeginAnimation(ScaleTransform.ScaleXProperty, new DoubleAnimation(.94, 1, TimeSpan.FromMilliseconds(320)) { EasingFunction = ease });
                scale.BeginAnimation(ScaleTransform.ScaleYProperty, new DoubleAnimation(.94, 1, TimeSpan.FromMilliseconds(320)) { EasingFunction = ease });
            };
            return w;
        }
    }
}
