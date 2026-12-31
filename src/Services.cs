using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Web.Script.Serialization;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Microsoft.Win32;

namespace Galet
{
    // ------------------------------------------------------------------ Configuration

    public class PinnedApp
    {
        public string Name { get; set; }
        public string Path { get; set; }
        public string Arguments { get; set; }
        /// <summary>Commande de lancement optionnelle (ex. "ms-settings:") si différente de Path.</summary>
        public string Launch { get; set; }
        /// <summary>Optionnel : icône dessinée par Galet (code d'un glyphe Segoe Fluent, ex. "E713").</summary>
        public string Glyph { get; set; }
        /// <summary>Optionnel : dégradé de la tuile du glyphe, ex. "#B0BEC5,#607D8B".</summary>
        public string Colors { get; set; }
        /// <summary>Dossier (comme sur l'écran d'accueil d'un téléphone) : ses applis. Null pour une appli normale.</summary>
        public List<PinnedApp> Items { get; set; }

        public bool IsFolder() { return Items != null; }

        public static PinnedApp NewFolder(string name) { return new PinnedApp { Name = name, Items = new List<PinnedApp>() }; }

        /// <summary>Clé unique d'un élément épinglé (change quand le contenu d'un dossier change).</summary>
        public string Signature()
        {
            return IsFolder() ? "folder:" + Name + ":" + string.Join(",", Items.Select(i => i.Path ?? "").ToArray()) : "pin:" + Path;
        }
    }

    /// <summary>Un dossier du bureau : un nom, une place à l'écran et les raccourcis rangés dedans.</summary>
    public class DesktopFolder
    {
        public string Id { get; set; }
        public string Name { get; set; }
        /// <summary>Position à l'écran en pixels (coin haut-gauche) ; -1 = placée automatiquement.</summary>
        public int X { get; set; }
        public int Y { get; set; }
        public List<FolderEntry> Items { get; set; }

        public static DesktopFolder Create(string name)
        {
            return new DesktopFolder { Id = Guid.NewGuid().ToString("N").Substring(0, 10), Name = name, X = -1, Y = -1, Items = new List<FolderEntry>() };
        }
    }

    /// <summary>Raccourci rangé dans un dossier du bureau : le fichier est déplacé dans le dossier de Galet,
    /// et l'endroit d'où il vient est noté pour pouvoir l'y remettre.</summary>
    public class FolderEntry
    {
        public string Path { get; set; }
        public string Origin { get; set; }
        public string Name { get; set; }
    }

    public class GaletConfig
    {
        public List<PinnedApp> Pinned { get; set; }
        public bool HideWindowsTaskbar { get; set; }
        public bool ShowRunningApps { get; set; }
        /// <summary>Miniatures des fenêtres ouvertes au survol d'une appli du dock.</summary>
        public bool WindowPreviews { get; set; }
        /// <summary>L'encoche en haut de l'écran principal (musique, téléchargement, minuteur, Claude).</summary>
        public bool Island { get; set; }
        public double IslandSize { get; set; }    // 1 = normale
        public double IslandWidth { get; set; }
        public string IslandShape { get; set; }   // encoche (collée au bord) ou pilule (flottante)
        /// <summary>"auto", "light" ou "dark".</summary>
        public string Theme { get; set; }
        /// <summary>Le client prend les couleurs du fond d'écran en cours (le dock, lui, reste en sombre).</summary>
        public bool WallpaperLook { get; set; }
        /// <summary>Dernière couleur prise à la pipette, gardée à côté des pastilles (« #RRGGBB »).</summary>
        public string CustomAccent { get; set; }
        /// <summary>Grossissement au survol (0 = désactivé, 0.38 par défaut).</summary>
        public double Magnification { get; set; }
        /// <summary>Fond d'écran animé : vidéo (mp4, wmv…), GIF ou image. Vide = aucun.</summary>
        public string AnimatedWallpaper { get; set; }
        /// <summary>Fond d'écran Windows d'avant, rétabli quand on retire le fond animé.</summary>
        public string PreviousWallpaper { get; set; }
        /// <summary>Galet démarre avec Windows (activé par défaut).</summary>
        public bool StartWithWindows { get; set; }
        /// <summary>Dock sur tous les écrans (false par défaut : seulement sur l'écran principal).</summary>
        public bool DockOnAllScreens { get; set; }
        /// <summary>Bibliothèque de fonds d'écran (chemins des vidéos, GIF et images ajoutés).</summary>
        public List<string> Library { get; set; }
        /// <summary>Fonds fournis avec Galet (dossier fonds) déjà ajoutés une fois à la bibliothèque.</summary>
        public List<string> BundledAdded { get; set; }

        // ---- Barre du haut, contrôles média, widgets
        public bool ShowTopBar { get; set; }
        public bool DockMedia { get; set; }
        /// <summary>Jauge des limites Claude dans le dock (visible seulement si Claude Code est connecté sur ce PC).</summary>
        public bool DockClaude { get; set; }
        /// <summary>La jauge s'est déjà mise toute seule, ou la personne a choisi : Galet n'y touche plus.</summary>
        public bool ClaudeAsked { get; set; }
        /// <summary>Win + V : historique du presse-papiers de Galet.</summary>
        public bool ClipboardHistory { get; set; }
        /// <summary>Glisser une fenêtre contre un bord de l'écran la cale en moitié, quart ou plein écran.</summary>
        public bool WindowSnap { get; set; }
        /// <summary>Une fenêtre réduite glisse vers son icône dans le dock.</summary>
        public bool GenieEffect { get; set; }
        /// <summary>Le dock et les panneaux prennent la teinte dominante du fond d'écran.</summary>
        public bool WallpaperTint { get; set; }
        /// <summary>La Corbeille est dans le dock (et masquée sur le bureau).</summary>
        public bool DockTrash { get; set; }
        /// <summary>Vrai si c'est Galet qui a masqué la Corbeille du bureau : lui seul la remettra.</summary>
        public bool TrashHiddenByGalet { get; set; }
        /// <summary>Design de curseur de souris choisi ("" = celui de Windows).</summary>
        public string CursorTheme { get; set; }
        /// <summary>Curseurs que Windows utilisait avant Galet, pour pouvoir les rendre.</summary>
        public Dictionary<string, string> CursorBackup { get; set; }
        public bool WidgetClock { get; set; }
        public bool WidgetWeather { get; set; }
        public bool WidgetCalendar { get; set; }
        public bool WidgetSystem { get; set; }
        public bool WidgetMusic { get; set; }
        /// <summary>Batterie des appareils Bluetooth connectés (casque, manette, souris…).</summary>
        public bool WidgetDevices { get; set; }
        /// <summary>Débit réseau montant / descendant et ping.</summary>
        public bool WidgetNetwork { get; set; }
        /// <summary>Ville pour la météo (vide = demander dans les réglages).</summary>
        public string WeatherCity { get; set; }
        /// <summary>Position de chaque widget sur l'écran principal, « x,y » en pixels (mode libre).</summary>
        public Dictionary<string, string> WidgetPositions { get; set; }
        /// <summary>Cadrage des fonds par écran (voir WallCrop) : « fichier|écran » → « x;y;zoom ».</summary>
        public Dictionary<string, string> WallpaperCrops { get; set; }
        public Dictionary<string, string> WallpaperStills { get; set; }
        /// <summary>Taille des widgets (1 = 100 %, de 0.7 à 1.5).</summary>
        public double WidgetScale { get; set; }
        /// <summary>"column" (colonne alignée automatiquement) ou "free" (placement libre à la souris).</summary>
        public string WidgetLayout { get; set; }
        /// <summary>Côté de la colonne : "right" ou "left".</summary>
        public string WidgetSide { get; set; }
        /// <summary>Hauteur de la colonne : "top", "center" ou "bottom".</summary>
        public string WidgetVAlign { get; set; }
        /// <summary>Espace entre les widgets (pixels logiques).</summary>
        public double WidgetSpacing { get; set; }
        /// <summary>Mode libre : aligne sur les autres widgets et les bords de l'écran.</summary>
        public bool WidgetSnap { get; set; }
        /// <summary>Rendu des widgets : actuel, verre, nu (sans carte) ou terminal.</summary>
        public string WidgetStyle { get; set; }
        /// <summary>Couleur d'accent : "auto" (couleur de Windows) ou "#RRGGBB".</summary>
        public string AccentColor { get; set; }
        /// <summary>Couleurs du dock retenues pour chaque fond d'écran : chemin du fond → « couleur|style d'icônes ».</summary>
        public Dictionary<string, string> WallpaperLooks { get; set; }
        /// <summary>Fond auquel appartiennent les couleurs en cours (null : réglages d'avant cette fonction).</summary>
        public string LookOwner { get; set; }
        /// <summary>Pastilles de notification (messages non lus) sur les icônes du dock.</summary>
        public bool ShowBadges { get; set; }
        /// <summary>Style des icônes : "default", "dark", "tinted", "clear" ou "mono".</summary>
        public string IconStyle { get; set; }
        /// <summary>Appliquer aussi le style aux icônes du bureau Windows (désactivé par défaut, réversible).</summary>
        public bool DesktopIconStyle { get; set; }
        /// <summary>Taille du dock (1 = 100 %, de 0.6 à 1.5).</summary>
        public double DockSize { get; set; }
        /// <summary>Dossiers posés sur le bureau (façon écran d'accueil de téléphone).</summary>
        public List<DesktopFolder> DesktopFolders { get; set; }
        /// <summary>Taille des dossiers du bureau (1 = 100 %, de 0.7 à 1.6).</summary>
        public double FolderSize { get; set; }
        /// <summary>Les dossiers se rangent sur une grille invisible quand on les déplace.</summary>
        public bool FolderGrid { get; set; }
        /// <summary>Sons de l'interface : "off", "doux", "bulle", "bois", "cristal" ou "retro".</summary>
        public string SoundPack { get; set; }
        /// <summary>Volume des sons de l'interface (0.1 à 1).</summary>
        public double SoundVolume { get; set; }
        /// <summary>Animation de l'icône au lancement : "rebond", "saut", "pulse", "bascule", "tour" ou "aucune".</summary>
        public string LaunchAnim { get; set; }
        /// <summary>Largeur de la loupe du dock, en nombre d'icônes de chaque côté (1.6 à 4).</summary>
        public double ZoomRange { get; set; }
        /// <summary>Coins arrondis sur les fenêtres de toutes les applis.</summary>
        public bool WindowRound { get; set; }
        /// <summary>Bordure de la couleur d'accent autour de la fenêtre active.</summary>
        public bool WindowBorder { get; set; }
        /// <summary>Barres de titre en verre : "off", "mica", "acrylic" ou "tabbed".</summary>
        public string WindowGlass { get; set; }
        /// <summary>Notifications en bulles de verre (à la place des bannières de Windows).</summary>
        public bool NotifBubbles { get; set; }
        /// <summary>Coupe les bannières de Windows (les bulles de Galet les remplacent).</summary>
        public bool MuteWindowsNotifs { get; set; }
        /// <summary>Installer les nouvelles versions toutes seules.</summary>
        public bool AutoUpdate { get; set; }
        /// <summary>Menu de Galet au clic droit dans le vide du bureau.</summary>
        public bool DesktopMenu { get; set; }
        /// <summary>Écran de repos (horloge sur le fond d'écran) après RestMinutes sans activité.</summary>
        public bool RestScreen { get; set; }
        public int RestMinutes { get; set; }
        /// <summary>L'écran de verrouillage de Windows reçoit la même image que le fond d'écran.</summary>
        public bool LockScreenSync { get; set; }
        /// <summary>Les nouveautés d'apparence ont reçu leurs valeurs par défaut (réglages créés avant leur arrivée).</summary>
        public bool LookDefaults { get; set; }
        /// <summary>L'icône Explorateur a déjà été proposée dans le dock : si la personne la retire, elle ne revient pas.</summary>
        public bool ExplorerPinned { get; set; }
        /// <summary>Vrai si on préfère que les dossiers ouverts d'un double-clic restent dans l'explorateur de Windows.</summary>
        public bool FoldersInWindows { get; set; }

