using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Microsoft.Win32;
using Path = System.IO.Path;

namespace Galet
{
    /// <summary>
    /// Bibliothèque de fonds d'écran : grille de vignettes, panneau de détails, recherche, filtres,
    /// ajout par bouton ou glisser-déposer. Double-clic ou « Appliquer » pour changer de fond.
    /// </summary>
    partial class LauncherWindow
    {
        static readonly string[] VideoExt = { ".mp4", ".m4v", ".mov", ".wmv", ".avi", ".mkv", ".webm" };
        static readonly string[] ImageExt = { ".jpg", ".jpeg", ".png", ".bmp", ".webp", ".jfif", ".tif", ".tiff" };

        const double ThumbW = 154, ThumbH = 102;

        string selected;
        readonly Dictionary<string, ImageSource> thumbs = new Dictionary<string, ImageSource>(StringComparer.OrdinalIgnoreCase);
        readonly Dictionary<string, Image> thumbSlots = new Dictionary<string, Image>(StringComparer.OrdinalIgnoreCase);
        readonly HashSet<string> thumbsAsked = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        int pendingThumbs;

        static bool IsSupported(string f)
        {
            string ext = Path.GetExtension(f ?? "").ToLowerInvariant();
            return ext == ".gif" || VideoExt.Contains(ext) || ImageExt.Contains(ext) || ScenePackage.IsSceneFile(f);
        }

        static string KindOf(string f)
        {
            string ext = Path.GetExtension(f ?? "").ToLowerInvariant();
            return VideoExt.Contains(ext) ? "video" : ext == ".gif" ? "gif" : ScenePackage.IsSceneFile(f) ? "scene" : "image";
        }

        static string KindLabel(string k) { return k == "video" ? "Vidéo" : k == "gif" ? "GIF" : k == "scene" ? "Scène animée" : "Image"; }
        static string KindGlyph(string k) { return k == "video" ? "" : k == "gif" ? "" : ""; }

        // ================================================================== Câblage

        /// <summary>La sélection de Galet. Ces fonds ne peuvent pas être livrés avec l'appli (usage personnel seulement) :
        /// chacun s'ouvre sur sa page, et Galet propose de le mettre dès qu'il est téléchargé.</summary>
        static readonly string[][] Picks =
        {
            new[] { "Katana noir et blanc", "minimalist-black-and-white-katana-live-wallpaper-hwa6" },
            new[] { "Épée bleue dans les fleurs", "blue-sword-in-flower-field-live-wallpaper-spvq" },
            new[] { "Yeux roses", "glowing-pink-eyes-live-wallpaper-4m8q" },
            new[] { "Porsche à la plage", "porsche-on-sunny-beach-live-wallpaper-hdhg" },
            new[] { "Bison dans la prairie", "grazing-bison-in-prairie-live-wallpaper-2eth" },
            new[] { "Golden Gate", "golden-gate-bridge-san-francisco-live-wallpaper-6wct" },
            new[] { "Tramway, jour, nuit et pluie", "tram-window-day-night-rain_hx7y" }
        };

        void OpenSite(string page, bool one)
        {
            try
            {
                Process.Start(new ProcessStartInfo("https://www.desktophut.com/" + page) { UseShellExecute = true });
                if (one) Toast("Télécharge-le : Galet te proposera de le mettre");
            }
            catch (Exception ex) { Log.Write("Chercher un fond : " + ex.Message); Toast("Impossible d'ouvrir le navigateur", false); }
        }

