using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Security.Cryptography;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Media.Imaging;
using System.Windows.Media.Media3D;

namespace Galet
{
    /// <summary>
    /// Fond « scène » de Wallpaper Engine affiché par Galet : les images de la scène, ses textes vivants
    /// (heure, jour, date calculés par les scripts de l'auteur) et deux effets d'animation courants
    /// (feuillage qui bouge, nuages qui dérivent). Le reste (particules, son, autres effets) est ignoré.
    /// </summary>
    sealed class Scene : IDisposable
    {
        public int Width = 1920, Height = 1080;
        /// <summary>Image fixe de la scène (sans les textes) : fond Windows de secours et verre du dock.</summary>
        public BitmapSource Still;
        /// <summary>Vrai si la scène a un effet animé : elle est alors redessinée 30 fois par seconde.</summary>
        public bool Animated;
        public string Title;

        abstract class Layer { public Matrix World; public double Alpha = 1; }

        sealed class ImageLayer : Layer
        {
            public BitmapSource Bitmap;
            public double W, H;
            public BitmapSource SwayMask, CloudMask;
            public bool Sway, Cloud;
            public double SwayStrength = 0.4, SwaySpeed = 5, SwayPhase = 0.5, SwayScale = 0.05, SwayRatio = 0.3, SwayDirection;
            public double CloudAmount = 0.1, CloudDirection = Math.PI / 2, CloudSpeed = 0.02, CloudScale = 2, CloudScaleX = 0.5;
        }

        sealed class TextLayer : Layer
        {
            public Typeface Font;
            public double Em;
            public Color Color;
            public string HAlign = "center", VAlign = "center";
            public Size Box, Pad;
            public double Blur;
            public int Script = -1;
            public string Value = "";
        }

        readonly List<Layer> layers = new List<Layer>();
        readonly List<SceneView> views = new List<SceneView>();
        SceneScripts scripts;
        readonly Stopwatch clock = Stopwatch.StartNew();
        int lastSecond = -1;
        static BitmapSource noise, white;

        // ================================================================== Chargement

        public static Scene Load(string file)
        {
            var pkg = ScenePackage.Open(file);
            var root = pkg.ReadJson(pkg.SceneFile) as Dictionary<string, object>;
            if (root == null) throw new InvalidDataException("Scène illisible (scene.json absent du paquet).");
            var s = new Scene { Title = pkg.Title };
            s.scripts = new SceneScripts(pkg.UserProperties);

            var general = ScenePackage.Get(root, "general") as Dictionary<string, object>;
            var ortho = ScenePackage.Get(general, "orthogonalprojection") as Dictionary<string, object>;
            bool sized = false;
            if (ortho != null)
            {
                int w = ToInt(ScenePackage.Get(ortho, "width")), h = ToInt(ScenePackage.Get(ortho, "height"));
                if (w >= 16 && h >= 16 && w <= 16384 && h <= 16384) { s.Width = w; s.Height = h; sized = true; }
            }

            var objects = ScenePackage.Get(root, "objects") as object[] ?? new object[0];
            var byId = new Dictionary<int, Dictionary<string, object>>();
            foreach (var o in objects)
            {
                var d = o as Dictionary<string, object>;
                if (d != null && d.ContainsKey("id")) byId[ToInt(d["id"])] = d;
            }

            // Scène sans taille déclarée : celle de sa première image.
            if (!sized)
                foreach (var o in objects)
                {
                    var d = o as Dictionary<string, object>;
                    string model = ScenePackage.Get(d, "image") as string;
                    var bmp = model != null ? pkg.Texture(pkg.TextureOfModel(model)) : null;
                    if (bmp != null) { s.Width = bmp.PixelWidth; s.Height = bmp.PixelHeight; break; }
                }

            foreach (var o in objects)
            {
                var d = o as Dictionary<string, object>;
                if (d == null || !s.Visible(pkg, d, byId, 0)) continue;
                try
                {
                    if (d.ContainsKey("image")) s.AddImage(pkg, d, byId);
                    else if (d.ContainsKey("text")) s.AddText(pkg, d, byId);
                }
                catch (Exception ex) { Log.Write("Élément de scène « " + ScenePackage.Get(d, "name") + " » ignoré : " + ex.Message); }
            }
            if (s.layers.Count == 0) { s.Dispose(); throw new InvalidDataException("Cette scène ne contient aucune image que Galet sache afficher."); }
            s.MakeStill();
            return s;
        }

        bool Visible(ScenePackage pkg, Dictionary<string, object> d, Dictionary<int, Dictionary<string, object>> byId, int depth)
        {
            object v = Resolve(pkg, ScenePackage.Get(d, "visible"));
            if (v is bool && !(bool)v) return false;
            Dictionary<string, object> parent;
            if (depth < 32 && d.ContainsKey("parent") && byId.TryGetValue(ToInt(d["parent"]), out parent)) return Visible(pkg, parent, byId, depth + 1);
            return true;
        }

