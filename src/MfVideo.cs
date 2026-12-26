using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Windows.Threading;

namespace Galet
{
    /// <summary>
    /// Fond vidéo 24 h/24 avec le moteur vidéo de Windows (Media Foundation / EVR) :
    /// décodage par la carte graphique, rendu direct dans une fenêtre native placée derrière les icônes du bureau,
    /// une fenêtre par écran, image recadrée pour remplir l'écran sans déformation.
    /// Lit tout ce que Windows sait lire (H.264, HEVC, VP9, AV1… selon les extensions installées).
    /// </summary>
    class MfVideo : IDisposable
    {
        // ---------------------------------------------------------------- Interop MFPlay
        [StructLayout(LayoutKind.Sequential)] struct SIZE { public int cx, cy; }
        [StructLayout(LayoutKind.Sequential)] struct NRECT { public float left, top, right, bottom; }
        [StructLayout(LayoutKind.Explicit, Size = 24)] struct PROPVARIANT { [FieldOffset(0)] public ushort vt; [FieldOffset(8)] public long hVal; }

        [ComImport, Guid("A714590A-58AF-430a-85BF-44F5EC838D85"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IMFPMediaPlayer
        {
            [PreserveSig] int Play(); [PreserveSig] int Pause(); [PreserveSig] int Stop(); [PreserveSig] int FrameStep();
            [PreserveSig] int SetPosition(ref Guid type, ref PROPVARIANT v); [PreserveSig] int GetPosition(ref Guid type, out PROPVARIANT v);
            [PreserveSig] int GetDuration(ref Guid type, out PROPVARIANT v); [PreserveSig] int SetRate(float r); [PreserveSig] int GetRate(out float r);
            [PreserveSig] int GetSupportedRates(bool fwd, out float slow, out float fast); [PreserveSig] int GetState(out int state);
            [PreserveSig] int CreateMediaItemFromURL([MarshalAs(UnmanagedType.LPWStr)] string url, bool sync, IntPtr user, out IntPtr item);
            [PreserveSig] int CreateMediaItemFromObject(IntPtr obj, bool sync, IntPtr user, out IntPtr item);
            [PreserveSig] int SetMediaItem(IntPtr item); [PreserveSig] int ClearMediaItem(); [PreserveSig] int GetMediaItem(out IntPtr item);
            [PreserveSig] int GetVolume(out float v); [PreserveSig] int SetVolume(float v); [PreserveSig] int GetBalance(out float b); [PreserveSig] int SetBalance(float b);
            [PreserveSig] int GetMute(out bool m); [PreserveSig] int SetMute(bool m);
            [PreserveSig] int GetNativeVideoSize(out SIZE video, out SIZE arVideo); [PreserveSig] int GetIdealVideoSize(out SIZE min, out SIZE max);
            [PreserveSig] int SetVideoSourceRect(ref NRECT r); [PreserveSig] int GetVideoSourceRect(out NRECT r);
            [PreserveSig] int SetAspectRatioMode(int mode); [PreserveSig] int GetAspectRatioMode(out int mode);
            [PreserveSig] int GetVideoWindow(out IntPtr hwnd); [PreserveSig] int UpdateVideo();
            [PreserveSig] int SetBorderColor(int c); [PreserveSig] int GetBorderColor(out int c);
            [PreserveSig] int InsertEffect(IntPtr e, bool opt); [PreserveSig] int RemoveEffect(IntPtr e); [PreserveSig] int RemoveAllEffects(); [PreserveSig] int Shutdown();
        }

        [DllImport("mfplay.dll")]
        static extern int MFPCreateMediaPlayer([MarshalAs(UnmanagedType.LPWStr)] string url, bool start, int opts, IntPtr cb, IntPtr hwnd, out IMFPMediaPlayer p);

        // ---------------------------------------------------------------- Fenêtres natives
        delegate IntPtr WndProcFn(IntPtr h, uint m, IntPtr w, IntPtr l);
        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        struct WNDCLASSEX
        {
            public int cbSize; public uint style; public WndProcFn lpfnWndProc; public int cbClsExtra, cbWndExtra;
            public IntPtr hInstance, hIcon, hCursor, hbrBackground; public string lpszMenuName, lpszClassName; public IntPtr hIconSm;
        }
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern ushort RegisterClassEx(ref WNDCLASSEX c);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern IntPtr CreateWindowEx(uint ex, string cls, string name, uint style, int x, int y, int w, int h, IntPtr parent, IntPtr menu, IntPtr inst, IntPtr p);
        [DllImport("user32.dll")] static extern IntPtr DefWindowProc(IntPtr h, uint m, IntPtr w, IntPtr l);
        [DllImport("user32.dll")] static extern bool DestroyWindow(IntPtr h);
        [DllImport("user32.dll")] static extern bool ShowWindow(IntPtr h, int cmd);
        [DllImport("user32.dll")] static extern bool SetWindowPos(IntPtr h, IntPtr after, int x, int y, int cx, int cy, uint flags);
        [DllImport("gdi32.dll")] static extern IntPtr GetStockObject(int i);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] static extern IntPtr GetModuleHandle(string n);

        const string ClassName = "GaletVideoSurface";
        static WndProcFn wndProc;
        static bool classRegistered;

        static void EnsureClass()
        {
            if (classRegistered) return;
            wndProc = DefWindowProc; // gardé en champ statique : le ramasse-miettes ne doit pas le libérer
            var wc = new WNDCLASSEX
            {
                cbSize = Marshal.SizeOf(typeof(WNDCLASSEX)), lpfnWndProc = wndProc, hInstance = GetModuleHandle(null),
                hbrBackground = GetStockObject(4 /*BLACK_BRUSH*/), lpszClassName = ClassName
            };
            RegisterClassEx(ref wc);
            classRegistered = true;
        }

        class Screen
        {
            public Native.RECT Rect, Monitor;
            public IntPtr Hwnd;
            public IMFPMediaPlayer Player;
            public bool Cropped, Shown, Rest;
            public long LastPos = -1;
            public int Stall;
            public string Exact;      // vidéo déjà à la taille et au cadrage de cet écran (null : la vidéo normale)
        }

        // ---------------------------------------------------------------- État
        readonly List<Screen> screens = new List<Screen>();
        readonly string file;
        public string Source { get { return file; } }
        readonly Func<IntPtr> findWorker;
        DispatcherTimer loopTimer, healthTimer;
        DateTime openedAt;
        bool everPlayed, failedRaised;

        public int VideoWidth { get; private set; }
        public int VideoHeight { get; private set; }
        public event Action Playing;
        /// <summary>Cadrage choisi pour un écran (null : centré).</summary>
        public Func<Native.RECT, WallCrop> CropFor;
        /// <summary>Le cadrage a changé : appliqué au prochain passage (30 ms).</summary>
        public void Recrop()
        {
            foreach (var s in screens)
            {
                s.Cropped = false;
                if (s.Player == null || Exact(s) == s.Exact) continue;
                // Cadrage changé : la vidéo faite pour l'ancien cadrage ne convient plus (ou convient de nouveau).
                Drop(s);
                CreatePlayer(s);
            }
            if (loopTimer != null) loopTimer.Interval = TimeSpan.FromMilliseconds(15);
        }
        /// <summary>Vidéo préparée exprès pour un écran (taille, cadrage et cadence exacts), ou null.</summary>
        public Func<Native.RECT, string> ExactFor;
        string Exact(Screen s) { return ExactFor == null ? null : ExactFor(s.Monitor); }
        static void Drop(Screen s)
        {
            try { s.Player.Shutdown(); } catch { }
            try { Marshal.ReleaseComObject(s.Player); } catch { }
            s.Player = null;
        }
        public event Action<string> Failed;

        public MfVideo(string file, Func<IntPtr> findWorker)
        {
            this.file = file;
            this.findWorker = findWorker;
            EnsureClass();
        }

        public void Start(List<Native.RECT> monitors)
        {
            Build(monitors);

            // Boucle : dès que la vidéo se termine, retour au début (vérifié de près seulement quand la fin approche).
            loopTimer = new DispatcherTimer(DispatcherPriority.Render) { Interval = TimeSpan.FromMilliseconds(30) };
            loopTimer.Tick += delegate { LoopTick(); };
            loopTimer.Start();

            // Santé : image figée, fenêtre perdue (Explorateur redémarré)… on répare.
            healthTimer = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromSeconds(2) };
            healthTimer.Tick += delegate { HealthTick(); };
            healthTimer.Start();
        }

