using System;
using System.Collections.Generic;
using System.IO;

namespace Galet
{
    /// <summary>Fond animé figé sur une image choisie : pour chaque fond, l'image PNG à montrer à la place de l'animation.</summary>
    static class WallStill
    {
        public static string Folder { get { return Path.Combine(GaletConfig.Folder, "figes"); } }

        /// <summary>Image figée de ce fond, ou null : le fond reste animé (jamais figé, ou image disparue).</summary>
        public static string Of(GaletConfig cfg, string file)
        {
            string still;
            if (cfg == null || string.IsNullOrEmpty(file) || cfg.WallpaperStills == null) return null;
            if (!cfg.WallpaperStills.TryGetValue(file.ToLowerInvariant(), out still) || string.IsNullOrEmpty(still)) return null;
            return File.Exists(still) ? still : null;
        }

        /// <summary>Fige ce fond sur une image, ou lui rend son animation (null).</summary>
        public static void Set(GaletConfig cfg, string file, string still)
        {
            if (cfg.WallpaperStills == null) cfg.WallpaperStills = new Dictionary<string, string>();
            if (still == null) cfg.WallpaperStills.Remove(file.ToLowerInvariant());
            else cfg.WallpaperStills[file.ToLowerInvariant()] = still;
        }
    }
}
