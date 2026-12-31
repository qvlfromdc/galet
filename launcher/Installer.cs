using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading;

namespace Galet
{
    /// <summary>
    /// Galet tient dans un seul fichier : Galet.exe contient le dock, l'image de l'intro et le fond animé.
    /// Au premier clic (et quand une nouvelle version arrive), tout est déposé dans %LOCALAPPDATA%\Programs\Galet,
    /// un raccourci est ajouté au menu Démarrer, puis la copie installée prend le relais.
    /// Les fichiers sont écrits par Galet lui-même : sans la marque « téléchargé d'Internet », le dock démarre
    /// tout de suite, sans blocage SmartScreen ni redémarrage du PC.
    /// </summary>
    static class Installer
    {
        internal static string TestDir;   // essais automatiques : dossier d'installation à part, rien d'autre de touché
        public static string Dir
        {
            get { if (TestDir != null) return TestDir; return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), @"Programs\Galet"); }
        }

        /// <summary>Installe si besoin et renvoie le Galet.exe installé à lancer à la place, ou null pour continuer ici.</summary>
        public static string Run()
        {
            string here = AppDomain.CurrentDomain.BaseDirectory;
            // Version de développement ou copie déjà installée : le dock est juste à côté.
            if (File.Exists(Path.Combine(here, "GaletDock.exe"))) return null;
            var asm = Assembly.GetExecutingAssembly();
            if (!asm.GetManifestResourceNames().Contains("GaletDock.exe")) return null;

            string dir = Dir;
            Directory.CreateDirectory(dir);
            CleanOld(dir);

            string dock = Path.Combine(dir, "GaletDock.exe");
            // Première installation : tout est nouveau, la fenêtre « Nouveautés » attendra la prochaine version.
            if (!File.Exists(dock) && TestDir == null)
                try { File.WriteAllText(Path.Combine(GaletConfig.Folder, "version-vue.txt"), "neuf"); } catch { }
            bool dockChanged = Write(dock, Resource(asm, "GaletDock.exe"));
            string launcher = Path.Combine(dir, "Galet.exe");
            bool launcherChanged = Write(launcher, Payload.Program(asm.Location));
            // L'ancienne fenêtre de réglages encore ouverte garderait la main : on la ferme pour que la nouvelle s'ouvre.
            if ((launcherChanged || dockChanged) && TestDir == null) CloseRunning("Galet", launcher);
            Write(Path.Combine(dir, @"intro\intro.jpg"), Resource(asm, "intro.jpg"));
            Write(Path.Combine(dir, @"intro\ouverture.mp4"), Resource(asm, "ouverture.mp4"));
            foreach (var fond in asm.GetManifestResourceNames().Where(r => r.StartsWith("fonds/")))
                Write(Path.Combine(dir, "fonds", fond.Substring(6)), Resource(asm, fond));

            // Nouvelle version alors que l'ancien dock tourne : on l'arrête, la copie installée le relancera.
            if (dockChanged && TestDir == null && DockRunning())
            {
                try
                {
                    Process.Start(new ProcessStartInfo(dock, "--quitter") { UseShellExecute = false, CreateNoWindow = true });
                    for (int i = 0; i < 40 && DockRunning(); i++) Thread.Sleep(150);
                }
                catch (Exception ex) { Log.Write("Mise à jour du dock : " + ex.Message); }
            }

            try { Payload.Install(asm.Location, Path.Combine(dir, "fonds")); }
            catch (Exception ex) { Log.Write("Fonds reçus : " + ex.Message); }
            if (TestDir == null) { OldClient.Retire(); OldClient.Import(dir); } // l'ancienne appli laisse sa place

            // Moteur d'Edge pour les fonds « web » : deux DLL de Microsoft posées à côté du dock.
            foreach (var dll in new[] { "Microsoft.Web.WebView2.Core.dll", "WebView2Loader.dll" })
            {
                try { Write(Path.Combine(dir, dll), Resource(asm, dll)); }
                catch (Exception ex) { Log.Write("Copie de " + dll + " : " + ex.Message); }
            }

            if (TestDir == null) 
            {
                string menu = Environment.GetFolderPath(Environment.SpecialFolder.Programs);
                Shortcut(Path.Combine(menu, "Galet.lnk"), Path.Combine(dir, "Galet.exe"));
            }
            Log.Write("Galet installé dans " + dir);
            return Path.Combine(dir, "Galet.exe");
        }

        internal static void CloseRunning(string name, string path, bool force = true)
        {
            int self = Process.GetCurrentProcess().Id;
            foreach (var p in Process.GetProcessesByName(name))
            {
                try
                {
                    if (p.Id == self) continue;
                    string file = p.MainModule.FileName;
                    // le fichier a pu être renommé en « .ancien-… » pour laisser la place au nouveau
                    if (!file.StartsWith(Path.GetDirectoryName(path), StringComparison.OrdinalIgnoreCase)) continue;
                    p.CloseMainWindow();
                    if (!p.WaitForExit(2000) && force) p.Kill();
                }
                catch { }
            }
        }

        internal static bool DockRunning()
        {
            Mutex m;
            if (Mutex.TryOpenExisting("Local\\Galet.Dock.SingleInstance", out m)) { m.Dispose(); return true; }
            return false;
        }

        static byte[] Resource(Assembly asm, string name)
        {
            using (var s = asm.GetManifestResourceStream(name))
            {
                if (s == null) return null;
                var ms = new MemoryStream();
                s.CopyTo(ms);
                return ms.ToArray();
            }
        }

        /// <summary>Écrit le fichier s'il est absent ou différent. Un fichier en cours d'utilisation est mis de côté
        /// (renommé, supprimé au prochain lancement) pour laisser la place au nouveau.</summary>
        static bool Write(string path, byte[] data)
        {
            if (data == null) return false;
            if (File.Exists(path) && new FileInfo(path).Length == data.Length && File.ReadAllBytes(path).SequenceEqual(data)) return false;
            Directory.CreateDirectory(Path.GetDirectoryName(path));
            try { File.WriteAllBytes(path, data); }
            catch (IOException)
            {
                File.Move(path, path + ".ancien-" + DateTime.Now.Ticks);
                File.WriteAllBytes(path, data);
            }
            catch (UnauthorizedAccessException)
            {
                File.Move(path, path + ".ancien-" + DateTime.Now.Ticks);
                File.WriteAllBytes(path, data);
            }
            return true;
        }

        static void CleanOld(string dir)
        {
            try
            {
                foreach (var f in Directory.GetFiles(dir, "*.ancien-*", SearchOption.AllDirectories))
                    try { File.Delete(f); } catch { }
            }
            catch { }
        }

        static void Shortcut(string lnk, string target)
        {
            try
            {
                var type = Type.GetTypeFromProgID("WScript.Shell");
                if (type == null) return;
                dynamic shell = Activator.CreateInstance(type);
                dynamic sc = shell.CreateShortcut(lnk);
                sc.TargetPath = target;
                sc.WorkingDirectory = Path.GetDirectoryName(target);
                sc.Description = "Galet";
                sc.IconLocation = target + ",0";
                sc.Save();
            }
            catch (Exception ex) { Log.Write("Raccourci du menu Démarrer : " + ex.Message); }
        }
    }
}
