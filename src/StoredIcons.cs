using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Web.Script.Serialization;

namespace Galet
{
    /// <summary>
    /// Raccourcis rangés dans un dossier du bureau : s'ils ont été rangés avec une icône stylisée (fichier .ico
    /// fabriqué par Galet), cette icône finit par être supprimée au ménage et le raccourci n'a plus d'image.
    /// On leur rend ici leur vraie icône ; le style choisi est de toute façon appliqué à l'affichage.
    /// </summary>
    static class StoredIcons
    {
        static bool Generated(string file)
        {
            return file != null && file.IndexOf(@"\icones-bureau\", StringComparison.OrdinalIgnoreCase) >= 0;
        }

        static string FilePart(string location)
        {
            if (string.IsNullOrEmpty(location)) return "";
            int comma = location.LastIndexOf(',');
            int n;
            string f = comma > 0 && int.TryParse(location.Substring(comma + 1).Trim(), out n) ? location.Substring(0, comma) : location;
            return Environment.ExpandEnvironmentVariables(f.Trim().Trim('"'));
        }

        static bool Usable(string location)
        {
            string f = FilePart(location);
            return f.Length > 0 && !Generated(f) && File.Exists(f);
        }

        /// <summary>Répare tous les raccourcis rangés. Renvoie le nombre d'icônes retrouvées.</summary>
        public static int Repair(GaletConfig cfg)
        {
            int n = 0;
            foreach (var f in cfg.DesktopFolders)
                foreach (var e in f.Items)
                {
                    try
                    {
                        if (e.Path == null || !File.Exists(e.Path)) continue;
                        if (!e.Path.StartsWith(FolderStore.Root, StringComparison.OrdinalIgnoreCase)) continue;
                        string ext = Path.GetExtension(e.Path).ToLowerInvariant();
                        bool done = ext == ".lnk" ? RepairLnk(e) : ext == ".url" && RepairUrl(e);
                        if (done) { n++; IconHelper.Forget(e.Path); }
                    }
                    catch (Exception ex) { Log.Write("Icône du raccourci rangé " + e.Path + " : " + ex.Message); }
                }
            if (n > 0) Log.Write("Dossiers du bureau : " + n + " icône(s) de raccourci retrouvée(s).");
            return n;
        }

        // ---- .lnk
        static bool RepairLnk(FolderEntry e)
        {
            dynamic shell = Activator.CreateInstance(Type.GetTypeFromProgID("WScript.Shell"));
            dynamic lnk = shell.CreateShortcut(e.Path);
            string current = lnk.IconLocation;
            string file = FilePart(current);
            if (file.Length == 0 || (!Generated(file) && File.Exists(file))) return false; // icône normale
            string target = lnk.TargetPath, args = lnk.Arguments;

            string wanted = DesktopIcons.TakeOriginal(e.Origin);
            if (!Usable(wanted)) wanted = Riot(args);
            if (wanted == null) wanted = !string.IsNullOrEmpty(target) && File.Exists(target) ? target + ",0" : ",0";
            lnk.IconLocation = wanted;
            lnk.Save();
            return true;
        }

        /// <summary>Jeux Riot (Valorant, LoL…) : le raccourci lance le client Riot, la vraie icône est dans ses métadonnées.</summary>
        static string Riot(string args)
        {
            if (string.IsNullOrEmpty(args)) return null;
            var p = Regex.Match(args, @"--launch-product=([\w\-]+)");
            if (!p.Success) return null;
            var l = Regex.Match(args, @"--launch-patchline=([\w\-]+)");
            string id = p.Groups[1].Value + "." + (l.Success ? l.Groups[1].Value : "live");
            string ico = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "Riot Games", "Metadata", id, id + ".ico");
            return File.Exists(ico) ? ico + ",0" : null;
        }

