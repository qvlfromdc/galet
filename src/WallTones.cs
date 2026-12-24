using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Web.Script.Serialization;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Galet
{
    /// <summary>
    /// Couleurs de chaque fond animé, lues dans le fichier lui-même puis gardées. Le dock et le client les connaissent donc
    /// dès le changement de fond, sans attendre la photo du bureau (qui montrait quelques secondes les couleurs du fond d'avant).
    /// </summary>
    static class WallTones
    {
        [StructLayout(LayoutKind.Sequential)] struct SIZE { public int cx, cy; }
        [ComImport, Guid("bcc18b79-ba16-442f-80c4-8a59c30c463b"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IShellItemImageFactory { [PreserveSig] int GetImage(SIZE size, int flags, out IntPtr hbm); }
        [DllImport("shell32.dll", CharSet = CharSet.Unicode, PreserveSig = false)]
        static extern void SHCreateItemFromParsingName(string path, IntPtr bc, ref Guid iid, out IShellItemImageFactory item);
        [DllImport("gdi32.dll")] static extern bool DeleteObject(IntPtr h);

        /// <summary>Fond animé en cours (null : fond Windows ordinaire). Tenu à jour par les réglages.</summary>
        public static volatile string Current;

        static readonly object sync = new object();
        static readonly Dictionary<string, string> known = new Dictionary<string, string>();
        static Dictionary<string, string> saved;

        static string Store { get { return Path.Combine(GaletConfig.Folder, "couleurs-fonds.json"); } }

        /// <summary>Les trois couleurs du fond. « sure » est faux si le fichier ne se laisse pas lire : il faut alors regarder le bureau.</summary>
        public static Color[] Of(string file, out bool sure)
        {
            sure = false;
            if (string.IsNullOrEmpty(file)) return null;
            string text;
            lock (sync)
            {
                string id = file.ToLowerInvariant();
                if (!known.TryGetValue(id, out text))
                {
                    text = "?";
                    try
                    {
                        var fi = new FileInfo(file);
                        if (!fi.Exists) return null;
                        string key = id + "|" + fi.Length + "|" + fi.LastWriteTimeUtc.Ticks;
                        if (saved == null) saved = ReadStore();
                        if (!saved.TryGetValue(key, out text))
                        {
                            var src = Picture(file);
                            if (src == null) text = "?";
                            else
                            {
                                var c = Accent.ColorsOf(src);
                                text = c == null ? "gris" : string.Join(",", c.Select(x => "#" + x.R.ToString("X2") + x.G.ToString("X2") + x.B.ToString("X2")).ToArray());
                                foreach (var kv in ReadStore()) saved[kv.Key] = kv.Value; // l'autre programme a pu en ajouter
                                saved[key] = text;
                                WriteStore();
                            }
                        }
                    }
                    catch (Exception ex) { text = "?"; Log.Write("Couleurs du fond : " + ex.Message); }
                    known[id] = text;
                }
            }
            if (text == "?") return null;
            sure = true;
            return text == "gris" ? null : text.Split(',').Select(x => (Color)ColorConverter.ConvertFromString(x)).ToArray();
        }

        static Dictionary<string, string> ReadStore()
        {
            try { if (File.Exists(Store)) return new JavaScriptSerializer().Deserialize<Dictionary<string, string>>(File.ReadAllText(Store)) ?? new Dictionary<string, string>(); }
            catch { }
            return new Dictionary<string, string>();
        }

        static void WriteStore()
        {
            try { File.WriteAllText(Store, new JavaScriptSerializer().Serialize(saved)); } catch { } // au pire, on recalculera
        }

        static BitmapSource Picture(string file)
        {
            string ext = Path.GetExtension(file).ToLowerInvariant();
            if (ScenePackage.IsSceneFile(file))
            {
                var light = ScenePackage.Open(file, true);
                return light.WebVideo != null ? null : light.Thumbnail(320) ?? ScenePackage.Open(file).Thumbnail(320);
            }
            if (Array.IndexOf(new[] { ".jpg", ".jpeg", ".png", ".bmp", ".gif", ".webp", ".tif", ".tiff" }, ext) >= 0)
            {
                var bi = new BitmapImage();
                bi.BeginInit();
                bi.CacheOption = BitmapCacheOption.OnLoad;
                bi.DecodePixelWidth = 320;
                bi.UriSource = new Uri(file);
                bi.EndInit();
                bi.Freeze();
                return bi;
            }
            Guid iid = typeof(IShellItemImageFactory).GUID;
            IShellItemImageFactory f;
            SHCreateItemFromParsingName(file, IntPtr.Zero, ref iid, out f);
            IntPtr hbm;
            if (f.GetImage(new SIZE { cx = 320, cy = 180 }, 0x1 | 0x8 /*BIGGERSIZEOK | THUMBNAILONLY*/, out hbm) != 0 || hbm == IntPtr.Zero) return null;
            try { return Imaging.CreateBitmapSourceFromHBitmap(hbm, IntPtr.Zero, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions()); }
            finally { DeleteObject(hbm); Marshal.ReleaseComObject(f); }
        }
    }
}
