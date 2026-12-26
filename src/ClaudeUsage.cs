using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Web.Script.Serialization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;

namespace Galet
{
    /// <summary>
    /// Les limites d'utilisation de Claude (session de 5 h et semaine), pour la jauge du dock.
    /// Source : la commande « /usage » de Claude Code, lancée sans fenêtre toutes les cinq minutes (voir ClaudeLien.cs).
    /// Galet ne lit pas la connexion de la personne et ne contacte lui-même aucun serveur.
    /// </summary>
    static class ClaudeUsage
    {
        public static bool Available;          // la jauge est allumée
        public static bool Stale = true;       // pas encore de chiffres
        public static double Session = -1, Week = -1;         // pourcentages utilisés, -1 = inconnu
        public static DateTime? SessionReset, WeekReset;      // heure locale
        public static string Problem;          // dernière raison d'échec, en clair
        public static event Action Changed;
        /// <summary>L'icône officielle de l'appli Claude installée sur ce PC (null si elle n'y est pas : logo dessiné à la place).</summary>
        public static ImageSource Logo;

        static DispatcherTimer timer;
        static bool busy;
        static string lastLogged;

        public static void Start()
        {
            if (timer != null) return;
            timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(15) };
            timer.Tick += delegate { Refresh(); };
            timer.Start();
            Refresh();
            LoadLogo();
        }

        /// <summary>Prend l'icône de l'appli Claude telle que Windows la présente (fil STA à part : COM du shell).</summary>
        static void LoadLogo()
        {
            var ui = Dispatcher.CurrentDispatcher;
            var t = new System.Threading.Thread(delegate ()
            {
                try
                {
                    var app = StartApps.All().FirstOrDefault(a => string.Equals(a.Name, "Claude", StringComparison.OrdinalIgnoreCase));
                    if (app == null) return;
                    var img = StartApps.LoadIcon(app.Id, 96);
                    if (img == null) return;
                    var bare = Bare(img);
                    if (bare == null) return; // logo dessiné à la place
                    Logo = bare;
                    ui.BeginInvoke(new Action(delegate { var h = Changed; if (h != null) h(); }));
                }
                catch (Exception ex) { Log.Write("Logo Claude : " + ex.Message); }
            });
            t.SetApartmentState(System.Threading.ApartmentState.STA);
            t.IsBackground = true;
            t.Start();
        }

