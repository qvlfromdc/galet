using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using System.Windows.Shell;
using System.Windows.Threading;
using Path = System.IO.Path;

namespace Galet
{
    /// <summary>
    /// L'explorateur de fichiers de Galet : « GaletDock.exe --fichiers [dossier] », un programme à part
    /// (le dock n'en sent rien, et sa mémoire est rendue à la fermeture).
    /// Ici : la fenêtre, la navigation, la colonne de gauche. Le contenu est dans ExploVue.cs, l'aperçu dans ExploApercu.cs.
    /// </summary>
    partial class ExploFenetre : Window
    {
        class Lieu { public string Path, Query = "", Focus; public double Scroll; }

        readonly GaletConfig cfg;
        readonly string stateFile;
        bool dark;
        Brush Bg, Panel, Card, CardHot, Ctl, CtlHot, Ink, Sub, Faint, Line, OnFill, Blue, Red, Track;
        ResourceDictionary skin;

        Lieu here = new Lieu { Path = "" };
        readonly Stack<Lieu> back = new Stack<Lieu>(), forward = new Stack<Lieu>();
        readonly Dictionary<string, string> sorts = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        ExploTri tri; bool desc, listView;
        bool ListShown { get { return listView || here.Query != ""; } }

        Grid root, top;
        ColumnDefinition previewCol;
        StackPanel side; ScrollViewer sideScroll;
        Button backBtn, forwardBtn, parentBtn;
        TextBlock title, count, chevron, searchHint;
        TextBox search;
        Button gridBtn, listBtn, maxBtn;
        Border toast; DispatcherTimer toastTimer, searchTimer, watchTimer;
        FileSystemWatcher watcher;
        List<string> favoris = new List<string>();
        List<DriveLine> drives = new List<DriveLine>();
        class DriveLine { public string Path; public long Free, Total; }
        int ticket;
        internal bool Busy; // une lecture est en cours (les essais attendent qu'elle finisse)
        readonly Stack<Func<ExploActions.Result>> undo = new Stack<Func<ExploActions.Result>>();
        IntPtr hwnd;

        /// <summary>Point d'entrée du programme « --fichiers ».</summary>
        public static int Start(string path)
        {
            Fluid.Setup();
            var app = new Application { ShutdownMode = ShutdownMode.OnLastWindowClose };
            app.DispatcherUnhandledException += (s, e) => { Log.Write("Explorateur : " + e.Exception); e.Handled = true; if (!app.Windows.OfType<ExploFenetre>().Any(w => w.IsLoaded)) app.Shutdown(); };
            app.Startup += delegate { new ExploFenetre(path).Show(); };
            app.Run();
            return 0;
        }

        public ExploFenetre(string path)
        {
            cfg = GaletConfig.Load();
            stateFile = Path.Combine(GaletConfig.Folder, "explorateur.txt");
            Title = "Explorateur"; Width = 1266; Height = 793; MinWidth = 620; MinHeight = 420;
            WindowStartupLocation = WindowStartupLocation.CenterScreen;
            WindowStyle = WindowStyle.SingleBorderWindow; UseLayoutRounding = true; AllowDrop = true;
            FontFamily = new FontFamily("Segoe UI Variable Text, Segoe UI");
            WindowChrome.SetWindowChrome(this, new WindowChrome { CaptionHeight = 58, ResizeBorderThickness = new Thickness(6), GlassFrameThickness = new Thickness(1), CornerRadius = new CornerRadius(0), UseAeroCaptionButtons = false });
            LoadState();
            Width = Math.Min(Width, SystemParameters.WorkArea.Width); Height = Math.Min(Height, SystemParameters.WorkArea.Height);
            Icon = ExploImages.Icon("app", Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe"));
            Construire();

            searchTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(220) };
            searchTimer.Tick += delegate { searchTimer.Stop(); RunSearch(); };
            toastTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(5) };
            toastTimer.Tick += delegate { HideToast(); };
            watchTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(600) };
            watchTimer.Tick += delegate { watchTimer.Stop(); if (editing == null && !dragging) Read(true); };

