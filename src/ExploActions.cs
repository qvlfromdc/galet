using System;
using System.Collections.Generic;
using System.Collections.Specialized;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Windows;

namespace Galet
{
    /// <summary>
    /// Ce que l'explorateur fait aux fichiers. Copies et déplacements passent par Windows (progression, conflits) ;
    /// une suppression va toujours à la corbeille ; chaque action sait s'annuler.
    /// </summary>
    static class ExploActions
    {
        /// <summary>Résultat d'une action : ce qu'il faut sélectionner, le message à montrer, comment revenir en arrière.</summary>
        public class Result { public bool Ok; public string Message; public List<string> Select = new List<string>(); public Func<Result> Undo; }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        struct SHFILEOPSTRUCT
        {
            public IntPtr hwnd; public uint wFunc; public string pFrom, pTo; public ushort fFlags;
            public bool fAnyOperationsAborted; public IntPtr hNameMappings; public string lpszProgressTitle;
        }
        [DllImport("shell32.dll", CharSet = CharSet.Unicode)] static extern int SHFileOperation(ref SHFILEOPSTRUCT op);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)] static extern bool MoveFile(string from, string to);
        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        struct SHELLEXECUTEINFO
        {
            public int cbSize; public uint fMask; public IntPtr hwnd; public string lpVerb, lpFile, lpParameters, lpDirectory;
            public int nShow; public IntPtr hInstApp, lpIDList; public string lpClass; public IntPtr hkeyClass; public uint dwHotKey; public IntPtr hIcon, hProcess;
        }
        [DllImport("shell32.dll", CharSet = CharSet.Unicode)] static extern bool ShellExecuteEx(ref SHELLEXECUTEINFO i);
        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)] struct OPENASINFO { public string file, cls; public int flags; }
        [DllImport("shell32.dll", CharSet = CharSet.Unicode)] static extern int SHOpenWithDialog(IntPtr hwnd, ref OPENASINFO i);

        public static bool Exists(string p) { return File.Exists(p) || Directory.Exists(p); }
        static string Plural(int n, string one, string many) { return n > 1 ? n + " " + many : one; }
        static Result Fail(string m) { return new Result { Message = m }; }

        /// <summary>Travail long sur un fil à part (les fenêtres de Windows y ont besoin d'un fil STA) ; « done » revient sur le fil d'affichage.</summary>
        public static void Run(Func<Result> work, Action<Result> done)
        {
            var ui = System.Windows.Threading.Dispatcher.CurrentDispatcher;
            var t = new Thread(delegate ()
            {
                Result r;
                try { r = work(); } catch (Exception ex) { Log.Write("Explorateur : " + ex.Message); r = Fail(Why(ex)); }
                ui.BeginInvoke(new Action(delegate { done(r); }));
            }) { Name = "Fichiers" }; // pas en arrière-plan : une copie commencée se termine même si la fenêtre se ferme
            t.SetApartmentState(ApartmentState.STA);
            t.Start();
        }

        public static string Why(Exception ex)
        {
            if (ex is UnauthorizedAccessException) return "Windows refuse l'accès.";
            if (ex is DirectoryNotFoundException || ex is FileNotFoundException) return "Il n'existe plus.";
            if (ex is IOException) return "Il est utilisé par une autre appli.";
            return "Ça n'a pas marché.";
        }

        /// <summary>Copie ou déplace vers un dossier. Dans le même dossier, une copie prend un nouveau nom.</summary>
        public static Result Transfer(IList<string> files, string dir, bool move, IntPtr owner)
        {
            var list = files.Where(Exists).Select(Path.GetFullPath).ToList();
            if (list.Count == 0) return Fail("Ces fichiers n'existent plus.");
            if (move) list = list.Where(f => !ExploData.Same(Path.GetDirectoryName(f.TrimEnd('\\')), dir)).ToList();
            if (list.Count == 0) return new Result { Ok = true };
            string inside = dir.TrimEnd('\\') + "\\";
            if (list.Any(f => Directory.Exists(f) && inside.StartsWith(f.TrimEnd('\\') + "\\", StringComparison.OrdinalIgnoreCase)))
                return Fail("Un dossier ne peut pas aller dans lui-même.");

            var before = new HashSet<string>(Directory.EnumerateFileSystemEntries(dir), StringComparer.OrdinalIgnoreCase);
            var from = new StringBuilder();
            foreach (var f in list) from.Append(f).Append('\0');
            bool same = !move && list.All(f => ExploData.Same(Path.GetDirectoryName(f.TrimEnd('\\')), dir));
            var op = new SHFILEOPSTRUCT
            {
                hwnd = owner, wFunc = move ? 1u : 2u, pFrom = from.Append('\0').ToString(), pTo = Path.GetFullPath(dir) + "\0\0",
                fFlags = (ushort)(0x0040 /*ALLOWUNDO*/ | 0x0200 /*NOCONFIRMMKDIR*/ | (same ? 0x0008 /*RENAMEONCOLLISION*/ : 0))
            };
            int code = SHFileOperation(ref op);
            // Ce qui est vraiment arrivé (Windows a pu renommer, ou l'utilisateur en refuser une partie)
            var fresh = Directory.EnumerateFileSystemEntries(dir).Where(x => !before.Contains(x) && list.Any(f => Path.GetFileName(x).StartsWith(Path.GetFileNameWithoutExtension(f.TrimEnd('\\')), StringComparison.OrdinalIgnoreCase))).ToList();
            var r = new Result { Ok = code == 0 && !op.fAnyOperationsAborted, Select = fresh };
            if (fresh.Count == 0) { if (!r.Ok && !op.fAnyOperationsAborted) r.Message = "Ça n'a pas marché."; return r; }
            r.Message = move ? Plural(fresh.Count, "Déplacé", "éléments déplacés") : Plural(fresh.Count, "Copié", "éléments copiés");
            if (move)
            {
                var back = new List<KeyValuePair<string, string>>();
                foreach (var f in list) { string t = Path.Combine(dir, Path.GetFileName(f.TrimEnd('\\'))); if (fresh.Contains(t, StringComparer.OrdinalIgnoreCase) && !Exists(f)) back.Add(new KeyValuePair<string, string>(t, f)); }
                if (back.Count > 0) r.Undo = delegate
                {
                    var u = new Result { Ok = true, Message = "Remis en place" };
                    foreach (var b in back)
                    {
                        if (Exists(b.Value) || !Exists(b.Key)) { u.Ok = false; continue; }
                        if (Directory.Exists(b.Key) && Path.GetPathRoot(b.Key) != Path.GetPathRoot(b.Value)) { if (!Transfer(new[] { b.Key }, Path.GetDirectoryName(b.Value), true, IntPtr.Zero).Ok) { u.Ok = false; continue; } }
                        else if (Directory.Exists(b.Key)) Directory.Move(b.Key, b.Value);
                        else File.Move(b.Key, b.Value);
                        u.Select.Add(b.Value);
                    }
                    if (!u.Ok) u.Message = "Tout n'a pas pu être remis en place.";
                    return u;
                };
            }
            else r.Undo = delegate { bool ok = ToBin.Send(fresh); return new Result { Ok = ok, Message = ok ? "Copie annulée" : "La copie n'a pas pu être annulée." }; };
            return r;
        }

        /// <summary>À la corbeille, jamais définitif. L'annulation les en ressort.</summary>
        public static Result Delete(IList<string> files)
        {
            var list = files.Where(Exists).Select(Path.GetFullPath).ToList();
            if (list.Count == 0) return Fail("Ces fichiers n'existent plus.");
            var start = DateTime.Now.AddSeconds(-2);
            ToBin.Send(list);
            var gone = list.Where(f => !Exists(f)).ToList();
            if (gone.Count == 0) return Fail(list.Count > 1 ? "Rien n'a été supprimé." : "Il n'a pas pu être supprimé : il est peut-être ouvert.");
            return new Result
            {
                Ok = gone.Count == list.Count,
                Message = Plural(gone.Count, "Mis à la corbeille", "éléments mis à la corbeille"),
                Undo = delegate
                {
                    var u = new Result { Ok = true };
                    var bin = TrashFiles.Latest(gone.Count + 50);
                    foreach (var f in gone)
                    {
                        var it = bin.FirstOrDefault(x => x.Deleted >= start && ExploData.Same(x.Original, f));
                        string back = it == null ? null : TrashFiles.PutBack(it);
                        if (back == null) u.Ok = false; else u.Select.Add(back);
                    }
                    u.Message = u.Ok ? Plural(gone.Count, "Remis en place", "éléments remis en place") : "Tout n'a pas pu être remis en place : regarde dans la corbeille.";
                    return u;
                }
            };
        }

        /// <summary>Renomme sans jamais écraser. L'extension cachée à l'utilisateur est gardée par l'appelant.</summary>
        public static Result Rename(string path, string name)
        {
            name = (name ?? "").Trim().TrimEnd('.');
            string old = Path.GetFileName(path.TrimEnd('\\')), dir = Path.GetDirectoryName(path.TrimEnd('\\'));
            if (name.Length == 0 || name == old) return new Result { Ok = true, Select = { path } };
            if (name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0) return Fail("Un nom ne peut pas contenir \\ / : * ? \" < > |");
            string to = Path.Combine(dir, name);
            if (Exists(to) && !string.Equals(name, old, StringComparison.OrdinalIgnoreCase)) return Fail("« " + name + " » existe déjà ici.");
            if (!MoveFile(path, to))
            {
                int e = Marshal.GetLastWin32Error();
                return Fail(e == 5 ? "Windows refuse l'accès, ou il est ouvert dans une appli." : e == 32 ? "Il est utilisé par une autre appli." : e == 2 || e == 3 ? "Il n'existe plus." : new Win32Exception(e).Message);
            }
            return new Result { Ok = true, Message = "Renommé", Select = { to }, Undo = delegate { var u = Rename(to, old); if (u.Ok) u.Message = "Ancien nom remis"; u.Undo = null; return u; } };
        }

        public static Result NewFolder(string dir)
        {
            string p = Path.Combine(dir, "Nouveau dossier");
            for (int n = 2; Exists(p); n++) p = Path.Combine(dir, "Nouveau dossier (" + n + ")");
            Directory.CreateDirectory(p);
            return new Result { Ok = true, Select = { p }, Undo = delegate
            {
                if (Directory.Exists(p) && !Directory.EnumerateFileSystemEntries(p).Any()) { Directory.Delete(p); return new Result { Ok = true, Message = "Dossier retiré" }; }
                return Fail("Le dossier a changé : il est laissé en place.");
            } };
        }

        // ---- presse-papiers
        public static DataObject Data(IEnumerable<string> files, bool cut)
        {
            var c = new StringCollection();
            foreach (var f in files) c.Add(f);
            var d = new DataObject();
            d.SetFileDropList(c);
            d.SetData("Preferred DropEffect", new MemoryStream(BitConverter.GetBytes(cut ? 2 : 5)));
            return d;
        }

        public static bool ToClipboard(IEnumerable<string> files, bool cut)
        {
            try { Clipboard.SetDataObject(Data(files, cut), true); return true; } // reste après la fermeture de la fenêtre
            catch (Exception ex) { Log.Write("Presse-papiers : " + ex.Message); return false; }
        }

        public static List<string> FromClipboard(out bool cut)
        {
            cut = false;
            try { return From(Clipboard.GetDataObject(), out cut); }
            catch { return new List<string>(); }
        }
        internal static List<string> From(IDataObject d, out bool cut)
        {
            cut = false;
            try
            {
                if (d == null || !d.GetDataPresent(DataFormats.FileDrop)) return new List<string>();
                var s = d.GetData("Preferred DropEffect") as MemoryStream;
                cut = s != null && s.Length >= 4 && (new BinaryReader(s).ReadInt32() & 2) != 0;
                return ((string[])d.GetData(DataFormats.FileDrop) ?? new string[0]).ToList();
            }
            catch { return new List<string>(); }
        }

        // ---- ouvrir
        public static string Open(string path)
        {
            try { Process.Start(new ProcessStartInfo(path) { UseShellExecute = true, WorkingDirectory = Path.GetDirectoryName(path) ?? "" }); return null; }
            catch (Win32Exception ex)
            {
                if (ex.NativeErrorCode == 1223) return null; // refusé par l'utilisateur
                if (ex.NativeErrorCode == 1155) { OpenWith(path, IntPtr.Zero); return null; } // aucune appli pour ce type
                Log.Write("Ouvrir : " + ex.Message);
                return "Il n'a pas pu s'ouvrir.";
            }
            catch (Exception ex) { return Why(ex); }
        }

        public static void OpenWith(string path, IntPtr owner)
        {
            var i = new OPENASINFO { file = path, flags = 4 /*EXEC*/ };
            SHOpenWithDialog(owner, ref i);
        }

        public static void Properties(string path, IntPtr owner)
        {
            var i = new SHELLEXECUTEINFO { fMask = 0xC /*INVOKEIDLIST*/, hwnd = owner, lpVerb = "properties", lpFile = path, nShow = 5 };
            i.cbSize = Marshal.SizeOf(i);
            ShellExecuteEx(ref i);
        }

        public static void InWindows(string path, bool select)
        {
            string exe = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe");
            // « open » demandé par son nom : c'est toujours celui de Windows, même si Galet ouvre les dossiers par défaut.
            if (path != null && !select) { Process.Start(new ProcessStartInfo(path) { UseShellExecute = true, Verb = "open" }); return; }
            Process.Start(new ProcessStartInfo(exe, path == null ? "" : "/select,\"" + path + "\"") { UseShellExecute = false });
        }

