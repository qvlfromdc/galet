using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Text;
using System.Web.Script.Serialization;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Galet
{
    /// <summary>
    /// Lecture des fonds « scène » de Wallpaper Engine : un fichier scene.pkg (seul, ou dans le zip
    /// téléchargé avec project.json et une vignette). Le paquet contient scene.json, les textures (.tex),
    /// les polices et les scripts des textes. Ce fichier ne fait que lire : rien n'est exécuté ici.
    /// </summary>
    class ScenePackage
    {
        public static readonly string[] Ext = { ".zip", ".pkg" };

        public static bool IsSceneFile(string p)
        {
            string ext = Path.GetExtension(p ?? "").ToLowerInvariant();
            return Array.IndexOf(Ext, ext) >= 0;
        }

        struct Entry { public long Offset; public int Length; }

        readonly Dictionary<string, Entry> entries = new Dictionary<string, Entry>(StringComparer.OrdinalIgnoreCase);
        readonly Dictionary<string, byte[]> loose = new Dictionary<string, byte[]>(StringComparer.OrdinalIgnoreCase);
        byte[] pkg;
        long dataStart;

        /// <summary>Titre donné par l'auteur (project.json), sinon null.</summary>
        public string Title;
        /// <summary>Réglages proposés par l'auteur (project.json) : nom → valeur par défaut.</summary>
        public readonly Dictionary<string, object> UserProperties = new Dictionary<string, object>(StringComparer.OrdinalIgnoreCase);
        public string SceneFile = "scene.json";
        /// <summary>Vrai pour un fond « web » (page HTML animée) : il est alors affiché par le moteur d'Edge, pas par le lecteur de scènes.</summary>
        public bool IsWeb;
        /// <summary>Fond web : dossier de la page dans le zip ("" à la racine) et fichier d'entrée.</summary>
        public string WebRoot = "", WebFile = "index.html";
        /// <summary>Fond web sans image : vidéo du zip dont tirer la vignette (lecture « light » seulement).</summary>
        public string WebVideo;
        /// <summary>Réglages de l'auteur tels quels (project.json), transmis aux fonds web.</summary>
        public Dictionary<string, object> RawProperties = new Dictionary<string, object>();

        const int MaxPackage = 600 * 1024 * 1024;

        public static ScenePackage Open(string file) { return Open(file, false); }

        /// <summary>« light » : pour la bibliothèque, on vérifie seulement que c'est une scène et on lit titre et vignette (rapide).</summary>
        public static ScenePackage Open(string file, bool light)
        {
            var p = new ScenePackage();
            string ext = Path.GetExtension(file).ToLowerInvariant();
            if (ext == ".zip")
            {
                using (var zip = new ZipArchive(File.OpenRead(file), ZipArchiveMode.Read))
                {
                    ZipArchiveEntry scene = null, project = null, page0 = null;
                    foreach (var e in zip.Entries)
                    {
                        string name = e.Name.ToLowerInvariant();
                        if (name == "scene.pkg" && (scene == null || e.FullName.Length < scene.FullName.Length)) scene = e;
                        if (name == "project.json" && (project == null || e.FullName.Length < project.FullName.Length)) project = e;
                        if (name == "index.html" && e.FullName.Split('/', '\\').Length <= 2 && (page0 == null || e.FullName.Length < page0.FullName.Length)) page0 = e;
                    }
                    // Pas de scène : c'est peut-être un fond « web » (page HTML, avec ou sans project.json).
                    bool bare = scene == null && project == null;
                    var anchor = scene ?? project ?? page0;
                    if (anchor == null) throw new InvalidDataException(NotAWallpaper);
                    if (scene != null && scene.Length > MaxPackage) throw new InvalidDataException("Scène trop volumineuse.");
                    if (scene != null && !light) p.pkg = ReadAll(scene);
                    // Fichiers voisins : réglages de l'auteur et vignette.
                    string dir = anchor.FullName.Substring(0, anchor.FullName.Length - anchor.Name.Length);
                    foreach (var e in zip.Entries)
                    {
                        if (!e.FullName.StartsWith(dir, StringComparison.OrdinalIgnoreCase) || e.Length > 8 * 1024 * 1024) continue;
                        string rest = e.FullName.Substring(dir.Length);
                        if (rest.IndexOf('/') >= 0 || rest.IndexOf('\\') >= 0) continue;
                        string low = rest.ToLowerInvariant();
                        if (low == "project.json" || low.StartsWith("thumbnail") || low.StartsWith("preview.") || low.StartsWith("original-preview"))
                            if (low.EndsWith(".json") || low.EndsWith(".jpg") || low.EndsWith(".jpeg") || low.EndsWith(".png") || low.EndsWith(".gif"))
                                p.loose[low] = ReadAll(e);
                    }
                    if (scene == null)
                    {
                        p.ReadProject();
                        if (bare) p.projectType = "web";
                        string page = dir + p.WebFile;
                        bool found = false;
                        foreach (var e in zip.Entries) if (string.Equals(e.FullName.Replace('\\', '/'), page, StringComparison.OrdinalIgnoreCase)) found = true;
                        if (p.projectType != "web" || !found) throw new InvalidDataException(NotAWallpaper);
                        p.IsWeb = true;
                        p.WebRoot = dir;
                        if (light) p.FindWebPicture(zip, dir);
                        return p;
                    }
                }
            }
            else
            {
                if (new FileInfo(file).Length > MaxPackage) throw new InvalidDataException("Scène trop volumineuse.");
                if (light)
                {
                    var head = new byte[16];
                    using (var fs = File.OpenRead(file)) fs.Read(head, 0, head.Length);
                    if (Encoding.ASCII.GetString(head, 4, 4) != "PKGV") throw new InvalidDataException("Paquet de scène illisible (en-tête inconnu).");
                }
                else p.pkg = File.ReadAllBytes(file);
                foreach (var n in new[] { "project.json", "preview.jpg", "preview.png", "preview.gif" })
                {
                    string side = Path.Combine(Path.GetDirectoryName(file), n);
                    try { if (File.Exists(side) && new FileInfo(side).Length < 8 * 1024 * 1024) p.loose[n] = File.ReadAllBytes(side); } catch { }
                }
            }
            if (p.pkg != null) p.ReadTable();
            p.ReadProject();
            return p;
        }

        /// <summary>Fond web livré sans vignette : la première image de la page, sinon sa première vidéo, la remplace.</summary>
        void FindWebPicture(ZipArchive zip, string dir)
        {
            foreach (var n in loose.Keys) if (!n.EndsWith(".json")) return;
            ZipArchiveEntry picture = null, video = null;
            foreach (var e in zip.Entries)
            {
                if (!e.FullName.StartsWith(dir, StringComparison.OrdinalIgnoreCase)) continue;
                string low = e.Name.ToLowerInvariant();
                if (picture == null && e.Length > 60000 && e.Length < 40 * 1024 * 1024 && (low.EndsWith(".jpg") || low.EndsWith(".jpeg") || low.EndsWith(".png"))) picture = e;
                if (video == null && (low.EndsWith(".mp4") || low.EndsWith(".webm"))) video = e;
            }
            if (picture != null) loose["preview.jpg"] = ReadAll(picture);
            else if (video != null) WebVideo = video.FullName;
        }

        /// <summary>Copie la scène (scene.pkg et les réglages de l'auteur) dans un dossier, pour le lecteur de scènes.</summary>
        public static void CopyScene(string file, string dir)
        {
            string pkg = Path.Combine(dir, "scene.pkg"), project = Path.Combine(dir, "project.json");
            if (Path.GetExtension(file).ToLowerInvariant() == ".zip")
                using (var zip = new ZipArchive(File.OpenRead(file), ZipArchiveMode.Read))
                {
                    ZipArchiveEntry scene = null;
                    foreach (var e in zip.Entries) if (e.Name.ToLowerInvariant() == "scene.pkg" && (scene == null || e.FullName.Length < scene.FullName.Length)) scene = e;
                    if (scene == null) throw new InvalidDataException(NotAWallpaper);
                    if (scene.Length > MaxPackage) throw new InvalidDataException("Scène trop volumineuse.");
                    using (var src = scene.Open()) using (var dst = File.Create(pkg)) src.CopyTo(dst);
                }
            else File.Copy(file, pkg, true);
            byte[] raw;
            File.WriteAllBytes(project, Open(file, true).loose.TryGetValue("project.json", out raw) ? raw : Encoding.ASCII.GetBytes("{}"));
        }

        static byte[] ReadAll(ZipArchiveEntry e)
        {
            using (var s = e.Open())
            using (var ms = new MemoryStream((int)Math.Min(e.Length, int.MaxValue)))
            {
                s.CopyTo(ms);
                return ms.ToArray();
            }
        }

        void ReadTable()
        {
            using (var r = new BinaryReader(new MemoryStream(pkg)))
            {
                string magic = ReadSized(r);
                if (!magic.StartsWith("PKGV")) throw new InvalidDataException("Paquet de scène illisible (en-tête inconnu).");
                int count = r.ReadInt32();
                if (count < 0 || count > 100000) throw new InvalidDataException("Paquet de scène illisible.");
                for (int i = 0; i < count; i++)
                {
                    string name = ReadSized(r).Replace('\\', '/');
                    int offset = r.ReadInt32(), length = r.ReadInt32();
                    entries[name] = new Entry { Offset = offset, Length = length };
                }
                dataStart = r.BaseStream.Position;
            }
        }

        static string ReadSized(BinaryReader r)
        {
            int n = r.ReadInt32();
            if (n < 0 || n > 4096) throw new InvalidDataException("Paquet de scène illisible.");
            return Encoding.UTF8.GetString(r.ReadBytes(n));
        }

        const string NotAWallpaper = "Ce zip ne contient ni scène (scene.pkg) ni fond web (page index.html).";
        string projectType;

        void ReadProject()
        {
            byte[] raw;
            if (!loose.TryGetValue("project.json", out raw)) return;
            try
            {
                var root = Json(raw) as Dictionary<string, object>;
                if (root == null) return;
                Title = root.ContainsKey("title") ? root["title"] as string : null;
                if (root.ContainsKey("file") && root["file"] is string && Has((string)root["file"])) SceneFile = (string)root["file"];
                projectType = (Get(root, "type") as string ?? "").ToLowerInvariant();
                string entry = Get(root, "file") as string;
                if (projectType == "web" && !string.IsNullOrEmpty(entry) && entry.IndexOf("..") < 0 && entry.IndexOf(':') < 0) WebFile = entry.Replace('\\', '/').TrimStart('/');
                var general = Get(root, "general") as Dictionary<string, object>;
                var props = general != null ? Get(general, "properties") as Dictionary<string, object> : null;
                if (props == null) return;
                RawProperties = props;
                foreach (var kv in props)
                {
                    var d = kv.Value as Dictionary<string, object>;
                    if (d != null && d.ContainsKey("value")) UserProperties[kv.Key] = d["value"];
                }
            }
            catch { }
        }

        public static object Get(Dictionary<string, object> d, string key)
        {
            object v;
            return d != null && d.TryGetValue(key, out v) ? v : null;
        }

        public static object Json(byte[] raw)
        {
            string text = Encoding.UTF8.GetString(raw).TrimStart('﻿');
            return new JavaScriptSerializer { MaxJsonLength = int.MaxValue, RecursionLimit = 200 }.DeserializeObject(text);
        }

        public bool Has(string name) { return entries.ContainsKey(name.Replace('\\', '/')); }

        public IEnumerable<string> Names { get { return entries.Keys; } }

        public byte[] Read(string name)
        {
            Entry e;
            if (pkg == null || !entries.TryGetValue(name.Replace('\\', '/'), out e)) return null;
            long start = dataStart + e.Offset;
            if (e.Length < 0 || start < 0 || start + e.Length > pkg.Length) return null;
            var b = new byte[e.Length];
            Buffer.BlockCopy(pkg, (int)start, b, 0, e.Length);
            return b;
        }

        public string ReadText(string name)
        {
            var b = Read(name);
            return b == null ? null : Encoding.UTF8.GetString(b).TrimStart('﻿');
        }

        public object ReadJson(string name)
        {
            var b = Read(name);
            return b == null ? null : Json(b);
        }

        /// <summary>Texture « materials/nom.tex » décodée, ou null si elle manque ou si son format est inconnu.</summary>
        public BitmapSource Texture(string name)
        {
            if (string.IsNullOrEmpty(name)) return null;
            byte[] raw = Read("materials/" + name + ".tex");
            if (raw == null) return null;
            try { return SceneTexture.Decode(raw); }
            catch (Exception ex) { Log.Write("Texture de scène « " + name + " » : " + ex.Message); return null; }
        }

        /// <summary>Texture d'une image de la scène : modèle → matériau → première texture.</summary>
        public string TextureOfModel(string modelFile)
        {
            try
            {
                var model = ReadJson(modelFile) as Dictionary<string, object>;
                string material = model != null ? Get(model, "material") as string : null;
                if (material == null) return null;
                var mat = ReadJson(material) as Dictionary<string, object>;
                var passes = mat != null ? Get(mat, "passes") as object[] : null;
                if (passes == null || passes.Length == 0) return null;
                var textures = Get(passes[0] as Dictionary<string, object>, "textures") as object[];
                return textures != null && textures.Length > 0 ? textures[0] as string : null;
            }
            catch { return null; }
        }

        /// <summary>Petite image pour la bibliothèque : la vignette du zip, sinon la plus grande image de la scène.</summary>
        public BitmapSource Thumbnail(int width)
        {
            foreach (var n in new[] { "thumbnail.jpg", "thumbnail.png", "preview.jpg", "preview.png", "preview.gif", "original-preview.jpg", "thumbnail_small.jpg" })
            {
                byte[] raw;
                if (!loose.TryGetValue(n, out raw)) continue;
                try
                {
                    var bi = new BitmapImage();
                    bi.BeginInit();
                    bi.CacheOption = BitmapCacheOption.OnLoad;
                    bi.DecodePixelWidth = width;
                    bi.StreamSource = new MemoryStream(raw);
                    bi.EndInit();
                    bi.Freeze();
                    return bi;
                }
                catch { }
            }
            if (pkg == null) return null;
            try
            {
                var scene = ReadJson(SceneFile) as Dictionary<string, object>;
                var objects = Get(scene, "objects") as object[];
                if (objects == null) return null;
                foreach (var o in objects)
                {
                    string model = Get(o as Dictionary<string, object>, "image") as string;
                    if (model == null) continue;
                    var bmp = Texture(TextureOfModel(model));
                    if (bmp == null) continue;
                    var small = new TransformedBitmap(bmp, new ScaleTransform((double)width / bmp.PixelWidth, (double)width / bmp.PixelWidth));
                    small.Freeze();
                    return small;
                }
            }
            catch { }
            return null;
        }
    }

    /// <summary>Décodage des textures .tex : image PNG/JPEG embarquée, ou pixels bruts (RGBA, DXT1/3/5, RG, R) compressés ou non en LZ4.</summary>
    static class SceneTexture
    {
        public static BitmapSource Decode(byte[] raw)
        {
            using (var r = new BinaryReader(new MemoryStream(raw)))
            {
                if (Tag(r) != "TEXV0005" || Tag(r) != "TEXI0001") throw new InvalidDataException("en-tête inconnu");
                int format = r.ReadInt32();
                r.ReadInt32(); // drapeaux
                int texW = r.ReadInt32(), texH = r.ReadInt32();
                int imgW = r.ReadInt32(), imgH = r.ReadInt32();
                r.ReadInt32();
                string box = Tag(r);
                if (!box.StartsWith("TEXB")) throw new InvalidDataException("conteneur inconnu");
                int version = int.Parse(box.Substring(4));
                int images = r.ReadInt32();
                int embedded = -1;
                if (version >= 3) embedded = r.ReadInt32();
                if (version >= 4 && r.ReadInt32() != 0) throw new InvalidDataException("texture vidéo");
                if (images < 1) throw new InvalidDataException("texture vide");
                int mips = r.ReadInt32();
                if (mips < 1) throw new InvalidDataException("texture vide");

                int w = r.ReadInt32(), h = r.ReadInt32();
                bool lz4 = false;
                int plain = 0;
                if (version >= 2) { lz4 = r.ReadInt32() == 1; plain = r.ReadInt32(); }
                int size = r.ReadInt32();
                if (w <= 0 || h <= 0 || w > 16384 || h > 16384 || size < 0 || size > raw.Length) throw new InvalidDataException("dimensions invalides");
                byte[] data = r.ReadBytes(size);
                if (lz4)
                {
                    if (plain <= 0 || plain > 16384 * 16384 * 4) throw new InvalidDataException("taille invalide");
                    data = Lz4(data, plain);
                }

                BitmapSource bmp;
                if (embedded >= 0)
                {
                    // Image ordinaire (PNG, JPEG…) rangée telle quelle dans la texture.
                    var dec = BitmapDecoder.Create(new MemoryStream(data), BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad);
                    bmp = dec.Frames[0];
                    w = bmp.PixelWidth; h = bmp.PixelHeight;
                    if (bmp.DpiX != 96 || bmp.DpiY != 96 || bmp.Format != PixelFormats.Bgra32 && bmp.Format != PixelFormats.Bgr32 && bmp.Format != PixelFormats.Pbgra32)
                        bmp = Rebuild(new FormatConvertedBitmap(bmp, PixelFormats.Bgra32, null, 0));
                }
                else bmp = FromPixels(format, data, w, h);

                // La texture est parfois plus grande que l'image utile (puissance de deux) : on recadre.
                if (imgW > 0 && imgH > 0 && texW > 0 && texH > 0 && (imgW < texW || imgH < texH))
                {
                    int cw = Math.Min(w, (int)Math.Round((double)imgW * w / texW)), ch = Math.Min(h, (int)Math.Round((double)imgH * h / texH));
                    if (cw > 0 && ch > 0 && (cw < w || ch < h)) bmp = new CroppedBitmap(bmp, new System.Windows.Int32Rect(0, 0, cw, ch));
                }
                bmp.Freeze();
                return bmp;
            }
        }

        static string Tag(BinaryReader r)
        {
            var b = r.ReadBytes(9);
            return Encoding.ASCII.GetString(b, 0, 8);
        }

        static BitmapSource Rebuild(BitmapSource src)
        {
            int w = src.PixelWidth, h = src.PixelHeight;
            var px = new byte[w * h * 4];
            src.CopyPixels(px, w * 4, 0);
            return BitmapSource.Create(w, h, 96, 96, PixelFormats.Bgra32, null, px, w * 4);
        }

        static BitmapSource FromPixels(int format, byte[] d, int w, int h)
        {
            var px = new byte[w * h * 4];
            int n = w * h;
            switch (format)
            {
                case 0: // RGBA 8888
                    if (d.Length < n * 4) throw new InvalidDataException("pixels manquants");
                    for (int i = 0; i < n; i++) { px[i * 4] = d[i * 4 + 2]; px[i * 4 + 1] = d[i * 4 + 1]; px[i * 4 + 2] = d[i * 4]; px[i * 4 + 3] = d[i * 4 + 3]; }
                    break;
                case 8: // RG 88 : gris + opacité
                    if (d.Length < n * 2) throw new InvalidDataException("pixels manquants");
                    for (int i = 0; i < n; i++) { px[i * 4] = px[i * 4 + 1] = px[i * 4 + 2] = d[i * 2]; px[i * 4 + 3] = d[i * 2 + 1]; }
                    break;
                case 9: // R 8 : gris (masques)
                    if (d.Length < n) throw new InvalidDataException("pixels manquants");
                    for (int i = 0; i < n; i++) { px[i * 4] = px[i * 4 + 1] = px[i * 4 + 2] = d[i]; px[i * 4 + 3] = 255; }
                    break;
                case 7: Dxt(d, px, w, h, 1); break;
                case 6: Dxt(d, px, w, h, 3); break;
                case 4: Dxt(d, px, w, h, 5); break;
                default: throw new InvalidDataException("format de pixels " + format + " non géré");
            }
            return BitmapSource.Create(w, h, 96, 96, PixelFormats.Bgra32, null, px, w * 4);
        }

        /// <summary>Décompression LZ4 (bloc brut).</summary>
        static byte[] Lz4(byte[] src, int size)
        {
            var dst = new byte[size];
            int s = 0, d = 0;
            while (s < src.Length)
            {
                int token = src[s++];
                int lit = token >> 4;
                if (lit == 15) { int b; do { b = src[s++]; lit += b; } while (b == 255); }
                if (lit > 0)
                {
                    if (s + lit > src.Length || d + lit > size) throw new InvalidDataException("LZ4 corrompu");
                    Buffer.BlockCopy(src, s, dst, d, lit);
                    s += lit; d += lit;
                }
                if (s >= src.Length) break;
                int offset = src[s] | (src[s + 1] << 8);
                s += 2;
                int len = token & 15;
                if (len == 15) { int b; do { b = src[s++]; len += b; } while (b == 255); }
                len += 4;
                if (offset == 0 || offset > d || d + len > size) throw new InvalidDataException("LZ4 corrompu");
                for (int i = 0; i < len; i++, d++) dst[d] = dst[d - offset]; // recouvrement voulu : copie octet par octet
            }
            return dst;
        }

        /// <summary>Décompression des blocs DXT1 / DXT3 / DXT5 (4 × 4 pixels) vers BGRA.</summary>
        static void Dxt(byte[] d, byte[] px, int w, int h, int kind)
        {
            int block = kind == 1 ? 8 : 16, pos = 0;
            var col = new byte[16];
            var alpha = new byte[16];
            var a8 = new int[8];
            for (int by = 0; by < h; by += 4)
                for (int bx = 0; bx < w; bx += 4)
                {
                    if (pos + block > d.Length) return;
                    for (int i = 0; i < 16; i++) alpha[i] = 255;
                    if (kind == 3)
                    {
                        for (int i = 0; i < 16; i++) alpha[i] = (byte)(((d[pos + i / 2] >> (i % 2 * 4)) & 15) * 17);
                        pos += 8;
                    }
                    else if (kind == 5)
                    {
                        a8[0] = d[pos]; a8[1] = d[pos + 1];
                        if (a8[0] > a8[1]) for (int i = 1; i < 7; i++) a8[i + 1] = ((7 - i) * a8[0] + i * a8[1]) / 7;
                        else { for (int i = 1; i < 5; i++) a8[i + 1] = ((5 - i) * a8[0] + i * a8[1]) / 5; a8[6] = 0; a8[7] = 255; }
                        ulong bits = 0;
                        for (int i = 0; i < 6; i++) bits |= (ulong)d[pos + 2 + i] << (8 * i);
                        for (int i = 0; i < 16; i++) alpha[i] = (byte)a8[(int)((bits >> (3 * i)) & 7)];
                        pos += 8;
                    }
                    int c0 = d[pos] | (d[pos + 1] << 8), c1 = d[pos + 2] | (d[pos + 3] << 8);
                    uint idx = (uint)(d[pos + 4] | (d[pos + 5] << 8) | (d[pos + 6] << 16) | (d[pos + 7] << 24));
                    pos += 8;
                    Rgb565(c0, col, 0); Rgb565(c1, col, 4);
                    bool four = kind != 1 || c0 > c1;
                    for (int k = 0; k < 3; k++)
                    {
                        col[8 + k] = (byte)(four ? (2 * col[k] + col[4 + k]) / 3 : (col[k] + col[4 + k]) / 2);
                        col[12 + k] = (byte)(four ? (col[k] + 2 * col[4 + k]) / 3 : 0);
                    }
                    col[3] = col[7] = col[11] = 255;
                    col[15] = (byte)(four ? 255 : 0);
                    for (int i = 0; i < 16; i++)
                    {
                        int x = bx + i % 4, y = by + i / 4;
                        if (x >= w || y >= h) continue;
                        int c = (int)((idx >> (2 * i)) & 3) * 4, o = (y * w + x) * 4;
                        px[o] = col[c]; px[o + 1] = col[c + 1]; px[o + 2] = col[c + 2];
                        px[o + 3] = kind == 1 ? col[c + 3] : alpha[i];
                    }
                }
        }

        /// <summary>Couleur 5-6-5 rangée en B, V, R.</summary>
        static void Rgb565(int c, byte[] col, int o)
        {
            int r = (c >> 11) & 31, g = (c >> 5) & 63, b = c & 31;
            col[o] = (byte)((b << 3) | (b >> 2));
            col[o + 1] = (byte)((g << 2) | (g >> 4));
            col[o + 2] = (byte)((r << 3) | (r >> 2));
        }
    }
}