        void Build(List<Native.RECT> monitors)
        {
            DestroyScreens();
            IntPtr worker = findWorker();
            if (worker == IntPtr.Zero) { Log.Write("WorkerW introuvable : fond vidéo impossible à placer."); return; }
            openedAt = DateTime.UtcNow;
            if (loopTimer != null) loopTimer.Interval = TimeSpan.FromMilliseconds(15);
            foreach (var m in monitors)
            {
                // Surface 1 pixel plus haute que l'écran (le pixel en trop sort par le bas, invisible) :
                // une vidéo exactement « plein écran » déclenche les améliorations vidéo du pilote graphique
                // (NVIDIA RTX Video), qui cassent les couleurs, voire plantent, derrière le bureau.
                var area = m;
                area.bottom += 1;
                var s = new Screen { Rect = area, Monitor = m };
                var r = area;
                Native.MapWindowPoints(IntPtr.Zero, worker, ref r, 2);
                s.Hwnd = CreateWindowEx(0x08000000 | 0x80 /*NOACTIVATE|TOOLWINDOW*/, ClassName, "Galet — fond vidéo",
                    0x40000000 | 0x04000000 | 0x02000000 /*CHILD|CLIPSIBLINGS|CLIPCHILDREN*/,
                    r.left, r.top, area.right - area.left, area.bottom - area.top, worker, IntPtr.Zero, GetModuleHandle(null), IntPtr.Zero);
                if (s.Hwnd == IntPtr.Zero) { Log.Write("Fenêtre vidéo impossible à créer."); continue; }
                // Cachée jusqu'à la première image, et sous le fond précédent : jamais d'écran noir entre deux fonds.
                SetWindowPos(s.Hwnd, new IntPtr(1) /*HWND_BOTTOM*/, 0, 0, 0, 0, 0x1 | 0x2 | 0x10 /*NOSIZE|NOMOVE|NOACTIVATE*/);
                CreatePlayer(s);
                screens.Add(s);
            }
        }

