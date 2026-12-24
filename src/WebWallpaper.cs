using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Microsoft.Web.WebView2.Core;

namespace Galet
{
    /// <summary>
    /// Fond « web » de Wallpaper Engine : une page HTML animée (canvas, WebGL…) affichée derrière les icônes par
    /// WebView2, le moteur d'Edge installé avec Windows. La page est dépaquetée dans le dossier de Galet et servie
    /// depuis une adresse locale ; elle n'a pas accès à Internet, ne peut ouvrir ni fenêtre ni téléchargement, et le
    /// son est coupé. La souris au-dessus du bureau lui est transmise (rides sur l'eau, clics).
    /// </summary>
    sealed class WebWallpaper : IDisposable
    {
        const string Host = "fond.galet";

        sealed class View
        {
            public IntPtr Hwnd;
            public Native.RECT Rect;
            public CoreWebView2Controller Controller;
            public bool Cropped, Rest;
            public int OffX, OffY; // la page dépasse de l'écran quand elle est recadrée
        }

        /// <summary>Cadrage choisi pour un écran (null : la page s'adapte toute seule à la forme de l'écran).</summary>
        public Func<Native.RECT, WallCrop> CropFor;

        readonly string folder, page, properties;
        /// <summary>Scène (scene.pkg) affichée par le lecteur intégré de Galet, et non par une page de l'auteur.</summary>
        bool scenePage;
        /// <summary>Le lecteur de scènes n'a pas pu démarrer sur ce PC : l'affichage simplifié prend le relais.</summary>
        public event Action<string> SceneFailed;
        readonly List<View> views = new List<View>();
        Task<CoreWebView2Environment> environment;
        DispatcherTimer mouse, live;
        bool measuring;
        bool disposed, snapshotAsked, failed, wasDown;
        int lastX = int.MinValue, lastY = int.MinValue;
        int generation;

        /// <summary>Image fixe de la page (fond Windows de secours et verre du dock).</summary>
        public event Action<BitmapSource> Snapshot;
        public event Action<string> Failed;

        WebWallpaper(string folder, string page, string properties)
        {
            this.folder = folder; this.page = page; this.properties = properties;
        }

        public static WebWallpaper Load(string zipFile, ScenePackage info)
        {
            string dir = Extract(zipFile, info.WebRoot);
            if (!File.Exists(Path.Combine(dir, info.WebFile.Replace('/', '\\')))) throw new InvalidDataException("Page du fond web introuvable (" + info.WebFile + ").");
            return new WebWallpaper(dir, info.WebFile, new JavaScriptSerializer { MaxJsonLength = int.MaxValue }.Serialize(info.RawProperties));
        }

        /// <summary>Scène de Wallpaper Engine : le paquet est posé à côté du lecteur de Galet (src\\scene), qui la dessine avec la carte graphique.</summary>
        public static WebWallpaper LoadScene(string file)
        {
            string dir = Prepare(file, "scene", delegate (string d) { ScenePackage.CopyScene(file, d); });
            // Le lecteur est réécrit à chaque fois : une mise à jour de Galet profite aux fonds déjà préparés.
            foreach (var n in new[] { "index.html", "glsl.js", "player.js" })
                using (var src = typeof(WebWallpaper).Assembly.GetManifestResourceStream("scene/" + n))
                using (var dst = File.Create(Path.Combine(dir, n))) src.CopyTo(dst);
            return new WebWallpaper(dir, "index.html", "{}") { scenePage = true };
        }

        // ================================================================== Dépaquetage

        /// <summary>Copie la page du zip dans « web\clé » (une fois par fichier). Rien ne sort de ce dossier.</summary>
        static string Extract(string zipFile, string root)
        {
            return Prepare(zipFile, "fr1", delegate (string dir) { Unzip(zipFile, root, dir); });
        }