        /// <summary>Une valeur peut dépendre d'un réglage de l'auteur : { "user": "nom", "value": défaut }.</summary>
        static object Resolve(ScenePackage pkg, object v)
        {
            var d = v as Dictionary<string, object>;
            if (d == null) return v;
            object user = ScenePackage.Get(d, "user");
            string name = user as string, condition = null;
            var ud = user as Dictionary<string, object>;
            if (ud != null) { name = ScenePackage.Get(ud, "name") as string; condition = Convert.ToString(ScenePackage.Get(ud, "condition"), CultureInfo.InvariantCulture); }
            object set;
            if (name != null && pkg.UserProperties.TryGetValue(name, out set) && set != null)
            {
                if (ud != null && ud.ContainsKey("condition")) return string.Equals(Convert.ToString(set, CultureInfo.InvariantCulture), condition, StringComparison.OrdinalIgnoreCase);
                return set;
            }
            return ScenePackage.Get(d, "value");
        }

        static int ToInt(object o)
        {
            try { return Convert.ToInt32(o, CultureInfo.InvariantCulture); } catch { return 0; }
        }

        static double Num(object o, double fallback)
        {
            if (o == null) return fallback;
            try { return o is string ? double.Parse((string)o, CultureInfo.InvariantCulture) : Convert.ToDouble(o, CultureInfo.InvariantCulture); }
            catch { return fallback; }
        }

        static double[] Vec(object o, params double[] fallback)
        {
            var r = (double[])fallback.Clone();
            string text = o as string;
            if (text == null) { if (o != null && fallback.Length > 0 && !(o is Dictionary<string, object>)) for (int i = 0; i < r.Length; i++) r[i] = Num(o, r[i]); return r; }
            var parts = text.Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);
            for (int i = 0; i < r.Length && i < parts.Length; i++) r[i] = Num(parts[i], r[i]);
            return r;
        }

        /// <summary>Position d'un élément dans la scène (repère de Wallpaper Engine : origine en bas à gauche, y vers le haut).</summary>
        static Matrix WorldOf(ScenePackage pkg, Dictionary<string, object> d, Dictionary<int, Dictionary<string, object>> byId, int depth)
        {
            var origin = Vec(Resolve(pkg, ScenePackage.Get(d, "origin")), 0, 0);
            var scale = Vec(Resolve(pkg, ScenePackage.Get(d, "scale")), 1, 1);
            var angles = Vec(Resolve(pkg, ScenePackage.Get(d, "angles")), 0, 0, 0);
            var m = Matrix.Identity;
            m.Scale(scale[0], scale[1]);
            m.Rotate(angles[2] * 180 / Math.PI);
            m.Translate(origin[0], origin[1]);
            Dictionary<string, object> parent;
            if (depth < 32 && d.ContainsKey("parent") && byId.TryGetValue(ToInt(d["parent"]), out parent)) m.Append(WorldOf(pkg, parent, byId, depth + 1));
            return m;
        }

        /// <summary>Passe du repère de la scène à celui de l'écran (y vers le bas), contenu dessiné à l'endroit.</summary>
        Matrix ToScreen(Matrix world)
        {
            var m = new Matrix(1, 0, 0, -1, 0, 0);
            m.Append(world);
            m.Append(new Matrix(1, 0, 0, -1, 0, Height));
            return m;
        }