        /// <summary>
        /// Retire la tuile (fond et bordure) de l'icône de l'appli : ne reste que l'étoile, détourée et recadrée.
        /// Renvoie null si l'image ne s'y prête pas.
        /// </summary>
        public static ImageSource Bare(ImageSource icon)
        {
            var src = icon as System.Windows.Media.Imaging.BitmapSource;
            if (src == null) return null;
            var c = new System.Windows.Media.Imaging.FormatConvertedBitmap(src, PixelFormats.Bgra32, null, 0);
            int w = c.PixelWidth, h = c.PixelHeight, stride = w * 4;
            if (w < 32 || h < 32) return null;
            var px = new byte[stride * h];
            c.CopyPixels(px, stride, 0);

            // Couleur du fond de la tuile : la plus fréquente parmi les pixels opaques.
            var counts = new Dictionary<int, int>();
            for (int i = 0; i < px.Length; i += 4)
            {
                if (px[i + 3] < 200) continue;
                int key = (px[i + 2] >> 3) << 10 | (px[i + 1] >> 3) << 5 | (px[i] >> 3);
                int n; counts.TryGetValue(key, out n); counts[key] = n + 1;
            }
            if (counts.Count == 0) return null;
            int best = counts.OrderByDescending(k => k.Value).First().Key;
            double br = ((best >> 10) & 31) * 8 + 4, bg = ((best >> 5) & 31) * 8 + 4, bb = (best & 31) * 8 + 4;

            // Couleur du dessin : la plus éloignée du fond.
            double far = 0, fr = 0, fg = 0, fb = 0;
            for (int i = 0; i < px.Length; i += 4)
            {
                if (px[i + 3] < 200) continue;
                double d = Dist(px[i + 2], px[i + 1], px[i], br, bg, bb);
                if (d > far) { far = d; fr = px[i + 2]; fg = px[i + 1]; fb = px[i]; }
            }
            if (far < 60) return null; // tuile unie : rien à détourer
            // Étoile blanche sur tuile orange : on la rend dans l'orange de Claude.
            if (fr > 215 && fg > 215 && fb > 200) { fr = 217; fg = 119; fb = 87; }

            int minX = w, minY = h, maxX = -1, maxY = -1; long kept = 0;
            for (int y = 0; y < h; y++)
                for (int x = 0; x < w; x++)
                {
                    int i = y * stride + x * 4;
                    double t = Dist(px[i + 2], px[i + 1], px[i], br, bg, bb) / far;
                    t = Math.Max(0, Math.Min(1, (t - 0.25) / 0.5));
                    byte a = (byte)(t * px[i + 3]);
                    px[i] = (byte)fb; px[i + 1] = (byte)fg; px[i + 2] = (byte)fr; px[i + 3] = a;
                }

            // On ne garde que ce qui tient à l'étoile (parcours depuis le centre) : les restes du bord de la tuile partent.
            var keep = new bool[w * h];
            var todo = new Queue<int>();
            int start = (h / 2) * w + w / 2;
            if (px[start * 4 + 3] < 24) return null;
            keep[start] = true; todo.Enqueue(start);
            while (todo.Count > 0)
            {
                int p = todo.Dequeue(), x = p % w, y = p / w;
                kept++; if (x < minX) minX = x; if (x > maxX) maxX = x; if (y < minY) minY = y; if (y > maxY) maxY = y;
                for (int dy = -1; dy <= 1; dy++)
                    for (int dx = -1; dx <= 1; dx++)
                    {
                        int nx = x + dx, ny = y + dy;
                        if (nx < 0 || ny < 0 || nx >= w || ny >= h) continue;
                        int q = ny * w + nx;
                        if (keep[q] || px[q * 4 + 3] < 24) continue;
                        keep[q] = true; todo.Enqueue(q);
                    }
            }
            for (int p = 0; p < keep.Length; p++) if (!keep[p]) px[p * 4 + 3] = 0;
            double share = kept / (double)(w * h);
            if (maxX < 0 || share < 0.03 || share > 0.6) return null;

            var all = System.Windows.Media.Imaging.BitmapSource.Create(w, h, 96, 96, PixelFormats.Bgra32, null, px, stride);
            // Recadrage carré autour de l'étoile.
            int side = Math.Max(maxX - minX, maxY - minY) + 1;
            int cx = (minX + maxX) / 2, cy = (minY + maxY) / 2;
            int x0 = Math.Max(0, Math.Min(w - side, cx - side / 2)), y0 = Math.Max(0, Math.Min(h - side, cy - side / 2));
            side = Math.Min(side, Math.Min(w - x0, h - y0));
            var cut = new System.Windows.Media.Imaging.CroppedBitmap(all, new Int32Rect(x0, y0, side, side));
            cut.Freeze();
            return cut;
        }

        static double Dist(double r, double g, double b, double r2, double g2, double b2)
        {
            return Math.Sqrt((r - r2) * (r - r2) + (g - g2) * (g - g2) + (b - b2) * (b - b2));
        }

        public static void Stop()
        {
            if (timer != null) { timer.Stop(); timer = null; }
        }

        const double Every = 5;               // minutes entre deux demandes à Claude Code
        static DateTime lastAsk = DateTime.MinValue;
        static bool cacheRead;
        public static DateTime Updated;       // dernière réponse de Claude Code

