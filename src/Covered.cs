using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;

namespace Galet
{
    /// <summary>
    /// Quels écrans ne montrent plus le bureau (fenêtre agrandie, jeu ou film en plein écran, session verrouillée) ?
    /// Le fond animé s'y met en pause : personne ne le voit, il ne doit rien consommer.
    /// </summary>
    static class Covered
    {
        [DllImport("user32.dll")] static extern bool GetLayeredWindowAttributes(IntPtr h, out uint key, out byte alpha, out uint flags);

        /// <summary>Session verrouillée : tout est caché.</summary>
        public static bool Locked;

        /// <summary>Renvoie le test « cet écran est-il caché ? » pour l'instant présent.</summary>
        public static Func<Native.RECT, bool> Now()
        {
            if (Locked) return delegate { return true; };
            var hidden = new List<Native.RECT>();
            try
            {
                var monitors = new HashSet<IntPtr>();
                if (FullscreenWatch.Monitor != IntPtr.Zero) monitors.Add(FullscreenWatch.Monitor);
                Native.EnumWindows(delegate (IntPtr h, IntPtr l)
                {
                    // Une fenêtre agrandie suffit ; les calques transparents (NVIDIA, Discord en jeu…) ne sont jamais « agrandis ».
                    if (Native.IsZoomed(h) && Native.IsWindowVisible(h) && !Native.IsIconic(h) && Opaque(h))
                        monitors.Add(Native.MonitorFromWindow(h, 2 /*NEAREST*/));
                    return true;
                }, IntPtr.Zero);
                foreach (var m in monitors)
                {
                    var mi = new Native.MONITORINFO { cbSize = Marshal.SizeOf(typeof(Native.MONITORINFO)) };
                    if (Native.GetMonitorInfo(m, ref mi)) hidden.Add(mi.rcMonitor);
                }
            }
            catch (Exception ex) { Log.Write("Écrans cachés : " + ex.Message); }
            return delegate (Native.RECT r)
            {
                foreach (var m in hidden) if (m.left == r.left && m.top == r.top && m.right == r.right && m.bottom == r.bottom) return true;
                return false;
            };
        }

        static bool Opaque(IntPtr h)
        {
            int cloaked; // autre bureau virtuel, appli du Store suspendue
            if (Native.DwmGetWindowAttribute(h, 14 /*DWMWA_CLOAKED*/, out cloaked, 4) == 0 && cloaked != 0) return false;
            long ex = Native.GetWindowLong(h, Native.GWL_EXSTYLE);
            if ((ex & 0x20 /*TRANSPARENT*/) != 0) return false;
            if ((ex & 0x80000 /*LAYERED*/) == 0) return true;
            uint key, flags; byte alpha;
            return GetLayeredWindowAttributes(h, out key, out alpha, out flags) && (flags & 1 /*COLORKEY*/) == 0 && ((flags & 2) == 0 || alpha == 255);
        }
    }
}
