using System;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Galet
{
    /// <summary>Mode de vérification « --capture dossier » : chaque page en image, fenêtre hors de l'écran, rien n'est enregistré dans les réglages.</summary>
    partial class LauncherWindow
    {
        bool capturing, captureModal;

        public void CaptureAllPages(string folder)
        {
            capturing = true;
            Sounds.Enabled = false;
            Directory.CreateDirectory(folder);
            WindowStartupLocation = WindowStartupLocation.Manual;
            ShowActivated = false; ShowInTaskbar = false;
            Left = -12000; Top = -12000; Width = 1480; Height = 908;
            Show();
            Wait(2500);
            foreach (var theme in new[] { "light", "fond", "dark" })
            {
                cfg.WallpaperLook = theme == "fond";
                cfg.Theme = theme == "light" ? "light" : "dark";
                SwitchTheme();
                foreach (var page in PageNames)
                {
                    GoTo(page);
                    Wait(700);
                    Snap(folder, theme + "-" + page);
                    var sv = pages[page] as ScrollViewer;
                    for (int i = 2; theme == "light" && sv != null && sv.VerticalOffset < sv.ScrollableHeight - 2 && i < 5; i++)
                    {
                        sv.ScrollToVerticalOffset(sv.VerticalOffset + sv.ViewportHeight - 60);
                        Wait(150);
                        Snap(folder, theme + "-" + page + i);
                    }
                }
            }
            CheckGestures(folder);
            captureModal = true;
            Ask("Réinitialiser les réglages ?", "Les applis épinglées, leur ordre et le fond d’écran reviennent à l’origine. Une sauvegarde est faite avant, tu pourras la restaurer ici.", true, "Réinitialiser");
            Toast("Fond appliqué", true, "Annuler", delegate { });
            Wait(600);
            Snap(folder, "dark-dialogue");
            CloseModal();
            Width = 1040; Height = 640;
            cfg.Theme = "light"; SwitchTheme();
            foreach (var page in new[] { "Library", "Dock" }) { GoTo(page); Wait(700); Snap(folder, "petit-" + page); }
            Width = 2560; Height = 1400;
            foreach (var page in new[] { "Library", "Widgets" }) { GoTo(page); Wait(700); Snap(folder, "grand-" + page); }
            // Milieu d'une transition : la scène et la navigation doivent bouger ensemble.
            Width = 1480; Height = 908; Wait(300);
            GoTo("Dock"); Wait(90);
            Snap(folder, "transition");
            Close();
        }

        static void Press(ButtonBase b)
        {
            var t = b as ToggleButton;
            if (t != null) t.IsChecked = !(b is RadioButton) ? t.IsChecked != true : true;
            b.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent, b));
        }

        static void Mouse1(UIElement el, RoutedEvent ev) { el.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice, Environment.TickCount, ev == MouseRightButtonUpEvent ? MouseButton.Right : MouseButton.Left) { RoutedEvent = ev }); }

        void SnapMenu(string folder, string name)
        {
            Wait(350);
            var menu = PresentationSource.CurrentSources.OfType<System.Windows.Interop.HwndSource>().Select(h => h.RootVisual as FrameworkElement).LastOrDefault(v => v != null && v.GetType().Name == "PopupRoot" && v.ActualWidth > 60);
            if (menu == null) { File.WriteAllText(Path.Combine(folder, name + "-absent.txt"), ""); return; }
            var rtb = new RenderTargetBitmap((int)menu.ActualWidth + 8, (int)menu.ActualHeight + 8, 96, 96, PixelFormats.Pbgra32);
            rtb.Render(menu);
            var enc = new PngBitmapEncoder();
            enc.Frames.Add(BitmapFrame.Create(rtb));
            using (var fs = File.Create(Path.Combine(folder, name + ".png"))) enc.Save(fs);
        }

        /// <summary>Passe par les mêmes gestes que l'utilisateur et note ce qui ne répond pas.</summary>
        void CheckGestures(string folder)
        {
            var log = new System.Text.StringBuilder();
            Action<string, bool> check = (what, ok) => log.AppendLine((ok ? "ok     " : "ÉCHEC  ") + what);
            GoTo("Library"); Wait(400);
            var grid = El<WrapPanel>("LibGrid");
            string was = selected;
            int active = cfg.Library.FindIndex(p => string.Equals(p, cfg.AnimatedWallpaper, StringComparison.OrdinalIgnoreCase));
            Mouse1(grid.Children[active == 4 ? 3 : 4], MouseLeftButtonDownEvent); Wait(900);
            check("choisir un fond", selected != was && El<Button>("BtnApply").IsVisible);
            Snap(folder, "geste-autre-fond");
            foreach (var ext in new[] { ".mp4", ".gif", ".zip" })
            {
                int at = cfg.Library.FindIndex(p => p.EndsWith(ext, StringComparison.OrdinalIgnoreCase) && CanFreeze(p) && WallStill.Of(cfg, p) == null);
                if (at < 0) { log.AppendLine("sans    figer " + ext); continue; }
                Mouse1(grid.Children[at], MouseLeftButtonDownEvent); Wait(900);
                string froze = selected;
                Press(El<Button>("BtnFreeze"));
                for (int i = 0; i < 80 && figShown < 0; i++) Wait(100);
                check("figer " + ext + " : première image", figing && figShown == 0 && El<Border>("FigeBar").IsVisible);
                if (figSource != null)
                {
                    int mid = figSource.Count / 2;
                    El<Slider>("FigeTime").Value = mid;
                    for (int i = 0; i < 80 && figShown != mid; i++) Wait(100);
                    Press(El<Button>("BtnFigeNext"));
                    for (int i = 0; i < 80 && figShown != mid + 1; i++) Wait(100);
                    check("figer " + ext + " : image " + (mid + 1) + " sur " + figSource.Count, figShown == mid + 1);
                    Wait(300); Snap(folder, "geste-figer" + ext.Replace('.', '-'));
                    Press(El<Button>("BtnFigeOk"));
                    for (int i = 0; i < 150 && figing; i++) Wait(100);
                    Wait(700);
                    string png = WallStill.Of(cfg, froze);
                    cfg.Save(); // la capture n'enregistre rien d'elle-même : on vérifie que l'image survit à une relecture
                    check("figer " + ext + " : image gardée", png != null && WallStill.Of(GaletConfig.Load(), froze) == png && !El<Border>("FigeBar").IsVisible && (string)El<Button>("BtnFreeze").Content == "Réanimer");
                    if (png != null) { var b = DecodeImage(png, 9999); log.AppendLine("       " + b.PixelWidth + " x " + b.PixelHeight); }
                    Snap(folder, "geste-fige" + ext.Replace('.', '-'));
                    Press(El<Button>("BtnFreeze")); Wait(700);
                    check("figer " + ext + " : réanimé", WallStill.Of(cfg, froze) == null && (string)El<Button>("BtnFreeze").Content == "Figer");
                }
                Press(El<Button>("BtnFreeze")); Wait(300); GoTo("Dock"); Wait(300);
                check("figer " + ext + " : changer de page annule", !figing);
                GoTo("Library"); Wait(400);
            }
            Mouse1(screens[screens.Count - 1].View, MouseLeftButtonDownEvent); Mouse1(screens[screens.Count - 1].View, MouseLeftButtonUpEvent); Wait(250);
            check("choisir un écran", cropScreen == screens.Count - 1);
            El<Slider>("CropZoom").Value = 1.8; Wait(400);
            check("zoomer", Math.Abs(CropTarget.Crop.Zoom - 1.8) < 0.01 && El<Button>("BtnCropAuto").IsVisible);
            Snap(folder, "geste-zoom");
            Press(El<Button>("BtnCropAuto")); Wait(100);
            check("recadrage automatique", CropTarget.Auto);
            El<TextBox>("LibSearch").Text = "zzz"; Wait(350);
            check("recherche sans résultat", El<StackPanel>("LibEmpty").IsVisible);
            Snap(folder, "geste-vide");
            Press(El<Button>("BtnEmpty")); Wait(350);
            check("tout afficher", grid.Children.Count == cfg.Library.Count);
            captureModal = true;
            ShowProperties(selected); Wait(400); Snap(folder, "geste-details"); CloseModal(); captureModal = false;
            Press(El<Button>("BtnMore")); SnapMenu(folder, "geste-menu");
            GoTo("Dock"); Wait(400);
            double zoom = cfg.Magnification;
            Press(El<CheckBox>("TglZoom")); check("loupe coupée", (cfg.Magnification > 0) != (zoom > 0));
            Press(El<CheckBox>("TglZoom")); check("loupe rétablie à sa force", Math.Abs(cfg.Magnification - zoom) < 0.001);
            int before = cfg.Pinned.Count;
            Press(El<Button>("BtnNewDockFolder")); Press(El<Button>("BtnNewDockFolder"));
            check("dossiers créés dans le dock", cfg.Pinned.Count == before + 2 && cfg.Pinned.Last().IsFolder() && cfg.Pinned.Last().Name != cfg.Pinned[before].Name);
            bool pv = cfg.WindowPreviews;
            Press(El<CheckBox>("TglPreviews")); check("aperçus coupés", cfg.WindowPreviews != pv);
            Press(El<CheckBox>("TglPreviews")); check("aperçus remis", cfg.WindowPreviews == pv);
            var off = GaletConfig.Load(); check("sons, démarrage et Win + V automatiques", off.UiSounds && off.StartWithWindows && off.ClipboardHistory);
            GoTo("Widgets"); Wait(400);
            bool isl = cfg.Island;
            Press(El<CheckBox>("TglIsland")); check("encoche coupée", cfg.Island != isl);
            Press(El<CheckBox>("TglIsland")); check("encoche remise", cfg.Island == isl);
            if (!cfg.Island) Press(El<CheckBox>("TglIsland"));
            Press(El<ToggleButton>("IslandFold")); Wait(500); check("encoche : détails dépliés", El<Slider>("IslandSizeSlider").IsVisible);
            El<Slider>("IslandSizeSlider").Value = 1.3; El<Slider>("IslandWidthSlider").Value = 1.2; El<RadioButton>("IslandPill").IsChecked = true; Wait(300);
            check("encoche : taille, largeur, forme", cfg.IslandSize == 1.3 && cfg.IslandWidth == 1.2 && cfg.IslandShape == "pilule" && El<TextBlock>("IslandSizeValue").Text == "130 %");
            Snap(folder, "geste-encoche");
            Press(El<ToggleButton>("IslandFold")); Wait(500); check("encoche : détails repliés", !El<Slider>("IslandSizeSlider").IsVisible);
            El<RadioButton>("IslandNotch").IsChecked = true; El<Slider>("IslandSizeSlider").Value = 1; El<Slider>("IslandWidthSlider").Value = 1; Wait(300);
            bool run = cfg.ShowRunningApps;
            Press(El<CheckBox>("TglRunning")); check("applis ouvertes masquées", cfg.ShowRunningApps != run);
            Press(El<CheckBox>("TglRunning")); check("applis ouvertes rétablies", cfg.ShowRunningApps == run);
            GoTo("Home"); Wait(300);
            GoTo("Widgets"); Wait(400);
            foreach (var n in new[] { "TglWWeather", "TglWSystem", "TglWNetwork", "TglWDevices" }) if (El<CheckBox>(n).IsChecked != true) Press(El<CheckBox>(n));
            Wait(700);
            check("météo : ville affichée", El<Grid>("CityRow").IsVisible);
            Snap(folder, "geste-widgets");
            captureModal = true; Press(El<Button>("BtnCursor")); Wait(500); Snap(folder, "geste-curseur"); CloseModal(); captureModal = false; Wait(300);
            GoTo("Home"); Wait(400);
            Press(El<Button>("BtnOptions")); SnapMenu(folder, "geste-menu-options");
            Press(El<Button>("BtnRestoreBackup")); SnapMenu(folder, "geste-menu-sauvegardes");
            // Deux fonds, deux couleurs : chacun doit retrouver la sienne.
            var two = cfg.Library.Where(p => File.Exists(p)).Take(3).ToList();
            if (two.Count == 3)
            {
                cfg.WallpaperLooks.Clear();
                Apply(two[0], false); cfg.AccentColor = "#FF2D55"; cfg.IconStyle = "mono"; Save();
                Apply(two[1], false);
                check("fond sans couleur choisie : couleurs du fond", cfg.AccentColor == Accent.WallpaperSetting);
                cfg.AccentColor = "#34C759"; cfg.IconStyle = "tinted"; Save();
                Apply(two[0], false); GoTo("Dock"); Wait(500);
                check("couleurs du 1er fond retrouvées", cfg.AccentColor == "#FF2D55" && cfg.IconStyle == "mono" && El<RadioButton>("IconMono").IsChecked == true && El<TextBlock>("AccentName").Text == "Rose");
                Snap(folder, "geste-couleurs-1");
                Apply(two[1], false); Wait(500);
                check("couleurs du 2e fond retrouvées", cfg.AccentColor == "#34C759" && cfg.IconStyle == "tinted" && El<TextBlock>("AccentName").Text == "Vert");
                Snap(folder, "geste-couleurs-2");
                var copy = new System.Web.Script.Serialization.JavaScriptSerializer();
                var again = copy.Deserialize<GaletConfig>(copy.Serialize(cfg));
                again.AnimatedWallpaper = two[0]; again.FollowWallpaper();
                check("couleurs gardées après relance", again.AccentColor == "#FF2D55" && again.IconStyle == "mono");
            }
            // La pipette : la couleur prise doit être celle du fond à cet endroit, et le dock doit la porter.
            GoTo("Dock"); Wait(900);
            StartPicking(); Wait(400);
            check("pipette ouverte", picking && pickBar.IsVisible);
            var scr = screens[0];
            PickAt(scr, new Point(scr.Place.Width * .5, scr.Place.Height * .12)); string high = Hex(pickedColor);
            PickAt(scr, new Point(scr.Place.Width * .3, scr.Place.Height * .93)); string low = Hex(pickedColor);
            check("deux endroits, deux couleurs : " + high + " " + low, high != low);
            PickAt(scr, new Point(scr.Place.Width * .62, scr.Place.Height * .5)); Wait(200);
            Snap(folder, "geste-pipette");
            var want = pickedColor;
            TakePicked(); Wait(500);
            check("couleur prise par le dock", !picking && cfg.AccentColor == Hex(want) && El<TextBlock>("AccentName").Text == "Ma couleur" && cfg.WallpaperLooks[cfg.LookOwner].StartsWith(Hex(want)));
            check("couleur trop sombre éclaircie", Accent.Get("#050505", true).R > 80 && Accent.Get("#40C0A0", true) == Color.FromRgb(0x40, 0xC0, 0xA0));
            Snap(folder, "geste-pipette-prise");
            StartPicking(); GoTo("Home"); Wait(700);
            check("changer de page ferme la pipette", !picking && dock.Opacity > .9 && !pickBar.IsVisible && !loupe.IsVisible);

            // Thème « Fond » : lisible avec n'importe quel fond ?
            cfg.WallpaperLook = true; cfg.Theme = "dark";
            double worst = 99, worstSub = 99, worstFill = 99;
            Func<string, Color> tok = n => ((SolidColorBrush)Resources[n]).Color;
            for (int hue = 0; hue < 360; hue += 30)
            {
                testColors = new[] { Accent.FromHsv(hue, .85, .95), Accent.FromHsv((hue + 150) % 360, .8, .95), Accent.FromHsv((hue + 60) % 360, .8, .95) };
                SwitchTheme();
                worst = Math.Min(worst, Look.Contrast(tok("Ink"), tok("Panel")));
                worstSub = Math.Min(worstSub, Look.Contrast(tok("SubInk"), tok("Panel")));
                worstFill = Math.Min(worstFill, Look.Contrast(tok("OnFill"), tok("Fill")));
                if (hue == 60 || hue == 120 || hue == 330) { Wait(500); Snap(folder, "fond-teinte-" + hue); }
            }
            testColors = null;
            check("thème Fond lisible, 12 teintes (" + worst.ToString("0.0") + " / " + worstSub.ToString("0.0") + " / " + worstFill.ToString("0.0") + ")", worst >= 7 && worstSub >= 4.5 && worstFill >= 4.5);
            cfg.WallpaperLook = false; SwitchTheme(); Wait(300);
            File.WriteAllText(Path.Combine(folder, "gestes.txt"), log.ToString());
            cfg = GaletConfig.Load();
            LoadIntoUi();
        }

        void Snap(string folder, string name)
        {
            var rtb = new RenderTargetBitmap((int)ui.ActualWidth, (int)ui.ActualHeight, 96, 96, PixelFormats.Pbgra32);
            rtb.Render(ui);
            var enc = new PngBitmapEncoder();
            enc.Frames.Add(BitmapFrame.Create(rtb));
            using (var fs = File.Create(Path.Combine(folder, name + ".png"))) enc.Save(fs);
        }
    }
}
