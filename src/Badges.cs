using System;
using System.Collections.Generic;
using System.Text;
using System.Text.RegularExpressions;
using System.Windows.Interop;

namespace Galet
{
    /// <summary>
    /// Pastilles de notification des applis, à partir de deux signaux que les applis donnent à Windows :
    ///  - le compteur dans le titre de leurs fenêtres, même cachées (Discord « (3) … », WhatsApp, Telegram, Teams…) ;
    ///  - le clignotement « attention » d'une fenêtre (nouveau message), effacé quand on ouvre l'appli ;
    ///  - les notifications arrivées dans le centre de notifications de Windows (mails, messages…) depuis la dernière
    ///    fois qu'on a ouvert l'appli, si l'accès aux notifications a déjà été accordé à Galet.
    /// </summary>
    static class Badges
    {
        public class Info { public int Count; public bool Dot; }

        [System.Runtime.InteropServices.DllImport("user32.dll")] static extern bool RegisterShellHookWindow(IntPtr h);
        [System.Runtime.InteropServices.DllImport("user32.dll")] static extern bool DeregisterShellHookWindow(IntPtr h);

        static HwndSource hookWindow;
        static uint shellMsg;
        static readonly HashSet<IntPtr> attention = new HashSet<IntPtr>();
        static Dictionary<string, Info> current = new Dictionary<string, Info>(StringComparer.OrdinalIgnoreCase);
        static DateTime lastScan = DateTime.MinValue;

        // « (3) Discord », « (12) WhatsApp », « Telegram (5) », « • Discord » (non lu sans compteur)
        static readonly Regex Leading = new Regex(@"^\s*[\(\[](\d{1,4})\+?[\)\]]\s");
        static readonly Regex Trailing = new Regex(@"\s[\(\[](\d{1,4})\+?[\)\]]\s*$");
        static readonly Regex DotPrefix = new Regex(@"^\s*[•●*]\s");

        public static void Start()
        {
            if (hookWindow != null) return;
            var p = new HwndSourceParameters("Galet — notifications") { Width = 0, Height = 0, WindowStyle = 0, ExtendedWindowStyle = 0x80 /*TOOLWINDOW*/ };
            hookWindow = new HwndSource(p);
            shellMsg = Native.RegisterWindowMessage("SHELLHOOK");
            hookWindow.AddHook(WndProc);
            RegisterShellHookWindow(hookWindow.Handle);
        }

        public static void Stop()
        {
            if (hookWindow == null) return;
            try { DeregisterShellHookWindow(hookWindow.Handle); hookWindow.Dispose(); } catch { }
            hookWindow = null;
        }

        static IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
        {
            if (shellMsg != 0 && msg == (int)shellMsg)
            {
                int code = wParam.ToInt32() & 0x7FFF;
                IntPtr w = WindowTracker.RootOf(lParam);
                if ((wParam.ToInt32() & 0xFFFF) == 0x8006 /*HSHELL_FLASH*/) { attention.Add(w); lastScan = DateTime.MinValue; }
                else if (code == 4 /*WINDOWACTIVATED*/) { attention.Remove(w); attention.Remove(lParam); lastScan = DateTime.MinValue; MarkSeen(w); }
                else if (code == 6 /*REDRAW : titre changé*/) lastScan = DateTime.MinValue;
            }
            return IntPtr.Zero;
        }

        /// <summary>Pastille pour une appli (chemin de son .exe), mise à jour au plus toutes les 1,5 s.</summary>
        public static Info For(string exePath)
        {
            if (string.IsNullOrEmpty(exePath)) return null;
            if ((DateTime.Now - lastScan).TotalMilliseconds > 1500) Scan();
            Info i;
            if (current.TryGetValue(exePath, out i)) return i;
            if (current.TryGetValue(System.IO.Path.GetFileName(exePath), out i)) return i;
            return null;
        }

        // ------------------------------------------------------------------ Centre de notifications
        static List<NotifItem> toasts = new List<NotifItem>();
        static DateTime lastToasts = DateTime.MinValue;
        static bool readingToasts;
        static readonly Dictionary<string, DateTime> seen = new Dictionary<string, DateTime>(StringComparer.OrdinalIgnoreCase);
        static readonly DateTime started = DateTime.Now;

