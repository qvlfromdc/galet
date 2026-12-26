#if WINRT
using System;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Threading.Tasks;
using Windows.Media.MediaProperties;
using Windows.Media.Transcoding;
using Windows.Storage;

namespace Galet
{
    /// <summary>
    /// Convertit une vidéo que le lecteur WPF ne sait pas lire (HEVC, VP9, AV1, MKV, WebM…) en MP4 H.264
    /// haute qualité, avec le moteur vidéo moderne de Windows (Media Foundation + extensions installées).
    /// Même résolution et même fluidité que l'original ; le résultat est mis en cache.
    /// </summary>
    static class VideoConverter
    {
        static string CacheFolder
        {
            get
            {
                string f = Path.Combine(GaletConfig.Folder, "videos");
                Directory.CreateDirectory(f);
                return f;
            }
        }

        /// <summary>Chemin du MP4 converti pour cette vidéo (dépend du fichier, de sa taille et de sa date).</summary>
        public static string CachedPath(string source)
        {
            var fi = new FileInfo(source);
            string key = fi.FullName.ToLowerInvariant() + "|" + fi.Length + "|" + fi.LastWriteTimeUtc.Ticks;
            using (var sha = SHA1.Create())
            {
                var h = sha.ComputeHash(Encoding.UTF8.GetBytes(key));
                return Path.Combine(CacheFolder, BitConverter.ToString(h, 0, 10).Replace("-", "") + ".mp4");
            }
        }

        /// <summary>
        /// Le moteur vidéo du fond ne confie que le H.264 à la carte graphique ; les autres formats (HEVC, AV1, VP9) sont
        /// décodés par le processeur : jusqu'à 7 cœurs occupés pour une 4K à 60 images par seconde sur deux écrans.
        /// </summary>
        public static bool IsHeavy(string file)
        {
            string codec = Sniff(file);
            return codec != "";
        }

        /// <summary>
        /// Version « fluide » d'un fond pour un écran : mouvement régularisé, taille et cadrage exacts, cadence accordée à l'écran.
        /// Nom : clé-LxH-x_y_zoom.mp4. Null si elle n'existe pas (pour ce cadrage).
        /// </summary>
        public static string SmoothPath(string source, Native.RECT screen)
        {
            try
            {
                var c = WallCrop.Of(Shell.Cfg, source, screen) ?? new WallCrop();
                string f = CachedPath(source);
                f = f.Substring(0, f.Length - 4) + string.Format(System.Globalization.CultureInfo.InvariantCulture, "-{0}x{1}-{2:0.####}_{3:0.####}_{4:0.###}.mp4",
                    screen.right - screen.left, screen.bottom - screen.top, c.X, c.Y, c.Zoom);
                if (File.Exists(f)) return f;
                f = Sized(f);
                return File.Exists(f) ? f : null;
            }
            catch { return null; }
        }

        /// <summary>Nom des versions préparées automatiquement (celles faites à la main passent avant et ne sont jamais effacées).</summary>
        static string Sized(string smooth) { return smooth.Substring(0, smooth.Length - 4) + "-a.mp4"; }