        void AddImage(ScenePackage pkg, Dictionary<string, object> d, Dictionary<int, Dictionary<string, object>> byId)
        {
            string model = d["image"] as string;
            if (model == null || !pkg.Has(model)) return; // calques utilitaires de l'éditeur : rien à dessiner
            if (Blending(pkg, model) == "additive") return; // halos lumineux : impossibles à mélanger ici
            var bmp = pkg.Texture(pkg.TextureOfModel(model));
            if (bmp == null) return;
            var size = Vec(Resolve(pkg, ScenePackage.Get(d, "size")), bmp.PixelWidth, bmp.PixelHeight);
            var l = new ImageLayer { Bitmap = bmp, W = size[0], H = size[1], World = ToScreen(WorldOf(pkg, d, byId, 0)) };
            l.Alpha = Math.Max(0, Math.Min(1, Num(Resolve(pkg, ScenePackage.Get(d, "alpha")), 1)));

            foreach (var e in ScenePackage.Get(d, "effects") as object[] ?? new object[0])
            {
                var fx = e as Dictionary<string, object>;
                string file = ScenePackage.Get(fx, "file") as string;
                object on = Resolve(pkg, ScenePackage.Get(fx, "visible"));
                if (file == null || on is bool && !(bool)on) continue;
                var passes = ScenePackage.Get(fx, "passes") as object[];
                var pass = passes != null && passes.Length > 0 ? passes[0] as Dictionary<string, object> : null;
                var k = ScenePackage.Get(pass, "constantshadervalues") as Dictionary<string, object> ?? new Dictionary<string, object>();
                var textures = ScenePackage.Get(pass, "textures") as object[];
                string mask = textures != null && textures.Length > 1 ? textures[1] as string : null;
                if (file.Contains("/foliagesway/"))
                {
                    l.Sway = true;
                    l.SwayMask = pkg.Texture(mask);
                    l.SwayStrength = Num(Resolve(pkg, ScenePackage.Get(k, "strength")), l.SwayStrength);
                    l.SwaySpeed = Num(Resolve(pkg, ScenePackage.Get(k, "speeduv")), l.SwaySpeed);
                    l.SwayPhase = Num(Resolve(pkg, ScenePackage.Get(k, "phase")), l.SwayPhase);
                    l.SwayScale = Num(Resolve(pkg, ScenePackage.Get(k, "scale")), l.SwayScale);
                    l.SwayRatio = Num(Resolve(pkg, ScenePackage.Get(k, "ratio")), l.SwayRatio);
                    l.SwayDirection = Num(Resolve(pkg, ScenePackage.Get(k, "scrolldirection")), 0);
                }
                else if (file.Contains("/cloudmotion/"))
                {
                    l.Cloud = true;
                    l.CloudMask = pkg.Texture(mask);
                    l.CloudAmount = Num(Resolve(pkg, ScenePackage.Get(k, "ui_editor_properties_amount")), l.CloudAmount);
                    l.CloudDirection = Num(Resolve(pkg, ScenePackage.Get(k, "ui_editor_properties_direction")), l.CloudDirection);
                    l.CloudSpeed = Num(Resolve(pkg, ScenePackage.Get(k, "ui_editor_properties_speed")), l.CloudSpeed);
                    l.CloudScale = Num(Resolve(pkg, ScenePackage.Get(k, "ui_editor_properties_granularity")), l.CloudScale);
                    l.CloudScaleX = Num(Resolve(pkg, ScenePackage.Get(k, "ui_editor_properties_granularity_horizontal")), l.CloudScaleX);
                }
            }
            if (l.Sway || l.Cloud) Animated = true;
            layers.Add(l);
        }

        static string Blending(ScenePackage pkg, string model)
        {
            try
            {
                var m = pkg.ReadJson(model) as Dictionary<string, object>;
                var mat = pkg.ReadJson(ScenePackage.Get(m, "material") as string ?? "") as Dictionary<string, object>;
                var passes = ScenePackage.Get(mat, "passes") as object[];
                return passes != null && passes.Length > 0 ? ScenePackage.Get(passes[0] as Dictionary<string, object>, "blending") as string : null;
            }
            catch { return null; }
        }

        void AddText(ScenePackage pkg, Dictionary<string, object> d, Dictionary<int, Dictionary<string, object>> byId)
        {
            var l = new TextLayer { World = ToScreen(WorldOf(pkg, d, byId, 0)) };
            l.Alpha = Math.Max(0, Math.Min(1, Num(Resolve(pkg, ScenePackage.Get(d, "alpha")), 1)));
            var rgb = Vec(Resolve(pkg, ScenePackage.Get(d, "color")), 1, 1, 1);
            double bright = Num(Resolve(pkg, ScenePackage.Get(d, "brightness")), 1);
            l.Color = Color.FromRgb(Channel(rgb[0] * bright), Channel(rgb[1] * bright), Channel(rgb[2] * bright));
            l.HAlign = Resolve(pkg, ScenePackage.Get(d, "horizontalalign")) as string ?? "center";
            l.VAlign = Resolve(pkg, ScenePackage.Get(d, "verticalalign")) as string ?? "center";
            var pad = Vec(Resolve(pkg, ScenePackage.Get(d, "padding")), 0, 0);
            var box = Vec(Resolve(pkg, ScenePackage.Get(d, "size")), 0, 0);
            l.Pad = new Size(Math.Max(0, pad[0]), Math.Max(0, pad[1]));
            l.Box = new Size(Math.Max(0, box[0]), Math.Max(0, box[1]));
            l.Font = LoadFont(pkg, Resolve(pkg, ScenePackage.Get(d, "font")) as string);

            object text = ScenePackage.Get(d, "text");
            var td = text as Dictionary<string, object>;
            string script = null;
            if (td != null)
            {
                script = ScenePackage.Get(td, "script") as string;
                l.Value = Convert.ToString(td.ContainsKey("user") ? Resolve(pkg, td) : ScenePackage.Get(td, "value"), CultureInfo.InvariantCulture) ?? "";
            }
            else l.Value = Convert.ToString(text, CultureInfo.InvariantCulture) ?? "";

            // Taille des lettres : la scène donne la boîte du texte d'exemple, on en déduit le corps exact.
            double points = Num(Resolve(pkg, ScenePackage.Get(d, "pointsize")), 32);
            l.Em = points * 3.9;
            double sample = l.Value.Length > 0 && l.Value.IndexOf('\n') < 0 ? Measure(l.Value, l.Font, 100).Width / 100 : 0;
            double room = l.Box.Width - 2 * l.Pad.Width;
            if (sample > 0 && room > 0)
            {
                double em = room / sample;
                if (em > points * 2 && em < points * 7) l.Em = em;
            }

            if (script != null)
            {
                var props = new Dictionary<string, object>();
                var sp = ScenePackage.Get(td, "scriptproperties") as Dictionary<string, object>;
                if (sp != null) foreach (var kv in sp) props[kv.Key] = Resolve(pkg, kv.Value);
                l.Script = scripts.Add(script, props, l.Value);
                l.Value = scripts.Update(l.Script);
            }

            foreach (var e in ScenePackage.Get(d, "effects") as object[] ?? new object[0])
            {
                var fx = e as Dictionary<string, object>;
                string file = ScenePackage.Get(fx, "file") as string ?? "";
                if (!file.Contains("blur")) continue;
                var passes = ScenePackage.Get(fx, "passes") as object[];
                var k = ScenePackage.Get(passes != null && passes.Length > 0 ? passes[0] as Dictionary<string, object> : null, "constantshadervalues") as Dictionary<string, object>;
                l.Blur = Math.Max(0, Math.Min(40, 4 * Vec(Resolve(pkg, ScenePackage.Get(k, "scale")), 1)[0]));
            }
            layers.Add(l);
        }