        /// <summary>Une seule fois : pose l'icône Explorateur au début du dock si elle n'y est pas. Renvoie true si les réglages ont changé.</summary>
        public bool PinExplorer()
        {
            if (ExplorerPinned) return false;
            ExplorerPinned = true;
            Func<PinnedApp, bool> isIt = p => p != null && string.Equals(p.Path, WindowTracker.ExplorerPath, StringComparison.OrdinalIgnoreCase) && string.IsNullOrEmpty(p.Arguments);
            if (!Pinned.Any(p => isIt(p) || p.IsFolder() && p.Items.Any(isIt)))
                Pinned.Insert(0, new PinnedApp { Name = "Explorateur", Path = WindowTracker.ExplorerPath });
            return true;
        }
        /// <summary>Petits sons dans le lanceur.</summary>
        public bool UiSounds { get; set; }
        /// <summary>Animation en caractères à l'ouverture du lanceur.</summary>
        public bool IntroAnimation { get; set; }
        /// <summary>Image de l'animation d'ouverture (vide : le fond d'écran).</summary>
        public string IntroImage { get; set; }

        public GaletConfig()
        {
            StartWithWindows = true;
            Pinned = new List<PinnedApp>();
            DesktopFolders = new List<DesktopFolder>();
            FolderSize = 1.0;
            FolderGrid = true;
            UiSounds = true;
            IntroAnimation = true;
            ShowBadges = true;
            Library = new List<string>();
            BundledAdded = new List<string>();
            ShowTopBar = false;
            DockMedia = true;
            DockClaude = false; // s'allume toute seule si Claude Code est connecté sur ce PC (voir ClaudeUsage.cs)
            DockTrash = true;
            ClipboardHistory = WindowSnap = GenieEffect = WallpaperTint = true;
            WidgetClock = WidgetWeather = WidgetCalendar = WidgetSystem = WidgetMusic = true;
            WidgetDevices = WidgetNetwork = true;
            DockSize = 1.0;
            WeatherCity = "";
            WidgetPositions = new Dictionary<string, string>();
            WallpaperCrops = new Dictionary<string, string>();
            WallpaperStills = new Dictionary<string, string>();
            WidgetScale = 1.0;
            WidgetLayout = "column";
            WidgetSide = "right";
            WidgetVAlign = "top";
            WidgetSpacing = 16;
            WidgetSnap = true;
            AccentColor = "auto";
            ShowBadges = true;
            IconStyle = "default";
            HideWindowsTaskbar = true;
            ShowRunningApps = WindowPreviews = Island = true;
            IslandSize = IslandWidth = 1; IslandShape = "encoche";
            Theme = "auto";
            Magnification = 0.38;
            SoundPack = "bulle"; SoundVolume = 0.5; LaunchAnim = "rebond"; ZoomRange = 2.6;
            AutoUpdate = MuteWindowsNotifs = WindowRound = NotifBubbles = DesktopMenu = RestScreen = true;
            WindowGlass = "mica"; RestMinutes = 5; LookDefaults = true;
        }

        public static string Folder
        {
            get
            {
                string app = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
                string f = System.IO.Path.Combine(app, "Galet");
                Directory.CreateDirectory(f);
                return f;
            }
        }
        public static string FilePath { get { return System.IO.Path.Combine(Folder, "config.json"); } }

        static readonly System.Text.RegularExpressions.Regex versioned = new System.Text.RegularExpressions.Regex(@"^[A-Za-z]+-(\d+(\.\d+){1,3})$");

        /// <summary>
        /// Appli du Microsoft Store : son fichier ne se lance pas toujours directement, il faut passer par son identifiant Windows.
        /// Renvoie « shell:AppsFolder\\… », ou null (appli classique, ou identifiant pas trouvé à coup sûr).
        /// </summary>
        public static string StoreLaunch(string path, Func<List<string>> startIds)
        {
            var m = string.IsNullOrEmpty(path) ? System.Text.RegularExpressions.Match.Empty : storeApp.Match(path);
            if (!m.Success) return null;
            // L'appli tourne : Windows donne son identifiant exact.
            foreach (var p in Process.GetProcessesByName(Path.GetFileNameWithoutExtension(path)))
                using (p)
                {
                    if (!string.Equals(WindowTracker.ProcessPath((uint)p.Id), path, StringComparison.OrdinalIgnoreCase)) continue;
                    IntPtr h = Native.OpenProcess(0x1000 /*QUERY_LIMITED_INFORMATION*/, false, (uint)p.Id);
                    if (h == IntPtr.Zero) continue;
                    try
                    {
                        var sb = new StringBuilder(512); uint n = 512;
                        if (Native.GetApplicationUserModelId(h, ref n, sb) == 0 && sb.Length > 0) return @"shell:AppsFolder\" + sb;
                    }
                    finally { Native.CloseHandle(h); }
                }
            // Sinon la liste des applis de Windows, seulement s'il n'y a pas d'hésitation.
            string family = m.Groups["nom"].Value + "_" + m.Groups["editeur"].Value + "!";
            var ids = startIds().Where(i => i.StartsWith(family, StringComparison.OrdinalIgnoreCase)).ToList();
            return ids.Count == 1 ? @"shell:AppsFolder\" + ids[0] : null;
        }

        static readonly System.Text.RegularExpressions.Regex storeApp = new System.Text.RegularExpressions.Regex(
            @"\\WindowsApps\\(?<nom>[^\\_]+)_[^\\_]+_(?<type>[^\\_]*)_[^\\_]*_(?<editeur>[^\\_]+)\\(?<reste>.+)$", System.Text.RegularExpressions.RegexOptions.IgnoreCase);

        /// <summary>
        /// Appli du Microsoft Store (Claude, Spotify…) : son dossier porte le numéro de version et disparaît à chaque mise à jour.
        /// Renvoie son chemin actuel, ou null s'il n'y a rien à changer.
        /// </summary>
        static string StorePath(string path)
        {
            if (string.IsNullOrEmpty(path) || File.Exists(path)) return null;
            var m = storeApp.Match(path);
            if (!m.Success) return null;
            using (var all = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(@"Software\Classes\Local Settings\Software\Microsoft\Windows\CurrentVersion\AppModel\Repository\Packages"))
            {
                if (all == null) return null;
                foreach (var name in all.GetSubKeyNames())
                {
                    var part = name.Split('_');
                    if (part.Length != 5 || !part[0].Equals(m.Groups["nom"].Value, StringComparison.OrdinalIgnoreCase) ||
                        !part[4].Equals(m.Groups["editeur"].Value, StringComparison.OrdinalIgnoreCase)) continue;
                    using (var k = all.OpenSubKey(name))
                    {
                        string folder = k == null ? null : k.GetValue("PackageRootFolder") as string;
                        string now = string.IsNullOrEmpty(folder) ? null : Path.Combine(folder, m.Groups["reste"].Value);
                        if (now != null && File.Exists(now)) return now;
                    }
                }
            }
            return null;
        }

        /// <summary>Certaines applis (Discord, Slack…) changent de dossier « app-1.2.3 » à chaque mise à jour : on suit la version la plus récente.</summary>
        public static void FollowUpdates(List<PinnedApp> apps)
        {
            foreach (var p in apps)
            {
                if (p == null) continue;
                if (p.Items != null) FollowUpdates(p.Items);
                try
                {
                    string store = StorePath(p.Path);
                    if (store != null) { p.Path = store; continue; }
                    var dir = string.IsNullOrEmpty(p.Path) ? null : Path.GetDirectoryName(p.Path);
                    var root = string.IsNullOrEmpty(dir) ? null : Path.GetDirectoryName(dir);
                    if (root == null || !versioned.IsMatch(Path.GetFileName(dir)) || !Directory.Exists(root)) continue;
                    Version best = null;
                    string name = Path.GetFileName(p.Path);
                    foreach (var d in Directory.GetDirectories(root))
                    {
                        var m = versioned.Match(Path.GetFileName(d));
                        if (!m.Success) continue;
                        var v = new Version(m.Groups[1].Value);
                        if (best != null && v <= best || !File.Exists(Path.Combine(d, name))) continue;
                        best = v;
                        p.Path = Path.Combine(d, name);
                    }
                }
                catch { }
            }
        }

        static readonly System.Threading.Mutex gate = new System.Threading.Mutex(false, "Local\\Galet.Reglages");
        static string lastGood;
        static long stamp;

        /// <summary>Le dock et le client partagent ce fichier : un seul le lit ou l'écrit à la fois.</summary>
        static T Locked<T>(Func<T> work)
        {
            bool mine = false;
            try { mine = gate.WaitOne(3000); } catch (System.Threading.AbandonedMutexException) { mine = true; }
            try { return work(); }
            finally { if (mine) gate.ReleaseMutex(); }
        }

        static long StampNow() { try { return File.GetLastWriteTimeUtc(FilePath).Ticks; } catch { return 0; } }

        /// <summary>L'autre programme (le dock ou le client) a enregistré des réglages depuis notre dernière lecture.</summary>
        public static bool ChangedOutside { get { return StampNow() != stamp; } }

        public static GaletConfig Load() { return Locked<GaletConfig>(LoadCore); }