        /// <summary>
        /// Copie de la vidéo à la taille et au cadrage exacts d'un écran, même cadence, très haut débit.
        /// Renvoie false si elle n'apporterait rien (vidéo déjà petite) ou si le disque est presque plein.
        /// </summary>
        public static async Task<bool> SizeAsync(string wallpaper, string playing, Native.RECT screen)
        {
            var inFile = await StorageFile.GetFileFromPathAsync(playing);
            var src = await MediaEncodingProfile.CreateFromFileAsync(inFile);
            var shown = await inFile.Properties.GetVideoPropertiesAsync();
            double vw = shown.Width, vh = shown.Height;
            if (vw <= 0 || vh <= 0 || src.Video == null || (int)shown.Orientation != 0) return false;
            uint num = src.Video.FrameRate.Numerator, den = src.Video.FrameRate.Denominator;
            if (num == 0 || den == 0) return false;

            // Deux lignes de plus que l'écran, comme les versions fluides (voir MfVideo.Crop).
            uint w = (uint)(screen.right - screen.left), h = (uint)(screen.bottom - screen.top) + 2;
            w -= w % 2; h -= h % 2;
            if (vw * vh < (double)w * h * 1.3) return false;

            var c = WallCrop.Of(Shell.Cfg, wallpaper, screen) ?? new WallCrop();
            var seen = WallCrop.Visible(c, vw / vh, (double)w / h);
            string target = CachedPath(wallpaper);
            target = Sized(target.Substring(0, target.Length - 4) + string.Format(System.Globalization.CultureInfo.InvariantCulture, "-{0}x{1}-{2:0.####}_{3:0.####}_{4:0.###}.mp4",
                screen.right - screen.left, screen.bottom - screen.top, c.X, c.Y, c.Zoom));
            string folderPath = Path.GetDirectoryName(target);
            if (new DriveInfo(Path.GetPathRoot(folderPath)).AvailableFreeSpace < 3L << 30) return false;
            string temp = target + ".part.mp4";
            var folder = await StorageFolder.GetFolderFromPathAsync(folderPath);
            var outFile = await folder.CreateFileAsync(Path.GetFileName(temp), CreationCollisionOption.ReplaceExisting);

            double fps = (double)num / den;
            var profile = MediaEncodingProfile.CreateMp4(VideoEncodingQuality.HD1080p);
            profile.Audio = null;
            profile.Video.Width = w; profile.Video.Height = h;
            profile.Video.FrameRate.Numerator = num; profile.Video.FrameRate.Denominator = den;
            profile.Video.PixelAspectRatio.Numerator = 1; profile.Video.PixelAspectRatio.Denominator = 1;
            profile.Video.ProfileId = H264ProfileIds.High;
            profile.Video.Bitrate = (uint)Math.Max(12e6, Math.Min(80e6, w * (double)h * fps * 0.25));

            var cut = new Windows.Media.Effects.VideoTransformEffectDefinition
            {
                CropRectangle = new Windows.Foundation.Rect(Math.Max(0, seen.X) * vw, Math.Max(0, seen.Y) * vh, Math.Min(1, seen.Width) * vw, Math.Min(1, seen.Height) * vh),
                OutputSize = new Windows.Foundation.Size(w, h),
                ProcessingAlgorithm = Windows.Media.Transcoding.MediaVideoProcessingAlgorithm.MrfCrf444
            };
            var transcoder = new MediaTranscoder { HardwareAccelerationEnabled = true, AlwaysReencode = true };
            transcoder.AddVideoEffect(cut.ActivatableClassId, true, cut.Properties);
            var prepared = await transcoder.PrepareFileTranscodeAsync(inFile, outFile, profile);
            if (!prepared.CanTranscode)
            {
                try { await outFile.DeleteAsync(); } catch { }
                throw new InvalidOperationException(Reason(prepared.FailureReason));
            }
            await prepared.TranscodeAsync();
            if (new FileInfo(temp).Length < 10000) { try { File.Delete(temp); } catch { } throw new InvalidOperationException("copie vide"); }

            // Anciens cadrages du même fond sur un écran de cette taille : remplacés par celui-ci.
            string name = Path.GetFileName(target), start = string.Join("-", name.Split('-'), 0, 2) + "-";
            foreach (var old in Directory.GetFiles(folderPath, start + "*-a.mp4")) try { File.Delete(old); } catch { }
            File.Move(temp, target);
            return true;
        }

        /// <summary>Efface les versions allégées des fonds qui ne sont plus dans la bibliothèque.</summary>
        public static void Tidy(System.Collections.Generic.IEnumerable<string> wallpapers)
        {
            try
            {
                var keep = new System.Collections.Generic.HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach (var w in wallpapers) if (!string.IsNullOrEmpty(w) && File.Exists(w)) keep.Add(Path.GetFileNameWithoutExtension(CachedPath(w)));
                foreach (var f in Directory.GetFiles(CacheFolder, "*.mp4"))
                    if (!keep.Contains(Path.GetFileName(f).Split('.', '-')[0]) && (DateTime.UtcNow - File.GetLastWriteTimeUtc(f)).TotalHours > 1) try { File.Delete(f); } catch { }
            }
            catch (Exception ex) { Log.Write("Ménage des vidéos : " + ex.Message); }
        }

