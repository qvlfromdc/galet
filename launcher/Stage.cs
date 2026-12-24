using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using System.Windows.Threading;
using Path = System.IO.Path;

namespace Galet
{
    /// <summary>Le fond montré sur la scène : image nette, version minuscule (pour le verre dépoli) et proportions réelles du fond.</summary>
    sealed class StagePicture
    {
        public ImageSource Full, Tiny;
        public double Aspect;
    }

    /// <summary>Un écran du PC dessiné sur la scène : cadre noir, fond cadré, calque d'aperçu, anneau de sélection.</summary>
    sealed class ScreenView
    {
        public Native.RECT Mon;
        public bool Primary, Shown, Auto = true;
        public WallCrop Crop = new WallCrop();
        public Rect Place;
        public readonly Grid Root = new Grid { Visibility = Visibility.Collapsed, Opacity = 0 };
        public readonly Canvas View = new Canvas { ClipToBounds = true };
        public readonly Image Front = new Image { Stretch = Stretch.Fill }, Back = new Image { Stretch = Stretch.Fill };
        public readonly Canvas Layer = new Canvas { IsHitTestVisible = false };
        public readonly Border Ring = new Border { BorderThickness = new Thickness(2), Margin = new Thickness(-11), CornerRadius = new CornerRadius(22), Opacity = 0, IsHitTestVisible = false };
        public readonly TextBlock Label = new TextBlock { FontSize = 13, Margin = new Thickness(0, -32, 0, 0), VerticalAlignment = VerticalAlignment.Top, IsHitTestVisible = false };
        public readonly ScaleTransform Scale = new ScaleTransform();
        public readonly TranslateTransform Move = new TranslateTransform();

        public double Aspect { get { return (double)(Mon.right - Mon.left) / Math.Max(1, Mon.bottom - Mon.top); } }

        public ScreenView()
        {
            var shadow = new Border { Margin = new Thickness(-5), CornerRadius = new CornerRadius(17), Effect = new DropShadowEffect { BlurRadius = 36, ShadowDepth = 16, Direction = 270, Opacity = .28 } };
            shadow.SetResourceReference(Border.BackgroundProperty, "Bezel");
            var bezel = new Border { Margin = new Thickness(-6), CornerRadius = new CornerRadius(18), BorderThickness = new Thickness(1) };
            bezel.SetResourceReference(Border.BackgroundProperty, "Bezel");
            bezel.SetResourceReference(Border.BorderBrushProperty, "BezelLine");
            View.SetResourceReference(Panel.BackgroundProperty, "Skeleton");
            Ring.SetResourceReference(Border.BorderBrushProperty, "Accent");
            RenderOptions.SetBitmapScalingMode(Front, BitmapScalingMode.HighQuality);
            RenderOptions.SetBitmapScalingMode(Back, BitmapScalingMode.HighQuality);
            View.Children.Add(Back); View.Children.Add(Front); View.Children.Add(Layer);
            foreach (UIElement el in new UIElement[] { shadow, bezel, View, Ring, Label }) Root.Children.Add(el);
            Root.RenderTransform = new TransformGroup { Children = { Scale, Move } };
        }

        public void PlaceImage(double aspect)
        {
            if (!(aspect > 0) || Place.Width <= 0) return;
            var r = WallCrop.Place(Crop, aspect, Place.Width, Place.Height);
            Front.Width = r.Width; Front.Height = r.Height;
            Canvas.SetLeft(Front, r.X); Canvas.SetTop(Front, r.Y);
        }
    }

    /// <summary>La scène : elle montre en direct ce que changent les réglages de la page ouverte.</summary>
    partial class LauncherWindow
    {
        readonly List<ScreenView> screens = new List<ScreenView>();
        readonly Dictionary<string, StagePicture> pictures = new Dictionary<string, StagePicture>(StringComparer.OrdinalIgnoreCase);
        readonly List<string> pictureOrder = new List<string>();
        readonly Worker pictureWorker = new Worker("Images de la scène"), thumbWorker = new Worker("Vignettes");
        readonly DockPreview dock = new DockPreview();
        StagePicture picture;
        string stageKey, pageOnStage;
        bool stageQueued;
        List<AppWindow> openWindows;
        DateTime openWindowsAt;