        static GaletConfig LoadCore()
        {
            string json = null;
            bool exists = true;
            for (int i = 0; i < 30; i++)
            {
                exists = File.Exists(FilePath);
                if (!exists) break;
                try
                {
                    using (var fs = new FileStream(FilePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                    using (var r = new StreamReader(fs, Encoding.UTF8)) json = r.ReadToEnd();
                    stamp = StampNow();
                    break;
                }
                catch (Exception ex) { if (i == 29) Log.Write("Réglages occupés : " + ex.Message); System.Threading.Thread.Sleep(30); }
            }
            GaletConfig c = null;
            if (json != null)
            {
                c = Parse(json);
                if (c != null) { lastGood = json; return c; }
            }
            if (exists)
            {
                // Illisible ou abîmé : jamais les réglages d'usine. On garde les derniers bons, sinon la sauvegarde la plus récente.
                Log.Write("Réglages illisibles : reprise des derniers bons.");
                if (lastGood != null) c = Parse(lastGood);
                foreach (var f in Backups.List()) { if (c != null) break; try { c = Parse(File.ReadAllText(f, Encoding.UTF8)); } catch { } }
                if (c != null)
                {
                    if (json != null) // le fichier a bien été lu, c'est son contenu qui est abîmé : on le remplace
                    {
                        try { File.Copy(FilePath, FilePath + ".abime", true); } catch { }
                        c.Save();
                    }
                    return c;
                }
            }
            var def = Defaults();
            if (!exists || json != null) def.Save();
            return def;
        }

        /// <summary>Lit des réglages et remet d'aplomb ce qui manque ; null si le texte n'est pas lisible.</summary>
        static GaletConfig Parse(string json)
        {
            GaletConfig c;
            try { c = new JavaScriptSerializer().Deserialize<GaletConfig>(json); } catch { return null; }
            if (c == null) return null;
            if (c.Pinned == null) c.Pinned = new List<PinnedApp>();
            if (c.DesktopFolders == null) c.DesktopFolders = new List<DesktopFolder>();
            foreach (var f in c.DesktopFolders) if (f.Items == null) f.Items = new List<FolderEntry>();
            if (c.FolderSize < 0.7 || c.FolderSize > 1.6) c.FolderSize = 1.0;
            c.ShowTopBar = false; // barre du haut retirée
            c.ShowBadges = true;  // pastilles toujours actives (plus de réglage)
            c.FolderGrid = true;  // dossiers toujours alignés sur la grille
            c.WidgetSnap = true;  // widgets toujours aimantés
            c.WidgetClock = false; c.WidgetCalendar = false; // widgets retirés
            c.IntroAnimation = true; c.HideWindowsTaskbar = true; // réglage retiré : Galet remplace toujours la barre des tâches Windows
            if (c.Library == null) c.Library = new List<string>();
            if (c.BundledAdded == null) c.BundledAdded = new List<string>();
            if (c.WallpaperCrops == null) c.WallpaperCrops = new Dictionary<string, string>();
            if (c.WallpaperStills == null) c.WallpaperStills = new Dictionary<string, string>();
            if (c.WidgetPositions == null) c.WidgetPositions = new Dictionary<string, string>();
            if (c.WeatherCity == null) c.WeatherCity = "";
            if (c.WidgetScale < 0.7 || c.WidgetScale > 1.5) c.WidgetScale = 1.0;
            if (string.IsNullOrEmpty(c.WidgetLayout)) c.WidgetLayout = "column";
            if (string.IsNullOrEmpty(c.WidgetSide)) c.WidgetSide = "right";
            if (string.IsNullOrEmpty(c.WidgetVAlign)) c.WidgetVAlign = "top";
            if (c.WidgetSpacing < 0 || c.WidgetSpacing > 60) c.WidgetSpacing = 16;
            if (string.IsNullOrEmpty(c.AccentColor)) c.AccentColor = "auto";
            if (c.Pinned != null) FollowUpdates(c.Pinned);
            if (string.IsNullOrEmpty(c.IconStyle)) c.IconStyle = "default";
            if (c.WallpaperLooks == null) c.WallpaperLooks = new Dictionary<string, string>();
            if (c.LookOwner == null) c.FollowWallpaper(); // les couleurs actuelles sont celles du fond actuel
            c.SoundPack = "bulle";
            c.UiSounds = c.StartWithWindows = c.ClipboardHistory = true; // automatiques : plus de réglage dans l'interface
            if (c.SoundVolume < 0.05 || c.SoundVolume > 1) c.SoundVolume = 0.5;
            if (string.IsNullOrEmpty(c.LaunchAnim)) c.LaunchAnim = "rebond";
            if (c.ZoomRange < 1.6 || c.ZoomRange > 4) c.ZoomRange = 2.6;
            if (string.IsNullOrEmpty(c.WindowGlass)) c.WindowGlass = "mica";
            if (c.RestMinutes < 1 || c.RestMinutes > 120) c.RestMinutes = 5;
            WallTones.Current = string.IsNullOrEmpty(c.AnimatedWallpaper) ? null : c.AnimatedWallpaper;
            return c;
        }

        /// <summary>
        /// Chaque fond garde ses couleurs de dock. Même fond qu'avant : on retient les couleurs en cours pour lui. Nouveau fond :
        /// on reprend les siennes, ou les couleurs tirées du fond s'il n'en a pas encore. Renvoie vrai si les couleurs ont changé.
        /// </summary>
        public bool FollowWallpaper()
        {
            if (WallpaperLooks == null) WallpaperLooks = new Dictionary<string, string>();
            string key = (AnimatedWallpaper ?? "").ToLowerInvariant(), look;
            string before = AccentColor + "|" + IconStyle;
            if (LookOwner != null && LookOwner != key)
            {
                if (WallpaperLooks.TryGetValue(key, out look) && look != null && look.IndexOf('|') > 0)
                {
                    int cut = look.IndexOf('|');
                    AccentColor = look.Substring(0, cut);
                    IconStyle = look.Substring(cut + 1);
                }
                else AccentColor = Accent.WallpaperSetting;
            }
            LookOwner = key;
            WallpaperLooks[key] = AccentColor + "|" + IconStyle;
            return WallpaperLooks[key] != before;
        }

        /// <summary>Enregistre sans risque : écriture dans un fichier temporaire puis remplacement (jamais de fichier à moitié écrit),
        /// et copie de sauvegarde automatique de la version précédente.</summary>
        public void Save() { Locked<bool>(delegate { SaveCore(); return true; }); }

        void SaveCore()
        {
            FollowWallpaper();
            WallTones.Current = string.IsNullOrEmpty(AnimatedWallpaper) ? null : AnimatedWallpaper;
            string json = Json.Pretty(new JavaScriptSerializer().Serialize(this));
            Backups.Snapshot(false);
            string tmp = FilePath + "." + Process.GetCurrentProcess().Id + ".tmp";
            for (int i = 0; ; i++)
            {
                try
                {
                    File.WriteAllText(tmp, json, new UTF8Encoding(false));
                    if (File.Exists(FilePath)) File.Replace(tmp, FilePath, null);
                    else File.Move(tmp, FilePath);
                    lastGood = json;
                    stamp = StampNow();
                    return;
                }
                catch (Exception ex)
                {
                    // Un antivirus ou l'autre programme tient le fichier un instant : on insiste.
                    if (i >= 20) { Log.Write("Sauvegarde impossible : " + ex.Message); try { File.Delete(tmp); } catch { } return; }
                    System.Threading.Thread.Sleep(40);
                }
            }
        }

        /// <summary>Applique les réglages d'un autre fichier (import) en gardant une sauvegarde de l'actuel.</summary>
        public static bool ImportFrom(string file)
        {
            try
            {
                var c = new JavaScriptSerializer().Deserialize<GaletConfig>(File.ReadAllText(file, Encoding.UTF8));
                if (c == null) return false;
                Backups.Snapshot(true);
                File.Copy(file, FilePath, true);
                return true;
            }
            catch (Exception ex) { Log.Write("Import des réglages : " + ex.Message); return false; }
        }

        static GaletConfig Defaults()
        {
            var c = new GaletConfig();
            string win = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
            string pf = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
            string pf86 = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86);
            string local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);

            AddIfExists(c, "Explorateur", System.IO.Path.Combine(win, "explorer.exe"), null);
            AddFirst(c, "Navigateur", new[] {
                System.IO.Path.Combine(pf, @"Google\Chrome\Application\chrome.exe"),
                System.IO.Path.Combine(pf86, @"Google\Chrome\Application\chrome.exe"),
                System.IO.Path.Combine(local, @"Google\Chrome\Application\chrome.exe"),
                System.IO.Path.Combine(pf86, @"Microsoft\Edge\Application\msedge.exe"),
                System.IO.Path.Combine(pf, @"Microsoft\Edge\Application\msedge.exe") });
            AddIfExists(c, "Bloc-notes", System.IO.Path.Combine(win, @"System32\notepad.exe"), null, "E70F", "#FFE082,#FFA000");
            AddIfExists(c, "Paramètres", System.IO.Path.Combine(win, @"ImmersiveControlPanel\SystemSettings.exe"), "ms-settings:", "E713", "#B0BEC5,#5F7682");
            return c;
        }

        static void AddIfExists(GaletConfig c, string name, string path, string launch, string glyph = null, string colors = null)
        {
            if (File.Exists(path)) c.Pinned.Add(new PinnedApp { Name = name, Path = path, Launch = launch, Glyph = glyph, Colors = colors });
        }
        static void AddFirst(GaletConfig c, string name, string[] paths)
        {
            foreach (var p in paths)
                if (File.Exists(p))
                {
                    var info = FileVersionInfo.GetVersionInfo(p);
                    string n = string.IsNullOrEmpty(info.ProductName) ? name : info.ProductName;
                    c.Pinned.Add(new PinnedApp { Name = n, Path = p });
                    return;
                }
        }
    }

    /// <summary>Couleur d'accent de Galet (dock, barre du haut, widgets, lanceur).</summary>
    static class Accent
    {
        public static readonly string[][] Presets =
        {
            new[] { "Bleu", "#2F6BFF" }, new[] { "Indigo", "#5856D6" }, new[] { "Violet", "#AF52DE" }, new[] { "Rose", "#FF2D55" },
            new[] { "Rouge", "#FF3B30" }, new[] { "Orange", "#FF9500" }, new[] { "Jaune", "#FFCC00" }, new[] { "Vert", "#34C759" },
            new[] { "Turquoise", "#30B0C7" }, new[] { "Graphite", "#8E8E93" },
        };

