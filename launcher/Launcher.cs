using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using System.Windows.Threading;
using Microsoft.Win32;
using Path = System.IO.Path;

[assembly: System.Runtime.Versioning.TargetFramework(".NETFramework,Version=v4.8", FrameworkDisplayName = ".NET Framework 4.8")]

namespace Galet
{
    /// <summary>
    /// Lanceur et centre de réglages de Galet : démarre / arrête le dock et règle tout (applis, apparence,
    /// barre Windows, fond d'écran animé, démarrage). Chaque changement est enregistré dans config.json
    /// et appliqué tout de suite au dock en marche.
    /// </summary>
    static class LauncherProgram
    {
        [STAThread]
        static void Main(string[] args)
        {
            Fluid.Setup();
            // Mode de vérification : « --capture <dossier> » enregistre chaque page en PNG sans afficher de fenêtre.
            if (args.Length == 2 && args[0] == "--intro-capture")
            {
                var introApp = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
                Look.Install(introApp);
                introApp.Startup += delegate { AsciiIntro.CaptureFrames(args[1], 1364, 760); introApp.Shutdown(); };
                introApp.Run();
                return;
            }
            if (args.Length == 2 && args[0] == "--capture")
            {
                var capApp = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
                Look.Install(capApp);
                capApp.Startup += delegate
                {
                    var w = new LauncherWindow();
                    w.CaptureAllPages(args[1]);
                    capApp.Shutdown();
                };
                capApp.Run();
                return;
            }

            // Un seul fichier à cliquer : Galet s'installe (ou se met à jour) puis la copie installée prend le relais.
            string installed = null;
            try { installed = Installer.Run(); }
            catch (Exception ex) { Log.Write("Installation : " + ex); }
            if (Array.IndexOf(args, "--maj") >= 0)
            {
                // Mise à jour automatique : le dock repart tout seul, sans ouvrir les réglages.
                string dock = Path.Combine(Installer.Dir, "GaletDock.exe");
                if (File.Exists(dock)) Process.Start(new ProcessStartInfo(dock, "--relance") { UseShellExecute = false, WorkingDirectory = Installer.Dir });
                return;
            }
            if (installed != null)
            {
                Process.Start(new ProcessStartInfo(installed) { UseShellExecute = false, WorkingDirectory = Path.GetDirectoryName(installed) });
                return;
            }

            bool created;
            using (new Mutex(true, "Local\\Galet.Launcher", out created))
            {
                if (!created)
                {
                    // Déjà ouvert : on le ramène au premier plan.
                    IntPtr h = Native.FindWindow(null, LauncherWindow.WindowTitle);
                    if (h != IntPtr.Zero) { Native.ShowWindow(h, Native.SW_RESTORE); Native.SetForegroundWindow(h); }
                    return;
                }
                var app = new Application { ShutdownMode = ShutdownMode.OnMainWindowClose };
                Look.Install(app);
                app.DispatcherUnhandledException += delegate (object s, DispatcherUnhandledExceptionEventArgs e)
                {
                    Log.Write("Lanceur : " + e.Exception);
                    MessageBox.Show(e.Exception.Message, "Galet", MessageBoxButton.OK, MessageBoxImage.Warning);
                    e.Handled = true;
                };
                var win = new LauncherWindow();
                app.Run(win);
            }
        }
    }

    partial class LauncherWindow : Window
    {
        public const string WindowTitle = "Galet — Réglages";
        // Pas « Galet.exe » : le pilote NVIDIA le confond avec le jeu Galet: Combat Evolved (couleurs faussées).
        static readonly string GaletExe = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "GaletDock.exe");

        GaletConfig cfg;
        bool dark, loading;
        FrameworkElement ui;
        readonly Dictionary<string, FrameworkElement> pages = new Dictionary<string, FrameworkElement>();
        DispatcherTimer statusTimer;