        /// <summary>Tient les limites à jour en arrière-plan, puis prévient les docks. « now » : clic de la personne, on redemande tout de suite.</summary>
        public static void Refresh(bool now = false)
        {
            var cfg = Shell.Cfg;
            bool on = cfg != null && cfg.DockClaude, look = cfg != null && !on && !cfg.ClaudeAsked;
            if (!on) { Available = false; Stale = true; }
            if (!on && !look || busy) return;
            busy = true;
            var ui = Dispatcher.CurrentDispatcher;
            System.Threading.Tasks.Task.Run(delegate
            {
                bool found = false, changed = on && !Available;
                try
                {
                    if (on) Available = true;
                    if (!cacheRead) { cacheRead = true; ClaudeLien.RemoveOld(); ReadCache(); changed = true; }
                    bool over = Over(ref Session, ref SessionReset) | Over(ref Week, ref WeekReset); // période finie : compteur à zéro
                    double wait = now ? .15 : over ? 0 : look ? 60 : Every;
                    bool ask = (DateTime.Now - lastAsk).TotalMinutes >= wait;
                    if (ask) lastAsk = DateTime.Now;
                    if (ask && (!look || ClaudeLien.Find() != null))
                    {
                        changed = true;
                        var l = ClaudeLien.Ask();
                        Session = l.Session; Week = l.Week; SessionReset = l.SessionReset; WeekReset = l.WeekReset;
                        Updated = DateTime.Now; Problem = null; found = true;
                        WriteCache();
                    }
                    changed |= over;
                }
                catch (ClaudeLien.Reason ex) { Problem = ex.Message; }
                catch (Exception ex) { Problem = "Claude Code n’a pas pu être lancé"; Log.Write("Limite Claude : " + ex.Message); }
                bool stale = Session < 0 && Week < 0 || (DateTime.Now - Updated).TotalMinutes > 30;
                changed |= stale != Stale;
                Stale = stale;
                busy = false;
                if (Problem != lastLogged)
                {
                    lastLogged = Problem;
                    if (Problem != null && on) Log.Write("Limite Claude : " + Problem);
                }
                if (changed) ui.BeginInvoke(new Action(delegate
                {
                    if (look && found && !Shell.Cfg.ClaudeAsked) // Claude Code répond : la jauge se met toute seule, une seule fois
                    {
                        Shell.Cfg.DockClaude = Shell.Cfg.ClaudeAsked = true;
                        Shell.Cfg.Save();
                        Available = true;
                        Log.Write("Limite Claude : jauge ajoutée au dock");
                    }
                    var h = Changed; if (h != null) h();
                }));
            });
        }

        static bool Over(ref double used, ref DateTime? reset)
        {
            if (reset == null || reset.Value > DateTime.Now) return false;
            used = 0; reset = null;
            return true;
        }

        /// <summary>Les chiffres de la dernière fois, en attendant la réponse de Claude Code.</summary>
        static void ReadCache()
        {
            try
            {
                string file = ClaudeLien.LimitsFile;
                if (!File.Exists(file)) return;
                var data = new JavaScriptSerializer().Deserialize<Dictionary<string, object>>(File.ReadAllText(file, Encoding.UTF8));
                Read(Dict(data, "five_hour"), ref Session, ref SessionReset);
                Read(Dict(data, "seven_day"), ref Week, ref WeekReset);
                Updated = File.GetLastWriteTime(file);
            }
            catch { }
        }

        static void WriteCache()
        {
            try
            {
                var o = new Dictionary<string, object>();
                o["five_hour"] = Pack(Session, SessionReset);
                o["seven_day"] = Pack(Week, WeekReset);
                File.WriteAllText(ClaudeLien.LimitsFile, new JavaScriptSerializer().Serialize(o), new UTF8Encoding(false));
            }
            catch { }
        }

        static Dictionary<string, object> Pack(double used, DateTime? reset)
        {
            var d = new Dictionary<string, object>();
            d["used_percentage"] = used;
            d["resets_at"] = reset == null ? 0 : new DateTimeOffset(reset.Value).ToUnixTimeSeconds();
            return d;
        }

