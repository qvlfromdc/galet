using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using Path = System.IO.Path;

namespace Galet
{
    /// <summary>
    /// Le contenu du dossier. Seules les cases visibles existent : un dossier de 10 000 fichiers
    /// s'ouvre et défile comme un petit. Chaque case se dessine elle-même (un seul élément).
    /// </summary>
    partial class ExploFenetre
    {
        class Cell { public ExploItem It; public Rect R; public int Kind; } // 0 carte de dossier, 1 vignette, 2 ligne
        class Head { public string Text, Note; public double Y; }

        const double L = 24, Rm = 20, Gap = 12;
        List<ExploItem> all = new List<ExploItem>(), shown = new List<ExploItem>();
        readonly HashSet<ExploItem> selected = new HashSet<ExploItem>();
        ExploItem focus, anchor, hot, dropOn;
        string message;
        List<Cell> cells = new List<Cell>();
        Dictionary<ExploItem, Cell> cellOf = new Dictionary<ExploItem, Cell>();
        List<Head> heads = new List<Head>();
        readonly Dictionary<ExploItem, Tile> visuals = new Dictionary<ExploItem, Tile>();
        readonly Dictionary<Head, FrameworkElement> headVisuals = new Dictionary<Head, FrameworkElement>();
        ScrollViewer scroll; Canvas canvas; Grid columns; TextBlock empty; Border marquee;
        double goal; bool jump, gliding; TimeSpan lastFrame;
        TextBox editing; ExploItem edited; bool dragging;
        internal int Drawn { get { return visuals.Count; } }

        FrameworkElement Vue()
        {
            visuals.Clear(); headVisuals.Clear(); editing = null; edited = null;
            canvas = new Canvas { Background = Brushes.Transparent, AllowDrop = true, ClipToBounds = false };
            scroll = new ScrollViewer { Content = canvas, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, Focusable = true, FocusVisualStyle = null };
            AutomationProperties.SetName(scroll, "Contenu du dossier");
            scroll.ScrollChanged += (s, e) =>
            {
                if (e.OriginalSource != scroll) return;
                if (!gliding) goal = scroll.VerticalOffset;
                if (e.ViewportHeightChange != 0 || e.VerticalChange != 0) Realise(false);
            };
            canvas.VerticalAlignment = VerticalAlignment.Top;
            scroll.SizeChanged += (s, e) => { if (e.WidthChanged) Relayout(); else { canvas.MinHeight = Math.Max(0, scroll.ActualHeight - 1); Realise(false); } };
            scroll.PreviewMouseWheel += (s, e) => { e.Handled = true; Glide(goal - e.Delta * 1.1); };
            scroll.PreviewMouseDown += delegate { StopGlide(); };
            canvas.MouseLeftButtonDown += Down; canvas.MouseMove += Moved; canvas.MouseLeftButtonUp += Released;
            canvas.MouseLeave += delegate { Hover(null); };
            canvas.LostMouseCapture += delegate { EndMarquee(); };
            canvas.MouseRightButtonDown += (s, e) =>
            {
                scroll.Focus();
                var c = CellAt(e.GetPosition(canvas));
                if (c == null) { if (selected.Count > 0) { selected.Clear(); focus = null; Repaint(); ShowPreview(); } }
                else if (!selected.Contains(c.It)) Select(c.It);
                e.Handled = true;
            };
            canvas.MouseRightButtonUp += (s, e) => { var c = CellAt(e.GetPosition(canvas)); MenuFor(c == null ? null : c.It).IsOpen = true; e.Handled = true; };
            canvas.DragOver += Over;
            canvas.DragLeave += delegate { SetDrop(null); };
            canvas.Drop += (s, e) =>
            {
                string t = Target(e); SetDrop(null); e.Handled = true;
                if (t != null) DropOn(e, t); else e.Effects = DragDropEffects.None;
            };
            return scroll;
        }

        // ---------------------------------------------------------------- en-têtes de la liste
        FrameworkElement Colonnes()
        {
            columns = new Grid { Margin = new Thickness(L, 0, Rm, 4), Height = 30, Visibility = Visibility.Collapsed };
            return columns;
        }

        void FillColumns(double w)
        {
            columns.Visibility = ListShown && here.Query == "" && shown.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
            columns.Children.Clear();
            if (columns.Visibility != Visibility.Visible) return;
            double dx = DateX(w), sx = SizeX(w);
            Action<string, ExploTri, double> add = (name, t, x) =>
            {
                bool on = tri == t;
                var p = H(T(name, 12, on ? Ink : Faint, on));
                if (on) p.Children.Add(Mg(G(desc ? 0xE70D : 0xE70E, 8, Ink), 6, 1, 0, 0));
                var b = Btn(Mg(p, 8, 0, 8, 0), Brushes.Transparent, Ctl, 8, "Trier par " + name.ToLowerInvariant(), delegate { SetSort(t); });
                b.HorizontalAlignment = HorizontalAlignment.Left; b.Height = 26; b.Margin = new Thickness(x - 8, 0, 0, 0);
                columns.Children.Add(b);
            };
            add("Nom", ExploTri.Nom, 58);
            if (w >= 420) add("Date", ExploTri.Date, dx);
            add("Taille", ExploTri.Taille, sx);
        }
        static double SizeX(double w) { return w - 90; }
        static double DateX(double w) { return w - 250; }

