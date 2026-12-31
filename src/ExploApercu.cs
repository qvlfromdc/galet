using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Path = System.IO.Path;

namespace Galet
{
    /// <summary>La colonne de droite : l'image du fichier choisi, ses infos, la lecture sur place et les actions.</summary>
    partial class ExploFenetre
    {
        StackPanel pv; ExploItem pvItem; Grid stage; MediaElement media; bool playing;
        TextBlock playGlyph; Border seek; Grid seekRow; DispatcherTimer seekTimer; FrameworkElement playBtn;
        const double Pw = 265;

        FrameworkElement Apercu()
        {
            pv = new StackPanel { Width = Pw, Margin = new Thickness(18, 0, 18, 18), HorizontalAlignment = HorizontalAlignment.Left };
            return new ScrollViewer { Content = pv, Margin = new Thickness(0, 58, 0, 0), VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Focusable = false };
        }

        StackPanel infos;
        TextBlock Info(string name, string value)
        {
            var g = new Grid { Height = 36 };
            g.Children.Add(new Border { BorderBrush = Line, BorderThickness = new Thickness(0, 1, 0, 0) });
            g.Children.Add(T(name, 12.5, Faint));
            var v = T(value, 12.5, Ink); v.HorizontalAlignment = HorizontalAlignment.Right; v.MaxWidth = 170; if (value.Length > 24) v.ToolTip = value;
            g.Children.Add(v); infos.Children.Add(g); return v;
        }

        void ShowPreview()
        {
            if (pv == null) return;
            var one = selected.Count == 1 ? selected.First() : null;
            if (one != null && one == pvItem && media != null) return; // on ne coupe pas une lecture en cours
            StopMedia();
            pvItem = one; pv.Children.Clear(); infos = new StackPanel { Margin = new Thickness(0, 14, 0, 0) };
            if (!PreviewShown) return;
            if (one == null)
            {
                bool many = selected.Count > 1;
                var l = many ? selected.ToList() : all;
                ImageSource ic = many ? selected.Select(x => x.Icon).FirstOrDefault(x => x != null) : ExploImages.Icon(here.Path == ExploData.Recents ? "recents" : "lieu" + here.Path, here.Path == ExploData.Recents ? "shell:::{679f85cb-0220-4080-b29b-5540cc05aab6}" : here.Path);
                Stage(149); if (ic != null) stage.Children.Add(Img(ic, 72));
                pv.Children.Add(Mg(T(many ? selected.Count + " sélectionnés" : here.Query != "" ? "Résultats" : ExploData.FolderName(here.Path), 20, Ink, true), 0, 14, 0, 0));
                pv.Children.Add(infos);
                int d = l.Count(x => x.IsDir), n = l.Count - d;
                if (d > 0) Info("Dossiers", d.ToString());
                if (n > 0) { Info("Fichiers", n.ToString()); Info("Taille des fichiers", ExploData.SizeText(l.Where(x => !x.IsDir).Sum(x => x.Size))); }
                if (many) Buttons(null);
                return;
            }
            var it = one;
            bool pic = it.IsVideo || it.IsImage;
            Stage(149);
            var holder = new Border { CornerRadius = new CornerRadius(14) }; stage.Children.Add(holder);
            var icon = Img(it.Icon, 72); if (!pic) stage.Children.Add(icon);
            if (it.IsVideo || it.IsAudio)
            {
                playGlyph = G(0xF5B0, 16, B("#161618")); playGlyph.Margin = new Thickness(2, 0, 0, 0);
                var pb = Btn(playGlyph, B("#E6ECEBE8"), Brushes.White, 22, "Lire", TogglePlay); pb.Width = pb.Height = 44; pb.HorizontalAlignment = HorizontalAlignment.Center; pb.VerticalAlignment = VerticalAlignment.Center;
                if (it.IsAudio) { icon.VerticalAlignment = VerticalAlignment.Center; icon.Opacity = .35; }
                stage.Children.Add(playBtn = pb);
            }
            var tt = T(it.Title, 20, Ink, true); tt.TextWrapping = TextWrapping.Wrap; tt.MaxHeight = 56;
            pv.Children.Add(Mg(tt, 0, 14, 0, 0));
            string type = it.IsDir ? "Dossier" : ExploData.TypeName(it.Path);
            pv.Children.Add(Mg(T(it.Stamped ? it.Name : type, 12.5, Faint), 0, 3, 0, 0));
            pv.Children.Add(infos);
            TextBlock dur = it.IsVideo || it.IsAudio ? Info("Durée", it.Seconds > 0 ? it.Duration : "") : null;
            var size = Info(it.IsDir ? "Contient" : "Taille", it.IsDir ? "" : ExploData.SizeText(it.Size));
            TextBlock dim = pic ? Info("Dimensions", "") : null;
            Info("Date", it.Date.ToString("d MMM yyyy, HH:mm", ExploData.Fr));
            if (!CanWrite) Info("Dans", Where(it.Path));
            Buttons(it);

            Func<bool> still = () => pvItem == it;
            var first = pic ? (it.Thumb ?? ExploImages.Cached(it, 256)) as BitmapSource : null;
            if (first != null) Fill(holder, first);
            ExploImages.Do(delegate
            {
                var th = pic ? ExploImages.Thumb(it, 512) : null; var ic = it.Icon ?? ExploImages.Icon(it);
                string dm = pic && !it.Online ? ExploImages.Dimensions(it) : null;
                double sec = dur != null && it.Seconds == 0 && !it.Online ? ExploImages.Seconds(it) : it.Seconds;
                string inside = null;
                if (it.IsDir) try { var a = ExploData.List(it.Path); inside = a.Count == 0 ? "Rien, il est vide" : Describe(a); } catch { inside = "Accès refusé"; }
                Dispatcher.BeginInvoke(new Action(delegate
                {
                    if (!still()) return;
                    if (th != null) Fill(holder, th); else if (first == null && pic) { icon.Source = ic; if (icon.Parent == null) stage.Children.Insert(1, icon); }
                    else if (icon.Source == null) icon.Source = ic;
                    if (dim != null) { if (string.IsNullOrEmpty(dm)) Drop(dim); else dim.Text = dm; }
                    if (dur != null) { if (sec > 0) { it.Seconds = sec; dur.Text = it.Duration; } else Drop(dur); }
                    if (inside != null) size.Text = inside;
                }));
            }, still);
        }
        void Drop(TextBlock info) { infos.Children.Remove((UIElement)info.Parent); }

