using System;
using System.Collections.Generic;
using System.IO;
using System.Windows.Media.Imaging;

namespace Galet
{
    /// <summary>Un fond animé lu image par image (vidéo ou GIF), pour choisir celle sur laquelle le figer.
    /// À utiliser hors de l'interface : chaque lecture attend le décodage.</summary>
    sealed class FrameGrab : IDisposable
    {
        public int Count { get; private set; }
        /// <summary>Moment de chaque image, en secondes.</summary>
        public double TimeOf(int i) { return times != null ? times[Math.Max(0, Math.Min(times.Length - 1, i))] : i / fps; }

        double fps = 25;
        double[] times;                 // GIF : chaque image a sa durée
        List<BitmapSource> gif;
        string temp;                    // copie de la vidéo sortie d'un zip, effacée à la fin

        public static bool Video
        {
            get
            {
#if WINRT
                return true;
#else
                return false;
#endif
            }
        }

        public static FrameGrab OpenGif(string file)
        {
            var g = new FrameGrab();
            List<TimeSpan> delays;
            GifLoader.Load(file, 1920, out g.gif, out delays, 400L * 1024 * 1024);
            if (g.gif.Count == 0) throw new InvalidDataException("GIF vide");
            g.Count = g.gif.Count;
            g.times = new double[g.Count];
            for (int i = 1; i < g.Count; i++) g.times[i] = g.times[i - 1] + delays[i - 1].TotalSeconds;
            return g;
        }

        /// <param name="tempCopy">Le fichier est une copie provisoire : elle est effacée à la fermeture.</param>
        public static FrameGrab OpenVideo(string file, bool tempCopy)
        {
            var g = new FrameGrab { temp = tempCopy ? file : null };
#if WINRT
            try { Wait(g.OpenAsync(file)); }
            catch { g.Dispose(); throw; }
#endif
            return g;
        }

        /// <summary>L'image demandée ; largeur 0 : pleine définition.</summary>
        public BitmapSource At(int index, int width)
        {
            index = Math.Max(0, Math.Min(Count - 1, index));
            if (gif != null) return gif[index];
#if WINRT
            // Décodée ici et non sur le fil du système : l'image appartient au fil qui l'enregistrera.
            using (var ms = new MemoryStream(Wait(GrabAsync(index, width))))
            {
                var frame = BitmapFrame.Create(ms, BitmapCreateOptions.None, BitmapCacheOption.OnLoad);
                frame.Freeze();
                return frame;
            }
#else
            return null;
#endif
        }

        public static void SavePng(BitmapSource image, string file)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(file));
            var enc = new PngBitmapEncoder();
            enc.Frames.Add(BitmapFrame.Create(image, null, null, null));
            string tmp = file + ".tmp";
            using (var fs = File.Create(tmp)) enc.Save(fs);
            File.Move(tmp, file);
        }

#if WINRT
        Windows.Media.Editing.MediaComposition comp;
        int w, h;

        static T Wait<T>(System.Threading.Tasks.Task<T> t)
        {
            if (!t.Wait(15000)) throw new TimeoutException("Windows ne répond pas");
            return t.Result;
        }

        async System.Threading.Tasks.Task<bool> OpenAsync(string file)
        {
            var sf = await Windows.Storage.StorageFile.GetFileFromPathAsync(file).AsTask().ConfigureAwait(false);
            var clip = await Windows.Media.Editing.MediaClip.CreateFromFileAsync(sf).AsTask().ConfigureAwait(false);
            var v = clip.GetVideoEncodingProperties();
            w = (int)v.Width; h = (int)v.Height;
            if (w <= 0 || h <= 0) throw new InvalidDataException("Vidéo sans image");
            if (v.FrameRate != null && v.FrameRate.Denominator > 0 && v.FrameRate.Numerator > 0) fps = (double)v.FrameRate.Numerator / v.FrameRate.Denominator;
            if (!(fps >= 1 && fps <= 240)) fps = 25;
            Count = Math.Max(1, (int)Math.Floor(clip.OriginalDuration.TotalSeconds * fps));
            comp = new Windows.Media.Editing.MediaComposition();
            comp.Clips.Add(clip);
            return true;
        }

        async System.Threading.Tasks.Task<byte[]> GrabAsync(int index, int width)
        {
            double k = width > 0 && width < w ? (double)width / w : 1;
            int gw = Math.Max(2, (int)Math.Round(w * k)), gh = Math.Max(2, (int)Math.Round(h * k));
            var at = TimeSpan.FromSeconds(index / fps);
            var stream = await comp.GetThumbnailAsync(at, gw, gh, Windows.Media.Editing.VideoFramePrecision.NearestFrame).AsTask().ConfigureAwait(false);
            using (stream)
            using (var s = System.IO.WindowsRuntimeStreamExtensions.AsStreamForRead(stream))
            using (var ms = new MemoryStream())
            {
                s.CopyTo(ms);
                return ms.ToArray();
            }
        }
#endif

        public void Dispose()
        {
            gif = null;
#if WINRT
            if (comp != null) { try { comp.Clips.Clear(); } catch { } comp = null; GC.Collect(); GC.WaitForPendingFinalizers(); } // rend le fichier
#endif
            if (temp != null) { try { File.Delete(temp); } catch { } temp = null; }
        }
    }
}