        // ---------------------------------------------------------------- ordre et mise en page
        static string Fold(string s) { return ExploData.Plain(s); }

        void Order(List<ExploItem> l)
        {
            if (here.Query != "")
            {
                string q = Fold(here.Query);
                all = l.OrderBy(x => Fold(x.Name).StartsWith(q) ? 0 : 1).ThenBy(x => x.IsDir ? 0 : 1).ThenByDescending(x => x.Date).ToList();
                return;
            }
            int s = desc ? -1 : 1; var t = tri;
            var r = new List<ExploItem>(l);
            bool mixed = here.Path == ExploData.Recents; // « Récents » : tout ensemble, par date
            r.Sort((a, b) =>
            {
                if (!mixed && a.IsDir != b.IsDir) return a.IsDir ? -1 : 1;
                int c = 0;
                if (t == ExploTri.Date) c = s * a.Date.CompareTo(b.Date);
                else if (t == ExploTri.Taille && !a.IsDir) c = s * a.Size.CompareTo(b.Size);
                if (c != 0) return c;
                c = ExploData.Compare(a.Name, b.Name);
                return t == ExploTri.Nom ? s * c : c;
            });
            all = r;
        }

        static string Plural(int n, string one, string many) { return n + " " + (n > 1 ? many : one); }
        static string Describe(ICollection<ExploItem> l)
        {
            int n = l.Count;
            if (n > 0 && l.All(x => x.IsVideo)) return Plural(n, "vidéo", "vidéos");
            if (n > 0 && l.All(x => x.IsImage)) return Plural(n, "image", "images");
            if (n > 0 && l.All(x => x.IsAudio)) return Plural(n, "son", "sons");
            if (n > 0 && l.All(x => x.IsDir)) return Plural(n, "dossier", "dossiers");
            if (n > 0 && l.All(x => !x.IsDir)) return Plural(n, "fichier", "fichiers");
            return Plural(n, "élément", "éléments");
        }

        void Relayout()
        {
            if (scroll == null) return;
            CancelEdit();
            double full = scroll.ActualWidth;
            double w = Math.Max(200, (full > 0 ? full : 700) - L - Rm);
            cells = new List<Cell>(all.Count); heads = new List<Head>();
            double y = 4;
            if (ListShown)
            {
                foreach (var i in all) { cells.Add(new Cell { It = i, Kind = 2, R = new Rect(L, y, w, 44) }); y += 46; }
            }
            else
            {
                int cols = Math.Max(1, (int)((w + Gap) / (161 + Gap)));
                double tw = Math.Floor((w - (cols - 1) * Gap) / cols), th = Math.Round(tw * 91 / 161);
                bool mixed = here.Path == ExploData.Recents;
                var dirs = mixed ? new List<ExploItem>() : all.Where(x => x.IsDir).ToList();
                var files = mixed ? all : all.Where(x => !x.IsDir).ToList();
                Action<IList<ExploItem>, int, double> grid = (l, kind, h) =>
                {
                    for (int i = 0; i < l.Count; i++)
                        cells.Add(new Cell { It = l[i], Kind = kind, R = new Rect(L + i % cols * (tw + Gap), y + i / cols * (h + Gap), tw, h) });
                    y += (l.Count + cols - 1) / cols * (h + Gap);
                };
                Action<string, string> head = (t, n) => { if (y > 10) y += 10; heads.Add(new Head { Text = t, Note = n, Y = y }); y += 30; };
                if (dirs.Count > 0) { head("Dossiers", ""); grid(dirs, 0, 48); }
                if (files.Count > 0)
                {
                    if (tri == ExploTri.Date)
                        foreach (var g in files.GroupBy(x => x.Date.Year * 100 + x.Date.Month))
                        { var l = g.ToList(); head(ExploData.Month(l[0].Date), Describe(l)); grid(l, 1, th + 46); }
                    else { if (dirs.Count > 0) head("Fichiers", ""); grid(files, 1, th + 46); }
                }
            }
            shown = cells.Select(c => c.It).ToList();
            cellOf = new Dictionary<ExploItem, Cell>(cells.Count);
            foreach (var c in cells) cellOf[c.It] = c;
            canvas.Height = Math.Max(y + 20, Math.Max(0, scroll.ActualHeight - (columns.Visibility == Visibility.Visible ? 34 : 0)));
            canvas.Width = Math.Max(0, full - 10); canvas.HorizontalAlignment = HorizontalAlignment.Left;
            if (y <= 4) canvas.Height = 0;
            canvas.MinHeight = Math.Max(0, scroll.ActualHeight - 1);
            count.Text = here.Query != "" ? (all.Count == 0 ? "" : partial ? all.Count + " premiers" : all.Count.ToString()) : all.Count == 0 ? "" : Describe(all);
            FillColumns(w);
            Realise(true);
        }