        public static async Task<string> ConvertAsync(string source, Action<double> progress)
        {
            string target = CachedPath(source);
            if (File.Exists(target) && new FileInfo(target).Length > 0) return target;
            string temp = target + ".part.mp4";

            var inFile = await StorageFile.GetFileFromPathAsync(source);
            var folder = await StorageFolder.GetFolderFromPathAsync(Path.GetDirectoryName(temp));
            var outFile = await folder.CreateFileAsync(Path.GetFileName(temp), CreationCollisionOption.ReplaceExisting);

            // Reprend les caractéristiques de la source (taille, images/s) pour ne rien perdre.
            MediaEncodingProfile src = null;
            try { src = await MediaEncodingProfile.CreateFromFileAsync(inFile); }
            catch (Exception ex) { Log.Write("Profil source illisible : " + ex.Message); }
            var profile = MediaEncodingProfile.CreateMp4(VideoEncodingQuality.HD1080p);
            uint w = 1920, h = 1080, num = 30, den = 1;
            if (src != null && src.Video != null)
            {
                if (src.Video.Width > 0) w = src.Video.Width;
                if (src.Video.Height > 0) h = src.Video.Height;
                if (src.Video.FrameRate.Numerator > 0 && src.Video.FrameRate.Denominator > 0)
                {
                    num = src.Video.FrameRate.Numerator;
                    den = src.Video.FrameRate.Denominator;
                }
            }
            // Taille réellement affichée : le HEVC annonce parfois quelques lignes de remplissage en plus (2176 au lieu de 2160).
            double seconds = 0;
            try
            {
                var shown = await inFile.Properties.GetVideoPropertiesAsync();
                seconds = shown.Duration.TotalSeconds;
                if (shown.Width > 0 && shown.Height > 0 && w >= shown.Width && w - shown.Width < 64 && h >= shown.Height && h - shown.Height < 64) { w = shown.Width; h = shown.Height; }
            }
            catch { }
            // Limites de l'encodeur H.264 de Windows (mesurées) : 3840 px sur le grand côté et 4K UHD (3840×2160)
            // en surface. Au-delà : réduction en gardant les proportions. Dimensions paires obligatoires.
            double fit = Math.Min(1.0, Math.Min(3840.0 / Math.Max(w, h), Math.Sqrt(3840.0 * 2160.0 / ((double)w * h))));
            if (fit < 1) { w = (uint)(w * fit); h = (uint)(h * fit); }
            w -= w % 2; h -= h % 2;
            profile.Video.Width = w;
            profile.Video.Height = h;
            profile.Video.FrameRate.Numerator = num;
            profile.Video.FrameRate.Denominator = den;
            profile.Video.PixelAspectRatio.Numerator = 1;
            profile.Video.PixelAspectRatio.Denominator = 1;
            // Profil H.264 « High » et débit très élevé (≈ 0,25 bit par pixel et par image) : sans perte visible.
            profile.Video.ProfileId = H264ProfileIds.High;
            double fps = (double)num / den;
            double bitrate = w * (double)h * fps * 0.25;
            // Inutile de dépasser 3 fois le débit de l'original : le fichier grossirait sans rien gagner.
            if (seconds > 1) bitrate = Math.Min(bitrate, new FileInfo(source).Length * 8 / seconds * 3);
            profile.Video.Bitrate = (uint)Math.Max(12e6, Math.Min(120e6, bitrate));
            // Niveau 5.2 : sans lui, l'encodeur refuse la 4K à 60 images par seconde.
            if (w * (double)h * fps > 3840.0 * 2160 * 31) profile.Video.Properties[new Guid("96f66574-11c5-4015-8666-bff516436da7") /*MF_MT_MPEG2_LEVEL*/] = (uint)52;
            profile.Audio = null; // fond d'écran muet : pas de piste audio

            var transcoder = new MediaTranscoder { HardwareAccelerationEnabled = true, AlwaysReencode = true };
            var prepared = await transcoder.PrepareFileTranscodeAsync(inFile, outFile, profile);
            if (!prepared.CanTranscode)
            {
                try { await outFile.DeleteAsync(); } catch { }
                // Le plus souvent : le décodeur du format n'est pas installé (AV1, HEVC, VP9…).
                var missing = CodecMissingException.For((src != null && src.Video != null ? src.Video.Subtype : "") + "|" + Sniff(source));
                if (missing != null && prepared.FailureReason != TranscodeFailureReason.InvalidProfile) throw missing;
                throw new InvalidOperationException(Reason(prepared.FailureReason));
            }

            var op = prepared.TranscodeAsync();
            if (progress != null) op.Progress = (info, p) => progress(p);
            await op;

            if (File.Exists(target)) File.Delete(target);
            File.Move(temp, target);
            return target;
        }