        void WireLibrary()
        {
            El<Button>("BtnAddWallpaper").Click += delegate { AddWallpapersFromDialog(); };
            El<Button>("BtnFindWallpaper").Click += delegate
            {
                var menu = new ContextMenu();
                foreach (var w in Picks) { var link = w[1]; menu.Items.Add(Entry("\uE896", w[0], () => OpenSite(link, true))); }
                menu.Items.Add(new Separator());
                menu.Items.Add(Entry("\uE721", "Voir tous les fonds", () => OpenSite("popular-live-wallpapers", false)));
                OpenMenu(menu, El<Button>("BtnFindWallpaper"));
            };
            El<Button>("BtnDisableWallpaper").Click += delegate
            {
                string before = cfg.AnimatedWallpaper;
                // On garde PreviousWallpaper : c'est le dock qui rétablit l'ancien fond.
                cfg.AnimatedWallpaper = null;
                Save();
                if (!GaletRunning && !string.IsNullOrEmpty(cfg.PreviousWallpaper))
                {
                    LiveWallpaperStatic.SetWindowsWallpaper(cfg.PreviousWallpaper);
                    cfg.PreviousWallpaper = null;
                    cfg.Save();
                }
                RefreshLibrary();
                Toast("Fond retiré du bureau", false, "Annuler", () => Apply(before, false));
            };
            El<Button>("BtnApply").Click += delegate { if (selected != null) Apply(selected); };
            El<Button>("BtnMore").Click += delegate { if (selected != null) WallpaperMenu(selected, El<Button>("BtnMore")); };
            var search = El<TextBox>("LibSearch");
            search.TextChanged += delegate
            {
                El<TextBlock>("LibSearchHint").Visibility = search.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
                RefreshLibrary();
            };
            search.PreviewKeyDown += (o, e) => { if (e.Key == Key.Escape) { search.Text = ""; e.Handled = true; } };
            El<Button>("BtnEmpty").Click += delegate
            {
                if (cfg.Library.Count == 0) { AddWallpapersFromDialog(); return; }
                search.Text = "";
            };

            // Glisser-déposer de fichiers sur la fenêtre
            DragEnter += OnDragOver;
            DragOver += OnDragOver;
            DragLeave += delegate { Motion.Hide(El<Grid>("DropOverlay")); };
            Drop += delegate (object s, DragEventArgs e)
            {
                Motion.Hide(El<Grid>("DropOverlay"));
                var files = e.Data.GetData(DataFormats.FileDrop) as string[];
                if (files != null) AddWallpapers(files);
            };
        }

        void OnDragOver(object s, DragEventArgs e)
        {
            var files = e.Data.GetDataPresent(DataFormats.FileDrop) ? e.Data.GetData(DataFormats.FileDrop) as string[] : null;
            bool ok = files != null && files.Any(IsSupported) && modalFrame == null;
            e.Effects = ok ? DragDropEffects.Copy : DragDropEffects.None;
            e.Handled = true;
            if (ok)
            {
                GoTo("Library");
                var over = El<Grid>("DropOverlay");
                if (over.Visibility != Visibility.Visible) Motion.In(over, Motion.Toggle, 0);
            }
        }

        // ================================================================== Ajout / application

        void AddWallpapersFromDialog()
        {
            var all = VideoExt.Concat(new[] { ".gif" }).Concat(ImageExt).Concat(ScenePackage.Ext).Select(x => "*" + x).ToArray();
            var dlg = new OpenFileDialog
            {
                Title = "Ajouter des fonds d'écran à la bibliothèque",
                Filter = "Vidéos, GIF, images et scènes|" + string.Join(";", all) +
                         "|Vidéos|" + string.Join(";", VideoExt.Select(x => "*" + x).ToArray()) +
                         "|GIF animés|*.gif|Images|" + string.Join(";", ImageExt.Select(x => "*" + x).ToArray()) +
                         "|Scènes Wallpaper Engine (zip, pkg)|*.zip;*.pkg",
                InitialDirectory = Environment.GetFolderPath(Environment.SpecialFolder.MyVideos),
                Multiselect = true
            };
            if (dlg.ShowDialog(this) == true) AddWallpapers(dlg.FileNames);
        }

        void AddWallpapers(IEnumerable<string> files)
        {
            int added = 0;
            string last = null, refused = null;
            foreach (var f in files)
            {
                if (!IsSupported(f) || !File.Exists(f)) continue;
                if (KindOf(f) == "scene" && !IsScene(f)) { refused = f; continue; }
                last = f;
                if (cfg.Library.Any(p => string.Equals(p, f, StringComparison.OrdinalIgnoreCase))) continue;
                cfg.Library.Add(f);
                added++;
            }
            if (last == null)
            {
                Toast(refused != null ? "Ce zip ne contient ni scène ni fond web" : "Formats acceptés : vidéos, GIF, images et scènes Wallpaper Engine");
                return;
            }
            cfg.Save();
            selected = last;
            RefreshLibrary();
            Toast(added > 1 ? added + " fonds ajoutés" : added == 1 ? "Fond ajouté" : "Déjà dans la bibliothèque", added > 0);
            RefreshStage();
        }

