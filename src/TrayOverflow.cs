using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Windows.Automation;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Galet
{
    /// <summary>Une icône cachée de la zone de notification : son nom, son image et sa place dans le panneau de Windows.</summary>
    class TrayIcon
    {
        public string Name;
        public int Index;
        public ImageSource Image;
        public double Size;        // taille d'affichage (unités WPF)
        public bool Tile;          // image opaque (fond du panneau Windows conservé) : à présenter dans une tuile arrondie
    }

    /// <summary>
    /// Les icônes cachées de la barre des tâches (NVIDIA, Discord, éjecter une clé USB…), présentées par Galet.
    /// Windows ne donne pas accès à ces icônes directement : on ouvre son panneau hors de l'écran, on y lit la liste
    /// (automatisation de l'interface) et on en prend une image, puis on le referme. Un clic dans le panneau de Galet
    /// est retransmis à la vraie icône.
    /// </summary>
    static class TrayOverflow
    {
        delegate bool EnumProc(IntPtr h, IntPtr l);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern IntPtr FindWindow(string cls, string title);
        [DllImport("user32.dll")] static extern bool EnumChildWindows(IntPtr parent, EnumProc f, IntPtr l);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int GetClassName(IntPtr h, StringBuilder sb, int n);
        [DllImport("user32.dll")] static extern bool PrintWindow(IntPtr h, IntPtr hdc, uint flags);
        [DllImport("user32.dll")] static extern void mouse_event(uint flags, int dx, int dy, uint data, UIntPtr extra);
        [DllImport("user32.dll")] static extern bool SetLayeredWindowAttributes(IntPtr h, uint key, byte alpha, uint flags);
        const int GWL_EXSTYLE = -20;
        const long WS_EX_LAYERED = 0x80000;

        const string FlyoutClass = "TopLevelWindowForOverflowXamlIsland";
        const int Away = -6000;                      // hors de tous les écrans
        const uint MoveFlags = 0x0001 /*NOSIZE*/ | 0x0004 /*NOZORDER*/ | 0x0010 /*NOACTIVATE*/;
        static readonly object gate = new object();  // une seule manipulation du panneau Windows à la fois

        static IntPtr Flyout() { return FindWindow(FlyoutClass, null); }
        static bool Visible(IntPtr h) { return h != IntPtr.Zero && Native.IsWindowVisible(h); }

        // ------------------------------------------------------------------ Lecture

        /// <summary>Liste et images des icônes cachées. Fil d'arrière-plan uniquement (prend ~0,3 s).</summary>
        public static List<TrayIcon> Read(bool darkPanel, double scale)
        {
            var list = new List<TrayIcon>();
            lock (gate)
            {
                try
                {
                    IntPtr h = OpenAway();
                    if (h == IntPtr.Zero) return list;
                    try
                    {
                        Native.RECT wr;
                        System.Drawing.Bitmap shot = Stable(h, out wr);
                        if (shot == null) return list;
                        using (shot)
                        {
                            var buttons = Buttons(h);
                            for (int i = 0; i < buttons.Count; i++)
                            {
                                var b = buttons[i];
                                var br = b.Current.BoundingRectangle;
                                if (br.IsEmpty) continue;
                                var icon = Cut(shot, (int)Math.Round(br.X - wr.left), (int)Math.Round(br.Y - wr.top), (int)Math.Round(br.Width), (int)Math.Round(br.Height), darkPanel, scale);
                                if (icon == null) continue;
                                icon.Name = b.Current.Name ?? "";
                                icon.Index = i;
                                list.Add(icon);
                            }
                        }
                    }
                    finally { CloseFlyout(h); }
                }
                catch (Exception ex) { Log.Write("Icônes cachées : " + ex.Message); }
            }
            return list;
        }

        /// <summary>Ouvre le panneau de Windows hors de l'écran et attend qu'il soit là. IntPtr.Zero si impossible.</summary>
        static IntPtr OpenAway()
        {
            IntPtr h = Flyout();
            if (h != IntPtr.Zero && !Visible(h)) Native.SetWindowPos(h, IntPtr.Zero, Away, Away, 0, 0, MoveFlags);
            if (!Visible(h))
            {
                var chevron = FindChevron();
                if (chevron == null) { Log.Write("Icônes cachées : bouton introuvable dans la barre des tâches"); return IntPtr.Zero; }
                ((InvokePattern)chevron.GetCurrentPattern(InvokePattern.Pattern)).Invoke();
            }
            // Windows le place dans le coin de la barre : on l'écarte aussitôt, et on insiste pendant son animation.
            var until = DateTime.UtcNow.AddMilliseconds(1200);
            bool seen = false;
            DateTime seenAt = DateTime.MinValue;
            while (DateTime.UtcNow < until)
            {
                h = Flyout();
                Native.RECT r;
                if (Visible(h) && Native.GetWindowRect(h, out r))
                {
                    if (r.left != Away || r.top != Away) Native.SetWindowPos(h, IntPtr.Zero, Away, Away, 0, 0, MoveFlags);
                    if (!seen) { seen = true; seenAt = DateTime.UtcNow; }
                    else if ((DateTime.UtcNow - seenAt).TotalMilliseconds > 90) return h;
                }
                Thread.Sleep(seen ? 10 : 3);
            }
            return seen ? h : IntPtr.Zero;
        }

        static void CloseFlyout(IntPtr h)
        {
            try
            {
                if (!Visible(h)) return;
                var chevron = FindChevron();
                if (chevron != null) ((InvokePattern)chevron.GetCurrentPattern(InvokePattern.Pattern)).Invoke();
                // On attend qu'il soit vraiment refermé : sinon il reprend le focus au panneau de Galet qui s'ouvre.
                for (int i = 0; i < 40 && Visible(h); i++) Thread.Sleep(15);
                Thread.Sleep(40);
            }
            catch { }
        }

        static List<AutomationElement> Buttons(IntPtr flyout)
        {
            var list = new List<AutomationElement>();
            var root = AutomationElement.FromHandle(flyout);
            foreach (AutomationElement b in root.FindAll(TreeScope.Descendants, new PropertyCondition(AutomationElement.AutomationIdProperty, "NotifyItemIcon")))
                list.Add(b);
            return list;
        }

        /// <summary>Image du panneau une fois son animation d'ouverture terminée (deux prises identiques de suite).</summary>
        static System.Drawing.Bitmap Stable(IntPtr h, out Native.RECT wr)
        {
            System.Drawing.Bitmap last = null;
            long lastSum = -1;
            wr = new Native.RECT();
            for (int i = 0; i < 14; i++)
            {
                if (!Native.GetWindowRect(h, out wr)) break;
                int w = wr.right - wr.left, ht = wr.bottom - wr.top;
                if (w <= 0 || ht <= 0) break;
                var bmp = new System.Drawing.Bitmap(w, ht, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
                using (var g = System.Drawing.Graphics.FromImage(bmp))
                {
                    IntPtr dc = g.GetHdc();
                    PrintWindow(h, dc, 2 /*PW_RENDERFULLCONTENT*/);
                    g.ReleaseHdc(dc);
                }
                long sum = Checksum(bmp);
                if (last != null) last.Dispose();
                last = bmp;
                if (sum == lastSum && sum != 0) return last;
                lastSum = sum;
                Thread.Sleep(45);
            }
            return last;
        }

        static long Checksum(System.Drawing.Bitmap bmp)
        {
            var d = bmp.LockBits(new System.Drawing.Rectangle(0, 0, bmp.Width, bmp.Height), System.Drawing.Imaging.ImageLockMode.ReadOnly, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
            try
            {
                var px = new byte[d.Stride * d.Height];
                Marshal.Copy(d.Scan0, px, 0, px.Length);
                long s = 0;
                for (int i = 0; i < px.Length; i += 4) s += (px[i] + px[i + 1] * 3 + px[i + 2] * 7) * (1 + (i & 1023));
                return s;
            }
            finally { bmp.UnlockBits(d); }
        }

        /// <summary>Découpe l'icône d'un bouton. Si le fond du panneau Windows a la même teinte (claire / sombre) que
        /// celui de Galet, on le rend transparent ; sinon l'icône garde son fond et s'affichera dans une tuile.</summary>
        static TrayIcon Cut(System.Drawing.Bitmap shot, int bx, int by, int bw, int bh, bool darkPanel, double scale)
        {
            if (bw <= 8 || bh <= 8) return null;
            int m = Math.Max(2, (int)Math.Round(bw * 0.15));               // marge : l'icône (16 px) est au centre du bouton (40 px)
            int x0 = Math.Max(0, bx + m), y0 = Math.Max(0, by + m);
            int w = Math.Min(shot.Width - x0, bw - 2 * m), h = Math.Min(shot.Height - y0, bh - 2 * m);
            if (w <= 4 || h <= 4) return null;

            var d = shot.LockBits(new System.Drawing.Rectangle(x0, y0, w, h), System.Drawing.Imaging.ImageLockMode.ReadOnly, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
            var px = new byte[w * h * 4];
            try { for (int y = 0; y < h; y++) Marshal.Copy(IntPtr.Add(d.Scan0, y * d.Stride), px, y * w * 4, w * 4); }
            finally { shot.UnlockBits(d); }

            // Couleur de fond : coin du découpage (hors de l'icône).
            int bb = px[0], bg = px[1], brd = px[2];
            bool darkBg = (brd * 299 + bg * 587 + bb * 114) / 1000 < 128;
            bool tile = darkBg != darkPanel;
            for (int i = 0; i < px.Length; i += 4)
            {
                if (tile) { px[i + 3] = 255; continue; }
                int diff = Math.Max(Math.Abs(px[i] - bb), Math.Max(Math.Abs(px[i + 1] - bg), Math.Abs(px[i + 2] - brd)));
                double a = Math.Max(0.0, Math.Min(1.0, (diff - 12) / 26.0));   // zone morte : le grain du fond Windows reste invisible
                px[i] = (byte)(px[i] * a); px[i + 1] = (byte)(px[i + 1] * a); px[i + 2] = (byte)(px[i + 2] * a); px[i + 3] = (byte)(255 * a);
            }
            var bs = BitmapSource.Create(w, h, 96, 96, PixelFormats.Pbgra32, null, px, w * 4);
            bs.Freeze();
            return new TrayIcon { Image = bs, Size = w / Math.Max(1.0, scale), Tile = tile };
        }

        // ------------------------------------------------------------------ Actions

        /// <summary>Clic gauche sur la vraie icône (ouvre l'appli, son panneau…). Fil d'arrière-plan.</summary>
        public static void Click(TrayIcon icon)
        {
            lock (gate)
            {
                try
                {
                    IntPtr h = OpenAway();
                    if (h == IntPtr.Zero) return;
                    var b = Find(h, icon);
                    if (b != null) ((InvokePattern)b.GetCurrentPattern(InvokePattern.Pattern)).Invoke();
                    Thread.Sleep(180);
                    CloseFlyout(h);
                }
                catch (Exception ex) { Log.Write("Icône cachée « " + icon.Name + " » : " + ex.Message); }
            }
        }

        /// <summary>Clic droit : le menu de l'icône. Windows n'offre pas d'autre moyen qu'un vrai clic sur la vraie icône :
        /// on rend son panneau invisible (mais toujours cliquable), on amène l'icône sous la souris, on clique, puis on
        /// renvoie le panneau hors de l'écran. Seul le menu de l'appli apparaît, à l'endroit du clic.</summary>
        public static void Menu(TrayIcon icon, int cursorX, int cursorY)
        {
            lock (gate)
            {
                IntPtr h = IntPtr.Zero;
                long ex = 0;
                bool hidden = false;
                try
                {
                    h = OpenAway();
                    if (h == IntPtr.Zero) return;
                    var b = Find(h, icon);
                    if (b == null) { CloseFlyout(h); return; }
                    Native.RECT wr;
                    Native.GetWindowRect(h, out wr);
                    var br = b.Current.BoundingRectangle;
                    int ox = (int)Math.Round(br.X + br.Width / 2 - wr.left), oy = (int)Math.Round(br.Y + br.Height / 2 - wr.top);
                    ex = Native.GetWindowLong(h, GWL_EXSTYLE);
                    Native.SetWindowLong(h, GWL_EXSTYLE, ex | WS_EX_LAYERED);
                    hidden = SetLayeredWindowAttributes(h, 0, 1, 2 /*LWA_ALPHA*/);
                    if (!hidden) { Native.SetWindowLong(h, GWL_EXSTYLE, ex); Log.Write("Menu de l'icône cachée : panneau Windows impossible à masquer"); }
                    Native.SetWindowPos(h, IntPtr.Zero, cursorX - ox, cursorY - oy, 0, 0, MoveFlags);
                    Thread.Sleep(120);
                    mouse_event(0x0008 /*RIGHTDOWN*/, 0, 0, 0, UIntPtr.Zero);
                    mouse_event(0x0010 /*RIGHTUP*/, 0, 0, 0, UIntPtr.Zero);
                    Thread.Sleep(260);                                    // le temps que l'appli ouvre son menu
                }
                catch (Exception ex2) { Log.Write("Menu de l'icône cachée « " + icon.Name + " » : " + ex2.Message); }
                finally
                {
                    if (hidden)
                    {
                        // Hors de l'écran d'abord, puis on lui rend son apparence normale (jamais visible entre les deux).
                        try { Native.SetWindowPos(h, IntPtr.Zero, Away, Away, 0, 0, MoveFlags); Native.SetWindowLong(h, GWL_EXSTYLE, ex); } catch { }
                    }
                }
            }
        }

        static AutomationElement Find(IntPtr flyout, TrayIcon icon)
        {
            var buttons = Buttons(flyout);
            if (icon.Index < buttons.Count && (buttons[icon.Index].Current.Name ?? "") == icon.Name) return buttons[icon.Index];
            foreach (var b in buttons) if ((b.Current.Name ?? "") == icon.Name) return b;   // l'ordre a changé entre-temps
            return icon.Index < buttons.Count ? buttons[icon.Index] : null;
        }

        /// <summary>Le bouton flèche, dans le contenu XAML de la barre des tâches (il reste accessible même masquée).</summary>
        static AutomationElement FindChevron()
        {
            IntPtr tray = FindWindow("Shell_TrayWnd", null);
            if (tray == IntPtr.Zero) return null;
            IntPtr bridge = IntPtr.Zero;
            EnumChildWindows(tray, (h, l) =>
            {
                var sb = new StringBuilder(256);
                GetClassName(h, sb, 256);
                if (sb.ToString() == "Windows.UI.Composition.DesktopWindowContentBridge") { bridge = h; return false; }
                return true;
            }, IntPtr.Zero);
            if (bridge == IntPtr.Zero) return null;
            var root = AutomationElement.FromHandle(bridge);
            var buttons = root.FindAll(TreeScope.Descendants, new PropertyCondition(AutomationElement.ClassNameProperty, "SystemTray.NormalButton"));
            // Premier bouton « SystemTrayIcon » de la zone : la flèche (les icônes visibles sont des « NotifyItemIcon »).
            foreach (AutomationElement b in buttons)
            {
                string name = b.Current.Name ?? "";
                if (b.Current.AutomationId == "SystemTrayIcon" &&
                    (name.IndexOf("cach", StringComparison.OrdinalIgnoreCase) >= 0 || name.IndexOf("masqu", StringComparison.OrdinalIgnoreCase) >= 0 ||
                     name.IndexOf("hidden", StringComparison.OrdinalIgnoreCase) >= 0))
                    return b;
            }
            foreach (AutomationElement b in buttons)
                if (b.Current.AutomationId == "SystemTrayIcon") return b;
            return null;
        }
    }
}