        static byte Channel(double v) { return (byte)Math.Round(255 * Math.Max(0, Math.Min(1, v))); }

        static readonly Dictionary<string, Typeface> fonts = new Dictionary<string, Typeface>();

        /// <summary>Police fournie par la scène : copiée dans le dossier de Galet (Windows ne charge une police que depuis un fichier).</summary>
        static Typeface LoadFont(ScenePackage pkg, string name)
        {
            var fallback = new Typeface("Segoe UI");
            if (string.IsNullOrEmpty(name)) return fallback;
            try
            {
                byte[] raw = pkg.Read(name);
                if (raw == null)
                {
                    string system = Path.GetFileNameWithoutExtension(name).Replace("systemfont_", "").Replace('_', ' ');
                    return system.Length > 0 ? new Typeface(system) : fallback;
                }
                string ext = Path.GetExtension(name).ToLowerInvariant();
                if (ext != ".otf" && ext != ".ttf" || raw.Length > 40 * 1024 * 1024) return fallback;
                string hash;
                using (var md5 = MD5.Create()) hash = BitConverter.ToString(md5.ComputeHash(raw), 0, 8).Replace("-", "");
                Typeface known;
                if (fonts.TryGetValue(hash, out known)) return known;
                string dir = Path.Combine(GaletConfig.Folder, "scenes", "polices", hash);
                string file = Path.Combine(dir, "police" + ext);
                if (!File.Exists(file) || new FileInfo(file).Length != raw.Length)
                {
                    Directory.CreateDirectory(dir);
                    File.WriteAllBytes(file, raw);
                }
                foreach (var t in Fonts.GetTypefaces(new Uri(file))) { fonts[hash] = t; return t; }
            }
            catch (Exception ex) { Log.Write("Police de scène « " + name + " » : " + ex.Message); }
            return fallback;
        }

        internal static FormattedText Measure(string text, Typeface font, double em)
        {
            return new FormattedText(text ?? "", CultureInfo.InvariantCulture, FlowDirection.LeftToRight, font, em, Brushes.White, 1.0);
        }

        void MakeStill()
        {
            int w = Width, h = Height;
            double fit = Math.Min(1.0, 3840.0 / Math.Max(w, h));
            var dv = new DrawingVisual();
            using (var dc = dv.RenderOpen())
            {
                dc.PushTransform(new ScaleTransform(fit, fit));
                dc.DrawRectangle(Brushes.Black, null, new Rect(0, 0, w, h));
                foreach (var layer in layers)
                {
                    var img = layer as ImageLayer;
                    if (img == null) continue;
                    dc.PushTransform(new MatrixTransform(img.World));
                    dc.PushOpacity(img.Alpha);
                    dc.DrawImage(img.Bitmap, new Rect(-img.W / 2, -img.H / 2, img.W, img.H));
                    dc.Pop(); dc.Pop();
                }
                dc.Pop();
            }
            var rtb = new RenderTargetBitmap(Math.Max(1, (int)(w * fit)), Math.Max(1, (int)(h * fit)), 96, 96, PixelFormats.Pbgra32);
            rtb.Render(dv);
            rtb.Freeze();
            Still = rtb;
        }

