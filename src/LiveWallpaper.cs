using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace Galet
{
    /// <summary>
    /// Fond d'écran animé sur tous les écrans : une fenêtre par écran, glissée derrière les icônes du bureau
    /// (dans le « WorkerW » de l'Explorateur). Une seule source est décodée et partagée entre les écrans.
    /// Accepte les vidéos (Windows Media Foundation), les GIF animés et les images fixes, en résolution native.
    /// </summary>
    class LiveWallpaper
    {
        public static readonly string[] VideoExt = { ".mp4", ".m4v", ".mov", ".wmv", ".avi", ".mkv", ".webm" };
        public static readonly string[] ImageExt = { ".jpg", ".jpeg", ".png", ".bmp", ".webp", ".jfif", ".tif", ".tiff" };

        const uint SPI_GETDESKWALLPAPER = 0x0073, SPI_SETDESKWALLPAPER = 0x0014;

        class Surface
        {
            public Window Win;
            public IntPtr Hwnd;
            public Native.RECT Rect;
            public Image Img;
            public Action Place;
        }

        enum Kind { None, Video, Gif, Picture, Scene, Web }

        [DllImport("winmm.dll")] static extern uint timeBeginPeriod(uint ms);
        [DllImport("winmm.dll")] static extern uint timeEndPeriod(uint ms);
        bool timerBoost;

        readonly List<Surface> surfaces = new List<Surface>();
        Kind kind = Kind.None;
        IntPtr workerW;
        DispatcherTimer gifTimer, watchdog;

        // Sources partagées par tous les écrans
        DrawingBrush videoBrush;
        List<BitmapSource> gifFrames;
        List<TimeSpan> gifDelays;
        int gifIndex;
        BitmapSource picture;
        Scene scene;
        object web; // WebWallpaper : manipulé seulement dans des méthodes à part, pour ne charger WebView2 que si un fond web est utilisé
        DispatcherTimer sceneTimer;

        string path;

        /// <summary>
        /// Une image fixe du fond est prête : soit un fichier existant à utiliser tel quel (image d'origine, qualité maximale),
        /// soit une image capturée (première image du GIF ou de la vidéo).
        /// </summary>
        public event Action<BitmapSource, string> SnapshotReady;

        public bool IsActive { get { return kind != Kind.None || asleepPath != null; } }
        public string CurrentPath { get { return IsActive ? path : null; } }

        public static bool IsSupported(string p)
        {
            string ext = Path.GetExtension(p ?? "").ToLowerInvariant();
            return ext == ".gif" || Array.IndexOf(VideoExt, ext) >= 0 || Array.IndexOf(ImageExt, ext) >= 0 || ScenePackage.IsSceneFile(p);
        }

        /// <summary>Cadrage choisi pour le fond affiché sur cet écran (null : automatique).</summary>
        public WallCrop CropFor(Native.RECT screen) { return IsActive ? WallCrop.Of(Shell.Cfg, path, screen) : null; }

        /// <summary>Le cadrage a changé dans les réglages : tout est replacé sans relancer le fond.</summary>
        public void ApplyCrops()
        {
            if (!IsActive) return;
            if (mf != null)
            {
                mf.Recrop();
#if WINRT
                if (path != null && !notSized.Contains(path)) SizeLater();
#endif
                return;
            }
            foreach (var s in surfaces) if (s.Place != null) s.Place();
            if (scene != null) scene.PlaceViews();
            if (kind == Kind.Web && web != null) WebPlace();
        }

        double VideoAspect()
        {
            var r = draws[active] != null ? draws[active].Rect : new Rect(0, 0, 16, 9);
            return r.Height > 0 ? r.Width / r.Height : 16.0 / 9;
        }

        // ================================================================== Ouverture

        public void Show(string file)
        {
            quiet = false;
            Display(file);
        }

        void Display(string file)
        {
            var old = mf; // la vidéo d'avant reste à l'écran tant que le nouveau fond n'est pas prêt
            mf = null;
            Close(false);
            leaving = old;
            path = file;
            StillPath = null;
            try { Open(file); }
            finally { if (leaving != null) Leave(mf != null ? 9000 : 1500); }
        }

        MfVideo leaving;
        DispatcherTimer leaveTimer;

        /// <summary>Ferme la vidéo d'avant un peu plus tard, une fois le nouveau fond visible.</summary>
        void Leave(int ms)
        {
            if (leaveTimer != null) leaveTimer.Stop();
            leaveTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(ms) };
            leaveTimer.Tick += delegate { DropOld(); };
            leaveTimer.Start();
        }

        void DropOld()
        {
            if (leaveTimer != null) { leaveTimer.Stop(); leaveTimer = null; }
            if (leaving != null) { try { leaving.Dispose(); } catch { } leaving = null; }
        }

        /// <summary>Image figée montrée à la place de l'animation, ou null.</summary>
        public string StillPath { get; private set; }

        void Open(string file)
        {
            string ext = Path.GetExtension(file).ToLowerInvariant();
            var monitors = Monitors.All();

            StillPath = WallStill.Of(Shell.Cfg, file);
            if (StillPath != null) LoadPicture(StillPath);
            else if (Array.IndexOf(VideoExt, ext) >= 0)
            {
                // Moteur vidéo de Windows (décodage matériel, fenêtres natives) ; l'ancien lecteur WPF en secours.
                if (!LoadMfVideo(file, monitors) && !LoadModernVideo(file)) LoadVideo(file);
            }
            else if (ScenePackage.IsSceneFile(file))
            {
                var info = ScenePackage.Open(file, true); // lève une erreur claire si le zip n'est pas un fond
                if (info.IsWeb) LoadWeb(file, info);
                else if (simpleScene == file || !LoadScenePage(file)) LoadScene(file);
            }
            else if (ext == ".gif") LoadGif(file, monitors);
            else LoadPicture(file);

            if (mf == null)
            {
                BuildSurfaces(monitors);
                StartPlayback();
            }

            StartRest();
            watchdog = new DispatcherTimer { Interval = TimeSpan.FromSeconds(3) };
            watchdog.Tick += delegate
            {
                // Si l'Explorateur redémarre, le WorkerW disparaît : on se raccroche au nouveau.
                bool lost = workerW == IntPtr.Zero || !Native.IsWindow(workerW);
                // GetAncestor et non GetParent : pour une fenêtre WPF glissée dans le bureau, GetParent ne renvoie pas
                // le WorkerW, le fond était donc raccroché (et l'image sautait) toutes les 3 secondes.
                foreach (var s in surfaces) if (s.Hwnd != IntPtr.Zero && Native.GetAncestor(s.Hwnd, 1 /*GA_PARENT*/) != workerW) lost = true;
                if (lost) AttachAll();
            };
            watchdog.Start();
        }

        /// <summary>Écran ajouté, retiré, déplacé ou changement de résolution : on recrée une fenêtre par écran.</summary>
        public void RefreshMonitors()
        {
            if (!IsActive || asleep) return; // tout est recréé au réveil
            var monitors = Monitors.All();
            if (mf != null) { mf.Rebuild(monitors); return; }
            if (monitors.Count == surfaces.Count)
            {
                bool same = true;
                for (int i = 0; i < monitors.Count; i++)
                {
                    var a = monitors[i]; var b = surfaces[i].Rect;
                    if (a.left != b.left || a.top != b.top || a.right != b.right || a.bottom != b.bottom) same = false;
                }
                if (same) { AttachAll(); return; }
            }
            CloseSurfaces();
            BuildSurfaces(monitors);
        }

        /// <summary>
        /// La vidéo n'a pas pu être lue ni convertie : le message explique pourquoi ; storeId (facultatif) désigne
        /// l'extension du Microsoft Store qui permettrait de la lire.
        /// </summary>
        public event Action<string, string> Failed;
        bool converting;
        StatusToast toast;

        // ---- Lecture vidéo en continu (24 h/24) ----
        // Deux lecteurs se relaient : quand l'un arrive à la fin, l'autre (déjà prêt au début) prend le relais.
        // L'image du premier reste affichée tant que le second n'a pas produit sa première image : boucle sans coupure.
        readonly MediaPlayer[] players = new MediaPlayer[2];
        readonly VideoDrawing[] draws = new VideoDrawing[2];
        DrawingGroup videoGroup;
        int active;
        string videoSource, videoUri;
        bool everOpened, snapshotDone, swapping;
        int failures;
        TimeSpan lastPos;
        int stallTicks, loops;
        DispatcherTimer health, swapTimer;

        void LoadVideo(string file)
        {
            kind = Kind.Video;
            videoSource = file;
            // Déjà convertie lors d'une utilisation précédente ? On lit directement la version compatible.
            string cached = null;
            try { cached = VideoConverter.CachedPath(file); } catch { }
            videoUri = cached != null && File.Exists(cached) ? cached : file;

            videoGroup = new DrawingGroup();
            videoBrush = new DrawingBrush(videoGroup) { Stretch = Stretch.UniformToFill, AlignmentX = AlignmentX.Center, AlignmentY = AlignmentY.Center };
            for (int i = 0; i < 2; i++)
            {
                players[i] = NewPlayer(i);
                draws[i] = new VideoDrawing { Player = players[i], Rect = new Rect(0, 0, 1920, 1080) };
            }
            active = 0;
            Stack(0);
            OpenVideo();

            health = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromSeconds(2) };
            health.Tick += delegate { CheckHealth(); };
            health.Start();
        }

        /// <summary>Met le lecteur « top » au premier plan (l'autre reste dessous, prêt).</summary>
        void Stack(int top)
        {
            videoGroup.Children.Clear();
            videoGroup.Children.Add(draws[1 - top]);
            videoGroup.Children.Add(draws[top]);
        }

        MediaPlayer NewPlayer(int idx)
        {
            var p = new MediaPlayer { IsMuted = true, Volume = 0, ScrubbingEnabled = false };
            p.MediaOpened += delegate
            {
                if (p.NaturalVideoWidth > 0 && p.NaturalVideoHeight > 0)
                    draws[idx].Rect = new Rect(0, 0, p.NaturalVideoWidth, p.NaturalVideoHeight); // taille réelle : net, sans déformation
                foreach (var s in surfaces) if (s.Place != null) s.Place();
                everOpened = true;
                failures = 0;
                if (idx == active && videoUri == videoSource && !converting &&
                    (long)p.NaturalVideoWidth * p.NaturalVideoHeight > (long)(3840 * 2160 * 1.05))
                {
                    // Plus grande que la 4K : trop lourde pour tourner 24 h/24 avec deux lecteurs.
                    // On la convertit une fois en 4K (qualité visuelle identique sur l'écran), en continuant la lecture d'ici là.
                    Log.Write("Vidéo plus grande que la 4K (" + p.NaturalVideoWidth + "×" + p.NaturalVideoHeight + ") : conversion en 4K pour une lecture fluide.");
                    ConvertThenPlay(videoSource);
                }
                if (idx == active)
                {
                    p.Play();
                    if (!snapshotDone)
                    {
                        snapshotDone = true;
                        var t = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(1500) };
                        t.Tick += delegate { t.Stop(); var snap = CaptureVideoFrame(); if (snap != null) Raise(snap, null); };
                        t.Start();
                    }
                }
                else { p.Pause(); p.Position = TimeSpan.Zero; } // le relais attend au début
            };
            p.MediaEnded += delegate { if (idx == active) SwapToNext(); };
            p.MediaFailed += delegate (object s, ExceptionEventArgs e) { OnVideoFailed(e.ErrorException); };
            return p;
        }

        // Le lecteur vidéo de WPF supporte mal deux décodeurs en parallèle sur la durée (erreurs, images figées) :
        // on boucle avec un seul lecteur, qui garde la dernière image affichée pendant le retour au début.
        const bool UseRelay = false;

        void OpenVideo()
        {
            swapping = false;
            if (swapTimer != null) swapTimer.Stop();
            stallTicks = 0;
            lastPos = TimeSpan.MinValue;
            active = 0;
            Stack(0);
            var uri = new Uri(videoUri);
            for (int i = 0; i < 2; i++)
            {
                players[i].Close();
                if (i == 0 || UseRelay) players[i].Open(uri);
            }
        }

        /// <summary>Fin de la vidéo : retour au début (ou passage au lecteur relais si activé).</summary>
        void SwapToNext()
        {
            if (!UseRelay)
            {
                if (kind != Kind.Video) return;
                var p0 = players[active];
                // Stop() remet au début proprement (plus fiable qu'un saut de position juste à la fin du fichier).
                p0.Stop();
                p0.Play();
                stallTicks = 0;
                loops++;
                if (loops == 1 || loops % 500 == 0) Log.Write("Boucle vidéo : tour n°" + loops + ".");
                return;
            }
            if (swapping || kind != Kind.Video) return;
            swapping = true;
            int next = 1 - active;
            var np = players[next];
            np.Position = TimeSpan.Zero;
            np.Play();
            var started = DateTime.UtcNow;
            if (swapTimer == null) swapTimer = new DispatcherTimer(DispatcherPriority.Render) { Interval = TimeSpan.FromMilliseconds(15) };
            EventHandler tick = null;
            tick = delegate
            {
                if (np.Position.TotalMilliseconds < 35 && (DateTime.UtcNow - started).TotalMilliseconds < 1000) return;
                swapTimer.Stop();
                swapTimer.Tick -= tick;
                Stack(next);
                var old = players[active];
                old.Pause();
                old.Position = TimeSpan.Zero;   // devient le prochain relais
                active = next;
                swapping = false;
                stallTicks = 0;
                loops++;
                if (loops == 1 || loops % 500 == 0) Log.Write("Boucle vidéo : relais n°" + loops + " effectué sans coupure.");
            };
            swapTimer.Tick += tick;
            swapTimer.Start();
        }

        /// <summary>Surveillance : si l'image se fige, on relance la lecture, puis on rouvre la vidéo si besoin.</summary>
        void CheckHealth()
        {
            if (kind != Kind.Video || converting || !everOpened || swapping) return;
            var p = players[active];
            var pos = p.Position;
            if (p.NaturalDuration.HasTimeSpan && pos >= p.NaturalDuration.TimeSpan - TimeSpan.FromMilliseconds(60))
            {
                SwapToNext(); // fin atteinte sans événement : on enchaîne quand même
                return;
            }
            stallTicks = pos == lastPos ? stallTicks + 1 : 0;
            lastPos = pos;
            if (stallTicks == 2) { Log.Write("Fond vidéo figé : relance de la lecture."); p.Play(); }
            else if (stallTicks >= 4) { Log.Write("Fond vidéo toujours figé : réouverture."); stallTicks = 0; OpenVideo(); }
        }

        void OnVideoFailed(Exception ex)
        {
            if (kind != Kind.Video) return;
            if (!everOpened && videoUri == videoSource)
            {
                // Jamais lue : format non pris en charge par WPF → conversion unique.
                Log.Write("Vidéo illisible telle quelle (" + ex.Message + ") : " + videoSource);
                ConvertThenPlay(videoSource);
                return;
            }
            if (!everOpened)
            {
                RaiseFailed("La vidéo convertie est illisible.");
                return;
            }
            // Elle tournait déjà : incident passager (pilote graphique, veille…). On réessaie sans fin, en espaçant.
            failures++;
            if (failures >= 3 && videoUri == videoSource && !converting)
            {
                // Erreurs à répétition avec l'original : une version convertie (H.264 ≤ 4K) est plus stable.
                Log.Write("Erreurs répétées : conversion de la vidéo pour une lecture stable.");
                ConvertThenPlay(videoSource);
                return;
            }
            Log.Write("Lecture interrompue (" + ex.Message + "), nouvelle tentative n°" + failures);
            var t = new DispatcherTimer { Interval = TimeSpan.FromSeconds(Math.Min(30, 2 * failures)) };
            t.Tick += delegate { t.Stop(); if (kind == Kind.Video) OpenVideo(); };
            t.Start();
        }

        /// <summary>Format non lu par WPF (HEVC, VP9, AV1, MKV, WebM…) : conversion unique en MP4 H.264 haute qualité.</summary>
        async void ConvertThenPlay(string file)
        {
            if (converting) return;
            converting = true;
            toast = new StatusToast("Préparation de la vidéo pour le fond d'écran…");
            toast.Show();
            try
            {
                var disp = Dispatcher.CurrentDispatcher;
                string mp4 = await VideoConverter.ConvertAsync(file, p => disp.BeginInvoke(new Action(delegate
                {
                    if (toast != null) toast.SetProgress(p);
                })));
                if (kind != Kind.Video || path != file) return; // fond changé entre-temps
                Log.Write("Vidéo convertie : " + mp4);
                videoUri = mp4;
                OpenVideo();
            }
            catch (Exception ex)
            {
                Log.Write("Conversion vidéo : " + ex.GetType().Name + " — " + ex.Message);
#if WINRT
                var missing = ex as CodecMissingException;
                if (missing != null) { RaiseFailed(ex.Message, missing.StoreId); return; }
#endif
                RaiseFailed(ex.Message, null);
            }
            finally
            {
                converting = false;
                if (toast != null) { toast.Close(); toast = null; }
            }
        }

        void RaiseFailed(string message, string storeId = null)
        {
            if (Failed != null) Failed(message, storeId);
        }

        /// <summary>
        /// Remet tout en marche (après une mise en veille, un déverrouillage, un changement d'écran…).
        /// reopen = true rouvre la vidéo (les surfaces vidéo peuvent être perdues pendant la veille).
        /// </summary>
        public void Kick(bool reopen)
        {
            if (!IsActive || asleep) return;
            if (mf != null)
            {
                if (reopen) mf.Rebuild(null); else mf.Play();
                return;
            }
            AttachAll();
#if WINRT
            if (modern != null)
            {
                if (reopen) modern.Reopen(); else modern.Play();
                return;
            }
#endif
            if (kind == Kind.Video && !converting)
            {
                if (reopen) OpenVideo();
                else players[active].Play();
            }
            if (gifTimer != null && !resting) gifTimer.Start();
        }

        // ================================================================== Moteur vidéo Media Foundation (principal)

        MfVideo mf;
        static readonly HashSet<string> notLighter = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        static string lightening;

        /// <summary>
        /// Vidéo que la carte graphique ne décode pas ici : une copie H.264 (même taille, même fluidité) est préparée une seule fois,
        /// puis prend la place de l'originale sans écran noir. Le processeur n'a alors presque plus rien à faire.
        /// </summary>
        async void Lighten(string file)
        {
            if (lightening == file) return;
            lightening = file;
            var began = DateTime.UtcNow;
            try
            {
                await VideoConverter.ConvertAsync(file, null);
                Log.Write("Fond vidéo allégé en " + (DateTime.UtcNow - began).TotalSeconds.ToString("0") + " s.");
                Swap(file);
                if (Shell.Cfg != null) { var all = new List<string>(Shell.Cfg.Library ?? new List<string>()); all.Add(file); all.Add(Shell.Cfg.AnimatedWallpaper); VideoConverter.Tidy(all); }
            }
            catch (Exception ex)
            {
                notLighter.Add(file);
                Log.Write("Fond vidéo impossible à alléger : " + ex.GetType().Name + " — " + ex.Message);
            }
            finally { if (lightening == file) lightening = null; }
        }

        /// <summary>Une meilleure version du même fond est prête : elle prend la place de l'autre sans écran noir.</summary>
        void Swap(string file)
        {
            if (kind != Kind.Video || path != file || mf == null) return;
            if (asleep)
            {
                // Rien à l'écran : on la prendra simplement au réveil.
                mf.Dispose(); mf = null;
                kind = Kind.None;
                asleepPath = file;
                return;
            }
            DropOld();
            leaving = mf; mf = null;
            if (!LoadMfVideo(file, Monitors.All())) { mf = leaving; leaving = null; kind = Kind.Video; }
            else Leave(9000);
        }

        // ================================================================== Arrêt complet pendant un jeu ou un film en plein écran

        bool asleep, quiet;
        string asleepPath;            // fond fermé qui reviendra au réveil (null : la vidéo principale garde sa place)
        DispatcherTimer sleepTimer, wakeTimer;

        /// <summary>Une appli occupe tout un écran : le fond s'arrête partout et rend sa mémoire ; il revient dès qu'elle est quittée.</summary>
        public void OnFullscreen(bool on)
        {
            if (!on)
            {
                // Clic sur un autre écran pendant une partie : le jeu est toujours affiché, le fond reste coupé jusqu'à sa vraie sortie.
                if (IsActive && FullscreenWatch.StillThere())
                {
                    if (wakeTimer == null)
                    {
                        wakeTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(500) };
                        wakeTimer.Tick += delegate { if (!FullscreenWatch.StillThere()) OnFullscreen(false); };
                    }
                    wakeTimer.Start();
                    return;
                }
                if (wakeTimer != null) wakeTimer.Stop();
                if (sleepTimer != null) sleepTimer.Stop();
                Wake();
                return;
            }
            if (wakeTimer != null) wakeTimer.Stop();
            if (asleep || !IsActive) return;
            // Quelques secondes d'attente : une vidéo mise en grand un instant ne coupe rien.
            if (sleepTimer == null)
            {
                sleepTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(3) };
                sleepTimer.Tick += delegate
                {
                    if (converting) return; // préparation d'une vidéo en cours : on réessaie ensuite
                    sleepTimer.Stop();
                    if (FullscreenWatch.Monitor != IntPtr.Zero || FullscreenWatch.StillThere()) Sleep();
                };
            }
            sleepTimer.Stop(); sleepTimer.Start();
        }

        public void Sleep()
        {
            if (asleep || !IsActive || kind == Kind.Picture) return; // une image fixe ne consomme rien
            if (mf != null) { DropOld(); mf.Sleep(); }
            else { Close(false); asleepPath = path; }
            asleep = true;
            Log.Write("Plein écran : fond arrêté, mémoire rendue.");
            // Windows redessine son image fixe à la place (sans prévenir tous les programmes : un jeu tourne).
            System.Threading.ThreadPool.QueueUserWorkItem(delegate { try { Native.SystemParametersInfo(SPI_SETDESKWALLPAPER, 0, GetWindowsWallpaper(), 0); } catch { } });
            Memoire.Later(2, true);
        }

        public void Wake()
        {
            if (!asleep) return;
            asleep = false;
            Memoire.KeepAll();
            Log.Write("Fin du plein écran : le fond reprend.");
            try
            {
                if (mf != null) { mf.Wake(); return; }
                string file = asleepPath;
                asleepPath = null;
                if (file == null) return;
                quiet = true; // l'image fixe est déjà en place
                Display(file);
            }
            catch (Exception ex) { Log.Write("Reprise du fond : " + ex.Message); }
        }

        // ================================================================== Vidéo à la taille exacte de chaque écran

