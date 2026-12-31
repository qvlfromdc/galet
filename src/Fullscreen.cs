using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows.Threading;

namespace Galet
{
    /// <summary>
    /// Le dock se comporte comme la barre des tâches Windows : il s'efface quand la fenêtre au premier plan occupe
    /// tout son écran (jeu, vidéo YouTube en plein écran, présentation…) et revient dès qu'on en sort (Alt+Tab,
    /// Échap, fenêtre réduite…). Seul l'écran concerné est touché.
    /// On ne se fie pas au signal « plein écran » des AppBars : il se déclenche à tort (clic sur le bureau avec
    /// un fond animé, Win+D) et oublie parfois de signaler la sortie, ce qui laissait le dock caché.
    /// </summary>
    static class FullscreenWatch
    {
        delegate void WinEventProc(IntPtr hook, uint ev, IntPtr hwnd, int idObject, int idChild, uint thread, uint time);
        [DllImport("user32.dll")] static extern IntPtr SetWinEventHook(uint min, uint max, IntPtr mod, WinEventProc proc, uint pid, uint thread, uint flags);
        [DllImport("user32.dll")] static extern bool UnhookWinEvent(IntPtr hook);
        [DllImport("user32.dll")] static extern bool IsWindowVisible(IntPtr h);
        [DllImport("dwmapi.dll")] static extern int DwmGetWindowAttribute(IntPtr h, int attr, out Native.RECT r, int size);

        const uint EVENT_SYSTEM_FOREGROUND = 0x0003, EVENT_SYSTEM_MINIMIZESTART = 0x0016, EVENT_SYSTEM_MINIMIZEEND = 0x0017;
        const uint EVENT_OBJECT_LOCATIONCHANGE = 0x800B;

        /// <summary>Appelé quand l'écran en plein écran change (IntPtr.Zero : aucun).</summary>
        public static event Action<IntPtr> Changed;
        public static IntPtr Monitor { get; private set; }

        static WinEventProc proc;
        static readonly List<IntPtr> hooks = new List<IntPtr>();
        static DispatcherTimer timer, soon;
        static int selfPid;

        // Fenêtres du système qui couvrent l'écran sans être une appli en plein écran.
        static readonly HashSet<string> ShellClasses = new HashSet<string>(StringComparer.Ordinal)
        {
            "Progman", "WorkerW", "Shell_TrayWnd", "Shell_SecondaryTrayWnd", "Windows.UI.Core.CoreWindow",
            "XamlExplorerHostIslandWindow", "TopLevelWindowForOverflowXamlIsland", "MultitaskingViewFrame",
            "ForegroundStaging", "NotifyIconOverflowWindow", "LockScreenBackstopFrame", "Shell_LightDismissOverlay",
            "XamlExplorerHostIslandWindow_WASDK", "ApplicationManager_ImmersiveShellWindow"
        };