        public LauncherWindow()
        {
            Startup.ExeOverride = GaletExe;
            cfg = GaletConfig.Load();
            dark = IsDarkMode();

            Title = WindowTitle;
            var work = SystemParameters.WorkArea;
            Width = Math.Min(1480, work.Width - 40); Height = Math.Min(908, work.Height - 40); MinWidth = 1040; MinHeight = 640;
            AllowDrop = true; // glisser des vidéos / GIF / images dans la fenêtre pour les ajouter à la bibliothèque
            WindowStartupLocation = WindowStartupLocation.CenterScreen;
            FontFamily = Look.Text;
            UseLayoutRounding = true;

            dark = WantsDark();
            var wall = cfg.WallpaperLook ? WallColors() : null;
            lookKey = LookKey(dark, wall);
            Look.Apply(this, dark, cfg.WallpaperLook, wall);
            Background = (Brush)Resources["Bg"];
            ui = (FrameworkElement)XamlReader.Parse(Layout.Build());
            Content = ui;

            Icon = Logo(64);
            AnimateLogo();
            WirePicker();

            foreach (var name in PageNames)
            {
                pages[name] = El<FrameworkElement>("Page" + name);
                if (pages[name] is ScrollViewer) Motion.Smooth((ScrollViewer)pages[name]);
            }
            Motion.Smooth(El<ScrollViewer>("LibScroll"));

            WireChrome();
            WireModal();
            WireTheme();
            BuildNav();
            WireSegments(ui);
            WireHome();
            WireDock();
            WireApps();
            WireCrop();
            WireStage();
            WireLibrary();
            WireAdvanced();
            WireUninstall();
            WireFeatures();

            LoadIntoUi();
            GoTo("Library");

            // Sons discrets sur les interrupteurs et les boutons ; chaque curseur met l'aperçu à jour pendant qu'on le glisse.
            EventManager.RegisterClassHandler(typeof(CheckBox), ButtonBase.ClickEvent, new RoutedEventHandler(delegate (object s, RoutedEventArgs e)
            {
                var cb = s as CheckBox;
                if (cb != null && !loading) Sounds.Play(cb.IsChecked == true ? Sounds.On : Sounds.Off);
            }));
            EventManager.RegisterClassHandler(typeof(Button), ButtonBase.ClickEvent, new RoutedEventHandler(delegate { if (!loading) Sounds.Play(Sounds.Tap); }));
            EventManager.RegisterClassHandler(typeof(Slider), RangeBase.ValueChangedEvent, new RoutedPropertyChangedEventHandler<double>(delegate (object s, RoutedPropertyChangedEventArgs<double> e)
            {
                if (!loading && ((Slider)s).Name != "CropZoom") QueueStage();
            }));
            Loaded += delegate
            {
                if (capturing) return;
                Action opened = () => { Sounds.Play(Sounds.Open); Motion.In(El<Border>("Inspector"), Motion.Dialog, 14); };
                if (!GaletRunning) { try { StartGalet(); } catch (Exception ex) { Log.Write("Démarrage du dock : " + ex.Message); } } // le dock démarre tout seul
                if (cfg.IntroAnimation) PlayIntro(opened); else opened();
            };
            Activated += delegate { FollowOtherProgram(); };

            statusTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
            statusTimer.Tick += delegate { UpdateStatus(); FollowOtherProgram(); FollowWallpaperLook(); if (waitingShot && ShotReady) { waitingShot = false; BuildSwatches(); QueueStage(); } };
            statusTimer.Start();
            // Fenêtre en arrière-plan : on vérifie moins souvent.
            Activated += delegate { statusTimer.Interval = TimeSpan.FromSeconds(1); };
            Deactivated += delegate { statusTimer.Interval = TimeSpan.FromSeconds(5); };
            UpdateStatus();
        }

        T El<T>(string name) where T : class { return ui.FindName(name) as T; }

        string currentPage;

        void ShowPage(string name)
        {
            if (name == currentPage) return;
            bool first = currentPage == null;
            if (!first) SaveCrop();
            StopPicking();
            currentPage = name;
            foreach (var kv in pages) kv.Value.Visibility = kv.Key == name ? Visibility.Visible : Visibility.Collapsed;
            var sv = pages[name] as ScrollViewer;
            if (sv != null) sv.ScrollToTop();
            El<Rectangle>("PageFade").Visibility = name == "Library" ? Visibility.Collapsed : Visibility.Visible;
            MoveNav(name, !first);
            if (name == "Library") RefreshLibrary();
            if (name == "Home") RefreshBackupInfo();
            if (name == "Widgets") RefreshFoldersInfo();
            LayoutStage(!first);
            RefreshStage();
            if (first) return;
            Sounds.Play(Sounds.Page);
            Motion.In(pages[name]);
        }

