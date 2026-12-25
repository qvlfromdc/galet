using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Reflection;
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
        const string FileName = "Galet.exe";
        const long MaxSize = 200L << 20;
        internal static string Address = Text("maj.txt"), Version = Text("version.txt"), PublicKey = Text("maj-cle.xml");
        internal static string InstallDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), @"Programs\Galet");
        static Thread thread;

        static string Text(string name)
        {
            using (var s = Assembly.GetExecutingAssembly().GetManifestResourceStream(name))
                return s == null ? "" : new StreamReader(s, Encoding.UTF8).ReadToEnd().Trim();
        }

        /// <summary>Chemin de la nouvelle version vérifiée, prête à s'installer (null s'il n'y en a pas).</summary>
        public static volatile string Ready;
        static string readyVersion;
        static string Dir { get { return Path.Combine(InstallDir, "maj"); } }
        static string Sheet { get { return Path.Combine(Dir, "fiche.txt"); } }
        static string Exe { get { return Path.Combine(Dir, FileName); } }

        // Seulement pour la copie installée : une version de développement ne se remplace pas toute seule.
        static bool Active
        {
            get
            {
                string here = AppDomain.CurrentDomain.BaseDirectory.TrimEnd('\\');
                return Address.Length > 0 && PublicKey.Length > 0 && string.Equals(here, InstallDir, StringComparison.OrdinalIgnoreCase);
            }
        }

        public static void Start()
        {
            if (thread != null || !Active) return;
            thread = new Thread(Loop) { IsBackground = true, Name = "Galet mises à jour", Priority = ThreadPriority.BelowNormal };
            thread.Start();
        }

        /// <summary>Avant d'afficher le dock : installe la version téléchargée la dernière fois, si on n'a pas cliqué sur « Relancer ».</summary>
        public static bool InstallPending()
        {
            try
            {
                if (!Active || !File.Exists(Sheet) || !GaletConfig.Load().AutoUpdate || Pending() == null) return false;
                Install();
                return true;
            }
            catch (Exception ex) { Log.Write("Mise à jour au démarrage : " + ex.Message); return false; }
        }

        static void Loop()
        {
            bool failed = false;
            DateTime check = DateTime.UtcNow.AddMinutes(1), ask = DateTime.MinValue;
            Thread.Sleep(20000);
            try { if (File.Exists(Sheet) && Pending() != null) Ready = Exe; else if (Directory.Exists(Dir)) Directory.Delete(Dir, true); } // reste de la mise à jour précédente
            catch { }
            while (true)
            {
                try
                {
                    if (Shell.Cfg.AutoUpdate && DateTime.UtcNow >= check)
                    {
                        check = DateTime.UtcNow.AddMinutes(15); // panne de réseau : nouvel essai bientôt
                        string before = readyVersion;
                        if (Fetch() != null) { Ready = Exe; if (readyVersion != before) ask = DateTime.MinValue; }
                        check = DateTime.UtcNow.AddHours(3);
                        failed = false;
                    }
                }
                catch (Exception ex) { if (!failed) Log.Write("Mise à jour : " + ex.Message); failed = true; }
                try
                {
                    if (Ready != null && Shell.Cfg.AutoUpdate && DateTime.UtcNow >= ask && FullscreenWatch.Monitor == IntPtr.Zero)
                    {
                        ask = DateTime.UtcNow.AddHours(4);
                        Shell.App.Dispatcher.BeginInvoke(new Action(Offer));
                    }
                }
                catch (Exception ex) { Log.Write("Mise à jour : " + ex.Message); }
                Thread.Sleep(30000);
            }
        }

        static void Offer()
        {
            Bubbles.Ask("Mise à jour prête", "Galet se relance en quelques secondes. Sinon, elle s'installera au prochain démarrage.", null, 45,
                new KeyValuePair<string, Action>("Relancer", Relaunch),
                new KeyValuePair<string, Action>("Plus tard", null));
        }

        /// <summary>« Relancer » : installe la nouvelle version, qui rouvre le dock et montre les nouveautés.</summary>
        public static void Relaunch()
        {
            try
            {
                if (Pending() == null) { Ready = null; throw new InvalidDataException("téléchargement abîmé"); }
                Install();
                Ready = null;
            }
            catch (Exception ex)
            {
                Log.Write("Mise à jour : " + ex.Message);
                Bubbles.Ask("La mise à jour n'a pas démarré", "Galet réessaiera plus tard.", null, 10, new KeyValuePair<string, Action>("D'accord", null));
            }
        }

        /// <summary>Lit une fiche et vérifie sa signature. Le nom « Galet » est signé avec : la fiche d'une autre appli est refusée.</summary>
        static string[] Read(string text)
        {
            string[] sheet = text.Replace("\r", "").Trim().Split('\n');
            if (sheet.Length != 4 || sheet[2] != FileName) throw new InvalidDataException("fiche illisible");
            if (!Signed("Galet\n" + sheet[0] + "\n" + sheet[1] + "\n" + sheet[2], sheet[3])) throw new InvalidDataException("signature refusée");
            return sheet;
        }

        static bool Newer(string version)
        {
            long mine, theirs;
            return long.TryParse(version, out theirs) && long.TryParse(Version, out mine) && theirs > mine;
        }

        static bool Matches(byte[] data, string hash)
        {
            using (var sha = SHA256.Create())
                return string.Equals(BitConverter.ToString(sha.ComputeHash(data)).Replace("-", ""), hash, StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>Version déjà téléchargée, revérifiée entièrement. Null si elle manque, est abîmée ou n'est pas plus récente.</summary>
        internal static string Pending()
        {
            try
            {
                if (!File.Exists(Sheet) || !File.Exists(Exe)) return null;
                var sheet = Read(File.ReadAllText(Sheet));
                if (!Newer(sheet[0]) || !Matches(File.ReadAllBytes(Exe), sheet[1])) return null;
                return readyVersion = sheet[0];
            }
            catch (Exception ex) { Log.Write("Mise à jour téléchargée : " + ex.Message); return null; }
        }

        /// <summary>Télécharge la nouvelle version et la vérifie. Renvoie son chemin, ou null si on est à jour.</summary>
        internal static string Fetch()
        {
            ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12;
            string text = Encoding.UTF8.GetString(Download(Address + "?" + DateTime.UtcNow.Ticks, 65536));
            var sheet = Read(text);
            if (!Newer(sheet[0])) return null;
            if (Pending() == sheet[0]) return Exe;

            byte[] data = Download(Address.Substring(0, Address.LastIndexOf('/') + 1) + FileName + "?" + sheet[0], MaxSize);
            if (!Matches(data, sheet[1])) throw new InvalidDataException("fichier incomplet ou différent");
            Directory.CreateDirectory(Dir);
            if (File.Exists(Sheet)) File.Delete(Sheet);
            File.WriteAllBytes(Exe, data);
            File.WriteAllText(Sheet, text); // la fiche en dernier : sans elle, le téléchargement ne compte pas
            readyVersion = sheet[0];
            Log.Write("Mise à jour " + sheet[0] + " téléchargée.");
            return Exe;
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

        static void Install()
        {
            // La fiche s'en va avant l'essai : si l'installation échoue, le dock repart normalement au lieu de recommencer en boucle.
            File.Delete(Sheet);
            Log.Write("Installation de la mise à jour.");
            Process.Start(new ProcessStartInfo(Exe, "--maj") { UseShellExecute = false, WorkingDirectory = InstallDir });
        }
    }
}