        static string Prepare(string zipFile, string version, Action<string> fill)
        {
            var fi = new FileInfo(zipFile);
            string key;
            using (var md5 = MD5.Create())
                key = BitConverter.ToString(md5.ComputeHash(Encoding.UTF8.GetBytes(zipFile.ToLowerInvariant() + "|" + fi.Length + "|" + fi.LastWriteTimeUtc.Ticks + "|" + version)), 0, 8).Replace("-", "");
            string home = Path.Combine(GaletConfig.Folder, "web");
            string dir = Path.Combine(home, key), done = Path.Combine(dir, ".complet");
            if (File.Exists(done)) return dir;

            // Un seul fond web dépaqueté à la fois : les anciens dossiers sont supprimés.
            try
            {
                if (Directory.Exists(home))
                    foreach (var old in Directory.GetDirectories(home))
                        if (!string.Equals(Path.GetFileName(old), "profil", StringComparison.OrdinalIgnoreCase)) Directory.Delete(old, true);
            }
            catch { }
            if (Directory.Exists(dir)) Directory.Delete(dir, true);
            Directory.CreateDirectory(dir);
            fill(dir);
            File.WriteAllText(done, "");
            return dir;
        }

        static void Unzip(string zipFile, string root, string dir)
        {
            string full = Path.GetFullPath(dir) + "\\";
            long total = 0;
            int count = 0;
            using (var zip = new ZipArchive(File.OpenRead(zipFile), ZipArchiveMode.Read))
                foreach (var e in zip.Entries)
                {
                    string name = e.FullName.Replace('\\', '/');
                    if (!name.StartsWith(root, StringComparison.OrdinalIgnoreCase)) continue;
                    string rel = name.Substring(root.Length);
                    if (rel.Length == 0 || rel.EndsWith("/")) continue;
                    total += e.Length;
                    if (++count > 20000 || total > 1500L * 1024 * 1024) throw new InvalidDataException("Fond web trop volumineux.");
                    string target;
                    try { target = Path.GetFullPath(Path.Combine(dir, rel.Replace('/', '\\'))); }
                    catch { continue; }
                    if (!target.StartsWith(full, StringComparison.OrdinalIgnoreCase)) continue; // chemin qui tente de sortir du dossier
                    Directory.CreateDirectory(Path.GetDirectoryName(target));
                    using (var src = e.Open())
                    using (var dst = File.Create(target)) src.CopyTo(dst);
                }
            try { WebFrench.Translate(dir); } catch (Exception ex) { Log.Write("Traduction du fond web : " + ex.Message); }
        }

        // ================================================================== Affichage

        Task<CoreWebView2Environment> Environment()
        {
            if (environment == null)
            {
                // Le fond est derrière toutes les fenêtres : sans ces options, le moteur le croirait caché et le mettrait en pause.
                // Aucune adresse Internet ne peut être résolue (seule l'adresse locale de la page existe).
                var options = new CoreWebView2EnvironmentOptions(
                    "--disable-features=CalculateNativeWinOcclusion --disable-backgrounding-occluded-windows --disable-renderer-backgrounding " +
                    "--autoplay-policy=no-user-gesture-required --host-resolver-rules=\"MAP * ~NOTFOUND, EXCLUDE " + Host + "\"");
                environment = CoreWebView2Environment.CreateAsync(null, Path.Combine(GaletConfig.Folder, "web", "profil"), options);
            }
            return environment;
        }