        void WireStage()
        {
            var area = El<Grid>("StageArea");
            area.SizeChanged += delegate { LayoutStage(false); };
            BuildScreens();
            EventHandler changed = delegate { Dispatcher.BeginInvoke(new Action(() => { BuildScreens(); LayoutStage(false); RefreshStage(); })); };
            Microsoft.Win32.SystemEvents.DisplaySettingsChanged += changed;
            Closed += delegate { Microsoft.Win32.SystemEvents.DisplaySettingsChanged -= changed; };
        }

        void BuildScreens()
        {
            var host = El<Canvas>("Stage");
            host.Children.Clear();
            screens.Clear();
            stageKey = null; picture = null;
            var all = Monitors.All();
            if (all.Count == 0) all.Add(new Native.RECT { right = 1920, bottom = 1080 });
            for (int i = 0; i < all.Count; i++)
            {
                var s = new ScreenView { Mon = all[i], Primary = i == 0 };
                s.Label.Text = all.Count == 1 ? "Ton écran" : i == 0 ? "Écran principal" : all.Count == 2 ? "Écran secondaire" : "Écran " + (i + 1);
                WirePickerOn(s);
                WireCropOn(s, i);
                screens.Add(s);
                host.Children.Add(s.Root);
            }
            cropScreen = screens.Count > 1 ? 1 : 0; // en général, c'est l'écran secondaire qu'on vient régler
            if (dock.Parent != null) ((Panel)dock.Parent).Children.Remove(dock);
            screens[0].View.Children.Add(dock);
            pageOnStage = null;
        }

        static bool WholeDesk(string page) { return page == "Library" || page == "Home"; }

        // ------------------------------------------------------------------ Disposition des écrans

        /// <summary>Place les écrans comme sur le bureau (Fonds, Général) ou cadre l'écran principal (autres pages).
        /// En changeant de page, les écrans glissent de leur ancienne place à la nouvelle, sans recalculer l'image.</summary>
        void LayoutStage(bool animate)
        {
            var area = El<Grid>("StageArea");
            double aw = area.ActualWidth, ah = area.ActualHeight;
            if (aw < 100 || ah < 100 || screens.Count == 0 || currentPage == null) return;
            bool whole = WholeDesk(currentPage);
            var shown = whole ? screens : screens.Take(1).ToList();
            double side = Math.Max(34, aw * 0.052), top = whole ? 110 : 92, bottom = currentPage == "Library" ? 182 : 112;
            var box = new Rect(side, top, Math.Max(50, aw - side * 2), Math.Max(50, ah - top - bottom));

            double minX = shown.Min(s => s.Mon.left), minY = shown.Min(s => s.Mon.top), maxX = shown.Max(s => s.Mon.right), maxY = shown.Max(s => s.Mon.bottom);
            Func<ScreenView, int> col = s => shown.Count(o => o.Mon.right <= s.Mon.left), row = s => shown.Count(o => o.Mon.bottom <= s.Mon.top && !(o.Mon.right <= s.Mon.left) && !(o.Mon.left >= s.Mon.right));
            const double gapX = 46, gapY = 56;
            double gx = shown.Max(col) * gapX, gy = shown.Max(row) * gapY;
            double k = Math.Min((box.Width - gx) / (maxX - minX), (box.Height - gy) / (maxY - minY));
            double totalW = (maxX - minX) * k + gx, totalH = (maxY - minY) * k + gy;
            double ox = box.X + (box.Width - totalW) / 2, oy = box.Y + (box.Height - totalH) / 2;

            foreach (var s in screens)
            {
                bool on = shown.Contains(s), was = s.Shown;
                s.Shown = on;
                if (!on)
                {
                    if (was) { if (animate) Motion.Hide(s.Root, Motion.Toggle); else { Motion.Set(s.Root, OpacityProperty, 0); s.Root.Visibility = Visibility.Collapsed; } }
                    continue;
                }
                var old = s.Place;
                s.Place = new Rect(Math.Round(ox + (s.Mon.left - minX) * k + col(s) * gapX), Math.Round(oy + (s.Mon.top - minY) * k + row(s) * gapY),
                                   Math.Round((s.Mon.right - s.Mon.left) * k), Math.Round((s.Mon.bottom - s.Mon.top) * k));
                s.Root.Width = s.Place.Width; s.Root.Height = s.Place.Height;
                Canvas.SetLeft(s.Root, s.Place.X); Canvas.SetTop(s.Root, s.Place.Y);
                s.View.Clip = new RectangleGeometry(new Rect(0, 0, s.Place.Width, s.Place.Height), 12, 12);
                s.Layer.Width = s.Place.Width; s.Layer.Height = s.Place.Height;
                s.Label.Visibility = whole ? Visibility.Visible : Visibility.Collapsed;
                if (picture != null) s.PlaceImage(picture.Aspect);
                s.Back.Source = null;

                s.Root.Visibility = Visibility.Visible;
                if (was && animate && old.Width > 0 && old != s.Place)
                {
                    Motion.To(s.Scale, ScaleTransform.ScaleXProperty, 1, Motion.Camera, old.Width / s.Place.Width);
                    Motion.To(s.Scale, ScaleTransform.ScaleYProperty, 1, Motion.Camera, old.Height / s.Place.Height);
                    Motion.To(s.Move, TranslateTransform.XProperty, 0, Motion.Camera, old.X - s.Place.X);
                    Motion.To(s.Move, TranslateTransform.YProperty, 0, Motion.Camera, old.Y - s.Place.Y);
                }
                else if (!animate || !was)
                {
                    Motion.Set(s.Scale, ScaleTransform.ScaleXProperty, 1); Motion.Set(s.Scale, ScaleTransform.ScaleYProperty, 1);
                    Motion.Set(s.Move, TranslateTransform.XProperty, 0); Motion.Set(s.Move, TranslateTransform.YProperty, 0);
                }
                if (!was && animate) Motion.To(s.Root, OpacityProperty, 1, Motion.Page, 0); else Motion.Set(s.Root, OpacityProperty, 1);
            }
            RefreshRings();
            DrawLayers(false);
        }