        // ================================================================== Affichage

        /// <summary>Une vue par écran : la scène remplit l'écran en gardant ses proportions (centrée, rognée si besoin).</summary>
        public FrameworkElement CreateView(Func<WallCrop> crop)
        {
            var view = new SceneView();
            var canvas = new Canvas { Width = Width, Height = Height, HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top };
            bool shaders = RenderCapability.IsPixelShaderVersionSupported(2, 0) || RenderCapability.IsPixelShaderVersionSupportedInSoftware(2, 0);
            foreach (var layer in layers)
            {
                var il = layer as ImageLayer;
                if (il != null)
                {
                    var img = new Image { Source = il.Bitmap, Width = il.W, Height = il.H, Stretch = Stretch.Fill, Opacity = il.Alpha, SnapsToDevicePixels = true };
                    var m = new Matrix(1, 0, 0, 1, -il.W / 2, -il.H / 2);
                    m.Append(il.World);
                    img.RenderTransform = new MatrixTransform(m);
                    bool animated = shaders && (il.Sway || il.Cloud);
                    // Une image redessinée en continu est mise à l'échelle par la carte graphique ; une image fixe, avec le meilleur filtre.
                    RenderOptions.SetBitmapScalingMode(img, animated ? BitmapScalingMode.Linear : BitmapScalingMode.HighQuality);
                    if (animated)
                    {
                        var fx = new SceneEffect
                        {
                            SwayMask = Brush(il.Sway ? il.SwayMask : null), CloudMask = Brush(il.Cloud ? il.CloudMask : null), Noise = Brush(Noise())
                        };
                        img.Effect = fx;
                        view.Effects.Add(new KeyValuePair<SceneEffect, object>(fx, il));
                    }
                    canvas.Children.Add(img);
                    continue;
                }
                var tl = (TextLayer)layer;
                var text = new SceneText
                {
                    Text = tl.Value, Font = tl.Font, Em = tl.Em, Fill = Frozen(new SolidColorBrush(tl.Color)), HAlign = tl.HAlign, VAlign = tl.VAlign,
                    Box = tl.Box, Pad = tl.Pad, Opacity = tl.Alpha, RenderTransform = new MatrixTransform(tl.World), IsHitTestVisible = false
                };
                if (tl.Blur > 0.2) text.Effect = new BlurEffect { Radius = tl.Blur, KernelType = KernelType.Gaussian, RenderingBias = RenderingBias.Quality };
                view.Texts.Add(new KeyValuePair<SceneText, object>(text, tl));
                canvas.Children.Add(text);
            }

            var root = new Grid { Background = Brushes.Black, ClipToBounds = true };
            root.Children.Add(canvas);
            view.Place = delegate
            {
                double gw = root.ActualWidth, gh = root.ActualHeight;
                if (gw <= 0 || gh <= 0) return;
                var r = WallCrop.Place(crop(), (double)Width / Height, gw, gh);
                double k = r.Width / Width;
                canvas.RenderTransform = new MatrixTransform(k, 0, 0, k, r.X, r.Y);
            };
            root.SizeChanged += delegate { view.Place(); };
            view.Root = root;
            views.Add(view);
            Animate(view);
            return root;
        }

        public void PlaceViews() { foreach (var v in views) v.Place(); }

        public void ReleaseViews() { views.Clear(); }

        static Brush Frozen(Brush b) { b.Freeze(); return b; }

        static Brush Brush(BitmapSource mask)
        {
            if (mask == null)
            {
                if (white == null) { white = BitmapSource.Create(1, 1, 96, 96, PixelFormats.Bgra32, null, new byte[] { 255, 255, 255, 255 }, 4); white.Freeze(); }
                mask = white;
            }
            return Frozen(new ImageBrush(mask) { Stretch = Stretch.Fill });
        }

        const int NoiseSize = 128;