        void CreatePlayer(Screen s)
        {
            IMFPMediaPlayer p;
            s.Exact = Exact(s);
            int hr = MFPCreateMediaPlayer(s.Exact ?? file, true, 0, IntPtr.Zero, s.Hwnd, out p);
            if (hr != 0 || p == null) { Log.Write("Lecteur vidéo : erreur 0x" + hr.ToString("X8")); return; }
            p.SetMute(true);
            p.SetVolume(0);
            p.SetBorderColor(0);
            s.Player = p;
            s.Cropped = false;
            s.LastPos = -1;
            s.Stall = 0;
        }

        static readonly Guid PosType = Guid.Empty; // MFP_POSITIONTYPE_100NS

        void LoopTick()
        {
            double next = 400;
            foreach (var s in screens)
            {
                var p = s.Player;
                if (p == null || s.Rest) continue;
                int state;
                if (p.GetState(out state) != 0) { next = 30; continue; }
                next = Math.Min(next, s.Shown && s.Cropped && state == 2 ? Left(p) - 80 : 15);
                // 1 = arrêtée (fin de la vidéo) → on repart du début.
                if (state == 1 && everPlayed)
                {
                    var g = PosType;
                    var zero = new PROPVARIANT { vt = 20 /*VT_I8*/, hVal = 0 };
                    p.SetPosition(ref g, ref zero);
                    p.Play();
                }
                if (state == 2 /*lecture*/ && !s.Cropped) Crop(s);
                if (!s.Shown && (s.Cropped || (DateTime.UtcNow - openedAt).TotalSeconds > 3)) { s.Shown = true; ShowWindow(s.Hwnd, 8 /*SW_SHOWNA*/); s.Player.UpdateVideo(); }
            }
            if (loopTimer == null) return;
            var wait = TimeSpan.FromMilliseconds(Math.Max(15, (int)next));
            if (Math.Abs((loopTimer.Interval - wait).TotalMilliseconds) > 5) loopTimer.Interval = wait;
        }

        /// <summary>Millisecondes avant la fin de la vidéo.</summary>
        static double Left(IMFPMediaPlayer p)
        {
            var g = PosType;
            PROPVARIANT pos, dur;
            if (p.GetPosition(ref g, out pos) != 0 || p.GetDuration(ref g, out dur) != 0 || dur.hVal <= 0) return 15;
            return (dur.hVal - pos.hVal) / 1e4;
        }

        /// <summary>Met en pause les écrans cachés, relance les autres là où ils en étaient.</summary>
        public void Rest(Func<Native.RECT, bool> hidden)
        {
            foreach (var s in screens)
            {
                if (s.Player == null || !s.Shown || !everPlayed) continue;
                bool rest = hidden(s.Monitor);
                if (rest == s.Rest) continue;
                s.Rest = rest;
                s.LastPos = -1; s.Stall = 0;
                if (rest) s.Player.Pause(); else s.Player.Play();
            }
            if (loopTimer != null && screens.Exists(s => !s.Rest && s.Stall == 0 && s.LastPos == -1)) loopTimer.Interval = TimeSpan.FromMilliseconds(15);
        }