#if WINRT
        static readonly HashSet<string> notSized = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        DispatcherTimer sizeTimer;
        bool sizing;

        /// <summary>
        /// Une vidéo 4K décodée en entier pour chaque écran coûte cher pour des pixels jamais affichés : une copie à la taille
        /// et au cadrage de chaque écran est préparée une fois, au calme, puis prend sa place.
        /// </summary>
        void SizeLater()
        {
            if (sizeTimer == null)
            {
                sizeTimer = new DispatcherTimer(DispatcherPriority.Background);
                sizeTimer.Tick += delegate { sizeTimer.Stop(); SizeNow(); };
            }
            sizeTimer.Stop();
            sizeTimer.Interval = TimeSpan.FromSeconds(12);
            sizeTimer.Start();
        }

        async void SizeNow()
        {
            if (kind != Kind.Video || mf == null) return;
            if (sizing || asleep || lightening != null || FullscreenWatch.Monitor != IntPtr.Zero) { SizeLater(); return; }
            string file = path, from = mf.Source;
            sizing = true;
            bool made = false;
            try
            {
                foreach (var m in Monitors.All())
                {
                    if (path != file || FullscreenWatch.Monitor != IntPtr.Zero) break;
                    if (VideoConverter.SmoothPath(file, m) != null || notSized.Contains(file)) continue;
                    var began = DateTime.UtcNow;
                    if (!await VideoConverter.SizeAsync(file, from, m)) continue;
                    made = true;
                    Log.Write("Fond vidéo préparé pour l'écran " + (m.right - m.left) + "×" + (m.bottom - m.top) + " en " + (DateTime.UtcNow - began).TotalSeconds.ToString("0") + " s.");
                }
                if (made) Swap(file);
            }
            catch (Exception ex)
            {
                notSized.Add(file);
                Log.Write("Fond vidéo impossible à mettre à la taille de l'écran : " + ex.GetType().Name + " — " + ex.Message);
            }
            finally { sizing = false; }
            // Interrompu par un plein écran : on finira plus tard.
            if (path == file && !notSized.Contains(file) && FullscreenWatch.Monitor != IntPtr.Zero) SizeLater();
        }