        void RefreshRings()
        {
            for (int i = 0; i < screens.Count; i++)
            {
                bool on = currentPage == "Library" && i == cropScreen && selected != null;
                Motion.To(screens[i].Ring, OpacityProperty, on ? 1 : 0, Motion.Press);
                screens[i].Label.SetResourceReference(TextBlock.ForegroundProperty, on ? "Ink" : "SubInk");
                screens[i].Label.FontWeight = on ? FontWeights.SemiBold : FontWeights.Normal;
                screens[i].View.Cursor = picking ? Cursors.Cross : currentPage == "Library" && selected != null ? Cursors.SizeAll : null;
            }
        }

        // ------------------------------------------------------------------ Image du fond

        /// <summary>Une modification vient d'avoir lieu : l'aperçu se met à jour une seule fois, au prochain moment libre.</summary>
        void QueueStage()
        {
            if (stageQueued || ui == null) return;
            stageQueued = true;
            Dispatcher.BeginInvoke(new Action(() => { stageQueued = false; RefreshStage(); }), DispatcherPriority.Input);
        }

        string StageFile()
        {
            if (currentPage == "Library" && selected != null) return selected;
            return !string.IsNullOrEmpty(cfg.AnimatedWallpaper) ? cfg.AnimatedWallpaper : Accent.WallpaperFile();
        }

        DateTime appliedAt = DateTime.MinValue;
        bool waitingShot;

        /// <summary>Le dock a-t-il photographié le fond actuel ? Juste après un changement, l'image gardée est encore celle du fond d'avant.</summary>
        bool ShotReady
        {
            get
            {
                string shot = Path.Combine(GaletConfig.Folder, "fond-anime-image.png");
                return appliedAt == DateTime.MinValue || File.Exists(shot) && File.GetLastWriteTimeUtc(shot) > appliedAt;
            }
        }