        /// <summary>Couleur choisie (ou celle de Windows en « auto »), éclaircie en thème sombre pour rester lisible.</summary>
        public static Color Get(string setting, bool dark)
        {
            Color c = Color.FromRgb(47, 107, 255);
            try
            {
                Color[] wp;
                if (setting == WallpaperSetting && (wp = WallpaperColors()) != null) c = wp[0];
                else if (string.IsNullOrEmpty(setting) || setting == "auto" || setting == WallpaperSetting)
                {
                    using (var k = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\DWM"))
                    {
                        object v = k == null ? null : k.GetValue("AccentColor");
                        if (v is int)
                        {
                            uint abgr = unchecked((uint)(int)v);
                            c = Color.FromRgb((byte)(abgr & 0xFF), (byte)((abgr >> 8) & 0xFF), (byte)((abgr >> 16) & 0xFF));
                        }
                    }
                }
                else c = (Color)ColorConverter.ConvertFromString(setting);
            }
            catch { }
            if (IsCustom(setting))
            {
                // Couleur choisie à la pipette : rendue telle quelle, sauf si elle disparaîtrait sur le dock.
                // D'abord la même teinte en plus lumineux, puis seulement du blanc : un brun sombre devient un brun clair, pas un gris.
                double h, st, v;
                ToHsv(c.R / 255.0, c.G / 255.0, c.B / 255.0, out h, out st, out v);
                double floor = dark ? 0.52 : 0.30;
                for (; Luma(c) < floor && v < 1; c = FromHsv(h, st, v)) v = Math.Min(1, v + 0.04);
                for (int i = 0; i < 12 && (Luma(c) < floor || !dark && Luma(c) > 0.80); i++) c = Mix(c, Luma(c) < floor ? Colors.White : Colors.Black, 0.08);
                return c;
            }
            if (dark) c = Mix(c, Colors.White, 0.22);
            return c;
        }

        /// <summary>Une couleur à soi, prise à la pipette (ni automatique, ni une des pastilles).</summary>
        public static bool IsCustom(string setting)
        {
            return setting != null && setting.StartsWith("#") && !Presets.Any(p => string.Equals(p[1], setting, StringComparison.OrdinalIgnoreCase));
        }

        static double Luma(Color c) { return (c.R * .299 + c.G * .587 + c.B * .114) / 255; }

        public static Color Mix(Color a, Color b, double t)
        {
            return Color.FromRgb((byte)(a.R + (b.R - a.R) * t), (byte)(a.G + (b.G - a.G) * t), (byte)(a.B + (b.B - a.B) * t));
        }

        /// <summary>Clé qui change quand la couleur réellement utilisée change (utile en mode « fond d'écran »).</summary>
        public static string Key(string setting) { return setting + "=" + Get(setting, false); }

        // ------------------------------------------------------------------ Couleurs du fond d'écran

        public const string WallpaperSetting = "wallpaper";

        /// <summary>Le fond vient de changer : on relira ses couleurs au prochain appel.</summary>
        public static void Refresh() { lock (wpLock) wpKey = null; }

        [DllImport("user32.dll", CharSet = CharSet.Unicode, EntryPoint = "SystemParametersInfoW")]
        static extern bool SpiGetString(uint action, uint param, StringBuilder sb, uint winIni);

        static readonly object wpLock = new object();
        static string wpKey;
        static Color[] wpColors;
        static DateTime wpChecked;

        /// <summary>Fichier du fond d'écran Windows (pour un fond animé, Galet y met une image de la vidéo).</summary>
        public static string WallpaperFile()
        {
            string path = null;
            try
            {
                var sb = new StringBuilder(1024);
                if (SpiGetString(0x0073 /*SPI_GETDESKWALLPAPER*/, (uint)sb.Capacity, sb, 0)) path = sb.ToString();
            }
            catch { }
            if (string.IsNullOrEmpty(path) || !File.Exists(path))
            {
                string t = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), @"Microsoft\Windows\Themes\TranscodedWallpaper");
                path = File.Exists(t) ? t : null;
            }
            return path;
        }

        /// <summary>Trois couleurs vives tirées du fond d'écran (la dominante d'abord), ou null s'il est gris ou introuvable.</summary>
        public static Color[] WallpaperColors()
        {
            bool sure;
            var tones = WallTones.Of(WallTones.Current, out sure);
            if (sure) return tones;
            lock (wpLock)
            {
                if (wpKey != null && (DateTime.UtcNow - wpChecked).TotalMilliseconds < 1500) return wpColors;
                wpChecked = DateTime.UtcNow;
                string file = WallpaperFile();
                string key;
                try { key = file == null ? "none" : file + "|" + File.GetLastWriteTimeUtc(file).Ticks + "|" + new FileInfo(file).Length; }
                catch { key = "none"; }
                if (key == wpKey) return wpColors;
                if (file == null) { wpKey = key; return wpColors = null; }
                try { wpColors = Extract(file); wpKey = key; }
                catch (Exception ex) { Log.Write("Couleurs du fond : " + ex.Message); } // image en cours d'écriture : on garde les couleurs d'avant et on réessaie
                return wpColors;
            }
        }

        static Color[] Extract(string file)
        {
            BitmapSource src;
            using (var fs = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
            {
                var bi = new BitmapImage();
                bi.BeginInit();
                bi.CacheOption = BitmapCacheOption.OnLoad;
                bi.StreamSource = fs;
                bi.DecodePixelWidth = 160;
                bi.EndInit();
                src = new FormatConvertedBitmap(bi, PixelFormats.Bgra32, null, 0);
            }
            return ColorsOf(src);
        }

        /// <summary>Trois couleurs vives tirées d'une image (la dominante d'abord), ou null si elle est grise.</summary>
        public static Color[] ColorsOf(BitmapSource src)
        {
            if (src.PixelWidth > 340) src = new TransformedBitmap(src, new ScaleTransform(320.0 / src.PixelWidth, 320.0 / src.PixelWidth));
            src = new FormatConvertedBitmap(src, PixelFormats.Bgra32, null, 0);
            int w = src.PixelWidth, h = src.PixelHeight;
            var px = new byte[w * h * 4];
            src.CopyPixels(px, w * 4, 0);

            const int Bins = 36;
            var weight = new double[Bins]; var sr = new double[Bins]; var sg = new double[Bins]; var sb = new double[Bins];
            double total = 0;
            for (int i = 0; i < px.Length; i += 4)
            {
                double b = px[i] / 255.0, g = px[i + 1] / 255.0, r = px[i + 2] / 255.0;
                double hue, sat, val;
                ToHsv(r, g, b, out hue, out sat, out val);
                total += 1;
                if (val < 0.16 || sat < 0.20) continue; // gris, noir : pas une couleur
                double wgt = sat * sat * (0.35 + val);
                int bin = (int)(hue / 360 * Bins) % Bins;
                weight[bin] += wgt; sr[bin] += r * wgt; sg[bin] += g * wgt; sb[bin] += b * wgt;
            }
            var score = new double[Bins];
            for (int i = 0; i < Bins; i++) score[i] = weight[i] + 0.5 * (weight[(i + Bins - 1) % Bins] + weight[(i + 1) % Bins]);
            if (score.Max() < total * 0.0004) return null; // fond entièrement gris : on garde la couleur de Windows
            // (Un seul petit éclat de couleur sur un fond sombre suffit : c'est justement lui qui donne le ton.)

            var picked = new List<int>();
            for (int k = 0; k < 3; k++)
            {
                int best = -1;
                for (int i = 0; i < Bins; i++)
                {
                    if (weight[i] <= 0) continue;
                    int bi2 = i;
                    bool far = picked.All(j => Math.Min(Math.Abs(bi2 - j), Bins - Math.Abs(bi2 - j)) * (360.0 / Bins) >= 45);
                    if (far && (best < 0 || score[i] > score[best])) best = i;
                }
                if (best < 0 || (k > 0 && score[best] < score[picked[0]] * 0.04)) break;
                picked.Add(best);
            }
            var cols = picked.Select(i => Vivid(sr[i] / weight[i], sg[i] / weight[i], sb[i] / weight[i])).ToList();
            // Fond d'une seule teinte : on dérive des teintes voisines pour garder un dégradé.
            while (cols.Count < 3)
            {
                double hue, sat, val;
                ToHsv(cols[0].R / 255.0, cols[0].G / 255.0, cols[0].B / 255.0, out hue, out sat, out val);
                cols.Add(FromHsv((hue + (cols.Count == 1 ? 38 : -38) + 360) % 360, sat, val));
            }
            return cols.ToArray();
        }

        /// <summary>Rend une couleur assez saturée et lumineuse pour servir d'accent.</summary>
        static Color Vivid(double r, double g, double b)
        {
            double hue, sat, val;
            ToHsv(r, g, b, out hue, out sat, out val);
            sat = Math.Max(0.55, Math.Min(0.88, sat * 1.15));
            val = Math.Max(0.80, Math.Min(0.97, val * 1.25));
            return FromHsv(hue, sat, val);
        }

        public static void ToHsv(double r, double g, double b, out double h, out double s, out double v)
        {
            double max = Math.Max(r, Math.Max(g, b)), min = Math.Min(r, Math.Min(g, b)), d = max - min;
            v = max; s = max <= 0 ? 0 : d / max;
            if (d <= 0) h = 0;
            else if (max == r) h = 60 * (((g - b) / d) % 6);
            else if (max == g) h = 60 * ((b - r) / d + 2);
            else h = 60 * ((r - g) / d + 4);
            if (h < 0) h += 360;
        }

        public static Color FromHsv(double h, double s, double v)
        {
            double c = v * s, x = c * (1 - Math.Abs((h / 60) % 2 - 1)), m = v - c;
            double r = 0, g = 0, b = 0;
            if (h < 60) { r = c; g = x; } else if (h < 120) { r = x; g = c; } else if (h < 180) { g = c; b = x; }
            else if (h < 240) { g = x; b = c; } else if (h < 300) { r = x; b = c; } else { r = c; b = x; }
            return Color.FromRgb((byte)Math.Round((r + m) * 255), (byte)Math.Round((g + m) * 255), (byte)Math.Round((b + m) * 255));
        }
    }

    static class Json
    {
        /// <summary>Indente un JSON compact pour qu'il soit lisible et éditable à la main.</summary>
        public static string Pretty(string json)
        {
            var sb = new StringBuilder();
            int indent = 0; bool inStr = false;
            for (int i = 0; i < json.Length; i++)
            {
                char ch = json[i];
                if (inStr)
                {
                    sb.Append(ch);
                    if (ch == '\\' && i + 1 < json.Length) { sb.Append(json[++i]); continue; }
                    if (ch == '"') inStr = false;
                    continue;
                }
                switch (ch)
                {
                    case '"': inStr = true; sb.Append(ch); break;
                    case '{':
                    case '[':
                        sb.Append(ch);
                        if (i + 1 < json.Length && (json[i + 1] == '}' || json[i + 1] == ']')) { sb.Append(json[++i]); break; }
                        indent++; NewLine(sb, indent); break;
                    case '}':
                    case ']':
                        indent--; NewLine(sb, indent); sb.Append(ch); break;
                    case ',': sb.Append(ch); NewLine(sb, indent); break;
                    case ':': sb.Append(": "); break;
                    default: sb.Append(ch); break;
                }
            }
            return sb.ToString();
        }
        static void NewLine(StringBuilder sb, int indent) { sb.Append("\r\n").Append(' ', indent * 2); }
    }

    static class Log
    {
        public static void Write(string msg)
        {
            try { File.AppendAllText(System.IO.Path.Combine(GaletConfig.Folder, "galet.log"), DateTime.Now.ToString("s") + "  " + msg + "\r\n"); }
            catch { }
        }
    }