        /// <summary>Pose la page dans une fenêtre du fond (une par écran).</summary>
        public async void Attach(IntPtr hwnd, Native.RECT rect)
        {
            int mine = generation;
            try
            {
                // WebView2 exige que toute la suite reste sur ce fil : au tout début du démarrage de Galet,
                // rien ne le garantit encore, on l'impose donc ici.
                if (System.Threading.SynchronizationContext.Current == null)
                    System.Threading.SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(Dispatcher.CurrentDispatcher));
                var env = await Environment();
                if (disposed || mine != generation) return;
                var controller = await env.CreateCoreWebView2ControllerAsync(hwnd);
                if (disposed || mine != generation || !Native.IsWindow(hwnd)) { controller.Close(); return; }
                var view = new View { Hwnd = hwnd, Rect = rect, Controller = controller };
                views.Add(view);

                controller.DefaultBackgroundColor = System.Drawing.Color.Black;
                PlaceView(view);
                controller.IsVisible = true;

                var web = controller.CoreWebView2;
                var s = web.Settings;
                s.AreDefaultContextMenusEnabled = false;
                s.AreDevToolsEnabled = false;
                s.IsStatusBarEnabled = false;
                s.IsZoomControlEnabled = false;
                s.AreBrowserAcceleratorKeysEnabled = false;
                s.IsPasswordAutosaveEnabled = false;
                s.IsGeneralAutofillEnabled = false;
                web.IsMuted = true;

                web.SetVirtualHostNameToFolderMapping(Host, folder, CoreWebView2HostResourceAccessKind.Allow);
                web.AddWebResourceRequestedFilter("*", CoreWebView2WebResourceContext.All);
                web.WebResourceRequested += delegate (object o, CoreWebView2WebResourceRequestedEventArgs a)
                {
                    if (WebLive.Handles(a.Request.Uri)) { AnswerWeather(env, a); return; }
                    if (!IsLocal(a.Request.Uri)) a.Response = env.CreateWebResourceResponse(null, 403, "Bloque", "");
                };
                web.NavigationStarting += delegate (object o, CoreWebView2NavigationStartingEventArgs a) { if (!IsLocal(a.Uri)) a.Cancel = true; };
                web.NewWindowRequested += delegate (object o, CoreWebView2NewWindowRequestedEventArgs a) { a.Handled = true; };
                web.PermissionRequested += delegate (object o, CoreWebView2PermissionRequestedEventArgs a) { a.State = CoreWebView2PermissionState.Deny; };
                web.DownloadStarting += delegate (object o, CoreWebView2DownloadStartingEventArgs a) { a.Cancel = true; };
                web.NavigationCompleted += delegate (object o, CoreWebView2NavigationCompletedEventArgs a)
                {
                    view.Rest = false; // page neuve : elle tourne, le prochain contrôle la remettra au repos si besoin
                    if (!a.IsSuccess) { Fail("la page ne s'est pas chargée (" + a.WebErrorStatus + ")"); return; }
                    if (scenePage) { WaitScene(view); return; }
                    // Réglages par défaut de l'auteur, transmis comme le fait Wallpaper Engine.
                    web.ExecuteScriptAsync("(function(p){try{var l=window.wallpaperPropertyListener;if(l&&l.applyUserProperties)l.applyUserProperties(p);}catch(e){}})(" + properties + ");");
                    if (!snapshotAsked) { snapshotAsked = true; TakeSnapshot(web); }
                };
                web.ProcessFailed += delegate
                {
                    // Le moteur a planté (pilote graphique, veille…) : on recharge la page.
                    Log.Write("Fond web : moteur interrompu, rechargement.");
                    try { web.Reload(); } catch { }
                };
                await web.AddScriptToExecuteOnDocumentCreatedAsync(RestScript);
                if (disposed || mine != generation) return;
                string start = WebLive.StartScript();
                if (start.Length > 0) await web.AddScriptToExecuteOnDocumentCreatedAsync(start);
                if (disposed || mine != generation) return;
                web.Navigate("https://" + Host + "/" + Uri.EscapeUriString(page));
                StartMouse();
                StartLive();
            }
            catch (Exception ex) { Fail(ex is WebView2RuntimeNotFoundException ? "le composant WebView2 d'Edge n'est pas installé sur ce PC" : ex.Message); }
        }

        /// <summary>Au repos, la page garde sa dernière image : plus de dessin ni de vidéo tant que l'écran est caché.</summary>
        const string RestScript = "(function(){var next=window.requestAnimationFrame.bind(window),held=[],on=false;" +
            "window.requestAnimationFrame=function(f){if(on){held.push(f);return 0;}return next(f);};" +
            "window.galetRest=function(r){if(r===on)return;on=r;" +
            "document.querySelectorAll('video').forEach(function(v){if(r){if(!v.paused){v.galetHeld=true;v.pause();}}else if(v.galetHeld){v.galetHeld=false;v.play();}});" +
            "if(window.galetRested)window.galetRested(r);" +
            "if(!r){var h=held;held=[];h.forEach(function(f){next(f);});}};})();";

