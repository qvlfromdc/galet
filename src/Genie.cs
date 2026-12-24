using System;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows.Interop;
using System.Windows.Media;

namespace Galet
{
    /// <summary>
    /// Effet à la réduction : la fenêtre qu'on réduit file vers son icône dans le dock en rapetissant.
    /// Windows ne prévient qu'une fois la réduction commencée ; on affiche alors une vignette vivante de la fenêtre
    /// (la même que les aperçus de la barre des tâches) et on l'anime jusqu'à l'icône.
    /// Tant que l'effet est actif, l'animation de réduction de Windows est mise en pause (pour cette session seulement,
    /// sinon les deux se superposent) et remise à l'arrêt.
    /// </summary>
    static class Genie
    {
        delegate void WinEventProc(IntPtr hook, uint ev, IntPtr hwnd, int idObject, int idChild, uint thread, uint time);
        [DllImport("user32.dll")] static extern IntPtr SetWinEventHook(uint min, uint max, IntPtr mod, WinEventProc proc, uint pid, uint thread, uint flags);
        [DllImport("user32.dll")] static extern bool UnhookWinEvent(IntPtr hook);
        [DllImport("user32.dll")] static extern bool GetWindowPlacement(IntPtr h, ref WINDOWPLACEMENT p);
        [DllImport("user32.dll")] static extern IntPtr MonitorFromRect(ref Native.RECT r, uint flags);
        [DllImport("user32.dll", EntryPoint = "SystemParametersInfoW")] static extern bool SpiAnim(uint action, uint size, ref ANIMATIONINFO info, uint winIni);
        [DllImport("dwmapi.dll")] static extern int DwmRegisterThumbnail(IntPtr dest, IntPtr src, out IntPtr thumb);
        [DllImport("dwmapi.dll")] static extern int DwmUnregisterThumbnail(IntPtr thumb);
        [DllImport("dwmapi.dll")] static extern int DwmUpdateThumbnailProperties(IntPtr thumb, ref THUMBPROPS props);

        [StructLayout(LayoutKind.Sequential)]
        struct WINDOWPLACEMENT { public int length, flags, showCmd; public Native.POINT min, max; public Native.RECT normal; }
        [StructLayout(LayoutKind.Sequential)]
        struct ANIMATIONINFO { public uint cbSize; public int iMinAnimate; }
        [StructLayout(LayoutKind.Sequential)]
        struct THUMBPROPS
        {
            public uint dwFlags; public Native.RECT rcDestination, rcSource; public byte opacity;
            [MarshalAs(UnmanagedType.Bool)] public bool fVisible;
            [MarshalAs(UnmanagedType.Bool)] public bool fSourceClientAreaOnly;
        }

        const uint EVENT_SYSTEM_MINIMIZESTART = 0x0016, SPI_GETANIMATION = 0x0048, SPI_SETANIMATION = 0x0049;
        const double DurationMs = 300;

        static WinEventProc proc;      // gardé en vie
        static IntPtr hook;
        static bool active, windowsAnimWasOn;
        static DateTime lastStart;

        // Animation en cours (une seule à la fois)
        static HwndSource surface;
        static IntPtr thumb;
        static Native.RECT from, to;
        static Stopwatch clock;
        static bool running;

        public static void Start()
        {
            if (hook != IntPtr.Zero) return;
            proc = OnEvent;
            hook = SetWinEventHook(EVENT_SYSTEM_MINIMIZESTART, EVENT_SYSTEM_MINIMIZESTART, IntPtr.Zero, proc, 0, 0, 0);
            Apply();
        }

        public static void Stop()
        {
            if (hook != IntPtr.Zero) { UnhookWinEvent(hook); hook = IntPtr.Zero; }
            Finish();
            SetActive(false);
        }

        /// <summary>Le réglage a pu changer : on met en pause (ou on rend) l'animation de réduction de Windows.</summary>
        public static void Apply() { SetActive(hook != IntPtr.Zero && Shell.Cfg != null && Shell.Cfg.GenieEffect); }

