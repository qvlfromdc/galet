using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;

namespace Galet
{
    /// <summary>
    /// Fonds d'écran collés à la fin du fichier à envoyer (voir outils\paquet.ps1) : un seul fichier, rien à décompresser à côté.
    /// À la fin de l'exe : nombre, puis (nom, couleurs, taille, données) pour chaque fond ; enfin la taille de l'exe seul et une marque.
    /// </summary>
    static class Payload
    {
        internal static readonly byte[] Mark = Encoding.ASCII.GetBytes("GALET-FONDS-001");

        /// <summary>Taille du programme seul, sans les fonds collés derrière.</summary>
        static long BaseLength(FileStream f)
        {
            int tail = Mark.Length + 8;
            if (f.Length < tail) return f.Length;
            f.Position = f.Length - tail;
            var r = new BinaryReader(f);
            long n = r.ReadInt64();
            return r.ReadBytes(Mark.Length).SequenceEqual(Mark) && n > 0 && n < f.Length - tail ? n : f.Length;
        }

        /// <summary>Le programme sans les fonds : c'est lui qu'on installe.</summary>
        public static byte[] Program(string exe)
        {
            using (var f = File.OpenRead(exe))
            {
                long n = BaseLength(f);
                f.Position = 0;
                return new BinaryReader(f).ReadBytes((int)n);
            }
        }

        /// <summary>Dépose les fonds dans le dossier et les range en tête de la bibliothèque. Ne touche pas au reste des réglages.</summary>
        public static void Install(string exe, string dir)
        {
            var files = new List<string>();
            var looks = new List<string>();
            using (var f = File.OpenRead(exe))
            {
                long start = BaseLength(f);
                if (start == f.Length) return;
                Directory.CreateDirectory(dir);
                f.Position = start;
                var r = new BinaryReader(f, Encoding.UTF8);
                int count = r.ReadInt32();
                for (int i = 0; i < count; i++)
                {
                    string name = Path.GetFileName(r.ReadString()), look = r.ReadString();
                    long size = r.ReadInt64(), next = f.Position + size;
                    string to = Path.Combine(dir, name);
                    if (!File.Exists(to) || new FileInfo(to).Length != size)
                    {
                        // Copié à côté puis renommé : une copie interrompue ne laisse jamais un fond abîmé.
                        string part = to + ".partiel";
                        using (var o = File.Create(part))
                        {
                            var buf = new byte[1 << 20];
                            for (long left = size; left > 0;)
                            {
                                int n = f.Read(buf, 0, (int)Math.Min(left, buf.Length));
                                if (n == 0) throw new EndOfStreamException("Fichier incomplet : il faut le retélécharger.");
                                o.Write(buf, 0, n);
                                left -= n;
                            }
                        }
                        File.Delete(to);
                        File.Move(part, to);
                    }
                    f.Position = next;
                    files.Add(to);
                    looks.Add(look);
                }
            }

            var cfg = GaletConfig.Load();
            bool first = cfg.Library.Count == 0 && string.IsNullOrEmpty(cfg.AnimatedWallpaper);
            for (int i = files.Count - 1; i >= 0; i--)
            {
                string p = files[i];
                if (cfg.BundledAdded.Any(b => string.Equals(b, p, StringComparison.OrdinalIgnoreCase))) continue; // déjà reçu (et peut-être retiré)
                cfg.BundledAdded.Add(p);
                if (!cfg.Library.Any(l => string.Equals(l, p, StringComparison.OrdinalIgnoreCase))) cfg.Library.Insert(0, p);
                if (looks[i].Length > 0) cfg.WallpaperLooks[p.ToLowerInvariant()] = looks[i];
            }
            if (first && files.Count > 0)
            {
                cfg.LookOwner = "";
                cfg.AnimatedWallpaper = files[0];
                cfg.FollowWallpaper();
            }
            cfg.Save();
            Log.Write("Fonds reçus : " + files.Count);
        }
    }
}