        // ================================================================== Lien avec le dock

        static bool GaletRunning
        {
            get
            {
                Mutex m;
                if (Mutex.TryOpenExisting("Local\\Galet.Dock.SingleInstance", out m)) { m.Dispose(); return true; }
                return false;
            }
        }

        /// <summary>Enregistre et demande au dock d'appliquer tout de suite.</summary>
        /// <summary>Le lanceur ne doit jamais effacer ce que le dock a enregistré entre-temps (dossiers du bureau,
        /// position des widgets) : on reprend ces parties depuis le disque, sauf si on vient de les modifier ici.</summary>
        bool foldersEdited, positionsEdited, pinnedEdited;

        void Save()
        {
            if (loading) return;
            try
            {
                bool outside = GaletConfig.ChangedOutside;
                var disk = GaletConfig.Load();
                if (outside && !capturing) foreach (var p in disk.Library) // fond gardé depuis une bulle pendant que la fenêtre est ouverte
                    if (File.Exists(p) && !cfg.Library.Contains(p, StringComparer.OrdinalIgnoreCase)) cfg.Library.Add(p);
                if (outside && !capturing && !foldersEdited && !pinnedEdited) cfg.Pinned = disk.Pinned; // applis rangées dans le dock entre-temps
                if (!foldersEdited) cfg.DesktopFolders = disk.DesktopFolders;
                if (!positionsEdited) cfg.WidgetPositions = disk.WidgetPositions;
            }
            catch { }
            foldersEdited = positionsEdited = pinnedEdited = false;
            if (cfg.FollowWallpaper()) // autre fond : la page Dock montre les couleurs retenues pour lui
            {
                loading = true;
                try { LoadAppearance(); } finally { loading = false; }
            }
            if (capturing) { QueueStage(); return; }
            cfg.Save();
            QueueStage();
            EventWaitHandle ev;
            if (EventWaitHandle.TryOpenExisting("Local\\Galet.Dock.Reload", out ev)) { ev.Set(); ev.Dispose(); }
            // Les réglages s'appliquent en direct : on ne prévient que si le dock est arrêté.
            if (!GaletRunning) Toast("Galet est arrêté : ce sera appliqué au prochain démarrage");
        }

        /// <summary>Le dock vient d'enregistrer quelque chose (bulle « Garder », icône déplacée…) : la fenêtre se met à jour toute seule.
        /// Rien n'a changé : on ne touche à rien, les vignettes ne clignotent donc plus à chaque retour sur la fenêtre.</summary>
        void FollowOtherProgram()
        {
            if (capturing || picking || modalFrame != null || cropDragging || cropSave.IsEnabled) return;
            if (System.Windows.Input.Mouse.LeftButton == System.Windows.Input.MouseButtonState.Pressed || !GaletConfig.ChangedOutside) return;
            ReloadFromDisk();
            SwitchTheme();
        }

        void ReloadFromDisk()
        {
            try { cfg = GaletConfig.Load(); LoadIntoUi(); } catch (Exception ex) { Log.Write("Relecture : " + ex.Message); }
        }

        void StartGalet()
        {
            if (!File.Exists(GaletExe)) { Ask("Dock introuvable", "Le fichier du dock manque à côté du client :\n" + GaletExe, false, "Compris"); return; }
            Process.Start(new ProcessStartInfo(GaletExe) { UseShellExecute = false, WorkingDirectory = Path.GetDirectoryName(GaletExe) });
        }

        void StopGalet()
        {
            if (!File.Exists(GaletExe)) return;
            Process.Start(new ProcessStartInfo(GaletExe, "--quitter") { UseShellExecute = false, CreateNoWindow = true });
        }

