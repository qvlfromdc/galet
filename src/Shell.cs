using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Microsoft.Win32;

namespace Galet
{
    /// <summary>
    /// Chef d'orchestre de Galet : un dock par écran, la configuration partagée, le fond d'écran animé
    /// et le masquage des barres des tâches Windows sur tous les écrans.
    /// </summary>
    static class Shell
    {
        public static Application App;
        public static GaletConfig Cfg;
        public static readonly LiveWallpaper Live = new LiveWallpaper();

        static readonly List<Dock> docks = new List<Dock>();
        static string monitorsKey = "";
        static bool dockedOnAll;
        static int lastWinE = Environment.TickCount - 10000;
        static DispatcherTimer timer;

        public static void Start(Application app)
        {
            App = app;
            ImportPending();
            Cfg = GaletConfig.Load();
            if (FolderStore.Repair(Cfg)) Cfg.Save();
            try { StoredIcons.Repair(Cfg); } catch (Exception ex) { Log.Write("Icônes des raccourcis rangés : " + ex.Message); }
            IconStyle.Current = Cfg.IconStyle;
            UiSound.Configure(Cfg.UiSounds ? Cfg.SoundPack : "off", Cfg.SoundVolume);

            if (Cfg.HideWindowsTaskbar && !Program.KeepTaskbar) WindowsTaskbar.Hide();
            else WindowsTaskbar.Restore();

            // Démarrage avec Windows : on (ré)écrit l'entrée à chaque lancement, avec le chemin actuel de GaletDock.exe
            // (si le dossier de Galet a été déplacé, le démarrage automatique reste valable).
            try { Startup.Auto(); }
            catch (Exception ex) { Log.Write("Démarrage avec Windows : " + ex.Message); }

            Try("Musique en cours", NowPlaying.Start);
            Try("Limite Claude", ClaudeUsage.Start);
            try { Badges.Start(); } catch (Exception ex) { Log.Write("Pastilles : " + ex.Message); }
            FullscreenWatch.Changed += delegate (IntPtr mon) { foreach (var d in docks) d.ApplyFullscreen(mon); if (island != null) island.ApplyFullscreen(mon); Live.OnFullscreen(mon != IntPtr.Zero); };
            Try("Plein écran", FullscreenWatch.Start);
            Memoire.Later(25); // les images du démarrage ne servent plus
            // Touche Windows seule : menu de Galet (sur l'écran où se trouve la souris, sinon le premier dock).
            WinKey.Tapped += delegate
            {
                if (docks.Count == 0) return;
                Native.POINT pt; Native.GetCursorPos(out pt);
                Dock target = docks[0];
                foreach (var d in docks) if (d.OnMonitor(pt.x, pt.y)) { target = d; break; }
                target.ToggleStartFromKey();
            };
            // Win + V : presse-papiers de Galet.
            // Win + E : explorateur de Galet.
            WinKey.Combo = delegate (uint vk)
            {
                if (vk == 0x45)
                {
                    // Touche gardée enfoncée : une seule fenêtre.
                    int now = Environment.TickCount, since = unchecked(now - lastWinE); lastWinE = now;
                    if (since < 0 || since > 700) App.Dispatcher.BeginInvoke(new Action(WindowTracker.OpenFiles));
                    return true;
                }
                if (vk != 0x56 || !Cfg.ClipboardHistory || docks.Count == 0) return false;
                App.Dispatcher.BeginInvoke(new Action(delegate
                {
                    if (docks.Count == 0) return;
                    Native.POINT pt; Native.GetCursorPos(out pt);
                    Dock target = docks[0];
                    foreach (var d in docks) if (d.OnMonitor(pt.x, pt.y)) { target = d; break; }
                    target.ToggleClipboard();
                }));
                return true;
            };
            Try("Touche Windows", WinKey.Start);
            // Le dock d'abord ; le reste arrive ensuite, un morceau à la fois, entre deux images :
            // rien ne fige l'animation d'arrivée.
            Try("Icône Explorateur", delegate { if (Cfg.PinExplorer()) Cfg.Save(); });
            Try("Dock", BuildDocks);
            Soon("Widgets", BuildExtras);
            Soon("Dossiers", BuildFolders);
            Soon("Corbeille", delegate { RecycleBin.Apply(Cfg); });
            Soon("Dossiers de Windows", delegate { FolderLink.Apply(!Cfg.FoldersInWindows); });
            Soon("Téléchargements", TaskProgress.Start);              // affichés sur les icônes du dock
            Soon("Presse-papiers", ClipHistory.Start);
            Soon("Fenêtres calées", Snap.Start);
            Soon("Effet de réduction", Genie.Start);
            Soon("Allure des fenêtres", WindowLook.Start);
            Soon("Bulles de notification", Bubbles.Start);
            Soon("Fonds téléchargés", WallpaperCatcher.Start);
            Soon("Menu du bureau", DesktopMenu.Start);
            Soon("Écran de repos", RestScreen.Start);
            Soon("Sauvegarde", delegate { Backups.Snapshot(false); });
            // Icônes du bureau : un peu après le démarrage (l'Explorateur doit être prêt).
            var iconsTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(3) };
            iconsTimer.Tick += delegate { iconsTimer.Stop(); DesktopIcons.Sync(); };
            iconsTimer.Start();

