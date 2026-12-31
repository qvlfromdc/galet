using System;
using System.Runtime.InteropServices;
using System.Text;

namespace Galet
{
    /// <summary>
    /// Dossier double-cliqué DANS une fenêtre de l'explorateur de Windows : on continue dans cette fenêtre,
    /// au lieu d'en ouvrir une de Galet à chaque pas.
    /// </summary>
    static class WindowsExplorer
    {
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int GetClassName(IntPtr h, StringBuilder s, int max);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern IntPtr FindWindowEx(IntPtr parent, IntPtr after, string cls, string title);

        [ComImport, Guid("6d5140c1-7436-11ce-8034-00aa006009fa"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IServiceProvider { [PreserveSig] int QueryService(ref Guid service, ref Guid iid, out IntPtr obj); }
        [ComImport, Guid("00000114-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IOleWindow { [PreserveSig] int GetWindow(out IntPtr hwnd); }

        /// <summary>Vrai si la fenêtre Windows au premier plan est allée dans ce dossier.</summary>
        public static bool Navigate(string path) { return Navigate(Native.GetForegroundWindow(), path); }

        internal static bool Navigate(IntPtr front, string path)
        {
            try
            {
                var cls = new StringBuilder(64);
                if (front == IntPtr.Zero || GetClassName(front, cls, 64) == 0 || cls.ToString() != "CabinetWClass") return false;
                IntPtr activeTab = FindWindowEx(front, IntPtr.Zero, "ShellTabWindowClass", null); // l'onglet visible est toujours le premier
                dynamic shell = Activator.CreateInstance(Type.GetTypeFromProgID("Shell.Application"));
                dynamic windows = shell.Windows();
                dynamic only = null; int count = 0;
                for (int i = 0; i < windows.Count; i++)
                {
                    dynamic w = windows.Item(i);
                    if (w == null) continue;
                    try { if (new IntPtr((long)w.HWND) != front) continue; } catch { continue; }
                    only = w; count++;
                    if (activeTab != IntPtr.Zero && TabOf((object)w) == activeTab) { w.Navigate2(path); return true; }
                }
                if (count == 1) { only.Navigate2(path); return true; }
            }
            catch (Exception ex) { Log.Write("Explorateur de Windows : " + ex.Message); }
            return false;
        }

        static IntPtr TabOf(object window)
        {
            var sp = window as IServiceProvider;
            if (sp == null) return IntPtr.Zero;
            Guid browser = new Guid("4C96BE40-915C-11CF-99D3-00AA004AE837"), iid = new Guid("00000114-0000-0000-C000-000000000046");
            IntPtr p, h = IntPtr.Zero;
            if (sp.QueryService(ref browser, ref iid, out p) != 0 || p == IntPtr.Zero) return IntPtr.Zero;
            try { ((IOleWindow)Marshal.GetObjectForIUnknown(p)).GetWindow(out h); } finally { Marshal.Release(p); }
            return h;
        }
    }
}
