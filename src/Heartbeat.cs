using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;

namespace Galet
{
    /// <summary>
    /// Veille à ce que la barre ne reste jamais figée. Deux pannes possibles :
    /// - l'interface est bloquée (un appel à Windows ou à une autre appli qui ne revient pas) ;
    /// - l'interface tourne, mais le moteur de dessin de WPF ne livre plus aucune image : la barre garde une vieille image.
    /// Pour la seconde, chaque dock porte un point invisible qui change de valeur ; on relit l'image réellement affichée.
    /// Sans changement, on relance le dessin, et si cela ne suffit pas, le programme.
    /// </summary>
    static class Heartbeat
    {
        /// <summary>Ce qu'un dock expose à la surveillance.</summary>
        public interface IPatient
        {
            /// <summary>Change le point invisible. Renvoie la fenêtre à relire, ou zéro si ce dock n'est pas à surveiller.</summary>
            IntPtr Beat(bool phase);
        }

        [DllImport("user32.dll")] static extern bool PrintWindow(IntPtr h, IntPtr dc, uint flags);
        [DllImport("user32.dll")] static extern bool GetLastInputInfo(ref LASTINPUTINFO i);
        [DllImport("kernel32.dll")] static extern bool TerminateProcess(IntPtr p, uint code);
        [DllImport("kernel32.dll")] static extern IntPtr GetCurrentProcess();
        [StructLayout(LayoutKind.Sequential)] struct LASTINPUTINFO { public int Size; public uint Time; }

        const int Every = 5, HungAfter = 10;   // secondes
        static readonly List<IPatient> patients = new List<IPatient>();
        static Dispatcher ui;
        static Thread thread, uiThread;
        static volatile bool stopping;
        /// <summary>Relance le programme ; renvoie false s'il vaut mieux attendre (vient de démarrer).</summary>
        public static Func<bool> Relaunch;

        public static void Add(IPatient p) { lock (patients) patients.Add(p); }
        public static void Remove(IPatient p) { lock (patients) patients.Remove(p); }

        public static void Start()
        {
            if (thread != null) return;
            ui = Dispatcher.CurrentDispatcher;
            uiThread = Thread.CurrentThread;
            thread = new Thread(Loop) { IsBackground = true, Name = "Galet surveillance" };
            thread.Start();
        }

        public static void Stop() { stopping = true; }

        // Le temps est compté en tours de boucle, pas à l'horloge : une mise en veille n'est donc jamais prise pour un blocage.
        static void Loop()
        {
            bool phase = false;
            int stale = 0, good = 0;
            var proven = new HashSet<IntPtr>();     // fenêtres dont la relecture a déjà marché : sans cette preuve, on ne conclut rien
            while (!stopping)
            {
                for (int i = 0; i < (stale > 0 ? 1 : Every) && !stopping; i++) Thread.Sleep(1000);
                if (stopping) return;
                try
                {
                    phase = !phase;
                    var windows = Beat(phase);
                    if (windows == null) { if (!stopping) Hung(); continue; }
                    if (Covered.Locked || Away()) { stale = 0; continue; }   // écran éteint ou verrouillé : Windows ne dessine plus
                    Thread.Sleep(stale > 0 ? 1000 : 400);
                    bool bad = false, seen = false;
                    foreach (var h in windows)
                    {
                        bool? on = Read(h);
                        if (on == null) continue;
                        seen = true;
                        if (on == phase) proven.Add(h);
                        else if (proven.Contains(h)) bad = true;
                    }
                    if (!seen) continue;
                    if (!bad)
                    {
                        // Le point n'a que deux valeurs : une image figée tombe juste une fois sur deux. Il faut deux bons tours de suite.
                        if (++good < 2 || stale == 0) continue;
                        if (stale > 1) Log.Write("Affichage de la barre reparti.");
                        stale = 0;
                        continue;
                    }
                    good = 0;
                    stale++;
                    if (stale == 2) { Log.Write("Affichage de la barre figé : relance du dessin."); Redraw(); }
                    else if (stale >= 5) { Log.Write("Affichage toujours figé : relance de Galet."); if (Restart()) return; }
                }
                catch (Exception ex) { Log.Write("Surveillance de la barre : " + ex.Message); }
            }
        }

        static bool Away()
        {
            var i = new LASTINPUTINFO { Size = Marshal.SizeOf(typeof(LASTINPUTINFO)) };
            return GetLastInputInfo(ref i) && unchecked((uint)Environment.TickCount - i.Time) > 60000;
        }

        /// <summary>Change les points depuis le fil de l'interface. Renvoie null si celui-ci ne répond pas.</summary>
        static List<IntPtr> Beat(bool phase)
        {
            var list = new List<IntPtr>();
            var done = new ManualResetEvent(false);
            ui.BeginInvoke(new Action(delegate
            {
                try
                {
                    IPatient[] all;
                    lock (patients) all = patients.ToArray();
                    foreach (var p in all) { IntPtr h = p.Beat(phase); if (h != IntPtr.Zero) list.Add(h); }
                }
                catch (Exception ex) { Log.Write("Surveillance de la barre : " + ex.Message); }
                finally { done.Set(); }
            }), DispatcherPriority.Background);
            for (int i = 0; i < HungAfter * 4; i++) { if (done.WaitOne(250)) return list; if (stopping) return null; }
            return null;
        }

        /// <summary>Relit le point dans l'image réellement livrée à Windows. null : illisible.</summary>
        static bool? Read(IntPtr h)
        {
            if (!Native.IsWindowVisible(h)) return null;
            using (var b = new Bitmap(4, 4, System.Drawing.Imaging.PixelFormat.Format32bppArgb))
            {
                using (var g = Graphics.FromImage(b))
                {
                    IntPtr dc = g.GetHdc();
                    bool ok;
                    try { ok = PrintWindow(h, dc, 2 /*RENDERFULLCONTENT*/); } finally { g.ReleaseHdc(dc); }
                    if (!ok) return null;
                }
                var c = b.GetPixel(1, 1);
                if (c.R == c.B) return null;
                return c.R > c.B;
            }
        }

        static void Redraw()
        {
            ui.BeginInvoke(new Action(delegate
            {
                // Passer un instant par le processeur oblige WPF à jeter ses surfaces et à tout recréer.
                RenderOptions.ProcessRenderMode = RenderMode.SoftwareOnly;
                var t = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
                t.Tick += delegate { t.Stop(); RenderOptions.ProcessRenderMode = RenderMode.Default; };
                t.Start();
            }), DispatcherPriority.Send);
        }

        static void Hung()
        {
            Log.Write("La barre ne répond plus depuis " + HungAfter + " secondes : relance de Galet.");
            Restart();
        }

        static bool Restart()
        {
            if (stopping || Relaunch == null || !Relaunch()) return false;
            // La nouvelle instance attend que celle-ci libère la place. On note d'abord où l'interface était bloquée.
            var note = new Thread(delegate ()
            {
                try
                {
#pragma warning disable 618
                    uiThread.Suspend();
                    StackTrace st;
                    try { st = new StackTrace(uiThread, false); } finally { uiThread.Resume(); }
#pragma warning restore 618
                    Log.Write("Interface à ce moment-là :\r\n" + st);
                }
                catch { }
            }) { IsBackground = true };
            note.Start();
            note.Join(1500);
            TerminateProcess(GetCurrentProcess(), 3);   // arrêt immédiat : un arrêt normal attendrait le fil bloqué
            return true;
        }
    }
}