            // Ouvert au clavier (Win + E) : Windows laisserait la fenêtre derrière les autres.
            ContentRendered += delegate { if (ShowActivated && !IsActive) WindowTracker.Activate(new System.Windows.Interop.WindowInteropHelper(this).Handle); };
            SourceInitialized += delegate
            {
                hwnd = new WindowInteropHelper(this).Handle;
                int round = 2; Native.DwmSetWindowAttribute(hwnd, 33 /*CORNER_PREFERENCE*/, ref round, 4);
                DarkFrame();
            };
            StateChanged += delegate { FitMaximized(); };
            SizeChanged += delegate { Fit(); };
            Activated += delegate { if (WantsDark() != dark) { Construire(); DarkFrame(); Relayout(); ShowPreview(); } LoadSide(); };
            Closing += (s, e) =>
            {
                // Une copie en cours se termine avant que la fenêtre ne parte vraiment.
                if (Working > 0) { e.Cancel = true; closing = true; StopMedia(); Hide(); return; }
                SaveState(); StopMedia(); if (watcher != null) watcher.Dispose();
            };
            PreviewKeyDown += OnKey;
            PreviewMouseDown += (s, e) =>
            {
                if (e.ChangedButton == MouseButton.XButton1) { Back(); e.Handled = true; }
                if (e.ChangedButton == MouseButton.XButton2) { Forward(); e.Handled = true; }
            };
            if (startMax) { WindowState = WindowState.Maximized; FitMaximized(); }
            if (string.IsNullOrEmpty(path) || path != ExploData.Recents && !Directory.Exists(path))
            {
                var p = ExploData.Places();
                path = p.Where(x => x.Key == "Téléchargements").Select(x => x.Value).FirstOrDefault() ?? p.Last().Value;
            }
            here = new Lieu { Path = path };
            LoadSide();
            Read(false);
        }

        // ---------------------------------------------------------------- réglages de la fenêtre
        bool startMax;
        void LoadState()
        {
            try
            {
                if (!File.Exists(stateFile)) return;
                foreach (var l in File.ReadAllLines(stateFile))
                {
                    int i = l.IndexOf('='); if (i < 0) continue;
                    string k = l.Substring(0, i), v = l.Substring(i + 1); double d;
                    if (k == "largeur" && double.TryParse(v, out d)) Width = Math.Max(MinWidth, d);
                    else if (k == "hauteur" && double.TryParse(v, out d)) Height = Math.Max(MinHeight, d);
                    else if (k == "plein") startMax = v == "1";
                    else if (k == "vue") listView = v == "liste";
                    else if (k == "tri") { int j = v.LastIndexOf('|'); if (j > 0) sorts[v.Substring(0, j)] = v.Substring(j + 1); }
                }
            }
            catch (Exception ex) { Log.Write("Réglages de l'explorateur : " + ex.Message); }
        }

        void SaveState()
        {
            try
            {
                var r = RestoreBounds.IsEmpty ? new Rect(0, 0, Width, Height) : RestoreBounds;
                var l = new List<string> { "largeur=" + Math.Round(r.Width), "hauteur=" + Math.Round(r.Height), "plein=" + (WindowState == WindowState.Maximized ? 1 : 0), "vue=" + (listView ? "liste" : "grille") };
                l.AddRange(sorts.Take(200).Select(s => "tri=" + s.Key + "|" + s.Value));
                Directory.CreateDirectory(GaletConfig.Folder);
                File.WriteAllLines(stateFile, l);
            }
            catch (Exception ex) { Log.Write("Réglages de l'explorateur : " + ex.Message); }
        }

        internal static bool? TestDark;
        bool WantsDark()
        {
            if (TestDark != null) return TestDark.Value;
            string t = (cfg.Theme ?? "auto").ToLowerInvariant();
            if (t == "dark") return true;
            if (t == "light") return false;
            try
            {
                using (var k = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize"))
                { object v = k == null ? null : k.GetValue("AppsUseLightTheme"); return v is int && (int)v == 0; }
            }
            catch { return true; }
        }

        void DarkFrame() { int d = dark ? 1 : 0; Native.DwmSetWindowAttribute(hwnd, 20 /*IMMERSIVE_DARK_MODE*/, ref d, 4); }

        // Agrandie, une fenêtre sans cadre déborde de l'écran : on rentre le contenu d'autant.
        void FitMaximized()
        {
            bool m = WindowState == WindowState.Maximized;
            double b = m ? SystemParameters.WindowResizeBorderThickness.Left + SystemParameters.FixedFrameVerticalBorderWidth + 1 : 0;
            root.Margin = new Thickness(b);
            ((TextBlock)maxBtn.Content).Text = m ? "\uE923" : "\uE922";
        }

        // ---------------------------------------------------------------- couleurs et petites pièces
        static Brush B(string s) { var b = (Brush)new BrushConverter().ConvertFromString(s); b.Freeze(); return b; }

        void Couleurs()
        {
            dark = WantsDark();
            Bg = B(dark ? "#161719" : "#F4F3F0"); Panel = B(dark ? "#1C1D1F" : "#FFFFFF"); Card = B(dark ? "#242528" : "#FFFFFF"); CardHot = B(dark ? "#2E2F33" : "#E9E8E4");
            Ctl = B(dark ? "#2E2E33" : "#E6E5E1"); CtlHot = B(dark ? "#3A3A40" : "#DAD9D4"); Ink = B(dark ? "#ECEBE8" : "#1C1D1F"); Sub = B(dark ? "#B4B4BC" : "#5C5B57");
            Faint = B(dark ? "#8C8C95" : "#76756F"); Line = B(dark ? "#2E2E33" : "#EBEBE8"); OnFill = B(dark ? "#161618" : "#FFFFFF");
            Blue = B(dark ? "#5CB8FF" : "#0A6CC4"); Red = B(dark ? "#FF7B72" : "#C22F3A"); Track = B(dark ? "#3D3D44" : "#DEDDD8");
            skin = new ResourceDictionary();
            skin.MergedDictionaries.Add((ResourceDictionary)XamlReader.Parse(Program.Styles));
            skin["MenuBg"] = B(dark ? "#FA27272B" : "#FAFFFFFF"); skin["MenuBorder"] = B(dark ? "#1AFFFFFF" : "#1F000000");
            skin["MenuInk"] = Ink; skin["MenuHover"] = B(dark ? "#1AFFFFFF" : "#12000000"); skin["MenuSep"] = B(dark ? "#1AFFFFFF" : "#17000000");
            var bars = (ResourceDictionary)XamlReader.Parse(@"<ResourceDictionary xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation' xmlns:x='http://schemas.microsoft.com/winfx/2006/xaml'>
<Style TargetType='ToolTip'><Setter Property='Template'><Setter.Value><ControlTemplate TargetType='ToolTip'><Border Background='{DynamicResource MenuBg}' BorderBrush='{DynamicResource MenuBorder}' BorderThickness='1' CornerRadius='8' Padding='10,5'><ContentPresenter TextElement.Foreground='{DynamicResource MenuInk}' TextElement.FontSize='12'/></Border></ControlTemplate></Setter.Value></Setter></Style>
<Style TargetType='ScrollBar'><Setter Property='Width' Value='10'/><Setter Property='MinWidth' Value='10'/><Setter Property='Background' Value='Transparent'/><Setter Property='Template'><Setter.Value>
<ControlTemplate TargetType='ScrollBar'><Grid Background='Transparent'><Track x:Name='PART_Track' IsDirectionReversed='True' Margin='0,4,3,4'><Track.Thumb><Thumb><Thumb.Template><ControlTemplate TargetType='Thumb'>
<Border x:Name='b' CornerRadius='3' Width='5' HorizontalAlignment='Right' Background='{DynamicResource Barre}' MinHeight='36'/><ControlTemplate.Triggers><Trigger Property='IsMouseOver' Value='True'><Setter TargetName='b' Property='Width' Value='7'/></Trigger></ControlTemplate.Triggers></ControlTemplate></Thumb.Template></Thumb></Track.Thumb></Track></Grid></ControlTemplate>
</Setter.Value></Setter></Style></ResourceDictionary>");
            skin.MergedDictionaries.Add(bars);
            skin["Barre"] = CtlHot;
            Resources = skin;
        }

        TextBlock T(string s, double z, Brush c, bool bold = false)
        {
            var t = new TextBlock { Text = s, FontSize = z, Foreground = c, FontWeight = bold ? FontWeights.SemiBold : FontWeights.Normal, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
            if (z >= 20) t.FontFamily = display;
            return t;
        }
        static readonly FontFamily display = new FontFamily("Segoe UI Variable Display, Segoe UI"), glyphs = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets");
        static TextBlock G(int c, double z, Brush b) { return new TextBlock { Text = ((char)c).ToString(), FontSize = z, Foreground = b, FontFamily = glyphs, VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Center }; }
        static E Mg<E>(E e, double l, double t, double r, double b) where E : FrameworkElement { e.Margin = new Thickness(l, t, r, b); return e; }
        static StackPanel H(params UIElement[] a) { var s = new StackPanel { Orientation = Orientation.Horizontal }; foreach (var e in a) s.Children.Add(e); return s; }
        static void At(Grid g, FrameworkElement e, int c, int r) { Grid.SetColumn(e, c); Grid.SetRow(e, r); g.Children.Add(e); }
        static Image Img(ImageSource s, double w) { var m = new Image { Source = s, Width = w, Height = w, VerticalAlignment = VerticalAlignment.Center }; RenderOptions.SetBitmapScalingMode(m, BitmapScalingMode.HighQuality); return m; }

        static readonly Dictionary<double, ControlTemplate> templates = new Dictionary<double, ControlTemplate>();
        /// <summary>Un bouton plat : fond, fond survolé, arrondi.</summary>
        Button Btn(object content, Brush idle, Brush hot, double radius, string name, Action click)
        {
            ControlTemplate t;
            if (!templates.TryGetValue(radius, out t))
            {
                var bd = new FrameworkElementFactory(typeof(Border));
                bd.SetValue(Border.CornerRadiusProperty, new CornerRadius(radius));
                bd.SetBinding(Border.BackgroundProperty, new System.Windows.Data.Binding("Background") { RelativeSource = System.Windows.Data.RelativeSource.TemplatedParent });
                var cp = new FrameworkElementFactory(typeof(ContentPresenter));
                cp.SetBinding(HorizontalAlignmentProperty, new System.Windows.Data.Binding("HorizontalContentAlignment") { RelativeSource = System.Windows.Data.RelativeSource.TemplatedParent });
                cp.SetValue(VerticalAlignmentProperty, VerticalAlignment.Center);
                bd.AppendChild(cp);
                templates[radius] = t = new ControlTemplate(typeof(Button)) { VisualTree = bd };
            }
            var b = new Button { Content = content, Background = idle, Template = t, Focusable = false, Tag = idle };
            System.Windows.Automation.AutomationProperties.SetName(b, name);
            b.MouseEnter += delegate { b.Background = hot; };
            b.MouseLeave += delegate { b.Background = (Brush)b.Tag; };
            b.Click += (s, e) => { e.Handled = true; click(); };
            WindowChrome.SetIsHitTestVisibleInChrome(b, true);
            return b;
        }

        // ---------------------------------------------------------------- construction
        void Construire()
        {
            string q = search == null ? "" : search.Text;
            Couleurs();
            Background = Bg; Foreground = Ink;
            root = new Grid { Background = Bg };
            root.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(210) });
            root.ColumnDefinitions.Add(new ColumnDefinition());
            root.ColumnDefinitions.Add(previewCol = new ColumnDefinition { Width = new GridLength(301) });

            side = new StackPanel { Margin = new Thickness(12, 0, 12, 12) };
            sideScroll = new ScrollViewer { Content = side, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Focusable = false, Margin = new Thickness(0, 58, 0, 0) };
            At(root, new Border { Background = Panel, Child = sideScroll }, 0, 0);

            var mid = new Grid();
            mid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(64) });
            mid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            mid.RowDefinitions.Add(new RowDefinition());

            top = new Grid { Margin = new Thickness(14, 0, 20, 0) };
            top.ColumnDefinitions.Add(new ColumnDefinition());
            top.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            var left = new Grid();
            for (int i = 0; i < 6; i++) left.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            left.ColumnDefinitions[4].Width = new GridLength(1, GridUnitType.Star); // le titre se raccourcit s'il le faut
            backBtn = Btn(G(0xE72B, 14, Sub), Brushes.Transparent, Ctl, 10, "Retour", Back); backBtn.Width = backBtn.Height = 34; backBtn.ToolTip = "Retour";
            forwardBtn = Btn(G(0xE72A, 14, Sub), Brushes.Transparent, Ctl, 10, "Suivant", Forward); forwardBtn.Width = forwardBtn.Height = 34; forwardBtn.ToolTip = "Suivant";
            parentBtn = Btn(T("", 15, Faint), Brushes.Transparent, Ctl, 8, "Dossier parent", Up); parentBtn.Height = 30; parentBtn.MaxWidth = 170;
            parentBtn.ToolTip = "Remonter d'un dossier";
            chevron = Mg(G(0xE76C, 9, Faint), 1, 2, 3, 0);
            title = Mg(T("", 22, Ink, true), 6, 0, 0, 2);
            count = Mg(T("", 13, Faint), 12, 5, 0, 0);
            var tc = new DockPanel { LastChildFill = false }; tc.Children.Add(title); tc.Children.Add(count);
            title.TextTrimming = TextTrimming.CharacterEllipsis;
            tc.SizeChanged += delegate { title.MaxWidth = Math.Max(60, tc.ActualWidth - (count.IsVisible ? count.ActualWidth + 20 : 8)); };
            At(left, backBtn, 0, 0); At(left, forwardBtn, 1, 0); At(left, parentBtn, 2, 0); At(left, chevron, 3, 0); At(left, tc, 4, 0);
            At(top, left, 0, 0);

            var sr = new Grid();
            sr.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto }); sr.ColumnDefinitions.Add(new ColumnDefinition());
            At(sr, Mg(G(0xE721, 13, Faint), 13, 0, 9, 0), 0, 0);
            searchHint = Mg(T("Rechercher partout", 13, Faint), 2, 0, 0, 1); searchHint.IsHitTestVisible = false;
            search = new TextBox { Text = q, FontSize = 13, Foreground = Ink, CaretBrush = Ink, SelectionBrush = Blue, Background = Brushes.Transparent, BorderThickness = new Thickness(0), VerticalContentAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 12, 1), FocusVisualStyle = null };
            search.Template = PlainBox();
            System.Windows.Automation.AutomationProperties.SetName(search, "Rechercher partout");
            searchHint.Visibility = q == "" ? Visibility.Visible : Visibility.Collapsed;
            search.TextChanged += delegate { searchHint.Visibility = search.Text == "" ? Visibility.Visible : Visibility.Collapsed; if (!quiet) { searchTimer.Stop(); searchTimer.Start(); } };
            At(sr, search, 1, 0); At(sr, searchHint, 1, 0);
            var pill = new Border { Background = dark ? Card : Panel, CornerRadius = new CornerRadius(17), Height = 34, Width = 220, Child = sr, Cursor = Cursors.IBeam };
            pill.MouseLeftButtonDown += delegate { search.Focus(); };
            WindowChrome.SetIsHitTestVisibleInChrome(pill, true);
            gridBtn = Btn(null, null, Ctl, 14, "Afficher en grille", delegate { SetView(false); }); gridBtn.Width = 34; gridBtn.Height = 28; gridBtn.ToolTip = "Grille"; gridBtn.Margin = new Thickness(3, 0, 0, 0);
            listBtn = Btn(null, null, Ctl, 14, "Afficher en liste", delegate { SetView(true); }); listBtn.Width = 34; listBtn.Height = 28; listBtn.ToolTip = "Liste"; listBtn.Margin = new Thickness(0, 0, 3, 0);
            var views = new Border { Background = dark ? Card : Panel, CornerRadius = new CornerRadius(17), Height = 34, Child = H(gridBtn, listBtn), Margin = new Thickness(10, 0, 0, 0) };
            var right = H(pill, views); right.VerticalAlignment = VerticalAlignment.Center; right.Margin = new Thickness(12, 0, 0, 0);
            At(top, right, 1, 0);
            At(mid, top, 0, 0);
            At(mid, Colonnes(), 0, 1);
            At(mid, Vue(), 0, 2);

            toast = new Border { CornerRadius = new CornerRadius(20), Height = 40, Background = Ink, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(0, 0, 0, 20), Visibility = Visibility.Collapsed, Padding = new Thickness(18, 0, 6, 0), RenderTransform = new TranslateTransform() };
            At(mid, toast, 0, 2);
            At(root, mid, 1, 0);
            At(root, new Border { Background = Panel, Child = Apercu() }, 2, 0);

            var min = Btn(G(0xE921, 10, Sub), Brushes.Transparent, Ctl, 8, "Réduire", delegate { WindowState = WindowState.Minimized; });
            maxBtn = Btn(G(0xE922, 10, Sub), Brushes.Transparent, Ctl, 8, "Agrandir", delegate { WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized; });
            var shut = Btn(G(0xE8BB, 10, Sub), Brushes.Transparent, Ctl, 8, "Fermer", Close);
            foreach (var b in new[] { min, maxBtn, shut }) { b.Width = 40; b.Height = 32; }
            var sys = H(min, maxBtn, shut); sys.HorizontalAlignment = HorizontalAlignment.Right; sys.VerticalAlignment = VerticalAlignment.Top; sys.Margin = new Thickness(0, 10, 10, 0);
            Grid.SetColumnSpan(sys, 3); root.Children.Add(sys);

            Content = root;
            FitMaximized(); Fit(); FillSide(); FillTop();
        }

        /// <summary>Un champ de saisie sans aucun cadre.</summary>
        static ControlTemplate PlainBox()
        {
            var h = new FrameworkElementFactory(typeof(ScrollViewer), "PART_ContentHost");
            h.SetValue(VerticalAlignmentProperty, VerticalAlignment.Center); h.SetValue(FocusableProperty, false);
            h.SetValue(ScrollViewer.HorizontalScrollBarVisibilityProperty, ScrollBarVisibility.Hidden); h.SetValue(ScrollViewer.VerticalScrollBarVisibilityProperty, ScrollBarVisibility.Hidden);
            return new ControlTemplate(typeof(TextBox)) { VisualTree = h };
        }

        bool PreviewShown { get { return previewCol.Width.Value > 0; } }
        void Fit()
        {
            double w = ActualWidth > 0 ? ActualWidth : Width;
            bool p = w >= 980;
            if (p != PreviewShown) { previewCol.Width = new GridLength(p ? 301 : 0); if (!p) StopMedia(); }
            top.Margin = new Thickness(14, 0, p ? 20 : 142, 0);
            ((FrameworkElement)search.Parent).Width = double.NaN;
            ((Border)((FrameworkElement)search.Parent).Parent).Width = p ? 220 : w < 760 ? 118 : 170;
            searchHint.Text = w < 760 ? "Rechercher" : "Rechercher partout"; title.FontSize = w < 760 ? 16 : titleSize; count.Visibility = w < 760 ? Visibility.Collapsed : Visibility.Visible;
        }

        const double titleSize = 22;
        void FillTop()
        {
            bool s = here.Query != "";
            title.Text = s ? "Résultats" : ExploData.FolderName(here.Path);
            Title = s ? "Recherche : " + here.Query : title.Text;
            string up = s ? here.Path : Parent(here.Path);
            // Un lieu de la colonne de gauche est un point de départ : pas de parent à montrer.
            bool show = !s && up != null && !ExploData.Places().Any(p => ExploData.Same(p.Value, here.Path));
            parentBtn.Visibility = chevron.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
            if (show) { ((TextBlock)parentBtn.Content).Text = ExploData.FolderName(up); ((TextBlock)parentBtn.Content).Margin = new Thickness(6, 0, 4, 0); title.Margin = new Thickness(2, 0, 0, 2); }
            else title.Margin = new Thickness(6, 0, 0, 2);
            backBtn.Opacity = back.Count > 0 || s ? 1 : .35; backBtn.IsHitTestVisible = back.Count > 0 || s;
            forwardBtn.Visibility = forward.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
            foreach (var b in new[] { gridBtn, listBtn })
            {
                bool on = (b == listBtn) == ListShown;
                b.Tag = on ? Ink : Brushes.Transparent; b.Background = (Brush)b.Tag;
                b.Content = G(b == gridBtn ? 0xE80A : 0xE8FD, 13, on ? OnFill : Sub);
                b.IsHitTestVisible = !on && !s;
            }
        }

        void SetView(bool list) { listView = list; FillTop(); Relayout(); if (focus != null) Reveal(focus); }

        // ---------------------------------------------------------------- colonne de gauche
        void LoadSide()
        {
            var t = new Thread(delegate ()
            {
                var fav = ExploData.Favoris();
                var dr = new List<DriveLine>();
                foreach (var d in DriveInfo.GetDrives())
                    try { if ((d.DriveType == DriveType.Fixed || d.DriveType == DriveType.Removable) && d.IsReady) dr.Add(new DriveLine { Path = d.Name, Free = d.AvailableFreeSpace, Total = d.TotalSize }); } catch { }
                ExploImages.Icon("recents", "shell:::{679f85cb-0220-4080-b29b-5540cc05aab6}");
                foreach (var p in ExploData.Places().Where(x => x.Value != ExploData.Recents).Select(x => x.Value).Concat(fav).Concat(dr.Select(x => x.Path))) ExploImages.Icon("lieu" + p, p);
                Dispatcher.BeginInvoke(new Action(delegate
                {
                    string now = string.Join("|", fav) + "#" + string.Join("|", dr.Select(x => x.Path + x.Free / 100000000));
                    if (now == sideKey) return;
                    sideKey = now; favoris = fav; drives = dr; FillSide();
                }));
            }) { IsBackground = true };
            t.SetApartmentState(ApartmentState.STA);
            t.Start();
        }
        string sideKey;

        void FillSide()
        {
            side.Children.Clear();
            foreach (var p in ExploData.Places()) side.Children.Add(Nav(p.Key, p.Value, false));
            if (favoris.Count > 0) side.Children.Add(Mg(T("Favoris", 12, Faint, true), 12, 18, 0, 6));
            foreach (var f in favoris) side.Children.Add(Nav(ExploData.FolderName(f), f, true));
            if (drives.Count > 0) side.Children.Add(Mg(T("Ordinateur", 12, Faint, true), 12, 18, 0, 6));
            foreach (var d in drives)
            {
                side.Children.Add(Nav(ExploData.FolderName(d.Path), d.Path, false));
                double used = d.Total > 0 ? 1 - (double)d.Free / d.Total : 0;
                var tr = new Grid { Width = 140, Height = 4, HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(43, 0, 0, 4) };
                tr.Children.Add(new Border { Background = Track, CornerRadius = new CornerRadius(2) });
                tr.Children.Add(new Border { Background = used > .95 ? Red : Ink, CornerRadius = new CornerRadius(2), Width = Math.Max(4, 140 * used), HorizontalAlignment = HorizontalAlignment.Left });
                side.Children.Add(tr);
                side.Children.Add(Mg(T(ExploData.SizeText(d.Free) + " libres", 11.5, Faint), 43, 0, 0, 8));
            }
        }

        Button Nav(string name, string path, bool favori)
        {
            bool on = here.Query == "" && ExploData.Same(path, here.Path) && !(favori && ExploData.Places().Any(p => ExploData.Same(p.Value, path)));
            var ic = Img(ExploImages.Icon(path == ExploData.Recents ? "recents" : "lieu" + path, path == ExploData.Recents ? "shell:::{679f85cb-0220-4080-b29b-5540cc05aab6}" : path), 20);
            var tx = Mg(T(name, 13.5, on ? OnFill : Ink, on), 11, 0, 0, 0); tx.MaxWidth = 130;
            var b = Btn(Mg(H(ic, tx), 12, 0, 0, 0), on ? Ink : Brushes.Transparent, on ? Ink : Ctl, 10, name, delegate { Go(path); });
            b.HorizontalContentAlignment = HorizontalAlignment.Left; b.Height = 36; b.Margin = new Thickness(0, 0, 0, 2);
            if (path == ExploData.Recents) return b;
            b.AllowDrop = true;
            b.DragOver += (s, e) => { e.Effects = DropKind(e, path); b.Background = e.Effects == DragDropEffects.None ? (Brush)b.Tag : on ? Ink : CtlHot; e.Handled = true; };
            b.DragLeave += delegate { b.Background = (Brush)b.Tag; };
            b.Drop += (s, e) => { b.Background = (Brush)b.Tag; e.Handled = true; DropOn(e, path); };
            b.PreviewMouseRightButtonUp += (s, e) =>
            {
                var m = Menu();
                m.Items.Add(Mi("Ouvrir", 0xE838, delegate { Go(path); }));
                m.Items.Add(Mi("Ouvrir dans une nouvelle fenêtre", 0xE8A7, delegate { NewWindow(path); }));
                if (favori) m.Items.Add(Mi("Retirer des favoris", 0xE77A, delegate { SetFavori(path, false); }));
                m.Items.Add(Mi("Propriétés", 0xE946, delegate { ExploActions.Properties(path, hwnd); }));
                m.IsOpen = true; e.Handled = true;
            };
            return b;
        }

        void SetFavori(string path, bool add)
        {
            var t = new Thread(delegate () { ExploData.Favori(path, add); Thread.Sleep(300); Dispatcher.BeginInvoke(new Action(LoadSide)); }) { IsBackground = true };
            t.SetApartmentState(ApartmentState.STA); t.Start();
        }

        void NewWindow(string path)
        {
            try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(System.Reflection.Assembly.GetExecutingAssembly().Location, "--fichiers \"" + path.TrimEnd('\\') + (path.TrimEnd('\\').EndsWith(":") ? "\\\\" : "") + "\"") { UseShellExecute = false }); }
            catch (Exception ex) { Log.Write("Nouvelle fenêtre : " + ex.Message); }
        }

        // ---------------------------------------------------------------- navigation
        static string Parent(string p)
        {
            if (string.IsNullOrEmpty(p) || p == ExploData.Recents) return null;
            if (p == ExploData.Recents) return null;
            return Path.GetDirectoryName(p.TrimEnd('\\').EndsWith(":") ? p : p.TrimEnd('\\'));
        }

        void Leave() { CancelEdit(); here.Scroll = scroll.VerticalOffset; here.Focus = focus == null ? null : focus.Path; }

        public void Go(string path) { Go(path, null); }
        void Go(string path, string select)
        {
            if (ExploData.Same(path, here.Path) && here.Query == "") { if (select != null) { var i = shown.FirstOrDefault(x => ExploData.Same(x.Path, select)); if (i != null) { Select(i); Reveal(i); } } else Read(true); return; }
            Leave(); back.Push(here); forward.Clear();
            Enter(new Lieu { Path = path, Focus = select });
        }
        void Enter(Lieu l)
        {
            here = l;
            quiet = true; search.Text = l.Query; quiet = false; searchTimer.Stop();
            FillSide();
            Read(false);
        }
        bool quiet;
        void Back()
        {
            if (back.Count == 0) { if (here.Query != "") { Enter(new Lieu { Path = here.Path }); } return; }
            Leave(); forward.Push(here); Enter(back.Pop());
        }
        void Forward() { if (forward.Count == 0) return; Leave(); back.Push(here); Enter(forward.Pop()); }
        void Up()
        {
            string p = Parent(here.Path);
            if (p != null) Go(p, here.Path);
        }

        void RunSearch()
        {
            string q = search.Text.Trim();
            if (q == here.Query) return;
            if (q == "") { if (back.Count > 0) { here = back.Pop(); } else here = new Lieu { Path = here.Path }; FillSide(); Read(false); return; }
            if (here.Query == "") { Leave(); back.Push(here); forward.Clear(); here = new Lieu { Path = here.Path, Query = q }; }
            else here.Query = q;
            FillSide(); Read(false);
        }

        static bool Media(List<ExploItem> l) { int f = l.Count(x => !x.IsDir); return f > 0 && l.Count(x => x.IsVideo || x.IsImage) * 2 >= f; }

        void PickSort(List<ExploItem> l)
        {
            string s;
            if (here.Path == ExploData.Recents) { tri = ExploTri.Date; desc = true; return; }
            if (sorts.TryGetValue(here.Path, out s)) { var a = s.Split(','); Enum.TryParse(a[0], out tri); desc = a.Length > 1 && a[1] == "1"; return; }
            bool date = Media(l) || ExploData.FolderName(here.Path) == "Téléchargements";
            tri = date ? ExploTri.Date : ExploTri.Nom; desc = date;
        }

        void SetSort(ExploTri t)
        {
            desc = t == tri ? !desc : t != ExploTri.Nom; tri = t;
            if (here.Path != ExploData.Recents) sorts[here.Path] = t + "," + (desc ? 1 : 0);
            Order(all); Relayout();
        }

        /// <summary>Lit le dossier en arrière-plan. « same » : même dossier, on garde la sélection et la position.</summary>
        void Read(bool same)
        {
            int mine = ++ticket;
            var l = here; var old = same ? all : new List<ExploItem>();
            Busy = true;
            if (!same) { StopMedia(); FillTop(); Watch(); selected.Clear(); focus = anchor = null; count.Text = ""; }
            if (l.Query != "")
            {
                if (same) { Busy = false; return; }
                Search(l, mine); return;
            }
            var t = new Thread(delegate ()
            {
                List<ExploItem> list = null; string err = null;
                try { list = l.Path == ExploData.Recents ? ExploData.ListRecents() : ExploData.List(l.Path); }
                catch (UnauthorizedAccessException) { err = "Windows ne laisse pas ouvrir ce dossier."; }
                catch (DirectoryNotFoundException) { err = "Ce dossier n'existe plus."; }
                catch (Exception ex) { err = "Ce dossier ne peut pas être lu."; Log.Write("Lecture : " + ex.Message); }
                Dispatcher.BeginInvoke(new Action(delegate
                {
                    if (mine != ticket) return;
                    Busy = false;
                    if (list == null) { all = new List<ExploItem>(); message = err; Relayout(); ShowPreview(); return; }
                    message = null;
                    if (same)
                    {
                        // Les fichiers inchangés gardent leur miniature
                        var was = new Dictionary<string, ExploItem>(StringComparer.OrdinalIgnoreCase);
                        foreach (var o in old) was[o.Path] = o;
                        bool changed = list.Count != old.Count;
                        for (int i = 0; i < list.Count; i++)
                        {
                            ExploItem o;
                            if (was.TryGetValue(list[i].Path, out o) && o.Name == list[i].Name && o.Size == list[i].Size && o.Date == list[i].Date && o.Attr == list[i].Attr) list[i] = o; else changed = true;
                        }
                        if (!changed && pending == null) return;
                        var keep = new HashSet<string>(pending ?? selected.Select(x => x.Path).ToList(), StringComparer.OrdinalIgnoreCase);
                        bool reveal = pending != null; pending = null;
                        selected.Clear(); foreach (var i in list) if (keep.Contains(i.Path)) selected.Add(i);
                        string f = focus == null ? null : focus.Path;
                        focus = list.FirstOrDefault(x => x.Path == f && selected.Contains(x)) ?? selected.FirstOrDefault(); anchor = focus;
                        Order(list); Relayout(); ShowPreview();
                        if (reveal && focus != null) Reveal(focus);
                        if (reveal && renameNext && focus != null) BeginRename(focus);
                        renameNext = false;
                    }
                    else
                    {
                        PickSort(list); Order(list);
                        jump = true; scroll.ScrollToVerticalOffset(0); Relayout();
                        var f = l.Focus == null ? null : list.FirstOrDefault(x => ExploData.Same(x.Path, l.Focus));
                        if (f != null) { selected.Add(f); focus = anchor = f; }
                        scroll.UpdateLayout(); scroll.ScrollToVerticalOffset(l.Scroll); goal = l.Scroll; jump = false;
                        if (f != null && l.Scroll == 0) Reveal(f);
                        Realise(true); ShowPreview(); FadeIn();
                    }
                }));
            }) { IsBackground = true };
            t.SetApartmentState(ApartmentState.STA); // les raccourcis récents passent par Windows
            t.Start();
        }
        List<string> pending; bool renameNext;

        void Search(Lieu l, int mine)
        {
            all = new List<ExploItem>(); message = "Recherche…"; Relayout(); ShowPreview();
            var roots = new List<string>();
            if (l.Path != ExploData.Recents) roots.Add(l.Path);
            roots.AddRange(ExploData.Places().Where(p => p.Value != ExploData.Recents).Select(p => p.Value));
            roots.AddRange(favoris);
            var t = new Thread(delegate ()
            {
                bool more = false;
                try
                {
                    more = ExploData.Search(roots, l.Query, 500, () => mine != ticket || here != l, b => Dispatcher.BeginInvoke(new Action(delegate
                    {
                        if (mine != ticket) return;
                        message = null; var n = all.Concat(b).ToList(); Order(n); Relayout();
                    })));
                }
                catch (Exception ex) { Log.Write("Recherche : " + ex.Message); }
                Dispatcher.BeginInvoke(new Action(delegate
                {
                    if (mine != ticket) return;
                    Busy = false; partial = more; message = all.Count == 0 ? "Rien ne s'appelle « " + l.Query + " »." : null; Relayout(); partial = false;
                }));
            }) { IsBackground = true, Priority = ThreadPriority.BelowNormal };
            t.Start();
        }
        bool partial;

        void Watch()
        {
            if (watcher != null) { watcher.Dispose(); watcher = null; }
            if (here.Path == ExploData.Recents || here.Query != "" || !Directory.Exists(here.Path)) return;
            try
            {
                var w = new FileSystemWatcher(here.Path) { NotifyFilter = NotifyFilters.FileName | NotifyFilters.DirectoryName | NotifyFilters.Size | NotifyFilters.LastWrite };
                Action poke = delegate { Dispatcher.BeginInvoke(new Action(delegate { if (w == watcher && !watchTimer.IsEnabled) watchTimer.Start(); })); };
                w.Created += delegate { poke(); }; w.Deleted += delegate { poke(); }; w.Changed += delegate { poke(); }; w.Renamed += delegate { poke(); };
                watcher = w; w.EnableRaisingEvents = true;
            }
            catch (Exception ex) { Log.Write("Surveillance du dossier : " + ex.Message); }
        }

        // ---------------------------------------------------------------- message du bas
        void Say(string text, Func<ExploActions.Result> back)
        {
            if (string.IsNullOrEmpty(text)) return;
            var row = H(T(text, 13, OnFill));
            if (back != null) row.Children.Add(Mg(Btn(Mg(T("Annuler", 13, OnFill, true), 14, 0, 14, 1), B(dark ? "#1A000000" : "#26FFFFFF"), B(dark ? "#33000000" : "#40FFFFFF"), 14, "Annuler", Undo), 14, 0, 0, 0));
            else row.Margin = new Thickness(0, 0, 12, 0);
            foreach (var b in row.Children.OfType<Button>()) b.Height = 28;
            toast.Child = row; toast.Visibility = Visibility.Visible;
            toast.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(160)));
            toast.RenderTransform.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(12, 0, TimeSpan.FromMilliseconds(220)) { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } });
            toastTimer.Stop(); toastTimer.Interval = TimeSpan.FromSeconds(back != null ? 7 : 4); toastTimer.Start();
        }
        void HideToast()
        {
            toastTimer.Stop();
            var a = new DoubleAnimation(0, TimeSpan.FromMilliseconds(160));
            a.Completed += delegate { if (!toastTimer.IsEnabled) toast.Visibility = Visibility.Collapsed; };
            toast.BeginAnimation(OpacityProperty, a);
        }

        // ---------------------------------------------------------------- actions
        /// <summary>Lance une action, puis relit le dossier, sélectionne le résultat et propose d'annuler.</summary>
        void Do(Func<ExploActions.Result> work, bool select)
        {
            string dir = here.Path; Working++;
            ExploActions.Run(work, r =>
            {
                Working--;
                if (closing) { if (Working == 0) Close(); return; }
                if (r.Undo != null) undo.Push(r.Undo);
                Say(r.Message, r.Undo);
                if (here.Path != dir) return;
                if (here.Query != "")
                {
                    // Dans des résultats : retirer ce qui n'existe plus, montrer le nouveau nom
                    foreach (var s in r.Select) if (!all.Any(x => ExploData.Same(x.Path, s)) && ExploActions.Exists(s)) { var i = ExploData.Make(s); i.Stamped = false; all.Add(i); }
                    all.RemoveAll(x => !ExploActions.Exists(x.Path)); selected.RemoveWhere(x => !all.Contains(x)); if (focus != null && !all.Contains(focus)) focus = null;
                    Order(all); Relayout(); ShowPreview(); return;
                }
                pending = select && r.Select.Count > 0 ? r.Select : selected.Select(x => x.Path).ToList();
                Read(true);
            });
        }
        internal int Working; bool closing;

        void Undo() { HideToast(); if (undo.Count == 0) return; var u = undo.Pop(); Do(u, true); }

        List<string> Paths() { return shown.Where(selected.Contains).Select(x => x.Path).ToList(); }

        void DeleteSelected()
        {
            var p = Paths(); if (p.Count == 0) return;
            StopMedia(); // une vidéo en lecture bloquerait sa suppression
            Do(() => ExploActions.Delete(p), false);
        }
        void CopySelected(bool cut)
        {
            var p = Paths(); if (p.Count == 0) return;
            if (!ExploActions.ToClipboard(p, cut)) { Say("La copie n'a pas marché, réessaie.", null); return; }
            cutting = cut ? new HashSet<string>(p) : new HashSet<string>(); foreach (var v in visuals.Values) v.Update();
            if (!cut) Say(p.Count > 1 ? p.Count + " éléments copiés, colle-les où tu veux" : "Copié, colle-le où tu veux", null);
        }
        HashSet<string> cutting = new HashSet<string>();
        bool CanWrite { get { return here.Path != ExploData.Recents && here.Query == ""; } }
        void Paste(string into)
        {
            bool cut; var f = ExploActions.FromClipboard(out cut);
            if (f.Count == 0) { Say("Rien à coller.", null); return; }
            var o = hwnd;
            cutting.Clear();
            if (cut) try { Clipboard.Clear(); } catch { }
            Do(() => ExploActions.Transfer(f, into, cut, o), true);
        }
        void NewFolder() { if (!CanWrite) return; string d = here.Path; renameNext = true; Do(() => ExploActions.NewFolder(d), true); }
        void ShareSelected()
        {
            var p = Paths(); if (p.Count == 0) return;
            if (!ExploActions.Share(hwnd, p)) CopySelected(false);
        }

        void OpenItem(ExploItem it)
        {
            if (it == null) return;
            if (it.IsDir) { Go(it.Path); return; }
            if (it.Ext == ".lnk") { string t = ExploData.LinkTarget(it.Path); if (!string.IsNullOrEmpty(t) && Directory.Exists(t)) { Go(t); return; } }
            StopMedia();
            string err = ExploActions.Open(it.Path);
            if (err != null) Say(err, null);
        }
        void OpenSelected()
        {
            var s = shown.Where(selected.Contains).ToList();
            if (s.Count == 1) OpenItem(s[0]); else foreach (var i in s.Where(x => !x.IsDir).Take(15)) OpenItem(i);
        }

        // ---------------------------------------------------------------- menus
        ContextMenu Menu() { var m = new ContextMenu(); m.Resources.MergedDictionaries.Add(skin); m.Style = (Style)skin.MergedDictionaries[0][typeof(ContextMenu)]; m.PlacementTarget = this; return m; }
        MenuItem Mi(string text, int glyph, Action click) { var i = new MenuItem { Header = text }; if (glyph != 0) i.Icon = G(glyph, 13, Ink); i.Click += delegate { click(); }; return i; }
        Separator Sep() { return new Separator { Style = (Style)skin.MergedDictionaries[0]["GaletSep"] }; }

        ContextMenu MenuFor(ExploItem it)
        {
            var m = Menu();
            if (it == null)
            {
                foreach (var t in new[] { ExploTri.Date, ExploTri.Nom, ExploTri.Taille }) { var k = t; m.Items.Add(Mi("Trier par " + k.ToString().ToLowerInvariant(), k == tri ? (desc ? 0xE74B : 0xE74A) : 0, delegate { SetSort(k); })); }
                if (CanWrite)
                {
                    m.Items.Add(Sep());
                    m.Items.Add(Mi("Nouveau dossier", 0xE8F4, NewFolder));
                    m.Items.Add(Mi("Coller", 0xE77F, delegate { Paste(here.Path); }));
                    if (undo.Count > 0) m.Items.Add(Mi("Annuler la dernière action", 0xE7A7, Undo));
                    m.Items.Add(Sep());
                    m.Items.Add(Mi("Ouvrir avec l'explorateur Windows", 0xE8A7, delegate { ExploActions.InWindows(here.Path, false); }));
                }
                return m;
            }
            bool one = selected.Count == 1;
            if (one) m.Items.Add(new MenuItem { Header = it.Name.Length > 40 ? it.Name.Substring(0, 39) + "…" : it.Name, FontWeight = FontWeights.SemiBold, IsHitTestVisible = false });
            else m.Items.Add(new MenuItem { Header = selected.Count + " éléments", FontWeight = FontWeights.SemiBold, IsHitTestVisible = false });
            m.Items.Add(Sep());
            m.Items.Add(Mi("Ouvrir", 0xE838, OpenSelected));
            if (one && it.IsDir) m.Items.Add(Mi("Ouvrir dans une nouvelle fenêtre", 0xE8A7, delegate { NewWindow(it.Path); }));
            if (one && !it.IsDir) m.Items.Add(Mi("Ouvrir avec…", 0xE7AC, delegate { ExploActions.OpenWith(it.Path, hwnd); }));
            if (one && !CanWrite) m.Items.Add(Mi("Aller à son dossier", 0xE8DA, delegate { Go(Path.GetDirectoryName(it.Path), it.Path); }));
            m.Items.Add(Sep());
            m.Items.Add(Mi("Copier", 0xE8C8, delegate { CopySelected(false); }));
            m.Items.Add(Mi("Couper", 0xE8C6, delegate { CopySelected(true); }));
            if (one && it.IsDir) m.Items.Add(Mi("Coller dedans", 0xE77F, delegate { Paste(it.Path); }));
            if (one) m.Items.Add(Mi("Renommer", 0xE8AC, delegate { BeginRename(it); }));
            m.Items.Add(Mi("Partager", 0xE72D, ShareSelected));
            m.Items.Add(Mi("Supprimer", 0xE74D, DeleteSelected));
            if (one)
            {
                m.Items.Add(Sep());
                if (it.IsDir) { bool f = favoris.Any(x => ExploData.Same(x, it.Path)); m.Items.Add(Mi(f ? "Retirer des favoris" : "Ajouter aux favoris", f ? 0xE77A : 0xE718, delegate { SetFavori(it.Path, !f); })); }
                m.Items.Add(Mi("Montrer dans l'explorateur Windows", 0xE8A7, delegate { ExploActions.InWindows(it.Path, true); }));
                m.Items.Add(Mi("Propriétés", 0xE946, delegate { ExploActions.Properties(it.Path, hwnd); }));
            }
            return m;
        }

        // ---------------------------------------------------------------- clavier
        string typed = ""; int typedAt;
        void OnKey(object s, KeyEventArgs e)
        {
            var k = e.Key == Key.System ? e.SystemKey : e.Key;
            bool ctrl = (Keyboard.Modifiers & ModifierKeys.Control) != 0, shift = (Keyboard.Modifiers & ModifierKeys.Shift) != 0, alt = (Keyboard.Modifiers & ModifierKeys.Alt) != 0;
            if (editing != null) return; // le champ de renommage gère ses touches
            if (alt && k == Key.Left) { Back(); e.Handled = true; return; }
            if (alt && k == Key.Right) { Forward(); e.Handled = true; return; }
            if (alt && k == Key.Up) { Up(); e.Handled = true; return; }
            if (alt) return;
            if (ctrl && k == Key.F || k == Key.F3) { search.Focus(); search.SelectAll(); e.Handled = true; return; }
            if (ctrl && k == Key.W) { Close(); return; }
            if (ctrl && k == Key.N && !shift) { NewWindow(here.Path); e.Handled = true; return; }
            if (search.IsKeyboardFocused)
            {
                if (k == Key.Escape) { search.Text = ""; searchTimer.Stop(); RunSearch(); scroll.Focus(); e.Handled = true; }
                else if ((k == Key.Down || k == Key.Enter) && shown.Count > 0) { scroll.Focus(); Select(shown[0]); Reveal(shown[0]); e.Handled = true; }
                return;
            }
            e.Handled = true;
            if (ctrl && k == Key.A) { selected.Clear(); foreach (var i in shown) selected.Add(i); Repaint(); ShowPreview(); }
            else if (ctrl && k == Key.C) CopySelected(false);
            else if (ctrl && k == Key.X) CopySelected(true);
            else if (ctrl && k == Key.V) { if (CanWrite) Paste(here.Path); }
            else if (ctrl && k == Key.Z) Undo();
            else if (ctrl && shift && k == Key.N) NewFolder();
            else if (k == Key.Delete) DeleteSelected();
            else if (k == Key.F2) { if (focus != null && selected.Count == 1) BeginRename(focus); }
            else if (k == Key.F5) Read(true);
            else if (k == Key.Enter) OpenSelected();
            else if (k == Key.Back) Back();
            else if (k == Key.Escape) { if (here.Query != "") Back(); else { selected.Clear(); Repaint(); ShowPreview(); } }
            else if (k == Key.Space && typedAt + 900 < Environment.TickCount) { if (selected.Count == 1) TogglePlay(); }
            else if (k == Key.Left || k == Key.Right || k == Key.Up || k == Key.Down || k == Key.Home || k == Key.End || k == Key.PageUp || k == Key.PageDown) Move(k, shift);
            else e.Handled = false;
        }

        protected override void OnTextInput(TextCompositionEventArgs e)
        {
            base.OnTextInput(e);
            if (editing != null || search.IsKeyboardFocused || e.Text.Length == 0 || char.IsControl(e.Text[0])) return;
            if (Environment.TickCount - typedAt > 900) typed = "";
            typedAt = Environment.TickCount; typed += ExploData.Plain(e.Text);
            var it = shown.FirstOrDefault(x => ExploData.Plain(x.Name).StartsWith(typed)) ?? shown.FirstOrDefault(x => ExploData.Plain(x.Title).StartsWith(typed));
            if (it != null) { Select(it); Reveal(it); }
        }
    }
}
