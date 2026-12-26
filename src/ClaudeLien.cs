using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;
using System.Web.Script.Serialization;

namespace Galet
{
    /// <summary>
    /// Le lien entre Claude Code et la jauge du dock : Galet lance sans fenêtre la commande officielle « /usage » de Claude Code
    /// et lit les pourcentages affichés. Cette commande n'envoie aucun message à Claude et ne consomme rien.
    /// Galet ne lit jamais la connexion de la personne : c'est Claude Code, déjà connecté, qui répond.
    /// </summary>
    static class ClaudeLien
    {
        public static string TestHome, TestData, TestExe; // bancs d'essai
        static string User { get { return Environment.GetFolderPath(Environment.SpecialFolder.UserProfile); } }
        static string ClaudeDir { get { return TestHome ?? Path.Combine(User, ".claude"); } }
        static string DataDir { get { return TestData ?? GaletConfig.Folder; } }
        /// <summary>Les derniers chiffres connus, pour les retrouver dès l'ouverture.</summary>
        public static string LimitsFile { get { return Path.Combine(DataDir, "claude-limites.json"); } }

        public class Limits
        {
            public double Session = -1, Week = -1;
            public DateTime? SessionReset, WeekReset; // heure locale
        }

        /// <summary>Une raison à montrer telle quelle.</summary>
        public class Reason : Exception { public Reason(string m) : base(m) { } }

        static bool stopped; // garde-fou : la commande a coûté quelque chose, on ne la relance plus

        /// <summary>Le programme Claude Code de ce PC, ou null. (L'appli de bureau Claude n'est pas Claude Code.)</summary>
        public static string Find()
        {
            if (TestExe != null) return File.Exists(TestExe) ? TestExe : null;
            string roaming = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
            string local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            var places = new List<string>
            {
                Path.Combine(User, @".local\bin\claude.exe"),
                Path.Combine(local, @"Microsoft\WinGet\Links\claude.exe"),
                Path.Combine(roaming, @"npm\claude.cmd")
            };
            foreach (var d in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(';'))
            {
                string dir = d.Trim().Trim('"');
                if (dir.Length == 0 || dir.IndexOf("WindowsApps", StringComparison.OrdinalIgnoreCase) >= 0) continue;
                try { places.Add(Path.Combine(dir, "claude.exe")); places.Add(Path.Combine(dir, "claude.cmd")); } catch { }
            }
            foreach (var p in places) if (File.Exists(p)) return p;
            return null;
        }

        /// <summary>Demande les pourcentages à Claude Code (2 à 4 s, jamais sur le fil de l'interface).</summary>
        public static Limits Ask()
        {
            if (stopped) throw new Reason("Cette version de Claude Code ne donne pas ses limites. Mets-la à jour, puis relance Galet");
            string exe = Find();
            if (exe == null) throw new Reason("Claude Code n’est pas installé sur ce PC");
            string args = "--safe-mode -p \"/usage\" --output-format json --no-session-persistence";
            bool cmd = exe.EndsWith(".cmd", StringComparison.OrdinalIgnoreCase);
            string empty = Path.Combine(DataDir, "claude"); // dossier vide : aucun projet n'est lu
            Directory.CreateDirectory(empty);
            var info = new ProcessStartInfo
            {
                FileName = cmd ? Path.Combine(Environment.SystemDirectory, "cmd.exe") : exe,
                Arguments = cmd ? "/d /s /c \"\"" + exe + "\" " + args + "\"" : args,
                WorkingDirectory = empty,
                UseShellExecute = false, CreateNoWindow = true,
                RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true,
                StandardOutputEncoding = Encoding.UTF8, StandardErrorEncoding = Encoding.UTF8
            };
            using (var p = Process.Start(info))
            {
                try { p.PriorityClass = ProcessPriorityClass.BelowNormal; } catch { }
                p.StandardInput.Close();
                var text = p.StandardOutput.ReadToEndAsync();
                var err = p.StandardError.ReadToEndAsync();
                if (!p.WaitForExit(45000))
                {
                    Kill(p.Id);
                    throw new Reason("Claude Code n’a pas répondu");
                }
                if (!text.Wait(5000)) throw new Reason("Claude Code n’a pas répondu");
                return FromJson(text.Result);
            }
        }