        public void Rest(Func<Native.RECT, bool> hidden)
        {
            foreach (var v in views)
            {
                bool rest = hidden(v.Rect);
                if (rest == v.Rest) continue;
                v.Rest = rest;
                try { var ignored = v.Controller.CoreWebView2.ExecuteScriptAsync("window.galetRest&&window.galetRest(" + (rest ? "true" : "false") + ")"); } catch { }
            }
        }

        bool AllResting { get { foreach (var v in views) if (!v.Rest) return false; return true; } }

        public void PlaceAll() { foreach (var v in views) PlaceView(v); }

        /// <summary>
        /// Sans cadrage, la page a exactement la taille de l'écran et s'y adapte. Avec un cadrage, elle est mise en page comme
        /// sur l'écran principal (même forme, même disposition), agrandie, et l'écran n'en montre que la partie choisie.
        /// </summary>
        void PlaceView(View v)
        {
            try
            {
                int w = v.Rect.right - v.Rect.left, h = v.Rect.bottom - v.Rect.top;
                var crop = CropFor != null ? CropFor(v.Rect) : null;
                if (scenePage)
                {
                    // La scène occupe tout l'écran et se cadre elle-même : netteté maximale, souris au bon endroit.
                    v.Controller.Bounds = new System.Drawing.Rectangle(0, 0, w, h);
                    var ignored = v.Controller.CoreWebView2.ExecuteScriptAsync("window.galetPlace&&window.galetPlace(" + (crop == null ? "null" :
                        string.Format(CultureInfo.InvariantCulture, "{{x:{0:0.####},y:{1:0.####},z:{2:0.####}}}", crop.X, crop.Y, crop.Zoom)) + ")");
                    return;
                }
                var monitors = Monitors.All();
                if (crop == null || monitors.Count == 0)
                {
                    if (v.Cropped)
                    {
                        v.Cropped = false;
                        v.Controller.RasterizationScale = Monitors.Scale(v.Rect);
                        v.Controller.ShouldDetectMonitorScaleChanges = true;
                    }
                    v.OffX = v.OffY = 0;
                    v.Controller.Bounds = new System.Drawing.Rectangle(0, 0, w, h);
                    return;
                }
                var main = monitors[0];
                double mw = main.right - main.left, mh = main.bottom - main.top;
                var r = WallCrop.Place(crop, mw / mh, w, h);
                v.OffX = (int)Math.Round(-r.X); v.OffY = (int)Math.Round(-r.Y);
                v.Cropped = true;
                v.Controller.ShouldDetectMonitorScaleChanges = false;
                v.Controller.RasterizationScale = r.Width / (mw / Monitors.Scale(main));
                v.Controller.Bounds = new System.Drawing.Rectangle(-v.OffX, -v.OffY, (int)Math.Ceiling(r.Width), (int)Math.Ceiling(r.Height));
            }
            catch (Exception ex) { Log.Write("Cadrage du fond web : " + ex.Message); }
        }

        /// <summary>La météo demandée par la page est cherchée par Galet : la page elle-même n'atteint jamais Internet.</summary>
        static async void AnswerWeather(CoreWebView2Environment env, CoreWebView2WebResourceRequestedEventArgs a)
        {
            CoreWebView2Deferral wait = null;
            try
            {
                wait = a.GetDeferral();
                string body = await WebLive.Answer(a.Request.Uri);
                a.Response = body == null
                    ? env.CreateWebResourceResponse(null, 503, "Indisponible", "Access-Control-Allow-Origin: *")
                    : env.CreateWebResourceResponse(new MemoryStream(Encoding.UTF8.GetBytes(body)), 200, "OK", "Content-Type: application/json\r\nAccess-Control-Allow-Origin: *");
            }
            catch (Exception ex) { Log.Write("Météo du fond web : " + ex.Message); }
            finally { try { if (wait != null) wait.Complete(); } catch { } }
        }