        static void SetActive(bool on)
        {
            if (on == active) return;
            try
            {
                var info = new ANIMATIONINFO { cbSize = (uint)Marshal.SizeOf(typeof(ANIMATIONINFO)) };
                if (on)
                {
                    windowsAnimWasOn = !SpiAnim(SPI_GETANIMATION, info.cbSize, ref info, 0) || info.iMinAnimate != 0;
                    if (windowsAnimWasOn) { info.iMinAnimate = 0; SpiAnim(SPI_SETANIMATION, info.cbSize, ref info, 0); }   // session seulement
                }
                else if (windowsAnimWasOn) { info.iMinAnimate = 1; SpiAnim(SPI_SETANIMATION, info.cbSize, ref info, 0); }
            }
            catch (Exception ex) { Log.Write("Effet de réduction : " + ex.Message); }
            active = on;
        }

        static void OnEvent(IntPtr h, uint ev, IntPtr hwnd, int idObject, int idChild, uint thread, uint time)
        {
            try
            {
                if (!active || hwnd == IntPtr.Zero || idObject != 0 || FullscreenWatch.Monitor != IntPtr.Zero) return;
                if (running || (DateTime.UtcNow - lastStart).TotalMilliseconds < 200) return;      // « afficher le bureau » réduit tout d'un coup : une seule animation
                uint pid; Native.GetWindowThreadProcessId(hwnd, out pid);
                if (pid == (uint)Process.GetCurrentProcess().Id) return;
                if ((Native.GetWindowLong(hwnd, -20) & 0x80 /*TOOLWINDOW*/) != 0) return;

                var wp = new WINDOWPLACEMENT { length = Marshal.SizeOf(typeof(WINDOWPLACEMENT)) };
                if (!GetWindowPlacement(hwnd, ref wp)) return;
                Native.RECT start = wp.normal;
                if ((wp.flags & 0x2 /*RESTORETOMAXIMIZED*/) != 0)
                {
                    // Elle était agrandie : elle occupait tout l'espace de travail de son écran.
                    var mi = new Native.MONITORINFO { cbSize = Marshal.SizeOf(typeof(Native.MONITORINFO)) };
                    var probe = wp.normal;
                    if (Native.GetMonitorInfo(MonitorFromRect(ref probe, 2 /*NEAREST*/), ref mi)) start = mi.rcWork;
                }
                if (start.right - start.left < 40 || start.bottom - start.top < 40) return;

                Native.RECT icon;
                if (!Shell.DockIconFor(hwnd, start, out icon)) return;
                lastStart = DateTime.UtcNow;
                Play(hwnd, start, icon);
            }
            catch (Exception ex) { Log.Write("Effet de réduction : " + ex.Message); }
        }

        /// <summary>Anime une vignette vivante de la fenêtre, de « start » jusqu'à « end » (rectangles à l'écran, en pixels).</summary>
        public static bool Play(IntPtr window, Native.RECT start, Native.RECT end)
        {
            Finish();
            from = start;
            // L'arrivée garde les proportions de la fenêtre, centrée sur l'icône.
            double w = start.right - start.left, h = start.bottom - start.top;
            double k = Math.Min((end.right - end.left) / w, (end.bottom - end.top) / h);
            int ew = Math.Max(4, (int)(w * k)), eh = Math.Max(4, (int)(h * k));
            int ecx = (end.left + end.right) / 2, ecy = (end.top + end.bottom) / 2;
            to = new Native.RECT { left = ecx - ew / 2, top = ecy - eh / 2, right = ecx - ew / 2 + ew, bottom = ecy - eh / 2 + eh };

            var p = new HwndSourceParameters("Galet — réduction")
            {
                WindowStyle = unchecked((int)0x80000000) /*WS_POPUP*/,
                ExtendedWindowStyle = 0x80 /*TOOLWINDOW*/ | 0x08 /*TOPMOST*/ | 0x08000000 /*NOACTIVATE*/,
                PositionX = from.left, PositionY = from.top, Width = from.right - from.left, Height = from.bottom - from.top
            };
            surface = new HwndSource(p);
            if (DwmRegisterThumbnail(surface.Handle, window, out thumb) != 0 || thumb == IntPtr.Zero) { Finish(); return false; }
            Layout(from);
            Native.ShowWindow(surface.Handle, 4 /*SW_SHOWNOACTIVATE*/);
            clock = Stopwatch.StartNew();
            running = true;
            CompositionTarget.Rendering += Frame;
            return true;
        }

