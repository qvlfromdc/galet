using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Web.Script.Serialization;
using Microsoft.Win32;

namespace Galet
{
    /// <summary>
    /// QvL Client, l'appli d'avant Galet : deux docks en même temps se gênent. Galet le ferme, l'empêche de revenir au démarrage
    /// de Windows et reprend ses fonds d'écran et ses dossiers. QvL Client n'est ni désinstallé ni effacé.
    /// </summary>
    static class OldClient
    {
        const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
        static readonly string[] Names = { "CowDog", "Halo" }; // ses deux noms internes

        internal static string TestRoot; // essais automatiques : faux dossiers, ni registre ni processus touchés
        static string Data { get { return Path.Combine(TestRoot ?? Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "CowDog"); } }
        static string Programs { get { return Path.Combine(TestRoot ?? Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), @"Programs\CowDog"); } }
        static string Config { get { return Path.Combine(Data, "config.json"); } }

        static bool Running(string app)
        {
            Mutex m;
            if (!Mutex.TryOpenExisting("Local\\" + app + ".Dock.SingleInstance", out m)) return false;
            m.Dispose();
            return true;
        }

        /// <summary>Demande au dock de se fermer, comme son bouton Quitter. Vrai s'il est parti.</summary>
        internal static bool AskToQuit(string app)
        {
            EventWaitHandle quit;
            if (EventWaitHandle.TryOpenExisting("Local\\" + app + ".Dock.Quit", out quit)) { quit.Set(); quit.Dispose(); }
            for (int i = 0; i < 50 && Running(app); i++) Thread.Sleep(150);
            return !Running(app);
        }

        /// <summary>Ferme QvL Client proprement (il rend la barre des tâches) et coupe son démarrage automatique.</summary>
        public static void Retire()
        {
            try
            {
                bool was = TestRoot == null && Running("Halo"), startup = false;
                if (was && !AskToQuit("Halo")) { Log.Write("QvL Client ne répond pas : il reste ouvert jusqu'au prochain démarrage."); was = false; }
                if (TestRoot == null)
                    using (var k = Registry.CurrentUser.OpenSubKey(RunKey, true))
                        foreach (var n in Names)
                            if (k != null && k.GetValue(n) != null) { k.DeleteValue(n, false); startup = true; }
                // Son réglage aussi : sinon il se remettrait au démarrage dès qu'on l'ouvre.
                if (File.Exists(Config))
                {
                    string t = File.ReadAllText(Config, Encoding.UTF8), n = Regex.Replace(t, "(\"StartWithWindows\"\\s*:\\s*)true", "${1}false");
                    if (n != t) { File.WriteAllText(Config, n, new UTF8Encoding(false)); startup = true; }
                }
                if (TestRoot == null && (was || startup))
                    foreach (var n in Names)
                        using (var p = Process.Start(new ProcessStartInfo("schtasks.exe", "/Delete /TN \"" + n + "\" /F") { UseShellExecute = false, CreateNoWindow = true }))
                            p.WaitForExit(8000);
                if (was || startup) Log.Write("QvL Client " + (was ? "fermé, " : "") + "ne démarre plus avec Windows.");
            }
            catch (Exception ex) { Log.Write("QvL Client : " + ex.Message); }
        }

        /// <summary>Reprend une seule fois les fonds et les dossiers de QvL Client. À appeler quand le dock de Galet est arrêté.</summary>
        public static void Import(string installDir)
        {
            string marker = Path.Combine(TestRoot != null ? Path.Combine(TestRoot, "Galet") : GaletConfig.Folder, "qvl-repris.txt");
            try
            {
                if (File.Exists(marker) || !File.Exists(Config)) return;
                var old = new JavaScriptSerializer { MaxJsonLength = 50 << 20 }.Deserialize<GaletConfig>(File.ReadAllText(Config, Encoding.UTF8));
                if (old == null) return;
                var cfg = GaletConfig.Load();
                int fonds, dossiers;
                Merge(old, cfg, installDir, TestRoot != null ? Path.Combine(TestRoot, "Galet") : GaletConfig.Folder, out fonds, out dossiers);
                if (TestRoot != null) { Tested = cfg; File.WriteAllText(marker, "Fait."); return; }
                if (fonds + dossiers > 0) cfg.Save();
                File.WriteAllText(marker, "Fait.");
                Log.Write("Repris de QvL Client : " + fonds + " fond(s), " + dossiers + " dossier(s).");
            }
            catch (Exception ex) { Log.Write("Reprise de QvL Client : " + ex.Message); }
        }
        internal static GaletConfig Tested;