        static void Read(Dictionary<string, object> d, ref double used, ref DateTime? reset)
        {
            used = Num(d, "used_percentage", -1);
            double at = Num(d, "resets_at");
            reset = at > 0 ? DateTimeOffset.FromUnixTimeSeconds((long)at).LocalDateTime : (DateTime?)null;
        }

        static Dictionary<string, object> Dict(Dictionary<string, object> d, string key)
        {
            object v;
            return d != null && d.TryGetValue(key, out v) ? v as Dictionary<string, object> : null;
        }

        static double Num(Dictionary<string, object> d, string key, double fallback = 0)
        {
            object v;
            if (d == null || !d.TryGetValue(key, out v) || v == null) return fallback;
            try { return Convert.ToDouble(v, CultureInfo.InvariantCulture); } catch { return fallback; }
        }

        /// <summary>« dans 1 h 25 », « jeudi à 00:59 »…</summary>
        public static string When(DateTime? t)
        {
            if (t == null) return "";
            var left = t.Value - DateTime.Now;
            if (left.TotalMinutes <= 1) return "d'un instant à l'autre";
            if (left.TotalHours < 1) return "dans " + (int)left.TotalMinutes + " min";
            if (left.TotalHours < 24) return "dans " + (int)left.TotalHours + " h " + left.Minutes.ToString("00");
            return t.Value.ToString("dddd 'à' HH:mm", CultureInfo.GetCultureInfo("fr-FR"));
        }
    }

    partial class Dock
    {
        // ================================================================== Limite Claude (dans le dock)

        const double ClaudeWidth = 132;
        Border claudeFill5, claudeFill7;
        TextBlock claudePct5, claudePct7;
        FrameworkElement claudeBox;
        Border claudeLogoHost;
        const double ClaudeBar = 40;

        FrameworkElement MakeClaude()
        {
            var g = new Grid { Width = ClaudeWidth, Height = Slot, Background = Brushes.Transparent };
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(34) });
            g.ColumnDefinitions.Add(new ColumnDefinition());
            claudeLogoHost = new Border { Width = 28, Height = 28, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
            g.Children.Add(claudeLogoHost);
            var rows = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(2, 0, 4, 0) };
            Grid.SetColumn(rows, 1);
            rows.Children.Add(ClaudeRow("5 h", out claudeFill5, out claudePct5));
            rows.Children.Add(ClaudeRow("7 j", out claudeFill7, out claudePct7));
            ((FrameworkElement)rows.Children[1]).Margin = new Thickness(0, 7, 0, 0);
            g.Children.Add(rows);
            claudeBox = g;
            UpdateClaude();
            return g;
        }

        /// <summary>Le logo de Claude : une étoile de rayons orange, de longueurs légèrement inégales.</summary>
        static FrameworkElement ClaudeLogo(double size)
        {
            double[] len = { 1, .86, .97, .82, 1, .9, .95, .84, 1, .88, .96, .83 };
            double c = size / 2, w = size * 0.095;
            var geo = new StreamGeometry();
            using (var ctx = geo.Open())
            {
                for (int i = 0; i < len.Length; i++)
                {
                    double a = 2 * Math.PI * i / len.Length - Math.PI / 2 + 0.13;
                    double r = (c - w / 2) * len[i];
                    double dx = Math.Cos(a), dy = Math.Sin(a);
                    ctx.BeginFigure(new Point(c + dx * size * .09, c + dy * size * .09), false, false);
                    ctx.LineTo(new Point(c + dx * r, c + dy * r), true, false);
                }
            }
            geo.Freeze();
            return new System.Windows.Shapes.Path
            {
                Data = geo, Width = size, Height = size,
                Stroke = new SolidColorBrush(Color.FromRgb(217, 119, 87)), StrokeThickness = w,
                StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round,
                HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center
            };
        }

        FrameworkElement ClaudeRow(string label, out Border fill, out TextBlock pct)
        {
            var sub = new SolidColorBrush(Color.FromArgb(150, P.Ink.R, P.Ink.G, P.Ink.B));
            var row = new Grid();
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(22) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(ClaudeBar) });
            row.ColumnDefinitions.Add(new ColumnDefinition());
            row.Children.Add(new TextBlock { Text = label, Foreground = sub, FontSize = 11, VerticalAlignment = VerticalAlignment.Center });

            fill = new Border { Height = 5, CornerRadius = new CornerRadius(2.5), HorizontalAlignment = HorizontalAlignment.Left, Width = 0 };
            var track = new Grid { Height = 5, VerticalAlignment = VerticalAlignment.Center };
            track.Children.Add(new Border { CornerRadius = new CornerRadius(2.5), Background = new SolidColorBrush(Color.FromArgb(46, P.Ink.R, P.Ink.G, P.Ink.B)) });
            track.Children.Add(fill);
            Grid.SetColumn(track, 1);
            row.Children.Add(track);

            pct = new TextBlock
            {
                Foreground = new SolidColorBrush(P.Ink), FontSize = 11.5, FontWeight = FontWeights.SemiBold,
                HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Center
            };
            Grid.SetColumn(pct, 2);
            row.Children.Add(pct);
            return row;
        }

        void UpdateClaude()
        {
            if (claudeBox == null) return;
            SetClaudeRow(claudeFill5, claudePct5, ClaudeUsage.Session);
            SetClaudeRow(claudeFill7, claudePct7, ClaudeUsage.Week);
            claudeBox.Opacity = ClaudeUsage.Stale ? .45 : 1;
            if (ClaudeUsage.Logo != null)
            {
                if (!(claudeLogoHost.Child is Image))
                {
                    var img = new Image { Source = ClaudeUsage.Logo, Width = 25, Height = 25 };
                    RenderOptions.SetBitmapScalingMode(img, BitmapScalingMode.HighQuality);
                    claudeLogoHost.Child = img;
                }
            }
            else if (claudeLogoHost.Child == null) claudeLogoHost.Child = ClaudeLogo(24);

            var tip = new StringBuilder("Limite Claude");
            if (ClaudeUsage.Session >= 0) tip.Append("\nSession de 5 h : " + Math.Round(ClaudeUsage.Session) + " %" + Reset(ClaudeUsage.SessionReset));
            if (ClaudeUsage.Week >= 0) tip.Append("\nSemaine : " + Math.Round(ClaudeUsage.Week) + " %" + Reset(ClaudeUsage.WeekReset));
            if (ClaudeUsage.Stale) tip.Append("\n" + (ClaudeUsage.Problem ?? "Chiffres pas encore lus") + ".");
            else tip.Append("\nChiffres de Claude Code, " + ClaudeUsage.Updated.ToString(ClaudeUsage.Updated.Date == DateTime.Today ? "'à' HH:mm" : "'le' d/MM 'à' HH:mm"));
            tip.Append("\nClic : actualiser");
            claudeBox.ToolTip = tip.ToString();
        }

        static string Reset(DateTime? t) { return t == null ? "" : ", remise à zéro " + ClaudeUsage.When(t); }

        void SetClaudeRow(Border fill, TextBlock pct, double value)
        {
            if (value < 0) { fill.Width = 0; pct.Text = "–"; return; }
            double v = Math.Max(0, Math.Min(100, value));
            fill.Width = Math.Max(v > 0 ? 3 : 0, ClaudeBar * v / 100);
            // Bleu tant qu'il reste de la marge, orange à partir de 75 %, rouge à partir de 90 %.
            Color c = v >= 90 ? Color.FromRgb(255, 69, 58) : v >= 75 ? Color.FromRgb(255, 159, 10) : P.Accent;
            fill.Background = new SolidColorBrush(c);
            pct.Text = Math.Round(v) + "%";
        }

        void OnClaudeChanged()
        {
            UpdateClaude();
            bool shown = items.Any(i => i.Kind == ItemKind.Claude);
            if (shown != (cfg.DockClaude && ClaudeUsage.Available)) Refresh();
        }
    }
}