        /// <summary>L'appli vient de passer au premier plan : ses notifications sont considérées comme vues.</summary>
        static void MarkSeen(IntPtr w)
        {
            try
            {
                uint pid; Native.GetWindowThreadProcessId(w, out pid);
                string path = WindowTracker.ProcessPath(pid);
                if (!string.IsNullOrEmpty(path)) seen[System.IO.Path.GetFileNameWithoutExtension(path)] = DateTime.Now;
            }
            catch { }
        }

        static async void RefreshToasts()
        {
            if (readingToasts) return;
            readingToasts = true; lastToasts = DateTime.Now;
            try { if (Notifs.Allowed) toasts = await Notifs.Read(); }
            catch { }
            finally { readingToasts = false; }
        }

        /// <summary>Le nom « utile » d'une appli pour la reconnaître : minuscules, sans espaces ni ponctuation.</summary>
        static string Plain(string s)
        {
            if (s == null) return "";
            var sb = new StringBuilder();
            foreach (char ch in s.ToLowerInvariant()) if (char.IsLetterOrDigit(ch)) sb.Append(ch);
            return sb.ToString();
        }

        /// <summary>Ajoute à la pastille les notifications non vues de cette appli (reconnue par son programme ou son nom).</summary>
        public static Info WithToasts(Info info, string exePath, string name)
        {
            if ((DateTime.Now - lastToasts).TotalSeconds > 4) RefreshToasts();
            if (toasts.Count == 0) return info;
            string exe = string.IsNullOrEmpty(exePath) ? "" : System.IO.Path.GetFileNameWithoutExtension(exePath);
            string pe = Plain(exe), pn = Plain(name);
            if (pe == "explorer" || (pe.Length < 3 && pn.Length < 3)) return info;
            DateTime since;
            if (!seen.TryGetValue(exe, out since)) since = started;
            int n = 0;
            foreach (var t in toasts)
            {
                if (t.Time <= since) continue;
                string app = Plain(t.App), id = Plain(t.AppId);
                bool match = (pn.Length >= 3 && (app == pn || (pn.Length >= 5 && app.Contains(pn)) || (app.Length >= 5 && pn.Contains(app))))
                          || (pe.Length >= 4 && (id.Contains(pe) || app == pe));
                if (match) n++;
            }
            if (n == 0) return info;
            return new Info { Count = Math.Max(n, info == null ? 0 : info.Count), Dot = info != null && info.Dot };
        }

        static void Scan()
        {
            lastScan = DateTime.Now;
            var map = new Dictionary<string, Info>(StringComparer.OrdinalIgnoreCase);
            uint self = (uint)System.Diagnostics.Process.GetCurrentProcess().Id;
            attention.RemoveWhere(h => !Native.IsWindow(h));

            Native.EnumWindows(delegate (IntPtr h, IntPtr l)
            {
                if (Native.GetWindow(h, 4 /*GW_OWNER*/) != IntPtr.Zero) return true;
                int len = Native.GetWindowTextLength(h);
                bool flagged = attention.Contains(h);
                if (len == 0 && !flagged) return true;
                uint pid;
                Native.GetWindowThreadProcessId(h, out pid);
                if (pid == self) return true;

                string path = WindowTracker.ProcessPath(pid);
                if (string.IsNullOrEmpty(path)) return true;
                string exe = System.IO.Path.GetFileNameWithoutExtension(path).ToLowerInvariant();
                if (exe == "explorer") return true; // un dossier nommé « Photos (2) » n'est pas une notification

                int count = 0; bool dot = flagged;
                if (len > 0)
                {
                    var sb = new StringBuilder(len + 1);
                    Native.GetWindowText(h, sb, sb.Capacity);
                    string t = sb.ToString();
                    var m = Leading.Match(t);
                    // Compteur en fin de titre : seulement pour les messageries qui l'affichent ainsi (Telegram…)
                    if (!m.Success && (exe.Contains("telegram") || exe.Contains("signal") || exe.Contains("whatsapp"))) m = Trailing.Match(t);
                    if (m.Success) int.TryParse(m.Groups[1].Value, out count);
                    else if (DotPrefix.IsMatch(t)) dot = true;
                }
                if (count == 0 && !dot) return true;
                foreach (var key in new[] { path, System.IO.Path.GetFileName(path) })
                {
                    Info i;
                    if (!map.TryGetValue(key, out i)) { i = new Info(); map[key] = i; }
                    i.Count = Math.Max(i.Count, count);
                    i.Dot |= dot;
                }
                return true;
            }, IntPtr.Zero);
            current = map;
        }
    }
}