        /// <summary>Toutes les 2 s, processeur, carte graphique, mémoire et morceau en cours sont donnés aux pages qui les affichent.</summary>
        void StartLive()
        {
            if (live != null) return;
            live = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromSeconds(2) };
            live.Tick += async delegate
            {
                if (measuring || disposed || views.Count == 0 || AllResting) return;
                measuring = true;
                try
                {
                    string can = await views[0].Controller.CoreWebView2.ExecuteScriptAsync("!!window.livelySystemInformation");
                    if (can != "true") return;
                    string measures = await Task.Run(new Func<string>(WebLive.Measure));
                    if (disposed) return;
                    bool song = NowPlaying.Available && NowPlaying.IsPlaying;
                    string push = WebLive.Push(measures, song ? NowPlaying.Title : null, song ? NowPlaying.Artist : null);
                    foreach (var v in views.ToArray()) { var ignored = v.Controller.CoreWebView2.ExecuteScriptAsync(push); }
                }
                catch { }
                finally { measuring = false; }
            };
            live.Start();
        }

        static bool IsLocal(string uri)
        {
            Uri u;
            if (!Uri.TryCreate(uri, UriKind.Absolute, out u)) return false;
            return u.Scheme == "data" || u.Scheme == "blob" || u.Scheme == "about" ||
                   u.Scheme == "https" && string.Equals(u.Host, Host, StringComparison.OrdinalIgnoreCase);
        }

        void Fail(string message)
        {
            Log.Write("Fond web : " + message);
            if (failed || disposed) return;
            failed = true;
            if (Failed != null) Failed("Impossible d'afficher ce fond web : " + message + ".");
        }

        /// <summary>Attend que la scène soit prête, puis prend l'image fixe ; en cas d'échec, l'affichage simplifié est demandé.</summary>
        async void WaitScene(View view)
        {
            try
            {
                var web = view.Controller.CoreWebView2;
                PlaceView(view);
                string state = "false";
                for (int i = 0; i < 240 && !disposed && views.Contains(view) && state != "true"; i++)
                {
                    await Task.Delay(250);
                    if (disposed || !views.Contains(view)) return;
                    state = await web.ExecuteScriptAsync("window.galetReady===true");
                }
                if (disposed || !views.Contains(view)) return;
                string error = state == "true" ? await web.ExecuteScriptAsync("window.galetError||''") : "\"délai dépassé\"";
                if (error != "\"\"" && error != "null")
                {
                    Log.Write("Scène : " + error);
                    if (!failed) { failed = true; if (SceneFailed != null) SceneFailed(error.Trim('"')); }
                    return;
                }
                if (snapshotAsked) return;
                snapshotAsked = true;
                string notes = await web.ExecuteScriptAsync("window.galetNotes.join(' | ')");
                if (notes != "\"\"" && notes != "null") Log.Write("Scène, éléments ignorés : " + notes);
                TakeSnapshot(web);
            }
            catch (Exception ex) { if (!disposed) Log.Write("Scène : " + ex.Message); }
        }

        async void TakeSnapshot(CoreWebView2 web)
        {
            try
            {
                await Task.Delay(3000); // le temps que la page dessine sa première vraie image
                if (disposed) return;
                using (var ms = new MemoryStream())
                {
                    await web.CapturePreviewAsync(CoreWebView2CapturePreviewImageFormat.Png, ms);
                    if (disposed) return;
                    ms.Position = 0;
                    var frame = BitmapDecoder.Create(ms, BitmapCreateOptions.None, BitmapCacheOption.OnLoad).Frames[0];
                    frame.Freeze();
                    if (Snapshot != null) Snapshot(frame);
                }
            }
            catch (Exception ex) { Log.Write("Image fixe du fond web : " + ex.Message); }
        }

        /// <summary>Les fenêtres vont être fermées (changement d'écrans) : les pages sont retirées, le moteur reste prêt.</summary>
        public void DetachAll()
        {
            generation++;
            foreach (var v in views) { try { v.Controller.Close(); } catch { } }
            views.Clear();
        }

        // ================================================================== Souris

        [StructLayout(LayoutKind.Sequential)] struct POINT { public int X, Y; }
        [DllImport("user32.dll")] static extern bool GetCursorPos(out POINT p);
        [DllImport("user32.dll")] static extern IntPtr WindowFromPoint(POINT p);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int GetClassName(IntPtr h, StringBuilder text, int max);
        [DllImport("user32.dll")] static extern short GetAsyncKeyState(int key);

        /// <summary>
        /// Une fenêtre derrière les icônes ne reçoit pas la souris : 30 fois par seconde, si le pointeur est au-dessus
        /// du bureau (et de rien d'autre), sa position et le clic gauche sont transmis à la page.
        /// </summary>
        int still;

        void StartMouse()
        {
            if (mouse != null) return;
            mouse = new DispatcherTimer(DispatcherPriority.Render) { Interval = TimeSpan.FromMilliseconds(7) };
            mouse.Tick += delegate
            {
                POINT p;
                if (disposed || views.Count == 0 || !GetCursorPos(out p)) return;
                bool down = (GetAsyncKeyState(1) & 0x8000) != 0;
                bool moved = p.X != lastX || p.Y != lastY;
                if (!moved && down == wasDown)
                {
                    // Souris immobile : on regarde moins souvent.
                    if (still < 150 && ++still == 150) mouse.Interval = TimeSpan.FromMilliseconds(40);
                    return;
                }
                if (still == 150) mouse.Interval = TimeSpan.FromMilliseconds(7);
                still = 0;
                lastX = p.X; lastY = p.Y;
                if (!OverDesktop(p)) { wasDown = down; return; }
                foreach (var v in views)
                {
                    if (p.X < v.Rect.left || p.X >= v.Rect.right || p.Y < v.Rect.top || p.Y >= v.Rect.bottom) continue;
                    double scale = 1;
                    try { scale = Math.Max(0.1, v.Controller.RasterizationScale); } catch { }
                    string at = "\"x\":" + ((p.X - v.Rect.left + v.OffX) / scale).ToString("0.#", CultureInfo.InvariantCulture) +
                                ",\"y\":" + ((p.Y - v.Rect.top + v.OffY) / scale).ToString("0.#", CultureInfo.InvariantCulture);
                    try
                    {
                        var web = v.Controller.CoreWebView2;
                        if (moved) web.CallDevToolsProtocolMethodAsync("Input.dispatchMouseEvent", "{\"type\":\"mouseMoved\"," + at + (down ? ",\"button\":\"left\",\"buttons\":1" : "") + "}");
                        if (down != wasDown)
                            web.CallDevToolsProtocolMethodAsync("Input.dispatchMouseEvent",
                                "{\"type\":\"" + (down ? "mousePressed" : "mouseReleased") + "\"," + at + ",\"button\":\"left\",\"buttons\":" + (down ? 1 : 0) + ",\"clickCount\":1}");
                    }
                    catch { }
                }
                wasDown = down;
            };
            mouse.Start();
        }

        static bool OverDesktop(POINT p)
        {
            IntPtr h = WindowFromPoint(p);
            if (h == IntPtr.Zero) return false;
            var sb = new StringBuilder(64);
            GetClassName(h, sb, sb.Capacity);
            string c = sb.ToString();
            return c == "SysListView32" || c == "SHELLDLL_DefView" || c == "WorkerW" || c == "Progman";
        }

        public void Dispose()
        {
            if (disposed) return;
            disposed = true;
            if (mouse != null) { mouse.Stop(); mouse = null; }
            if (live != null) { live.Stop(); live = null; }
            DetachAll();
        }
    }
}