        /// <summary>Un zip ou un pkg n'est accepté que s'il contient vraiment une scène.</summary>
        static bool IsScene(string file)
        {
            try { ScenePackage.Open(file, true); return true; }
            catch { return false; }
        }

        void Apply(string file, bool undoable = true)
        {
            if (file == null || !File.Exists(file)) { Toast("Fichier introuvable : il a peut-être été déplacé"); return; }
            string before = cfg.AnimatedWallpaper;
            cfg.AnimatedWallpaper = file;
            WallpaperChanged();
            Save();
            RefreshLibrary();
            if (cfg.WallpaperLook) SwitchTheme();
            if (!GaletRunning) Toast("Le fond s’affichera au démarrage du dock");
            else if (undoable) Toast("Fond appliqué", true, "Annuler", delegate
            {
                if (!string.IsNullOrEmpty(before)) { Apply(before, false); return; }
                cfg.AnimatedWallpaper = null; Save(); RefreshLibrary();
            });
        }

        void Remove(string file)
        {
            int at = cfg.Library.FindIndex(p => string.Equals(p, file, StringComparison.OrdinalIgnoreCase));
            if (at < 0) return;
            if (string.Equals(file, cfg.AnimatedWallpaper, StringComparison.OrdinalIgnoreCase)) { Toast("Désactive d’abord ce fond : il est sur ton bureau"); return; }
            cfg.Library.RemoveAt(at);
            cfg.Save();
            if (string.Equals(file, selected, StringComparison.OrdinalIgnoreCase)) selected = null;
            RefreshLibrary();
            RefreshStage();
            Toast("Retiré de la bibliothèque, le fichier est conservé", false, "Annuler", () =>
            {
                cfg.Library.Insert(Math.Min(at, cfg.Library.Count), file);
                cfg.Save();
                selected = file;
                RefreshLibrary();
                RefreshStage();
            });
        }

        void WallpaperMenu(string file, UIElement anchor)
        {
            bool there = File.Exists(file), active = string.Equals(file, cfg.AnimatedWallpaper, StringComparison.OrdinalIgnoreCase);
            var menu = new ContextMenu();
            if (!active) menu.Items.Add(Entry("\uE73E", "Appliquer", () => Apply(file), there));
            if (CanFreeze(file) && string.Equals(file, selected, StringComparison.OrdinalIgnoreCase))
            {
                bool still = WallStill.Of(cfg, file) != null;
                menu.Items.Add(Entry("\uE769", still ? "Figer sur une autre image" : "Figer sur une image", StartFiging));
                if (still) menu.Items.Add(Entry("\uE768", "Réanimer", () => Unfreeze(file)));
            }
            menu.Items.Add(Entry("\uE946", "Détails", () => ShowProperties(file)));
            menu.Items.Add(Entry("\uE838", "Afficher le fichier", () => Process.Start(new ProcessStartInfo("explorer.exe", "/select,\"" + file + "\"") { UseShellExecute = true }), there));
            menu.Items.Add(new Separator());
            menu.Items.Add(Entry("\uE74D", "Retirer de la bibliothèque", () => Remove(file)));
            OpenMenu(menu, anchor);
        }

        void ShowProperties(string file)
        {
            var body = new StackPanel { Margin = new Thickness(0, 6, 0, 0) };
            foreach (var kv in Properties(file)) body.Children.Add(PropRow(kv.Key, kv.Value));
            Ask(NiceName(file), body, false, false, "Fermer");
        }

        // ================================================================== Grille

        /// <summary>Les fonds livrés avec Galet (dossier « fonds » à côté du lanceur) arrivent une fois dans la
        /// bibliothèque ; si on les retire ensuite, ils ne reviennent pas.</summary>
        void AddBundledWallpapers()
        {
            try
            {
                string dir = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "fonds");
                if (!Directory.Exists(dir)) return;
                bool changed = false;
                foreach (var f in Directory.GetFiles(dir).OrderBy(x => x))
                {
                    if (!IsSupported(f)) continue;
                    if (cfg.BundledAdded.Any(p => string.Equals(p, f, StringComparison.OrdinalIgnoreCase))) continue;
                    cfg.BundledAdded.Add(f);
                    if (!cfg.Library.Any(p => SameWallpaper(p, f))) cfg.Library.Insert(0, f);
                    changed = true;
                }
                if (changed) cfg.Save();
            }
            catch { }
        }

