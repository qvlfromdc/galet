using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;
using System.Web.Script.Serialization;

namespace Galet
{
    /// <summary>
    /// Le lien entre Claude Code et la jauge du dock, par le moyen prévu par Claude Code : la « ligne d'état ».
    /// Claude Code lance notre petit script et lui donne les pourcentages ; le script les note dans le dossier de Galet.
    /// Galet ne lit jamais la connexion de la personne et n'envoie rien sur Internet pour cette jauge.
    /// </summary>
    static class ClaudeLien
    {
        const string ScriptName = "galet-claude.ps1";
        static string Home { get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".claude"); } }
        public static string TestHome, TestData; // bancs d'essai
        static string ClaudeDir { get { return TestHome ?? Home; } }
        static string DataDir { get { return TestData ?? GaletConfig.Folder; } }
        static string Settings { get { return Path.Combine(ClaudeDir, "settings.json"); } }
        static string Script { get { return Path.Combine(DataDir, ScriptName); } }
        public static string LimitsFile { get { return Path.Combine(DataDir, "claude-limites.json"); } }

        const string Code =
@"# Jauge Claude de Galet : note les pourcentages que Claude Code donne a sa ligne d'etat. Rien d'autre n'est garde ni envoye.
$ErrorActionPreference = 'SilentlyContinue'
$j = [Console]::In.ReadToEnd() | ConvertFrom-Json
$l = $j.rate_limits
if ($l.five_hour -or $l.seven_day) {
  $o = @{ five_hour = $l.five_hour; seven_day = $l.seven_day } | ConvertTo-Json -Depth 4 -Compress
  $f = Join-Path $PSScriptRoot 'claude-limites.json'
  $t = $f + '.' + $PID
  [IO.File]::WriteAllText($t, $o)
  Move-Item -LiteralPath $t -Destination $f -Force
  $p = @()
  if ($l.five_hour) { $p += '5 h : ' + [math]::Round($l.five_hour.used_percentage) + ' %' }
  if ($l.seven_day) { $p += '7 j : ' + [math]::Round($l.seven_day.used_percentage) + ' %' }
  $p -join '   '
}
";

        /// <summary>Claude Code est passé sur ce PC.</summary>
        public static bool Present { get { return Directory.Exists(ClaudeDir); } }

        static Dictionary<string, object> Parse(string text)
        {
            return new JavaScriptSerializer { MaxJsonLength = int.MaxValue }.Deserialize<Dictionary<string, object>>(text);
        }

        /// <summary>Branche la ligne d'état. Renvoie null si c'est fait, sinon la raison en clair. Les autres réglages ne bougent pas.</summary>
        public static string Connect()
        {
            if (!Present) return "Claude Code n’est pas installé sur ce PC. Installe-le et connecte-toi, puis rallume la jauge.";
            string text = File.Exists(Settings) ? File.ReadAllText(Settings, Encoding.UTF8) : "{}";
            if (text.Trim().Length == 0) text = "{}";
            Dictionary<string, object> before;
            try { before = Parse(text); } catch { before = null; }
            if (before == null) return "Le fichier de réglages de Claude Code est illisible. Galet n’y a pas touché.";
            Directory.CreateDirectory(DataDir);
            File.WriteAllText(Script, Code, new UTF8Encoding(true));
            if (before.ContainsKey("statusLine"))
            {
                if (Block.IsMatch(text)) return null;
                return "Tu as déjà une ligne d’état personnalisée dans Claude Code. Galet ne la remplace pas, donc la jauge ne peut pas se mettre à jour.";
            }
            string command = "powershell -NoProfile -ExecutionPolicy Bypass -File \"" + Script.Replace('\\', '/') + "\"";
            string line = "\n  \"statusLine\": { \"type\": \"command\", \"command\": " + new JavaScriptSerializer().Serialize(command) + " }" + (before.Count > 0 ? "," : "\n");
            string after = text.Insert(text.IndexOf('{') + 1, line);
            var check = Parse(after);
            if (check.Count != before.Count + 1) return "Les réglages de Claude Code n’ont pas pu être complétés. Galet n’y a pas touché.";
            Write(after);
            return null;
        }

        static readonly Regex Block = new Regex("(,?)\\s*\"statusLine\"\\s*:\\s*\\{[^{}]*" + Regex.Escape(ScriptName) + "[^{}]*\\}\\s*(,?)");

        /// <summary>Retire seulement notre ligne d'état.</summary>
        public static void Disconnect()
        {
            try
            {
                if (File.Exists(Settings))
                {
                    string text = File.ReadAllText(Settings, Encoding.UTF8);
                    if (Block.IsMatch(text))
                    {
                        int n = Parse(text).Count;
                        string after = Block.Replace(text, m => m.Groups[1].Length > 0 && m.Groups[2].Length > 0 ? ",\n  " : "\n  ", 1);
                        if (Parse(after).Count == n - 1) Write(after);
                    }
                }
                File.Delete(Script);
                File.Delete(LimitsFile);
            }
            catch (Exception ex) { Log.Write("Jauge Claude : " + ex.Message); }
        }

        static void Write(string text)
        {
            string tmp = Settings + ".galet";
            File.WriteAllText(tmp, text, new UTF8Encoding(false));
            if (File.Exists(Settings)) File.Replace(tmp, Settings, Settings + ".avant-galet");
            else File.Move(tmp, Settings);
        }
    }
}