#endif

        // ================================================================== Repos quand personne ne voit le fond

        DispatcherTimer restTimer;
        bool resting;

        void StartRest()
        {
            resting = false;
            restTimer = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(500) };
            restTimer.Tick += delegate { CheckRest(); };
            restTimer.Start();
            if (FullscreenWatch.Monitor != IntPtr.Zero) OnFullscreen(true); // fond choisi pendant un plein écran
        }

        public void CheckRest()
        {
            if (!IsActive) return;
            var hidden = Covered.Now();
            if (mf != null) { mf.Rest(hidden); return; }
            if (kind == Kind.Web && web != null) { WebRest(hidden); return; }
            bool all = surfaces.Count > 0;
            foreach (var s in surfaces) if (!hidden(s.Rect)) all = false;
            if (all == resting) return;
            resting = all;
            if (gifTimer != null) gifTimer.IsEnabled = !all;
            if (sceneTimer != null) sceneTimer.IsEnabled = !all;
        }

        [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
        void WebRest(Func<Native.RECT, bool> hidden) { ((WebWallpaper)web).Rest(hidden); }

        bool LoadMfVideo(string file, List<Native.RECT> monitors)
        {
            try
            {
                kind = Kind.Video;
                // Version allégée déjà prête ? C'est elle qu'on lit ; sinon l'originale, le temps de la préparer.
                string playing = file;
                bool heavy = !notLighter.Contains(file) && VideoConverter.IsHeavy(file);
                if (heavy)
                {
                    string light = VideoConverter.CachedPath(file);
                    if (light != null && File.Exists(light)) { playing = light; heavy = false; }
                }
                mf = new MfVideo(playing, FindWorkerW);
                mf.CropFor = delegate (Native.RECT r) { return WallCrop.Of(Shell.Cfg, file, r); };
#if WINRT
                mf.ExactFor = delegate (Native.RECT r) { return VideoConverter.SmoothPath(file, r); };
#endif
                mf.Playing += delegate
                {
                    if (leaving != null) Leave(350);
#if WINRT
                    if (!snapshotDone) { snapshotDone = true; GrabSnapshot(file, mf.VideoWidth, mf.VideoHeight); }
                    if (!heavy) SizeLater();
#endif
                };
                mf.Failed += delegate (string message)
                {
                    if (playing != file)
                    {
                        Log.Write("Version allégée illisible, retour à l'originale : " + message);
                        notLighter.Add(file);
                        try { File.Delete(playing); } catch { }
                        Dispatcher.CurrentDispatcher.BeginInvoke(new Action(delegate { if (kind == Kind.Video && path == file) Show(file); }));
                        return;
                    }
                    Log.Write("Vidéo illisible : " + message + " (" + file + ")");
#if WINRT
                    var missing = CodecMissingException.For(VideoConverter.Sniff(file));
                    if (missing != null) { RaiseFailed(missing.Message, missing.StoreId); return; }
#endif
                    RaiseFailed(message + " Format non pris en charge ou fichier abîmé.");
                };
                mf.Start(monitors);
                if (heavy) Lighten(file);
                return true;
            }
            catch (Exception ex)
            {
                Log.Write("Moteur vidéo Media Foundation indisponible : " + ex.Message);
                if (mf != null) { try { mf.Dispose(); } catch { } }
                mf = null;
                kind = Kind.None;
                return false;
            }
        }

        // ================================================================== Moteur vidéo composé (désactivé)

#if WINRT
        CompositionVideo modern;
#else
        object modern;
#endif
        DispatcherTimer modernHealth;
        TimeSpan modernLastPos;
        int modernStall, modernFailures;
        bool modernOpened;

        /// <summary>
        /// Lecteur vidéo moderne de Windows affiché par le compositeur : décodage matériel, boucle native sans
        /// coupure, quasiment aucun processeur, lit l'AV1/HEVC/VP9 si l'extension est installée.
        /// Renvoie false si indisponible (l'ancien lecteur WPF prend alors le relais).
        /// </summary>
        bool LoadModernVideo(string file)
        {
#if WINRT
            // Désactivé : derrière les icônes du bureau, le compositeur n'affiche pas la vidéo
            // (et certains pilotes NVIDIA plantent). Gardé pour référence.
            if (Environment.GetEnvironmentVariable("GALET_COMPOSITION_VIDEO") != "1") return false;
            try
            {
                kind = Kind.Video;
                modern = new CompositionVideo(Dispatcher.CurrentDispatcher);
                modern.Opened += delegate
                {
                    modernOpened = true;
                    modernFailures = 0;
                    if (!snapshotDone) { snapshotDone = true; GrabSnapshot(file, modern.Width, modern.Height); }
                };
                modern.Failed += OnModernFailed;
                modern.Open(file);

                // Surveillance 24 h/24 : relance si la lecture s'arrête, réouverture si l'image se fige.
                modernHealth = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromSeconds(3) };
                modernHealth.Tick += delegate
                {
                    if (modern == null || !modernOpened) return;
                    var pos = modern.Position;
                    if (!modern.IsPlaying) modern.Play();
                    modernStall = pos == modernLastPos ? modernStall + 1 : 0;
                    modernLastPos = pos;
                    if (modernStall >= 3)
                    {
                        Log.Write("Fond vidéo figé : réouverture.");
                        modernStall = 0;
                        modern.Reopen();
                    }
                };
                modernHealth.Start();
                return true;
            }
            catch (Exception ex)
            {
                Log.Write("Lecteur vidéo moderne indisponible, lecteur classique utilisé : " + ex.Message);
                if (modern != null) { try { modern.Dispose(); } catch { } }
                modern = null;
                kind = Kind.None;
                return false;
            }
#else
            return false;
#endif
        }