        static void Kill(int id)
        {
            try
            {
                var k = Process.Start(new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "taskkill.exe"), "/T /F /PID " + id) { UseShellExecute = false, CreateNoWindow = true });
                k.WaitForExit(5000);
            }
            catch { }
        }

        public static Limits FromJson(string json)
        {
            Dictionary<string, object> d = null;
            try { d = new JavaScriptSerializer { MaxJsonLength = int.MaxValue }.Deserialize<Dictionary<string, object>>(json); } catch { }
            object v;
            if (d == null) throw new Reason("Cette version de Claude Code ne donne pas ses limites. Mets-la à jour");
            if (d.TryGetValue("total_cost_usd", out v) && v != null && Convert.ToDouble(v, CultureInfo.InvariantCulture) > 0)
            {
                stopped = true; // comprise comme un message : plus jamais
                throw new Reason("Cette version de Claude Code ne donne pas ses limites. Mets-la à jour, puis relance Galet");
            }
            var l = Read(d.TryGetValue("result", out v) ? v as string : null, DateTime.Now);
            if (l == null) throw new Reason("Claude Code ne donne pas de limites : ouvre-le et connecte-toi avec un abonnement Claude payant");
            return l;
        }

        static readonly Regex Line = new Regex(@"^\s*Current (?<quoi>session|week \(all models\)):\s*(?<n>\d+(\.\d+)?)\s*%\s*used(.*?\bresets (?<quand>[^(]+))?", RegexOptions.IgnoreCase | RegexOptions.Multiline);

        /// <summary>Lit « Current session: 66% used · 2h 41m of 5h · resets Dec 26, 4:20am (Europe/Paris) ». Null s'il n'y a aucun chiffre.</summary>
        public static Limits Read(string text, DateTime now)
        {
            if (string.IsNullOrEmpty(text)) return null;
            var l = new Limits();
            foreach (Match m in Line.Matches(text.Replace('\u202f', ' ').Replace('\u00a0', ' ').Replace("\r", "")))
            {
                double n = double.Parse(m.Groups["n"].Value, CultureInfo.InvariantCulture);
                var at = m.Groups["quand"].Success ? Moment(m.Groups["quand"].Value, now) : null;
                if (m.Groups["quoi"].Value.StartsWith("s", StringComparison.OrdinalIgnoreCase)) { l.Session = n; l.SessionReset = at; }
                else { l.Week = n; l.WeekReset = at; }
            }
            return l.Session < 0 && l.Week < 0 ? null : l;
        }

        static readonly string[] Full = { "MMM d, yyyy, h:mmtt", "MMM d, yyyy, htt" };
        static readonly string[] Day = { "MMM d, h:mmtt", "MMM d, htt" };
        static readonly string[] Hour = { "h:mmtt", "htt" };

        static DateTime? Moment(string s, DateTime now)
        {
            s = s.Trim().Replace(" am", "am").Replace(" pm", "pm").Replace(" at ", ", ");
            var us = CultureInfo.InvariantCulture;
            DateTime t;
            if (DateTime.TryParseExact(s, Full, us, DateTimeStyles.None, out t)) return t;
            var h = DateTime.TryParseExact("2000 " + s, Array.ConvertAll(Hour, f => "yyyy " + f), us, DateTimeStyles.None, out t);
            if (h) { t = now.Date + t.TimeOfDay; return t < now.AddMinutes(-2) ? t.AddDays(1) : t; }
            if (DateTime.TryParseExact(now.Year + " " + s, Array.ConvertAll(Day, f => "yyyy " + f), us, DateTimeStyles.None, out t))
                return t < now.AddDays(-30) ? t.AddYears(1) : t;
            return null;
        }

        // ------------------------------------------------------------------ Ancienne méthode

        const string OldScript = "galet-claude.ps1";
        static readonly Regex Block = new Regex("(,?)\\s*\"statusLine\"\\s*:\\s*\\{[^{}]*" + Regex.Escape(OldScript) + "[^{}]*\\}\\s*(,?)");

        /// <summary>Avant, Galet ajoutait une ligne d'état aux réglages de Claude Code : on retire la nôtre, et seulement elle.</summary>
        public static void RemoveOld()
        {
            try
            {
                string settings = Path.Combine(ClaudeDir, "settings.json"), script = Path.Combine(DataDir, OldScript);
                if (File.Exists(settings))
                {
                    string text = File.ReadAllText(settings, Encoding.UTF8);
                    if (Block.IsMatch(text))
                    {
                        var json = new JavaScriptSerializer { MaxJsonLength = int.MaxValue };
                        int n = json.Deserialize<Dictionary<string, object>>(text).Count;
                        string after = Block.Replace(text, m => m.Groups[1].Length > 0 && m.Groups[2].Length > 0 ? ",\n  " : "\n  ", 1);
                        if (json.Deserialize<Dictionary<string, object>>(after).Count != n - 1) return;
                        string tmp = settings + ".galet";
                        File.WriteAllText(tmp, after, new UTF8Encoding(false));
                        File.Replace(tmp, settings, settings + ".avant-galet");
                    }
                }
                if (File.Exists(script)) File.Delete(script);
            }
            catch (Exception ex) { Log.Write("Jauge Claude : " + ex.Message); }
        }

        /// <summary>Désinstallation : plus rien de la jauge ne reste.</summary>
        public static void Forget()
        {
            RemoveOld();
            try { File.Delete(LimitsFile); } catch { }
        }
    }
}
