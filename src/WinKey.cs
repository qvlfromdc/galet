using System;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows.Threading;

namespace Galet
{
    /// <summary>
    /// La touche Windows, appuyée seule, ouvre le menu de Galet — et seulement lui.
    /// Windows ne voit jamais l'appui « seul » : la touche est retenue ici. Si une autre touche arrive pendant
    /// qu'elle est enfoncée (Win+D, Win+E, Win+Maj+S…), on rejoue alors « Windows + cette touche » et le raccourci
    /// fonctionne normalement. Ctrl+Échap (l'autre raccourci du menu Démarrer) ouvre aussi le menu de Galet.
    /// Le crochet tourne sur son propre fil : si l'interface est occupée, Windows ne le retire pas en silence
    /// (ce qu'il fait quand un crochet clavier répond trop lentement), et il est réinstallé régulièrement par sécurité.
    /// </summary>
    static class WinKey
    {
        delegate IntPtr HookProc(int code, IntPtr wParam, IntPtr lParam);
        [DllImport("user32.dll", SetLastError = true)] static extern IntPtr SetWindowsHookEx(int id, HookProc proc, IntPtr mod, uint thread);
        [DllImport("user32.dll")] static extern bool UnhookWindowsHookEx(IntPtr hook);
        [DllImport("user32.dll")] static extern IntPtr CallNextHookEx(IntPtr hook, int code, IntPtr wParam, IntPtr lParam);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] static extern IntPtr GetModuleHandle(string name);
        [DllImport("user32.dll")] static extern bool LockWorkStation();

        [StructLayout(LayoutKind.Sequential)]
        struct KBDLLHOOKSTRUCT { public uint vkCode, scanCode, flags, time; public UIntPtr dwExtraInfo; }

        const int WH_KEYBOARD_LL = 13, WM_KEYDOWN = 0x100, WM_KEYUP = 0x101, WM_SYSKEYDOWN = 0x104, WM_SYSKEYUP = 0x105;
        const uint VK_LWIN = 0x5B, VK_RWIN = 0x5C, LLKHF_EXTENDED = 0x01, LLKHF_INJECTED = 0x10;
        const uint KEYEVENTF_EXTENDEDKEY = 1, KEYEVENTF_KEYUP = 2;

        static HookProc proc;   // gardé en vie
        static IntPtr hook;
        static Dispatcher ui;
        static readonly IntPtr Swallow = new IntPtr(1);

        static bool held;        // la touche Windows est physiquement enfoncée et retenue par nous
        static bool replayed;    // on a déjà transmis « Windows enfoncée » au système (raccourci en cours)
        static byte heldVk;

        /// <summary>Appelé (sur le fil de l'interface) quand la touche Windows a été tapée seule.</summary>
        public static event Action Tapped;
        /// <summary>Raccourci « Windows + touche » pris par Galet : renvoie true pour que Windows ne le voie pas (réponse immédiate exigée).</summary>
        public static Func<uint, bool> Combo;
        static bool comboUsed;   // la touche Windows a servi à un raccourci de Galet : son relâchement n'ouvre pas le menu

        static Dispatcher loop;          // fil dédié au crochet
        static DispatcherTimer rehook;

        public static void Start()
        {
            if (loop != null) return;
            ui = Dispatcher.CurrentDispatcher;
            proc = OnKey;
            var ready = new System.Threading.ManualResetEvent(false);
            var t = new System.Threading.Thread(delegate ()
            {
                loop = Dispatcher.CurrentDispatcher;
                Install();
                // Windows peut retirer un crochet sans prévenir : on le remet toutes les 20 s (jamais pendant un appui).
                rehook = new DispatcherTimer { Interval = TimeSpan.FromSeconds(20) };
                rehook.Tick += delegate { if (!held) Install(); };
                rehook.Start();
                ready.Set();
                Dispatcher.Run();
            });
            t.IsBackground = true;
            t.Name = "Galet — touche Windows";
            t.SetApartmentState(System.Threading.ApartmentState.STA);
            t.Start();
            ready.WaitOne(3000);
        }