        /// <summary>Même fichier, ou copie identique déjà choisie par l'utilisateur : pas de doublon dans la bibliothèque.</summary>
        static bool SameWallpaper(string a, string b)
        {
            if (string.Equals(a, b, StringComparison.OrdinalIgnoreCase)) return true;
            try
            {
                var x = new FileInfo(a);
                return x.Exists && x.Length == new FileInfo(b).Length && File.ReadAllBytes(a).SequenceEqual(File.ReadAllBytes(b));
            }
            catch { return false; }
        }

        void RefreshLibrary()
        {
            if (cfg == null || ui == null) return;
            AddBundledWallpapers();
            // Le fond actuel fait toujours partie de la bibliothèque.
            if (!string.IsNullOrEmpty(cfg.AnimatedWallpaper) &&
                !cfg.Library.Any(p => string.Equals(p, cfg.AnimatedWallpaper, StringComparison.OrdinalIgnoreCase)))
            {
                cfg.Library.Insert(0, cfg.AnimatedWallpaper);
                cfg.Save();
            }

            string q = (El<TextBox>("LibSearch").Text ?? "").Trim();
            var items = cfg.Library
                .Where(p => q.Length == 0 || Path.GetFileNameWithoutExtension(p).IndexOf(q, StringComparison.OrdinalIgnoreCase) >= 0)
                .ToList();

            int total = cfg.Library.Count;
            El<Grid>("SearchBar").Visibility = total > 12 ? Visibility.Visible : Visibility.Collapsed; // inutile tant que tout se voit

            var grid = El<WrapPanel>("LibGrid");
            grid.Children.Clear();
            thumbSlots.Clear();
            if (selected != null && !cfg.Library.Any(p => string.Equals(p, selected, StringComparison.OrdinalIgnoreCase))) selected = null;
            if (selected == null && items.Count > 0)
                selected = items.FirstOrDefault(p => string.Equals(p, cfg.AnimatedWallpaper, StringComparison.OrdinalIgnoreCase)) ?? items[0];
            foreach (var p in items) grid.Children.Add(MakeCard(p));

            bool empty = items.Count == 0;
            El<StackPanel>("LibEmpty").Visibility = empty ? Visibility.Visible : Visibility.Collapsed;
            El<TextBlock>("LibEmptyTitle").Text = total == 0 ? "Aucun fond pour l’instant" : "Aucun résultat";
            El<TextBlock>("LibEmptyText").Text = total == 0 ? "Dépose une vidéo, une image ou un zip dans la fenêtre." : "Essaie un autre mot.";
            El<Button>("BtnEmpty").Content = total == 0 ? "Choisir un fichier" : "Tout afficher";
            ShowDetails();
            QueueStage();
            ReadTones();
        }

        bool tonesRead;

        /// <summary>Les couleurs de tous les fonds sont lues d'avance, en arrière-plan : en changer est ensuite immédiat.</summary>
        void ReadTones()
        {
            if (tonesRead) return;
            tonesRead = true;
            var files = cfg.Library.ToArray();
            var t = new System.Threading.Thread(() => { bool sure; foreach (var f in files) try { WallTones.Of(f, out sure); } catch { } }) { IsBackground = true, Priority = System.Threading.ThreadPriority.BelowNormal };
            t.SetApartmentState(System.Threading.ApartmentState.STA);
            t.Start();
        }