        /// <summary>Recadre la vidéo pour remplir l'écran sans la déformer (comme « Remplir » dans Windows).</summary>
        void Crop(Screen s)
        {
            SIZE v, ar;
            if (s.Player.GetNativeVideoSize(out v, out ar) != 0 || v.cx <= 0 || v.cy <= 0) return;
            if (s.Exact == null) { VideoWidth = v.cx; VideoHeight = v.cy; }
            double vw = ar.cx > 0 ? ar.cx : v.cx, vh = ar.cy > 0 ? ar.cy : v.cy;
            double sw = s.Rect.right - s.Rect.left, sh = s.Rect.bottom - s.Rect.top;
            var seen = WallCrop.Visible(CropFor != null ? CropFor(s.Monitor) : null, vw / vh, sw / sh);
            // Déjà cadrée : un pixel de vidéo = un pixel d'écran (la surface a une ligne de plus que l'écran, la vidéo deux).
            if (s.Exact != null) seen = new System.Windows.Rect(0, 0, 1, Math.Min(1, sh / v.cy));
            var rect = new NRECT
            {
                left = (float)Math.Max(0, seen.Left), top = (float)Math.Max(0, seen.Top),
                right = (float)Math.Min(1, seen.Right), bottom = (float)Math.Min(1, seen.Bottom)
            };
            s.Player.SetVideoSourceRect(ref rect);
            s.Player.SetAspectRatioMode(0 /*MFVideoARMode_None : remplit la fenêtre*/);
            s.Player.UpdateVideo();
            s.Cropped = true;
            if (!everPlayed)
            {
                everPlayed = true;
                Log.Write("Fond vidéo : " + v.cx + "×" + v.cy + " sur " + screens.Count + " écran(s), décodage matériel" + (s.Exact != null ? ", version fluide" : "") + ".");
                if (Playing != null) Playing();
            }
        }

        void HealthTick()
        {
            // Explorateur redémarré : nos fenêtres ont disparu avec le bureau → on reconstruit.
            bool lost = screens.Count == 0;
            foreach (var s in screens) if (!Native.IsWindow(s.Hwnd)) lost = true;
            if (lost)
            {
                Log.Write("Fenêtres du fond vidéo perdues : reconstruction.");
                Build(CurrentRects());
                return;
            }

            // Jamais démarrée après 8 s : format non lisible.
            if (!everPlayed)
            {
                if (!failedRaised && (DateTime.UtcNow - openedAt).TotalSeconds > 8)
                {
                    failedRaised = true;
                    if (Failed != null) Failed("Windows n'arrive pas à lire cette vidéo.");
                }
                return;
            }

            foreach (var s in screens)
            {
                var p = s.Player;
                if (p == null) { CreatePlayer(s); s.Rest = false; continue; }
                if (s.Rest) continue;
                int state;
                p.GetState(out state);
                if (state == 3 /*pause*/ || state == 0 /*vide*/) p.Play();
                var g = PosType;
                PROPVARIANT pos;
                long now = p.GetPosition(ref g, out pos) == 0 ? pos.hVal : -1;
                s.Stall = now == s.LastPos ? s.Stall + 1 : 0;
                s.LastPos = now;
                if (s.Stall == 2)
                {
                    // Un simple rappel suffit souvent : pas besoin de recréer le lecteur (coupure visible).
                    p.Pause(); p.Play();
                    if (loopTimer != null) loopTimer.Interval = TimeSpan.FromMilliseconds(15);
                }
                if (s.Stall >= 4)
                {
                    // Image figée depuis 8 s : on recrée le lecteur de cet écran.
                    Log.Write("Fond vidéo figé : relance du lecteur.");
                    try { p.Shutdown(); } catch { }
                    Marshal.ReleaseComObject(p);
                    s.Player = null;
                    CreatePlayer(s);
                }
            }
        }

        List<Native.RECT> CurrentRects() { return Monitors.All(); }

        /// <summary>Écrans changés / sortie de veille / Explorateur redémarré : on recrée tout.</summary>
        public void Rebuild(List<Native.RECT> monitors) { if (!asleep) Build(monitors ?? Monitors.All()); }

        bool asleep;

        /// <summary>Jeu ou film en plein écran : lecteurs et fenêtres fermés, toute leur mémoire (carte graphique comprise) est rendue.</summary>
        public void Sleep()
        {
            if (asleep) return;
            asleep = true;
            if (loopTimer != null) loopTimer.Stop();
            if (healthTimer != null) healthTimer.Stop();
            DestroyScreens();
        }

        /// <summary>Le fond repart du début : c'est l'image fixe que Windows montrait pendant ce temps, on ne voit pas de saut.</summary>
        public void Wake()
        {
            if (!asleep) return;
            asleep = false;
            Build(Monitors.All());
            if (loopTimer != null) loopTimer.Start();
            if (healthTimer != null) healthTimer.Start();
        }

        public void Play() { foreach (var s in screens) if (s.Player != null && !s.Rest) s.Player.Play(); }

        void DestroyScreens()
        {
            foreach (var s in screens)
            {
                if (s.Player != null) { try { s.Player.Shutdown(); } catch { } try { Marshal.ReleaseComObject(s.Player); } catch { } }
                if (s.Hwnd != IntPtr.Zero) DestroyWindow(s.Hwnd);
            }
            screens.Clear();
        }

        public void Dispose()
        {
            if (loopTimer != null) { loopTimer.Stop(); loopTimer = null; }
            if (healthTimer != null) { healthTimer.Stop(); healthTimer = null; }
            DestroyScreens();
        }
    }
}
