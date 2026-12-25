using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Web.Script.Serialization;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Microsoft.Win32;

namespace Galet
{
    /// <summary>
    /// Style des icônes appliqué au bureau Windows : raccourcis d'applis (.lnk), raccourcis de jeux (.url),
    /// dossiers, Corbeille et Ce PC. L'icône d'origine de chaque élément est sauvegardée avant tout changement,
    /// et « Restaurer » remet tout exactement comme avant. Les nouveaux éléments posés sur le bureau sont
    /// stylisés automatiquement.
    /// </summary>
    static class DesktopIcons
    {
        [DllImport("shell32.dll")] static extern void SHChangeNotify(int eventId, uint flags, IntPtr item1, IntPtr item2);
        [DllImport("shell32.dll", CharSet = CharSet.Unicode)] static extern void SHChangeNotify(int eventId, uint flags, string item1, IntPtr item2);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        static extern int PrivateExtractIcons(string file, int index, int cx, int cy, IntPtr[] icons, int[] ids, int count, int flags);

        const string RecycleBin = "{645FF040-5081-101B-9F08-00AA002F954E}";
        const string ThisPC = "{20D04FE0-3AEA-1069-A2D8-08002B30309D}";
        const string UserClsid = @"Software\Microsoft\Windows\CurrentVersion\Explorer\CLSID\";

        static string Folder { get { string f = Path.Combine(TestDir != null ? TestDir + "-reglages" : GaletConfig.Folder, "icones-bureau"); Directory.CreateDirectory(f); return f; } }
        static string BackupFile { get { return Path.Combine(Folder, "sauvegarde.json"); } }

        /// <summary>Icône d'origine de chaque élément modifié : clé = chemin (ou CLSID|valeur), valeur = emplacement d'origine.</summary>
        static Dictionary<string, string> backup;
        static FileSystemWatcher[] watchers;
        static DispatcherTimer debounce;
        static string appliedKey;

        internal static string TestDir;   // essais automatiques : un faux bureau, rien d'autre de touché
        static IEnumerable<string> DesktopFolders()
        {
            if (TestDir != null) { yield return TestDir; yield break; }
            yield return Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
            yield return Environment.GetFolderPath(Environment.SpecialFolder.CommonDesktopDirectory);
        }

        // ================================================================== Démarrage / réglages

        /// <summary>Applique (ou retire) le style selon les réglages ; appelé au démarrage et à chaque changement.</summary>
        public static void Sync()
        {
            var cfg = Shell.Cfg;
            string style = cfg.IconStyle ?? "default";
            bool on = style != "default"; // le style choisi s'applique aussi au bureau, automatiquement
            string key = on + "|" + style + "|" + Accent.Key(cfg.AccentColor) + "|" + cfg.Theme;
            // (On réessaie aussi s'il restait des raccourcis protégés : l'accès vient peut-être d'être autorisé.)
            if (key == appliedKey && !(on && DeniedCount > 0)) return;
            appliedKey = key;
            try
            {
                if (on) { ApplyAll(); Watch(true); }
                else { RestoreAll(); Watch(false); }
            }
            catch (Exception ex) { Log.Write("Icônes du bureau : " + ex); }
        }

        static void Watch(bool on)
        {
            if (debounce != null) { debounce.Stop(); debounce = null; }
            if (watchers != null) { foreach (var w in watchers) { w.EnableRaisingEvents = false; w.Dispose(); } watchers = null; }
            if (!on) return;
            var disp = Dispatcher.CurrentDispatcher;
            // Le minuteur garde son propre nom : l'ancien, remplacé en pleine attente, ne s'arrêtait plus jamais (mémoire sans fin).
            var wait = debounce = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };
            wait.Tick += delegate { if (wait == debounce && Renaming()) return; wait.Stop(); if (wait != debounce) return; try { ApplyAll(); } catch (Exception ex) { Log.Write("Nouvelle icône du bureau : " + ex.Message); } };
            watchers = DesktopFolders().Where(Directory.Exists).Select(f =>
            {
                var w = new FileSystemWatcher(f) { IncludeSubdirectories = false, NotifyFilter = NotifyFilters.FileName | NotifyFilters.DirectoryName };
                FileSystemEventHandler h = (s, e) => disp.BeginInvoke(new Action(delegate { if (wait != debounce) return; wait.Stop(); wait.Start(); }));
                w.Created += h;
                w.Renamed += (s, e) => h(s, e);
                w.EnableRaisingEvents = true;
                return w;
            }).ToArray();
        }