        static void Install()
        {
            IntPtr old = hook;
            IntPtr h;
            using (var p = Process.GetCurrentProcess())
            using (var m = p.MainModule)
                h = SetWindowsHookEx(WH_KEYBOARD_LL, proc, GetModuleHandle(m.ModuleName), 0);
            if (h == IntPtr.Zero) { Log.Write("Touche Windows : crochet refusé (" + Marshal.GetLastWin32Error() + ")"); return; }
            hook = h;
            if (old != IntPtr.Zero) UnhookWindowsHookEx(old);
        }

        public static void Stop()
        {
            var l = loop;
            loop = null;
            if (l != null)
            {
                try
                {
                    l.Invoke(new Action(delegate
                    {
                        if (rehook != null) rehook.Stop();
                        if (hook != IntPtr.Zero) { UnhookWindowsHookEx(hook); hook = IntPtr.Zero; }
                    }));
                    l.BeginInvokeShutdown(DispatcherPriority.Normal);
                }
                catch { }
            }
            if (held && replayed) Native.keybd_event(heldVk, 0, KEYEVENTF_KEYUP | KEYEVENTF_EXTENDEDKEY, UIntPtr.Zero);
            held = replayed = false;
        }

        static bool ctrlDown;

        static IntPtr OnKey(int code, IntPtr wParam, IntPtr lParam)
        {
            try
            {
                if (code >= 0)
                {
                    var k = (KBDLLHOOKSTRUCT)Marshal.PtrToStructure(lParam, typeof(KBDLLHOOKSTRUCT));
                    // Frappes simulées (les nôtres, celles du dock, d'autres applis) : on laisse passer telles quelles.
                    if ((k.flags & LLKHF_INJECTED) == 0)
                    {
                        int msg = wParam.ToInt32();
                        bool down = msg == WM_KEYDOWN || msg == WM_SYSKEYDOWN, up = msg == WM_KEYUP || msg == WM_SYSKEYUP;
                        bool win = k.vkCode == VK_LWIN || k.vkCode == VK_RWIN;

                        if (k.vkCode == 0xA2 || k.vkCode == 0xA3 || k.vkCode == 0x11) ctrlDown = down || (!up && ctrlDown);
                        // Ctrl+Échap ouvre le menu Démarrer de Windows : on ouvre celui de Galet à la place.
                        if (k.vkCode == 0x1B && ctrlDown && !held)
                        {
                            if (down) { var tp = Tapped; if (tp != null) ui.BeginInvoke(tp, DispatcherPriority.Input); }
                            return Swallow;
                        }
                        if (win && down)
                        {
                            if (held) return Swallow;                                   // répétition automatique
                            held = true; replayed = false; comboUsed = false; heldVk = (byte)k.vkCode;
                            return Swallow;
                        }
                        if (held && win && up)
                        {
                            held = false;
                            if (replayed)
                            {
                                // Fin d'un raccourci : on relâche la touche pour le système.
                                Native.keybd_event(heldVk, 0, KEYEVENTF_KEYUP | KEYEVENTF_EXTENDEDKEY, UIntPtr.Zero);
                                replayed = false;
                            }
                            else if (!comboUsed)
                            {
                                var h = Tapped;
                                if (h != null) ui.BeginInvoke(h, DispatcherPriority.Input);
                            }
                            return Swallow;
                        }
                        if (held && down && !win)
                        {
                            if (k.vkCode == 0x4C /*L*/ && !replayed)
                            {
                                // Win+L ne peut pas être rejoué (protégé par Windows) : on verrouille directement.
                                held = false;
                                LockWorkStation();
                                return Swallow;
                            }
                            var combo = Combo;
                            if (!replayed && combo != null && combo(k.vkCode)) { comboUsed = true; return Swallow; }
                            // Raccourci : on transmet « Windows enfoncée » puis cette touche, dans l'ordre.
                            if (!replayed)
                            {
                                Native.keybd_event(heldVk, 0, KEYEVENTF_EXTENDEDKEY, UIntPtr.Zero);
                                replayed = true;
                            }
                            uint ext = (k.flags & LLKHF_EXTENDED) != 0 ? KEYEVENTF_EXTENDEDKEY : 0;
                            Native.keybd_event((byte)k.vkCode, (byte)k.scanCode, ext, UIntPtr.Zero);
                            return Swallow;   // la version rejouée remplace l'originale (sinon elle passerait avant « Windows »)
                        }
                    }
                }
            }
            catch { }
        pass:
            return CallNextHookEx(hook, code, wParam, lParam);
        }
    }
}
