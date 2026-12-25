using System;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Media.Imaging;
using Microsoft.Win32;

namespace Galet
{
    /// <summary>
    /// La Corbeille de Windows : son contenu, son icône (vide ou pleine), et son icône sur le bureau, que Galet
    /// masque tant que la corbeille est dans le dock et remet en place dès qu'on la retire du dock ou qu'il s'arrête.
    /// </summary>
    static class RecycleBin
    {
        const string Clsid = "{645FF040-5081-101B-9F08-00AA002F954E}";
        const string HideKey = @"Software\Microsoft\Windows\CurrentVersion\Explorer\HideDesktopIcons\";

        [StructLayout(LayoutKind.Sequential, Pack = 4)] struct SHQUERYRBINFO { public int cbSize; public long i64Size; public long i64NumItems; }
        [DllImport("shell32.dll", CharSet = CharSet.Unicode)] static extern int SHQueryRecycleBin(string root, ref SHQUERYRBINFO info);
        [DllImport("shell32.dll", CharSet = CharSet.Unicode)] static extern int SHEmptyRecycleBin(IntPtr hwnd, string root, uint flags);
        [DllImport("shell32.dll")] static extern void SHChangeNotify(int eventId, uint flags, IntPtr item1, IntPtr item2);
        [DllImport("user32.dll")] static extern bool PostMessage(IntPtr h, uint msg, IntPtr w, IntPtr l);

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        struct SHSTOCKICONINFO
        {
            public uint cbSize; public IntPtr hIcon; public int iSysImageIndex; public int iIcon;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)] public string szPath;
        }
        [DllImport("shell32.dll")] static extern int SHGetStockIconInfo(int id, uint flags, ref SHSTOCKICONINFO info);

        /// <summary>Nombre d'éléments dans la corbeille (tous disques), ou -1 si Windows ne répond pas.</summary>
        public static long Count()
        {
            try
            {
                var info = new SHQUERYRBINFO { cbSize = Marshal.SizeOf(typeof(SHQUERYRBINFO)) };
                return SHQueryRecycleBin(null, ref info) == 0 ? info.i64NumItems : -1;
            }
            catch { return -1; }
        }

        public static void Open()
        {
            try { Process.Start(new ProcessStartInfo("explorer.exe", "shell:RecycleBinFolder") { UseShellExecute = true }); }
            catch (Exception ex) { Log.Write("Corbeille : " + ex.Message); }
        }

        /// <summary>Vide la corbeille. Windows affiche lui-même sa demande de confirmation.</summary>
        public static void Empty()
        {
            new Thread(delegate ()
            {
                try { if (SHEmptyRecycleBin(IntPtr.Zero, null, 0) == 0) UiSound.Play("trash"); } // seulement si elle a vraiment été vidée
                catch (Exception ex) { Log.Write("Vider la corbeille : " + ex.Message); }
            }) { IsBackground = true }.Start();
        }

        /// <summary>Icône Windows de la corbeille, vide ou pleine, en grande taille.</summary>
        public static ImageSource Icon(bool full)
        {
            try
            {
                var info = new SHSTOCKICONINFO { cbSize = (uint)Marshal.SizeOf(typeof(SHSTOCKICONINFO)) };
                if (SHGetStockIconInfo(full ? 32 : 31, 0x4000 /*SHGSI_SYSICONINDEX*/, ref info) != 0) return null;
                Guid iid = new Guid("46EB5926-582E-4017-9FDF-E8998DAA0950");
                Native.IImageList list;
                if (Native.SHGetImageList(4 /*SHIL_JUMBO*/, ref iid, out list) != 0 || list == null) return null;
                IntPtr h = IntPtr.Zero;
                list.GetIcon(info.iSysImageIndex, 1, ref h);
                if (h == IntPtr.Zero) return null;
                try
                {
                    var bs = Imaging.CreateBitmapSourceFromHIcon(h, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
                    bs.Freeze();
                    return bs;
                }
                finally { Native.DestroyIcon(h); }
            }
            catch (Exception ex) { Log.Write("Icône de la corbeille : " + ex.Message); return null; }
        }

        // ------------------------------------------------------------------ Icône du bureau

        static bool HiddenOnDesktop
        {
            get
            {
                using (var k = Registry.CurrentUser.OpenSubKey(HideKey + "NewStartPanel"))
                    return k != null && Convert.ToInt32(k.GetValue(Clsid, 0)) == 1;
            }
        }

        static void SetHidden(bool hidden)
        {
            foreach (var sub in new[] { "NewStartPanel", "ClassicStartMenu" })
                using (var k = Registry.CurrentUser.CreateSubKey(HideKey + sub))
                    k.SetValue(Clsid, hidden ? 1 : 0, RegistryValueKind.DWord);
            // Le bureau relit ses icônes : notification générale, puis l'équivalent de F5 sur le bureau.
            SHChangeNotify(0x08000000 /*SHCNE_ASSOCCHANGED*/, 0x1000 /*SHCNF_FLUSH*/, IntPtr.Zero, IntPtr.Zero);
            IntPtr view = IntPtr.Zero;
            Native.EnumWindows(delegate (IntPtr h, IntPtr l)
            {
                IntPtr v = Native.FindWindowEx(h, IntPtr.Zero, "SHELLDLL_DefView", null);
                if (v != IntPtr.Zero) view = v;
                return true;
            }, IntPtr.Zero);
            if (view != IntPtr.Zero) PostMessage(view, 0x0111 /*WM_COMMAND*/, new IntPtr(0x7103) /*Actualiser*/, IntPtr.Zero);
        }

        /// <summary>
        /// Accorde le bureau au réglage : corbeille dans le dock → masquée sur le bureau ; sinon remise.
        /// Galet ne remet que ce qu'il a masqué lui-même (si tu l'avais déjà cachée avant, elle le reste).
        /// </summary>
        public static void Apply(GaletConfig cfg)
        {
            try
            {
                if (cfg.DockTrash)
                {
                    if (HiddenOnDesktop) return;
                    SetHidden(true);
                    if (!cfg.TrashHiddenByGalet) { cfg.TrashHiddenByGalet = true; cfg.Save(); }
                    Log.Write("Corbeille masquée sur le bureau (elle est dans le dock).");
                }
                else Restore(cfg, true);
            }
            catch (Exception ex) { Log.Write("Corbeille du bureau : " + ex.Message); }
        }

        /// <summary>Remet la corbeille sur le bureau. « forget » : le réglage a changé, on oublie l'avoir masquée.</summary>
        public static void Restore(GaletConfig cfg, bool forget)
        {
            try
            {
                if (!cfg.TrashHiddenByGalet) return;
                if (HiddenOnDesktop) { SetHidden(false); Log.Write("Corbeille remise sur le bureau."); }
                if (forget) { cfg.TrashHiddenByGalet = false; cfg.Save(); }
            }
            catch (Exception ex) { Log.Write("Corbeille du bureau : " + ex.Message); }
        }
    }

    partial class Dock
    {
        Image trashImage;
        static readonly ImageSource[] trashIcons = new ImageSource[2]; // vide, pleine : lues une fois
        bool trashFull, trashChecking;
        DateTime trashChecked = DateTime.MinValue;
        long trashCount = -1;

        FrameworkElement MakeTrash()
        {
            var g = new Grid { Width = Slot, Height = Slot, Background = Brushes.Transparent, ToolTip = "Corbeille" };
            trashImage = new Image
            {
                Width = IconSize, Height = IconSize, Stretch = Stretch.Uniform,
                HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
                Effect = new DropShadowEffect { BlurRadius = 10, ShadowDepth = 2, Direction = 270, Opacity = P.Dark ? .45 : .22 }
            };
            RenderOptions.SetBitmapScalingMode(trashImage, BitmapScalingMode.HighQuality);
            g.Children.Add(trashImage);
            SetTrashIcon();
            trashChecked = DateTime.MinValue;
            return g;
        }

        void SetTrashIcon()
        {
            if (trashImage == null) return;
            var icon = trashIcons[trashFull ? 1 : 0] ?? (trashIcons[trashFull ? 1 : 0] = RecycleBin.Icon(trashFull));
            trashImage.Source = IconStyle.Apply(icon, IconStyle.Current, P.Accent);
        }

        /// <summary>Toutes les 4 secondes au plus : la corbeille est-elle vide ou pleine ? (question posée hors du fil d'affichage)</summary>
        void UpdateTrash()
        {
            if (trashImage == null || trashChecking || (DateTime.UtcNow - trashChecked).TotalSeconds < 4) return;
            trashChecking = true;
            trashChecked = DateTime.UtcNow;
            var ui = System.Windows.Threading.Dispatcher.CurrentDispatcher;
            ThreadPool.QueueUserWorkItem(delegate
            {
                long n = RecycleBin.Count();
                ui.BeginInvoke(new Action(delegate
                {
                    trashChecking = false;
                    trashCount = n;
                    bool full = n > 0;
                    if (full != trashFull) { trashFull = full; SetTrashIcon(); }
                }));
            });
        }

        void FillTrashMenu(ContextMenu menu)
        {
            string content = trashCount > 1 ? trashCount + " éléments" : trashCount == 1 ? "1 élément" : trashCount == 0 ? "vide" : "";
            menu.Items.Add(new MenuItem { Header = "Corbeille" + (content.Length > 0 ? " — " + content : ""), FontWeight = FontWeights.SemiBold, IsHitTestVisible = false });
            menu.Items.Add(MenuSep());
            menu.Items.Add(Item("Ouvrir", delegate { RecycleBin.Open(); }));
            var empty = Item("Vider la corbeille…", delegate { RecycleBin.Empty(); trashChecked = DateTime.MinValue; });
            empty.IsEnabled = trashCount != 0;
            menu.Items.Add(empty);
            menu.Items.Add(MenuSep());
            menu.Items.Add(Item("Remettre la corbeille sur le bureau", delegate { cfg.DockTrash = false; cfg.Save(); RecycleBin.Apply(cfg); Shell.ConfigChanged(); }));
        }
    }
}