        void WallpaperChanged()
        {
            appliedAt = DateTime.UtcNow;
            waitingShot = true;
            foreach (var k in pictures.Keys.Where(k => k.EndsWith("|actif")).ToList()) { pictures.Remove(k); pictureOrder.Remove(k); }
        }

        void RefreshStage()
        {
            if (currentPage == null || screens.Count == 0) return;
            string file = StageFile();
            bool active = string.Equals(file, cfg.AnimatedWallpaper, StringComparison.OrdinalIgnoreCase) && ShotReady;
            string key = (file ?? "") + (active ? "|actif" : "");
            foreach (var s in screens)
            {
                if (cropDragging || cropSave.IsEnabled) break; // un geste est en cours : il fait foi
                var saved = file == null ? null : WallCrop.Of(cfg, file, s.Mon);
                s.Auto = saved == null;
                s.Crop = saved ?? new WallCrop();
            }
            cropFile = file;
            if (key != stageKey)
            {
                stageKey = key;
                StagePicture known;
                if (pictures.TryGetValue(key, out known)) ShowPicture(known);
                else
                {
                    Shimmer();
                    var main = screens[0];
                    double aspect = main.Aspect;
                    int width = (int)Math.Min(2560, Math.Max(1280, main.Mon.right - main.Mon.left));
                    pictureWorker.Run(() => LoadPicture(file, active, aspect, width), p =>
                    {
                        pictures[key] = p;
                        pictureOrder.Remove(key); pictureOrder.Add(key);
                        if (pictureOrder.Count > 4) { pictures.Remove(pictureOrder[0]); pictureOrder.RemoveAt(0); } // quatre fonds en mémoire au plus
                        if (stageKey == key) ShowPicture(p);
                    });
                }
            }
            else if (picture != null) foreach (var s in screens) s.PlaceImage(picture.Aspect);
            FillCropBar();
            RefreshRings();
            DrawLayers(true);
        }

        void ShowPicture(StagePicture p)
        {
            foreach (var s in screens)
            {
                // L'ancien fond reste dessous le temps du fondu.
                s.Back.Source = s.Front.Source;
                s.Back.Width = s.Front.Width; s.Back.Height = s.Front.Height;
                Canvas.SetLeft(s.Back, Canvas.GetLeft(s.Front)); Canvas.SetTop(s.Back, Canvas.GetTop(s.Front));
                s.Front.Source = p == null ? null : p.Full;
                if (p != null) s.PlaceImage(p.Aspect);
                var back = s.Back;
                Motion.To(s.Front, OpacityProperty, 1, Motion.Page, 0, () => back.Source = null);
            }
            picture = p;
            Shimmer();
            DrawLayers(true);
        }

        /// <summary>Le fond entier, tel qu'il est vraiment : capture du fond en cours, sinon le fichier, sinon sa vignette. (Hors de l'interface.)</summary>
        static StagePicture LoadPicture(string file, bool active, double screenAspect, int width)
        {
            var p = new StagePicture();
            if (file == null || !File.Exists(file)) return p;
            string kind = KindOf(file);
            bool web = false;
            BitmapSource src = null;
            try
            {
                if (kind == "scene") web = ScenePackage.Open(file, true).IsWeb;
                string shot = Path.Combine(GaletConfig.Folder, "fond-anime-image.png");
                if (active && kind != "image" && File.Exists(shot)) src = DecodeImage(shot, width);
                else if (kind == "image" || kind == "gif") src = DecodeImage(file, width);
            }
            catch (Exception ex) { Log.Write("Aperçu du fond : " + ex.Message); }
            if (src != null) p.Aspect = src.Width / src.Height;
            else
            {
                src = Thumbnail(file, width) as BitmapSource;
                if (kind == "scene" && !web) p.Aspect = SceneAspect(file);
                if (!(p.Aspect > 0) && src != null && !web) p.Aspect = src.Width / src.Height;
            }
            if (web || !(p.Aspect > 0)) p.Aspect = screenAspect; // fond web : toujours mis en page à la forme de l'écran principal
            p.Full = src;
            if (src != null)
            {
                // Réduit à 40 points de large puis étiré : un flou doux, gratuit pour la carte graphique.
                int tw = 40, th = Math.Max(4, (int)(40 / p.Aspect));
                var dv = new DrawingVisual();
                RenderOptions.SetBitmapScalingMode(dv, BitmapScalingMode.HighQuality);
                using (var dc = dv.RenderOpen()) dc.DrawImage(src, new Rect(0, 0, tw, th));
                var rtb = new RenderTargetBitmap(tw, th, 96, 96, PixelFormats.Pbgra32);
                rtb.Render(dv);
                rtb.Freeze();
                p.Tiny = rtb;
            }
            return p;
        }