        public static void Start()
        {
            if (timer != null) return;
            selfPid = Process.GetCurrentProcess().Id;
            proc = OnEvent;
            hooks.Add(SetWinEventHook(EVENT_SYSTEM_FOREGROUND, EVENT_SYSTEM_FOREGROUND, IntPtr.Zero, proc, 0, 0, 0));
            hooks.Add(SetWinEventHook(EVENT_SYSTEM_MINIMIZESTART, EVENT_SYSTEM_MINIMIZEEND, IntPtr.Zero, proc, 0, 0, 0));
            Follow();
            // Filet de sécurité (certains jeux passent en plein écran sans prévenir) : vérification régulière.
            timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(400) };
            timer.Tick += delegate { Check(); };
            timer.Start();
            // Les événements arrivent en rafale (déplacement d'une fenêtre) : on regroupe.
            soon = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(60) };
            soon.Tick += delegate { soon.Stop(); Check(); };
            Check();
        }

        static IntPtr moveHook;
        static uint movePid;

        /// <summary>Les déplacements ne sont écoutés que pour le programme au premier plan (sinon : réveil à chaque mouvement de n'importe quoi).</summary>
        static void Follow()
        {
            uint pid;
            Native.GetWindowThreadProcessId(Native.GetForegroundWindow(), out pid);
            if (pid == movePid && moveHook != IntPtr.Zero) return;
            if (moveHook != IntPtr.Zero) { UnhookWinEvent(moveHook); moveHook = IntPtr.Zero; }
            movePid = pid;
            if (pid != 0) moveHook = SetWinEventHook(EVENT_OBJECT_LOCATIONCHANGE, EVENT_OBJECT_LOCATIONCHANGE, IntPtr.Zero, proc, pid, 0, 0);
        }

        public static void Stop()
        {
            if (moveHook != IntPtr.Zero) { UnhookWinEvent(moveHook); moveHook = IntPtr.Zero; }
            foreach (var h in hooks) if (h != IntPtr.Zero) UnhookWinEvent(h);
            hooks.Clear();
            if (timer != null) { timer.Stop(); timer = null; }
            if (soon != null) soon.Stop();
        }

        static void OnEvent(IntPtr hook, uint ev, IntPtr hwnd, int idObject, int idChild, uint thread, uint time)
        {
            if (ev == EVENT_OBJECT_LOCATIONCHANGE)
            {
                // Seulement la fenêtre au premier plan (sinon chaque curseur, chaque fenêtre qui bouge…).
                if (idObject != 0 || hwnd != Native.GetForegroundWindow()) return;
            }
            else Follow();
            if (soon != null && !soon.IsEnabled) soon.Start();
        }

        static DateTime since = DateTime.MinValue;
        static IntPtr candidate;
        static string covering = "";
        static IntPtr coveringWindow, window; // vue à l'instant, et celle retenue comme plein écran

        /// <summary>
        /// L'appli en plein écran est toujours affichée, même si l'on a cliqué sur un autre écran entre-temps
        /// (un jeu qui se réduit tout seul quand on en sort ne compte plus).
        /// </summary>
        public static bool StillThere()
        {
            try
            {
                if (window == IntPtr.Zero || !IsWindowVisible(window) || Native.IsIconic(window)) return false;
                int cloaked;
                if (Native.DwmGetWindowAttribute(window, 14, out cloaked, 4) == 0 && cloaked != 0) return false;
                return Covers(window) != IntPtr.Zero;
            }
            catch { return false; }
        }

        /// <summary>Écran entièrement recouvert par cette fenêtre, ou IntPtr.Zero.</summary>
        static IntPtr Covers(IntPtr h)
        {
            // Taille réelle à l'écran (sans les bordures invisibles de Windows 10/11).
            Native.RECT r;
            if (DwmGetWindowAttribute(h, 9 /*DWMWA_EXTENDED_FRAME_BOUNDS*/, out r, Marshal.SizeOf(typeof(Native.RECT))) != 0)
                Native.GetWindowRect(h, out r);
            IntPtr mon = Native.MonitorFromWindow(h, 2 /*MONITOR_DEFAULTTONEAREST*/);
            var mi = new Native.MONITORINFO { cbSize = Marshal.SizeOf(typeof(Native.MONITORINFO)) };
            if (!Native.GetMonitorInfo(mon, ref mi)) return IntPtr.Zero;
            var m = mi.rcMonitor;
            return r.left <= m.left && r.top <= m.top && r.right >= m.right && r.bottom >= m.bottom ? mon : IntPtr.Zero;
        }

        // Outils qui étendent une vitre sur tout l'écran sans être un jeu ni un film.
        static readonly HashSet<string> Tools = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "SnippingTool", "ScreenClippingHost", "ScreenSketch", "NVIDIA Overlay", "NVIDIA Share", "nvcontainer", "Medal", "MedalEncoder", "GameBar", "GameBarFTServer",
            "TextInputHost", "ShellExperienceHost", "StartMenuExperienceHost", "SearchHost", "LockApp", "explorer", "ShareX", "Lightshot", "Greenshot", "Galet", "GaletDock"
        };

        [DllImport("user32.dll")] static extern bool GetLayeredWindowAttributes(IntPtr h, out uint key, out byte alpha, out uint flags);

        /// <summary>Calque transparent posé sur l'écran (NVIDIA, Discord en jeu, capture…) : ce n'est pas une appli en plein écran.</summary>
        static bool IsOverlay(IntPtr h)
        {
            long ex = Native.GetWindowLong(h, Native.GWL_EXSTYLE);
            if ((ex & (0x20 /*TRANSPARENT*/ | 0x80 /*TOOLWINDOW*/ | 0x08000000 /*NOACTIVATE*/)) != 0) return true;
            if ((ex & 0x80000 /*LAYERED*/) == 0) return false;
            uint key, flags; byte alpha;
            return !GetLayeredWindowAttributes(h, out key, out alpha, out flags) || (flags & 1 /*COLORKEY*/) != 0 || (flags & 2) != 0 && alpha < 250;
        }

        static void Check()
        {
            Follow();
            IntPtr mon = Detect();
            if (mon == Monitor) { since = DateTime.MinValue; if (mon != IntPtr.Zero) window = coveringWindow; return; }
            if (mon != IntPtr.Zero)
            {
                // Le dock ne se cache que si le plein écran dure : une fenêtre de passage (capture d'écran, écran de chargement,
                // appli qui s'ouvre) ne doit pas le faire clignoter. Il revient, lui, immédiatement.
                var now = DateTime.UtcNow;
                if (since == DateTime.MinValue || candidate != mon) { since = now; candidate = mon; }
                if ((now - since).TotalMilliseconds < 900) return;
                window = coveringWindow;
                Log.Write("Dock caché : " + covering + " est en plein écran.");
            }
            since = DateTime.MinValue;
            Monitor = mon;
            var h = Changed;
            if (h != null) h(mon);
        }

        /// <summary>Écran occupé par une appli en plein écran au premier plan, ou IntPtr.Zero.</summary>
        public static IntPtr Detect()
        {
            try
            {
                IntPtr fg = Native.GetForegroundWindow();
                if (fg == IntPtr.Zero) return IntPtr.Zero;
                IntPtr root = Native.GetAncestor(fg, 2 /*GA_ROOT*/);
                if (root != IntPtr.Zero) fg = root;
                if (!IsWindowVisible(fg) || Native.IsIconic(fg)) return IntPtr.Zero;

                uint pid;
                Native.GetWindowThreadProcessId(fg, out pid);
                if (pid == (uint)selfPid) return IntPtr.Zero;                  // le dock, ses dossiers, le fond animé…
                if (ShellClasses.Contains(WindowTracker.ClassOf(fg))) return IntPtr.Zero;

                // Une fenêtre agrandie (avec sa barre de titre) n'est pas du plein écran, même si elle couvre un écran
                // sans dock (Discord agrandi sur le 2e écran…).
                // Les applis qui dessinent leur propre barre de titre gardent au moins un bord redimensionnable.
                long style = Native.GetWindowLong(fg, -16);
                if (Native.IsZoomed(fg) && ((style & 0x00C00000L /*WS_CAPTION*/) == 0x00C00000L || (style & 0x00040000L /*THICKFRAME*/) != 0)) return IntPtr.Zero;
                if (IsOverlay(fg)) return IntPtr.Zero;
                string exe = System.IO.Path.GetFileNameWithoutExtension(WindowTracker.ProcessPath(pid) ?? "");
                if (Tools.Contains(exe)) return IntPtr.Zero;

                int cloaked;
                if (Native.DwmGetWindowAttribute(fg, 14 /*DWMWA_CLOAKED*/, out cloaked, 4) == 0 && cloaked != 0) return IntPtr.Zero;

                IntPtr mon = Covers(fg);
                if (mon == IntPtr.Zero) return IntPtr.Zero;
                coveringWindow = fg;
                covering = exe.Length > 0 ? exe : WindowTracker.ClassOf(fg);
                return mon;
            }
            catch { return IntPtr.Zero; }
        }

        /// <summary>Handle d'écran (HMONITOR) correspondant à un rectangle en pixels.</summary>
        [DllImport("user32.dll")] static extern IntPtr MonitorFromRect(ref Native.RECT r, uint flags);
        public static IntPtr MonitorOf(Native.RECT r) { return MonitorFromRect(ref r, 2); }
    }
}
