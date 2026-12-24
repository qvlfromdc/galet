using System;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace Galet
{
    /// <summary>Page « Apparence » : couleur d'accent, style des icônes (avec aperçu) et pastilles de notification.</summary>
    partial class LauncherWindow
    {
        void WireAppearance()
        {
            foreach (var n in new[] { "IconDefault", "IconDark", "IconTinted", "IconClear", "IconMono" })
            {
                var rb = El<RadioButton>(n);
                rb.Checked += delegate
                {
                    if (loading) return;
                    cfg.IconStyle = (string)rb.Tag;
                    Save();
                };
            }
            // Le style s'applique aussi au bureau, automatiquement (« Origine » remet les icônes d'origine).
            El<Button>("BtnPublicIcons").Click += delegate { AllowPublicDesktop(); };
        }

        static string PublicDesktop { get { return Environment.GetFolderPath(Environment.SpecialFolder.CommonDesktopDirectory); } }

        /// <summary>Les raccourcis posés par les installateurs sont dans le bureau commun, protégé :
        /// on demande une fois à Windows (fenêtre administrateur) d'autoriser ton compte à les modifier.</summary>
        void AllowPublicDesktop()
        {
            if (Ask("Autoriser les raccourcis communs ?", "Certains raccourcis (jeux, Adobe…) sont dans un dossier protégé de Windows. Windows va te demander une autorisation administrateur, une seule fois, pour que ton compte puisse changer leur icône.\n\n" + PublicDesktop, false, "Continuer") != 0) return;
            try
            {
                string user = Environment.UserDomainName + "\\" + Environment.UserName;
                var psi = new System.Diagnostics.ProcessStartInfo("icacls.exe", "\"" + PublicDesktop + "\" /grant \"" + user + "\":(OI)(CI)M /T")
                {
                    Verb = "runas", UseShellExecute = true, WindowStyle = System.Diagnostics.ProcessWindowStyle.Hidden
                };
                using (var p = System.Diagnostics.Process.Start(psi)) p.WaitForExit(20000);
                Save(); // le dock réessaie tout de suite
                Toast("Raccourcis communs inclus", true);
                LoadAppearance();
            }
            catch (System.ComponentModel.Win32Exception) { Toast("Autorisation refusée : les raccourcis communs gardent leur icône"); }
        }

        static bool CanWritePublicDesktop()
        {
            try
            {
                string test = System.IO.Path.Combine(PublicDesktop, ".galet-test");
                System.IO.File.WriteAllText(test, "");
                System.IO.File.Delete(test);
                return true;
            }
            catch { return false; }
        }

        void LoadAppearance()
        {
            string s = cfg.IconStyle ?? "default";
            El<RadioButton>(s == "dark" ? "IconDark" : s == "tinted" ? "IconTinted" : s == "clear" ? "IconClear" : s == "mono" ? "IconMono" : "IconDefault").IsChecked = true;
            bool canPublic = CanWritePublicDesktop();
            int publicCount = System.IO.Directory.Exists(PublicDesktop)
                ? System.IO.Directory.GetFiles(PublicDesktop, "*.lnk").Length + System.IO.Directory.GetFiles(PublicDesktop, "*.url").Length : 0;
            El<StackPanel>("PublicIconsRow").Visibility = canPublic || publicCount == 0 ? Visibility.Collapsed : Visibility.Visible;
            El<TextBlock>("PublicIconsNote").Text = publicCount + (publicCount > 1 ? " raccourcis installés pour tous les comptes demandent" : " raccourci installé pour tous les comptes demande") + " une autorisation administrateur.";
            BuildSwatches();
        }

        /// <summary>Pastilles de couleur : Auto (Windows) puis les couleurs proposées.</summary>
        void BuildSwatches()
        {
            var panel = El<Panel>("AccentSwatches");
            panel.Children.Clear();
            panel.Children.Add(Swatch(Accent.WallpaperSetting, "Couleurs du fond d'écran", Accent.Get(Accent.WallpaperSetting, false), false));
            panel.Children.Add(Swatch("auto", "Auto (couleur de Windows)", Accent.Get("auto", false), true));
            foreach (var p in Accent.Presets)
                panel.Children.Add(Swatch(p[1], p[0], (Color)ColorConverter.ConvertFromString(p[1]), false));
            if (Accent.IsCustom(cfg.AccentColor)) cfg.CustomAccent = cfg.AccentColor; // chaque fond peut avoir la sienne
            if (Accent.IsCustom(cfg.CustomAccent)) panel.Children.Add(Swatch(cfg.CustomAccent, "Ma couleur", (Color)ColorConverter.ConvertFromString(cfg.CustomAccent), false));
            panel.Children.Add(PipetteButton());
            string now = cfg.AccentColor ?? "auto";
            var preset = Accent.Presets.FirstOrDefault(p => string.Equals(p[1], now, StringComparison.OrdinalIgnoreCase));
            El<TextBlock>("AccentName").Text = now == Accent.WallpaperSetting ? "Fond d’écran" : preset != null ? preset[0] : now == "auto" ? "Windows" : "Ma couleur";
        }

        /// <summary>Dernière case : prendre une couleur dans le fond affiché à gauche.</summary>
        FrameworkElement PipetteButton()
        {
            var glyph = new TextBlock { Text = "\uEF3C", FontFamily = Look.Icons, FontSize = 12, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
            glyph.SetResourceReference(TextBlock.ForegroundProperty, picking ? "OnFill" : "Ink");
            var b = new Border { Width = 27, Height = 27, CornerRadius = new CornerRadius(13.5), Margin = new Thickness(0, 4, 0, 4), HorizontalAlignment = HorizontalAlignment.Center, Cursor = Cursors.Hand, Child = glyph, ToolTip = "Pipette : prendre une couleur dans ton fond" };
            string rest = picking ? "Fill" : "Control", over = picking ? "FillHover" : "ControlHover";
            b.SetResourceReference(Border.BackgroundProperty, rest);
            b.MouseEnter += delegate { b.SetResourceReference(Border.BackgroundProperty, over); };
            b.MouseLeave += delegate { b.SetResourceReference(Border.BackgroundProperty, rest); };
            b.MouseLeftButtonUp += delegate { StartPicking(); };
            return b;
        }

        FrameworkElement Swatch(string value, string name, Color color, bool isAuto)
        {
            bool selected = string.Equals(cfg.AccentColor ?? "auto", value, StringComparison.OrdinalIgnoreCase);
            var dot = new Border
            {
                Width = 19, Height = 19, CornerRadius = new CornerRadius(9.5), Background = new SolidColorBrush(color),
                Child = isAuto ? new TextBlock { Text = "A", Foreground = Brushes.White, FontWeight = FontWeights.SemiBold, FontSize = 10.5, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center } : null
            };
            if (value == Accent.WallpaperSetting)
            {
                // Pastille « fond d'écran » : les trois couleurs tirées du fond, en dégradé.
                var wp = Accent.WallpaperColors();
                var g = new LinearGradientBrush { StartPoint = new Point(0, 0), EndPoint = new Point(1, 1) };
                if (wp != null) { g.GradientStops.Add(new GradientStop(wp[0], 0)); g.GradientStops.Add(new GradientStop(wp[2], 0.5)); g.GradientStops.Add(new GradientStop(wp[1], 1)); }
                else { g.GradientStops.Add(new GradientStop(color, 0)); g.GradientStops.Add(new GradientStop(Accent.Mix(color, Colors.White, 0.4), 1)); }
                dot.Background = g;
                dot.Child = new TextBlock { Text = "", FontFamily = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"), FontSize = 10, Foreground = Brushes.White, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
            }
            var ring = new Border
            {
                Width = 27, Height = 27, CornerRadius = new CornerRadius(13.5), Margin = new Thickness(0, 4, 0, 4), HorizontalAlignment = HorizontalAlignment.Center,
                BorderThickness = new Thickness(2), BorderBrush = selected ? (Brush)Resources["Ink"] : Brushes.Transparent,
                Background = Brushes.Transparent, Child = dot, Cursor = Cursors.Hand, ToolTip = name
            };
            ring.MouseEnter += delegate { if (!selected) ring.BorderBrush = (Brush)Resources["Track"]; };
            ring.MouseLeave += delegate { if (!selected) ring.BorderBrush = Brushes.Transparent; };
            ring.MouseLeftButtonUp += delegate
            {
                if (picking) StopPicking();
                cfg.AccentColor = value;
                Save();
                Sounds.Play(Sounds.Tick);
                BuildSwatches();
            };
            return ring;
        }
    }
}