        /// <summary>Repère le codec en lisant les étiquettes du conteneur (av01, hvc1, vp09…) au début et à la fin du fichier.</summary>
        public static string Sniff(string file)
        {
            try
            {
                using (var fs = File.OpenRead(file))
                {
                    var sb = new StringBuilder();
                    foreach (long pos in new[] { 0L, Math.Max(0, fs.Length - 262144) })
                    {
                        fs.Position = pos;
                        var buf = new byte[262144];
                        int n = fs.Read(buf, 0, buf.Length);
                        sb.Append(Encoding.ASCII.GetString(buf, 0, n));
                    }
                    string t = sb.ToString();
                    if (t.Contains("av01") || t.Contains("V_AV1")) return "AV1";
                    if (t.Contains("hvc1") || t.Contains("hev1") || t.Contains("V_MPEGH")) return "HEVC";
                    if (t.Contains("vp09") || t.Contains("V_VP9")) return "VP9";
                }
            }
            catch { }
            return "";
        }

        static string Reason(TranscodeFailureReason r)
        {
            switch (r)
            {
                case TranscodeFailureReason.CodecNotFound:
                    return "Windows n'a pas le décodeur pour cette vidéo. Installe l'extension vidéo correspondante (HEVC, VP9 ou AV1) depuis le Microsoft Store.";
                case TranscodeFailureReason.InvalidProfile:
                    return "Format vidéo inhabituel, impossible à convertir.";
                default:
                    return "Conversion impossible (" + r + ").";
            }
        }
    }

    /// <summary>Le décodeur d'un format vidéo manque : on sait quelle extension gratuite du Microsoft Store installer.</summary>
    class CodecMissingException : Exception
    {
        public readonly string StoreId;
        CodecMissingException(string message, string storeId) : base(message) { StoreId = storeId; }

        public static CodecMissingException For(string subtype)
        {
            string s = (subtype ?? "").ToUpperInvariant();
            if (s.Contains("AV1") || s.Contains("AV01") || s.Contains("31305641"))
                return new CodecMissingException("Cette vidéo est au format AV1 et l'extension « Extension vidéo AV1 » n'est pas installée sur ton PC. Elle est gratuite sur le Microsoft Store.", "9MVZQVXJBQ9V");
            if (s.Contains("HEVC") || s.Contains("H265") || s.Contains("43564548") || s.Contains("31435648"))
                return new CodecMissingException("Cette vidéo est au format HEVC (H.265) et l'extension vidéo HEVC n'est pas installée sur ton PC.", "9NMZLZ57R3T7");
            if (s.Contains("VP9") || s.Contains("VP90") || s.Contains("30395056"))
                return new CodecMissingException("Cette vidéo est au format VP9 et l'extension vidéo VP9 n'est pas installée sur ton PC. Elle est gratuite sur le Microsoft Store.", "9N4D0MSMP0PT");
            return null;
        }
    }
}
#else
namespace Galet
{
    static class VideoConverter
    {
        public static string CachedPath(string source) { return null; }
        public static bool IsHeavy(string file) { return false; }
        public static void Tidy(System.Collections.Generic.IEnumerable<string> wallpapers) { }
        public static System.Threading.Tasks.Task<string> ConvertAsync(string source, System.Action<double> progress)
        {
            throw new System.NotSupportedException("Cette vidéo n'est pas au format mp4 H.264 et Galet a été compilé sans la conversion vidéo.");
        }
    }
}
#endif
