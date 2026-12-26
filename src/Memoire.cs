using System;
using System.Diagnostics;
using System.Runtime;
using System.Runtime.InteropServices;
using System.Windows.Threading;

namespace Galet
{
    /// <summary>Rend à Windows la mémoire qui ne sert plus, une seule fois et au calme (jamais pendant une animation).</summary>
    static class Memoire
    {
        [DllImport("psapi.dll")] static extern bool EmptyWorkingSet(IntPtr process);

        static DispatcherTimer timer;
        static bool trim;

        /// <summary>Ménage dans quelques secondes ; un nouvel appel repousse le précédent. À appeler depuis l'interface.</summary>
        public static void Later(double seconds, bool everything = false)
        {
            if (timer == null)
            {
                timer = new DispatcherTimer(DispatcherPriority.ApplicationIdle);
                timer.Tick += delegate { timer.Stop(); Clean(); };
            }
            trim = everything;
            timer.Stop();
            timer.Interval = TimeSpan.FromSeconds(seconds);
            timer.Start();
        }

        /// <summary>Annule la partie « tout rendre » (on revient d'un jeu : le fond a de nouveau besoin de sa mémoire).</summary>
        public static void KeepAll() { trim = false; }

        static void Clean()
        {
            bool all = trim;
            trim = false;
            try
            {
                GCSettings.LargeObjectHeapCompactionMode = GCLargeObjectHeapCompactionMode.CompactOnce;
                GC.Collect(2, GCCollectionMode.Forced, true, true);
                if (all) using (var p = Process.GetCurrentProcess()) EmptyWorkingSet(p.Handle);
            }
            catch (Exception ex) { Log.Write("Ménage de la mémoire : " + ex.Message); }
        }
    }
}
