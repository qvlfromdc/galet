using System;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Galet
{
    /// <summary>Images du logo animé : le G qui se dessine.</summary>
    static class LogoFrames
    {
        public const int Count = 216, StepMs = 46;
        const int Cols = 18, Cell = 128;

        /// <summary>Toutes les images, dans le style d'icônes demandé (null si la planche manque). Peut être appelé hors du fil de l'interface.</summary>
        public static BitmapSource[] Load(string style, Color accent)
        {
            using (var s = typeof(LogoFrames).Assembly.GetManifestResourceStream("logo-anime.jpg"))
            {
                if (s == null) return null;
                var sheet = new BitmapImage();
                sheet.BeginInit();
                sheet.CacheOption = BitmapCacheOption.OnLoad;
                sheet.StreamSource = s;
                sheet.EndInit();
                sheet.Freeze();
                var styled = string.IsNullOrEmpty(style) || style == "default" ? sheet : IconStyle.Convert(sheet, style, accent);
                var frames = new BitmapSource[Count];
                for (int i = 0; i < Count; i++)
                {
                    var f = new CroppedBitmap(styled, new Int32Rect(i % Cols * Cell, i / Cols * Cell, Cell, Cell));
                    f.Freeze();
                    frames[i] = f;
                }
                return frames;
            }
        }
    }
}