        /// <summary>Crée les cases visibles et retire les autres. « afresh » : tout est redessiné.</summary>
        void Realise(bool afresh)
        {
            if (scroll == null) return;
            double view = scroll.ViewportHeight > 0 ? scroll.ViewportHeight : 800;
            double from = scroll.VerticalOffset - 300, to = scroll.VerticalOffset + view + 300;
            foreach (var v in visuals.Values.ToList())
            {
                Cell c;
                if (!afresh && cellOf.TryGetValue(v.It, out c) && c.R.Bottom >= from && c.R.Top <= to) continue;
                canvas.Children.Remove(v); visuals.Remove(v.It);
                v.It.Fresh = false; v.It.Thumb = null; v.It.Asked = false; // la miniature reste dans le cache
            }
            foreach (var h in headVisuals.Keys.ToList())
                if (afresh || h.Y + 30 < from || h.Y > to) { canvas.Children.Remove(headVisuals[h]); headVisuals.Remove(h); }
            foreach (var h in heads)
            {
                if (h.Y + 30 < from || h.Y > to || headVisuals.ContainsKey(h)) continue;
                var e = H(T(h.Text, 13, Sub, true), Mg(T(h.Note, 12, Faint), 8, 1, 0, 0));
                e.IsHitTestVisible = false; Canvas.SetLeft(e, L); Canvas.SetTop(e, h.Y); canvas.Children.Add(e); headVisuals[h] = e;
            }
            for (int i = First(from); i < cells.Count; i++)
            {
                var c = cells[i];
                if (c.R.Top > to) break;
                if (c.R.Bottom < from || visuals.ContainsKey(c.It)) continue;
                var v = new Tile(this, c); visuals[c.It] = v; canvas.Children.Add(v);
                Ask(c);
            }
            if (empty != null) { canvas.Children.Remove(empty); empty = null; }
            if (cells.Count == 0 && (message != null || !Busy))
            {
                empty = T(message ?? "Ce dossier est vide.", 14, Faint); empty.TextAlignment = TextAlignment.Center; empty.IsHitTestVisible = false;
                empty.Width = Math.Max(0, scroll.ActualWidth); Canvas.SetTop(empty, Math.Max(40, scroll.ActualHeight * .38)); canvas.Children.Add(empty);
            }
        }

        // Première case dont le haut peut être visible (les cases sont rangées de haut en bas)
        int First(double y)
        {
            int a = 0, b = cells.Count;
            while (a < b) { int m = (a + b) / 2; if (cells[m].R.Bottom < y) a = m + 1; else b = m; }
            return a;
        }

        double Dpi { get { var s = PresentationSource.FromVisual(this); return s == null ? 1 : s.CompositionTarget.TransformToDevice.M11; } }

        void Ask(Cell c)
        {
            var it = c.It; it.Fresh = true;
            if (it.Icon == null) it.Icon = ExploImages.Ready(it);
            bool pic = !it.IsDir && (it.IsVideo || it.IsImage);
            int size = c.Kind == 1 && c.R.Width * Dpi > 256 ? 512 : 256;
            if (pic && it.Thumb == null) it.Thumb = ExploImages.Cached(it, size);
            bool timed = (it.IsVideo || it.IsAudio) && it.Seconds == 0 && !it.Online && c.Kind == 1;
            if (it.Asked || it.Icon != null && !(pic && it.Thumb == null) && !timed) return;
            it.Asked = true;
            bool needIcon = it.Icon == null, needThumb = pic && it.Thumb == null;
            ExploImages.Do(delegate
            {
                ImageSource th = needThumb ? ExploImages.Thumb(it, size) : null, ic = needIcon ? ExploImages.Icon(it) : null;
                double sec = timed ? ExploImages.Seconds(it) : 0;
                Dispatcher.BeginInvoke(new Action(delegate
                {
                    if (ic != null) it.Icon = ic;
                    if (timed) it.Seconds = sec > 0 ? sec : -1;
                    Tile v;
                    if (!visuals.TryGetValue(it, out v)) return;
                    if (th != null) { it.Thumb = th; v.Appear(); }
                    v.Update();
                }), System.Windows.Threading.DispatcherPriority.Background);
            }, () => it.Fresh);
        }