#if WINRT
        void OnModernFailed(string message)
        {
            if (modern == null) return;
            if (!modernOpened)
            {
                // Jamais lue : en général le décodeur du format manque (AV1, HEVC, VP9…).
                Log.Write("Vidéo illisible : " + message);
                var missing = CodecMissingException.For(VideoConverter.Sniff(path));
                if (missing != null) RaiseFailed(missing.Message, missing.StoreId);
                else RaiseFailed("Windows ne sait pas lire cette vidéo (" + message + ").");
                return;
            }
            // Elle tournait : incident passager (pilote graphique, veille…). On réessaie sans fin, en espaçant.
            modernFailures++;
            Log.Write("Lecture interrompue (" + message + "), nouvelle tentative n°" + modernFailures);
            var t = new DispatcherTimer { Interval = TimeSpan.FromSeconds(Math.Min(30, 2 * modernFailures)) };
            t.Tick += delegate { t.Stop(); if (modern != null) modern.Reopen(); };
            t.Start();
        }

        /// <summary>Image fixe de la vidéo en pleine définition (fond Windows de secours et verre du dock).</summary>
        async void GrabSnapshot(string file, int w, int h, int most = 3840)
        {
            bool smaller = false;
            try
            {
                if (w <= 0 || h <= 0)
                {
                    // Tous les écrans lisent une version déjà cadrée : la taille vient du fichier d'origine.
                    var src = await Windows.Storage.StorageFile.GetFileFromPathAsync(file);
                    var shown = await src.Properties.GetVideoPropertiesAsync();
                    w = (int)shown.Width; h = (int)shown.Height;
                }
                double fit = Math.Min(1.0, (double)most / Math.Max(1, Math.Max(w, h)));
                var bmp = await CompositionVideo.GrabFrameAsync(file, Math.Max(1, (int)(w * fit)), Math.Max(1, (int)(h * fit)));
                if (IsActive && path == file) Raise(bmp, null);
            }
            catch (Exception ex)
            {
                // Mémoire vidéo prise au démarrage : on réessaie plus petit, un peu plus tard.
                smaller = most > 1000;
                Log.Write("Image fixe de la vidéo (" + most + ") : " + ex.Message);
            }
            if (!smaller) return;
            await System.Threading.Tasks.Task.Delay(1500);
            if (IsActive && path == file) GrabSnapshot(file, w, h, most / 2);
        }