        void Stage(double h) { stage = new Grid { Height = h }; stage.Children.Add(new Border { Background = dark ? Card : Ctl, CornerRadius = new CornerRadius(14) }); pv.Children.Add(stage); }

        void Fill(Border holder, BitmapSource b)
        {
            bool small = b.PixelWidth < Pw * .8 && b.PixelHeight < 149;
            if (!small) stage.Height = Math.Max(110, Math.Min(280, Math.Round(Pw * b.PixelHeight / b.PixelWidth)));
            var br = new ImageBrush(b) { Stretch = small ? Stretch.None : (double)b.PixelHeight / b.PixelWidth > 280 / Pw ? Stretch.Uniform : Stretch.UniformToFill };
            RenderOptions.SetBitmapScalingMode(br, BitmapScalingMode.HighQuality);
            holder.Background = br; holder.CornerRadius = new CornerRadius(br.Stretch == Stretch.UniformToFill ? 14 : 0);
        }

        void Buttons(ExploItem it)
        {
            var open = Btn(T("Ouvrir", 13.5, OnFill, true), Ink, dark ? Brushes.White : B("#3A3A40"), 20, "Ouvrir", OpenSelected);
            open.Height = 40; open.Margin = new Thickness(0, 14, 0, 0); pv.Children.Add(open);
            var row = new System.Windows.Controls.Primitives.UniformGrid { Rows = 1, Margin = new Thickness(-6, 16, -6, 0) };
            Action<string, int, Brush, Action> add = (name, g, c, a) =>
            {
                var b = Btn(G(g, 15, c), dark ? Card : Ctl, CtlHot, 20, name, a); b.Width = b.Height = 40;
                var s = new StackPanel(); s.Children.Add(b); var t = T(name, 11.5, Sub); t.HorizontalAlignment = HorizontalAlignment.Center; s.Children.Add(Mg(t, 0, 6, 0, 0)); row.Children.Add(s);
            };
            add("Partager", 0xE72D, Blue, ShareSelected);
            add("Copier", 0xE8C8, Blue, delegate { CopySelected(false); });
            if (it != null) add("Renommer", 0xE8AC, Blue, delegate { BeginRename(it); });
            add("Supprimer", 0xE74D, Red, DeleteSelected);
            pv.Children.Add(row);
        }

