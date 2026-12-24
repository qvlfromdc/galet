using System;
using System.IO;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace Galet
{
    /// <summary>
    /// L'icône de Galet bouge dans le dock tant que la souris est dessus. L'image animée est posée sur l'icône fixe
    /// et apparaît en fondu. Les images ne sont préparées qu'au premier survol, hors du fil de l'interface.
    /// </summary>
    class LiveIcon
    {
        static BitmapSource[] frames;
        static string framesKey, loadingKey;

        readonly Image view;
        readonly string style, key;
        readonly Color accent;
        readonly DispatcherTimer timer;
        int n;
        bool on;

        public static bool IsOurs(DockItem it)
        {
            string exe = it.ExePath ?? (it.Pinned != null ? WindowTracker.ResolveTarget(it.Pinned.Path) : null);
            string name = Path.GetFileName(exe ?? "");
            return name.Equals("Galet.exe", StringComparison.OrdinalIgnoreCase);
        }

        public LiveIcon(Grid host, double size, Color accent)
        {
            this.accent = accent;
            style = IconStyle.Current;
            key = style + "|" + accent;
            view = new Image
            {
                Width = size, Height = size, Stretch = Stretch.Fill, Opacity = 0, IsHitTestVisible = false,
                HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
                Clip = new RectangleGeometry(new Rect(0, 0, size, size), size * .24, size * .24)
            };
            RenderOptions.SetBitmapScalingMode(view, BitmapScalingMode.HighQuality);
            host.Children.Add(view);
            timer = new DispatcherTimer(DispatcherPriority.Render) { Interval = TimeSpan.FromMilliseconds(LogoFrames.StepMs) };
            timer.Tick += delegate { var f = frames; if (f != null && framesKey == key) view.Source = f[n = (n + 1) % f.Length]; };
        }

        /// <summary>Appelé par le dock à chaque image : met en route l'icône survolée, arrête la précédente.</summary>
        public static void Hover(LiveIcon target, ref LiveIcon current)
        {
            if (target == current) return;
            if (current != null) current.Stop();
            current = target;
            if (target != null) target.Start();
        }

        void Start()
        {
            on = true;
            if (framesKey == key) { Play(); return; }
            if (loadingKey == key) return;
            loadingKey = key;
            var ui = view.Dispatcher;
            var t = new Thread(delegate ()
            {
                BitmapSource[] f = null;
                try { f = LogoFrames.Load(style, accent); } catch (Exception ex) { Log.Write("Icône animée : " + ex.Message); }
                ui.BeginInvoke(new Action(delegate
                {
                    loadingKey = null;
                    if (f == null) return;
                    frames = f; framesKey = key;
                    if (on) Play();
                }));
            });
            t.IsBackground = true; t.Priority = ThreadPriority.BelowNormal; t.Start();
        }

        void Play()
        {
            view.Source = frames[n % frames.Length];
            timer.Start();
            Fade(1, 160, null);
        }

        void Stop()
        {
            on = false;
            Fade(0, 260, delegate { if (!on) { timer.Stop(); view.Source = null; n = 0; } });
        }

        void Fade(double to, int ms, Action done)
        {
            var a = new DoubleAnimation(to, TimeSpan.FromMilliseconds(ms));
            if (done != null) a.Completed += delegate { done(); };
            view.BeginAnimation(UIElement.OpacityProperty, a);
        }
    }
}
