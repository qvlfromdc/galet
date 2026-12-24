using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace Galet
{
    partial class LauncherWindow
    {
        /// <summary>Le logo en haut de la fenêtre bouge. Il s'arrête quand la fenêtre n'est plus au premier plan : il ne coûte alors rien.</summary>
        void AnimateLogo()
        {
            var view = El<Image>("Logo");
            view.Source = Logo(88);
            BitmapSource[] frames = null;
            try { frames = LogoFrames.Load(null, Colors.Black); }
            catch (Exception ex) { Log.Write("Logo animé : " + ex.Message); }
            if (frames == null) return;
            view.Clip = new RectangleGeometry(new Rect(0, 0, view.Width, view.Height), view.Width * .24, view.Width * .24);
            view.Source = frames[0];
            if (Motion.Still) return; // animations coupées dans Windows

            int n = 0;
            var timer = new DispatcherTimer(DispatcherPriority.Render) { Interval = TimeSpan.FromMilliseconds(LogoFrames.StepMs) };
            timer.Tick += delegate { view.Source = frames[n = (n + 1) % frames.Length]; };
            Action sync = () => { if (IsVisible && IsActive && WindowState != WindowState.Minimized) timer.Start(); else timer.Stop(); };
            StateChanged += delegate { sync(); };
            IsVisibleChanged += delegate { sync(); };
            Activated += delegate { sync(); };
            Deactivated += delegate { sync(); };
            Closed += delegate { timer.Stop(); };
            sync();
        }
    }
}
