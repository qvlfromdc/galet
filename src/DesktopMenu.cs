using System;
using System.Collections.Specialized;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Threading;

namespace Galet
{
    /// <summary>
    /// Menu du clic droit sur le bureau : celui de Galet (arrondi, translucide, tout au même niveau) à la place de
    /// celui de Windows, quand on clique dans le vide. Sur une icône, le menu de Windows s'ouvre comme d'habitude,
    /// et « Menu Windows d'origine » reste toujours accessible depuis le menu de Galet.
    /// </summary>
    static class DesktopMenu
    {
        delegate IntPtr HookProc(int code, IntPtr wParam, IntPtr lParam);
        [DllImport("user32.dll", SetLastError = true)] static extern IntPtr SetWindowsHookEx(int id, HookProc proc, IntPtr mod, uint thread);
        [DllImport("user32.dll")] static extern bool UnhookWindowsHookEx(IntPtr hook);
        [DllImport("user32.dll")] static extern IntPtr CallNextHookEx(IntPtr hook, int code, IntPtr wParam, IntPtr lParam);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] static extern IntPtr GetModuleHandle(string name);
        [DllImport("user32.dll")] static extern IntPtr WindowFromPoint(Native.POINT p);
        [DllImport("user32.dll")] static extern void mouse_event(uint flags, uint dx, uint dy, uint data, UIntPtr extra);
        [DllImport("shell32.dll")] static extern void SHChangeNotify(int eventId, uint flags, IntPtr item1, IntPtr item2);
        [DllImport("shell32.dll", CharSet = CharSet.Unicode)] static extern int SHFileOperation(ref SHFILEOPSTRUCT op);

        [StructLayout(LayoutKind.Sequential)]
        struct MSLLHOOKSTRUCT { public Native.POINT pt; public uint mouseData, flags, time; public UIntPtr extra; }
        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        struct SHFILEOPSTRUCT
        {
            public IntPtr hwnd; public uint wFunc; public string pFrom, pTo; public ushort fFlags;
            public bool fAnyOperationsAborted; public IntPtr hNameMappings; public string lpszProgressTitle;
        }

        const int WH_MOUSE_LL = 14, WM_RBUTTONDOWN = 0x204, WM_RBUTTONUP = 0x205;
        static readonly UIntPtr Replayed = new UIntPtr(0xC0D06);   // marque nos propres clics rejoués

        static HookProc proc;
        static IntPtr hook;
        static bool swallowUp;
        static Window helper;
        static Dispatcher ui, hookLoop;
        static ContextMenu openMenu;
        static Native.RECT menuRect;
        static volatile bool menuOpen;

        public static void Start()
        {
            ui = Dispatcher.CurrentDispatcher;
            Apply();
        }

        public static void Stop()
        {
            if (hook != IntPtr.Zero) { UnhookWindowsHookEx(hook); hook = IntPtr.Zero; }
            if (hookLoop != null) { try { hookLoop.BeginInvokeShutdown(DispatcherPriority.Normal); } catch { } hookLoop = null; }
        }

        public static void Apply()
        {
            if (ui == null) return;
            bool on = Shell.Cfg != null && Shell.Cfg.DesktopMenu;
            if (on && hookLoop == null)
            {
                // Le crochet souris vit sur son propre fil : si le dock est occupé un instant, la souris ne ralentit pas.
                var ready = new System.Threading.ManualResetEvent(false);
                var t = new System.Threading.Thread(delegate ()
                {
                    hookLoop = Dispatcher.CurrentDispatcher;
                    proc = OnMouse;
                    using (var p = System.Diagnostics.Process.GetCurrentProcess())
                    using (var m = p.MainModule)
                        hook = SetWindowsHookEx(WH_MOUSE_LL, proc, GetModuleHandle(m.ModuleName), 0);
                    ready.Set();
                    if (hook == IntPtr.Zero) { Log.Write("Menu du bureau : surveillance de la souris impossible."); return; }
                    Dispatcher.Run();
                });
                t.IsBackground = true; t.Name = "Galet souris";
                t.SetApartmentState(System.Threading.ApartmentState.STA);
                t.Start();
                ready.WaitOne(2000);
            }
            else if (!on) Stop();
        }