        FrameworkElement MakeCard(string path)
        {
            Func<bool> isSel = () => string.Equals(path, selected, StringComparison.OrdinalIgnoreCase);
            bool missing = !File.Exists(path), active = string.Equals(path, cfg.AnimatedWallpaper, StringComparison.OrdinalIgnoreCase);

            var img = new Image { Stretch = Stretch.UniformToFill, Width = ThumbW, Height = ThumbH };
            RenderOptions.SetBitmapScalingMode(img, BitmapScalingMode.HighQuality);
            var thumb = new Grid { Width = ThumbW, Height = ThumbH, Clip = new RectangleGeometry(new Rect(0, 0, ThumbW, ThumbH), 11, 11) };
            thumb.SetResourceReference(Panel.BackgroundProperty, missing ? "Control" : "Skeleton");
            thumb.Children.Add(img);
            if (missing)
            {
                var note = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
                note.Children.Add(new TextBlock { Text = "\uE7BA", FontFamily = Look.Icons, FontSize = 17, Foreground = (Brush)Resources["SubInk"], HorizontalAlignment = HorizontalAlignment.Center });
                note.Children.Add(new TextBlock { Text = "Introuvable", FontSize = 12.5, Foreground = (Brush)Resources["SubInk"], HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 6, 0, 0) });
                thumb.Children.Add(note);
            }
            else AskThumbnail(path, img);
            if (active) // le fond en cours reste repérable même quand on en regarde un autre
                thumb.Children.Add(new Border
                {
                    Width = 22, Height = 22, CornerRadius = new CornerRadius(11), Background = Brushes.White, Margin = new Thickness(0, 0, 7, 7), HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Bottom,
                    Child = new TextBlock { Text = "\uE73E", FontFamily = Look.Icons, FontSize = 11, Foreground = new SolidColorBrush(Color.FromRgb(22, 22, 21)), HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center }
                });

