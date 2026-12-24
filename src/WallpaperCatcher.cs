using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Microsoft.Win32.SafeHandles;

namespace Galet
{
    /// <summary>
    /// Fond en un clic : quand un fond téléchargé sur DesktopHut arrive dans Téléchargements, une bulle propose de le mettre.
    /// On reconnaît ces fichiers à l'étiquette que Windows colle sur tout téléchargement (adresse du site d'origine) :
    /// aucun autre fichier ne déclenche quoi que ce soit.
    /// </summary>
    static class WallpaperCatcher
    {
        const string Site = "desktophut.com";

        [DllImport("shell32.dll")] static extern int SHGetKnownFolderPath(ref Guid id, uint flags, IntPtr token, out IntPtr path);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        static extern SafeFileHandle CreateFile(string name, uint access, uint share, IntPtr sec, uint mode, uint flags, IntPtr template);
        [StructLayout(LayoutKind.Sequential)] struct SIZE { public int cx, cy; }
        [ComImport, Guid("bcc18b79-ba16-442f-80c4-8a59c30c463b"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IShellItemImageFactory { [PreserveSig] int GetImage(SIZE size, int flags, out IntPtr hbm); }
        [DllImport("shell32.dll", CharSet = CharSet.Unicode, PreserveSig = false)]
        static extern void SHCreateItemFromParsingName(string path, IntPtr bc, ref Guid iid, out IShellItemImageFactory item);
        [DllImport("gdi32.dll")] static extern bool DeleteObject(IntPtr h);

        static FileSystemWatcher watcher;
        static Dispatcher ui;
        static readonly HashSet<string> busy = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        public static void Start()
        {
            if (watcher != null) return;
            ui = Dispatcher.CurrentDispatcher;
            string folder = DownloadFolder();
            if (folder == null || !Directory.Exists(folder)) return;
            // Le navigateur écrit un fichier provisoire puis le renomme : c'est ce dernier nom qui nous intéresse.
            watcher = new FileSystemWatcher(folder) { IncludeSubdirectories = false, NotifyFilter = NotifyFilters.FileName };
            watcher.Created += (s, e) => Arrived(e.FullPath);
            watcher.Renamed += (s, e) => Arrived(e.FullPath);
            watcher.EnableRaisingEvents = true;
        }

        public static void Stop()
        {
            if (watcher != null) { watcher.Dispose(); watcher = null; }
        }

        static string DownloadFolder()
        {
            var id = new Guid("374DE290-123F-4565-9164-39C4925E467B");
            IntPtr p;
            if (SHGetKnownFolderPath(ref id, 0, IntPtr.Zero, out p) != 0) return null;
            try { return Marshal.PtrToStringUni(p); } finally { Marshal.FreeCoTaskMem(p); }
        }

        static void Arrived(string file)
        {
            if (!LiveWallpaper.IsSupported(file)) return; // dont les .crdownload et .part en cours
            lock (busy) if (!busy.Add(file)) return;
            var t = new Thread(delegate ()
            {
                try { Examine(file); }
                catch (Exception ex) { Log.Write("Fond téléchargé : " + ex.Message); }
                finally { lock (busy) busy.Remove(file); }
            });
            t.IsBackground = true; t.SetApartmentState(ApartmentState.STA); t.Start();
        }

        static void Examine(string file)
        {
            if (!Complete(file) || !FromSite(file)) return;
            string name = Path.GetFileNameWithoutExtension(file);
            ImageSource picture = null;
            if (ScenePackage.IsSceneFile(file))
            {
                try
                {
                    var pkg = ScenePackage.Open(file, true);
                    if (!string.IsNullOrWhiteSpace(pkg.Title)) name = pkg.Title.Trim();
                    if (pkg.WebVideo == null) picture = pkg.Thumbnail(720) ?? ScenePackage.Open(file).Thumbnail(720);
                }
                catch { return; } // un zip sans fond dedans
            }
            else picture = Preview(file);
            if (picture != null && !picture.IsFrozen) { if (picture.CanFreeze) picture.Freeze(); else picture = null; }
            bool sure; WallTones.Of(file, out sure); // ses couleurs sont prêtes avant le clic sur « Appliquer »
            // Un jeu ou un film occupe l'écran : la question attend qu'il soit fini.
            for (int i = 0; i < 7200 && FullscreenWatch.Monitor != IntPtr.Zero; i++) Thread.Sleep(1000);
            ui.BeginInvoke(new Action(delegate { Offer(file, Tidy(name), picture); }));
        }

        /// <summary>Attend que le fichier soit entier : plus personne n'écrit dedans et sa taille ne bouge plus.</summary>
        static bool Complete(string file)
        {
            long last = -1;
            for (int i = 0; i < 5000; i++)
            {
                if (!File.Exists(file)) return false;
                try
                {
                    using (var fs = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.Read))
                    {
                        if (fs.Length > 0 && fs.Length == last) return true;
                        last = fs.Length;
                    }
                }
                catch (IOException) { last = -1; }
                Thread.Sleep(250);
            }
            return false;
        }

        static bool FromSite(string file)
        {
            // L'étiquette peut être posée juste après le fichier : on regarde plusieurs fois.
            for (int i = 0; i < 12; i++)
            {
                using (var h = CreateFile(file + ":Zone.Identifier", 0x80000000 /*GENERIC_READ*/, 7, IntPtr.Zero, 3 /*OPEN_EXISTING*/, 0, IntPtr.Zero))
                    if (!h.IsInvalid)
                        using (var r = new StreamReader(new FileStream(h, FileAccess.Read), Encoding.UTF8))
                            return IsSite(r.ReadToEnd());
                Thread.Sleep(250);
            }
            return false;
        }

        static bool IsSite(string mark)
        {
            foreach (var line in mark.Split('\n'))
            {
                int eq = line.IndexOf("Url=", StringComparison.OrdinalIgnoreCase);
                Uri u;
                if (eq < 0 || !Uri.TryCreate(line.Substring(eq + 4).Trim(), UriKind.Absolute, out u)) continue;
                if (u.Host.Equals(Site, StringComparison.OrdinalIgnoreCase) || u.Host.EndsWith("." + Site, StringComparison.OrdinalIgnoreCase)) return true;
            }
            return false;
        }

        /// <summary>Aperçu fait par l'Explorateur (image d'une vidéo, photo, GIF).</summary>
        static ImageSource Preview(string file)
        {
            try
            {
                Guid iid = typeof(IShellItemImageFactory).GUID;
                IShellItemImageFactory f;
                SHCreateItemFromParsingName(file, IntPtr.Zero, ref iid, out f);
                IntPtr hbm;
                if (f.GetImage(new SIZE { cx = 720, cy = 405 }, 0x1 | 0x8 /*BIGGERSIZEOK | THUMBNAILONLY*/, out hbm) != 0 || hbm == IntPtr.Zero) return null;
                try { return Imaging.CreateBitmapSourceFromHBitmap(hbm, IntPtr.Zero, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions()); }
                finally { DeleteObject(hbm); Marshal.ReleaseComObject(f); }
            }
            catch { return null; }
        }

        /// <summary>« lofi-rainy-cafe_4k » → « lofi rainy cafe 4k ».</summary>
        static string Tidy(string name)
        {
            return name.IndexOf(' ') >= 0 ? name : name.Replace('-', ' ').Replace('_', ' ').Trim();
        }

        static void Offer(string file, string name, ImageSource picture)
        {
            if (Shell.Cfg == null || !File.Exists(file)) return;
            Log.Write("Fond téléchargé : question posée.");
            Bubbles.Ask("Mettre ce fond ?", name, picture, 25,
                new KeyValuePair<string, Action>("Appliquer", delegate { if (Keep(file)) Shell.SetWallpaper(file); }),
                new KeyValuePair<string, Action>("Garder", delegate { Keep(file); }),
                new KeyValuePair<string, Action>("Non", null));
        }

        /// <summary>Range le fond dans la bibliothèque (le fichier reste dans Téléchargements, comme avec « Ajouter »).</summary>
        static bool Keep(string file)
        {
            if (!File.Exists(file)) return false;
            if (!Shell.Cfg.Library.Any(p => string.Equals(p, file, StringComparison.OrdinalIgnoreCase)))
            {
                Shell.Cfg.Library.Add(file);
                Shell.Cfg.Save();
            }
            return true;
        }
    }
}