        // ---- .url
        static bool RepairUrl(FolderEntry e)
        {
            var lines = File.ReadAllLines(e.Path).ToList();
            string iconFile = Get(lines, "IconFile");
            if (string.IsNullOrEmpty(iconFile)) return false;
            if (!Generated(iconFile) && File.Exists(Environment.ExpandEnvironmentVariables(iconFile))) return false;
            string url = Get(lines, "URL") ?? "";

            string file = null, index = "0";
            string saved = DesktopIcons.TakeOriginal(e.Origin); // « fichier|index »
            if (saved != null)
            {
                var o = saved.Split('|');
                if (Usable(o[0])) { file = o[0]; if (o.Length > 1 && o[1].Length > 0) index = o[1]; }
            }
            if (file == null) file = Epic(url);
            if (file == null) file = SameUrlElsewhere(url, out index);

            lines.RemoveAll(l => Key(l) == "iconfile" || Key(l) == "iconindex");
            if (file != null) { lines.Add("IconFile=" + file); lines.Add("IconIndex=" + (index ?? "0")); }
            File.WriteAllLines(e.Path, lines);
            return file != null;
        }

        /// <summary>Jeux Epic : l'adresse du raccourci donne l'identifiant du jeu, et la fiche d'installation son programme.</summary>
        static string Epic(string url)
        {
            var m = Regex.Match(url, @"^com\.epicgames\.launcher://apps/([^?/]+)", RegexOptions.IgnoreCase);
            if (!m.Success) return null;
            var ids = Uri.UnescapeDataString(m.Groups[1].Value).Split(':');
            string dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "Epic", "EpicGamesLauncher", "Data", "Manifests");
            if (!Directory.Exists(dir)) return null;
            foreach (var item in Directory.GetFiles(dir, "*.item"))
            {
                try
                {
                    var d = new JavaScriptSerializer().Deserialize<Dictionary<string, object>>(File.ReadAllText(item));
                    string app = d.ContainsKey("AppName") ? d["AppName"] as string : null;
                    if (app == null || !ids.Any(i => string.Equals(i, app, StringComparison.OrdinalIgnoreCase))) continue;
                    string where = d.ContainsKey("InstallLocation") ? d["InstallLocation"] as string : null;
                    string exe = d.ContainsKey("LaunchExecutable") ? d["LaunchExecutable"] as string : null;
                    if (where == null || exe == null) continue;
                    string full = Path.Combine(where, exe.Replace('/', '\\'));
                    if (File.Exists(full)) return full;
                }
                catch { }
            }
            return null;
        }

        /// <summary>Un autre raccourci (menu Démarrer, bureau) vers la même adresse a peut-être encore sa bonne icône.</summary>
        static string SameUrlElsewhere(string url, out string index)
        {
            index = "0";
            if (url.Length == 0) return null;
            var roots = new[]
            {
                Environment.GetFolderPath(Environment.SpecialFolder.Programs), Environment.GetFolderPath(Environment.SpecialFolder.CommonPrograms),
                Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), Environment.GetFolderPath(Environment.SpecialFolder.CommonDesktopDirectory)
            };
            foreach (var root in roots.Where(Directory.Exists))
            {
                try
                {
                    foreach (var f in Directory.EnumerateFiles(root, "*.url", SearchOption.AllDirectories))
                    {
                        var lines = File.ReadAllLines(f).ToList();
                        if (!string.Equals(Get(lines, "URL"), url, StringComparison.OrdinalIgnoreCase)) continue;
                        string ico = Get(lines, "IconFile");
                        if (!Usable(ico)) continue;
                        index = Get(lines, "IconIndex") ?? "0";
                        return ico;
                    }
                }
                catch { }
            }
            return null;
        }

        static string Key(string line)
        {
            int eq = line.IndexOf('=');
            return eq > 0 ? line.Substring(0, eq).Trim().ToLowerInvariant() : "";
        }

        static string Get(List<string> lines, string key)
        {
            foreach (var l in lines) if (Key(l) == key.ToLowerInvariant()) return l.Substring(l.IndexOf('=') + 1).Trim();
            return null;
        }
    }
}