    /// <summary>Bureau commun à tous les comptes : les installateurs y posent leurs raccourcis, et Windows le protège.</summary>
    static class PublicDesktop
    {
        public static string Folder { get { return Environment.GetFolderPath(Environment.SpecialFolder.CommonDesktopDirectory); } }

        public static int Count
        {
            get { try { return Directory.GetFiles(Folder, "*.lnk").Length + Directory.GetFiles(Folder, "*.url").Length; } catch { return 0; } }
        }

        public static bool CanWrite
        {
            get
            {
                try
                {
                    string test = System.IO.Path.Combine(Folder, ".galet-test");
                    File.WriteAllText(test, "");
                    File.Delete(test);
                    return true;
                }
                catch { return false; }
            }
        }

        /// <summary>Demande à Windows (fenêtre administrateur) que ce compte puisse modifier ces raccourcis. Faux si c'est refusé.</summary>
        public static bool Allow()
        {
            try
            {
                string user = Environment.UserDomainName + "\\" + Environment.UserName;
                var psi = new System.Diagnostics.ProcessStartInfo("icacls.exe", "\"" + Folder + "\" /grant \"" + user + "\":(OI)(CI)M /T")
                {
                    Verb = "runas", UseShellExecute = true, WindowStyle = System.Diagnostics.ProcessWindowStyle.Hidden
                };
                using (var p = System.Diagnostics.Process.Start(psi)) p.WaitForExit(20000);
                return CanWrite;
            }
            catch (System.ComponentModel.Win32Exception) { return false; }
        }
    }

    // ------------------------------------------------------------------ Icônes

    static class IconHelper
    {
        static readonly Dictionary<string, ImageSource> cache = new Dictionary<string, ImageSource>(StringComparer.OrdinalIgnoreCase);
        static readonly Guid IID_IImageList = new Guid("46EB5926-582E-4017-9FDF-E8998DAA0950");

        public static ImageSource FromPath(string path)
        {
            if (string.IsNullOrEmpty(path)) return null;
            ImageSource s;
            lock (cache) if (cache.TryGetValue(path, out s)) return s;
            s = Load(path, 4); // SHIL_JUMBO (256 px)
            if (s == null || IsSmallInsideJumbo(s))
            {
                var s2 = Load(path, 2); // SHIL_EXTRALARGE (48 px)
                if (s2 != null) s = s2;
            }
            s = Enhance(s);
            if (s != null) lock (cache) cache[path] = s; // icône pas encore lisible (disque lent, appli en cours de mise à jour) : on réessaiera
            return s;
        }

        /// <summary>
        /// Amélioration automatique des petites icônes (applis qui n'en fournissent qu'une de 32 ou 48 px) : agrandissement
        /// de qualité puis renforcement de la netteté, pour qu'elles ne paraissent pas floues dans le dock.
        /// Les grandes icônes (128 px et plus) sont laissées telles quelles.
        /// </summary>
        public static ImageSource Enhance(ImageSource src)
        {
            try
            {
                var bs = src as BitmapSource;
                if (bs == null || bs.PixelWidth >= 128 || bs.PixelWidth < 8) return src;
                int size = Math.Min(192, bs.PixelWidth * 4);
                var dv = new DrawingVisual();
                RenderOptions.SetBitmapScalingMode(dv, BitmapScalingMode.HighQuality);
                using (var dc = dv.RenderOpen()) dc.DrawImage(bs, new Rect(0, 0, size, size));
                var rtb = new RenderTargetBitmap(size, size, 96, 96, PixelFormats.Pbgra32);
                rtb.Render(dv);
                int stride = size * 4;
                var px = new byte[stride * size];
                rtb.CopyPixels(px, stride, 0);

                // Netteté : on retire deux fois de suite une version floutée (les contours se resserrent).
                for (int pass = 0; pass < 2; pass++)
                {
                    var blur = Blur(px, size, pass == 0 ? 3 : 1);
                    double amount = pass == 0 ? 0.9 : 0.45;
                    for (int i = 0; i < px.Length; i++)
                    {
                        double v = px[i] + amount * (px[i] - blur[i]);
                        px[i] = (byte)(v < 0 ? 0 : v > 255 ? 255 : v);
                    }
                }
                // Couleurs prémultipliées : jamais plus fortes que l'opacité.
                for (int i = 0; i < px.Length; i += 4)
                {
                    byte a = px[i + 3];
                    if (px[i] > a) px[i] = a; if (px[i + 1] > a) px[i + 1] = a; if (px[i + 2] > a) px[i + 2] = a;
                }
                var res = BitmapSource.Create(size, size, 96, 96, PixelFormats.Pbgra32, null, px, stride);
                res.Freeze();
                return res;
            }
            catch { return src; }
        }

        /// <summary>Flou « boîte » séparable de rayon r, sur les quatre canaux.</summary>
        static byte[] Blur(byte[] px, int size, int r)
        {
            var tmp = new byte[px.Length]; var res = new byte[px.Length];
            for (int pass = 0; pass < 2; pass++)
            {
                var from = pass == 0 ? px : tmp; var to = pass == 0 ? tmp : res;
                for (int y = 0; y < size; y++)
                    for (int x = 0; x < size; x++)
                        for (int c = 0; c < 4; c++)
                        {
                            int sum = 0, n = 0;
                            for (int k = -r; k <= r; k++)
                            {
                                int xx = pass == 0 ? x + k : x, yy = pass == 0 ? y : y + k;
                                if (xx < 0 || yy < 0 || xx >= size || yy >= size) continue;
                                sum += from[(yy * size + xx) * 4 + c]; n++;
                            }
                            to[(y * size + x) * 4 + c] = (byte)(sum / n);
                        }
            }
            return res;
        }

        public static void Forget(string path) { if (path != null) lock (cache) cache.Remove(path); }

        /// <summary>L'icône si elle est déjà en mémoire, sinon null (ne lit rien sur le disque).</summary>
        public static ImageSource Cached(string path)
        {
            ImageSource s = null;
            if (!string.IsNullOrEmpty(path)) lock (cache) cache.TryGetValue(path, out s);
            return s;
        }

        static System.Windows.Threading.Dispatcher worker;

        /// <summary>Fil à part pour lire et teinter les icônes sans bloquer l'affichage. Il traite ses messages (WPF et le shell y créent des fenêtres cachées).</summary>
        public static System.Windows.Threading.Dispatcher Worker
        {
            get
            {
                if (worker != null) return worker;
                var ready = new System.Threading.ManualResetEvent(false);
                var t = new System.Threading.Thread(delegate ()
                {
                    worker = System.Windows.Threading.Dispatcher.CurrentDispatcher;
                    ready.Set();
                    System.Windows.Threading.Dispatcher.Run();
                });
                t.IsBackground = true; t.Name = "Icones"; t.SetApartmentState(System.Threading.ApartmentState.STA); t.Start();
                ready.WaitOne();
                return worker;
            }
        }

        static ImageSource Load(string path, int list)
        {
            try
            {
                var info = new Native.SHFILEINFO();
                IntPtr r = Native.SHGetFileInfo(path, 0, ref info, (uint)Marshal.SizeOf(info), 0x4000 /*SHGFI_SYSICONINDEX*/);
                if (r == IntPtr.Zero) return null;
                Guid iid = IID_IImageList;
                Native.IImageList il;
                if (Native.SHGetImageList(list, ref iid, out il) != 0 || il == null) return null;
                IntPtr h = IntPtr.Zero;
                il.GetIcon(info.iIcon, 1 /*ILD_TRANSPARENT*/, ref h);
                if (h == IntPtr.Zero) return null;
                try
                {
                    var bs = Imaging.CreateBitmapSourceFromHIcon(h, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
                    bs.Freeze();
                    return bs;
                }
                finally { Native.DestroyIcon(h); }
            }
            catch (Exception ex) { Log.Write("Icône " + path + " : " + ex.Message); return null; }
        }

        /// <summary>Certaines applis n'ont qu'une petite icône : en 256 px elle apparaît minuscule dans un coin.</summary>
        static bool IsSmallInsideJumbo(ImageSource src)
        {
            var bs = src as BitmapSource;
            if (bs == null || bs.PixelWidth < 128) return false;
            var c = new FormatConvertedBitmap(bs, PixelFormats.Bgra32, null, 0);
            int w = c.PixelWidth, h = c.PixelHeight;
            var px = new byte[w * h * 4];
            c.CopyPixels(px, w * 4, 0);
            int maxX = 0, maxY = 0;
            for (int y = 0; y < h; y++)
                for (int x = 0; x < w; x++)
                    if (px[(y * w + x) * 4 + 3] > 10) { if (x > maxX) maxX = x; if (y > maxY) maxY = y; }
            return maxX < 64 && maxY < 64;
        }

        public static ImageSource FromWindow(IntPtr hWnd)
        {
            try
            {
                IntPtr icon;
                Native.SendMessageTimeout(hWnd, Native.WM_GETICON, new IntPtr(1), IntPtr.Zero, 2, 100, out icon);
                if (icon == IntPtr.Zero) icon = Native.GetClassLongPtr(hWnd, -14); // GCL_HICON
                if (icon == IntPtr.Zero) return null;
                var bs = Imaging.CreateBitmapSourceFromHIcon(icon, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
                bs.Freeze();
                return Enhance(bs);
            }
            catch { return null; }
        }
    }

    // ------------------------------------------------------------------ Fenêtres ouvertes

    public class AppWindow
    {
        public IntPtr Handle;
        public string ExePath;
        public string Title;
        public string Key;
        public bool Ours;       // fenêtre de l'explorateur de Galet
    }

    static class WindowTracker
    {
        static readonly HashSet<string> SkipClasses = new HashSet<string>(StringComparer.OrdinalIgnoreCase) {
            "Progman", "WorkerW", "Shell_TrayWnd", "Shell_SecondaryTrayWnd", "Windows.UI.Core.CoreWindow",
            "Windows.UI.Composition.DesktopWindowContentBridge", "XamlExplorerHostIslandWindow"
        };
        static readonly Dictionary<uint, string> pidPaths = new Dictionary<uint, string>();
        static readonly Dictionary<IntPtr, string> uwpPaths = new Dictionary<IntPtr, string>();
        static readonly uint selfPid = (uint)Process.GetCurrentProcess().Id;
        /// <summary>L'explorateur de Galet est le même programme que le dock : ses fenêtres se rangent sous l'icône de l'explorateur.</summary>
        public static readonly string SelfPath = System.Reflection.Assembly.GetExecutingAssembly().Location;
        public static readonly string ExplorerPath = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe");

        public static List<AppWindow> GetWindows()
        {
            var list = new List<AppWindow>();
            var pids = new HashSet<uint>(); var frames = new HashSet<IntPtr>();

            Native.EnumWindows(delegate (IntPtr h, IntPtr l)
            {
                if (!Native.IsWindowVisible(h)) return true;
                if (Native.GetWindow(h, 4 /*GW_OWNER*/) != IntPtr.Zero) return true;
                long ex = Native.GetWindowLong(h, Native.GWL_EXSTYLE);
                bool appWin = (ex & Native.WS_EX_APPWINDOW) != 0;
                if ((ex & Native.WS_EX_TOOLWINDOW) != 0 && !appWin) return true;
                if ((ex & Native.WS_EX_NOACTIVATE) != 0 && !appWin) return true;
                int len = Native.GetWindowTextLength(h);
                if (len == 0) return true;
                int cloaked;
                if (Native.DwmGetWindowAttribute(h, 14 /*DWMWA_CLOAKED*/, out cloaked, 4) == 0 && cloaked != 0) return true;
                if (SkipClasses.Contains(ClassOf(h))) return true;

                uint pid;
                Native.GetWindowThreadProcessId(h, out pid);
                if (pid == selfPid) return true;
                pids.Add(pid); frames.Add(h);

                string path = ProcessPath(pid);
                // L'explorateur de Galet compte comme l'Explorateur Windows : même icône dans le dock.
                bool ours = path != null && path.StartsWith(SelfPath, StringComparison.OrdinalIgnoreCase);
                if (ours) path = ExplorerPath;
                if (path != null && System.IO.Path.GetFileName(path).Equals("ApplicationFrameHost.exe", StringComparison.OrdinalIgnoreCase))
                    path = UwpPath(h, pid, pids);

                var sb = new StringBuilder(len + 1);
                Native.GetWindowText(h, sb, sb.Capacity);
                var w = new AppWindow { Handle = h, ExePath = path, Title = sb.ToString(), Ours = ours };
                w.Key = path != null ? path.ToLowerInvariant() : "win:" + w.Title;
                list.Add(w);
                return true;
            }, IntPtr.Zero);
            Forget(pids, frames);
            return list;
        }

        /// <summary>
        /// Windows réutilise les numéros des programmes fermés : on oublie ceux qui n'ont plus de fenêtre,
        /// sinon une nouvelle appli pourrait prendre l'icône d'une ancienne.
        /// </summary>
        internal static void Forget(HashSet<uint> pids, HashSet<IntPtr> frames)
        {
            lock (pidPaths)
            {
                foreach (var k in pidPaths.Keys.Where(k => !pids.Contains(k)).ToList()) pidPaths.Remove(k);
                foreach (var k in uwpPaths.Keys.Where(k => !frames.Contains(k)).ToList()) uwpPaths.Remove(k);
            }
        }

        /// <summary>Ouvre l'explorateur de Galet (un programme à part).</summary>
        public static void OpenFiles()
        {
            try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(SelfPath, "--fichiers") { UseShellExecute = false }); }
            catch (Exception ex) { Log.Write("Explorateur : " + ex.Message); }
        }

