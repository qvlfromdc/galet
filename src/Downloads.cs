using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Windows.Automation;
using Microsoft.Win32;

namespace Galet
{
    /// <summary>
    /// Progression affichée par les applis sur leur bouton de la barre des tâches (téléchargements du navigateur,
    /// copies de fichiers, installateurs…). La barre Windows est masquée mais Windows tient toujours ces barres à jour :
    /// on les lit par l'automatisation de l'interface. Steam est lu en plus dans ses propres fichiers.
    /// </summary>
    static class TaskProgress
    {
        public class Entry
        {
            public string AppId;   // chemin de l'exe ou identifiant d'appli Windows (AUMID)
            public string Name;    // nom affiché sur le bouton (« Navigateur Opera GX »)
            public double Value;   // 0 à 1
            public bool Steam;
        }

        static volatile Entry[] current = new Entry[0];
        static Thread thread;
        public static Entry[] Current { get { return current; } }

        public static void Start()
        {
            if (thread != null) return;
            thread = new Thread(Loop) { IsBackground = true, Name = "Galet progression", Priority = ThreadPriority.BelowNormal };
            thread.SetApartmentState(ApartmentState.MTA);
            thread.Start();
        }

        static void Loop()
        {
            int n = 0;
            List<Entry> steam = new List<Entry>();
            while (true)
            {
                var list = new List<Entry>();
                try { ReadTaskbar(list); } catch (Exception ex) { if (n % 60 == 0) Log.Write("Progression (barre des tâches) : " + ex.Message); }
                if (n % 3 == 0) { try { steam = ReadSteam(); } catch { steam = new List<Entry>(); } }
                list.AddRange(steam);
                current = list.ToArray();
                n++;
                Thread.Sleep(1200);
            }
        }

        // ------------------------------------------------------------------ Barre des tâches

        delegate bool EnumProc(IntPtr h, IntPtr l);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern IntPtr FindWindow(string cls, string title);
        [DllImport("user32.dll")] static extern bool EnumChildWindows(IntPtr parent, EnumProc f, IntPtr l);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int GetClassName(IntPtr h, StringBuilder sb, int n);

        static IntPtr bridge;
        static readonly Condition progressCond = new PropertyCondition(AutomationElement.AutomationIdProperty, "ProgressIndicator");

        static void ReadTaskbar(List<Entry> list)
        {
            IntPtr tray = FindWindow("Shell_TrayWnd", null);
            if (tray == IntPtr.Zero) return;
            if (bridge == IntPtr.Zero || !Native.IsWindow(bridge))
            {
                bridge = IntPtr.Zero;
                EnumChildWindows(tray, (h, l) =>
                {
                    var sb = new StringBuilder(256);
                    GetClassName(h, sb, 256);
                    if (sb.ToString() == "Windows.UI.Composition.DesktopWindowContentBridge") { bridge = h; return false; }
                    return true;
                }, IntPtr.Zero);
                if (bridge == IntPtr.Zero) return;
            }
            var root = AutomationElement.FromHandle(bridge);
            foreach (AutomationElement bar in root.FindAll(TreeScope.Descendants, progressCond))
            {
                try
                {
                    var button = TreeWalker.RawViewWalker.GetParent(bar);
                    while (button != null && button.Current.ClassName != "Taskbar.TaskListButtonAutomationPeer")
                        button = TreeWalker.RawViewWalker.GetParent(button);
                    if (button == null) continue;
                    double v = 0;
                    object p;
                    if (bar.TryGetCurrentPattern(RangeValuePattern.Pattern, out p))
                    {
                        var rv = (RangeValuePattern)p;
                        double max = rv.Current.Maximum;
                        v = max > 0 ? rv.Current.Value / max : 0;
                    }
                    string id = button.Current.AutomationId ?? "";
                    if (id.StartsWith("Appid: ")) id = id.Substring(7);
                    string name = button.Current.Name ?? "";
                    int dash = name.LastIndexOf(" - ");
                    if (dash > 0) name = name.Substring(0, dash);
                    list.Add(new Entry { AppId = ResolveKnownFolder(id), Name = name.Trim(), Value = Math.Max(0, Math.Min(1, v)) });
                }
                catch { }
            }
        }

        [DllImport("shell32.dll")] static extern int SHGetKnownFolderPath(ref Guid id, uint flags, IntPtr token, out IntPtr path);