        void FadeIn() { canvas.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(130)) { FillBehavior = FillBehavior.Stop }); }

        // ---------------------------------------------------------------- défilement fluide
        void Glide(double to)
        {
            goal = Math.Max(0, Math.Min(scroll.ScrollableHeight, to));
            if (gliding || Math.Abs(goal - scroll.VerticalOffset) < .5) return;
            gliding = true; lastFrame = TimeSpan.Zero; CompositionTarget.Rendering += Frame;
        }
        void StopGlide() { if (!gliding) return; gliding = false; CompositionTarget.Rendering -= Frame; goal = scroll.VerticalOffset; }
        void Frame(object s, EventArgs e)
        {
            var now = ((RenderingEventArgs)e).RenderingTime;
            if (now == lastFrame) return;
            double dt = lastFrame == TimeSpan.Zero ? 1 / 120.0 : Math.Min(.05, (now - lastFrame).TotalSeconds); lastFrame = now;
            goal = Math.Max(0, Math.Min(scroll.ScrollableHeight, goal));
            double d = goal - scroll.VerticalOffset;
            if (Math.Abs(d) < .6) { scroll.ScrollToVerticalOffset(goal); double g = goal; StopGlide(); goal = g; return; }
            scroll.ScrollToVerticalOffset(scroll.VerticalOffset + d * (1 - Math.Exp(-dt * 16)));
        }

        void Reveal(ExploItem it)
        {
            Cell c; if (it == null || !cellOf.TryGetValue(it, out c)) return;
            double top = c.R.Top - (c.R.Top < 60 ? 60 : 12), bottom = c.R.Bottom + 12, o = goal;
            if (top < o) o = top; else if (bottom > o + scroll.ViewportHeight) o = bottom - scroll.ViewportHeight; else return;
            if (jump || Math.Abs(o - goal) > 4000) { StopGlide(); goal = Math.Max(0, o); scroll.ScrollToVerticalOffset(goal); } else Glide(o);
        }

        // ---------------------------------------------------------------- sélection
        void Repaint() { foreach (var v in visuals.Values) v.Update(); }
        void Select(ExploItem it) { selected.Clear(); selected.Add(it); focus = anchor = it; Repaint(); ShowPreview(); }
        void Range(ExploItem to, bool add)
        {
            int a = Math.Max(0, shown.IndexOf(anchor ?? to)), b = shown.IndexOf(to);
            if (!add) selected.Clear();
            for (int i = Math.Min(a, b); i <= Math.Max(a, b); i++) selected.Add(shown[i]);
            focus = to; Repaint(); ShowPreview();
        }

        void Move(Key k, bool shift)
        {
            if (cells.Count == 0) return;
            Cell c, t = null;
            if (focus == null || !cellOf.TryGetValue(focus, out c)) t = k == Key.End ? cells[cells.Count - 1] : cells[0];
            else
            {
                int i = cells.IndexOf(c);
                if (k == Key.Left || k == Key.Right) { if (ListShown) return; t = cells[Math.Max(0, Math.Min(cells.Count - 1, i + (k == Key.Left ? -1 : 1)))]; }
                else if (k == Key.Home) t = cells[0];
                else if (k == Key.End) t = cells[cells.Count - 1];
                else
                {
                    // La case la plus proche, une rangée (ou une page) plus loin
                    bool down = k == Key.Down || k == Key.PageDown; double page = k == Key.PageDown || k == Key.PageUp ? Math.Max(0, scroll.ViewportHeight - c.R.Height * 2) : 0;
                    double row = double.NaN, best = double.MaxValue;
                    for (int j = i + (down ? 1 : -1); j >= 0 && j < cells.Count; j += down ? 1 : -1)
                    {
                        var r = cells[j].R;
                        if (r.Top == c.R.Top) continue;
                        if (!double.IsNaN(row) && r.Top != row) break;
                        if (double.IsNaN(row)) { if (Math.Abs(r.Top - c.R.Top) < page && !(down && r.Top == cells[cells.Count - 1].R.Top) && !(!down && r.Top == cells[0].R.Top)) continue; row = r.Top; }
                        double d = Math.Abs(r.Left - c.R.Left);
                        if (d < best) { best = d; t = cells[j]; }
                    }
                    if (t == null) return;
                }
            }
            if (shift) Range(t.It, false); else Select(t.It);
            Reveal(t.It);
        }

        // ---------------------------------------------------------------- souris
        Cell CellAt(Point p)
        {
            for (int i = First(p.Y); i < cells.Count && cells[i].R.Top <= p.Y; i++) if (cells[i].R.Contains(p)) return cells[i];
            return null;
        }

        void Hover(ExploItem it)
        {
            if (it == hot) return;
            var old = hot; hot = it; Tile v;
            if (old != null && visuals.TryGetValue(old, out v)) v.Update();
            if (it != null && visuals.TryGetValue(it, out v)) v.Update();
        }

        Point press; ExploItem pressed; bool collapse, selecting; HashSet<ExploItem> before;
        void Down(object s, MouseButtonEventArgs e)
        {
            if (editing != null) CommitEdit();
            scroll.Focus(); e.Handled = true;
            press = e.GetPosition(canvas); collapse = false; pressed = null;
            bool ctrl = (Keyboard.Modifiers & ModifierKeys.Control) != 0, shift = (Keyboard.Modifiers & ModifierKeys.Shift) != 0;
            var c = CellAt(press);
            if (c == null)
            {
                before = ctrl || shift ? new HashSet<ExploItem>(selected) : new HashSet<ExploItem>();
                if (before.Count == 0 && selected.Count > 0) { selected.Clear(); focus = anchor = null; Repaint(); ShowPreview(); }
                selecting = true; canvas.CaptureMouse(); return;
            }
            if (e.ClickCount == 2 && !ctrl && !shift) { Select(c.It); OpenItem(c.It); return; }
            pressed = c.It;
            if (shift) Range(c.It, ctrl);
            else if (ctrl) { if (!selected.Remove(c.It)) selected.Add(c.It); focus = anchor = c.It; Repaint(); ShowPreview(); }
            else if (selected.Contains(c.It)) collapse = selected.Count > 1;
            else Select(c.It);
        }

        void Moved(object s, MouseEventArgs e)
        {
            var p = e.GetPosition(canvas);
            if (selecting) { Marquee(p); return; }
            if (pressed != null && e.LeftButton == MouseButtonState.Pressed)
            {
                if (Math.Abs(p.X - press.X) < 6 && Math.Abs(p.Y - press.Y) < 6) return;
                if (!selected.Contains(pressed)) { pressed = null; return; }
                pressed = null; collapse = false; Hover(null);
                dragging = true;
                try { DragDrop.DoDragDrop(canvas, ExploActions.Data(Paths(), false), DragDropEffects.Copy | DragDropEffects.Move | DragDropEffects.Link); }
                catch (Exception ex) { Log.Write("Glisser : " + ex.Message); }
                finally { dragging = false; SetDrop(null); }
                return;
            }
            var c = CellAt(p); Hover(c == null ? null : c.It);
        }

        void Released(object s, MouseButtonEventArgs e)
        {
            if (selecting) { canvas.ReleaseMouseCapture(); EndMarquee(); }
            else if (collapse && pressed != null) Select(pressed);
            pressed = null; collapse = false;
        }

        void Marquee(Point p)
        {
            if (marquee == null)
            {
                if (Math.Abs(p.X - press.X) < 5 && Math.Abs(p.Y - press.Y) < 5) return;
                marquee = new Border { BorderThickness = new Thickness(1), BorderBrush = Faint, Background = B(dark ? "#18FFFFFF" : "#12000000"), CornerRadius = new CornerRadius(6), IsHitTestVisible = false };
                Panel_Top(marquee); canvas.Children.Add(marquee);
            }
            double v = p.Y - scroll.VerticalOffset;
            if (v < 0) scroll.ScrollToVerticalOffset(scroll.VerticalOffset - 18); else if (v > scroll.ViewportHeight) scroll.ScrollToVerticalOffset(scroll.VerticalOffset + 18);
            var r = new Rect(press, new Point(Math.Max(0, Math.Min(canvas.ActualWidth, p.X)), Math.Max(0, Math.Min(canvas.ActualHeight, p.Y))));
            Canvas.SetLeft(marquee, r.X); Canvas.SetTop(marquee, r.Y); marquee.Width = r.Width; marquee.Height = r.Height;
            var now = new HashSet<ExploItem>(before);
            foreach (var c in cells) if (c.R.IntersectsWith(r)) now.Add(c.It);
            if (now.SetEquals(selected)) return;
            selected.Clear(); selected.UnionWith(now); focus = anchor = shown.FirstOrDefault(selected.Contains); Repaint();
        }
        static void Panel_Top(UIElement e) { System.Windows.Controls.Panel.SetZIndex(e, 10); }
        void EndMarquee()
        {
            if (!selecting) return;
            selecting = false;
            if (marquee != null) { canvas.Children.Remove(marquee); marquee = null; ShowPreview(); }
        }

        // ---------------------------------------------------------------- glisser-déposer
        /// <summary>Déplacer sur le même disque, copier vers un autre ; Ctrl copie, Maj déplace. Rien si ça n'a pas de sens.</summary>
        internal static DragDropEffects Kind(string[] files, string dir, DragDropKeyStates keys, DragDropEffects allowed)
        {
            if (files == null || files.Length == 0 || string.IsNullOrEmpty(dir) || dir == ExploData.Recents) return DragDropEffects.None;
            bool ctrl = (keys & DragDropKeyStates.ControlKey) != 0, shift = (keys & DragDropKeyStates.ShiftKey) != 0;
            string d = dir.TrimEnd('\\') + "\\";
            if (files.Any(f => d.StartsWith(f.TrimEnd('\\') + "\\", StringComparison.OrdinalIgnoreCase))) return DragDropEffects.None; // un dossier dans lui-même
            bool there = files.All(f => ExploData.Same(Path.GetDirectoryName(f), dir));
            if (there && !ctrl) return DragDropEffects.None;
            bool same = string.Equals(Path.GetPathRoot(files[0]), Path.GetPathRoot(dir), StringComparison.OrdinalIgnoreCase);
            var k = ctrl ? DragDropEffects.Copy : shift || same ? DragDropEffects.Move : DragDropEffects.Copy;
            if ((allowed & k) == 0) k = DragDropEffects.Copy;
            return allowed & k;
        }
        static string[] Files(DragEventArgs e) { try { return e.Data.GetDataPresent(DataFormats.FileDrop) ? e.Data.GetData(DataFormats.FileDrop) as string[] : null; } catch { return null; } }
        DragDropEffects DropKind(DragEventArgs e, string dir) { return Kind(Files(e), dir, e.KeyStates, e.AllowedEffects); }

        string Target(DragEventArgs e)
        {
            var c = CellAt(e.GetPosition(canvas));
            if (c != null && c.It.IsDir && DropKind(e, c.It.Path) != DragDropEffects.None) return c.It.Path;
            return CanWrite ? here.Path : null;
        }
        void Over(object s, DragEventArgs e)
        {
            string t = Target(e); e.Handled = true;
            e.Effects = t == null ? DragDropEffects.None : DropKind(e, t);
            var c = CellAt(e.GetPosition(canvas));
            SetDrop(e.Effects != DragDropEffects.None && c != null && c.It.IsDir && c.It.Path == t ? c.It : null);
            double y = e.GetPosition(scroll).Y;
            if (y < 36) scroll.ScrollToVerticalOffset(scroll.VerticalOffset - 14); else if (y > scroll.ActualHeight - 36) scroll.ScrollToVerticalOffset(scroll.VerticalOffset + 14);
        }
        void SetDrop(ExploItem it)
        {
            if (it == dropOn) return;
            var old = dropOn; dropOn = it; Tile v;
            if (old != null && visuals.TryGetValue(old, out v)) v.Update();
            if (it != null && visuals.TryGetValue(it, out v)) v.Update();
        }
        void DropOn(DragEventArgs e, string dir)
        {
            var f = Files(e); var k = DropKind(e, dir);
            // Le déplacement est fait ici : l'appli de départ ne doit surtout rien supprimer elle-même.
            e.Effects = k == DragDropEffects.Copy ? DragDropEffects.Copy : DragDropEffects.None;
            if (k == DragDropEffects.None) return;
            var o = hwnd; bool move = k == DragDropEffects.Move;
            Do(() => ExploActions.Transfer(f, dir, move, o), ExploData.Same(dir, here.Path));
        }

        // ---------------------------------------------------------------- renommer sur place
        void BeginRename(ExploItem it)
        {
            Cell c; if (it == null || !cellOf.TryGetValue(it, out c)) return;
            CancelEdit(); StopMedia();
            StopGlide(); jump = true; Reveal(it); jump = false;
            string ext = it.IsDir ? "" : Path.GetExtension(it.Name);
            var r = c.R; double th = Math.Round(r.Width * 91 / 161);
            var box = c.Kind == 0 ? new Rect(r.X + 46, r.Y + 9, r.Width - 54, 30) : c.Kind == 1 ? new Rect(r.X - 2, r.Y + th + 2, r.Width + 4, 28) : new Rect(r.X + 50, r.Y + 7, Math.Min(420, r.Width * .5), 30);
            var t = new TextBox { Text = ext == "" ? it.Name : Path.GetFileNameWithoutExtension(it.Name), FontSize = 12.5, Width = box.Width, Height = box.Height, Foreground = Ink, CaretBrush = Ink, SelectionBrush = Blue, FocusVisualStyle = null, MaxLength = 240 };
            var bd = new FrameworkElementFactory(typeof(Border));
            bd.SetValue(Border.BackgroundProperty, Ctl); bd.SetValue(Border.BorderBrushProperty, Ink); bd.SetValue(Border.BorderThicknessProperty, new Thickness(1.5)); bd.SetValue(Border.CornerRadiusProperty, new CornerRadius(8)); bd.SetValue(Border.PaddingProperty, new Thickness(6, 0, 6, 1));
            var sv = new FrameworkElementFactory(typeof(ScrollViewer), "PART_ContentHost"); sv.SetValue(VerticalAlignmentProperty, VerticalAlignment.Center); bd.AppendChild(sv);
            t.Template = new ControlTemplate(typeof(TextBox)) { VisualTree = bd };
            AutomationProperties.SetName(t, "Nouveau nom");
            Canvas.SetLeft(t, box.X); Canvas.SetTop(t, box.Y); Panel_Top(t); canvas.Children.Add(t);
            editing = t; edited = it;
            t.PreviewKeyDown += (s, e) =>
            {
                if (e.Key == Key.Enter || e.Key == Key.Tab) { CommitEdit(); scroll.Focus(); e.Handled = true; }
                else if (e.Key == Key.Escape) { CancelEdit(); scroll.Focus(); e.Handled = true; }
            };
            t.LostKeyboardFocus += delegate { if (editing == t && !t.ContextMenuOpen()) CommitEdit(); };
            t.Focus(); t.SelectAll();
        }
        void CancelEdit() { if (editing == null) return; var t = editing; editing = null; edited = null; canvas.Children.Remove(t); }
        void CommitEdit()
        {
            if (editing == null) return;
            var it = edited; string n = editing.Text.Trim(), ext = it.IsDir ? "" : Path.GetExtension(it.Name);
            CancelEdit();
            if (n == "" || n + ext == it.Name) return;
            string p = it.Path;
            Do(() => ExploActions.Rename(p, n + ext), true);
        }

        // ---------------------------------------------------------------- une case
        class Tile : FrameworkElement
        {
            public readonly ExploItem It; readonly Cell c; readonly ExploFenetre f;
            static readonly DependencyProperty SeenProperty = DependencyProperty.Register("Seen", typeof(double), typeof(Tile), new FrameworkPropertyMetadata(1.0, FrameworkPropertyMetadataOptions.AffectsRender));
            static readonly Typeface regular = new Typeface(new FontFamily("Segoe UI Variable Text, Segoe UI"), FontStyles.Normal, FontWeights.Normal, FontStretches.Normal);

            public Tile(ExploFenetre f, Cell c)
            {
                this.f = f; this.c = c; It = c.It;
                Width = c.R.Width; Height = c.R.Height; Canvas.SetLeft(this, c.R.X); Canvas.SetTop(this, c.R.Y);
                IsHitTestVisible = true; ToolTip = It.Name; ToolTipService.SetInitialShowDelay(this, 900);
                RenderOptions.SetBitmapScalingMode(this, BitmapScalingMode.HighQuality);
                AutomationProperties.SetName(this, It.Name);
            }
            protected override AutomationPeer OnCreateAutomationPeer() { return new FrameworkElementAutomationPeer(this); }
            public void Update() { InvalidateVisual(); }
            public void Appear() { BeginAnimation(SeenProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(180)) { FillBehavior = FillBehavior.Stop }); }

            FormattedText Tx(string s, double z, Brush b, double w)
            {
                return new FormattedText(s, ExploData.Fr, FlowDirection.LeftToRight, regular, z, b, VisualTreeHelper.GetDpi(this).PixelsPerDip) { MaxTextWidth = Math.Max(8, w), MaxLineCount = 1, Trimming = TextTrimming.CharacterEllipsis };
            }
            static void Text(DrawingContext d, FormattedText t, double x, double mid) { d.DrawText(t, new Point(x, Math.Round(mid - t.Height / 2))); }

            /// <summary>La miniature remplit le cadre (recadrée au centre) ; une image plus petite reste à sa taille.</summary>
            void Picture(DrawingContext d, Rect r, double radius)
            {
                var b = It.Thumb as BitmapSource;
                bool small = b != null && b.PixelWidth < r.Width && b.PixelHeight < r.Height;
                if (b == null || small || b.Format == PixelFormats.Pbgra32 || (double)GetValue(SeenProperty) < 1) d.DrawRoundedRectangle(f.dark ? f.Card : f.Ctl, null, r, radius, radius);
                if (b == null) { double z = Math.Min(40, r.Height * .8); if (It.Icon != null) d.DrawImage(It.Icon, new Rect(r.X + (r.Width - z) / 2, r.Y + (r.Height - z) / 2, z, z)); return; }
                d.PushOpacity((double)GetValue(SeenProperty));
                if (small) d.DrawImage(b, new Rect(r.X + (r.Width - b.PixelWidth) / 2, r.Y + (r.Height - b.PixelHeight) / 2, b.PixelWidth, b.PixelHeight));
                else
                {
                    var br = new ImageBrush(b) { Stretch = Stretch.UniformToFill }; br.Freeze();
                    d.DrawRoundedRectangle(br, null, r, radius, radius);
                }
                d.Pop();
            }

            protected override void OnRender(DrawingContext d)
            {
                double w = c.R.Width, h = c.R.Height;
                bool on = f.selected.Contains(It), over = f.hot == It, drop = f.dropOn == It;
                bool pale = f.cutting.Contains(It.Path);
                d.DrawRectangle(Brushes.Transparent, null, new Rect(0, 0, w, h));
                if (pale) d.PushOpacity(.45);
                if (c.Kind == 0)
                {
                    d.DrawRoundedRectangle(over || drop ? f.CardHot : f.Card, null, new Rect(0, 0, w, h), 12, 12);
                    if (It.Icon != null) d.DrawImage(It.Icon, new Rect(11, 9, 30, 30));
                    Text(d, Tx(It.Title, 12.5, f.Ink, w - 62), 51, h / 2);
                    if (on || drop) Ring(d, new Rect(1, 1, w - 2, h - 2), 11);
                }
                else if (c.Kind == 1)
                {
                    double th = Math.Round(w * 91 / 161);
                    var r = new Rect(0, 0, w, th);
                    Picture(d, r, 10);
                    if (over && !on) d.DrawRoundedRectangle(f.dark ? Hot : HotLight, null, r, 10, 10);
                    if (It.Seconds > 0)
                    {
                        var t = Tx(It.Duration, 11, Brushes.White, 90); double tw = t.WidthIncludingTrailingWhitespace;
                        var p = new Rect(w - 6 - tw - 12, th - 6 - 19, tw + 12, 19);
                        d.DrawRoundedRectangle(Shade, null, p, 6, 6); Text(d, t, p.X + 6, p.Y + 9.5);
                    }
                    if (on || drop) Ring(d, new Rect(-3, -3, w + 6, th + 6), 13);
                    Text(d, Tx(It.Title, 12.5, f.Ink, w - 6), 3, th + 16);
                    Text(d, Tx(It.IsDir ? "Dossier" : ExploData.SizeText(It.Size), 11.5, f.Faint, w - 6), 3, th + 33);
                }
                else
                {
                    if (on || over || drop) d.DrawRoundedRectangle(on || drop ? f.Ctl : f.dark ? f.Card : f.CardHot, null, new Rect(0, 0, w, h), 10, 10);
                    if (It.Thumb != null) Picture(d, new Rect(8, 9, 42, 26), 5);
                    else if (It.Icon != null) d.DrawImage(It.Icon, new Rect(17, 10, 24, 24));
                    bool found = f.here.Query != "", date = w >= 420; double sx = SizeX(w), dx = date ? DateX(w) : sx;
                    if (found)
                    {
                        Text(d, Tx(It.Title, 13, f.Ink, dx - 72), 58, 14);
                        Text(d, Tx(Where(It.Path), 11.5, f.Faint, dx - 72), 58, 31);
                    }
                    else Text(d, Tx(It.Title, 13, f.Ink, dx - 72), 58, h / 2);
                    if (date) Text(d, Tx(It.Date.ToString("d MMM yyyy, HH:mm", ExploData.Fr), 12, f.Faint, 150), dx, h / 2);
                    Text(d, Tx(It.IsDir ? "" : ExploData.SizeText(It.Size), 12, f.Faint, 84), sx, h / 2);
                }
                if (pale) d.Pop();
            }
            static readonly Brush Hot = B("#14FFFFFF"), HotLight = B("#10000000"), Shade = B("#B3000000");
            void Ring(DrawingContext d, Rect r, double radius) { var p = new Pen(f.Ink, 2); p.Freeze(); d.DrawRoundedRectangle(null, p, r, radius, radius); }
        }

        /// <summary>Où est ce fichier, en clair : « Vidéos › Replays ».</summary>
        internal static string Where(string path)
        {
            string dir = Path.GetDirectoryName(path) ?? "";
            var p = ExploData.Places().Where(x => x.Value != ExploData.Recents && (dir + "\\").StartsWith(x.Value.TrimEnd('\\') + "\\", StringComparison.OrdinalIgnoreCase)).OrderByDescending(x => x.Value.Length).ToList();
            string s = p.Count > 0 ? p[0].Key + dir.Substring(p[0].Value.TrimEnd('\\').Length) : dir;
            return s.TrimEnd('\\').Replace("\\", " › ");
        }
    }

    static class ExploBox
    {
        /// <summary>Le menu couper/coller du champ prend le focus sans que la saisie soit finie.</summary>
        public static bool ContextMenuOpen(this TextBox t) { return Keyboard.FocusedElement is MenuItem || Keyboard.FocusedElement is ContextMenu; }
    }
}