        public static string ClassOf(IntPtr h)
        {
            var sb = new StringBuilder(256);
            Native.GetClassName(h, sb, sb.Capacity);
            return sb.ToString();
        }

        public static string ProcessPath(uint pid)
        {
            string p;
            lock (pidPaths) if (pidPaths.TryGetValue(pid, out p)) return p;
            p = null;
            IntPtr hp = Native.OpenProcess(0x1000 /*QUERY_LIMITED_INFORMATION*/, false, pid);
            if (hp != IntPtr.Zero)
            {
                var sb = new StringBuilder(1024); int size = sb.Capacity;
                if (Native.QueryFullProcessImageName(hp, 0, sb, ref size)) p = sb.ToString();
                Native.CloseHandle(hp);
            }
            if (p != null) lock (pidPaths) pidPaths[pid] = p;
            return p;
        }

        /// <summary>Les applis du Store tournent dans ApplicationFrameHost : on cherche le vrai processus dans les fenêtres enfants.</summary>
        static string UwpPath(IntPtr frame, uint framePid, HashSet<uint> pids)
        {
            string found = null;
            Native.EnumChildWindows(frame, delegate (IntPtr c, IntPtr l)
            {
                uint pid;
                Native.GetWindowThreadProcessId(c, out pid);
                if (pid != framePid) { pids.Add(pid); found = ProcessPath(pid); return false; }
                return true;
            }, IntPtr.Zero);
            string cached;
            lock (pidPaths)
            {
                if (found != null) { uwpPaths[frame] = found; return found; }
                return uwpPaths.TryGetValue(frame, out cached) ? cached : null;
            }
        }

        public static IntPtr RootOf(IntPtr h)
        {
            if (h == IntPtr.Zero) return h;
            IntPtr r = Native.GetAncestor(h, 3 /*GA_ROOTOWNER*/);
            return r == IntPtr.Zero ? h : r;
        }

        public static void Activate(IntPtr h)
        {
            if (Native.IsIconic(h)) Native.ShowWindowAsync(h, Native.SW_RESTORE);
            IntPtr fg = Native.GetForegroundWindow();
            uint dummy;
            uint fgThread = Native.GetWindowThreadProcessId(fg, out dummy);
            uint me = Native.GetCurrentThreadId();
            // Une appli qui ne répond plus bloquerait aussi le dock : on ne s'y attache pas.
            bool attached = fgThread != 0 && fgThread != me && !Native.IsHungAppWindow(fg) && !Native.IsHungAppWindow(h) && Native.AttachThreadInput(me, fgThread, true);
            Native.SetForegroundWindow(h);
            Native.BringWindowToTop(h);
            if (attached) Native.AttachThreadInput(me, fgThread, false);
        }

        public static string FriendlyName(string exePath, string fallback)
        {
            try
            {
                if (!string.IsNullOrEmpty(exePath) && File.Exists(exePath))
                {
                    var info = FileVersionInfo.GetVersionInfo(exePath);
                    if (!string.IsNullOrWhiteSpace(info.FileDescription)) return info.FileDescription.Trim();
                    return System.IO.Path.GetFileNameWithoutExtension(exePath);
                }
            }
            catch { }
            return fallback;
        }

        static readonly Dictionary<string, string> lnkTargets = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        static readonly Dictionary<string, string> products = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        /// <summary>
        /// Même programme rangé ailleurs (nouvelle version, 32 / 64 bits) ? Le nom du fichier ne suffit pas :
        /// Tor Browser et Firefox s'appellent tous les deux firefox.exe. On compare alors le nom du produit.
        /// </summary>
        public static bool SameProgram(string a, string b)
        {
            if (string.IsNullOrEmpty(a) || string.IsNullOrEmpty(b)) return false;
            if (string.Equals(a, b, StringComparison.OrdinalIgnoreCase)) return true;
            if (!string.Equals(System.IO.Path.GetFileName(a), System.IO.Path.GetFileName(b), StringComparison.OrdinalIgnoreCase)) return false;
            string win = Environment.GetFolderPath(Environment.SpecialFolder.Windows) + "\\";
            // Bloc-notes, Calculatrice… : l'ancien programme de Windows ouvre la version du Store, au nom de produit différent.
            if (a.StartsWith(win, StringComparison.OrdinalIgnoreCase) || b.StartsWith(win, StringComparison.OrdinalIgnoreCase)) return true;
            string pa = ProductOf(a), pb = ProductOf(b);
            return pa == null || pb == null || pa == pb;
        }

        /// <summary>Nom du produit sans numéro de version ; null si le fichier n'existe plus ou n'en a pas.</summary>
        static string ProductOf(string exe)
        {
            string p;
            if (products.TryGetValue(exe, out p)) return p;
            try
            {
                if (!File.Exists(exe)) return null; // pas gardé : le fichier peut revenir après une mise à jour
                p = System.Text.RegularExpressions.Regex.Replace(FileVersionInfo.GetVersionInfo(exe).ProductName ?? "", @"[\d\W_]+", " ").Trim().ToLowerInvariant();
                if (p.Length == 0) p = null;
            }
            catch { p = null; }
            products[exe] = p;
            return p;
        }