        [DllImport("user32.dll")] static extern bool SetLayeredWindowAttributes(IntPtr h, uint key, byte alpha, uint flags);
        // Fenêtre « à trous » : tout ce qui est noir (le fond, là où la vignette ne dessine pas) est transparent et laisse passer la souris.
        static void SetLayered(IntPtr h) { SetLayeredWindowAttributes(h, 0x00000000, 255, 0x1 /*LWA_COLORKEY*/ | 0x2 /*LWA_ALPHA*/); }

        static void Frame(object sender, EventArgs e)
        {
            if (!running) return;
            double t = Math.Min(1, clock.Elapsed.TotalMilliseconds / DurationMs);
            // La fenêtre rapetisse d'abord vite puis glisse vers l'icône : la taille et le déplacement n'ont pas le même rythme.
            double size = 1 - Math.Pow(1 - t, 3);          // rapide au début
            double moveX = t * t * (3 - 2 * t);            // doux aux deux bouts
            double moveY = t * t;                          // accélère vers le dock
            double fw = from.right - from.left, fh = from.bottom - from.top, tw = to.right - to.left, th = to.bottom - to.top;
            double w = fw + (tw - fw) * size, h = fh + (th - fh) * size;
            double cx = (from.left + from.right) / 2.0 + ((to.left + to.right) / 2.0 - (from.left + from.right) / 2.0) * moveX;
            double cy = (from.top + from.bottom) / 2.0 + ((to.top + to.bottom) / 2.0 - (from.top + from.bottom) / 2.0) * moveY;
            var r = new Native.RECT { left = (int)(cx - w / 2), top = (int)(cy - h / 2) };
            r.right = r.left + Math.Max(2, (int)w); r.bottom = r.top + Math.Max(2, (int)h);
            Layout(r, t > 0.75 ? (byte)(255 * (1 - (t - 0.75) / 0.25 * 0.85)) : (byte)255);
            if (t >= 1) Finish();
        }

        static void Layout(Native.RECT r, byte opacity = 255)
        {
            if (surface == null) return;
            int w = r.right - r.left, h = r.bottom - r.top;
            Native.SetWindowPos(surface.Handle, IntPtr.Zero, r.left, r.top, w, h, 0x0004 /*NOZORDER*/ | 0x0010 /*NOACTIVATE*/);
            var props = new THUMBPROPS
            {
                dwFlags = 0x1 /*RECTDESTINATION*/ | 0x4 /*OPACITY*/ | 0x8 /*VISIBLE*/ | 0x10 /*SOURCECLIENTAREAONLY*/,
                rcDestination = new Native.RECT { left = 0, top = 0, right = w, bottom = h },
                opacity = opacity, fVisible = true, fSourceClientAreaOnly = false
            };
            DwmUpdateThumbnailProperties(thumb, ref props);
        }

        static void Finish()
        {
            if (running) { CompositionTarget.Rendering -= Frame; running = false; }
            if (thumb != IntPtr.Zero) { try { DwmUnregisterThumbnail(thumb); } catch { } thumb = IntPtr.Zero; }
            if (surface != null) { try { surface.Dispose(); } catch { } surface = null; }
        }
    }
}