        static IntPtr OnMouse(int code, IntPtr wParam, IntPtr lParam)
        {
            try
            {
                int msg = wParam.ToInt32();
                if (code >= 0 && menuOpen && (msg == 0x201 || msg == WM_RBUTTONDOWN || msg == 0x207))
                {
                    // Clic en dehors du menu ouvert : on le referme (il n'a pas toujours le focus pour le voir lui-même).
                    var c = (MSLLHOOKSTRUCT)Marshal.PtrToStructure(lParam, typeof(MSLLHOOKSTRUCT));
                    if (c.pt.x < menuRect.left || c.pt.x >= menuRect.right || c.pt.y < menuRect.top || c.pt.y >= menuRect.bottom)
                    {
                        menuOpen = false;
                        ui.BeginInvoke(new Action(delegate { try { if (openMenu != null) openMenu.IsOpen = false; } catch { } }));
                    }
                }
                if (code >= 0 && (msg == WM_RBUTTONDOWN || msg == WM_RBUTTONUP))
                {
                    var d = (MSLLHOOKSTRUCT)Marshal.PtrToStructure(lParam, typeof(MSLLHOOKSTRUCT));
                    if (d.extra != Replayed)
                    {
                        if (msg == WM_RBUTTONDOWN)
                        {
                            swallowUp = OnDesktop(d.pt);
                            if (swallowUp) return new IntPtr(1);
                        }
                        else if (swallowUp)
                        {
                            swallowUp = false;
                            var pt = d.pt;
                            ui.BeginInvoke(new Action(delegate { Decide(pt); }));
                            return new IntPtr(1);
                        }
                    }
                }
            }
            catch { }
            return CallNextHookEx(hook, code, wParam, lParam);
        }

        /// <summary>Le point est-il sur la liste d'icônes du bureau ? (test rapide : il tourne à chaque clic droit)</summary>
        static bool OnDesktop(Native.POINT p)
        {
            IntPtr w = WindowFromPoint(p);
            if (w == IntPtr.Zero) return false;
            var cls = new StringBuilder(64);
            Native.GetClassName(w, cls, cls.Capacity);
            if (cls.ToString() != "SysListView32") return false;
            IntPtr parent = Native.GetParent(w);
            cls.Clear();
            Native.GetClassName(parent, cls, cls.Capacity);
            if (cls.ToString() != "SHELLDLL_DefView") return false;
            cls.Clear();
            Native.GetClassName(Native.GetParent(parent), cls, cls.Capacity);
            string top = cls.ToString();
            return top == "Progman" || top == "WorkerW";
        }

        /// <summary>Dans le vide : notre menu. Sur une icône : on rejoue le clic pour que Windows ouvre le sien.</summary>
        static void Decide(Native.POINT pt)
        {
            bool onIcon = false;
            try
            {
                var el = AutomationElement.FromPoint(new Point(pt.x, pt.y));
                for (int i = 0; el != null && i < 3; i++)
                {
                    if (el.Current.ControlType == ControlType.ListItem) { onIcon = true; break; }
                    if (el.Current.ControlType == ControlType.List) break;
                    el = TreeWalker.ControlViewWalker.GetParent(el);
                }
            }
            catch { onIcon = true; } // dans le doute, le menu de Windows
            if (onIcon) Replay(); else Show();
        }

        static void Replay()
        {
            mouse_event(0x0008 /*RIGHTDOWN*/, 0, 0, 0, Replayed);
            mouse_event(0x0010 /*RIGHTUP*/, 0, 0, 0, Replayed);
        }