        /// <summary>Résout la cible d'un raccourci .lnk (pour reconnaître l'appli quand elle tourne).</summary>
        public static string ResolveTarget(string path)
        {
            if (string.IsNullOrEmpty(path) || !path.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase)) return path;
            string t;
            if (lnkTargets.TryGetValue(path, out t)) return t;
            t = path;
            try
            {
                dynamic shell = Activator.CreateInstance(Type.GetTypeFromProgID("WScript.Shell"));
                dynamic lnk = shell.CreateShortcut(path);
                string target = lnk.TargetPath;
                if (!string.IsNullOrEmpty(target)) t = target;
            }
            catch { }
            lnkTargets[path] = t;
            return t;
        }
    }

    // ------------------------------------------------------------------ Barre des tâches Windows

    static class WindowsTaskbar
    {
        static int? originalState;
        static string StateFile { get { return System.IO.Path.Combine(GaletConfig.Folder, "taskbar-state.txt"); } }
        static IntPtr Tray { get { return Native.FindWindow("Shell_TrayWnd", null); } }

        public static void Hide()
        {
            IntPtr tray = Tray;
            if (tray == IntPtr.Zero) return;
            int state;
            // Si Galet a planté la dernière fois, on garde l'état d'origine enregistré à ce moment-là.
            if (!File.Exists(StateFile) || !int.TryParse(File.ReadAllText(StateFile), out state))
            {
                var a = Native.NewAppBarData(tray);
                state = (int)Native.SHAppBarMessage(Native.ABM_GETSTATE, ref a);
                File.WriteAllText(StateFile, state.ToString());
            }
            originalState = state;
            SetState(tray, Native.ABS_AUTOHIDE);
            foreach (var t in AllTrays()) { Ghost(t); Native.ShowWindow(t, Native.SW_HIDE); }
            Watch();
        }

        // ---- Barre « fantôme » : entièrement transparente et insensible aux clics. Même si l'Explorateur la réaffiche
        // un instant (souris au bord de l'écran, touche Windows, appli qui réclame l'attention), rien n'apparaît.
        [DllImport("user32.dll")] static extern bool SetLayeredWindowAttributes(IntPtr h, uint key, byte alpha, uint flags);
        const long WS_EX_LAYERED = 0x80000, WS_EX_TRANSPARENT = 0x20;
        static readonly Dictionary<IntPtr, long> ghosted = new Dictionary<IntPtr, long>();   // fenêtre → style d'origine

        static void Ghost(IntPtr t)
        {
            try
            {
                long ex = Native.GetWindowLong(t, Native.GWL_EXSTYLE);
                if (!ghosted.ContainsKey(t)) ghosted[t] = ex;
                if ((ex & (WS_EX_LAYERED | WS_EX_TRANSPARENT)) != (WS_EX_LAYERED | WS_EX_TRANSPARENT))
                    Native.SetWindowLong(t, Native.GWL_EXSTYLE, ex | WS_EX_LAYERED | WS_EX_TRANSPARENT);
                SetLayeredWindowAttributes(t, 0, 0, 2 /*LWA_ALPHA*/);
            }
            catch { }
        }

        static void Unghost()
        {
            foreach (var kv in ghosted)
            {
                try
                {
                    if (!Native.IsWindow(kv.Key)) continue;
                    SetLayeredWindowAttributes(kv.Key, 0, 255, 2);
                    Native.SetWindowLong(kv.Key, Native.GWL_EXSTYLE, kv.Value);
                }
                catch { }
            }
            ghosted.Clear();
            // Barre laissée transparente par un arrêt brutal de Galet : on la rend visible aussi.
            foreach (var t in AllTrays())
            {
                try
                {
                    long ex = Native.GetWindowLong(t, Native.GWL_EXSTYLE);
                    if ((ex & WS_EX_LAYERED) == 0) continue;
                    SetLayeredWindowAttributes(t, 0, 255, 2);
                    Native.SetWindowLong(t, Native.GWL_EXSTYLE, ex & ~(WS_EX_LAYERED | WS_EX_TRANSPARENT));
                }
                catch { }
            }
        }

        // ---- Surveillance : dès que l'Explorateur réaffiche sa barre (souris en bas de l'écran, touche Windows,
        // notification, sortie de plein écran…), on la recache aussitôt, sans attendre le minuteur.
        delegate void WinEventProc(IntPtr hook, uint ev, IntPtr hwnd, int idObject, int idChild, uint thread, uint time);
        [DllImport("user32.dll")] static extern IntPtr SetWinEventHook(uint min, uint max, IntPtr mod, WinEventProc proc, uint pid, uint thread, uint flags);
        [DllImport("user32.dll")] static extern bool UnhookWinEvent(IntPtr hook);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int GetClassName(IntPtr h, StringBuilder s, int max);
        const uint EVENT_OBJECT_SHOW = 0x8002, EVENT_OBJECT_LOCATIONCHANGE = 0x800B, WINEVENT_OUTOFCONTEXT = 0;
        static WinEventProc proc;          // gardé en vie tant que le crochet existe
        static IntPtr hook;
        static uint hookedPid;

        static void Watch()
        {
            IntPtr tray = Tray;
            if (tray == IntPtr.Zero) return;
            uint pid;
            Native.GetWindowThreadProcessId(tray, out pid);
            if (hook != IntPtr.Zero && pid == hookedPid) return;   // déjà en place (même Explorateur)
            Unwatch();
            if (proc == null) proc = OnWinEvent;
            hook = SetWinEventHook(EVENT_OBJECT_SHOW, EVENT_OBJECT_LOCATIONCHANGE, IntPtr.Zero, proc, pid, 0, WINEVENT_OUTOFCONTEXT);
            hookedPid = pid;
        }

        static void Unwatch()
        {
            if (hook != IntPtr.Zero) { UnhookWinEvent(hook); hook = IntPtr.Zero; }
            hookedPid = 0;
        }

        static void OnWinEvent(IntPtr h, uint ev, IntPtr hwnd, int idObject, int idChild, uint thread, uint time)
        {
            if (idObject != 0 || hwnd == IntPtr.Zero || !originalState.HasValue) return;   // fenêtre entière seulement
            var sb = new StringBuilder(64);
            GetClassName(hwnd, sb, 64);
            string c = sb.ToString();
            if ((c == "Shell_TrayWnd" || c == "Shell_SecondaryTrayWnd") && Native.IsWindowVisible(hwnd))
            {
                Ghost(hwnd);
                Native.ShowWindow(hwnd, Native.SW_HIDE);
            }
        }

        /// <summary>Barre principale + barres des écrans secondaires.</summary>
        static List<IntPtr> AllTrays()
        {
            var list = new List<IntPtr>();
            IntPtr main = Tray;
            if (main != IntPtr.Zero) list.Add(main);
            IntPtr h = IntPtr.Zero;
            while ((h = Native.FindWindowEx(IntPtr.Zero, h, "Shell_SecondaryTrayWnd", null)) != IntPtr.Zero) list.Add(h);
            return list;
        }

        public static void KeepHidden()
        {
            if (!originalState.HasValue) return;
            Watch();   // l'Explorateur a pu redémarrer : on se raccroche au nouveau
            foreach (var t in AllTrays())
            {
                if (!ghosted.ContainsKey(t)) Ghost(t);   // nouvelle barre (Explorateur redémarré, écran branché)
                if (Native.IsWindowVisible(t)) Native.ShowWindow(t, Native.SW_HIDE);
            }
            if (ghosted.Count > 8) foreach (var dead in ghosted.Keys.Where(k => !Native.IsWindow(k)).ToList()) ghosted.Remove(dead);
        }

        public static void Restore()
        {
            if (!originalState.HasValue)
            {
                // Barre masquée par une version précédente (ou un plantage) : on la remet comme avant.
                int saved;
                if (File.Exists(StateFile) && int.TryParse(File.ReadAllText(StateFile), out saved)) originalState = saved;
                else
                {
                    Unghost();
                    foreach (var t in AllTrays()) if (!Native.IsWindowVisible(t)) Native.ShowWindow(t, Native.SW_SHOW);
                    return;
                }
            }
            Unghost();
            IntPtr tray = Tray;
            if (tray != IntPtr.Zero)
            {
                SetState(tray, originalState.Value);
                foreach (var t in AllTrays()) Native.ShowWindow(t, Native.SW_SHOW);
            }
            originalState = null;
            Unwatch();
            try { File.Delete(StateFile); } catch { }
        }

        static void SetState(IntPtr tray, int state)
        {
            var a = Native.NewAppBarData(tray);
            a.lParam = new IntPtr(state);
            Native.SHAppBarMessage(Native.ABM_SETSTATE, ref a);
        }
    }

    // ------------------------------------------------------------------ Démarrage automatique

    /// <summary>
    /// Rangement des raccourcis dans les dossiers du bureau. Comme sur un téléphone, un raccourci rangé disparaît du bureau :
    /// le fichier est déplacé dans %APPDATA%\Galet\dossiers\&lt;dossier&gt;, et remis à sa place quand on le sort ou qu'on défait le dossier.
    /// Rien n'est jamais supprimé.
    /// </summary>
    /// <summary>
    /// Sauvegardes automatiques des réglages dans %APPDATA%\Galet\sauvegardes : une copie au plus toutes les 10 minutes
    /// quand quelque chose change (et toujours avant un import ou une réinitialisation). Les 40 plus récentes sont gardées.
    /// </summary>
    static class Backups
    {
        public static string Dir { get { string d = System.IO.Path.Combine(GaletConfig.Folder, "sauvegardes"); Directory.CreateDirectory(d); return d; } }

        public static void Snapshot(bool force)
        {
            try
            {
                if (!File.Exists(GaletConfig.FilePath)) return;
                var last = Directory.GetFiles(Dir, "config-*.json").OrderByDescending(f => f).FirstOrDefault();
                if (!force && last != null && (DateTime.Now - File.GetLastWriteTime(last)).TotalMinutes < 10) return;
                string current = File.ReadAllText(GaletConfig.FilePath);
                if (!force && last != null && File.ReadAllText(last) == current) return;
                File.WriteAllText(System.IO.Path.Combine(Dir, "config-" + DateTime.Now.ToString("yyyy-MM-dd_HH-mm-ss") + ".json"), current, new UTF8Encoding(false));
                foreach (var old in Directory.GetFiles(Dir, "config-*.json").OrderByDescending(f => f).Skip(40)) File.Delete(old);
            }
            catch (Exception ex) { Log.Write("Sauvegarde automatique : " + ex.Message); }
        }

        public static List<string> List()
        {
            return Directory.GetFiles(Dir, "config-*.json").OrderByDescending(f => f).ToList();
        }
    }

    static class FolderStore
    {
        /// <summary>Remet d'aplomb les dossiers : un raccourci dont le fichier rangé a disparu mais qui est revenu
        /// à son ancien emplacement (sur le bureau) est rangé de nouveau ; sinon il est retiré de la liste.</summary>
        public static bool Repair(GaletConfig cfg)
        {
            bool changed = false;
            foreach (var f in cfg.DesktopFolders)
            {
                foreach (var e in f.Items.ToList())
                {
                    if (e.Path != null && (File.Exists(e.Path) || Directory.Exists(e.Path))) continue;
                    f.Items.Remove(e);
                    changed = true;
                    if (e.Origin != null && File.Exists(e.Origin)) Add(f, e.Origin);
                }
            }
            return changed;
        }

        public static string Root { get { return System.IO.Path.Combine(GaletConfig.Folder, "dossiers"); } }
        static string Dir(DesktopFolder f) { string d = System.IO.Path.Combine(Root, f.Id); Directory.CreateDirectory(d); return d; }
        /// <summary>Sur le bureau, l'original reste à sa place si on ne peut pas le déplacer.</summary>
        public static string UserDesktop { get { return Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory); } }

        static readonly string[] Shortcuts = { ".lnk", ".url", ".appref-ms" };
        public static bool CanAdd(string file) { return File.Exists(file) || Directory.Exists(file); }

        static string Unique(string dir, string fileName)
        {
            string p = System.IO.Path.Combine(dir, fileName);
            string stem = System.IO.Path.GetFileNameWithoutExtension(fileName), ext = System.IO.Path.GetExtension(fileName);
            for (int i = 2; File.Exists(p); i++) p = System.IO.Path.Combine(dir, stem + " (" + i + ")" + ext);
            return p;
        }

        /// <summary>Range un fichier dans le dossier. Renvoie false s'il a fallu le laisser aussi sur le bureau
        /// (raccourci commun protégé) : il est alors copié dans le dossier.</summary>
        public static bool Add(DesktopFolder f, string file)
        {
            if (!CanAdd(file)) return true;
            if (f.Items.Any(e => string.Equals(e.Path, file, StringComparison.OrdinalIgnoreCase))) return true;
            string name = System.IO.Path.GetFileNameWithoutExtension(file);
            string dest = null;
            bool moved = true;
            if (!Shortcuts.Contains(System.IO.Path.GetExtension(file).ToLowerInvariant()) || Directory.Exists(file))
            {
                // Un programme, un document ou un dossier n'est jamais déplacé : on range seulement un accès vers lui.
                if (string.IsNullOrEmpty(name)) name = file;
                f.Items.Add(new FolderEntry { Path = file, Origin = null, Name = name });
                return true;
            }
            try { dest = Unique(Dir(f), System.IO.Path.GetFileName(file)); File.Move(file, dest); }
            catch (Exception)
            {
                try { File.Copy(file, dest); moved = false; }
                catch (Exception ex) { Log.Write("Dossier du bureau : " + file + " : " + ex.Message); return false; }
            }
            f.Items.Add(new FolderEntry { Path = dest, Origin = moved ? file : null, Name = name });
            return moved;
        }

        /// <summary>Sort un raccourci du dossier : il retourne sur le bureau (à son ancien emplacement si possible).</summary>
        public static void TakeOut(DesktopFolder f, FolderEntry e)
        {
            f.Items.Remove(e);
            try
            {
                if (e.Path == null || !File.Exists(e.Path)) return;
                if (!e.Path.StartsWith(Root, StringComparison.OrdinalIgnoreCase)) return; // simple référence (programme)
                if (e.Origin == null) { File.Delete(e.Path); return; }          // l'original est resté sur le bureau
                string dir = System.IO.Path.GetDirectoryName(e.Origin);
                if (!Directory.Exists(dir)) dir = UserDesktop;
                string dest = Unique(dir, System.IO.Path.GetFileName(e.Origin));
                try { File.Move(e.Path, dest); }
                catch (Exception) { File.Move(e.Path, Unique(UserDesktop, System.IO.Path.GetFileName(e.Origin))); }
            }
            catch (Exception ex) { Log.Write("Dossier du bureau, remise en place : " + ex.Message); }
        }

        /// <summary>Défait le dossier : tous ses raccourcis retournent sur le bureau.</summary>
        public static void Dissolve(GaletConfig cfg, DesktopFolder f)
        {
            foreach (var e in f.Items.ToList()) TakeOut(f, e);
            cfg.DesktopFolders.Remove(f);
            try { string d = System.IO.Path.Combine(Root, f.Id); if (Directory.Exists(d) && !Directory.EnumerateFileSystemEntries(d).Any()) Directory.Delete(d); } catch { }
        }

        public static string NewName(GaletConfig cfg)
        {
            var names = new HashSet<string>(cfg.DesktopFolders.Select(x => x.Name), StringComparer.OrdinalIgnoreCase);
            if (!names.Contains("Dossier")) return "Dossier";
            for (int i = 2; ; i++) if (!names.Contains("Dossier " + i)) return "Dossier " + i;
        }
    }

    /// <summary>
    /// Les dossiers ouverts d'un double-clic (bureau, autres applis) s'ouvrent dans l'explorateur de Galet.
    /// Réglage Windows de l'utilisateur seul, posé quand le dock démarre et retiré quand il s'arrête : sans Galet, tout est comme avant.
    /// </summary>
    static class FolderLink
    {
        const string Verb = "galet", Saved = "GaletAvant";
        /// <summary>Essais : une autre branche du registre que la vraie.</summary>
        public static string TestRoot;
        static string Root { get { return TestRoot ?? @"Software\Classes"; } }
        static readonly string[] Kinds = { "Directory", "Drive" };

        public static void Apply(bool on) { if (on) On(); else Off(); }

        static void On()
        {
            string command = "\"" + WindowTracker.SelfPath + "\" --dossier \"%1\"";
            foreach (var kind in Kinds)
                using (var shell = Registry.CurrentUser.CreateSubKey(Root + "\\" + kind + "\\shell"))
                {
                    using (var verb = shell.CreateSubKey(Verb))
                    {
                        verb.SetValue("", "Ouvrir avec Galet");
                        verb.SetValue("Icon", WindowTracker.SelfPath + ",0");
                        using (var c = verb.CreateSubKey("command")) c.SetValue("", command);
                    }
                    string before = shell.GetValue("") as string;
                    if (before == Verb) continue;
                    if (!string.IsNullOrEmpty(before)) shell.SetValue(Saved, before); else shell.DeleteValue(Saved, false);
                    shell.SetValue("", Verb);
                }
        }

        public static void Off()
        {
            foreach (var kind in Kinds)
            {
                bool empty = false;
                using (var shell = Registry.CurrentUser.OpenSubKey(Root + "\\" + kind + "\\shell", true))
                {
                    if (shell == null) continue;
                    var before = shell.GetValue(Saved) as string;
                    if (shell.GetValue("") as string == Verb)
                    {
                        if (before != null) shell.SetValue("", before); else shell.DeleteValue("", false);
                    }
                    shell.DeleteValue(Saved, false);
                    shell.DeleteSubKeyTree(Verb, false);
                    empty = shell.ValueCount == 0 && shell.SubKeyCount == 0;
                }
                if (!empty) continue;
                Registry.CurrentUser.DeleteSubKey(Root + "\\" + kind + "\\shell", false);
                using (var k = Registry.CurrentUser.OpenSubKey(Root + "\\" + kind)) empty = k != null && k.ValueCount == 0 && k.SubKeyCount == 0;
                if (empty) Registry.CurrentUser.DeleteSubKey(Root + "\\" + kind, false);
            }
        }

        /// <summary>« C:\ » entre guillemets arrive en « C:" » : on remet le chemin d'aplomb.</summary>
        public static string Clean(string path)
        {
            if (path == null) return null;
            path = path.Trim().Trim('"');
            return path.EndsWith(":") ? path + "\\" : path;
        }
    }

    static class Startup
    {
        const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
        /// <summary>Le lanceur indique ici le chemin de GaletDock.exe (c'est le dock qui doit démarrer avec Windows).</summary>
        public static string ExeOverride;
        static string Exe { get { return ExeOverride ?? Process.GetCurrentProcess().MainModule.FileName; } }

        const string ApprovedKey = @"Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\Run";
        const string TaskName = "Galet";

        /// <summary>
        /// Démarrage avec Windows, par deux moyens complémentaires :
        /// l'entrée « Run » classique et une tâche planifiée à l'ouverture de session (relancée en cas d'échec).
        /// Une seule instance de Galet tourne de toute façon.
        /// </summary>
        public static bool Enabled
        {
            get
            {
                using (var k = Registry.CurrentUser.OpenSubKey(RunKey))
                    return k != null && (k.GetValue(TaskName) != null);
            }
            set
            {
                using (var k = Registry.CurrentUser.OpenSubKey(RunKey, true))
                {
                    if (k != null)
                    {
                        if (value) k.SetValue(TaskName, "\"" + Exe + "\"");
                        else k.DeleteValue(TaskName, false);
                    }
                }
                if (value)
                {
                    // Si l'entrée a été désactivée dans le Gestionnaire des tâches, on la réactive.
                    try
                    {
                        using (var a = Registry.CurrentUser.OpenSubKey(ApprovedKey, true))
                            if (a != null && a.GetValue(TaskName) != null) a.SetValue(TaskName, new byte[] { 2, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0 }, RegistryValueKind.Binary);
                    }
                    catch { }
                    EnsureTask();
                }
                else RunSchtasks("/Delete /TN \"" + TaskName + "\" /F");
            }
        }

        /// <summary>Démarrage automatique, sauf si la personne l'a coupé dans Windows (Gestionnaire des tâches) : son choix est respecté.</summary>
        public static void Auto()
        {
            byte[] state = null;
            try { using (var a = Registry.CurrentUser.OpenSubKey(ApprovedKey)) if (a != null) state = a.GetValue(TaskName) as byte[]; } catch { }
            if (state != null && state.Length > 0 && (state[0] & 1) == 1) RunSchtasks("/Delete /TN \"" + TaskName + "\" /F");
            else Enabled = true;
        }

        /// <summary>Crée (ou met à jour) la tâche planifiée si elle manque ou pointe vers un ancien emplacement.</summary>
        static void EnsureTask()
        {
            try
            {
                string current = RunSchtasks("/Query /TN \"" + TaskName + "\" /XML");
                if (current != null && current.IndexOf(Exe, StringComparison.OrdinalIgnoreCase) >= 0) return;

                string user = Environment.UserDomainName + "\\" + Environment.UserName;
                string xml =
"<?xml version=\"1.0\" encoding=\"UTF-16\"?>\r\n" +
"<Task version=\"1.2\" xmlns=\"http://schemas.microsoft.com/windows/2004/02/mit/task\">\r\n" +
"  <RegistrationInfo><Description>Lance le dock Galet et le fond d'écran animé à l'ouverture de session.</Description></RegistrationInfo>\r\n" +
"  <Triggers><LogonTrigger><Enabled>true</Enabled><UserId>" + Escape(user) + "</UserId><Delay>PT3S</Delay></LogonTrigger></Triggers>\r\n" +
"  <Principals><Principal id=\"Author\"><UserId>" + Escape(user) + "</UserId><LogonType>InteractiveToken</LogonType><RunLevel>LeastPrivilege</RunLevel></Principal></Principals>\r\n" +
"  <Settings>\r\n" +
"    <MultipleInstancesPolicy>IgnoreNew</MultipleInstancesPolicy>\r\n" +
"    <DisallowStartIfOnBatteries>false</DisallowStartIfOnBatteries>\r\n" +
"    <StopIfGoingOnBatteries>false</StopIfGoingOnBatteries>\r\n" +
"    <AllowHardTerminate>true</AllowHardTerminate>\r\n" +
"    <StartWhenAvailable>true</StartWhenAvailable>\r\n" +
"    <RunOnlyIfNetworkAvailable>false</RunOnlyIfNetworkAvailable>\r\n" +
"    <IdleSettings><StopOnIdleEnd>false</StopOnIdleEnd><RestartOnIdle>false</RestartOnIdle></IdleSettings>\r\n" +
"    <AllowStartOnDemand>true</AllowStartOnDemand>\r\n" +
"    <Enabled>true</Enabled>\r\n" +
"    <Hidden>false</Hidden>\r\n" +
"    <RunOnlyIfIdle>false</RunOnlyIfIdle>\r\n" +
"    <ExecutionTimeLimit>PT0S</ExecutionTimeLimit>\r\n" +
"    <Priority>5</Priority>\r\n" +
"    <RestartOnFailure><Interval>PT1M</Interval><Count>999</Count></RestartOnFailure>\r\n" +
"  </Settings>\r\n" +
"  <Actions Context=\"Author\"><Exec><Command>" + Escape(Exe) + "</Command><WorkingDirectory>" + Escape(System.IO.Path.GetDirectoryName(Exe)) + "</WorkingDirectory></Exec></Actions>\r\n" +
"</Task>\r\n";
                string file = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "galet-tache.xml");
                File.WriteAllText(file, xml, Encoding.Unicode);
                RunSchtasks("/Create /TN \"" + TaskName + "\" /XML \"" + file + "\" /F");
                try { File.Delete(file); } catch { }
                Log.Write("Tâche planifiée de démarrage créée : " + Exe);
            }
            catch (Exception ex) { Log.Write("Tâche planifiée : " + ex.Message); }
        }

        static string Escape(string s) { return System.Security.SecurityElement.Escape(s); }

        /// <summary>Lance schtasks.exe sans fenêtre ; renvoie sa sortie (null en cas d'échec).</summary>
        static string RunSchtasks(string args)
        {
            try
            {
                var psi = new ProcessStartInfo("schtasks.exe", args)
                {
                    UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true
                };
                using (var p = Process.Start(psi))
                {
                    string output = p.StandardOutput.ReadToEnd();
                    p.WaitForExit(10000);
                    return p.ExitCode == 0 ? output : null;
                }
            }
            catch { return null; }
        }
    }
}
