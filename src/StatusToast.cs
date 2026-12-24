using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Effects;

namespace Galet
{
    /// <summary>Petite notification flottante (en bas de l'écran principal) avec une barre de progression.</summary>
    class StatusToast
    {
        readonly Window win;
        readonly Border bar;
        readonly TextBlock percent;
        const double BarWidth = 260;

        public StatusToast(string message)
        {
            bool dark = true;
            try
            {
                using (var k = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize"))
                {
                    object v = k == null ? null : k.GetValue("AppsUseLightTheme");
                    dark = !(v is int && (int)v == 1);
                }
            }
            catch { }
            var ink = dark ? Color.FromRgb(242, 242, 247) : Color.FromRgb(28, 28, 34);

            percent = new TextBlock { Foreground = new SolidColorBrush(Color.FromArgb(160, ink.R, ink.G, ink.B)), FontSize = 12, Margin = new Thickness(10, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center, Text = "0 %" };
            bar = new Border { Width = 0, Height = 4, CornerRadius = new CornerRadius(2), Background = new SolidColorBrush(dark ? Color.FromRgb(138, 180, 255) : Color.FromRgb(47, 107, 255)), HorizontalAlignment = HorizontalAlignment.Left };
            var track = new Border { Width = BarWidth, Height = 4, CornerRadius = new CornerRadius(2), Background = new SolidColorBrush(Color.FromArgb(40, ink.R, ink.G, ink.B)), Child = bar };

            var row = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 10, 0, 0) };
            row.Children.Add(track);
            row.Children.Add(percent);

            var stack = new StackPanel();
            stack.Children.Add(new TextBlock { Text = message, Foreground = new SolidColorBrush(ink), FontSize = 13.5, FontWeight = FontWeights.SemiBold });
            stack.Children.Add(new TextBlock { Text = "Une seule fois : la version convertie est gardée pour les prochains démarrages.", Foreground = new SolidColorBrush(Color.FromArgb(160, ink.R, ink.G, ink.B)), FontSize = 12, Margin = new Thickness(0, 3, 0, 0) });
            stack.Children.Add(row);

            var card = new Border
            {
                Margin = new Thickness(24), Padding = new Thickness(18, 14, 18, 16), CornerRadius = new CornerRadius(14),
                Background = new SolidColorBrush(dark ? Color.FromArgb(245, 36, 36, 46) : Color.FromArgb(245, 249, 249, 251)),
                BorderBrush = new SolidColorBrush(dark ? Color.FromArgb(26, 255, 255, 255) : Color.FromArgb(20, 0, 0, 0)), BorderThickness = new Thickness(1),
                Effect = new DropShadowEffect { BlurRadius = 24, ShadowDepth = 6, Direction = 270, Opacity = .25 },
                Child = stack
            };
            TextOptions.SetTextFormattingMode(card, TextFormattingMode.Display);

            win = new Window
            {
                WindowStyle = WindowStyle.None, AllowsTransparency = true, Background = Brushes.Transparent, ResizeMode = ResizeMode.NoResize,
                ShowInTaskbar = false, Topmost = true, ShowActivated = false, SizeToContent = SizeToContent.WidthAndHeight,
                Content = card, FontFamily = new FontFamily("Segoe UI Variable Text, Segoe UI"), Title = "Galet"
            };
            win.Loaded += delegate
            {
                var wa = SystemParameters.WorkArea;
                win.Left = wa.Left + (wa.Width - win.ActualWidth) / 2;
                win.Top = wa.Bottom - win.ActualHeight - 10;
            };
        }

        public void Show() { win.Show(); }

        public void SetProgress(double p)
        {
            p = Math.Max(0, Math.Min(100, p));
            bar.Width = BarWidth * p / 100;
            percent.Text = Math.Round(p) + " %";
        }

        public void Close() { try { win.Close(); } catch { } }
    }
}