        void RestartGalet()
        {
            StopGalet();
            var t = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(250) };
            int tries = 0;
            t.Tick += delegate
            {
                if (!GaletRunning || ++tries > 40) { t.Stop(); StartGalet(); }
            };
            t.Start();
        }

        void UpdateStatus()
        {
            bool on = GaletRunning;
            El<TextBlock>("StatusTitle").Text = on ? "Dock en marche" : "Dock arrêté";
            El<Ellipse>("StatusDot").Fill = new SolidColorBrush(on ? Color.FromRgb(52, 170, 89) : Color.FromRgb(150, 150, 154));
            El<Button>("BtnStart").Visibility = on ? Visibility.Collapsed : Visibility.Visible;
            El<StackPanel>("StatusRow").Visibility = on ? Visibility.Collapsed : Visibility.Visible; // tout va bien : rien à montrer
        }

        // ================================================================== Pages

        void WireHome()
        {
            El<Button>("BtnStart").Click += delegate { StartGalet(); };
            El<Button>("BtnRestart").Click += delegate { RestartGalet(); };

            El<CheckBox>("TglTaskbar").Click += delegate { cfg.HideWindowsTaskbar = El<CheckBox>("TglTaskbar").IsChecked == true; Save(); };
            El<CheckBox>("TglIntro").Click += delegate { cfg.IntroAnimation = El<CheckBox>("TglIntro").IsChecked == true; Save(); };
            El<Button>("BtnIntroImage").Click += delegate
            {
                var menu = new ContextMenu();
                var pick = new MenuItem { Header = "Choisir une image…" };
                pick.Click += delegate
                {
                    var dlg = new OpenFileDialog { Title = "Image de l'animation d'ouverture", Filter = "Images|*.png;*.jpg;*.jpeg;*.bmp;*.webp" };
                    if (dlg.ShowDialog(this) != true) return;
                    cfg.IntroImage = dlg.FileName;
                    Save();
                    RefreshIntroNote();
                    Toast("Image de l'animation changée", true);
                };
                var wallpaper = new MenuItem { Header = "Utiliser le fond d'écran", IsEnabled = !string.IsNullOrEmpty(cfg.IntroImage) };
                wallpaper.Click += delegate { cfg.IntroImage = null; Save(); RefreshIntroNote(); };
                var replay = new MenuItem { Header = "Revoir l'animation" };
                replay.Click += delegate { PlayIntro(delegate { }); };
                menu.Items.Add(pick); menu.Items.Add(wallpaper); menu.Items.Add(new Separator()); menu.Items.Add(replay);
                menu.PlacementTarget = El<Button>("BtnIntroImage");
                menu.IsOpen = true;
            };
        }

        double lastZoom = 0.38;

        void WireDock()
        {
            foreach (var t in new[] { "ThemeAuto", "ThemeLight", "ThemeDark", "ThemeWall" })
            {
                var rb = El<RadioButton>(t);
                rb.Checked += delegate
                {
                    if (loading) return;
                    cfg.WallpaperLook = (string)rb.Tag == "wall";
                    cfg.Theme = cfg.WallpaperLook ? "dark" : (string)rb.Tag; // le dock et cette fenêtre vont ensemble
                    Save();
                    SwitchTheme();
                };
            }

            var zoom = El<CheckBox>("TglZoom");
            zoom.Click += delegate
            {
                if (zoom.IsChecked != true && cfg.Magnification > 0) lastZoom = cfg.Magnification;
                cfg.Magnification = zoom.IsChecked == true ? lastZoom : 0;
                Save();
            };

            var dockSize = El<Slider>("DockSizeSlider");
            var dockSizeTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(350) };
            dockSizeTimer.Tick += delegate { dockSizeTimer.Stop(); Save(); };
            dockSize.ValueChanged += delegate
            {
                El<TextBlock>("DockSizeValue").Text = Math.Round(dockSize.Value * 100) + " %";
                if (loading) return;
                cfg.DockSize = Math.Round(dockSize.Value, 2);
                dockSizeTimer.Stop(); dockSizeTimer.Start(); // appliqué quand on relâche
            };

            WireWidgets();
            WireFolders();
            WireAppearance();
        }

        /// <summary>Demande l'accord, puis branche la jauge sur Claude Code.</summary>
        bool ConnectClaude()
        {
            var cb = El<CheckBox>("TglDockClaude");
            string problem = null;
            bool ok = Ask("Afficher ta limite Claude ?", "Galet ajoute une ligne d’état à Claude Code, qui lui donne tes pourcentages de session et de semaine. Il faut Claude Code dans un terminal et un abonnement Claude payant. Rien n’est envoyé sur Internet, et éteindre la jauge retire la ligne.", false, "Activer") == 0;
            if (ok)
            {
                try { problem = ClaudeLien.Connect(); }
                catch (Exception ex) { problem = "Les réglages de Claude Code n’ont pas pu être modifiés : " + ex.Message; }
                if (problem == null) Toast("Jauge activée. Envoie un message dans Claude Code pour la remplir.");
                else { ok = false; Ask("La jauge n’est pas activée", problem, false, "Compris"); }
            }
            cb.IsChecked = ok;
            return ok;
        }

        void WireFeatures()
        {
            Action<string, Action<bool>> toggle = (name, set) =>
            {
                var cb = El<CheckBox>(name);
                cb.Click += delegate { set(cb.IsChecked == true); Save(); };
            };
            toggle("TglRunning", v => cfg.ShowRunningApps = v);
            toggle("TglPreviews", v => cfg.WindowPreviews = v);
            toggle("TglIsland", v => { cfg.Island = v; FoldIsland(true); });
            El<ToggleButton>("IslandFold").Click += delegate { FoldIsland(true); };
            var islandTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(120) }; // l'encoche suit le curseur presque en direct
            islandTimer.Tick += delegate { islandTimer.Stop(); Save(); };
            Action<string, string, Action<double>> slide = (name, label, set) =>
            {
                var s = El<Slider>(name);
                s.ValueChanged += delegate
                {
                    El<TextBlock>(label).Text = Math.Round(s.Value * 100) + " %";
                    if (loading) return;
                    set(Math.Round(s.Value, 2));
                    if (!islandTimer.IsEnabled) islandTimer.Start();
                };
            };
            slide("IslandSizeSlider", "IslandSizeValue", v => cfg.IslandSize = v);
            slide("IslandWidthSlider", "IslandWidthValue", v => cfg.IslandWidth = v);
            foreach (var n in new[] { "IslandNotch", "IslandPill" })
            {
                var rb = El<RadioButton>(n);
                rb.Checked += delegate { if (loading) return; cfg.IslandShape = (string)rb.Tag; Save(); };
            }
            El<Button>("BtnNewDockFolder").Click += delegate { AddDockFolder(); };
            toggle("TglDockMedia", v => cfg.DockMedia = v);
            toggle("TglDockClaude", v => { if (!v) ClaudeLien.Disconnect(); cfg.DockClaude = v && ConnectClaude(); });
            toggle("TglTrash", v => cfg.DockTrash = v);
            El<Button>("BtnCursor").Click += delegate { ChooseCursor(); };
            toggle("TglRest", v => cfg.RestScreen = v);
            toggle("TglMuteWin", v => cfg.MuteWindowsNotifs = v);
            toggle("TglUpdate", v => cfg.AutoUpdate = v);
        }

        /// <summary>Les détails de l'encoche ne se déplient que si elle est allumée et qu'on clique sur son nom.</summary>
        void FoldIsland(bool animate)
        {
            var fold = El<ToggleButton>("IslandFold");
            fold.IsEnabled = cfg.Island;
            if (!cfg.Island) fold.IsChecked = false;
            Motion.Reveal(El<StackPanel>("IslandRow"), fold.IsChecked == true, animate);
        }

        void WireWidgets()
        {
            Action<string, Action<bool>> toggle = (name, set) =>
            {
                var cb = El<CheckBox>(name);
                cb.Click += delegate { set(cb.IsChecked == true); Save(); };
            };
            toggle("TglWWeather", v => { cfg.WidgetWeather = v; Motion.Reveal(El<Grid>("CityRow"), v); });
            toggle("TglWSystem", v => cfg.WidgetSystem = v);
            toggle("TglWNetwork", v => cfg.WidgetNetwork = v);
            toggle("TglWDevices", v => cfg.WidgetDevices = v);

            var city = El<TextBox>("CityBox");
            city.TextChanged += delegate { El<TextBlock>("CityHint").Visibility = city.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed; };
            Action saveCity = () =>
            {
                string v = city.Text.Trim();
                if (v == (cfg.WeatherCity ?? "")) return;
                cfg.WeatherCity = v;
                Save();
            };
            city.LostFocus += delegate { saveCity(); };
            city.KeyDown += delegate (object s, KeyEventArgs e) { if (e.Key == Key.Enter) { saveCity(); Keyboard.ClearFocus(); } };

        }

        void WireApps()
        {
            El<Button>("BtnAddApp").Click += delegate
            {
                var menu = new ContextMenu();
                menu.Items.Add(Entry("\uECAA", "Une appli", AddApp));
                menu.Items.Add(Entry("\uE8B7", "Un dossier", AddDockFolder));
                OpenMenu(menu, El<Button>("BtnAddApp"));
            };
            El<Button>("BtnOptions").Click += delegate
            {
                var menu = new ContextMenu();
                Action<string, string> check = (name, text) => { var cb = El<CheckBox>(name); menu.Items.Add(Entry(cb.IsChecked == true ? "\uE73E" : null, text, delegate { cb.IsChecked = cb.IsChecked != true; cb.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent, cb)); })); };
                Action<string, string, string> press = (icon, name, text) => menu.Items.Add(Entry(icon, text, delegate { var b = El<Button>(name); b.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent, b)); }));
                check("TglUpdate", "Mises à jour automatiques");
                check("TglMuteWin", "Couper les notifs de Windows");
                menu.Items.Add(new Separator());
                press("\uE81C", "BtnRestoreBackup", "Sauvegardes");
                press("\uE72C", "BtnRestart", "Redémarrer le dock");
                press("\uE74D", "BtnUninstall", "Désinstaller Galet");
                OpenMenu(menu, El<Button>("BtnOptions"));
            };
        }

        void WireAdvanced()
        {
            El<Button>("BtnRestoreBackup").Click += delegate
            {
                var menu = new ContextMenu();
                menu.Items.Add(Entry("\uE74E", "Sauvegarder maintenant", delegate { Backups.Snapshot(true); RefreshBackupInfo(); Toast("Sauvegarde faite", true); }));
                menu.Items.Add(new Separator());
                var list = Backups.List();
                if (list.Count == 0) menu.Items.Add(Entry(null, "Aucune sauvegarde pour l’instant", null, false));
                foreach (var file in list.Take(6))
                {
                    var path = file;
                    var when = File.GetLastWriteTime(path);
                    menu.Items.Add(Entry("\uE81C", when.ToString("dddd d MMMM, HH:mm"), delegate
                    {
                        if (Ask("Revenir à cette sauvegarde ?", "Tes réglages reviennent à ceux du " + when.ToString("d MMMM à HH:mm") + ". Les réglages actuels sont sauvegardés avant.", false, "Restaurer") != 0) return;
                        if (!GaletConfig.ImportFrom(path)) { Toast("Cette sauvegarde est illisible"); return; }
                        cfg = GaletConfig.Load();
                        foldersEdited = positionsEdited = true; // la sauvegarde fait foi, dossiers compris
                        Save();
                        LoadIntoUi();
                        RefreshBackupInfo();
                        Toast("Réglages restaurés", true);
                    }));
                }
                menu.Items.Add(new Separator());
                menu.Items.Add(Entry("\uE7A7", "Revenir aux réglages d’origine", ResetSettings));
                OpenMenu(menu, El<Button>("BtnOptions"));
            };
        }

        void ResetSettings()
        {
            if (Ask("Réinitialiser les réglages ?", "Les applis épinglées, leur ordre et le fond d’écran reviennent à l’origine. Une sauvegarde est faite avant, tu pourras la restaurer ici.", true, "Réinitialiser") != 0) return;
            Backups.Snapshot(true);
            string prev = cfg.PreviousWallpaper;
            var keepFolders = cfg.DesktopFolders; // les raccourcis rangés restent dans leurs dossiers
            try { File.Delete(GaletConfig.FilePath); } catch { }
            cfg = GaletConfig.Load();          // recrée les réglages par défaut
            cfg.PreviousWallpaper = prev;     // permet au dock de rétablir le fond d'origine
            cfg.DesktopFolders = keepFolders;
            foldersEdited = positionsEdited = true;
            Save();
            LoadIntoUi();
            Toast("Réglages d’origine rétablis", true);
        }

        void RefreshBackupInfo()
        {
            var list = Backups.List();
            El<TextBlock>("BackupInfo").Text = list.Count == 0 ? "Une copie est faite dès qu'un réglage change."
                : "La dernière " + Ago(File.GetLastWriteTime(list[0])) + ".";
        }

        static string Ago(DateTime t)
        {
            var d = DateTime.Now - t;
            if (d.TotalMinutes < 1) return "à l'instant";
            if (d.TotalMinutes < 60) return "il y a " + (int)d.TotalMinutes + " min";
            if (d.TotalHours < 24) return "il y a " + (int)d.TotalHours + " h";
            return "le " + t.ToString("d MMMM");
        }

        // ------------------------------------------------------------------ Dossiers du bureau

        void WireFolders()
        {
            El<Button>("BtnNewDesktopFolder").Click += delegate
            {
                cfg.DesktopFolders.Add(DesktopFolder.Create(FolderStore.NewName(cfg)));
                foldersEdited = true;
                Save();
                RefreshFoldersInfo();
                Toast("Dossier créé sur le bureau", true);
            };
        }

        void RefreshFoldersInfo()
        {
            int n = cfg.DesktopFolders.Count;
            El<TextBlock>("FoldersInfo").Text = n == 0 ? "Pour ranger les raccourcis du bureau." : string.Join(", ", cfg.DesktopFolders.Select(f => f.Name).ToArray());
        }

        // ================================================================== Remplissage de l'interface

        void LoadIntoUi()
        {
            loading = true;
            try
            {
                El<CheckBox>("TglTaskbar").IsChecked = cfg.HideWindowsTaskbar;
                El<CheckBox>("TglIntro").IsChecked = cfg.IntroAnimation;
                RefreshIntroNote();
                Sounds.Enabled = cfg.UiSounds;
                string theme = (cfg.Theme ?? "auto").ToLowerInvariant();
                El<RadioButton>(cfg.WallpaperLook ? "ThemeWall" : theme == "light" ? "ThemeLight" : theme == "dark" ? "ThemeDark" : "ThemeAuto").IsChecked = true;
                El<CheckBox>("TglDockMedia").IsChecked = cfg.DockMedia;
                El<CheckBox>("TglDockClaude").IsChecked = cfg.DockClaude;
                El<CheckBox>("TglRunning").IsChecked = cfg.ShowRunningApps;
                El<CheckBox>("TglPreviews").IsChecked = cfg.WindowPreviews;
                El<CheckBox>("TglIsland").IsChecked = cfg.Island;
                FoldIsland(false);
                El<Slider>("IslandSizeSlider").Value = cfg.IslandSize; El<TextBlock>("IslandSizeValue").Text = Math.Round(cfg.IslandSize * 100) + " %";
                El<Slider>("IslandWidthSlider").Value = cfg.IslandWidth; El<TextBlock>("IslandWidthValue").Text = Math.Round(cfg.IslandWidth * 100) + " %";
                El<RadioButton>(cfg.IslandShape == "pilule" ? "IslandPill" : "IslandNotch").IsChecked = true;
                El<CheckBox>("TglTrash").IsChecked = cfg.DockTrash;
                RefreshCursors();
                El<CheckBox>("TglRest").IsChecked = cfg.RestScreen;
                El<CheckBox>("TglMuteWin").IsChecked = cfg.MuteWindowsNotifs;
                El<CheckBox>("TglUpdate").IsChecked = cfg.AutoUpdate;
                El<CheckBox>("TglZoom").IsChecked = cfg.Magnification > 0;
                Motion.Reveal(El<Grid>("CityRow"), cfg.WidgetWeather, false);
                double ds = cfg.DockSize <= 0 ? 1 : cfg.DockSize;
                El<Slider>("DockSizeSlider").Value = ds;
                El<TextBlock>("DockSizeValue").Text = Math.Round(ds * 100) + " %";
                LoadAppearance();
                RefreshFoldersInfo();
                RefreshBackupInfo();
                El<CheckBox>("TglWWeather").IsChecked = cfg.WidgetWeather;
                El<CheckBox>("TglWSystem").IsChecked = cfg.WidgetSystem;
                El<CheckBox>("TglWNetwork").IsChecked = cfg.WidgetNetwork;
                El<CheckBox>("TglWDevices").IsChecked = cfg.WidgetDevices;
                if (!El<TextBox>("CityBox").IsKeyboardFocused) El<TextBox>("CityBox").Text = cfg.WeatherCity ?? "";
                RefreshLibrary();
            }
            finally { loading = false; }
            QueueStage();
        }

        void AddDockFolder()
        {
            if (!capturing) try { cfg.Pinned = GaletConfig.Load().Pinned; } catch { } // le dock a pu changer entre-temps
            var names = new HashSet<string>(cfg.Pinned.Where(p => p.IsFolder()).Select(p => p.Name), StringComparer.OrdinalIgnoreCase);
            string name = "Dossier";
            for (int i = 2; names.Contains(name); i++) name = "Dossier " + i;
            cfg.Pinned.Add(PinnedApp.NewFolder(name));
            pinnedEdited = true;
            Save();
            Toast("Dossier créé dans le dock", true);
        }

        void AddApp()
        {
            var dlg = new OpenFileDialog
            {
                Title = "Ajouter une appli au dock",
                Filter = "Applications et raccourcis|*.exe;*.lnk|Tous les fichiers|*.*",
                InitialDirectory = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonStartMenu), "Programs"),
                Multiselect = true,
                DereferenceLinks = false
            };
            if (dlg.ShowDialog(this) != true) return;
            foreach (var f in dlg.FileNames)
            {
                string name = Path.GetFileNameWithoutExtension(f);
                if (f.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) name = WindowTracker.FriendlyName(f, name);
                cfg.Pinned.Add(new PinnedApp { Name = name, Path = f });
                pinnedEdited = true;
            }
            Save();
            Toast(dlg.FileNames.Length > 1 ? "Applis ajoutées au dock" : "Appli ajoutée au dock", true);
        }

        // ================================================================== Apparence

        static bool IsDarkMode()
        {
            try
            {
                using (var k = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize"))
                {
                    object v = k == null ? null : k.GetValue("AppsUseLightTheme");
                    return v is int && (int)v == 0;
                }
            }
            catch { return false; }
        }

        static BitmapSource logoImage;

        /// <summary>Image du logo Galet (embarquée dans l'exe).</summary>
        static BitmapSource LogoImage()
        {
            if (logoImage != null) return logoImage;
            try
            {
                using (var s = typeof(LauncherWindow).Assembly.GetManifestResourceStream("logo.png"))
                {
                    if (s == null) return null;
                    var bi = new BitmapImage();
                    bi.BeginInit();
                    bi.CacheOption = BitmapCacheOption.OnLoad;
                    bi.StreamSource = s;
                    bi.EndInit();
                    bi.Freeze();
                    logoImage = bi;
                }
            }
            catch { }
            return logoImage;
        }

        /// <summary>Logo Galet : le G dans une tuile aux coins arrondis.</summary>
        public static BitmapSource Logo(int px)
        {
            var dv = new DrawingVisual();
            RenderOptions.SetBitmapScalingMode(dv, BitmapScalingMode.HighQuality);
            using (var dc = dv.RenderOpen())
            {
                double s = px;
                var img = LogoImage();
                var tile = new RectangleGeometry(new Rect(0, 0, s, s), s * 0.24, s * 0.24);
                if (img != null)
                {
                    dc.PushClip(tile);
                    dc.DrawImage(img, new Rect(0, 0, s, s));
                    dc.Pop();
                }
                else dc.DrawGeometry(new SolidColorBrush(Color.FromRgb(96, 112, 160)), null, tile);
            }
            var rtb = new RenderTargetBitmap(px, px, 96, 96, PixelFormats.Pbgra32);
            rtb.Render(dv);
            rtb.Freeze();
            return rtb;
        }
    }

    /// <summary>Accès au fond d'écran Windows (version autonome pour le lanceur).</summary>
    static class LiveWallpaperStatic
    {
        public static string GetWindowsWallpaper()
        {
            var sb = new System.Text.StringBuilder(1024);
            return Native.SystemParametersInfo(0x0073, (uint)sb.Capacity, sb, 0) ? sb.ToString() : null;
        }
        public static void SetWindowsWallpaper(string file)
        {
            if (file != null) Native.SystemParametersInfo(0x0014, 0, file, 0x03);
        }
    }
}
