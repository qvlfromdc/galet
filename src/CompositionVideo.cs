#if WINRT
using System;
using System.Collections.Generic;
using System.IO;
using System.Numerics;
using System.Runtime.InteropServices;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Windows.Media.Core;
using Windows.Media.Playback;
using Windows.UI.Composition;
using Windows.UI.Composition.Desktop;

namespace Galet
{
    /// <summary>
    /// Lecteur vidéo moderne de Windows (Media Foundation) affiché directement par le compositeur de Windows :
    /// décodage matériel, boucle native sans coupure, aucun passage par le rendu WPF. Une seule vidéo décodée,
    /// affichée sur autant de fenêtres (écrans) que voulu. Lit l'AV1, le HEVC, le VP9… si l'extension est installée.
    /// </summary>
    class CompositionVideo : IDisposable
    {
        // ---------------------------------------------------------------- Interop
        [StructLayout(LayoutKind.Sequential)]
        struct DispatcherQueueOptions { public int dwSize; public int threadType; public int apartmentType; }

        [DllImport("CoreMessaging.dll")]
        static extern int CreateDispatcherQueueController(DispatcherQueueOptions options, out IntPtr controller);

        [ComImport, Guid("29E691FA-4567-4DCA-B319-D0F207EB6807"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface ICompositorDesktopInterop
        {
            void CreateDesktopWindowTarget(IntPtr hwnd, [MarshalAs(UnmanagedType.Bool)] bool isTopmost, out IntPtr target);
        }

        static object dispatcherQueueController;
        static Compositor compositor;

        static void EnsureCompositor()
        {
            if (compositor != null) return;
            if (dispatcherQueueController == null)
            {
                var opt = new DispatcherQueueOptions { dwSize = Marshal.SizeOf(typeof(DispatcherQueueOptions)), threadType = 2 /*CURRENT*/, apartmentType = 2 /*STA*/ };
                IntPtr ctrl;
                int hr = CreateDispatcherQueueController(opt, out ctrl);
                if (hr != 0) Marshal.ThrowExceptionForHR(hr);
                dispatcherQueueController = Marshal.GetObjectForIUnknown(ctrl);
            }
            compositor = new Compositor();
        }

        // ---------------------------------------------------------------- Instance
        readonly Dispatcher ui;
        MediaPlayer player;
        MediaPlayerSurface surface;
        CompositionSurfaceBrush brush;
        readonly List<DesktopWindowTarget> targets = new List<DesktopWindowTarget>();
        readonly List<SpriteVisual> visuals = new List<SpriteVisual>();

        public event Action Opened;
        public event Action<string> Failed;
        public int Width { get; private set; }
        public int Height { get; private set; }
        public string File { get; private set; }

        public CompositionVideo(Dispatcher uiDispatcher)
        {
            ui = uiDispatcher;
            EnsureCompositor();
        }

        public void Open(string file)
        {
            File = file;
            player = new MediaPlayer
            {
                IsLoopingEnabled = true,   // boucle gérée par Windows : aucune coupure
                IsMuted = true,
                Volume = 0,
                AutoPlay = true,
                AudioCategory = MediaPlayerAudioCategory.Other
            };
            player.CommandManager.IsEnabled = false; // pas de contrôle par les touches multimédia / Windows
            player.MediaOpened += (s, e) => ui.BeginInvoke(new Action(OnOpened));
            player.MediaFailed += (s, e) =>
            {
                string msg = e.ErrorMessage;
                string err = e.Error.ToString();
                ui.BeginInvoke(new Action(delegate { if (Failed != null) Failed(err + (string.IsNullOrEmpty(msg) ? "" : " — " + msg)); }));
            };
            surface = player.GetSurface(compositor);
            brush = compositor.CreateSurfaceBrush(surface.CompositionSurface);
            brush.Stretch = CompositionStretch.UniformToFill;
            brush.HorizontalAlignmentRatio = 0.5f;
            brush.VerticalAlignmentRatio = 0.5f;
            brush.BitmapInterpolationMode = CompositionBitmapInterpolationMode.Linear;
            foreach (var v in visuals) v.Brush = brush;
            player.Source = MediaSource.CreateFromUri(new Uri(file));
        }

        void OnOpened()
        {
            if (player == null) return;
            var s = player.PlaybackSession;
            Width = (int)s.NaturalVideoWidth;
            Height = (int)s.NaturalVideoHeight;
            // Surface à la taille réelle de la vidéo : toute la définition est conservée.
            if (Width > 0 && Height > 0) player.SetSurfaceSize(new Windows.Foundation.Size(Width, Height));
            player.Play();
            if (Opened != null) Opened();
        }

        /// <summary>Affiche la vidéo dans une fenêtre (une par écran). Le contenu WPF de la fenêtre reste dessous.</summary>
        public void AddWindow(IntPtr hwnd)
        {
            var interop = (ICompositorDesktopInterop)(object)compositor;
            IntPtr raw;
            interop.CreateDesktopWindowTarget(hwnd, true, out raw);
            var target = (DesktopWindowTarget)Marshal.GetObjectForIUnknown(raw);
            Marshal.Release(raw);
            var v = compositor.CreateSpriteVisual();
            v.RelativeSizeAdjustment = Vector2.One;
            if (Environment.GetEnvironmentVariable("GALET_OPACITY_TEST") == "1") v.Opacity = 0.999f;
            if (brush != null) v.Brush = brush;
            target.Root = v;
            targets.Add(target);
            visuals.Add(v);
        }

        public void ClearWindows()
        {
            foreach (var t in targets) { try { t.Root = null; t.Dispose(); } catch { } }
            foreach (var v in visuals) { try { v.Dispose(); } catch { } }
            targets.Clear();
            visuals.Clear();
        }

        /// <summary>Santé de la lecture (pour la surveillance 24 h/24).</summary>
        public TimeSpan Position { get { try { return player == null ? TimeSpan.Zero : player.PlaybackSession.Position; } catch { return TimeSpan.Zero; } } }
        public bool IsPlaying { get { try { return player != null && player.PlaybackSession.PlaybackState == MediaPlaybackState.Playing; } catch { return false; } } }

        public void Play() { try { if (player != null) player.Play(); } catch { } }

        /// <summary>Rouvre la vidéo (après une veille, une erreur passagère…), en gardant les fenêtres.</summary>
        public void Reopen()
        {
            string f = File;
            DisposePlayer();
            Open(f);
        }

        void DisposePlayer()
        {
            try { if (player != null) { player.Pause(); player.Source = null; player.Dispose(); } } catch { }
            try { if (surface != null) surface.Dispose(); } catch { }
            try { if (brush != null) brush.Dispose(); } catch { }
            player = null; surface = null; brush = null;
        }

        public void Dispose()
        {
            ClearWindows();
            DisposePlayer();
        }

        /// <summary>Image de la vidéo en pleine définition (pour le fond Windows fixe et le verre du dock).</summary>
        public static async System.Threading.Tasks.Task<BitmapSource> GrabFrameAsync(string file, int width, int height)
        {
            var sf = await Windows.Storage.StorageFile.GetFileFromPathAsync(file);
            var clip = await Windows.Media.Editing.MediaClip.CreateFromFileAsync(sf);
            var comp = new Windows.Media.Editing.MediaComposition();
            comp.Clips.Add(clip);
            var at = TimeSpan.FromMilliseconds(Math.Min(500, clip.OriginalDuration.TotalMilliseconds / 2));
            var stream = await comp.GetThumbnailAsync(at, width, height, Windows.Media.Editing.VideoFramePrecision.NearestFrame);
            comp.Clips.Clear();
            using (stream)
            using (var s = System.IO.WindowsRuntimeStreamExtensions.AsStreamForRead(stream))
            using (var ms = new MemoryStream())
            {
                s.CopyTo(ms);
                ms.Position = 0;
                var frame = BitmapFrame.Create(ms, BitmapCreateOptions.None, BitmapCacheOption.OnLoad);
                frame.Freeze();
                return frame;
            }
        }
    }
}
#endif
