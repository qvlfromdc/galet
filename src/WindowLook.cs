using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows.Media;

namespace Galet
{
    /// <summary>
    /// Allure des fenêtres de toutes les applis, par les réglages que Windows 11 offre pour chaque fenêtre :
    ///  - coins arrondis, même pour les applis anciennes restées carrées ;
    ///  - fine bordure de la couleur d'accent autour de la fenêtre active ;
    ///  - barre de titre « en verre » (Mica, acrylique ou Mica teinté) qui laisse deviner le fond d'écran.
    /// Rien n'est écrit dans Windows : ce sont des attributs de fenêtre, remis à leur valeur d'origine à l'arrêt.
    /// Les fenêtres lancées en administrateur ne peuvent pas être modifiées (elles restent telles quelles).
    /// </summary>
    static class WindowLook
    {
        delegate void WinEventProc(IntPtr hook, uint ev, IntPtr hwnd, int idObject, int idChild, uint thread, uint time);
        [DllImport("user32.dll")] static extern IntPtr SetWinEventHook(uint min, uint max, IntPtr mod, WinEventProc proc, uint pid, uint thread, uint flags);
        [DllImport("user32.dll")] static extern bool UnhookWinEvent(IntPtr hook);

        const uint EVENT_SYSTEM_FOREGROUND = 0x0003, EVENT_OBJECT_SHOW = 0x8002;
        const int CORNER = 33, BORDER = 34, BACKDROP = 38;
        const int ColorDefault = unchecked((int)0xFFFFFFFF);
        const long WS_CAPTION = 0x00C00000, WS_THICKFRAME = 0x00040000, WS_CHILD = 0x40000000;

        static WinEventProc proc;
        static IntPtr hookFg, hookShow;
        static readonly HashSet<IntPtr> styled = new HashSet<IntPtr>();
        static IntPtr active;
        static bool round, border; static int backdrop, accentRef;
        static readonly uint self = (uint)System.Diagnostics.Process.GetCurrentProcess().Id;
        static readonly HashSet<string> Skip = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
            { "Progman", "WorkerW", "Shell_TrayWnd", "Shell_SecondaryTrayWnd", "Windows.UI.Core.CoreWindow", "XamlExplorerHostIslandWindow" };

        public static void Start()
        {
            if (hookFg != IntPtr.Zero) return;
            proc = OnEvent;
            hookFg = SetWinEventHook(EVENT_SYSTEM_FOREGROUND, EVENT_SYSTEM_FOREGROUND, IntPtr.Zero, proc, 0, 0, 0);
            hookShow = SetWinEventHook(EVENT_OBJECT_SHOW, EVENT_OBJECT_SHOW, IntPtr.Zero, proc, 0, 0, 0);
            Apply();
        }

        public static void Stop()
        {
            if (hookFg != IntPtr.Zero) { UnhookWinEvent(hookFg); hookFg = IntPtr.Zero; }
            if (hookShow != IntPtr.Zero) { UnhookWinEvent(hookShow); hookShow = IntPtr.Zero; }
            RestoreAll();
        }

        /// <summary>Les réglages ont pu changer : on remet tout d'origine puis on applique les nouveaux.</summary>
        public static void Apply()
        {
            if (hookFg == IntPtr.Zero || Shell.Cfg == null) return;
            try
            {
                var cfg = Shell.Cfg;
                RestoreAll();
                round = cfg.WindowRound; border = cfg.WindowBorder;
                string g = cfg.WindowGlass ?? "off";
                backdrop = g == "mica" ? 2 : g == "acrylic" ? 3 : g == "tabbed" ? 4 : 0;
                bool dark = (cfg.Theme ?? "auto") != "light";
                Color a = Accent.Get(cfg.AccentColor, dark);
                accentRef = a.R | (a.G << 8) | (a.B << 16);
                if (!round && !border && backdrop == 0) return;
                active = Native.GetForegroundWindow();
                Native.EnumWindows(delegate (IntPtr h, IntPtr l) { Style(h); return true; }, IntPtr.Zero);
            }
            catch (Exception ex) { Log.Write("Allure des fenêtres : " + ex.Message); }
        }

        static void OnEvent(IntPtr hk, uint ev, IntPtr hwnd, int idObject, int idChild, uint thread, uint time)
        {
            try
            {
                if (idObject != 0 || hwnd == IntPtr.Zero || (!round && !border && backdrop == 0)) return;
                if (ev == EVENT_SYSTEM_FOREGROUND)
                {
                    IntPtr before = active;
                    active = hwnd;
                    if (before != IntPtr.Zero && before != hwnd && styled.Contains(before)) Set(before, BORDER, ColorDefault);
                    Style(hwnd);
                }
                else Style(hwnd);
            }
            catch { }
        }

        static bool Eligible(IntPtr h)
        {
            if (!Native.IsWindowVisible(h)) return false;
            long style = Native.GetWindowLong(h, -16);
            if ((style & WS_CHILD) != 0) return false;
            if ((style & WS_CAPTION) != WS_CAPTION && (style & WS_THICKFRAME) == 0) return false; // menus, bulles, plein écran
            uint pid; Native.GetWindowThreadProcessId(h, out pid);
            if (pid == self) return false;
            var sb = new StringBuilder(80);
            Native.GetClassName(h, sb, sb.Capacity);
            return !Skip.Contains(sb.ToString());
        }

        static void Style(IntPtr h)
        {
            if (!styled.Contains(h))
            {
                if (!Eligible(h)) return;
                if (styled.Count > 400) styled.RemoveWhere(w => !Native.IsWindow(w));
                styled.Add(h);
                if (round) Set(h, CORNER, 2 /*ROUND*/);
                if (backdrop != 0) Set(h, BACKDROP, backdrop);
            }
            if (border) Set(h, BORDER, h == active ? accentRef : ColorDefault);
        }

        static void RestoreAll()
        {
            foreach (var h in styled)
            {
                if (!Native.IsWindow(h)) continue;
                if (round) Set(h, CORNER, 0 /*DEFAULT*/);
                if (border) Set(h, BORDER, ColorDefault);
                if (backdrop != 0) Set(h, BACKDROP, 0 /*AUTO*/);
            }
            styled.Clear();
        }

        static void Set(IntPtr h, int attr, int value)
        {
            try { Native.DwmSetWindowAttribute(h, attr, ref value, 4); } catch { }
        }
    }
}