        static bool Under(string path, string dir) { return path.StartsWith(dir + "\\", StringComparison.OrdinalIgnoreCase); }

        static void Merge(GaletConfig old, GaletConfig cfg, string installDir, string folder, out int fonds, out int dossiers)
        {
            fonds = dossiers = 0;
            if (cfg.WallpaperLooks == null) cfg.WallpaperLooks = new Dictionary<string, string>();
            // Réglages déjà copiés auparavant : on ne ramène pas ce qui a été retiré depuis.
            var mine = new HashSet<string>(cfg.Library, StringComparer.OrdinalIgnoreCase);
            if (old.Library != null && old.Library.Any(p => p != null && mine.Contains(p))) return;

            // Un fond rangé chez QvL Client est copié : il survit si QvL Client est désinstallé.
            var moved = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            Func<string, string> take = p =>
            {
                if (string.IsNullOrEmpty(p) || !File.Exists(p)) return null;
                string to;
                if (moved.TryGetValue(p, out to)) return to;
                to = Under(p, Programs) ? Path.Combine(installDir, p.Substring(Programs.Length + 1)) : Under(p, Data) ? Path.Combine(folder, p.Substring(Data.Length + 1)) : p;
                if (to != p && !File.Exists(to)) { Directory.CreateDirectory(Path.GetDirectoryName(to)); File.Copy(p, to); }
                return moved[p] = to;
            };
            foreach (var p in old.Library ?? new List<string>())
            {
                string to = null;
                try { to = take(p); } catch (Exception ex) { Log.Write("Fond de QvL Client : " + ex.Message); }
                if (to == null || !mine.Add(to)) continue;
                cfg.Library.Add(to);
                fonds++;
                string look;
                if (old.WallpaperLooks != null && old.WallpaperLooks.TryGetValue(p.ToLowerInvariant(), out look) && !cfg.WallpaperLooks.ContainsKey(to.ToLowerInvariant()))
                    cfg.WallpaperLooks[to.ToLowerInvariant()] = look;
            }
            if (string.IsNullOrEmpty(cfg.AnimatedWallpaper))
            {
                string now = null;
                try { now = take(old.AnimatedWallpaper); } catch { }
                if (now != null)
                {
                    cfg.LookOwner = ""; // les couleurs retenues pour ce fond arrivent avec lui
                    cfg.AnimatedWallpaper = now;
                    cfg.FollowWallpaper();
                    fonds = Math.Max(1, fonds);
                }
            }

            if (cfg.DesktopFolders.Count == 0 && old.DesktopFolders != null)
                foreach (var f in old.DesktopFolders.Where(f => f.Id != null && f.Items != null))
                {
                    var copy = new DesktopFolder { Id = f.Id, Name = f.Name, X = -1, Y = -1, Items = new List<FolderEntry>() };
                    foreach (var e in f.Items)
                    {
                        string to = null;
                        try { to = take(e.Path); } catch { }
                        if (to != null) copy.Items.Add(new FolderEntry { Path = to, Origin = e.Origin ?? (to != e.Path ? Path.Combine(FolderStore.UserDesktop, Path.GetFileName(to)) : null), Name = e.Name });
                    }
                    cfg.DesktopFolders.Add(copy);
                    dossiers++;
                }
        }
    }
}