        [StructLayout(LayoutKind.Sequential)]
        struct GUITHREADINFO { public int cbSize, flags; public IntPtr hwndActive, hwndFocus, hwndCapture, hwndMenuOwner, hwndMoveSize, hwndCaret; public Native.RECT rcCaret; }
        [DllImport("user32.dll")] static extern bool GetGUIThreadInfo(uint thread, ref GUITHREADINFO info);

        /// <summary>Quelqu'un est en train de taper le nom d'un fichier ou d'un dossier : rafraîchir le bureau maintenant effacerait sa saisie.</summary>
        static bool Renaming()
        {
            var g = new GUITHREADINFO { cbSize = Marshal.SizeOf(typeof(GUITHREADINFO)) };
            if (!GetGUIThreadInfo(0, ref g) || g.hwndFocus == IntPtr.Zero) return false;
            return WindowTracker.ClassOf(g.hwndFocus) == "Edit" && WindowTracker.ClassOf(Native.GetParent(g.hwndFocus)) == "SysListView32";
        }

        // ================================================================== Icône d'origine

        static bool Generated(string location)
        {
            return location != null && location.IndexOf(@"\icones-bureau\", StringComparison.OrdinalIgnoreCase) >= 0;
        }

        static string PictureOf(string id) { return Path.Combine(Folder, "orig-" + Hash(id) + ".png"); }

        /// <summary>
        /// Note l'état d'origine d'un élément, une seule fois. S'il porte déjà une icône fabriquée par Galet (raccourci renommé,
        /// copié, déplacé), on reprend l'origine de l'élément d'avant : sinon l'icône stylisée passerait pour la vraie.
        /// </summary>
        static void Remember(string id, string current, string value, string empty)
        {
            if (backup.ContainsKey(id)) return;
            if (!Generated(current)) { backup[id] = value; return; }
            string before, old = null;
            string name = Path.GetFileName(current.Split(',')[0]);
            if (backup.TryGetValue("ico:" + name, out before) && backup.TryGetValue(before, out old))
            {
                try { if (File.Exists(PictureOf(before)) && !File.Exists(PictureOf(id))) File.Copy(PictureOf(before), PictureOf(id)); } catch { }
                if (!File.Exists(before) && !Directory.Exists(before)) backup.Remove(before);
            }
            backup[id] = old ?? empty;
        }

        /// <summary>Image d'origine d'un raccourci dont l'icône vient de lui-même (appli du Store…) : gardée avant de le modifier,
        /// car ensuite Windows ne montre plus que la version stylisée.</summary>
        static BitmapSource Own(string id, string file, string current)
        {
            string saved = PictureOf(id);
            if (File.Exists(saved))
            {
                try
                {
                    var bi = new BitmapImage();
                    bi.BeginInit(); bi.CacheOption = BitmapCacheOption.OnLoad; bi.CreateOptions = BitmapCreateOptions.IgnoreImageCache; bi.UriSource = new Uri(saved); bi.EndInit(); bi.Freeze();
                    return bi;
                }
                catch { }
            }
            if (Generated(current)) return null;
            IconHelper.Forget(file);
            var src = IconHelper.FromPath(file) as BitmapSource;
            if (src != null)
                try
                {
                    var enc = new PngBitmapEncoder();
                    enc.Frames.Add(BitmapFrame.Create(src));
                    using (var fs = File.Create(saved)) enc.Save(fs);
                }
                catch (Exception ex) { Log.Write("Icône d'origine : " + ex.Message); }
            return src;
        }

        // ================================================================== Application du style

        static void ApplyAll()
        {
            LoadBackup();
            var cfg = Shell.Cfg;
            bool dark = IsDark();
            var accent = Accent.Get(cfg.AccentColor, dark);
            string style = cfg.IconStyle;
            int done = 0, denied = 0;
            changes = 0;

            foreach (var dir in DesktopFolders().Where(Directory.Exists))
            {
                foreach (var f in Directory.GetFiles(dir, "*.lnk"))
                    Count(TryApply(() => ApplyLnk(f, style, accent)), ref done, ref denied);
                foreach (var f in Directory.GetFiles(dir, "*.url"))
                    Count(TryApply(() => ApplyUrl(f, style, accent)), ref done, ref denied);
                foreach (var d in Directory.GetDirectories(dir))
                {
                    if ((File.GetAttributes(d) & FileAttributes.Hidden) != 0) continue;
                    Count(TryApply(() => ApplyFolder(d, style, accent)), ref done, ref denied);
                }
            }
            if (TestDir == null) Count(TryApply(() => ApplySystem(RecycleBin, new[] { "", "empty", "full" }, style, accent)), ref done, ref denied);
            if (TestDir == null) Count(TryApply(() => ApplySystem(ThisPC, new[] { "" }, style, accent)), ref done, ref denied);

            DeniedCount = denied;
            ProposeCommon();
            // Rien de modifié : on ne réveille pas Explorer (sinon son rafraîchissement relance la surveillance, en boucle).
            if (changes == 0) return;
            SaveBackup();
            Refresh();
            CleanOldIcons();
            Log.Write("Icônes du bureau stylisées : " + done + (denied > 0 ? " (" + denied + " raccourci(s) commun(s) protégé(s))" : ""));
        }

        /// <summary>Nombre de raccourcis du bureau commun qu'on n'a pas pu modifier (droits administrateur).</summary>
        public static int DeniedCount { get; private set; }
        static int changes;

        /// <summary>Des raccourcis gardent leurs couleurs parce que Windows les protège : on le dit une seule fois, avec le bouton pour régler ça.</summary>
        static void ProposeCommon()
        {
            string flag = Path.Combine(GaletConfig.Folder, "raccourcis-communs.txt");
            if (DeniedCount == 0 || PublicDesktop.CanWrite || PublicDesktop.Count == 0 || File.Exists(flag) || FullscreenWatch.Monitor != IntPtr.Zero) return;
            try { File.WriteAllText(flag, "Question posée."); } catch { return; }
            int n = PublicDesktop.Count;
            Bubbles.Ask("Des icônes gardent leur couleur", (n > 1 ? n + " raccourcis sont protégés" : "1 raccourci est protégé") + " par Windows. Autorise Galet à les assortir : Windows te demandera de confirmer.", null, 40,
                new KeyValuePair<string, Action>("Autoriser", delegate
                {
                    var ui = Dispatcher.CurrentDispatcher;
                    new System.Threading.Thread(delegate ()
                    {
                        if (PublicDesktop.Allow()) ui.BeginInvoke(new Action(Sync));
                    }) { IsBackground = true }.Start();
                }),
                new KeyValuePair<string, Action>("Laisser", null));
        }

        static int TryApply(Action a)
        {
            try { a(); return 1; }
            catch (UnauthorizedAccessException) { return -1; }
            catch (Exception ex)
            {
                if (ex.InnerException is UnauthorizedAccessException || (ex.HResult & 0xFFFF) == 5) return -1;
                Log.Write("Icône du bureau : " + ex.Message);
                return 0;
            }
        }

        static void Count(int r, ref int done, ref int denied) { if (r > 0) done++; else if (r < 0) denied++; }

        // ---- Raccourcis d'applis (.lnk)
        static void ApplyLnk(string file, string style, Color accent)
        {
            dynamic shell = Activator.CreateInstance(Type.GetTypeFromProgID("WScript.Shell"));
            dynamic lnk = shell.CreateShortcut(file);
            string current = lnk.IconLocation;
            string target = lnk.TargetPath;
            Remember(file, current, current ?? "", "");
            string original = backup[file];
            var src = Load(original, target) ?? Own(file, file, current);
            string ico = MakeIco(file, src, style, accent);
            if (ico == null) return;
            string wanted = ico + ",0";
            if (!string.Equals(current, wanted, StringComparison.OrdinalIgnoreCase))
            {
                lnk.IconLocation = wanted;
                lnk.Save();
                changes++;
            }
        }

        // ---- Raccourcis de jeux (.url : Steam, Epic…)
        static void ApplyUrl(string file, string style, Color accent)
        {
            var lines = File.ReadAllLines(file).ToList();
            string iconFile = IniGet(lines, "IconFile"), iconIndex = IniGet(lines, "IconIndex");
            Remember(file, iconFile, (iconFile ?? "") + "|" + (iconIndex ?? ""), "|");
            var orig = backup[file].Split('|');
            string origLoc = orig[0].Length > 0 ? orig[0] + "," + (orig.Length > 1 && orig[1].Length > 0 ? orig[1] : "0") : "";
            var src = Load(origLoc, null) ?? Own(file, file, iconFile);
            string ico = MakeIco(file, src, style, accent);
            if (ico == null) return;
            if (string.Equals(iconFile, ico, StringComparison.OrdinalIgnoreCase)) return;
            IniSet(lines, "IconFile", ico);
            IniSet(lines, "IconIndex", "0");
            File.WriteAllLines(file, lines);
            changes++;
        }

        // ---- Dossiers (desktop.ini)
        static void ApplyFolder(string dir, string style, Color accent)
        {
            string ini = Path.Combine(dir, "desktop.ini");
            bool exists = File.Exists(ini);
            // Venu d'un téléchargement : Windows (juin 2026) ignore ce fichier, et notre icône avec. Le nôtre le remplace.
            if (exists && Marked(ini)) { File.SetAttributes(ini, FileAttributes.Normal); File.Delete(ini); exists = false; }
            string content = exists ? File.ReadAllText(ini) : null;
            string now = exists ? IniGet(content.Replace("\r", "").Split('\n').ToList(), "IconResource") : null;
            Remember(dir, now, (exists ? "1" : "0") + "|" + ((int)File.GetAttributes(dir)) + "|" + Convert.ToBase64String(Encoding.UTF8.GetBytes(content ?? "")),
                "0|" + ((int)(File.GetAttributes(dir) & ~FileAttributes.ReadOnly)) + "|");

            var parts = backup[dir].Split('|');
            string origIni = Encoding.UTF8.GetString(Convert.FromBase64String(parts[2]));
            string origRes = IniGet(origIni.Replace("\r", "").Split('\n').ToList(), "IconResource");
            var src = Load(origRes, null) ?? StockFolder();
            string ico = MakeIco(dir, src, style, accent);
            if (ico == null) return;

            var lines = (content ?? "[.ShellClassInfo]").Replace("\r", "").Split('\n').ToList();
            if (!lines.Any(l => l.Trim().Equals("[.ShellClassInfo]", StringComparison.OrdinalIgnoreCase))) lines.Insert(0, "[.ShellClassInfo]");
            if (string.Equals(IniGet(lines, "IconResource"), ico + ",0", StringComparison.OrdinalIgnoreCase)) return;
            IniSet(lines, "IconResource", ico + ",0", "[.ShellClassInfo]");
            changes++;
            if (exists) File.SetAttributes(ini, FileAttributes.Normal);
            File.WriteAllText(ini, string.Join("\r\n", lines.Where(l => l != null)) + "\r\n", Encoding.Unicode);
            File.SetAttributes(ini, FileAttributes.Hidden | FileAttributes.System);
            File.SetAttributes(dir, File.GetAttributes(dir) | FileAttributes.ReadOnly); // nécessaire pour que Windows lise desktop.ini
            Announce(dir, ico);
        }

        // ---- Corbeille, Ce PC (registre de ton compte uniquement)
        static void ApplySystem(string clsid, string[] values, string style, Color accent)
        {
            using (var user = Registry.CurrentUser.CreateSubKey(UserClsid + clsid + @"\DefaultIcon"))
            using (var machine = Registry.ClassesRoot.OpenSubKey(@"CLSID\" + clsid + @"\DefaultIcon"))
            {
                foreach (var v in values)
                {
                    string bkey = clsid + "|" + v;
                    object cur = user.GetValue(v);
                    if (!backup.ContainsKey(bkey)) backup[bkey] = cur == null || Generated(cur as string) ? "\u0000absent" : cur.ToString();
                    string orig = backup[bkey] == "\u0000absent" ? (machine == null ? null : machine.GetValue(v) as string) : backup[bkey];
                    if (orig == null) continue;
                    var src = Load(Environment.ExpandEnvironmentVariables(orig), null);
                    string ico = MakeIco(bkey, src, style, accent);
                    if (ico != null && !string.Equals(cur as string, ico + ",0", StringComparison.OrdinalIgnoreCase))
                    {
                        user.SetValue(v, ico + ",0", RegistryValueKind.ExpandString);
                        changes++;
                    }
                }
            }
        }

        // ================================================================== Restauration

        static void RestoreAll()
        {
            LoadBackup();
            if (backup.Count == 0) return;
            var remaining = new Dictionary<string, string>();
            foreach (var kv in backup)
            {
                bool ok = false;
                try
                {
                    string k = kv.Key;
                    if (k.StartsWith("ico:")) continue; // simple note : quelle icône vient de quel élément
                    if (k.StartsWith("{"))
                    {
                        var p = k.Split('|');
                        using (var user = Registry.CurrentUser.CreateSubKey(UserClsid + p[0] + @"\DefaultIcon"))
                        {
                            if (kv.Value == "\u0000absent") user.DeleteValue(p[1], false);
                            else user.SetValue(p[1], kv.Value, RegistryValueKind.ExpandString);
                        }
                        ok = true;
                    }
                    else if (k.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase))
                    {
                        if (File.Exists(k))
                        {
                            dynamic shell = Activator.CreateInstance(Type.GetTypeFromProgID("WScript.Shell"));
                            dynamic lnk = shell.CreateShortcut(k);
                            string cur = lnk.IconLocation;
                            if (!string.Equals(cur, kv.Value, StringComparison.OrdinalIgnoreCase))
                            {
                                lnk.IconLocation = kv.Value;
                                lnk.Save();
                            }
                        }
                        ok = true;
                    }
                    else if (k.EndsWith(".url", StringComparison.OrdinalIgnoreCase))
                    {
                        if (File.Exists(k))
                        {
                            var lines = File.ReadAllLines(k).ToList();
                            var o = kv.Value.Split('|');
                            if (o[0].Length > 0) IniSet(lines, "IconFile", o[0]); else IniRemove(lines, "IconFile");
                            if (o.Length > 1 && o[1].Length > 0) IniSet(lines, "IconIndex", o[1]); else IniRemove(lines, "IconIndex");
                            File.WriteAllLines(k, lines);
                        }
                        ok = true;
                    }
                    else if (Directory.Exists(k))
                    {
                        var p = kv.Value.Split('|');
                        string ini = Path.Combine(k, "desktop.ini");
                        if (File.Exists(ini)) File.SetAttributes(ini, FileAttributes.Normal);
                        if (p[0] == "1")
                        {
                            File.WriteAllText(ini, Encoding.UTF8.GetString(Convert.FromBase64String(p[2])), Encoding.Unicode);
                            File.SetAttributes(ini, FileAttributes.Hidden | FileAttributes.System);
                        }
                        else if (File.Exists(ini)) File.Delete(ini);
                        File.SetAttributes(k, (FileAttributes)int.Parse(p[1]));
                        ok = true;
                    }
                    else ok = true; // élément supprimé entre-temps
                }
                catch (Exception ex) { Log.Write("Restauration de l'icône " + kv.Key + " : " + ex.Message); }
                if (!ok) remaining[kv.Key] = kv.Value;
            }
            backup = remaining;
            SaveBackup();
            Refresh();
            if (remaining.Count == 0) { CleanOldIcons(true); try { foreach (var f in Directory.GetFiles(Folder, "orig-*.png")) File.Delete(f); } catch { } }
            Log.Write("Icônes du bureau d'origine restaurées" + (remaining.Count > 0 ? " (" + remaining.Count + " en attente)" : "") + ".");
        }

        // ================================================================== Images

        /// <summary>Icône d'origine en grande taille, à partir d'un emplacement « fichier,index » (ou du fichier lui-même).</summary>
        static BitmapSource Load(string location, string fallbackFile)
        {
            if (!string.IsNullOrEmpty(location))
            {
                string file = location; int index = 0;
                int comma = location.LastIndexOf(',');
                if (comma > 0 && int.TryParse(location.Substring(comma + 1).Trim(), out index)) file = location.Substring(0, comma);
                file = Environment.ExpandEnvironmentVariables(file.Trim().Trim('"'));
                if (file.Length > 0 && File.Exists(file))
                {
                    var bmp = Extract(file, index);
                    if (bmp != null) return bmp;
                }
            }
            if (!string.IsNullOrEmpty(fallbackFile)) return IconHelper.FromPath(fallbackFile) as BitmapSource;
            return null;
        }

        static BitmapSource Extract(string file, int index)
        {
            foreach (int size in new[] { 256, 128, 64, 48 })
            {
                var icons = new IntPtr[1]; var ids = new int[1];
                int n = PrivateExtractIcons(file, index, size, size, icons, ids, 1, 0);
                if (n > 0 && icons[0] != IntPtr.Zero)
                {
                    try
                    {
                        var bs = Imaging.CreateBitmapSourceFromHIcon(icons[0], Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
                        bs.Freeze();
                        return bs;
                    }
                    catch { }
                    finally { Native.DestroyIcon(icons[0]); }
                }
            }
            return null;
        }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        struct SHSTOCKICONINFO { public uint cbSize; public IntPtr hIcon; public int iSysImageIndex; public int iIcon; [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)] public string szPath; }
        [DllImport("shell32.dll")] static extern int SHGetStockIconInfo(int siid, uint flags, ref SHSTOCKICONINFO info);

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] static extern uint GetFileAttributes(string name);
        static bool Marked(string file) { return GetFileAttributes(file + ":Zone.Identifier") != 0xFFFFFFFF; }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        struct SHFOLDERCUSTOMSETTINGS
        {
            public uint dwSize, dwMask; public IntPtr pvid; public string pszWebViewTemplate; public uint cchWebViewTemplate; public string pszWebViewTemplateVersion;
            public string pszInfoTip; public uint cchInfoTip; public IntPtr pclsid; public uint dwFlags; public string pszIconFile; public uint cchIconFile; public int iIconIndex;
            public string pszLogo; public uint cchLogo;
        }
        [DllImport("shell32.dll", CharSet = CharSet.Unicode)] static extern int SHGetSetFolderCustomSettings(ref SHFOLDERCUSTOMSETTINGS s, string path, uint readWrite);

        /// <summary>Passe aussi par la voie officielle : l'Explorateur relit le dossier au lieu de garder l'icône jaune en mémoire.</summary>
        static void Announce(string dir, string ico)
        {
            try
            {
                var s = new SHFOLDERCUSTOMSETTINGS { dwMask = 0x10 /*FCSM_ICONFILE*/, pszIconFile = ico, iIconIndex = 0 };
                s.dwSize = (uint)Marshal.SizeOf(typeof(SHFOLDERCUSTOMSETTINGS));
                int hr = SHGetSetFolderCustomSettings(ref s, dir, 0x2 /*FCS_FORCEWRITE*/);
                if (hr != 0) Log.Write("Icône de dossier : réponse de Windows " + hr.ToString("x"));
                SHChangeNotify(0x00001000 /*SHCNE_UPDATEDIR*/, 0x0005 /*PATHW*/, dir, IntPtr.Zero);
            }
            catch (Exception ex) { Log.Write("Icône de dossier : " + ex.Message); }
        }

        static BitmapSource StockFolder()
        {
            var info = new SHSTOCKICONINFO { cbSize = (uint)Marshal.SizeOf(typeof(SHSTOCKICONINFO)) };
            if (SHGetStockIconInfo(3 /*SIID_FOLDER*/, 0x4 /*SHGSI_ICONLOCATION*/, ref info) != 0) return null;
            return Extract(Environment.ExpandEnvironmentVariables(info.szPath), info.iIcon);
        }

        /// <summary>Crée le fichier .ico stylisé (256, 48, 32 et 16 px). Le nom change avec le style : Windows rafraîchit son cache.</summary>
        static string MakeIco(string id, BitmapSource src, string style, Color accent)
        {
            if (src == null) return null;
            string name = Hash("v4|" + id + "|" + style + "|" + accent) + ".ico";
            string path = Path.Combine(Folder, name);
            backup["ico:" + name] = id;
            if (File.Exists(path)) return path;
            var styled = IconStyle.Convert(src, style, accent); // écrite sur le disque : inutile de la garder en mémoire

            // PNG seulement pour 256 px ; Explorer veut des images BMP classiques pour les petites tailles.
            var sizes = new[] { 256, 48, 32, 24, 16 };
            var pngs = sizes.Select(s => s >= 256 ? Png(styled, s) : Dib(styled, s)).ToList();
            string tmp = path + ".tmp";
            WriteIco(tmp, sizes, pngs);
            if (File.Exists(path)) File.Delete(tmp); else File.Move(tmp, path);
            return path;
        }

        static void WriteIco(string path, int[] sizes, List<byte[]> pngs)
        {
            using (var fs = File.Create(path))
            using (var w = new BinaryWriter(fs))
            {
                w.Write((ushort)0); w.Write((ushort)1); w.Write((ushort)sizes.Length);
                int offset = 6 + 16 * sizes.Length;
                for (int i = 0; i < sizes.Length; i++)
                {
                    byte b = (byte)(sizes[i] >= 256 ? 0 : sizes[i]);
                    w.Write(b); w.Write(b); w.Write((byte)0); w.Write((byte)0);
                    w.Write((ushort)1); w.Write((ushort)32);
                    w.Write((uint)pngs[i].Length); w.Write((uint)offset);
                    offset += pngs[i].Length;
                }
                foreach (var p in pngs) w.Write(p);
            }
        }

        static BitmapSource Render(BitmapSource src, int size)
        {
            var dv = new DrawingVisual();
            RenderOptions.SetBitmapScalingMode(dv, BitmapScalingMode.HighQuality);
            using (var dc = dv.RenderOpen()) dc.DrawImage(src, new Rect(0, 0, size, size));
            var rtb = new RenderTargetBitmap(size, size, 96, 96, PixelFormats.Pbgra32);
            rtb.Render(dv);
            return new FormatConvertedBitmap(rtb, PixelFormats.Bgra32, null, 0);
        }

        /// <summary>Image d'icône BMP 32 bits (BITMAPINFOHEADER, lignes de bas en haut, masque AND).</summary>
        static byte[] Dib(BitmapSource src, int size)
        {
            var bmp = Render(src, size);
            int stride = size * 4;
            var px = new byte[stride * size];
            bmp.CopyPixels(px, stride, 0);
            int maskStride = ((size + 31) / 32) * 4;
            using (var ms = new MemoryStream())
            using (var w = new BinaryWriter(ms))
            {
                w.Write(40); w.Write(size); w.Write(size * 2);
                w.Write((ushort)1); w.Write((ushort)32);
                w.Write(0); w.Write(stride * size + maskStride * size);
                w.Write(0); w.Write(0); w.Write(0); w.Write(0);
                for (int y = size - 1; y >= 0; y--) w.Write(px, y * stride, stride);
                for (int y = size - 1; y >= 0; y--)
                {
                    var row = new byte[maskStride];
                    for (int x = 0; x < size; x++)
                        if (px[y * stride + x * 4 + 3] == 0) row[x >> 3] |= (byte)(0x80 >> (x & 7));
                    w.Write(row);
                }
                return ms.ToArray();
            }
        }

        static byte[] Png(BitmapSource src, int size)
        {
            var rtb = Render(src, size);
            var enc = new PngBitmapEncoder();
            enc.Frames.Add(BitmapFrame.Create(rtb));
            using (var ms = new MemoryStream()) { enc.Save(ms); return ms.ToArray(); }
        }

        static string Hash(string s)
        {
            using (var sha = SHA1.Create()) return BitConverter.ToString(sha.ComputeHash(Encoding.UTF8.GetBytes(s)), 0, 8).Replace("-", "");
        }

        /// <summary>Supprime les anciennes icônes générées qui ne sont plus utilisées.</summary>
        static void CleanOldIcons(bool all = false)
        {
            try
            {
                var used = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                if (!all)
                {
                    foreach (var dir in DesktopFolders().Where(Directory.Exists))
                    {
                        foreach (var f in Directory.GetFiles(dir, "*.lnk"))
                            try { dynamic sh = Activator.CreateInstance(Type.GetTypeFromProgID("WScript.Shell")); string loc = sh.CreateShortcut(f).IconLocation; used.Add(loc.Split(',')[0]); } catch { }
                        foreach (var f in Directory.GetFiles(dir, "*.url")) { string v = IniGet(File.ReadAllLines(f).ToList(), "IconFile"); if (v != null) used.Add(v); }
                        foreach (var d in Directory.GetDirectories(dir))
                        {
                            string ini = Path.Combine(d, "desktop.ini");
                            if (File.Exists(ini)) { string v = IniGet(File.ReadAllLines(ini).ToList(), "IconResource"); if (v != null) used.Add(v.Split(',')[0]); }
                        }
                    }
                    foreach (var clsid in new[] { RecycleBin, ThisPC })
                        using (var k = Registry.CurrentUser.OpenSubKey(UserClsid + clsid + @"\DefaultIcon"))
                            if (k != null) foreach (var n in k.GetValueNames()) { var v = k.GetValue(n) as string; if (v != null) used.Add(v.Split(',')[0]); }
                }
                foreach (var f in Directory.GetFiles(Folder, "*.ico"))
                    if (!used.Contains(f)) try { File.Delete(f); } catch { }
            }
            catch { }
        }

        static void Refresh()
        {
            if (TestDir != null) return;
            foreach (var dir in DesktopFolders().Where(Directory.Exists))
                foreach (var f in Directory.GetFileSystemEntries(dir))
                    SHChangeNotify(0x00002000 /*SHCNE_UPDATEITEM*/, 0x0005 /*SHCNF_PATHW*/, f, IntPtr.Zero);
            SHChangeNotify(0x08000000 /*SHCNE_ASSOCCHANGED*/, 0, IntPtr.Zero, IntPtr.Zero);
            // Vide le cache d'icônes d'Explorer pour qu'il relise les nouvelles icônes.
            try
            {
                var psi = new System.Diagnostics.ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "ie4uinit.exe"), "-show")
                { UseShellExecute = false, CreateNoWindow = true };
                using (System.Diagnostics.Process.Start(psi)) { }
            }
            catch { }
        }

        // ================================================================== Sauvegarde

        static void LoadBackup()
        {
            if (backup != null) return;
            try
            {
                backup = File.Exists(BackupFile)
                    ? new JavaScriptSerializer().Deserialize<Dictionary<string, string>>(File.ReadAllText(BackupFile, Encoding.UTF8))
                    : new Dictionary<string, string>();
            }
            catch { backup = new Dictionary<string, string>(); }
            if (backup == null) backup = new Dictionary<string, string>();
        }

        /// <summary>Icône d'origine notée pour un raccourci qui a quitté le bureau (rangé dans un dossier) ; l'oublie ensuite.</summary>
        public static string TakeOriginal(string file)
        {
            if (string.IsNullOrEmpty(file)) return null;
            LoadBackup();
            string v;
            if (!backup.TryGetValue(file, out v)) return null;
            backup.Remove(file);
            SaveBackup();
            return v;
        }

        static void SaveBackup()
        {
            foreach (var k in backup.Keys.Where(k => k.StartsWith("ico:") && !File.Exists(Path.Combine(Folder, k.Substring(4)))).ToList()) backup.Remove(k);
            try { File.WriteAllText(BackupFile, Json.Pretty(new JavaScriptSerializer().Serialize(backup)), new UTF8Encoding(false)); }
            catch (Exception ex) { Log.Write("Sauvegarde des icônes : " + ex.Message); }
        }

        // ================================================================== Fichiers INI (.url, desktop.ini)

        static string IniGet(List<string> lines, string key)
        {
            foreach (var l in lines)
            {
                int eq = l.IndexOf('=');
                if (eq > 0 && l.Substring(0, eq).Trim().Equals(key, StringComparison.OrdinalIgnoreCase)) return l.Substring(eq + 1).Trim();
            }
            return null;
        }

        static void IniSet(List<string> lines, string key, string value, string section = "[InternetShortcut]")
        {
            for (int i = 0; i < lines.Count; i++)
            {
                int eq = lines[i].IndexOf('=');
                if (eq > 0 && lines[i].Substring(0, eq).Trim().Equals(key, StringComparison.OrdinalIgnoreCase)) { lines[i] = key + "=" + value; return; }
            }
            int s = lines.FindIndex(l => l.Trim().Equals(section, StringComparison.OrdinalIgnoreCase));
            if (s < 0) { lines.Add(section); s = lines.Count - 1; }
            lines.Insert(s + 1, key + "=" + value);
        }

        static void IniRemove(List<string> lines, string key)
        {
            lines.RemoveAll(l => { int eq = l.IndexOf('='); return eq > 0 && l.Substring(0, eq).Trim().Equals(key, StringComparison.OrdinalIgnoreCase); });
        }

        internal static bool IsDark()
        {
            string t = (Shell.Cfg.Theme ?? "auto").ToLowerInvariant();
            if (t == "dark") return true;
            if (t == "light") return false;
            try
            {
                using (var k = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize"))
                {
                    object v = k == null ? null : k.GetValue("AppsUseLightTheme");
                    return v is int && (int)v == 0;
                }
            }
            catch { return true; }
        }
    }
}
