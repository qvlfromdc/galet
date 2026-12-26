using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace Galet
{
    /// <summary>
    /// Musique / vidéo en cours, quelle que soit la plateforme :
    ///  1. les applis branchées sur les contrôles média de Windows (Spotify, Apple Music, Deezer, Tidal, Amazon Music,
    ///     navigateurs : YouTube, YouTube Music, SoundCloud…, Lecteur multimédia, MusicBee…) — on prend celle qui joue ;
    ///  2. iTunes, piloté directement ;
    ///  3. les lecteurs classiques (VLC, foobar2000, Winamp, AIMP, MediaMonkey…) : titre lu dans leur fenêtre,
    ///     commandes envoyées par les touches multimédia.
    /// Partagé par le dock et la barre du haut.
    /// </summary>
    static class NowPlaying
    {
        public static bool Available { get; private set; }
        public static bool IsPlaying { get; private set; }
        public static string Title { get; private set; }
        public static string Artist { get; private set; }
        public static string App { get; private set; }
        public static ImageSource Cover { get; private set; }
        /// <summary>Durée du morceau en secondes (0 : inconnue) et endroit où l'on en est.</summary>
        public static double Length { get { return source == Source.Windows ? clock.Length : 0; } }
        public static double Position { get { return clock.Now(DateTime.UtcNow); } }
        static readonly TrackClock clock = new TrackClock();
        /// <summary>Le lecteur accepte-t-il qu'on se déplace dans le morceau ?</summary>
        public static bool CanSeek { get; private set; }

        /// <summary>Déclenché (sur le fil de l'interface) quand le titre, l'état ou la pochette change.</summary>
        public static event Action Changed;

        enum Source { None, Windows, ITunes, Window }
        static Source source = Source.None;

        static DispatcherTimer timer;
        static bool busy;
        static string lastKey = "";

        public static void Start()
        {
            if (timer != null) return;
            timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
            timer.Tick += delegate { Poll(); };
            timer.Start();
            Poll();
        }

        // ================================================================== Interrogation

        static async void Poll()
        {
            if (busy) return;
            busy = true;
            try
            {
#if WINRT
                try { if (await PollWindows()) return; }
                catch (Exception ex)
                {
                    // Lecteur fermé à cet instant, ou qui ne répond plus : on repart d'une liste neuve au prochain passage.
                    manager = null; chosen = null;
                    if ((DateTime.UtcNow - complained).TotalMinutes > 5) { complained = DateTime.UtcNow; Log.Write("Contrôles média de Windows : " + ex.Message); }
                    if (++failures < 3) return;
                }
#endif
                if (await PollITunes()) return;
                if (PollWindowTitles()) return;
                Set(Source.None, false, false, null, null, null, null, "");
            }
            catch (Exception ex) { Log.Write("Musique en cours : " + ex.Message); }
            finally { busy = false; }
        }

#if WINRT
        static Windows.Media.Control.GlobalSystemMediaTransportControlsSessionManager manager;
        static Windows.Media.Control.GlobalSystemMediaTransportControlsSession chosen;
        static int coverTries, failures; static long coverPrint; static DateTime complained;

        /// <summary>Windows ne répond parfois jamais à ces demandes : sans limite de temps, la musique resterait figée pour toujours.</summary>
        static async System.Threading.Tasks.Task<T> InTime<T>(System.Threading.Tasks.Task<T> work)
        {
            if (await System.Threading.Tasks.Task.WhenAny(work, System.Threading.Tasks.Task.Delay(3000)) != work)
            {
                var ignored = work.ContinueWith(t => { var e = t.Exception; }, System.Threading.Tasks.TaskContinuationOptions.OnlyOnFaulted);
                throw new TimeoutException("pas de réponse");
            }
            return await work;
        }

        static async System.Threading.Tasks.Task<byte[]> ReadAll(Windows.Storage.Streams.IRandomAccessStreamReference from)
        {
            using (var stream = await from.OpenReadAsync())
            using (var net = System.IO.WindowsRuntimeStreamExtensions.AsStreamForRead(stream))
            using (var ms = new MemoryStream()) { await net.CopyToAsync(ms); return ms.ToArray(); }
        }

        static long Print(byte[] b) { long h = 17 + b.Length; foreach (byte x in b) h = unchecked(h * 31 + x); return h == 0 ? 1 : h; }

        /// <summary>Contrôles média de Windows : on choisit la session qui joue (sinon la session « courante »).</summary>
        static async System.Threading.Tasks.Task<bool> PollWindows()
        {
            if (manager == null) manager = await InTime(System.WindowsRuntimeSystemExtensions.AsTask(Windows.Media.Control.GlobalSystemMediaTransportControlsSessionManager.RequestAsync()));
            var sessions = manager.GetSessions().ToList();
            if (sessions.Count == 0) { chosen = null; return false; }

            var playingStatus = Windows.Media.Control.GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing;
            Windows.Media.Control.GlobalSystemMediaTransportControlsSession s =
                sessions.FirstOrDefault(x => { var i = x.GetPlaybackInfo(); return i != null && i.PlaybackStatus == playingStatus; });
            // Rien ne joue : on garde la dernière choisie si elle existe encore, sinon la session courante.
            if (s == null && chosen != null && sessions.Any(x => x.SourceAppUserModelId == chosen.SourceAppUserModelId))
                s = sessions.First(x => x.SourceAppUserModelId == chosen.SourceAppUserModelId);
            if (s == null) s = manager.GetCurrentSession() ?? sessions[0];
            chosen = s;

            var info = s.GetPlaybackInfo();
            bool playing = info != null && info.PlaybackStatus == playingStatus;
            var props = await InTime(System.WindowsRuntimeSystemExtensions.AsTask(s.TryGetMediaPropertiesAsync()));
            string title = props != null ? props.Title : null;
            if (string.IsNullOrEmpty(title)) return false;
            string artist = props.Artist;
            if (string.IsNullOrEmpty(artist)) artist = props.AlbumArtist;
            string app = FriendlyApp(s.SourceAppUserModelId);

            string key = "w|" + app + "|" + title + "|" + artist;
            ImageSource cover = Cover;
            if (key != lastKey) { coverTries = 0; coverPrint = 0; cover = null; }
            // Le lecteur donne souvent la pochette un peu après le titre (ou encore celle d'avant) : on la relit pendant quelques secondes.
            if (coverTries < 6)
            {
                coverTries++;
                try
                {
                    if (props.Thumbnail != null)
                    {
                        byte[] raw = await InTime(ReadAll(props.Thumbnail));
                        long print = Print(raw);
                        if (raw.Length > 0 && print != coverPrint)
                        {
                            var img = LoadImage(new MemoryStream(raw));
                            cover = app == "Spotify" ? TrackClock.Trim(img) : img;
                            coverPrint = print;
                        }
                    }
                }
                catch { }
                if (cover == null) cover = AppIcon(s.SourceAppUserModelId);
            }
            try
            {
                var line = s.GetTimelineProperties();
                CanSeek = info != null && info.Controls != null && info.Controls.IsPlaybackPositionEnabled;
                clock.Read(key, playing, line == null ? 0 : (line.Position - line.StartTime).TotalSeconds, line == null ? DateTime.UtcNow : line.LastUpdatedTime.UtcDateTime,
                    line == null ? 0 : (line.EndTime - line.StartTime).TotalSeconds, DateTime.UtcNow);
            }
            catch { clock.Read(key, playing, 0, DateTime.UtcNow, 0, DateTime.UtcNow); }
            failures = 0;
            Set(Source.Windows, true, playing, title, artist, app, cover, key);
            return true;
        }
#endif

        // ------------------------------------------------------------------ iTunes

        [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential, CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
        struct ProcEntry
        {
            public int Size, Usage, Pid; public IntPtr Heap; public int Module, Threads, Parent, Priority, Flags;
            [System.Runtime.InteropServices.MarshalAs(System.Runtime.InteropServices.UnmanagedType.ByValTStr, SizeConst = 260)] public string Exe;
        }
        [System.Runtime.InteropServices.DllImport("kernel32.dll")] static extern IntPtr CreateToolhelp32Snapshot(uint flags, uint pid);
        [System.Runtime.InteropServices.DllImport("kernel32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode, EntryPoint = "Process32FirstW")] static extern bool Process32First(IntPtr h, ref ProcEntry e);
        [System.Runtime.InteropServices.DllImport("kernel32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode, EntryPoint = "Process32NextW")] static extern bool Process32Next(IntPtr h, ref ProcEntry e);

        static readonly HashSet<string> running = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        static DateTime runningAt;

        /// <summary>
        /// Ce programme est-il ouvert ? La liste est relue toutes les 4 secondes, d'un seul coup : demander à .NET chaque lecteur
        /// connu, chaque seconde, prenait à lui seul plus de processeur que tout le reste du dock.
        /// </summary>
        public static bool IsRunning(string name)
        {
            if ((DateTime.UtcNow - runningAt).TotalSeconds >= 4 || runningAt > DateTime.UtcNow)
            {
                runningAt = DateTime.UtcNow;
                running.Clear();
                IntPtr h = CreateToolhelp32Snapshot(2 /*SNAPPROCESS*/, 0);
                if (h != new IntPtr(-1))
                {
                    var e = new ProcEntry { Size = System.Runtime.InteropServices.Marshal.SizeOf(typeof(ProcEntry)) };
                    if (Process32First(h, ref e)) do running.Add(e.Exe); while (Process32Next(h, ref e));
                    Native.CloseHandle(h);
                }
            }
            return running.Contains(name + ".exe");
        }

        static dynamic itunes;

        /// <summary>iTunes (pilotage direct, uniquement s'il est déjà ouvert : on ne le lance jamais).</summary>
        static async System.Threading.Tasks.Task<bool> PollITunes()
        {
            if (!IsRunning("iTunes")) { itunes = null; return false; }
            // Hors du fil de l'interface : iTunes occupé peut mettre longtemps à répondre, la barre ne doit pas l'attendre.
            var r = await System.Threading.Tasks.Task.Run(() => ReadITunes());
            if (r == null) return false;
            Set(Source.ITunes, true, r.Playing, r.Title, r.Artist, "iTunes", r.Cover ?? IconOfProcess("iTunes"), r.Key);
            return true;
        }

        class ITunesTrack { public bool Playing; public string Title, Artist, Key; public ImageSource Cover; }

        static ITunesTrack ReadITunes()
        {
            try
            {
                if (itunes == null) itunes = Activator.CreateInstance(Type.GetTypeFromProgID("iTunes.Application"));
                dynamic track = itunes.CurrentTrack;
                if (track == null) return null;
                string title = track.Name;
                if (string.IsNullOrEmpty(title)) return null;
                string artist = track.Artist;
                bool playing = (int)itunes.PlayerState == 1;
                string key = "i|" + title + "|" + artist;
                ImageSource cover = Cover;
                if (key != lastKey)
                {
                    cover = null;
                    try
                    {
                        dynamic art = track.Artwork;
                        if (art != null && (int)art.Count > 0)
                        {
                            string file = Path.Combine(Path.GetTempPath(), "galet-itunes-pochette.jpg");
                            art.Item[1].SaveArtworkToFile(file);
                            using (var fs = File.OpenRead(file)) cover = LoadImage(fs);
                        }
                    }
                    catch { }
                }
                return new ITunesTrack { Playing = playing, Title = title, Artist = artist, Key = key, Cover = cover };
            }
            catch (Exception ex)
            {
                // iTunes occupé (fenêtre de dialogue ouverte…) : on réessaiera.
                Log.Write("iTunes : " + ex.Message);
                itunes = null;
                return null;
            }
        }

        // ------------------------------------------------------------------ Lecteurs classiques (titre de fenêtre)

        class TitlePlayer
        {
            public string Process, Name;
            public Regex Pattern;     // groupes nommés « artist » et « title »
            public string Idle;       // titre de fenêtre quand rien ne joue
        }

        static readonly TitlePlayer[] titlePlayers =
        {
            new TitlePlayer { Process = "vlc", Name = "VLC", Pattern = new Regex(@"^(?:(?<artist>.+?) - )?(?<title>.+?) - (?:Lecteur multimédia VLC|VLC media player)$"), Idle = "VLC" },
            new TitlePlayer { Process = "foobar2000", Name = "foobar2000", Pattern = new Regex(@"^(?:(?<artist>.+?) - )?(?:\[.*?\] )?(?<title>.+?)(?:\s+\[foobar2000.*\])?$"), Idle = "foobar2000" },
            new TitlePlayer { Process = "winamp", Name = "Winamp", Pattern = new Regex(@"^(?:\d+\. )?(?:(?<artist>.+?) - )?(?<title>.+?) - Winamp"), Idle = "Winamp" },
            new TitlePlayer { Process = "AIMP", Name = "AIMP", Pattern = new Regex(@"^(?:(?<artist>.+?) - )?(?<title>.+)$"), Idle = "AIMP" },
            new TitlePlayer { Process = "MediaMonkey", Name = "MediaMonkey", Pattern = new Regex(@"^(?:(?<artist>.+?) - )?(?<title>.+?)(?: - MediaMonkey.*)?$"), Idle = "MediaMonkey" },
            new TitlePlayer { Process = "MusicBee", Name = "MusicBee", Pattern = new Regex(@"^(?:(?<artist>.+?) - )?(?<title>.+?)(?: - MusicBee)?$"), Idle = "MusicBee" },
            new TitlePlayer { Process = "PotPlayerMini64", Name = "PotPlayer", Pattern = new Regex(@"^(?<title>.+?)(?: - PotPlayer)?$"), Idle = "PotPlayer" },
            new TitlePlayer { Process = "mpc-hc64", Name = "MPC-HC", Pattern = new Regex(@"^(?<title>.+)$"), Idle = "Media Player Classic" },
        };

        static bool PollWindowTitles()
        {
            foreach (var tp in titlePlayers)
            {
                if (!IsRunning(tp.Process)) continue;
                var procs = Process.GetProcessesByName(tp.Process);
                if (procs.Length == 0) continue;
                foreach (var p in procs)
                {
                    string t;
                    try { t = (p.MainWindowTitle ?? "").Trim(); } catch { continue; }
                    if (t.Length == 0 || t.StartsWith(tp.Idle, StringComparison.OrdinalIgnoreCase) || t.Equals(tp.Name, StringComparison.OrdinalIgnoreCase)) continue;
                    var m = tp.Pattern.Match(t);
                    if (!m.Success) continue;
                    string title = m.Groups["title"].Value.Trim();
                    string artist = m.Groups["artist"].Success ? m.Groups["artist"].Value.Trim() : "";
                    if (title.Length == 0) continue;
                    // Nom de fichier sans extension pour les lecteurs vidéo
                    title = Regex.Replace(title, @"\.(mp3|flac|m4a|wav|ogg|opus|aac|mp4|mkv|avi|webm)$", "", RegexOptions.IgnoreCase);
                    string key = "t|" + tp.Name + "|" + title + "|" + artist;
                    ImageSource cover = key == lastKey ? Cover : IconOfProcess(tp.Process);
                    Set(Source.Window, true, true, title, artist, tp.Name, cover, key);
                    return true;
                }
            }
            return false;
        }

        // ================================================================== Commandes

        public static void PlayPause() { Command(0); }
        public static void Next() { Command(1); }
        public static void Previous() { Command(2); }

        /// <summary>Va à cet endroit du morceau (en secondes).</summary>
        public static async void Seek(double seconds)
        {
            if (Length <= 0) return;
            seconds = Math.Max(0, Math.Min(Length - .5, seconds));
            clock.Seek(seconds, DateTime.UtcNow);
#if WINRT
            try
            {
                var s = chosen;
                if (s == null || source != Source.Windows) return;
                var line = s.GetTimelineProperties();
                await s.TryChangePlaybackPositionAsync((line.StartTime + TimeSpan.FromSeconds(seconds)).Ticks);
            }
            catch (Exception ex) { clock.Release(); Log.Write("Avance dans le morceau : " + ex.Message); }
#endif
        }

        static async void Command(int which)
        {
            try
            {
#if WINRT
                if (source == Source.Windows && chosen != null)
                {
                    if (which == 0) await chosen.TryTogglePlayPauseAsync();
                    else if (which == 1) await chosen.TrySkipNextAsync();
                    else await chosen.TrySkipPreviousAsync();
                    Poll();
                    return;
                }
#endif
                if (source == Source.ITunes && itunes != null)
                {
                    dynamic it = itunes;
                    await System.Threading.Tasks.Task.Run(() => { if (which == 0) it.PlayPause(); else if (which == 1) it.NextTrack(); else it.BackTrack(); });
                    Poll();
                    return;
                }
                // Lecteurs classiques : touches multimédia du clavier (reconnues par presque tous les lecteurs).
                byte vk = which == 0 ? (byte)0xB3 /*PLAY_PAUSE*/ : which == 1 ? (byte)0xB0 /*NEXT*/ : (byte)0xB1 /*PREV*/;
                Native.keybd_event(vk, 0, 1 /*EXTENDED*/, UIntPtr.Zero);
                Native.keybd_event(vk, 0, 1 | 2 /*KEYUP*/, UIntPtr.Zero);
                await System.Threading.Tasks.Task.Delay(300);
                Poll();
            }
            catch (Exception ex) { Log.Write("Commande média : " + ex.Message); }
        }

        // ================================================================== Outils

        static void Set(Source src, bool available, bool playing, string title, string artist, string app, ImageSource cover, string key)
        {
            bool changed = available != Available || playing != IsPlaying || title != Title || artist != Artist || key != lastKey || cover != Cover;
            source = src;
            Available = available; IsPlaying = playing; Title = title; Artist = artist; App = app; Cover = cover; lastKey = key;
            if (changed && Changed != null) Changed();
        }

        static BitmapImage LoadImage(Stream s)
        {
            var ms = new MemoryStream();
            s.CopyTo(ms);
            ms.Position = 0;
            var bi = new BitmapImage();
            bi.BeginInit();
            bi.CacheOption = BitmapCacheOption.OnLoad;
            bi.StreamSource = ms;
            bi.EndInit();
            bi.Freeze();
            return bi;
        }

        /// <summary>Icône de l'appli qui joue, quand il n'y a pas de pochette.</summary>
        static ImageSource AppIcon(string aumid)
        {
            if (string.IsNullOrEmpty(aumid)) return null;
            string name = aumid;
            int bang = name.IndexOf('!'); if (bang > 0) name = name.Substring(0, bang);
            if (name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) name = name.Substring(0, name.Length - 4);
            int us = name.IndexOf('_'); if (us > 0) name = name.Substring(0, us);   // paquets du Store : « Editeur.Appli_xxxx »
            int dot = name.LastIndexOf('.'); if (dot > 0 && dot < name.Length - 1) name = name.Substring(dot + 1);
            return IconOfProcess(name);
        }

        static ImageSource IconOfProcess(string processName)
        {
            try
            {
                foreach (var p in Process.GetProcessesByName(processName))
                {
                    string path = WindowTracker.ProcessPath((uint)p.Id);
                    if (!string.IsNullOrEmpty(path)) return IconHelper.FromPath(path);
                }
            }
            catch { }
            return null;
        }

        static string FriendlyApp(string aumid)
        {
            if (string.IsNullOrEmpty(aumid)) return "";
            string a = aumid.ToLowerInvariant();
            var known = new[]
            {
                new[] { "spotify", "Spotify" }, new[] { "applemusic", "Apple Music" }, new[] { "itunes", "iTunes" },
                new[] { "deezer", "Deezer" }, new[] { "tidal", "TIDAL" }, new[] { "amazon", "Amazon Music" },
                new[] { "soundcloud", "SoundCloud" }, new[] { "youtube", "YouTube" }, new[] { "musicbee", "MusicBee" },
                new[] { "foobar", "foobar2000" }, new[] { "vlc", "VLC" }, new[] { "aimp", "AIMP" }, new[] { "winamp", "Winamp" },
                new[] { "zunemusic", "Lecteur multimédia" }, new[] { "zunevideo", "Films et TV" }, new[] { "media", "Lecteur multimédia" },
                new[] { "discord", "Discord" }, new[] { "opera", "Opera" }, new[] { "chrome", "Chrome" }, new[] { "msedge", "Edge" },
                new[] { "firefox", "Firefox" }, new[] { "brave", "Brave" }, new[] { "vivaldi", "Vivaldi" }, new[] { "plex", "Plex" },
                new[] { "netflix", "Netflix" }, new[] { "twitch", "Twitch" },
            };
            foreach (var k in known) if (a.Contains(k[0])) return k[1];
            string n = aumid;
            int bang = n.IndexOf('!'); if (bang > 0) n = n.Substring(0, bang);
            if (n.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) n = n.Substring(0, n.Length - 4);
            return n;
        }
    }
}
