using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Galet
{
    enum ExploTri { Nom, Date, Taille }

    /// <summary>Un fichier ou un dossier montré par l'explorateur.</summary>
    class ExploItem
    {
        public string Path, Name, Ext;
        public bool IsDir;
        public long Size;
        public DateTime Date;
        public FileAttributes Attr;
        public bool Stamped;          // le nom n'est qu'une date : on montre la date en clair
        public ImageSource Thumb, Icon;
        public bool Asked;            // miniature déjà demandée
        public double Seconds;        // durée (vidéo, son)
        public bool Fresh = true;     // encore affiché : une miniature qui n'intéresse plus personne est sautée

        public bool IsVideo { get { return ExploData.Videos.Contains(Ext); } }
        public bool IsImage { get { return ExploData.Images.Contains(Ext); } }
        public bool IsAudio { get { return ExploData.Sons.Contains(Ext); } }
        /// <summary>Fichier laissé en ligne (OneDrive) : le lire le téléchargerait.</summary>
        public bool Online { get { return ((int)Attr & 0x401000) != 0; } }

        public string Title
        {
            get
            {
                if (Stamped) return Date.ToString("d MMMM, HH:mm", ExploData.Fr);
                if (!IsDir && (Ext == ".lnk" || Ext == ".url")) return System.IO.Path.GetFileNameWithoutExtension(Name);
                return Name;
            }
        }
        public string Duration { get { return Seconds <= 0 ? "" : ExploData.Time(Seconds); } }
    }

    /// <summary>Lecture des dossiers, noms affichés, lieux connus. Rien ici ne modifie un fichier.</summary>
    static class ExploData
    {
        public static readonly CultureInfo Fr = new CultureInfo("fr-FR");
        static HashSet<string> Set(string s) { return new HashSet<string>(s.Split(' '), StringComparer.OrdinalIgnoreCase); }
        public static readonly HashSet<string> Videos = Set(".mp4 .mov .m4v .mkv .webm .avi .wmv .mpg .mpeg .ts .flv");
        public static readonly HashSet<string> Images = Set(".jpg .jpeg .png .gif .bmp .webp .heic .tif .tiff .avif .jfif");
        public static readonly HashSet<string> Sons = Set(".mp3 .wav .flac .m4a .ogg .aac .wma .opus");
        public const string Recents = "recents:";

        public static string TestHome;                 // essais : un faux dossier personnel
        public static List<string> TestFavoris;

        [DllImport("shell32.dll")] static extern int SHGetKnownFolderPath([MarshalAs(UnmanagedType.LPStruct)] Guid id, uint flags, IntPtr token, out IntPtr path);
        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        struct SHFILEINFO { public IntPtr hIcon; public int iIcon; public uint attr; [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)] public string name; [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 80)] public string type; }
        [DllImport("shell32.dll", CharSet = CharSet.Unicode)] static extern IntPtr SHGetFileInfo(string path, uint attr, ref SHFILEINFO info, int size, uint flags);
        [DllImport("shlwapi.dll", CharSet = CharSet.Unicode)] static extern int StrCmpLogicalW(string a, string b);

        /// <summary>Même ordre que Windows : « 2 » avant « 10 ».</summary>
        public static int Compare(string a, string b) { return StrCmpLogicalW(a, b); }

        static string Known(string guid)
        {
            IntPtr p;
            if (SHGetKnownFolderPath(new Guid(guid), 0, IntPtr.Zero, out p) != 0) return null;
            try { return Marshal.PtrToStringUni(p); } finally { Marshal.FreeCoTaskMem(p); }
        }

        /// <summary>Les dossiers de la colonne de gauche : nom, chemin.</summary>
        public static List<KeyValuePair<string, string>> Places()
        {
            var l = new List<KeyValuePair<string, string>>();
            Action<string, string> add = (n, p) => { if (!string.IsNullOrEmpty(p) && Directory.Exists(p)) l.Add(new KeyValuePair<string, string>(n, p)); };
            l.Add(new KeyValuePair<string, string>("Récents", Recents));
            if (TestHome != null)
            {
                foreach (var n in new[] { "Bureau", "Téléchargements", "Documents", "Images", "Vidéos", "Musique" }) add(n, System.IO.Path.Combine(TestHome, n));
                return l;
            }
            add("Bureau", Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory));
            add("Téléchargements", Known("374DE290-123F-4565-9164-39C4925E467B"));
            add("Documents", Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments));
            add("Images", Environment.GetFolderPath(Environment.SpecialFolder.MyPictures));
            add("Vidéos", Environment.GetFolderPath(Environment.SpecialFolder.MyVideos));
            add("Musique", Environment.GetFolderPath(Environment.SpecialFolder.MyMusic));
            return l;
        }

        static List<KeyValuePair<string, string>> places;
        static bool SamePath(string a, string b) { return string.Equals((a ?? "").TrimEnd('\\'), (b ?? "").TrimEnd('\\'), StringComparison.OrdinalIgnoreCase); }
        public static bool Same(string a, string b) { return SamePath(a, b); }

        /// <summary>Nom affiché d'un dossier (« Téléchargements » plutôt que « Downloads »).</summary>
        public static string FolderName(string path)
        {
            if (path == Recents) return "Récents";
            if (places == null || TestHome != null) places = Places();
            foreach (var p in places) if (SamePath(p.Value, path)) return p.Key;
            string t = path.TrimEnd('\\');
            if (t.Length == 2 && t[1] == ':') return "Disque " + char.ToUpper(t[0]);
            return System.IO.Path.GetFileName(t);
        }

        static string LocalName(string path, string fallback)
        {
            var i = new SHFILEINFO();
            if (SHGetFileInfo(path, 0, ref i, Marshal.SizeOf(i), 0x200 /*DISPLAYNAME*/) == IntPtr.Zero || string.IsNullOrEmpty(i.name)) return fallback;
            return i.name;
        }

        public static string TypeName(string path)
        {
            var i = new SHFILEINFO();
            SHGetFileInfo(path, 0x80, ref i, Marshal.SizeOf(i), 0x400 /*TYPENAME*/ | 0x10 /*USEFILEATTRIBUTES*/);
            return i.type ?? "";
        }

        static readonly Regex stamp = new Regex(@"(20\d\d)[-_.](\d\d)[-_.](\d\d)[ _T-]+(\d\d)[-_.:h]?(\d\d)[-_.:m]?(\d\d)s?");
        static readonly Regex generic = new Regex(@"^(replay|capture d.écran|capture|screenshot|enregistrement de l.écran|enregistrement|screen recording|clip|video|vidéo|image|img|vid)?$", RegexOptions.IgnoreCase);

        /// <summary>« 2026-10-30 02-38-12.mp4 » : la date se lit dans le nom.</summary>
        public static bool Stamp(string stem, out DateTime d)
        {
            d = DateTime.MinValue;
            var m = stamp.Match(stem);
            if (!m.Success || !generic.IsMatch(stem.Remove(m.Index, m.Length).Trim(' ', '-', '_', '.'))) return false;
            return DateTime.TryParseExact(m.Groups[1].Value + m.Groups[2].Value + m.Groups[3].Value + m.Groups[4].Value + m.Groups[5].Value + m.Groups[6].Value, "yyyyMMddHHmmss", CultureInfo.InvariantCulture, DateTimeStyles.None, out d);
        }

        public static ExploItem Make(FileSystemInfo f)
        {
            var it = new ExploItem { Path = f.FullName, Name = f.Name, Attr = f.Attributes, Date = f.LastWriteTime };
            it.IsDir = (f.Attributes & FileAttributes.Directory) != 0;
            it.Ext = it.IsDir ? "" : f.Extension.ToLowerInvariant();
            if (it.IsDir)
            {
                // Lecture seule ou système : le dossier a son propre nom ou sa propre icône
                if ((f.Attributes & (FileAttributes.ReadOnly | FileAttributes.System)) != 0) it.Name = LocalName(f.FullName, f.Name);
            }
            else
            {
                it.Size = ((FileInfo)f).Length;
                DateTime d;
                if ((it.IsVideo || it.IsImage || it.IsAudio) && Stamp(System.IO.Path.GetFileNameWithoutExtension(f.Name), out d)) { it.Date = d; it.Stamped = true; }
            }
            return it;
        }

        public static ExploItem Make(string path)
        {
            return Make(Directory.Exists(path) ? (FileSystemInfo)new DirectoryInfo(path) : new FileInfo(path));
        }

        public static bool Hidden(FileSystemInfo f) { return (f.Attributes & (FileAttributes.Hidden | FileAttributes.System)) != 0; }

        /// <summary>Contenu d'un dossier, sans les fichiers cachés. Lève une exception si Windows refuse.</summary>
        public static List<ExploItem> List(string dir)
        {
            var l = new List<ExploItem>();
            foreach (var f in new DirectoryInfo(dir).EnumerateFileSystemInfos())
                try { if (!Hidden(f)) l.Add(Make(f)); } catch { } // supprimé entre-temps
            return l;
        }

        /// <summary>Les derniers fichiers ouverts, d'après Windows.</summary>
        public static List<ExploItem> ListRecents()
        {
            var l = new List<ExploItem>();
            string dir = TestHome != null ? System.IO.Path.Combine(TestHome, "Recents") : Environment.GetFolderPath(Environment.SpecialFolder.Recent);
            if (!Directory.Exists(dir)) return l;
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var f in new DirectoryInfo(dir).GetFiles("*.lnk").OrderByDescending(x => x.LastWriteTimeUtc).Take(200))
                try
                {
                    string t = LinkTarget(f.FullName);
                    if (string.IsNullOrEmpty(t) || t.StartsWith("\\\\") || !File.Exists(t) || !seen.Add(t)) continue;
                    var it = Make(new FileInfo(t));
                    it.Date = f.LastWriteTime; it.Stamped = false;
                    l.Add(it);
                    if (l.Count >= 80) break;
                }
                catch { }
            return l;
        }

        /// <summary>Cible d'un raccourci. À appeler sur un fil STA.</summary>
        public static string LinkTarget(string lnk)
        {
            object sh = null, sc = null;
            try
            {
                sh = Activator.CreateInstance(Type.GetTypeFromProgID("WScript.Shell"));
                sc = ((dynamic)sh).CreateShortcut(lnk);
                return (string)((dynamic)sc).TargetPath;
            }
            catch { return null; }
            finally { if (sc != null) Marshal.ReleaseComObject(sc); if (sh != null) Marshal.ReleaseComObject(sh); }
        }

        static System.Windows.Threading.Dispatcher shell;
        static readonly object shellLock = new object();

        /// <summary>
        /// Parle à l'accès rapide de Windows depuis un seul fil, qui ne s'arrête jamais : Windows partage ses objets entre
        /// les fils, et un fil qui se termine les emporterait en pleine lecture d'un autre.
        /// </summary>
        static void OnShell(Action a, string what)
        {
            lock (shellLock)
                if (shell == null)
                {
                    var ready = new ManualResetEvent(false);
                    var t = new Thread(delegate () { shell = System.Windows.Threading.Dispatcher.CurrentDispatcher; ready.Set(); System.Windows.Threading.Dispatcher.Run(); }) { IsBackground = true, Name = "Accès rapide" };
                    t.SetApartmentState(ApartmentState.STA);
                    t.Start();
                    ready.WaitOne();
                }
            shell.Invoke(new Action(delegate { try { a(); } catch (Exception ex) { Log.Write(what + " : " + ex.Message); } }));
        }

        /// <summary>Dossiers épinglés dans l'accès rapide de Windows.</summary>
        public static List<string> Favoris()
        {
            if (TestFavoris != null) return TestFavoris.ToList();
            var l = new List<string>();
            OnShell(delegate
            {
                dynamic sh = Activator.CreateInstance(Type.GetTypeFromProgID("Shell.Application"));
                foreach (dynamic i in sh.NameSpace("shell:::{679f85cb-0220-4080-b29b-5540cc05aab6}").Items())
                {
                    object pinned = i.ExtendedProperty("System.Home.IsPinned");
                    string p = (string)i.Path;
                    if (pinned is bool && (bool)pinned && Directory.Exists(p)) l.Add(p);
                }
            }, "Favoris de l'explorateur");
            var known = Places();
            return l.Where(p => !known.Any(k => SamePath(k.Value, p))).ToList();
        }

        /// <summary>Épingle un dossier dans l'accès rapide, ou l'en retire.</summary>
        public static void Favori(string path, bool add)
        {
            if (TestFavoris != null) { TestFavoris.RemoveAll(x => SamePath(x, path)); if (add) TestFavoris.Add(path); return; }
            OnShell(delegate
            {
                dynamic sh = Activator.CreateInstance(Type.GetTypeFromProgID("Shell.Application"));
                if (add) { sh.NameSpace(path).Self.InvokeVerb("pintohome"); return; }
                foreach (dynamic i in sh.NameSpace("shell:::{679f85cb-0220-4080-b29b-5540cc05aab6}").Items())
                    if (SamePath((string)i.Path, path)) { i.InvokeVerb("unpinfromhome"); return; }
            }, "Favori de l'explorateur");
        }

        public static string SizeText(long n)
        {
            if (n >= 1L << 40) return (n / (double)(1L << 40)).ToString("0.0", Fr) + " To";
            if (n >= 1L << 30) return (n / (double)(1L << 30)).ToString("0.0", Fr) + " Go";
            if (n >= 1L << 20) return (n / (double)(1L << 20)).ToString(n < 10L << 20 ? "0.0" : "0", Fr) + " Mo";
            if (n >= 1024) return (n / 1024.0).ToString("0", Fr) + " Ko";
            return n + " o";
        }

        public static string Time(double s)
        {
            var t = TimeSpan.FromSeconds(Math.Max(0, Math.Round(s)));
            return t.TotalHours >= 1 ? (int)t.TotalHours + ":" + t.Minutes.ToString("00") + ":" + t.Seconds.ToString("00") : t.Minutes + ":" + t.Seconds.ToString("00");
        }

        public static string Month(DateTime d)
        {
            string m = d.ToString("MMMM yyyy", Fr);
            return char.ToUpper(m[0], Fr) + m.Substring(1);
        }

        /// <summary>Texte comparable : sans accents ni majuscules.</summary>
        public static string Plain(string s)
        {
            var b = new StringBuilder(s.Length);
            foreach (char c in s.Normalize(NormalizationForm.FormD))
                if (CharUnicodeInfo.GetUnicodeCategory(c) != UnicodeCategory.NonSpacingMark) b.Append(char.ToLowerInvariant(c));
            return b.ToString();
        }

        /// <summary>Cherche un nom dans ces dossiers, le plus proche d'abord. « found » reçoit les résultats par paquets ; rend vrai si la limite est atteinte.</summary>
        public static bool Search(IEnumerable<string> roots, string query, int max, Func<bool> stop, Action<List<ExploItem>> found)
        {
            var words = Plain(query).Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);
            if (words.Length == 0) return false;
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var batch = new List<ExploItem>();
            int total = 0, last = Environment.TickCount;
            foreach (var root in roots)
            {
                var todo = new Queue<string>();
                todo.Enqueue(root);
                while (todo.Count > 0)
                {
                    if (stop()) return false;
                    string dir = todo.Dequeue();
                    if (!seen.Add(dir.TrimEnd('\\'))) continue; // déjà vu par une autre racine
                    try
                    {
                        foreach (var f in new DirectoryInfo(dir).EnumerateFileSystemInfos())
                        {
                            if (stop()) return false;
                            if (Hidden(f)) continue;
                            bool isDir = (f.Attributes & FileAttributes.Directory) != 0;
                            string n = Plain(f.Name);
                            if (words.All(w => n.Contains(w)))
                            {
                                var it = Make(f);
                                it.Stamped = false; // on cherche un nom : on montre le nom
                                batch.Add(it);
                                if (++total >= max) { found(batch); return true; }
                            }
                            if (isDir && (f.Attributes & FileAttributes.ReparsePoint) == 0 && f.Name != "node_modules") todo.Enqueue(f.FullName);
                        }
                    }
                    catch { } // dossier protégé
                    if (batch.Count > 0 && Environment.TickCount - last > 150) { found(batch); batch = new List<ExploItem>(); last = Environment.TickCount; }
                }
            }
            if (batch.Count > 0) found(batch);
            return false;
        }
    }

    /// <summary>Miniatures, icônes et durées, préparées hors du fil d'affichage : la dernière demandée passe en premier.</summary>
    static class ExploImages
    {
        [ComImport, Guid("bcc18b79-ba16-442f-80c4-8a59c30c463b"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IFactory { [PreserveSig] int GetImage(SIZE s, int flags, out IntPtr h); }
        [ComImport, Guid("7e9fb0d3-919f-4307-ab2e-9b1860310c93"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IItem2
        {
            void a1(); void a2(); void a3(); void a4(); void a5(); // IShellItem
            void b1(); void b2(); void b3(); void b4(); void b5(); void b6(); void b7(); void b8(); void b9(); void b10();
            [PreserveSig] int GetUInt32(ref KEY k, out uint v);
            [PreserveSig] int GetUInt64(ref KEY k, out ulong v);
        }
        [StructLayout(LayoutKind.Sequential, Pack = 4)] struct KEY { public Guid g; public int n; }
        [StructLayout(LayoutKind.Sequential)] struct SIZE { public int w, h; }
        [StructLayout(LayoutKind.Sequential)] struct BITMAP { public int type, w, h, stride; public short planes, bpp; public IntPtr bits; }
        [StructLayout(LayoutKind.Sequential)] struct HEAD { public int s, w, h; public short p, b; public int c, i, x, y, u, m; }
        [DllImport("shell32.dll", CharSet = CharSet.Unicode)] static extern int SHCreateItemFromParsingName(string p, IntPtr c, ref Guid g, [MarshalAs(UnmanagedType.IUnknown)] out object o);
        [DllImport("gdi32.dll")] static extern bool DeleteObject(IntPtr h);
        [DllImport("gdi32.dll")] static extern int GetObject(IntPtr h, int n, out BITMAP b);
        [DllImport("gdi32.dll")] static extern int GetDIBits(IntPtr d, IntPtr h, int a, int n, byte[] b, ref HEAD i, int u);
        [DllImport("user32.dll")] static extern IntPtr GetDC(IntPtr h);
        [DllImport("user32.dll")] static extern int ReleaseDC(IntPtr h, IntPtr d);

        /// <summary>Image de Windows pour ce chemin. flags : 4 icône seule, 8 miniature seule, 0x10 seulement si déjà prête.</summary>
        public static BitmapSource Shell(string path, int size, int flags)
        {
            object o = null; IntPtr h = IntPtr.Zero;
            try
            {
                var g = typeof(IFactory).GUID;
                if (SHCreateItemFromParsingName(path, IntPtr.Zero, ref g, out o) != 0) return null;
                if (((IFactory)o).GetImage(new SIZE { w = size, h = size }, flags, out h) != 0 || h == IntPtr.Zero) return null;
                BITMAP bm;
                if (GetObject(h, Marshal.SizeOf(typeof(BITMAP)), out bm) == 0 || bm.w <= 0 || bm.h <= 0) return null;
                var head = new HEAD { s = 40, w = bm.w, h = -bm.h, p = 1, b = 32 };
                var px = new byte[bm.w * bm.h * 4];
                var dc = GetDC(IntPtr.Zero);
                try { GetDIBits(dc, h, 0, bm.h, px, ref head, 0); } finally { ReleaseDC(IntPtr.Zero, dc); }
                bool alpha = false;
                if (bm.bpp == 32) for (int i = 3; i < px.Length; i += 4) if (px[i] != 0) { alpha = true; break; }
                var b = BitmapSource.Create(bm.w, bm.h, 96, 96, alpha ? PixelFormats.Pbgra32 : PixelFormats.Bgr32, null, px, bm.w * 4);
                b.Freeze();
                return b;
            }
            catch { return null; }
            finally { if (h != IntPtr.Zero) DeleteObject(h); if (o != null) Marshal.ReleaseComObject(o); }
        }

        static T Item2<T>(string path, Func<IItem2, T> read)
        {
            object o = null;
            try
            {
                var g = typeof(IItem2).GUID;
                if (SHCreateItemFromParsingName(path, IntPtr.Zero, ref g, out o) != 0) return default(T);
                return read((IItem2)o);
            }
            catch { return default(T); }
            finally { if (o != null) Marshal.ReleaseComObject(o); }
        }

        /// <summary>« 1920 × 1080 », ou vide.</summary>
        public static string Dimensions(ExploItem it)
        {
            if (it.Online || !it.IsVideo && !it.IsImage) return "";
            var g = new Guid(it.IsVideo ? "64440491-4C8B-11D1-8B70-080036B11A03" : "6444048F-4C8B-11D1-8B70-080036B11A03");
            return Item2(it.Path, i =>
            {
                uint w, h; var kw = new KEY { g = g, n = 3 }; var kh = new KEY { g = g, n = 4 };
                return i.GetUInt32(ref kw, out w) == 0 && i.GetUInt32(ref kh, out h) == 0 && w > 0 && h > 0 ? w + " × " + h : "";
            }) ?? "";
        }

        public static double Seconds(ExploItem it)
        {
            if (it.Online || !it.IsVideo && !it.IsAudio) return 0;
            if (it.Ext == ".mp4" || it.Ext == ".mov" || it.Ext == ".m4v" || it.Ext == ".m4a") { double s = Mp4(it.Path); if (s > 0) return s; }
            return Item2(it.Path, i =>
            {
                ulong v; var k = new KEY { g = new Guid("64440490-4C8B-11D1-8B70-080036B11A03"), n = 3 };
                return i.GetUInt64(ref k, out v) == 0 ? v / 1e7 : 0;
            });
        }

        static long U(byte[] b, int o, int n) { long v = 0; for (int i = 0; i < n; i++) v = v << 8 | b[o + i]; return v; }

        /// <summary>Contenu d'une boîte MP4 trouvée en suivant ce chemin (« moov/trak/mdia/mdhd »).</summary>
        static int Box(byte[] b, int from, int to, string path, out int end)
        {
            string want = path.Substring(0, 4);
            end = 0;
            for (int p = from; p + 8 <= to; )
            {
                long n = U(b, p, 4); int head = 8;
                if (n == 1 && p + 16 <= to) { n = U(b, p + 8, 8); head = 16; }
                if (n < head || p + n > to) return -1;
                if (Encoding.ASCII.GetString(b, p + 4, 4) == want)
                {
                    end = (int)(p + n);
                    return path.Length == 4 ? p + head : Box(b, p + head, end, path.Substring(5), out end);
                }
                p += (int)n;
            }
            return -1;
        }

        /// <summary>Durée d'un MP4, y compris ceux qu'OBS écrit par morceaux (Windows, lui, ne la connaît pas).</summary>
        internal static double Mp4(string path)
        {
            try
            {
                byte[] moov = null; long lastMoof = -1, moofSize = 0;
                using (var f = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 4096))
                {
                    long p = 0, len = f.Length; var h = new byte[16];
                    for (int guard = 0; p + 8 <= len && guard < 200000; guard++)
                    {
                        f.Position = p;
                        int got = f.Read(h, 0, 16);
                        if (got < 8) break;
                        long n = U(h, 0, 4);
                        if (n == 1 && got == 16) n = U(h, 8, 8); else if (n == 0) n = len - p;
                        if (n < 8) break;
                        string kind = Encoding.ASCII.GetString(h, 4, 4);
                        if (kind == "moov" && n < 64 << 20 && p + n <= len) { moov = new byte[n]; f.Position = p; int r = 0, k; while (r < n && (k = f.Read(moov, r, (int)n - r)) > 0) r += k; }
                        else if (kind == "moof" && p + n <= len) { lastMoof = p; moofSize = n; }
                        p += n;
                    }
                    if (moov == null) return 0;
                    int e, m = Box(moov, 0, moov.Length, "moov/mvhd", out e);
                    if (m >= 0)
                    {
                        bool v1 = moov[m] == 1;
                        long scale = U(moov, m + (v1 ? 20 : 12), 4), dur = v1 ? U(moov, m + 24, 8) : U(moov, m + 16, 4);
                        if (scale > 0 && dur > 0 && dur < uint.MaxValue) return dur / (double)scale;
                    }
                    if (lastMoof < 0 || moofSize > 64 << 20) return 0;
                    int t = Box(moov, 0, moov.Length, "moov/trak/mdia/mdhd", out e);
                    if (t < 0) return 0;
                    long ts = U(moov, t + (moov[t] == 1 ? 20 : 12), 4);
                    var moof = new byte[moofSize];
                    f.Position = lastMoof;
                    int r2 = 0, k2; while (r2 < moofSize && (k2 = f.Read(moof, r2, (int)moofSize - r2)) > 0) r2 += k2;
                    int d = Box(moof, 0, moof.Length, "moof/traf/tfdt", out e);
                    if (d < 0 || ts <= 0) return 0;
                    return (moof[d] == 1 ? U(moof, d + 4, 8) : U(moof, d + 4, 4)) / (double)ts;
                }
            }
            catch { return 0; }
        }

        // ---- icônes : une par type de fichier, sauf celles qui ont leur propre dessin
        static readonly Dictionary<string, BitmapSource> icons = new Dictionary<string, BitmapSource>(StringComparer.OrdinalIgnoreCase);
        static readonly HashSet<string> own = new HashSet<string>(".exe .lnk .ico .url .appref-ms .scr".Split(' '));
        static string IconKey(ExploItem it)
        {
            if (it.IsDir) return (it.Attr & (FileAttributes.ReadOnly | FileAttributes.System)) != 0 ? it.Path : "dossier";
            return own.Contains(it.Ext) ? it.Path : "ext" + it.Ext;
        }

        public static BitmapSource Icon(ExploItem it) { return Icon(IconKey(it), it.Path); }

        public static BitmapSource Icon(string key, string path)
        {
            BitmapSource b;
            lock (icons) if (icons.TryGetValue(key, out b)) return b;
            b = Shell(path, 96, 4);
            if (b != null) lock (icons) { if (icons.Count > 600) icons.Clear(); icons[key] = b; }
            return b;
        }

        public static ImageSource Ready(ExploItem it)
        {
            BitmapSource b;
            lock (icons) return icons.TryGetValue(IconKey(it), out b) ? b : null;
        }

        // ---- file d'attente
        class Job { public Action Work; public Func<bool> Wanted; }
        static readonly LinkedList<Job> jobs = new LinkedList<Job>();
        static int threads;

        /// <summary>À faire en arrière-plan ; « wanted » faux : plus la peine.</summary>
        public static void Do(Action work, Func<bool> wanted)
        {
            lock (jobs)
            {
                jobs.AddFirst(new Job { Work = work, Wanted = wanted });
                if (threads < 3) { threads++; var t = new Thread(Loop) { IsBackground = true, Priority = ThreadPriority.BelowNormal, Name = "Miniatures" }; t.SetApartmentState(ApartmentState.STA); t.Start(); }
                else Monitor.Pulse(jobs);
            }
        }

        static void Loop()
        {
            while (true)
            {
                Job j;
                lock (jobs)
                {
                    while (jobs.Count == 0) if (!Monitor.Wait(jobs, 20000) && jobs.Count == 0) { threads--; return; }
                    j = jobs.First.Value; jobs.RemoveFirst();
                }
                try { if (j.Wanted == null || j.Wanted()) j.Work(); } catch (Exception ex) { Log.Write("Miniature : " + ex.Message); }
            }
        }

        // ---- miniatures gardées en mémoire : les dernières vues
        static readonly Dictionary<string, LinkedListNode<KeyValuePair<string, BitmapSource>>> kept = new Dictionary<string, LinkedListNode<KeyValuePair<string, BitmapSource>>>();
        static readonly LinkedList<KeyValuePair<string, BitmapSource>> order = new LinkedList<KeyValuePair<string, BitmapSource>>();

        static string ThumbKey(ExploItem it, int size) { return it.Path + "|" + it.Size + "|" + it.Date.Ticks + "|" + size; }

        /// <summary>La miniature si elle est déjà en mémoire, sinon null (immédiat).</summary>
        public static BitmapSource Cached(ExploItem it, int size)
        {
            LinkedListNode<KeyValuePair<string, BitmapSource>> n;
            lock (order)
            {
                if (!kept.TryGetValue(ThumbKey(it, size), out n)) return null;
                order.Remove(n); order.AddFirst(n);
                return n.Value.Value;
            }
        }

        public static BitmapSource Thumb(ExploItem it, int size)
        {
            string key = ThumbKey(it, size);
            var had = Cached(it, size);
            if (had != null) return had;
            var b = Shell(it.Path, size, it.Online ? 8 | 0x10 : 8);
            if (b == null) return null;
            lock (order)
                if (!kept.ContainsKey(key))
                {
                    kept[key] = order.AddFirst(new KeyValuePair<string, BitmapSource>(key, b));
                    while (order.Count > 260) { kept.Remove(order.Last.Value.Key); order.RemoveLast(); }
                }
            return b;
        }
    }
}