        static BitmapSource DecodeImage(string file, int width)
        {
            // Lecture partagée : le dock peut remplacer l'image pendant ce temps.
            using (var fs = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
            {
                var bi = new BitmapImage();
                bi.BeginInit();
                bi.CacheOption = BitmapCacheOption.OnLoad;
                bi.DecodePixelWidth = width;
                bi.StreamSource = fs;
                bi.EndInit();
                bi.Freeze();
                return bi;
            }
        }

        static double SceneAspect(string file)
        {
            try
            {
                var p = ScenePackage.Open(file);
                var general = ScenePackage.Get(p.ReadJson(p.SceneFile) as Dictionary<string, object>, "general") as Dictionary<string, object>;
                var o = ScenePackage.Get(general, "orthogonalprojection") as Dictionary<string, object>;
                double w = Convert.ToDouble(ScenePackage.Get(o, "width")), h = Convert.ToDouble(ScenePackage.Get(o, "height"));
                return w >= 16 && h >= 16 ? w / h : 0;
            }
            catch { return 0; }
        }

        bool shimmering;
        /// <summary>Reflet discret sur les zones en attente ; il s'arrête dès que tout est chargé.</summary>
        void Shimmer()
        {
            bool waiting = pendingThumbs > 0 || (stageKey != null && !pictures.ContainsKey(stageKey));
            var brush = Resources["Skeleton"] as LinearGradientBrush;
            if (brush == null || waiting == shimmering) return;
            shimmering = waiting;
            var t = (TranslateTransform)brush.RelativeTransform;
            if (!waiting || Motion.Still) { t.BeginAnimation(TranslateTransform.XProperty, null); return; }
            t.BeginAnimation(TranslateTransform.XProperty, new System.Windows.Media.Animation.DoubleAnimation(-1, 1, TimeSpan.FromMilliseconds(1300)) { RepeatBehavior = System.Windows.Media.Animation.RepeatBehavior.Forever });
        }

        // ------------------------------------------------------------------ Calques d'aperçu

        bool DockDark { get { return cfg.Theme == "dark" || (cfg.Theme != "light" && IsDarkMode()); } }

        /// <summary>Morceau flouté du fond, aligné sur ce qu'il recouvre (r : en points de la scène, dans l'écran).</summary>
        Brush Frost(ScreenView s, Rect r)
        {
            if (picture == null || picture.Tiny == null) { var f = new SolidColorBrush(Color.FromRgb(120, 124, 132)); f.Freeze(); return f; }
            var img = WallCrop.Place(s.Crop, picture.Aspect, s.Place.Width, s.Place.Height);
            var b = new ImageBrush(picture.Tiny)
            {
                Stretch = Stretch.Fill,
                Viewbox = new Rect((r.X - img.X) / img.Width, (r.Y - img.Y) / img.Height, r.Width / img.Width, r.Height / img.Height)
            };
            b.Freeze();
            return b;
        }

        void DrawLayers(bool fade)
        {
            if (screens.Count == 0 || screens[0].Place.Width <= 0) return;
            var s = screens[0];
            double w = s.Place.Width, h = s.Place.Height, real = w / Math.Max(1, (s.Mon.right - s.Mon.left) / Monitors.Scale(s.Mon));
            bool dark = DockDark;
            var accent = Accent.Get(cfg.AccentColor, dark);

            double size = cfg.DockSize <= 0 ? 1 : cfg.DockSize;
            double unit = real * size * (currentPage == "Dock" ? 1.55 : 1.2); // un peu agrandi : au vrai format il serait illisible ici
            double dockH = 75 * unit + 10 * unit;
            var veil = dark ? Color.FromArgb(132, 24, 24, 28) : Color.FromArgb(118, 250, 250, 252);
            if (cfg.WallpaperTint) { var m = Accent.Mix(Color.FromRgb(veil.R, veil.G, veil.B), Accent.Get(Accent.WallpaperSetting, dark), 0.22); veil = Color.FromArgb(veil.A, m.R, m.G, m.B); }
            dock.Build(cfg, unit, w, h, DockApps(accent, dark), Frost(s, new Rect(w * .25, h - dockH, w * .5, dockH * .9)), veil,
                       dark ? Color.FromArgb(46, 255, 255, 255) : Color.FromArgb(120, 255, 255, 255), accent, dark);
            dock.Live = currentPage == "Dock" && !picking;

            s.Layer.Children.Clear();
            if (currentPage == "Widgets") DrawDesktop(s, real * 1.3, dockH, accent, dark);
            if (pageOnStage != currentPage)
            {
                pageOnStage = currentPage;
                if (fade || !capturing) Motion.To(s.Layer, OpacityProperty, 1, Motion.Page, 0);
            }
        }

        /// <summary>Les applis du vrai dock : celles épinglées, puis les fenêtres ouvertes (point dessous).</summary>
        List<KeyValuePair<FrameworkElement, bool>> DockApps(Color accent, bool dark)
        {
            if (openWindows == null || (DateTime.UtcNow - openWindowsAt).TotalSeconds > 8)
            {
                try { openWindows = WindowTracker.GetWindows(); } catch { openWindows = new List<AppWindow>(); }
                openWindowsAt = DateTime.UtcNow;
            }
            var open = new HashSet<string>(openWindows.Where(x => x.ExePath != null).Select(x => x.ExePath), StringComparer.OrdinalIgnoreCase);
            var list = new List<KeyValuePair<FrameworkElement, bool>>();
            foreach (var p in cfg.Pinned.Take(16))
            {
                string exe = p.IsFolder() ? null : WindowTracker.ResolveTarget(p.Path);
                list.Add(new KeyValuePair<FrameworkElement, bool>(DockIcon(p, accent, dark), exe != null && TakeOpen(open, exe)));
            }
            if (cfg.ShowRunningApps)
                foreach (var exe in open.Take(Math.Max(0, 12 - list.Count)))
                {
                    var src = IconHelper.FromPath(exe);
                    if (src != null) list.Add(new KeyValuePair<FrameworkElement, bool>(Pic(IconStyle.Apply(src, cfg.IconStyle, accent)), true));
                }
            return list;
        }

        /// <summary>L'appli épinglée est-elle ouverte ? Après une mise à jour, elle peut tourner depuis un autre dossier : le nom du fichier suffit, comme dans le dock.</summary>
        static bool TakeOpen(HashSet<string> open, string exe)
        {
            string name = Path.GetFileName(exe);
            return open.RemoveWhere(o => string.Equals(Path.GetFileName(o), name, StringComparison.OrdinalIgnoreCase)) > 0;
        }

        static Image Pic(ImageSource src)
        {
            var i = new Image { Source = src };
            RenderOptions.SetBitmapScalingMode(i, BitmapScalingMode.HighQuality);
            return i;
        }

        FrameworkElement DockIcon(PinnedApp p, Color accent, bool dark)
        {
            if (p.IsFolder())
            {
                var grid = new System.Windows.Controls.Primitives.UniformGrid { Rows = 2, Columns = 2, Margin = new Thickness(7) };
                foreach (var c in p.Items.Take(4)) { var i = Pic(IconStyle.Apply(IconHelper.FromPath(c.Path), cfg.IconStyle, accent)); i.Margin = new Thickness(1.5); grid.Children.Add(i); }
                return new Viewbox { Child = new Border { Width = 48, Height = 48, CornerRadius = new CornerRadius(12), Background = new SolidColorBrush(Color.FromArgb(80, 255, 255, 255)), Child = grid } };
            }
            int code;
            if (!string.IsNullOrEmpty(p.Glyph) && int.TryParse(p.Glyph, NumberStyles.HexNumber, null, out code))
            {
                Color c1, c2;
                GlyphColors(p, out c1, out c2);
                Brush bg, fg;
                IconStyle.Tile(cfg.IconStyle ?? "default", c1, c2, accent, dark, out bg, out fg);
                return new Viewbox
                {
                    Child = new Border
                    {
                        Width = 48, Height = 48, CornerRadius = new CornerRadius(12), Background = bg,
                        Child = new TextBlock { Text = char.ConvertFromUtf32(code), FontFamily = Look.Icons, FontSize = 24, Foreground = fg, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center }
                    }
                };
            }
            return Pic(IconStyle.Apply(IconHelper.FromPath(p.Path), cfg.IconStyle, accent));
        }

        static void GlyphColors(PinnedApp p, out Color c1, out Color c2)
        {
            c1 = Color.FromRgb(130, 177, 255); c2 = Color.FromRgb(61, 90, 254);
            try
            {
                var parts = (p.Colors ?? "").Split(',');
                if (parts.Length < 2) return;
                c1 = (Color)ColorConverter.ConvertFromString(parts[0].Trim());
                c2 = (Color)ColorConverter.ConvertFromString(parts[1].Trim());
            }
            catch { }
        }

        static void Put(Canvas c, FrameworkElement el, double x, double y) { Canvas.SetLeft(el, x); Canvas.SetTop(el, y); c.Children.Add(el); }

        static TextBlock Glyph(string g, double size, Brush ink) { return new TextBlock { Text = g, FontFamily = Look.Icons, FontSize = size, Foreground = ink, VerticalAlignment = VerticalAlignment.Center }; }

        // ---- Bureau : dossiers et widgets, aux positions réglées

        void DrawDesktop(ScreenView s, double k, double dockH, Color accent, bool dark)
        {
            double w = s.Place.Width, h = s.Place.Height, px = w / (s.Mon.right - s.Mon.left);
            var L = s.Layer;

            // À l'échelle exacte de l'écran : les positions sont celles du vrai bureau, rien ne doit se chevaucher.
            double f = px * Math.Max(0.7, Math.Min(1.6, cfg.FolderSize)), cell = 108 * f;
            int auto = 0;
            foreach (var d in cfg.DesktopFolders)
            {
                double size = 74 * f, pad = 8 * f;
                var grid = new WrapPanel { Margin = new Thickness(pad), Orientation = Orientation.Horizontal };
                foreach (var e in d.Items.Take(9))
                {
                    var i = Pic(IconStyle.Apply(IconHelper.FromPath(e.Path), cfg.IconStyle, accent));
                    i.Width = i.Height = (size - pad * 2) / 3 - 2 * f; i.Margin = new Thickness(f);
                    grid.Children.Add(i);
                }
                double x = d.X < 0 ? w - cell * (++auto) - 8 * k : Math.Min(w - cell, (d.X) * px), y = d.Y < 0 ? 16 * k : Math.Min(h - cell, (d.Y) * px);
                var tile = new StackPanel { Width = cell };
                tile.Children.Add(new Border { Width = size, Height = size, CornerRadius = new CornerRadius(16 * f), BorderThickness = new Thickness(1), BorderBrush = new SolidColorBrush(Color.FromArgb(60, 255, 255, 255)), Background = new SolidColorBrush(dark ? Color.FromArgb(110, 20, 20, 26) : Color.FromArgb(90, 255, 255, 255)), Child = grid });
                tile.Children.Add(new TextBlock { Text = d.Name, FontSize = Math.Max(9, 12.5 * f), Foreground = Brushes.White, TextAlignment = TextAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(0, 4 * f, 0, 0), Effect = new DropShadowEffect { BlurRadius = 4, ShadowDepth = 0, Opacity = .6 } });
                Put(L, tile, x, y);
            }

            var list = new List<string[]>();
            if (cfg.WidgetWeather) list.Add(new[] { "weather", "", string.IsNullOrEmpty(cfg.WeatherCity) ? "Météo" : cfg.WeatherCity });
            if (cfg.WidgetSystem) list.Add(new[] { "system", "", "Processeur" });
            if (cfg.WidgetNetwork) list.Add(new[] { "network", "", "Réseau" });
            if (cfg.WidgetDevices) list.Add(new[] { "devices", "", "Batteries" });
            if (list.Count == 0) return;
            if (cfg.WidgetLayout == "free") k = px;
            double z = k * Math.Max(0.7, Math.Min(1.5, cfg.WidgetScale)), cw = 250 * z, ch = 96 * z, gap = cfg.WidgetSpacing * k;
            double total = list.Count * ch + (list.Count - 1) * gap, m = 24 * k, free = h - dockH - m * 2;
            double y0 = cfg.WidgetVAlign == "center" ? m + (free - total) / 2 : cfg.WidgetVAlign == "bottom" ? m + free - total : m;
            double x0 = cfg.WidgetSide == "left" ? m + 96 * k : w - m - cw;
            for (int i = 0; i < list.Count; i++)
            {
                double x = x0, y = Math.Max(m, y0) + i * (ch + gap);
                string saved;
                if (cfg.WidgetLayout == "free" && cfg.WidgetPositions.TryGetValue(list[i][0], out saved))
                {
                    var p = saved.Split(',');
                    int sx, sy;
                    if (p.Length == 2 && int.TryParse(p[0], out sx) && int.TryParse(p[1], out sy)) { x = (sx - s.Mon.left) * px; y = (sy - s.Mon.top) * px; }
                }
                x = Math.Max(0, Math.Min(w - cw, x)); y = Math.Max(0, Math.Min(h - ch, y));
                Put(L, WidgetCard(s, list[i], new Rect(x, y, cw, ch), z, accent, dark), x, y);
            }
        }

        FrameworkElement WidgetCard(ScreenView s, string[] d, Rect r, double z, Color accent, bool dark)
        {
            string style = string.IsNullOrEmpty(cfg.WidgetStyle) ? "actuel" : cfg.WidgetStyle;
            bool light = style == "actuel" && !dark, term = style == "terminal";
            Func<byte, Brush> ink = a => new SolidColorBrush(light ? Color.FromArgb(a, 22, 22, 28) : Color.FromArgb(a, 245, 245, 250));
            var card = new Grid { Width = r.Width, Height = r.Height };
            if (style != "nu")
            {
                double rad = (term ? 6 : 20) * z;
                card.Children.Add(new Border { CornerRadius = new CornerRadius(rad), Background = Frost(s, r) });
                card.Children.Add(new Border
                {
                    CornerRadius = new CornerRadius(rad), BorderThickness = new Thickness(1), BorderBrush = new SolidColorBrush(Color.FromArgb(50, 255, 255, 255)),
                    Background = new SolidColorBrush(style == "verre" ? Color.FromArgb(46, 255, 255, 255) : term ? Color.FromArgb(165, 10, 12, 20) : dark ? Color.FromArgb(120, 14, 14, 22) : Color.FromArgb(130, 255, 255, 255))
                });
            }
            var g = Glyph(d[1], 30 * z, term ? new SolidColorBrush(accent) : ink(255));
            g.Margin = new Thickness(20 * z, 0, 0, 0); g.HorizontalAlignment = HorizontalAlignment.Left;
            card.Children.Add(g);
            var t = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(66 * z, 0, 18 * z, 0) };
            t.Children.Add(new TextBlock { Text = d[2], FontSize = Math.Max(8.5, 16 * z), FontWeight = FontWeights.SemiBold, Foreground = ink(255), TextTrimming = TextTrimming.CharacterEllipsis, FontFamily = term ? new FontFamily("Cascadia Mono, Consolas") : Look.Text });
            var rail = new Grid { Height = 5 * z, Margin = new Thickness(0, 9 * z, 0, 0) };
            rail.Children.Add(new Border { CornerRadius = new CornerRadius(2.5 * z), Background = ink(45) });
            rail.Children.Add(new Border { CornerRadius = new CornerRadius(2.5 * z), Background = new SolidColorBrush(accent), HorizontalAlignment = HorizontalAlignment.Left, Width = 78 * z });
            t.Children.Add(rail);
            card.Children.Add(t);
            return card;
        }
    }
}