#if WINRT
        // ---- feuille de partage de Windows (proximité, applis…)
        [ComImport, Guid("3A3DCD6C-3EAB-43DC-BCDE-45671CE800C8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IShareInterop
        {
            Windows.ApplicationModel.DataTransfer.DataTransferManager GetForWindow(IntPtr window, ref Guid id);
            void ShowShareUIForWindow(IntPtr window);
        }
        static bool shareReady;
        static List<string> toShare;

        /// <summary>Faux si Windows ne sait pas partager : l'appelant copie alors les fichiers.</summary>
        public static bool Share(IntPtr window, List<string> files)
        {
            try
            {
                toShare = files;
                var f = (IShareInterop)System.Runtime.InteropServices.WindowsRuntime.WindowsRuntimeMarshal.GetActivationFactory(typeof(Windows.ApplicationModel.DataTransfer.DataTransferManager));
                if (!shareReady)
                {
                    var id = new Guid("A5CAEE9B-8708-49D1-8D36-67D25A8DA00C");
                    f.GetForWindow(window, ref id).DataRequested += async (s, e) =>
                    {
                        var wait = e.Request.GetDeferral();
                        try
                        {
                            var items = new List<Windows.Storage.IStorageItem>();
                            foreach (var p in toShare)
                                if (Directory.Exists(p)) items.Add(await Windows.Storage.StorageFolder.GetFolderFromPathAsync(p));
                                else items.Add(await Windows.Storage.StorageFile.GetFileFromPathAsync(p));
                            e.Request.Data.Properties.Title = items.Count == 1 ? items[0].Name : items.Count + " fichiers";
                            e.Request.Data.SetStorageItems(items);
                        }
                        catch (Exception ex) { Log.Write("Partager : " + ex.Message); }
                        finally { wait.Complete(); }
                    };
                    shareReady = true;
                }
                f.ShowShareUIForWindow(window);
                return true;
            }
            catch (Exception ex) { Log.Write("Partager : " + ex.Message); return false; }
        }
#else
        public static bool Share(IntPtr window, List<string> files) { return false; }
#endif
    }
}
