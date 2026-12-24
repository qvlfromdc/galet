using System;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Threading;

namespace Galet
{
    /// <summary>
    /// Mises à jour automatiques. L'adresse (ressource maj.txt) mène à une fiche de quatre lignes : version, empreinte SHA-256,
    /// nom du fichier, signature. Rien n'est lancé sans une signature faite avec la clé gardée sur le PC de l'auteur : même si
    /// la page en ligne était piratée, elle ne pourrait pas faire installer autre chose.
    /// </summary>
    static class Updater
    {
        [StructLayout(LayoutKind.Sequential)] struct LASTINPUTINFO { public int Size; public uint Time; }
        [DllImport("user32.dll")] static extern bool GetLastInputInfo(ref LASTINPUTINFO i);

        const long MaxSize = 200L << 20;
        internal static string Address = Text("maj.txt"), Version = Text("version.txt"), PublicKey = Text("maj-cle.xml");
        internal static string InstallDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), @"Programs\Galet");
        static Thread thread;

        static string Text(string name)
        {
            using (var s = Assembly.GetExecutingAssembly().GetManifestResourceStream(name))
                return s == null ? "" : new StreamReader(s, Encoding.UTF8).ReadToEnd().Trim();
        }

        public static void Start()
        {
            // Seulement pour la copie installée : une version de développement ne se remplace pas toute seule.
            string here = AppDomain.CurrentDomain.BaseDirectory.TrimEnd('\\');
            if (thread != null || Address.Length == 0 || PublicKey.Length == 0 || !string.Equals(here, InstallDir, StringComparison.OrdinalIgnoreCase)) return;
            thread = new Thread(Loop) { IsBackground = true, Name = "Galet mises à jour", Priority = ThreadPriority.BelowNormal };
            thread.Start();
        }

        static void Loop()
        {
            string ready = null;
            int minutes = 0;
            while (true)
            {
                Thread.Sleep(60000);
                try
                {
                    if (!Shell.Cfg.AutoUpdate) { minutes = 0; continue; }
                    // Deux minutes après le démarrage, puis toutes les trois heures.
                    if (ready == null && minutes++ % 180 == 1) ready = Fetch();
                    if (ready != null && Quiet()) { Install(ready); ready = null; }
                }
                catch (Exception ex) { ready = null; Log.Write("Mise à jour : " + ex.Message); }
            }
        }

        /// <summary>Télécharge la nouvelle version et la vérifie. Renvoie son chemin, ou null si on est à jour.</summary>
        internal static string Fetch()
        {
            ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12;
            string[] sheet = Encoding.UTF8.GetString(Download(Address + "?" + DateTime.UtcNow.Ticks, 65536)).Replace("\r", "").Trim().Split('\n');
            if (sheet.Length != 4) throw new InvalidDataException("fiche illisible");
            string version = sheet[0], hash = sheet[1], file = sheet[2];
            if (!Signed(version + "\n" + hash + "\n" + file, sheet[3])) throw new InvalidDataException("signature refusée");
            long mine, theirs;
            if (!long.TryParse(version, out theirs) || !long.TryParse(Version, out mine) || theirs <= mine) return null;

            byte[] data = Download(Address.Substring(0, Address.LastIndexOf('/') + 1) + Uri.EscapeDataString(file) + "?" + version, MaxSize);
            using (var sha = SHA256.Create())
                if (!string.Equals(BitConverter.ToString(sha.ComputeHash(data)).Replace("-", ""), hash, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException("fichier incomplet ou différent");
            string dir = Path.Combine(InstallDir, "maj"), path = Path.Combine(dir, "Galet.exe");
            Directory.CreateDirectory(dir);
            File.WriteAllBytes(path, data);
            Log.Write("Mise à jour " + version + " téléchargée.");
            return path;
        }

        internal static bool Signed(string text, string signature)
        {
            using (var rsa = new RSACryptoServiceProvider())
            {
                rsa.PersistKeyInCsp = false;
                rsa.FromXmlString(PublicKey);
                try { return rsa.VerifyData(Encoding.UTF8.GetBytes(text), "SHA256", Convert.FromBase64String(signature)); }
                catch (FormatException) { return false; }
            }
        }

        static byte[] Download(string url, long max)
        {
            var q = (HttpWebRequest)WebRequest.Create(url);
            q.UserAgent = "Galet";
            q.Timeout = q.ReadWriteTimeout = 30000;
            using (var r = q.GetResponse())
            using (var s = r.GetResponseStream())
            {
                var ms = new MemoryStream();
                var buf = new byte[81920];
                for (int n; (n = s.Read(buf, 0, buf.Length)) > 0;)
                {
                    ms.Write(buf, 0, n);
                    if (ms.Length > max) throw new InvalidDataException("fichier trop gros");
                }
                return ms.ToArray();
            }
        }

        /// <summary>Le dock disparaît une seconde ou deux : on attend une pause, hors jeu et réglages fermés.</summary>
        static bool Quiet()
        {
            Mutex m;
            if (Mutex.TryOpenExisting("Local\\Galet.Launcher", out m)) { m.Dispose(); return false; }
            if (FullscreenWatch.Monitor != IntPtr.Zero) return false;
            var i = new LASTINPUTINFO { Size = Marshal.SizeOf(typeof(LASTINPUTINFO)) };
            return GetLastInputInfo(ref i) && unchecked((uint)Environment.TickCount - i.Time) > 120000;
        }

        static void Install(string exe)
        {
            Log.Write("Installation de la mise à jour.");
            Process.Start(new ProcessStartInfo(exe, "--maj") { UseShellExecute = false, WorkingDirectory = Path.GetDirectoryName(exe) });
        }
    }
}
