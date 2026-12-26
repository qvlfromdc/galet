using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;

namespace Galet
{
    /// <summary>Un fichier ou un dossier de la corbeille : son contenu ($R…) et sa fiche ($I…), écrits côte à côte par Windows.</summary>
    class TrashItem
    {
        public string Info, Data, Original;
        public long Size;
        public DateTime Deleted;
        public ImageSource Icon;
        public string Name { get { return Path.GetFileName(Original.TrimEnd('\\')); } }
    }

    /// <summary>Lecture de la corbeille et remise en place d'un élément, sans ouvrir l'Explorateur.</summary>
    static class TrashFiles
    {
        internal static string TestDir; // essais automatiques : un faux dossier de corbeille
        [DllImport("shell32.dll", CharSet = CharSet.Unicode)] static extern void SHChangeNotify(int eventId, uint flags, string item1, IntPtr item2);

        static IEnumerable<string> Folders()
        {
            if (TestDir != null) { yield return TestDir; yield break; }
            string sid = System.Security.Principal.WindowsIdentity.GetCurrent().User.Value;
            foreach (var d in DriveInfo.GetDrives())
            {
                string p = null;
                try { if (d.DriveType == DriveType.Fixed && d.IsReady) p = Path.Combine(d.RootDirectory.FullName, "$Recycle.Bin", sid); } catch { }
                if (p != null && Directory.Exists(p)) yield return p;
            }
        }

        /// <summary>Les derniers éléments supprimés, le plus récent d'abord. À appeler hors du fil d'affichage.</summary>
        public static List<TrashItem> Latest(int count)
        {
            var found = new List<TrashItem>();
            foreach (var dir in Folders())
                try
                {
                    int kept = 0;
                    foreach (var f in new DirectoryInfo(dir).GetFiles("$I*").OrderByDescending(x => x.LastWriteTimeUtc))
                    {
                        var it = Parse(f.FullName);
                        if (it == null) continue;
                        found.Add(it);
                        if (++kept >= count) break;
                    }
                }
                catch (Exception ex) { Log.Write("Lecture de la corbeille : " + ex.Message); }
            return found.OrderByDescending(x => x.Deleted).Take(count).ToList();
        }

        /// <summary>Fiche $I : version, taille, date, puis le chemin d'origine. Null si elle est abîmée ou si le fichier n'est plus là.</summary>
        static TrashItem Parse(string info)
        {
            try
            {
                var b = File.ReadAllBytes(info);
                if (b.Length < 28) return null;
                long version = BitConverter.ToInt64(b, 0);
                int start = version == 2 ? 28 : 24;
                int bytes = version == 2 ? BitConverter.ToInt32(b, 24) * 2 : b.Length - 24;
                if (version != 1 && version != 2 || bytes <= 0 || start + bytes > b.Length) return null;
                string path = Encoding.Unicode.GetString(b, start, bytes);
                int end = path.IndexOf('\0');
                if (end >= 0) path = path.Substring(0, end);
                string data = Path.Combine(Path.GetDirectoryName(info), "$R" + Path.GetFileName(info).Substring(2));
                if (path.Length < 4 || !Path.IsPathRooted(path) || !File.Exists(data) && !Directory.Exists(data)) return null;
                return new TrashItem { Info = info, Data = data, Original = path, Size = BitConverter.ToInt64(b, 8), Deleted = DateTime.FromFileTimeUtc(BitConverter.ToInt64(b, 16)).ToLocalTime() };
            }
            catch { return null; }
        }

        /// <summary>Remet l'élément à sa place d'origine, sans jamais rien écraser. Rend son nouveau chemin, ou null.</summary>
        public static string PutBack(TrashItem it)
        {
            try
            {
                string dir = Path.GetDirectoryName(it.Original.TrimEnd('\\')), target = Path.Combine(dir, it.Name);
                bool folder = Directory.Exists(it.Data);
                Directory.CreateDirectory(dir);
                string stem = folder ? it.Name : Path.GetFileNameWithoutExtension(it.Name), ext = folder ? "" : Path.GetExtension(it.Name);
                for (int n = 2; File.Exists(target) || Directory.Exists(target); n++) target = Path.Combine(dir, stem + " (" + n + ")" + ext);
                if (folder) Directory.Move(it.Data, target); else File.Move(it.Data, target);
                try { File.Delete(it.Info); } catch (Exception ex) { Log.Write("Fiche de la corbeille : " + ex.Message); } // le fichier, lui, est revenu
                SHChangeNotify(0x1000 /*SHCNE_UPDATEDIR*/, 0x5 /*SHCNF_PATHW*/, dir, IntPtr.Zero);
                SHChangeNotify(0x1000, 0x5, Path.GetDirectoryName(it.Info), IntPtr.Zero);
                return target;
            }
            catch (Exception ex) { Log.Write("Remettre un élément de la corbeille : " + ex.Message); return null; }
        }
    }