#endif

        void LoadGif(string file, List<Native.RECT> monitors)
        {
            kind = Kind.Gif;
            int largest = 0;
            foreach (var m in monitors) largest = Math.Max(largest, Math.Max(m.right - m.left, m.bottom - m.top));
            GifLoader.Load(file, largest, out gifFrames, out gifDelays);
            if (gifFrames.Count == 0) { kind = Kind.None; throw new InvalidDataException("GIF vide ou illisible"); }
            Dispatcher.CurrentDispatcher.BeginInvoke(new Action(delegate { Raise(gifFrames[0], null); }), DispatcherPriority.ApplicationIdle);
        }

        /// <summary>Fond « web » de Wallpaper Engine (page HTML animée), affiché par le moteur d'Edge.</summary>
        [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
        void LoadWeb(string file, ScenePackage info)
        {
            WebLive.City = delegate { return Shell.Cfg != null ? Shell.Cfg.WeatherCity : ""; };
            WebWallpaper w;
            try { w = WebWallpaper.Load(file, info); }
            catch (FileNotFoundException) { throw new InvalidOperationException("Le composant WebView2 (Microsoft.Web.WebView2.Core.dll) manque à côté de Galet : réinstalle Galet."); }
            w.CropFor = delegate (Native.RECT r) { return WallCrop.Of(Shell.Cfg, file, r); };
            w.Snapshot += delegate (BitmapSource bmp) { if (IsActive && path == file) Raise(bmp, null); };
            w.Failed += delegate (string message) { RaiseFailed(message); };
            web = w;
            kind = Kind.Web;
        }

        string simpleScene; // scène que le lecteur complet n'a pas pu afficher sur ce PC

        /// <summary>Scène de Wallpaper Engine avec tous ses effets (carte graphique). Faux si le moteur d'Edge manque.</summary>
        bool LoadScenePage(string file)
        {
            try { ScenePage(file); return true; }
            catch (Exception ex) { Log.Write("Lecteur de scènes indisponible, affichage simplifié : " + ex.Message); web = null; kind = Kind.None; return false; }
        }

        [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
        void ScenePage(string file)
        {
            var w = WebWallpaper.LoadScene(file);
            w.CropFor = delegate (Native.RECT r) { return WallCrop.Of(Shell.Cfg, file, r); };
            w.Snapshot += delegate (BitmapSource bmp) { if (IsActive && path == file) Raise(bmp, null); };
            Action<string> simple = delegate (string message)
            {
                // Après l'événement en cours : on ne ferme pas la page pendant qu'elle nous appelle.
                Dispatcher.CurrentDispatcher.BeginInvoke(new Action(delegate
                {
                    if (!IsActive || path != file || simpleScene == file) return;
                    Log.Write("Scène affichée en mode simplifié : " + message);
                    simpleScene = file;
                    try { Show(file); } catch (Exception ex) { RaiseFailed(ex.Message); }
                }));
            };
            w.SceneFailed += simple;
            w.Failed += simple;
            web = w;
            kind = Kind.Web;
        }

        [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
        void WebAttachAll() { foreach (var s in surfaces) if (s.Hwnd != IntPtr.Zero) ((WebWallpaper)web).Attach(s.Hwnd, s.Rect); }
        [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
        void WebPlace() { ((WebWallpaper)web).PlaceAll(); }
        [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
        void WebDetach() { ((WebWallpaper)web).DetachAll(); }
        [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
        void WebDispose() { ((WebWallpaper)web).Dispose(); }

        /// <summary>Scène de Wallpaper Engine (scene.pkg seul ou dans son zip) : image, textes vivants, effets simples.</summary>
        void LoadScene(string file)
        {
            scene = Scene.Load(file); // lève une erreur claire si le fichier n'est pas une scène
            kind = Kind.Scene;
            var still = scene.Still;
            Dispatcher.CurrentDispatcher.BeginInvoke(new Action(delegate { if (IsActive && path == file) Raise(still, null); }), DispatcherPriority.ApplicationIdle);
        }

        void LoadPicture(string file)
        {
            kind = Kind.Picture;
            var bi = new BitmapImage();
            bi.BeginInit();
            bi.CacheOption = BitmapCacheOption.OnLoad;
            bi.CreateOptions = BitmapCreateOptions.None; // profil couleur respecté : couleurs fidèles
            bi.UriSource = new Uri(file);
            bi.EndInit(); // pleine résolution : pas de DecodePixelWidth
            bi.Freeze();
            picture = bi;
            // Une image fixe est utilisée telle quelle comme fond Windows : aucune perte de qualité.
            Dispatcher.CurrentDispatcher.BeginInvoke(new Action(delegate { Raise(bi, file); }), DispatcherPriority.ApplicationIdle);
        }

        // ================================================================== Une fenêtre par écran

        void BuildSurfaces(List<Native.RECT> monitors)
        {
            foreach (var m in monitors)
            {
                var s = new Surface { Rect = m };
                s.Win = new Window
                {
                    WindowStyle = WindowStyle.None, ResizeMode = ResizeMode.NoResize, ShowInTaskbar = false,
                    ShowActivated = false, Background = Brushes.Black, Title = "Galet — fond animé",
                    Left = -30000, Top = -30000, Width = 100, Height = 100
                };
                var surf = s;
                s.Win.SourceInitialized += delegate
                {
                    surf.Hwnd = new WindowInteropHelper(surf.Win).Handle;
                    Native.MakeToolWindow(surf.Hwnd);
                };

                FrameworkElement content;
                if (kind == Kind.Web)
                    content = new Border { Background = Brushes.Black }; // la page est posée dessus par WebView2
                else if (kind == Kind.Scene)
                    content = scene.CreateView(delegate { return CropFor(surf.Rect); }); // textes en courbes lissées : pas de réglage « net au pixel » ici
                else if (kind == Kind.Video && modern != null)
                    content = new Border { Background = Brushes.Black }; // la vidéo est posée par-dessus par le compositeur
                else if (kind == Kind.Video)
                    content = WallCrop.Host(new Border { Background = videoBrush }, VideoAspect, delegate { return CropFor(surf.Rect); }, out s.Place);
                else
                {
                    var still = kind == Kind.Gif ? gifFrames[gifIndex] : picture;
                    double aspect = (double)still.PixelWidth / still.PixelHeight;
                    s.Img = new Image { Stretch = Stretch.Fill, Source = still };
                    RenderOptions.SetBitmapScalingMode(s.Img, BitmapScalingMode.HighQuality);
                    content = WallCrop.Host(s.Img, delegate { return aspect; }, delegate { return CropFor(surf.Rect); }, out s.Place);
                }
                if (kind != Kind.Scene)
                {
                    RenderOptions.SetBitmapScalingMode(content, BitmapScalingMode.HighQuality);
                    RenderOptions.SetEdgeMode(content, EdgeMode.Aliased);
                }
                content.SnapsToDevicePixels = true;
                s.Win.Content = content;
                s.Win.Show();
                surfaces.Add(s);
            }
            AttachAll();
            if (kind == Kind.Web && web != null) WebAttachAll();
#if WINRT
            if (modern != null)
                foreach (var s in surfaces)
                {
                    try { modern.AddWindow(s.Hwnd); }
                    catch (Exception ex) { Log.Write("Affichage vidéo sur un écran : " + ex.Message); }
                }
#endif
        }

        void StartPlayback()
        {
            if (kind == Kind.Scene)
            {
                // Scène animée : 30 images par seconde ; sinon deux passages par seconde suffisent pour l'heure.
                if (scene.Animated && !timerBoost) { timeBeginPeriod(1); timerBoost = true; } // minuterie précise : mouvement régulier
                sceneTimer = new DispatcherTimer(DispatcherPriority.Render) { Interval = TimeSpan.FromMilliseconds(scene.Animated ? 33 : 500) };
                sceneTimer.Tick += delegate { if (scene != null) scene.Tick(); };
                sceneTimer.Start();
            }
            if (kind == Kind.Gif && gifFrames.Count > 1)
            {
                // Minuterie système précise à 1 ms : chaque image du GIF dure exactement le temps prévu.
                if (!timerBoost) { timeBeginPeriod(1); timerBoost = true; }
                gifTimer = new DispatcherTimer(DispatcherPriority.Render) { Interval = gifDelays[0] };
                gifTimer.Tick += delegate
                {
                    gifIndex = (gifIndex + 1) % gifFrames.Count;
                    var f = gifFrames[gifIndex];
                    foreach (var s in surfaces) if (s.Img != null) s.Img.Source = f; // même image sur tous les écrans
                    gifTimer.Interval = gifDelays[gifIndex];
                };
                gifTimer.Start();
            }
        }

        BitmapSource CaptureVideoFrame()
        {
            try
            {
                var player = players[active];
                if (player == null) return null;
                int w = player.NaturalVideoWidth, h = player.NaturalVideoHeight;
                if (w <= 0 || h <= 0) return null;
                var dv = new DrawingVisual();
                using (var dc = dv.RenderOpen()) dc.DrawVideo(player, new Rect(0, 0, w, h));
                var rtb = new RenderTargetBitmap(w, h, 96, 96, PixelFormats.Pbgra32);
                rtb.Render(dv);
                rtb.Freeze();
                return IsBlank(rtb) ? null : rtb;
            }
            catch (Exception ex) { Log.Write("Capture vidéo : " + ex.Message); return null; }
        }

        static bool IsBlank(BitmapSource b)
        {
            int w = b.PixelWidth, h = b.PixelHeight;
            var px = new byte[w * 4];
            long sum = 0;
            for (int y = h / 8; y < h; y += Math.Max(1, h / 8))
            {
                b.CopyPixels(new Int32Rect(0, y, w, 1), px, w * 4, 0);
                for (int i = 0; i < px.Length; i += 4) sum += px[i] + px[i + 1] + px[i + 2];
            }
            return sum == 0;
        }

        void Raise(BitmapSource bmp, string file)
        {
            if (SnapshotReady != null && !quiet) SnapshotReady(bmp, file);
        }

        // ================================================================== Placement derrière les icônes du bureau

        static IntPtr FindWorkerW()
        {
            IntPtr progman = Native.FindWindow("Progman", null);
            IntPtr res;
            // Demande à l'Explorateur de créer la couche « WorkerW » entre le fond et les icônes.
            Native.SendMessageTimeout(progman, 0x052C, new IntPtr(0xD), new IntPtr(1), 0, 1000, out res);
            Native.SendMessageTimeout(progman, 0x052C, IntPtr.Zero, IntPtr.Zero, 0, 1000, out res);

            IntPtr worker = IntPtr.Zero;
            Native.EnumWindows(delegate (IntPtr h, IntPtr l)
            {
                if (Native.FindWindowEx(h, IntPtr.Zero, "SHELLDLL_DefView", null) != IntPtr.Zero)
                    worker = Native.FindWindowEx(IntPtr.Zero, h, "WorkerW", null);
                return true;
            }, IntPtr.Zero);

            // Windows 11 24H2+ : le WorkerW est un enfant de Progman.
            if (worker == IntPtr.Zero) worker = Native.FindWindowEx(progman, IntPtr.Zero, "WorkerW", null);
            return worker;
        }

        void AttachAll()
        {
            workerW = FindWorkerW();
            if (workerW == IntPtr.Zero) { Log.Write("WorkerW introuvable : fond animé impossible à placer."); return; }
            foreach (var s in surfaces)
            {
                if (s.Hwnd == IntPtr.Zero) continue;
                Native.SetParent(s.Hwnd, workerW);
                var r = s.Rect;
                Native.MapWindowPoints(IntPtr.Zero, workerW, ref r, 2);
                Native.SetWindowPos(s.Hwnd, IntPtr.Zero, r.left, r.top, s.Rect.right - s.Rect.left, s.Rect.bottom - s.Rect.top,
                    0x0010 /*NOACTIVATE*/ | 0x0004 /*NOZORDER*/ | 0x0040 /*SHOWWINDOW*/);
            }
        }

        // ================================================================== Fermeture

        void CloseSurfaces()
        {
#if WINRT
            if (modern != null) modern.ClearWindows();
#endif
            if (web != null) WebDetach();
            foreach (var s in surfaces) { try { s.Win.Close(); } catch { } }
            surfaces.Clear();
            if (scene != null) scene.ReleaseViews();
        }

        public void Close(bool redrawDesktop)
        {
            if (watchdog != null) { watchdog.Stop(); watchdog = null; }
            if (modernHealth != null) { modernHealth.Stop(); modernHealth = null; }
            if (restTimer != null) { restTimer.Stop(); restTimer = null; }
            DropOld();
            if (mf != null) { try { mf.Dispose(); } catch { } mf = null; }
#if WINRT
            if (modern != null) { try { modern.Dispose(); } catch { } modern = null; }
#endif
            modernOpened = false; modernStall = 0; modernFailures = 0;
            if (gifTimer != null) { gifTimer.Stop(); gifTimer = null; }
            if (sceneTimer != null) { sceneTimer.Stop(); sceneTimer = null; }
            if (timerBoost) { timeEndPeriod(1); timerBoost = false; }
            if (health != null) { health.Stop(); health = null; }
            if (swapTimer != null) { swapTimer.Stop(); swapTimer = null; }
            for (int i = 0; i < 2; i++) { if (players[i] != null) { try { players[i].Stop(); players[i].Close(); } catch { } players[i] = null; } draws[i] = null; }
            videoGroup = null; everOpened = false; snapshotDone = false; swapping = false; failures = 0; active = 0;
            if (toast != null) { toast.Close(); toast = null; }
            CloseSurfaces();
            videoBrush = null; gifFrames = null; gifDelays = null; picture = null;
            if (scene != null) { scene.Dispose(); scene = null; }
            if (web != null) { WebDispose(); web = null; }
            gifIndex = 0;
            bool wasActive = IsActive;
            asleep = false; asleepPath = null;
            kind = Kind.None;
            if (redrawDesktop && wasActive) SetWindowsWallpaper(GetWindowsWallpaper()); // efface les restes de l'animation
        }

        // ================================================================== Fond d'écran Windows « fixe »

        public static string GetWindowsWallpaper()
        {
            var sb = new StringBuilder(1024);
            return Native.SystemParametersInfo(SPI_GETDESKWALLPAPER, (uint)sb.Capacity, sb, 0) ? sb.ToString() : null;
        }

        public static void SetWindowsWallpaper(string file)
        {
            if (file == null) return;
            Native.SystemParametersInfo(SPI_SETDESKWALLPAPER, 0, file, 0x01 | 0x02 /*UPDATEINIFILE | SENDCHANGE*/);
        }

        /// <summary>Copie utilisable depuis un autre fil : une image sortie d'un décodeur y reste liée, même « gelée ».</summary>
        public static BitmapSource Detached(BitmapSource bmp)
        {
            var copy = new WriteableBitmap(bmp);
            copy.Freeze();
            return copy;
        }

        public static string SaveSnapshot(BitmapSource bmp)
        {
            string file = Path.Combine(GaletConfig.Folder, "fond-anime-image.png");
            // Écrite à côté puis mise en place d'un coup : personne ne lit jamais une image à moitié faite.
            string temp = file + ".tmp";
            using (var fs = File.Create(temp))
            {
                var enc = new PngBitmapEncoder(); // PNG : sans perte
                enc.Frames.Add(BitmapFrame.Create(bmp));
                enc.Save(fs);
            }
            for (int i = 0; ; i++)
            {
                try
                {
                    if (File.Exists(file)) File.Replace(temp, file, null); else File.Move(temp, file);
                    return file;
                }
                catch (IOException) { if (i == 4) throw; System.Threading.Thread.Sleep(60); }
            }
        }
    }
}