        /// <summary>
        /// Bruit répétable à l'infini (la dernière ligne et la dernière colonne répètent les premières) :
        /// rouge = nuages doux pour la dérive des nuages, vert = grain aléatoire pour décaler le feuillage.
        /// </summary>
        static BitmapSource Noise()
        {
            if (noise != null) return noise;
            int n = NoiseSize, side = n + 1;
            var rnd = new Random(20240817);
            var grain = new double[n * n];
            for (int i = 0; i < grain.Length; i++) grain[i] = rnd.NextDouble();
            var lattice = new double[3][];
            int[] freq = { 4, 8, 16 };
            for (int o = 0; o < 3; o++) { lattice[o] = new double[freq[o] * freq[o]]; for (int i = 0; i < lattice[o].Length; i++) lattice[o][i] = rnd.NextDouble(); }
            var px = new byte[side * side * 4];
            for (int y = 0; y < side; y++)
                for (int x = 0; x < side; x++)
                {
                    int tx = x % n, ty = y % n;
                    double v = 0, weight = 0.5, total = 0;
                    for (int o = 0; o < 3; o++)
                    {
                        int f = freq[o];
                        double fx = (double)tx / n * f, fy = (double)ty / n * f;
                        int x0 = (int)fx, y0 = (int)fy, x1 = (x0 + 1) % f, y1 = (y0 + 1) % f;
                        double ax = fx - x0, ay = fy - y0;
                        ax = ax * ax * (3 - 2 * ax); ay = ay * ay * (3 - 2 * ay);
                        double top = lattice[o][y0 * f + x0] * (1 - ax) + lattice[o][y0 * f + x1] * ax;
                        double bottom = lattice[o][y1 * f + x0] * (1 - ax) + lattice[o][y1 * f + x1] * ax;
                        v += (top * (1 - ay) + bottom * ay) * weight;
                        total += weight;
                        weight /= 2;
                    }
                    v = 0.5 + (v / total - 0.5) * 1.7; // plus de contraste : le bruit couvre presque tout l'intervalle
                    int i = (y * side + x) * 4;
                    px[i] = 0;
                    px[i + 1] = Channel(grain[ty * n + tx]);
                    px[i + 2] = Channel(v);
                    px[i + 3] = 255;
                }
            noise = BitmapSource.Create(side, side, 96, 96, PixelFormats.Bgra32, null, px, side * 4);
            noise.Freeze();
            return noise;
        }

        // ================================================================== Animation

        /// <summary>Appelé par la minuterie du fond : 30 fois par seconde pour une scène animée, 2 fois sinon.</summary>
        public void Tick()
        {
            int second = DateTime.Now.Second;
            if (second != lastSecond)
            {
                lastSecond = second;
                scripts.Tick();
                foreach (var layer in layers)
                {
                    var tl = layer as TextLayer;
                    if (tl == null || tl.Script < 0) continue;
                    string now = scripts.Update(tl.Script);
                    if (now == tl.Value) continue;
                    tl.Value = now;
                    foreach (var v in views)
                        foreach (var t in v.Texts)
                            if (t.Value == tl) { t.Key.Text = now; t.Key.InvalidateVisual(); }
                }
            }
            if (Animated) foreach (var v in views) Animate(v);
        }

        void Animate(SceneView view)
        {
            double t = clock.Elapsed.TotalSeconds;
            foreach (var pair in view.Effects)
            {
                var fx = pair.Key;
                var l = (ImageLayer)pair.Value;
                double aspect = l.Bitmap.PixelWidth / (double)Math.Max(1, l.Bitmap.PixelHeight);

                // Nuages : le bruit défile lentement et décale l'image dans la direction choisie.
                double amount = l.Cloud ? l.CloudAmount : 0, d = l.CloudDirection + Math.PI / 2;
                double scroll = t * l.CloudSpeed;
                fx.C0 = new Point4D(aspect * l.CloudScale * l.CloudScaleX, scroll - Math.Floor(scroll), l.CloudScale, amount);
                fx.C1 = new Point4D(Math.Cos(d), Math.Sin(d), 0, 0);

                // Feuillage : quatre ondes de vitesses différentes, additionnées ici pour que la carte graphique
                // n'ait qu'un sinus et un cosinus à calculer par pixel (et que la précision tienne des semaines).
                double amp = l.Sway ? l.SwayStrength * l.SwayStrength * 0.005 : 0;
                double c = Math.Cos(l.SwayDirection), s = Math.Sin(l.SwayDirection), a = Math.Max(0.01, aspect * l.SwayRatio);
                fx.C2 = new Point4D(l.SwayScale * 256.0 / NoiseSize, l.SwayPhase, amp, 0);
                fx.C3 = new Point4D(10 * c + 5 * s, -10 * s + 5 * c, c / a - s * a, s / a + c * a);
                double[] fast = { 1, -0.16161616, 0.0083333, -0.00019841 }, slow = { -0.5, 0.041666666, -0.0013888889, 0.000024801587 };
                double kx = 0, ky = 0, kz = 0, kw = 0;
                for (int i = 0; i < 4; i++)
                {
                    double p = l.SwaySpeed * t * fast[i], q = 0.4 + l.SwaySpeed * t * slow[i];
                    kx += Math.Cos(p); ky += Math.Sin(p); kz += Math.Cos(q); kw += Math.Sin(q);
                }
                fx.C4 = new Point4D(kx, ky, kz, kw);
                fx.C5 = new Point4D(NoiseSize / (NoiseSize + 1.0), 0.5 / (NoiseSize + 1.0), 0, 0);
            }
        }