    /// <summary>Ce que montre la corbeille quand la souris passe dessus.</summary>
    class TrashPanel
    {
        public const int Rows = 5;
        public readonly FrameworkElement Root;
        public Action<TrashItem> PutBack = delegate { };
        public Action All = delegate { }, Empty = delegate { };
        readonly Palette P;

        Brush Ink(double a) { return new SolidColorBrush(Color.FromArgb((byte)Math.Round(a * 255), P.Ink.R, P.Ink.G, P.Ink.B)); }

        public TrashPanel(Palette palette, List<TrashItem> items, long total)
        {
            P = palette;
            var body = new StackPanel { Width = 320 };
            var head = new DockPanel { Margin = new Thickness(8, 4, 8, 8) };
            var n = new TextBlock { Text = total > 1 ? total + " éléments" : total == 1 ? "1 élément" : "", FontSize = 12, Foreground = Ink(.55), VerticalAlignment = VerticalAlignment.Center };
            DockPanel.SetDock(n, System.Windows.Controls.Dock.Right);
            head.Children.Add(n);
            head.Children.Add(new TextBlock { Text = "Corbeille", FontSize = 17, FontWeight = FontWeights.SemiBold, Foreground = Ink(1) });
            body.Children.Add(head);
            foreach (var it in items) body.Children.Add(Row(it));
            if (items.Count == 0)
                body.Children.Add(new TextBlock { Text = total > 0 ? "Ouvre la corbeille pour voir son contenu." : "La corbeille est vide.", FontSize = 13, Foreground = Ink(.55), HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 14, 0, 18) });
            if (items.Count > 0 || total > 0)
            {
                var foot = new Grid { Margin = new Thickness(4, 8, 4, 2) };
                foot.ColumnDefinitions.Add(new ColumnDefinition());
                foot.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(8) });
                foot.ColumnDefinitions.Add(new ColumnDefinition());
                var all = Pill("Tout voir", 32, delegate { All(); });
                var empty = Pill("Vider…", 32, delegate { Empty(); });
                Grid.SetColumn(empty, 2);
                foot.Children.Add(all);
                foot.Children.Add(empty);
                body.Children.Add(foot);
            }
            Root = body;
        }

        Border Pill(string text, double height, Action click)
        {
            Brush idle = Ink(.09), hot = Ink(.18);
            var b = new Border
            {
                Height = height, CornerRadius = new CornerRadius(height / 2), Padding = new Thickness(12, 0, 12, 0), Background = idle, Cursor = Cursors.Hand,
                Child = new TextBlock { Text = text, FontSize = 12.5, FontWeight = FontWeights.Medium, Foreground = Ink(1), HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center }
            };
            b.MouseEnter += delegate { b.Background = hot; };
            b.MouseLeave += delegate { b.Background = idle; };
            b.MouseLeftButtonUp += delegate (object o, MouseButtonEventArgs e) { e.Handled = true; click(); };
            return b;
        }

        FrameworkElement Row(TrashItem it)
        {
            var row = new DockPanel { LastChildFill = true };
            var icon = new Image { Width = 34, Height = 34, Source = it.Icon, Stretch = Stretch.Uniform, Margin = new Thickness(0, 0, 10, 0) };
            RenderOptions.SetBitmapScalingMode(icon, BitmapScalingMode.HighQuality);
            row.Children.Add(icon);
            bool sent = false;
            var back = Pill("Remettre", 28, delegate { if (sent) return; sent = true; row.Opacity = .4; PutBack(it); });
            back.VerticalAlignment = VerticalAlignment.Center;
            back.Margin = new Thickness(10, 0, 0, 0);
            DockPanel.SetDock(back, System.Windows.Controls.Dock.Right);
            row.Children.Add(back);
            var words = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            words.Children.Add(new TextBlock { Text = it.Name, FontSize = 13.5, Foreground = Ink(1), TextTrimming = TextTrimming.CharacterEllipsis });
            words.Children.Add(new TextBlock { Text = Ago(it.Deleted, DateTime.Now) + "  ·  " + Where(it.Original), FontSize = 11.5, Foreground = Ink(.55), TextTrimming = TextTrimming.CharacterEllipsis });
            row.Children.Add(words);
            var frame = new Border { Padding = new Thickness(8, 6, 8, 6), CornerRadius = new CornerRadius(12), Background = Brushes.Transparent, Child = row };
            var hover = Ink(.07);
            frame.MouseEnter += delegate { frame.Background = hover; };
            frame.MouseLeave += delegate { frame.Background = Brushes.Transparent; };
            return frame;
        }

        internal static string Ago(DateTime t, DateTime now)
        {
            double min = (now - t).TotalMinutes;
            int days = (now.Date - t.Date).Days;
            return min < 1 ? "à l'instant" : min < 60 ? "il y a " + (int)min + " min" : days <= 0 ? "il y a " + (int)(min / 60) + " h" : days == 1 ? "hier" : days < 7 ? "il y a " + days + " jours" : t.ToString("dd/MM/yyyy");
        }

        /// <summary>Le dossier d'origine, avec le nom que l'Explorateur lui donne.</summary>
        static string Where(string original)
        {
            string dir = Path.GetDirectoryName(original.TrimEnd('\\')) ?? "";
            Func<Environment.SpecialFolder, bool> at = f => string.Equals(dir, Environment.GetFolderPath(f), StringComparison.OrdinalIgnoreCase);
            if (at(Environment.SpecialFolder.DesktopDirectory)) return "Bureau";
            if (at(Environment.SpecialFolder.MyDocuments)) return "Documents";
            if (at(Environment.SpecialFolder.MyPictures)) return "Images";
            if (at(Environment.SpecialFolder.MyVideos)) return "Vidéos";
            if (at(Environment.SpecialFolder.MyMusic)) return "Musique";
            if (string.Equals(dir, Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads"), StringComparison.OrdinalIgnoreCase)) return "Téléchargements";
            string name = Path.GetFileName(dir);
            return string.IsNullOrEmpty(name) ? dir : name;
        }
    }

    partial class Dock
    {
        const string TrashKey = "trash";
        int trashTicket;
        long trashShown = -1;

        /// <summary>La souris s'arrête sur la corbeille : ses derniers éléments, lus en arrière-plan puis montrés au-dessus.</summary>
        void OpenTrash()
        {
            previewKey = TrashKey;
            previewList = new List<IntPtr>();
            previewLeft = previewPlaced = DateTime.UtcNow;
            int ticket = ++trashTicket;
            var ui = Dispatcher.CurrentDispatcher;
            var t = new Thread(delegate ()
            {
                var list = TrashFiles.Latest(TrashPanel.Rows);
                foreach (var i in list) i.Icon = StartApps.ShellImage(i.Data, 96, 0 /*miniature, sinon icône*/);
                long total = TrashFiles.TestDir != null ? list.Count : RecycleBin.Count();
                ui.BeginInvoke(new Action(delegate
                {
                    if (ticket != trashTicket || previewKey != TrashKey) return; // la souris est déjà repartie
                    try { ShowTrash(list, total); } catch (Exception ex) { Log.Write("Corbeille au survol : " + ex.Message); ClosePreview(); }
                }));
            }) { IsBackground = true };
            t.SetApartmentState(ApartmentState.STA);
            t.Start();
        }

        void ShowTrash(List<TrashItem> list, long total)
        {
            var it = items.FirstOrDefault(i => i.Kind == ItemKind.Trash);
            int x, bottom;
            if (it == null || !PreviewSpot(it, out x, out bottom)) { ClosePreview(); return; }
            trashShown = trashCount = total;
            if (total >= 0 && total > 0 != trashFull) { trashFull = total > 0; SetTrashIcon(); }
            var panel = new TrashPanel(P, list, total)
            {
                All = delegate { BlockPreview(); RecycleBin.Open(); },
                Empty = delegate { BlockPreview(); RecycleBin.Empty(); trashChecked = DateTime.MinValue; },
                PutBack = delegate (TrashItem f)
                {
                    var ui = Dispatcher.CurrentDispatcher;
                    ThreadPool.QueueUserWorkItem(delegate
                    {
                        TrashFiles.PutBack(f);
                        ui.BeginInvoke(new Action(delegate { trashChecked = DateTime.MinValue; if (previewKey == TrashKey) OpenTrash(); }));
                    });
                }
            };
            previewLeft = DateTime.UtcNow;
            MakePreview();
            preview.ShowContent(panel.Root, P, targetMonitor, x, bottom);
            StartAnimating();
        }
    }
}