            Live.SnapshotReady += OnWallpaperSnapshot;
            Live.Failed += delegate (string message, string storeId)
            {
                // Plutôt qu'un écran noir : on prévient et on remet le fond d'avant.
                RemoveWallpaper();
                if (storeId != null)
                {
                    var r = MessageBox.Show("Ce fond d'écran animé ne peut pas encore être lu.\n\n" + message +
                        "\n\nOuvrir la page de l'extension dans le Microsoft Store ?\nUne fois installée, choisis à nouveau ta vidéo.",
                        "Galet", MessageBoxButton.YesNo, MessageBoxImage.Information);
                    if (r == MessageBoxResult.Yes)
                    {
                        try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("ms-windows-store://pdp/?ProductId=" + storeId) { UseShellExecute = true }); }
                        catch (Exception ex) { Log.Write("Store : " + ex.Message); }
                    }
                }
                else
                    MessageBox.Show("Ce fond d'écran animé ne peut pas être lu.\n\n" + message, "Galet", MessageBoxButton.OK, MessageBoxImage.Warning);
            };
            if (!string.IsNullOrEmpty(Cfg.AnimatedWallpaper) && System.IO.File.Exists(Cfg.AnimatedWallpaper))
            {
                try { Live.Show(Cfg.AnimatedWallpaper); }
                catch (Exception ex) { Log.Write("Fond animé au démarrage : " + ex.Message); }
            }

            timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(250) };   // filet de sécurité, le crochet recache tout de suite
            timer.Tick += delegate { WindowsTaskbar.KeepHidden(); };
            timer.Start();

            SystemEvents.UserPreferenceChanged += OnUserPreferenceChanged;
            SystemEvents.DisplaySettingsChanged += OnDisplayChanged;
            SystemEvents.PowerModeChanged += OnPowerModeChanged;
            SystemEvents.SessionSwitch += OnSessionSwitch;
        }

        /// <summary>Réglages à reprendre déposés à côté de GaletDock.exe (import\config.json) : appliqués une fois, au démarrage.</summary>
        static void ImportPending()
        {
            try
            {
                string file = System.IO.Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "import", "config.json");
                if (!System.IO.File.Exists(file)) return;
                if (GaletConfig.ImportFrom(file))
                {
                    string done = file + ".applique-" + DateTime.Now.ToString("yyyy-MM-dd_HH-mm-ss");
                    System.IO.File.Move(file, done);
                    Log.Write("Réglages importés depuis " + file);
                }
            }
            catch (Exception ex) { Log.Write("Import : " + ex.Message); }
        }

        public static void Shutdown()
        {
            closing = true;
            Heartbeat.Stop();
            try
            {
                SystemEvents.UserPreferenceChanged -= OnUserPreferenceChanged;
                SystemEvents.DisplaySettingsChanged -= OnDisplayChanged;
                SystemEvents.PowerModeChanged -= OnPowerModeChanged;
                SystemEvents.SessionSwitch -= OnSessionSwitch;
                if (timer != null) timer.Stop();
                FullscreenWatch.Stop();
                WinKey.Stop();
                ClaudeUsage.Stop();
                ClipHistory.Stop();
                Snap.Stop();
                Genie.Stop();
                WindowLook.Stop(); Bubbles.Stop(); DesktopMenu.Stop(); RestScreen.Stop(); WallpaperCatcher.Stop();
                try { FolderLink.Off(); } catch (Exception ex) { Log.Write("Dossiers de Windows : " + ex.Message); }
                RecycleBin.Restore(Cfg, false); // sans le dock, la corbeille retrouve sa place sur le bureau
                foreach (var d in docks) d.Close();
                docks.Clear();
                CloseExtras();
                Badges.Stop();
                Live.Close(true);
                WindowsTaskbar.Restore();
            }
            catch (Exception ex) { Log.Write("Arrêt : " + ex); }
            App.Shutdown();
        }

        // ------------------------------------------------------------------ Écrans

        static string KeyOf(List<Native.RECT> mons)
        {
            return string.Join(";", mons.Select(m => m.left + "," + m.top + "," + m.right + "," + m.bottom + "@" + Monitors.Scale(m)).ToArray());
        }

        static void BuildDocks()
        {
            foreach (var d in docks) d.Close();
            docks.Clear();
            var mons = Monitors.All();
            monitorsKey = KeyOf(mons);
            dockedOnAll = Cfg.DockOnAllScreens;
            // Par défaut : dock seulement sur l'écran principal (le premier de la liste).
            if (!Cfg.DockOnAllScreens && mons.Count > 1) mons = mons.GetRange(0, 1);
            foreach (var m in mons)
            {
                var d = new Dock(App, m);
                d.Start();
                d.ApplyFullscreen(FullscreenWatch.Monitor);
                docks.Add(d);
            }
        }

        // ------------------------------------------------------------------ Barre du haut et widgets (écran principal)

        static TopBar topBar;
        static Island island;
        static WidgetManager widgetManager;
        static string extrasKey = "";

        static string ExtrasKeyOf()
        {
            var c = Cfg;
            return c.ShowTopBar + "|" + c.Island + "|" + c.WidgetClock + c.WidgetWeather + c.WidgetCalendar + c.WidgetSystem + c.WidgetMusic + c.WidgetNetwork + c.WidgetDevices + "|" + c.DockSize + "|" + monitorsKey +
                   "|" + c.WidgetStyle + "|" + c.WidgetScale + c.WidgetLayout + c.WidgetSide + c.WidgetVAlign + c.WidgetSpacing + c.WidgetSnap +
                   "|" + Accent.Key(c.AccentColor) + c.IconStyle + c.Theme +
                   "|" + string.Join(";", c.WidgetPositions.Select(kv => kv.Key + "=" + kv.Value).ToArray());
        }

        /// <summary>Place occupée par les widgets sur l'écran principal, en pixels.</summary>
        public static List<Native.RECT> WidgetRects() { return widgetManager == null ? new List<Native.RECT>() : widgetManager.Rects(); }
        public static void RebuildExtras() { App.Dispatcher.BeginInvoke(new Action(delegate { BuildExtras(); BuildFolders(); }), DispatcherPriority.Background); }
        public static void RebuildFolders() { App.Dispatcher.BeginInvoke(new Action(BuildFolders), DispatcherPriority.Background); }

        /// <summary>Une étape du démarrage qui échoue ne doit pas empêcher les suivantes.</summary>
        static void Try(string what, Action work) { try { work(); } catch (Exception ex) { Log.Write(what + " : " + ex); } }

        static bool closing;

        /// <summary>Une étape du démarrage qui peut attendre que l'écran soit dessiné. Les étapes gardent leur ordre.</summary>
        static void Soon(string what, Action work)
        {
            App.Dispatcher.BeginInvoke(new Action(delegate
            {
                if (closing) return;
                var t = System.Diagnostics.Stopwatch.StartNew();
                Try(what, work);
                if (t.ElapsedMilliseconds > 80) Log.Write("Démarrage, étape lente : " + what + " (" + t.ElapsedMilliseconds + " ms)");
            }), DispatcherPriority.Background);
        }

        static void BuildExtras()
        {
            var screens = Monitors.All();
            if (screens.Count == 0) return; // aucun écran (veille, bureau à distance) : refait au retour de l'écran
            CloseExtras();
            extrasKey = ExtrasKeyOf();
            var primary = screens[0];
            var t = System.Diagnostics.Stopwatch.StartNew();
            long islandMs = 0;
            try
            {
                if (Cfg.ShowTopBar) { topBar = new TopBar(App, primary); topBar.Start(); }
            }
            catch (Exception ex) { Log.Write("Barre du haut : " + ex); }
            try
            {
                if (Cfg.Island) { island = new Island(primary); island.Start(); island.ApplyFullscreen(FullscreenWatch.Monitor); }
            }
            catch (Exception ex) { Log.Write("Encoche : " + ex); }
            islandMs = t.ElapsedMilliseconds;
            try
            {
                widgetManager = new WidgetManager(primary);
                widgetManager.Start();
            }
            catch (Exception ex) { Log.Write("Widgets : " + ex); }
            if (t.ElapsedMilliseconds > 80) Log.Write("Encoche " + islandMs + " ms, widgets " + (t.ElapsedMilliseconds - islandMs) + " ms");
        }

        static DesktopFolderManager folders;
        static string foldersKey = "";

        static void BuildFolders()
        {
            var screens = Monitors.All();
            if (screens.Count == 0) return;
            if (folders != null) { folders.Close(); folders = null; }
            FolderPanel.Close();
            try
            {
                folders = new DesktopFolderManager(screens[0]);
                folders.Start();
                foldersKey = DesktopFolderManager.KeyOf(Cfg);
                var made = folders;
                if (made.Fresh != null) App.Dispatcher.BeginInvoke(new Action(made.OpenFresh), DispatcherPriority.Background);
            }
            catch (Exception ex) { Log.Write("Dossiers du bureau : " + ex); }
        }

        /// <summary>Un dossier du bureau a changé (ici ou dans les réglages) : on enregistre et on redessine les tuiles.</summary>
        public static void SaveAndRefreshFolders()
        {
            Cfg.Save();
            App.Dispatcher.BeginInvoke(new Action(BuildFolders), DispatcherPriority.Background);
        }

        public static void NewDesktopFolder()
        {
            var f = DesktopFolder.Create(FolderStore.NewName(Cfg));
            Cfg.DesktopFolders.Add(f);
            Cfg.Save();
            App.Dispatcher.BeginInvoke(new Action(BuildFolders), DispatcherPriority.Background); // il s'ouvre tout seul, en grand au milieu
        }

        static void CloseExtras()
        {
            if (topBar != null) { topBar.Close(); topBar = null; }
            if (island != null) { island.Close(); island = null; }
            if (widgetManager != null) { widgetManager.Close(); widgetManager = null; }
        }

        static void OnDisplayChanged(object s, EventArgs e)
        {
            App.Dispatcher.BeginInvoke(new Action(delegate
            {
                var mons = Monitors.All();
                if (mons.Count == 0) return; // écran éteint ou session à distance : Windows prévient de nouveau à son retour
                // Chaque étape à part : si l'une échoue, les autres se font quand même.
                if (KeyOf(mons) != monitorsKey) // écran branché / débranché / déplacé
                {
                    Try("Écrans, dock", BuildDocks); Try("Écrans, encoche", BuildExtras); Try("Écrans, dossiers", BuildFolders);
                }
                else Try("Écrans, place du dock", delegate { foreach (var d in docks) d.Reposition(true); });
                Try("Écrans, fond", Live.RefreshMonitors);
                Try("Écrans, barre Windows", delegate { WindowsTaskbar.KeepHidden(); });
            }), DispatcherPriority.Background);
        }

        static void OnUserPreferenceChanged(object s, UserPreferenceChangedEventArgs e)
        {
            var cat = e.Category;
            App.Dispatcher.BeginInvoke(new Action(delegate
            {
                if (cat == UserPreferenceCategory.Desktop) Accent.Refresh();
                foreach (var d in docks) d.OnPreferenceChanged(cat);
                if (cat == UserPreferenceCategory.Desktop || cat == UserPreferenceCategory.General || cat == UserPreferenceCategory.Color)
                {
                    if (topBar != null) topBar.OnPreferenceChanged();
                    if (widgetManager != null) widgetManager.OnPreferenceChanged();
                }
                if (cat == UserPreferenceCategory.Desktop) AccentFollowsWallpaper();
            }));
        }

        // ------------------------------------------------------------------ Configuration partagée

        /// <summary>Les applis épinglées ou leur ordre ont changé : tous les docks se mettent à jour.</summary>
        public static void ConfigChanged(Dock except = null)
        {
            foreach (var d in docks) if (d != except) d.Invalidate();
        }

        /// <summary>
        /// Relit config.json et applique tout immédiatement (appelé par le lanceur de réglages ou le menu du dock) :
        /// applis, thème, zoom, barre Windows, fond d'écran animé.
        /// </summary>
        public static void ReloadConfig()
        {
            var had = Cfg == null ? null : Cfg.Pinned.Where(p => p.IsFolder()).Select(p => p.Name).ToList();
            Cfg = GaletConfig.Load();
            IconStyle.Current = Cfg.IconStyle;
            lookKey = Accent.Key(Cfg.AccentColor) + "|" + Cfg.IconStyle;
            Snap.Apply();
            UiSound.Configure(Cfg.UiSounds ? Cfg.SoundPack : "off", Cfg.SoundVolume);
            Genie.Apply();
            WindowLook.Apply(); Bubbles.Apply(); DesktopMenu.Apply(); RestScreen.SyncLockImage();
            RecycleBin.Apply(Cfg);
            if (Cfg.DockClaude != ClaudeUsage.Available) ClaudeUsage.Refresh(true); // jauge allumée ou éteinte dans les réglages

            if (Cfg.HideWindowsTaskbar && !Program.KeepTaskbar) WindowsTaskbar.Hide();
            else WindowsTaskbar.Restore();
            try { Startup.Auto(); } catch { }

            string want = Cfg.AnimatedWallpaper;
            if (string.IsNullOrEmpty(want))
            {
                if (Live.IsActive) RemoveWallpaper();
            }
            else if ((!string.Equals(want, Live.CurrentPath, StringComparison.OrdinalIgnoreCase) || WallStill.Of(Cfg, want) != Live.StillPath) && System.IO.File.Exists(want))
                SetWallpaper(want);
            ApplyWallpaperCrops();

            if (Cfg.DockOnAllScreens != dockedOnAll) BuildDocks(); // un dock par écran, ou seulement le principal
            DesktopIcons.Sync();                                   // style des icônes du bureau (ou restauration)
            foreach (var d in docks) d.CloseFolder();              // un panneau ouvert montrerait les anciens réglages
            bool moved = ExtrasKeyOf() != extrasKey;
            if (moved) BuildExtras();                              // barre du haut / widgets activés ou désactivés
            if (moved || DesktopFolderManager.KeyOf(Cfg) != foldersKey) BuildFolders(); // dossiers modifiés, ou widgets posés dessus
            if (!moved && topBar != null) topBar.OnPreferenceChanged(); // thème
            if (!moved && island != null) island.Apply();          // taille, largeur, forme
            foreach (var d in docks) { d.OnPreferenceChanged(UserPreferenceCategory.Color); d.Invalidate(); }
            // Dossier du dock créé dans les réglages : il s'ouvre comme s'il avait été créé ici.
            var born = had == null ? null : Cfg.Pinned.LastOrDefault(p => p.IsFolder() && p.Items.Count == 0 && !had.Contains(p.Name));
            if (born != null && had.Count < Cfg.Pinned.Count(p => p.IsFolder()) && docks.Count > 0) docks[0].OpenNew(born);
        }

        static string cropsKey;

        /// <summary>Cadrage modifié dans les réglages : le fond est replacé, et le verre du dock suit.</summary>
        static void ApplyWallpaperCrops()
        {
            var parts = new List<string>();
            foreach (var m in Monitors.All()) { var c = Live.CropFor(m); parts.Add(c == null ? "-" : c.X + ";" + c.Y + ";" + c.Zoom); }
            string key = Live.CurrentPath + "|" + Live.StillPath + "|" + string.Join("|", parts.ToArray());
            if (key == cropsKey) return;
            cropsKey = key;
            Live.ApplyCrops();
            Glass.Invalidate();
            foreach (var d in docks) d.OnPreferenceChanged(UserPreferenceCategory.Desktop);
            if (widgetManager != null) widgetManager.OnPreferenceChanged();
            if (topBar != null) topBar.OnPreferenceChanged();
        }

        /// <summary>Où se trouve, à l'écran, l'icône du dock de cette fenêtre (sur l'écran où était la fenêtre, sinon le premier dock).</summary>
        public static bool DockIconFor(IntPtr hwnd, Native.RECT windowRect, out Native.RECT icon)
        {
            icon = new Native.RECT();
            if (docks.Count == 0) return false;
            int cx = (windowRect.left + windowRect.right) / 2, cy = (windowRect.top + windowRect.bottom) / 2;
            Dock target = docks[0];
            foreach (var d in docks) if (d.OnMonitor(cx, cy)) { target = d; break; }
            return target.IconRect(hwnd, out icon);
        }

        /// <summary>Thème « couleurs du fond d'écran » : le fond a changé, tout ce qui dépend de l'accent se recolore.</summary>
        static void AccentFollowsWallpaper()
        {
            if (Cfg.AccentColor != Accent.WallpaperSetting) return;
            try
            {
                DesktopIcons.Sync();
                if (DesktopFolderManager.KeyOf(Cfg) != foldersKey) BuildFolders();
                if (ExtrasKeyOf() != extrasKey) BuildExtras();
            }
            catch (Exception ex) { Log.Write("Couleurs du fond : " + ex.Message); }
        }

        /// <summary>Ouvre le lanceur de réglages (Galet.exe, à côté de GaletDock.exe).</summary>
        public static void OpenSettings()
        {
            string exe = System.IO.Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "Galet.exe");
            try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(exe) { UseShellExecute = true }); }
            catch (Exception ex) { Log.Write("Réglages : " + ex.Message); }
        }

        // ------------------------------------------------------------------ Fond d'écran animé

        public static void PickWallpaper()
        {
            var exts = new List<string>(LiveWallpaper.VideoExt);
            exts.Add(".gif");
            exts.AddRange(LiveWallpaper.ImageExt);
            exts.AddRange(ScenePackage.Ext);
            string pattern = string.Join(";", exts.Select(x => "*" + x).ToArray());
            var dlg = new OpenFileDialog
            {
                Title = "Choisir un fond d'écran animé",
                Filter = "Vidéos, GIF et images|" + pattern + "|Vidéos|" + string.Join(";", LiveWallpaper.VideoExt.Select(x => "*" + x).ToArray()) +
                         "|GIF animés|*.gif|Scènes Wallpaper Engine|*.zip;*.pkg|Tous les fichiers|*.*",
                InitialDirectory = Environment.GetFolderPath(Environment.SpecialFolder.MyVideos)
            };
            if (dlg.ShowDialog() != true) return;
            SetWallpaper(dlg.FileName);
        }

        static string lookKey;

        /// <summary>Chaque fond a ses couleurs de dock : après un changement de fond, on repeint si elles sont différentes.</summary>
        static void LookMayHaveChanged()
        {
            string key = Accent.Key(Cfg.AccentColor) + "|" + Cfg.IconStyle;
            if (key == lookKey) return;
            lookKey = key;
            IconStyle.Current = Cfg.IconStyle;
            try
            {
                WindowLook.Apply();
                DesktopIcons.Sync();
                if (DesktopFolderManager.KeyOf(Cfg) != foldersKey) BuildFolders();
                if (ExtrasKeyOf() != extrasKey) BuildExtras();
            }
            catch (Exception ex) { Log.Write("Couleurs du fond : " + ex.Message); }
            foreach (var d in docks) { d.OnPreferenceChanged(UserPreferenceCategory.Color); d.Invalidate(); }
        }

        public static void SetWallpaper(string file)
        {
            if (!LiveWallpaper.IsSupported(file))
            {
                MessageBox.Show("Ce type de fichier n'est pas pris en charge.\nUtilise une vidéo (mp4, wmv, mov…), un GIF, une image ou une scène Wallpaper Engine (zip, pkg).", "Galet");
                return;
            }
            string current = LiveWallpaper.GetWindowsWallpaper();
            try { Live.Show(file); }
            catch (Exception ex)
            {
                MessageBox.Show("Impossible de lire ce fichier :\n" + ex.Message, "Galet");
                return;
            }
            // On retient le fond Windows d'origine (une seule fois) pour pouvoir le rétablir.
            if (string.IsNullOrEmpty(Cfg.PreviousWallpaper) && !IsOurs(current)) Cfg.PreviousWallpaper = current;
            Cfg.AnimatedWallpaper = file;
            // « Par défaut » : Galet (et donc ce fond) se relance à chaque ouverture de session.
            if (!Startup.Enabled) Startup.Auto();
            Cfg.StartWithWindows = true;
            Cfg.Save();
            LookMayHaveChanged();
        }

        public static void RemoveWallpaper()
        {
            snapshotTurn++; // une photo encore en préparation ne doit plus être posée
            Live.Close(false);
            string restore = Cfg.PreviousWallpaper;
            Cfg.AnimatedWallpaper = null;
            Cfg.PreviousWallpaper = null;
            Cfg.Save();
            LookMayHaveChanged();
            LiveWallpaper.SetWindowsWallpaper(!string.IsNullOrEmpty(restore) ? restore : LiveWallpaper.GetWindowsWallpaper());
        }

        static bool IsOurs(string p)
        {
            return !string.IsNullOrEmpty(p) && p.StartsWith(GaletConfig.Folder, StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>
        /// Une image du fond animé devient le fond Windows « fixe » (même image sur tous les écrans) :
        /// le verre des docks et le bureau sans Galet y correspondent.
        /// </summary>
        static void OnWallpaperSnapshot(BitmapSource bmp, string originalFile)
        {
            try
            {
                string current = LiveWallpaper.GetWindowsWallpaper();
                if (string.IsNullOrEmpty(Cfg.PreviousWallpaper) && !IsOurs(current) &&
                    !string.Equals(current, originalFile, StringComparison.OrdinalIgnoreCase))
                {
                    Cfg.PreviousWallpaper = current;
                    Cfg.Save();
                }
                int turn = ++snapshotTurn;
                if (originalFile == null) bmp = LiveWallpaper.Detached(bmp);
                // Enregistrer une image 4K et la donner à Windows prend une à deux secondes : hors de l'interface, sinon le dock se fige.
                System.Threading.ThreadPool.QueueUserWorkItem(delegate
                {
                    try
                    {
                        lock (snapshotLock)
                        {
                            if (turn != snapshotTurn) return; // le fond a encore changé entre-temps
                            // Image fixe : le fichier d'origine est utilisé tel quel (aucune perte). Sinon : capture en PNG sans perte.
                            string file = originalFile ?? LiveWallpaper.SaveSnapshot(bmp);
                            if (turn != snapshotTurn) return;
                            LiveWallpaper.SetWindowsWallpaper(file);
                        }
                        App.Dispatcher.BeginInvoke(new Action(delegate { if (turn == snapshotTurn) SnapshotPlaced(); }));
                    }
                    catch (Exception ex) { Log.Write("Image du fond animé : " + ex.Message); }
                });
            }
            catch (Exception ex) { Log.Write("Image du fond animé : " + ex.Message); }
        }

        static volatile int snapshotTurn;
        static readonly object snapshotLock = new object();

        static void SnapshotPlaced()
        {
            try
            {
                Memoire.Later(20);
                Glass.Invalidate();
                Accent.Refresh();
                foreach (var d in docks) d.OnPreferenceChanged(UserPreferenceCategory.Desktop);
                AccentFollowsWallpaper();
                WindowLook.Apply();
                RestScreen.SyncLockImage();
            }
            catch (Exception ex) { Log.Write("Image du fond animé : " + ex.Message); }
        }

        // ------------------------------------------------------------------ Lecture 24 h/24

        static DateTime lastExplorerRestart;

        /// <summary>L'Explorateur Windows a redémarré : barre Windows à remasquer, fond à raccrocher derrière les icônes.</summary>
        public static void OnExplorerRestarted()
        {
            if ((DateTime.UtcNow - lastExplorerRestart).TotalSeconds < 2) return; // un seul traitement pour tous les docks
            lastExplorerRestart = DateTime.UtcNow;
            if (Cfg.HideWindowsTaskbar && !Program.KeepTaskbar) WindowsTaskbar.Hide();
            Live.Kick(false);
        }

        /// <summary>Sortie de veille : les surfaces vidéo peuvent être perdues, on rouvre la vidéo et on se raccroche au bureau.</summary>
        static void OnPowerModeChanged(object s, PowerModeChangedEventArgs e)
        {
            if (e.Mode != PowerModes.Resume) return;
            App.Dispatcher.BeginInvoke(new Action(delegate
            {
                Log.Write("Sortie de veille : reprise du fond animé.");
                Live.Kick(true);
                WindowsTaskbar.KeepHidden();
                foreach (var d in docks) d.Reposition(true);
            }), DispatcherPriority.Background);
        }

        /// <summary>Déverrouillage / retour sur la session (Bureau à distance, changement d'utilisateur) : on relance la lecture.</summary>
        static void OnSessionSwitch(object s, SessionSwitchEventArgs e)
        {
            Covered.Locked = e.Reason == SessionSwitchReason.SessionLock || e.Reason == SessionSwitchReason.ConsoleDisconnect || e.Reason == SessionSwitchReason.SessionLogoff;
            App.Dispatcher.BeginInvoke(new Action(delegate { Live.CheckRest(); }), DispatcherPriority.Background);
            if (e.Reason != SessionSwitchReason.SessionUnlock && e.Reason != SessionSwitchReason.ConsoleConnect &&
                e.Reason != SessionSwitchReason.RemoteConnect && e.Reason != SessionSwitchReason.SessionLogon) return;
            App.Dispatcher.BeginInvoke(new Action(delegate { Live.Kick(false); }), DispatcherPriority.Background);
        }
    }
}