            var ring = Ringed(thumb, isSel());
            var card = new Border { Child = ring, Margin = new Thickness(0, 0, 4, 4), Background = Brushes.Transparent, Cursor = Cursors.Hand, ToolTip = Path.GetFileNameWithoutExtension(path), Tag = ring };
            HoverRing(card, ring, isSel);
            Action pick = () =>
            {
                if (isSel()) return;
                SaveCrop(); // cadrage en attente sur le fond d'avant
                selected = path;
                foreach (Border other in El<WrapPanel>("LibGrid").Children) ((Border)other.Tag).BorderBrush = Brushes.Transparent;
                ring.BorderBrush = (Brush)Resources["Accent"];
                Sounds.Play(Sounds.Tick);
                ShowDetails();
                RefreshStage();
            };
            card.MouseLeftButtonDown += delegate (object s, MouseButtonEventArgs e)
            {
                if (e.ClickCount == 2) { if (!active) Apply(path); return; }
                pick();
            };
            card.MouseRightButtonUp += delegate (object s, MouseButtonEventArgs e) { pick(); WallpaperMenu(path, null); e.Handled = true; };
            return card;
        }

        /// <summary>Vignettes préparées en arrière-plan : la fenêtre reste fluide, un reflet passe en attendant.</summary>
        void AskThumbnail(string path, Image slot)
        {
            thumbSlots[path] = slot;
            ImageSource known;
            if (thumbs.TryGetValue(path, out known)) { slot.Source = known; return; }
            if (!thumbsAsked.Add(path)) return;
            pendingThumbs++;
            Shimmer();
            thumbWorker.Run(() => Thumbnail(path, (int)ThumbW * 2), src =>
            {
                pendingThumbs--;
                thumbs[path] = src;
                Image now;
                if (src != null && thumbSlots.TryGetValue(path, out now)) { now.Source = src; Motion.To(now, OpacityProperty, 1, Motion.Page, 0); }
                Shimmer();
            });
        }

        // ================================================================== Fond sélectionné

        void ShowDetails()
        {
            bool has = selected != null;
            El<StackPanel>("DetailPanel").Visibility = has ? Visibility.Visible : Visibility.Collapsed;
            if (!has) return;

            bool active = string.Equals(selected, cfg.AnimatedWallpaper, StringComparison.OrdinalIgnoreCase), there = File.Exists(selected);
            El<TextBlock>("DetailName").Text = NiceName(selected);
            bool still = WallStill.Of(cfg, selected) != null;
            El<TextBlock>("DetailType").Text = !there ? "Fichier introuvable" : KindLabel(KindOf(selected)) + (!still ? "" : KindOf(selected) == "gif" ? " figé" : " figée") +
                (active ? screens.Count > 2 ? ", sur tous tes écrans" : screens.Count == 2 ? ", sur tes deux écrans" : ", sur ton écran" : ". Simple aperçu pour l’instant.");
            var apply = El<Button>("BtnApply");
            apply.Visibility = active ? Visibility.Collapsed : Visibility.Visible;
            apply.IsEnabled = there;
            El<Button>("BtnDisableWallpaper").Visibility = active ? Visibility.Visible : Visibility.Collapsed;
            var freeze = El<Button>("BtnFreeze");
            freeze.Visibility = CanFreeze(selected) ? Visibility.Visible : Visibility.Collapsed;
            freeze.IsEnabled = !figing;
            freeze.Content = still ? "Réanimer" : "Figer";
            freeze.ToolTip = still ? "Relancer l’animation" : "Arrêter le fond sur l’image de ton choix";
        }

        FrameworkElement PropRow(string label, string value)
        {
            var g = new Grid { Margin = new Thickness(0, 0, 0, 11) };
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(100) });
            g.ColumnDefinitions.Add(new ColumnDefinition());
            g.Children.Add(new TextBlock { Text = label, FontSize = 13.5, Foreground = (Brush)Resources["SubInk"] });
            var v = new TextBlock { Text = value, FontSize = 13.5, Foreground = (Brush)Resources["Ink"], TextWrapping = TextWrapping.Wrap };
            Grid.SetColumn(v, 1);
            g.Children.Add(v);
            return g;
        }

        static readonly Dictionary<string, string> niceNames = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        /// <summary>Nom lisible d'un fond : le titre écrit dans la scène quand il existe, sinon le nom du fichier.</summary>
        static string NiceName(string file)
        {
            string name;
            if (niceNames.TryGetValue(file, out name)) return name;
            name = Path.GetFileNameWithoutExtension(file);
            if (!File.Exists(file)) return name;
            if (string.Equals(Path.GetDirectoryName(file), Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "fonds"), StringComparison.OrdinalIgnoreCase)) return niceNames[file] = name.Replace("de koi", "de koï"); // livré avec Galet : déjà bien nommé
            try
            {
                string title = KindOf(file) == "scene" ? ScenePackage.Open(file, true).Title : null;
                if (!string.IsNullOrWhiteSpace(title)) name = System.Text.RegularExpressions.Regex.Replace(title.Trim(), @"^\[[^\]]*\]\s*(?=\S)", ""); // sans « [4K] »
            }
            catch { }
            return niceNames[file] = name;
        }

        static IEnumerable<KeyValuePair<string, string>> Properties(string file)
        {
            var list = new List<KeyValuePair<string, string>>();
            if (!File.Exists(file)) { list.Add(new KeyValuePair<string, string>("État", "Fichier introuvable")); return list; }
            var fi = new FileInfo(file);
            string kind = KindOf(file);
            try
            {
                if (kind == "scene")
                {
                    var pkg = ScenePackage.Open(file, true);
                    list.Add(new KeyValuePair<string, string>("Contenu", pkg.IsWeb ? "Fond web : page animée affichée par le moteur d'Edge" : "Scène Wallpaper Engine : effets, particules, heure et date"));
                }
                else if (kind == "video")
                {
                    // Propriétés lues par l'Explorateur Windows (résolution, durée, images/s).
                    dynamic shell = Activator.CreateInstance(Type.GetTypeFromProgID("Shell.Application"));
                    dynamic item = shell.Namespace(fi.DirectoryName).ParseName(fi.Name);
                    object w = item.ExtendedProperty("System.Video.FrameWidth"), h = item.ExtendedProperty("System.Video.FrameHeight");
                    object fps = item.ExtendedProperty("System.Video.FrameRate"), dur = item.ExtendedProperty("System.Media.Duration");
                    if (w != null && h != null) list.Add(new KeyValuePair<string, string>("Définition", w + " × " + h + Quality(Convert.ToInt32(w), Convert.ToInt32(h))));
                    if (fps != null) list.Add(new KeyValuePair<string, string>("Fluidité", Math.Round(Convert.ToDouble(fps) / 1000.0) + " images/s"));
                    if (dur != null)
                    {
                        var ts = TimeSpan.FromTicks(Convert.ToInt64(dur));
                        list.Add(new KeyValuePair<string, string>("Durée", ts.TotalHours >= 1 ? ts.ToString(@"h\:mm\:ss") : ts.ToString(@"m\:ss") + " (en boucle)"));
                    }
                }
                else
                {
                    var dec = BitmapDecoder.Create(new Uri(file), BitmapCreateOptions.DelayCreation | BitmapCreateOptions.IgnoreColorProfile, BitmapCacheOption.None);
                    var f0 = dec.Frames[0];
                    list.Add(new KeyValuePair<string, string>("Définition", f0.PixelWidth + " × " + f0.PixelHeight + Quality(f0.PixelWidth, f0.PixelHeight)));
                    if (kind == "gif") list.Add(new KeyValuePair<string, string>("Images", dec.Frames.Count + " (animation en boucle)"));
                }
            }
            catch { }
            list.Add(new KeyValuePair<string, string>("Taille", fi.Length >= 1048576 ? (fi.Length / 1048576.0).ToString("0.0") + " Mo" : (fi.Length / 1024.0).ToString("0") + " Ko"));
            list.Add(new KeyValuePair<string, string>("Modifié le", fi.LastWriteTime.ToString("d MMM yyyy")));
            list.Add(new KeyValuePair<string, string>("Dossier", fi.DirectoryName));
            return list;
        }

        static string Quality(int w, int h)
        {
            int m = Math.Max(w, h);
            return m >= 3800 ? "  (4K)" : m >= 2500 ? "  (1440p)" : m >= 1900 ? "  (Full HD)" : m >= 1200 ? "  (HD)" : "";
        }

        // ================================================================== Vignettes

        [StructLayout(LayoutKind.Sequential)] struct SIZE { public int cx, cy; }

        [ComImport, Guid("bcc18b79-ba16-442f-80c4-8a59c30c463b"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IShellItemImageFactory { [PreserveSig] int GetImage(SIZE size, int flags, out IntPtr phbm); }

        [DllImport("shell32.dll", CharSet = CharSet.Unicode, PreserveSig = false)]
        static extern void SHCreateItemFromParsingName(string path, IntPtr pbc, [In] ref Guid riid, [MarshalAs(UnmanagedType.Interface)] out IShellItemImageFactory ppv);
        [DllImport("gdi32.dll")] static extern bool DeleteObject(IntPtr h);

        /// <summary>Vignette : images et GIF décodés directement ; vidéos via les miniatures de l'Explorateur Windows.</summary>
        /// <summary>Vignette d'un fond web fait d'une vidéo : copie temporaire de la vidéo, le temps que Windows en tire une image.</summary>
        static ImageSource VideoInZip(string zipFile, string entry, int width)
        {
            string tmp = Path.Combine(Path.GetTempPath(), "galet-" + Guid.NewGuid().ToString("N") + (entry.ToLowerInvariant().EndsWith(".webm") ? ".webm" : ".mp4"));
            try
            {
                using (var zip = new System.IO.Compression.ZipArchive(File.OpenRead(zipFile), System.IO.Compression.ZipArchiveMode.Read))
                using (var src = zip.GetEntry(entry).Open())
                using (var dst = File.Create(tmp)) src.CopyTo(dst);
                return Thumbnail(tmp, width);
            }
            finally { try { File.Delete(tmp); } catch { } }
        }

        static ImageSource Thumbnail(string file, int width)
        {
            try
            {
                if (KindOf(file) == "scene")
                {
                    var light = ScenePackage.Open(file, true);
                    if (light.WebVideo != null) return VideoInZip(file, light.WebVideo, width);
                    return light.Thumbnail(width) ?? ScenePackage.Open(file).Thumbnail(width);
                }
                if (KindOf(file) != "video")
                {
                    var bi = new BitmapImage();
                    bi.BeginInit();
                    bi.CacheOption = BitmapCacheOption.OnLoad;
                    bi.DecodePixelWidth = width;
                    bi.UriSource = new Uri(file);
                    bi.EndInit();
                    bi.Freeze();
                    return bi;
                }
                Guid iid = typeof(IShellItemImageFactory).GUID;
                IShellItemImageFactory factory;
                SHCreateItemFromParsingName(file, IntPtr.Zero, ref iid, out factory);
                IntPtr hbm;
                if (factory.GetImage(new SIZE { cx = width, cy = width * 9 / 16 }, 0x1 /*BIGGERSIZEOK*/, out hbm) != 0 || hbm == IntPtr.Zero) return null;
                try
                {
                    var bs = Imaging.CreateBitmapSourceFromHBitmap(hbm, IntPtr.Zero, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
                    bs.Freeze();
                    return bs;
                }
                finally { DeleteObject(hbm); Marshal.ReleaseComObject(factory); }
            }
            catch { return null; }
        }
    }
}