        /// <summary>« {1AC14E77-…}\WindowsPowerShell\powershell.exe » → « C:\Windows\System32\WindowsPowerShell\powershell.exe ».</summary>
        static string ResolveKnownFolder(string id)
        {
            var m = Regex.Match(id, @"^\{([0-9A-Fa-f\-]{36})\}(\\.*)$");
            if (!m.Success) return id;
            try
            {
                var g = new Guid(m.Groups[1].Value);
                IntPtr p;
                if (SHGetKnownFolderPath(ref g, 0, IntPtr.Zero, out p) == 0)
                {
                    string dir = Marshal.PtrToStringUni(p);
                    Marshal.FreeCoTaskMem(p);
                    return dir + m.Groups[2].Value;
                }
            }
            catch { }
            return id;
        }

        // ------------------------------------------------------------------ Steam

        /// <summary>Jeux en cours de téléchargement ou de mise à jour (fichiers appmanifest_*.acf de chaque bibliothèque).</summary>
        static List<Entry> ReadSteam()
        {
            var result = new List<Entry>();
            string steam = null;
            using (var k = Registry.CurrentUser.OpenSubKey(@"Software\Valve\Steam"))
                if (k != null) steam = k.GetValue("SteamPath") as string;
            if (string.IsNullOrEmpty(steam) || !Directory.Exists(steam)) return result;

            var libs = new List<string> { Path.Combine(steam, "steamapps") };
            string vdf = Path.Combine(steam, @"steamapps\libraryfolders.vdf");
            if (File.Exists(vdf))
                foreach (Match m in Regex.Matches(ReadShared(vdf), "\"path\"\\s+\"([^\"]+)\""))
                    libs.Add(Path.Combine(m.Groups[1].Value.Replace(@"\\", @"\"), "steamapps"));

            long total = 0, done = 0;
            foreach (var lib in libs.Distinct(StringComparer.OrdinalIgnoreCase))
            {
                if (!Directory.Exists(lib)) continue;
                foreach (var acf in Directory.GetFiles(lib, "appmanifest_*.acf"))
                {
                    try
                    {
                        string t = ReadShared(acf);
                        long flags = Num(t, "StateFlags");
                        if ((flags & 1024) == 0) continue; // 1024 : mise à jour en cours (pas en pause ni en file d'attente)
                        long toDl = Num(t, "BytesToDownload"), dl = Num(t, "BytesDownloaded");
                        long toSt = Num(t, "BytesToStage"), st = Num(t, "BytesStaged");
                        if (toDl > 0) { total += toDl; done += Math.Min(dl, toDl); }
                        else if (toSt > 0) { total += toSt; done += Math.Min(st, toSt); }
                    }
                    catch { }
                }
            }
            if (total > 0)
                result.Add(new Entry { AppId = Path.Combine(steam.Replace('/', '\\'), "steam.exe"), Name = "Steam", Value = (double)done / total, Steam = true });
            return result;
        }

        static string ReadShared(string file)
        {
            using (var fs = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
            using (var r = new StreamReader(fs)) return r.ReadToEnd();
        }

        static long Num(string text, string key)
        {
            var m = Regex.Match(text, "\"" + key + "\"\\s+\"(\\d+)\"");
            long v;
            return m.Success && long.TryParse(m.Groups[1].Value, out v) ? v : 0;
        }

        // ------------------------------------------------------------------ Correspondance avec le dock

        [DllImport("shell32.dll")] static extern int SHGetPropertyStoreForWindow(IntPtr hwnd, ref Guid iid, [MarshalAs(UnmanagedType.Interface)] out IPropertyStore store);

        [ComImport, Guid("886D8EEB-8CF2-4446-8D02-CDBA1DBDCF99"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IPropertyStore
        {
            void GetCount(out uint count);
            void GetAt(uint index, out PropertyKey key);
            [PreserveSig] int GetValue(ref PropertyKey key, out PropVariant value);
        }

        [StructLayout(LayoutKind.Sequential)] struct PropertyKey { public Guid Fmtid; public uint Pid; }
        [StructLayout(LayoutKind.Sequential)] struct PropVariant { public ushort Vt; public ushort R1, R2, R3; public IntPtr P; public IntPtr P2; }
        [DllImport("ole32.dll")] static extern int PropVariantClear(ref PropVariant pv);

        static readonly Dictionary<IntPtr, string> aumids = new Dictionary<IntPtr, string>();

        /// <summary>Identifiant d'appli Windows (AUMID) d'une fenêtre, s'il est défini (navigateurs, applis du Store…).</summary>
        static string WindowAumid(IntPtr h)
        {
            string id;
            if (aumids.TryGetValue(h, out id)) return id;
            id = null;
            try
            {
                var iid = typeof(IPropertyStore).GUID;
                IPropertyStore store;
                if (SHGetPropertyStoreForWindow(h, ref iid, out store) == 0 && store != null)
                {
                    var key = new PropertyKey { Fmtid = new Guid("9F4C2855-9F79-4B39-A8D0-E1D42DE1D5F3"), Pid = 5 };
                    PropVariant pv;
                    if (store.GetValue(ref key, out pv) == 0)
                    {
                        if (pv.Vt == 31 /*VT_LPWSTR*/ && pv.P != IntPtr.Zero) id = Marshal.PtrToStringUni(pv.P);
                        PropVariantClear(ref pv);
                    }
                    Marshal.ReleaseComObject(store);
                }
            }
            catch { }
            if (aumids.Count > 500) aumids.Clear();
            aumids[h] = id;
            return id;
        }

        static string Norm(string s) { return (s ?? "").Trim().ToLowerInvariant(); }

        /// <summary>Progression (0 à 1) pour un élément du dock, ou -1 s'il n'y en a pas.</summary>
        public static double For(string exePath, string targetPath, string name, IEnumerable<AppWindow> windows)
        {
            var entries = current;
            if (entries.Length == 0) return -1;
            double best = -1;
            foreach (var e in entries)
                if (Matches(e, exePath, targetPath, name, windows)) best = Math.Max(best, e.Value);
            return best;
        }

        /// <summary>Cette progression appartient-elle à cet élément du dock ?</summary>
        public static bool Matches(Entry e, string exePath, string targetPath, string name, IEnumerable<AppWindow> windows)
        {
            {
                bool match = false;
                string id = e.AppId ?? "";
                if (id.Length > 0 && (string.Equals(id, exePath, StringComparison.OrdinalIgnoreCase) || string.Equals(id, targetPath, StringComparison.OrdinalIgnoreCase)))
                    match = true;
                if (!match && e.Steam)
                {
                    match = string.Equals(Path.GetFileName(exePath ?? ""), "steam.exe", StringComparison.OrdinalIgnoreCase)
                         || string.Equals(Path.GetFileName(targetPath ?? ""), "steam.exe", StringComparison.OrdinalIgnoreCase);
                }
                if (!match && windows != null)
                    foreach (var w in windows)
                    {
                        if (string.Equals(w.ExePath, id, StringComparison.OrdinalIgnoreCase)) { match = true; break; }
                        string a = WindowAumid(w.Handle);
                        if (a != null && string.Equals(a, id, StringComparison.OrdinalIgnoreCase)) { match = true; break; }
                    }
                if (!match)
                {
                    // Dernier recours : le nom (« Navigateur Opera GX » ↔ « Opera GX »).
                    string a = Norm(e.Name), b = Norm(name);
                    if (a.Length >= 4 && b.Length >= 4 && (a == b || a.EndsWith(" " + b) || b.EndsWith(" " + a) || a.StartsWith(b + " ") || b.StartsWith(a + " ")))
                        match = true;
                    // « EpicGamesLauncher » ↔ « Epic Games Launcher » : même nom une fois les espaces retirés.
                    if (!match && a.Length >= 5 && a.Replace(" ", "") == b.Replace(" ", "")) match = true;
                    // Même programme rangé ailleurs (lanceur 32 bits épinglé, programme 64 bits qui tourne).
                    if (!match && id.Length > 0 && id.IndexOf('\\') >= 0)
                    {
                        string file = Path.GetFileName(id);
                        if (string.Equals(file, Path.GetFileName(exePath ?? ""), StringComparison.OrdinalIgnoreCase) ||
                            string.Equals(file, Path.GetFileName(targetPath ?? ""), StringComparison.OrdinalIgnoreCase)) match = true;
                    }
                }
                return match;
            }
        }
    }
}