        static void Show()
        {
            try
            {
                if (helper == null)
                {
                    helper = new Window
                    {
                        WindowStyle = WindowStyle.None, AllowsTransparency = true, Background = System.Windows.Media.Brushes.Transparent, ShowInTaskbar = false,
                        Width = 1, Height = 1, Left = -30000, Top = -30000, Title = "Galet — menu du bureau"
                    };
                    helper.SourceInitialized += delegate
                    {
                        var h = new WindowInteropHelper(helper).Handle;
                        Native.SetWindowLong(h, -20, Native.GetWindowLong(h, -20) | 0x80 /*TOOLWINDOW*/);
                    };
                }
                helper.Show();
                // Premier plan (pour Échap et les flèches) : on s'attache un instant au fil de la fenêtre active.
                IntPtr hh = new WindowInteropHelper(helper).Handle, fg = Native.GetForegroundWindow();
                uint fpid, mine = Native.GetCurrentThreadId(), other = fg == IntPtr.Zero ? 0 : Native.GetWindowThreadProcessId(fg, out fpid);
                if (other != 0 && other != mine) Native.AttachThreadInput(mine, other, true);
                Native.SetForegroundWindow(hh);
                if (other != 0 && other != mine) Native.AttachThreadInput(mine, other, false);

                string desk = Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
                var menu = new ContextMenu { Placement = System.Windows.Controls.Primitives.PlacementMode.MousePoint, PlacementTarget = null };
                menu.Items.Add(Item("Nouveau dossier", delegate { NewFolder(desk); }));
                menu.Items.Add(Item("Nouveau dossier Galet (ouvre en grille)", delegate { Shell.NewDesktopFolder(); }));
                menu.Items.Add(Item("Nouveau document texte", delegate { NewText(desk); }));
                StringCollection files = null;
                try { if (Clipboard.ContainsFileDropList()) files = Clipboard.GetFileDropList(); } catch { }
                var paste = Item(files != null && files.Count > 1 ? "Coller " + files.Count + " éléments" : "Coller", delegate { Paste(files, desk); });
                paste.IsEnabled = files != null && files.Count > 0;
                menu.Items.Add(paste);
                menu.Items.Add(Sep());
                menu.Items.Add(Item("Actualiser", delegate { SHChangeNotify(0x08000000 /*ASSOCCHANGED*/, 0, IntPtr.Zero, IntPtr.Zero); }));
                menu.Items.Add(Item("Afficher ou masquer les icônes", delegate { ToggleIcons(); }));
                menu.Items.Add(Item("Ouvrir le Terminal ici", delegate { Terminal(desk); }));
                menu.Items.Add(Item("Ouvrir le bureau dans l'Explorateur", delegate { Run("explorer.exe", "\"" + desk + "\""); }));
                menu.Items.Add(Sep());
                menu.Items.Add(Item("Personnaliser Windows", delegate { Run("ms-settings:personalization", null); }));
                menu.Items.Add(Item("Affichage (résolution, écrans)", delegate { Run("ms-settings:display", null); }));
                menu.Items.Add(Item("Réglages de Galet…", delegate { Shell.OpenSettings(); }));
                menu.Items.Add(Sep());
                menu.Items.Add(Item("Menu Windows d'origine", delegate
                {
                    // Le menu doit d'abord se refermer, sinon le clic rejoué tombe sur lui.
                    var t = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(160) };
                    t.Tick += delegate { t.Stop(); Replay(); };
                    t.Start();
                }));
                menu.Closed += delegate { menuOpen = false; openMenu = null; try { helper.Hide(); } catch { } };
                menu.Opened += delegate
                {
                    try
                    {
                        var src = PresentationSource.FromVisual(menu) as HwndSource;
                        if (src != null && Native.GetWindowRect(src.Handle, out menuRect)) menuOpen = true;
                    }
                    catch { }
                };
                openMenu = menu;
                menu.IsOpen = true;
                UiSound.Play("open");
            }
            catch (Exception ex) { Log.Write("Menu du bureau : " + ex.Message); }
        }

        static MenuItem Item(string header, Action act)
        {
            var m = new MenuItem { Header = header };
            m.Click += delegate { try { act(); } catch (Exception ex) { Log.Write("Menu du bureau, « " + header + " » : " + ex.Message); } };
            return m;
        }

        static Separator Sep()
        {
            var s = new Separator();
            try { var st = Application.Current.Resources["GaletSep"] as Style; if (st != null) s.Style = st; } catch { }
            return s;
        }

        // ------------------------------------------------------------------ Actions

        static string Free(string dir, string name, string ext)
        {
            string p = Path.Combine(dir, name + ext);
            for (int i = 2; File.Exists(p) || Directory.Exists(p); i++) p = Path.Combine(dir, name + " (" + i + ")" + ext);
            return p;
        }

        static void NewFolder(string desk) { Create(Free(desk, "Nouveau dossier", ""), p => Directory.CreateDirectory(p)); }
        static void NewText(string desk) { Create(Free(desk, "Nouveau document texte", ".txt"), p => File.WriteAllText(p, "")); }

        [DllImport("shell32.dll", CharSet = CharSet.Unicode)] static extern IntPtr ILCreateFromPath(string path);
        [DllImport("shell32.dll")] static extern void ILFree(IntPtr pidl);
        [DllImport("shell32.dll")] static extern int SHOpenFolderAndSelectItems(IntPtr folder, uint count, IntPtr[] items, uint flags);
        [DllImport("shell32.dll", CharSet = CharSet.Unicode)] static extern void SHChangeNotify(int eventId, uint flags, string item1, IntPtr item2);

        /// <summary>Crée l'élément, le montre sur le bureau et ouvre la saisie de son nom, comme le fait Windows.</summary>
        static void Create(string path, Action<string> make)
        {
            try { make(path); }
            catch (Exception ex)
            {
                Log.Write("Création sur le bureau : " + ex.Message);
                bool blocked = ex is UnauthorizedAccessException || ex is FileNotFoundException; // réponses de Windows quand l'accès contrôlé aux dossiers bloque une appli
                MessageBox.Show(blocked
                    ? "Windows empêche Galet d'écrire sur ton bureau.\n\nOuvre Sécurité Windows, Protection contre les virus et menaces, Protection contre les ransomware, puis autorise GaletDock.exe."
                    : "La création a échoué :\n" + ex.Message, "Galet", MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }
            SHChangeNotify(Directory.Exists(path) ? 0x8 /*MKDIR*/ : 0x2 /*CREATE*/, 0x1005 /*PATHW | FLUSH*/, path, IntPtr.Zero);
            if (IconsHidden) ToggleIcons(); // icônes du bureau masquées : le nouvel élément serait invisible
            var t = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(250) };
            t.Tick += delegate
            {
                t.Stop();
                IntPtr pidl = ILCreateFromPath(path);
                if (pidl == IntPtr.Zero) return;
                try { SHOpenFolderAndSelectItems(pidl, 0, null, 0x3 /*EDIT | OPENDESKTOP*/); }
                finally { ILFree(pidl); }
            };
            t.Start();
        }

        static IntPtr DesktopView()
        {
            IntPtr view = Native.FindWindowEx(Native.FindWindow("Progman", null), IntPtr.Zero, "SHELLDLL_DefView", null);
            if (view == IntPtr.Zero)
                Native.EnumWindows(delegate (IntPtr h, IntPtr l)
                {
                    IntPtr v = Native.FindWindowEx(h, IntPtr.Zero, "SHELLDLL_DefView", null);
                    if (v != IntPtr.Zero) { view = v; return false; }
                    return true;
                }, IntPtr.Zero);
            return view;
        }

        [DllImport("user32.dll")] static extern bool IsWindowVisible(IntPtr h);
        static bool IconsHidden
        {
            get
            {
                IntPtr view = DesktopView(), list = view == IntPtr.Zero ? IntPtr.Zero : Native.FindWindowEx(view, IntPtr.Zero, "SysListView32", null);
                return list != IntPtr.Zero && !IsWindowVisible(list);
            }
        }

        /// <summary>Copie les fichiers du presse-papiers sur le bureau, avec la fenêtre de copie habituelle de Windows.</summary>
        static void Paste(StringCollection files, string desk)
        {
            if (files == null || files.Count == 0) return;
            var from = new StringBuilder();
            foreach (string f in files) from.Append(f).Append('\0');
            from.Append('\0');
            var op = new SHFILEOPSTRUCT
            {
                wFunc = 2 /*FO_COPY*/, pFrom = from.ToString(), pTo = desk + "\0\0",
                fFlags = 0x0040 /*ALLOWUNDO*/ | 0x0008 /*RENAMEONCOLLISION*/
            };
            SHFileOperation(ref op);
        }

        static void ToggleIcons()
        {
            IntPtr view = DesktopView();
            if (view != IntPtr.Zero) Native.PostMessage(view, 0x0111 /*WM_COMMAND*/, new IntPtr(0x7402), IntPtr.Zero);
        }

        static void Terminal(string dir)
        {
            try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("wt.exe", "-d \"" + dir + "\"") { UseShellExecute = true }); }
            catch { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("powershell.exe") { UseShellExecute = true, WorkingDirectory = dir }); }
        }

        static void Run(string file, string args)
        {
            var psi = new System.Diagnostics.ProcessStartInfo(file) { UseShellExecute = true };
            if (args != null) psi.Arguments = args;
            System.Diagnostics.Process.Start(psi);
        }
    }
}