        // ---------------------------------------------------------------- lecture sur place
        void TogglePlay()
        {
            var it = pvItem;
            if (it == null || playBtn == null || !(it.IsVideo || it.IsAudio)) return;
            if (!PreviewShown || it.Online) { OpenItem(it); return; }
            if (media != null)
            {
                if (playing) media.Pause(); else { if (media.NaturalDuration.HasTimeSpan && media.Position >= media.NaturalDuration.TimeSpan) media.Position = TimeSpan.Zero; media.Play(); }
                Playing(!playing); return;
            }
            var m = new MediaElement { LoadedBehavior = MediaState.Manual, UnloadedBehavior = MediaState.Close, Volume = .5, ScrubbingEnabled = true, Stretch = Stretch.UniformToFill, IsHitTestVisible = false, Source = new Uri(it.Path) };
            media = m;
            m.MediaFailed += (s, e) => { if (media != m) return; StopMedia(); OpenItem(it); }; // format que Windows ne lit pas ici : l'appli habituelle s'en charge
            m.MediaEnded += delegate { if (media == m) Playing(false); };
            if (it.IsVideo)
            {
                var g = new RectangleGeometry(new Rect(0, 0, Pw, stage.Height), 14, 14); m.Clip = g;
                stage.Children.Insert(stage.Children.IndexOf((UIElement)playBtn), m);
            }
            else stage.Children.Insert(0, m);
            seekRow = new Grid { Height = 18, Margin = new Thickness(0, 6, 0, -8), Background = Brushes.Transparent, Cursor = Cursors.Hand };
            seekRow.Children.Add(new Border { Height = 4, CornerRadius = new CornerRadius(2), Background = Track });
            seekRow.Children.Add(seek = new Border { Height = 4, CornerRadius = new CornerRadius(2), Background = Ink, HorizontalAlignment = HorizontalAlignment.Left, Width = 0 });
            MouseEventHandler to = (s, e) => { if (e.LeftButton == MouseButtonState.Pressed && m.NaturalDuration.HasTimeSpan) { m.Position = TimeSpan.FromSeconds(m.NaturalDuration.TimeSpan.TotalSeconds * Math.Max(0, Math.Min(1, e.GetPosition(seekRow).X / Pw))); Progress(); } };
            var row = seekRow;
            row.MouseLeftButtonDown += (s, e) => { row.CaptureMouse(); to(s, e); e.Handled = true; }; row.MouseMove += to; row.MouseLeftButtonUp += delegate { row.ReleaseMouseCapture(); };
            pv.Children.Insert(1, seekRow);
            if (seekTimer == null) { seekTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(100) }; seekTimer.Tick += delegate { Progress(); }; }
            m.Play(); Playing(true);
        }
        void Progress() { if (media != null && media.NaturalDuration.HasTimeSpan && media.NaturalDuration.TimeSpan.TotalSeconds > 0) seek.Width = Math.Min(Pw, Pw * media.Position.TotalSeconds / media.NaturalDuration.TimeSpan.TotalSeconds); }
        void Playing(bool on)
        {
            playing = on; playGlyph.Text = on ? "\uF8AE" : "\uF5B0"; playGlyph.Margin = new Thickness(on ? 0 : 2, 0, 0, 0);
            if (on) seekTimer.Start(); else { seekTimer.Stop(); Progress(); }
            stage.Background = Brushes.Transparent; stage.MouseEnter -= Shows; stage.MouseLeave -= Shows; stage.MouseEnter += Shows; stage.MouseLeave += Shows; Shows(null, null);
        }
        // Le bouton s'efface pendant la lecture et revient au survol
        void Shows(object s, MouseEventArgs e) { if (playBtn != null) playBtn.Opacity = playing && !stage.IsMouseOver ? 0 : 1; }

        void StopMedia()
        {
            if (media == null) return;
            var m = media; media = null; seekTimer.Stop(); playing = false;
            try { m.Stop(); m.Close(); m.Source = null; } catch { }
            if (stage != null) stage.Children.Remove(m);
            if (seekRow != null && pv != null) pv.Children.Remove(seekRow);
            if (playBtn != null) { playBtn.Opacity = 1; playGlyph.Text = "\uF5B0"; playGlyph.Margin = new Thickness(2, 0, 0, 0); }
        }
    }
}