        public void Dispose()
        {
            views.Clear();
            if (scripts != null) { scripts.Dispose(); scripts = null; }
        }
    }

    sealed class SceneView
    {
        public FrameworkElement Root;
        public Action Place;
        public readonly List<KeyValuePair<SceneEffect, object>> Effects = new List<KeyValuePair<SceneEffect, object>>();
        public readonly List<KeyValuePair<SceneText, object>> Texts = new List<KeyValuePair<SceneText, object>>();
    }

    /// <summary>Texte de scène dessiné en courbes (net à toutes les tailles), centré sur son point d'ancrage.</summary>
    sealed class SceneText : FrameworkElement
    {
        public string Text = "";
        public Typeface Font;
        public double Em = 32;
        public Brush Fill = Brushes.White;
        public string HAlign = "center", VAlign = "center";
        public Size Box, Pad;

        protected override void OnRender(DrawingContext dc)
        {
            if (string.IsNullOrEmpty(Text) || Font == null) return;
            var ft = Scene.Measure(Text, Font, Em);
            const double Wide = 100000;
            double x, y;
            ft.MaxTextWidth = Wide;
            if (HAlign == "left") { ft.TextAlignment = TextAlignment.Left; x = -Box.Width / 2 + Pad.Width; }
            else if (HAlign == "right") { ft.TextAlignment = TextAlignment.Right; x = Box.Width / 2 - Pad.Width - Wide; }
            else { ft.TextAlignment = TextAlignment.Center; x = -Wide / 2; }
            if (VAlign == "top") y = -Box.Height / 2 + Pad.Height;
            else if (VAlign == "bottom") y = Box.Height / 2 - Pad.Height - ft.Height;
            else y = -ft.Height / 2;
            var geometry = ft.BuildGeometry(new Point(x, y));
            if (geometry != null) dc.DrawGeometry(Fill, null, geometry);
        }
    }

    /// <summary>
    /// Effet graphique des scènes (feuillage + nuages), exécuté par la carte graphique. Source HLSL (ps_2_0) :
    ///   n = bruit.r défilant ; décalage = direction × (2n − 1) × quantité × masqueNuages
    ///   uv1 = uv + décalage × masqueNuages(uv + décalage)
    ///   phase = (bruit.v × 2π + uv·coef) × phase ; (s, c) = sincos(phase)
    ///   couleur = image(uv1 + (s·kx + c·ky, s·kz + c·kw) × axes × amplitude × masqueFeuillage)
    /// </summary>
    sealed class SceneEffect : ShaderEffect
    {
        const string Code = "AAL///7/aABDVEFCHAAAAHMBAAAAAv//CgAAABwAAAAAAQAAbAEAAOQAAAACAAEAAQAGAOwAAAAAAAAA/AAAAAIAAAABAAIA7AAAAAAAAAD/AAAAAwACAAEACgAMAQAAAAAAABwBAAADAAAAAQACACABAAAAAAAAMAEAAAIABAABABIA7AAAAAAAAAAyAQAAAwADAAEADgA4AQAAAAAAAEgBAAACAAUAAQAWAOwAAAAAAAAASwEAAAIAAgABAAoA7AAAAAAAAABOAQAAAgADAAEADgDsAAAAAAAAAFIBAAADAAEAAQAGAFwBAAAAAAAAY2RpcgCrq6sBAAMAAQAEAAEAAAAAAAAAY2wAY2xvdWRNYXNrAKurqwQADAABAAEAAQAAAAAAAABpbWcABAAMAAEAAQABAAAAAAAAAGsAbm9pc2UABAAMAAEAAQABAAAAAAAAAG56AHN3AHN3MgBzd2F5TWFzawCrBAAMAAEAAQABAAAAAAAAAHBzXzJfMABNaWNyb3NvZnQgKFIpIEhMU0wgU2hhZGVyIENvbXBpbGVyIDEwLjEAq1EAAAUGAA+gAAAAQAAAgL/bD8lA2w9JwFEAAAUHAA+gg/kiPgAAAD8AAAAAAAAAAFEAAAUIAA+gAQ3QtWELtrerqio7iYiIOVEAAAUJAA+gq6qqvAAAAL4AAIA/AAAAPx8AAAIAAACAAAADsB8AAAIAAACQAAgPoB8AAAIAAACQAQgPoB8AAAIAAACQAggPoB8AAAIAAACQAwgPoAUAAAMAAAOAAADksAIAAKATAAACAAADgAAA5IAEAAAEAAADgAAA5IAFAACgBQBVoAQAAAQAAASAAAAAsAAAAKAAAFWgEwAAAgEAAYAAAKqABQAAAwAABIAAAFWwAACqoBMAAAIBAAKAAACqgAQAAAQBAAOAAQDkgAUAAKAFAFWgQgAAAwEAD4ABAOSAAwjkoEIAAAMCAA+AAADksAII5KAEAAAEAAAEgAEAAIAGAACgBgBVoAUAAAMAAASAAACqgAAA/6AFAAADAAAEgAIAAIAAAKqABAAABAEAA4ABAOSgAACqgAAA5LBCAAADAgAPgAAA5IADCOSgQgAAAwEAD4ABAOSAAgjkoEIAAAMDAA+AAADksAEI5KAFAAADAAABgAIAVYAGAKqgWgAABAAAAYAAAOSwAwDkoAAAAIAFAAADAAABgAAAAIACAFWgBAAABAAAAYAAAACABwAAoAcAVaATAAACAAABgAAAAIAEAAAEAAABgAAAAIAGAKqgBgD/oCUAAAQCAAOAAAAAgAgA5KAJAOSgBQAAAwAAAYACAACABABVoAQAAAQAAAGAAgBVgAQAAKAAAACABQAAAwAACIACAACABAD/oAQAAAQAAAKAAgBVgAQAqqAAAP+ABQAAAwIAAYAAAACAAwCqoAUAAAMCAAKAAABVgAMA/6AFAAADAAADgAAAqoABAOSgBAAABAAAA4AAAOSAAQAAgAAA5LAFAAADAAAEgAMAAIACAKqgBAAABAAAA4ACAOSAAACqgAAA5IBCAAADAAAPgAAA5IAACOSgAQAAAgAID4AAAOSA//8AAA==";
        static readonly PixelShader shader = Make();

        static PixelShader Make()
        {
            var ps = new PixelShader();
            ps.SetStreamSource(new MemoryStream(Convert.FromBase64String(Code)));
            ps.Freeze();
            return ps;
        }

        public static readonly DependencyProperty InputProperty = RegisterPixelShaderSamplerProperty("Input", typeof(SceneEffect), 0);
        public static readonly DependencyProperty SwayMaskProperty = RegisterPixelShaderSamplerProperty("SwayMask", typeof(SceneEffect), 1);
        public static readonly DependencyProperty CloudMaskProperty = RegisterPixelShaderSamplerProperty("CloudMask", typeof(SceneEffect), 2);
        public static readonly DependencyProperty NoiseProperty = RegisterPixelShaderSamplerProperty("Noise", typeof(SceneEffect), 3);
        public static readonly DependencyProperty C0Property = Constant("C0", 0);
        public static readonly DependencyProperty C1Property = Constant("C1", 1);
        public static readonly DependencyProperty C2Property = Constant("C2", 2);
        public static readonly DependencyProperty C3Property = Constant("C3", 3);
        public static readonly DependencyProperty C4Property = Constant("C4", 4);
        public static readonly DependencyProperty C5Property = Constant("C5", 5);

        static DependencyProperty Constant(string name, int register)
        {
            return DependencyProperty.Register(name, typeof(Point4D), typeof(SceneEffect), new UIPropertyMetadata(new Point4D(), PixelShaderConstantCallback(register)));
        }

        public SceneEffect()
        {
            PixelShader = shader;
            UpdateShaderValue(InputProperty);
            UpdateShaderValue(SwayMaskProperty);
            UpdateShaderValue(CloudMaskProperty);
            UpdateShaderValue(NoiseProperty);
            UpdateShaderValue(C0Property); UpdateShaderValue(C1Property); UpdateShaderValue(C2Property);
            UpdateShaderValue(C3Property); UpdateShaderValue(C4Property); UpdateShaderValue(C5Property);
        }

        public Brush Input { get { return (Brush)GetValue(InputProperty); } set { SetValue(InputProperty, value); } }
        public Brush SwayMask { get { return (Brush)GetValue(SwayMaskProperty); } set { SetValue(SwayMaskProperty, value); } }
        public Brush CloudMask { get { return (Brush)GetValue(CloudMaskProperty); } set { SetValue(CloudMaskProperty, value); } }
        public Brush Noise { get { return (Brush)GetValue(NoiseProperty); } set { SetValue(NoiseProperty, value); } }
        public Point4D C0 { get { return (Point4D)GetValue(C0Property); } set { SetValue(C0Property, value); } }
        public Point4D C1 { get { return (Point4D)GetValue(C1Property); } set { SetValue(C1Property, value); } }
        public Point4D C2 { get { return (Point4D)GetValue(C2Property); } set { SetValue(C2Property, value); } }
        public Point4D C3 { get { return (Point4D)GetValue(C3Property); } set { SetValue(C3Property, value); } }
        public Point4D C4 { get { return (Point4D)GetValue(C4Property); } set { SetValue(C4Property, value); } }
        public Point4D C5 { get { return (Point4D)GetValue(C5Property); } set { SetValue(C5Property, value); } }
    }
}
