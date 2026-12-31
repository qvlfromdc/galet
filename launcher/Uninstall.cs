using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Windows;

namespace Galet
{
    /// <summary>
    /// Désinstallation propre : tout ce que Galet a changé sur le PC est remis comme avant (raccourcis rangés dans les
    /// dossiers du bureau, icônes stylisées, fond d'écran, barre des tâches Windows, démarrage automatique), puis le
    /// raccourci du menu Démarrer et le dossier d'installation sont supprimés.
    /// </summary>
    partial class LauncherWindow
    {
        void WireUninstall()
        {
            El<System.Windows.Controls.Button>("BtnUninstall").Click += delegate { Uninstall(); };
            Closing += (s, e) => { if (uninstalling) e.Cancel = true; }; // ne pas s'interrompre au milieu
        }

        bool uninstalling;

        /// <summary>Attend sans figer la fenêtre.</summary>
        static void Wait(int ms)
        {
            var frame = new System.Windows.Threading.DispatcherFrame();
            var t = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(ms) };
            t.Tick += delegate { t.Stop(); frame.Continue = false; };
            t.Start();
            System.Windows.Threading.Dispatcher.PushFrame(frame);
        }

        void Uninstall()
        {
            if (Ask("Désinstaller Galet ?",
                "La barre des tâches, les icônes et le fond d’écran de Windows reviennent. Les raccourcis rangés dans les dossiers retournent sur le bureau.", true, "Désinstaller") != 0) return;
            int keep = Ask("Garder tes réglages ?", "Si tu les gardes, tu les retrouveras en réinstallant Galet. Sinon ils sont supprimés pour de bon, sauvegardes comprises.", false, "Garder", "Supprimer");
            if (keep < 0) return;
            bool deleteSettings = keep == 1;

            uninstalling = true;
            Toast("Désinstallation en cours…");
            toastTimer.Stop(); // reste affichée jusqu'à la fin
            ui.IsEnabled = false;
            Cursor = System.Windows.Input.Cursors.Wait;
            string problem = null;
            try
            {
                // 1. Le bureau redevient celui de Windows. Le dock en marche applique ces réglages (icônes, fond d'écran).
                try { cfg = GaletConfig.Load(); } catch { }
                bool undo = cfg.DesktopFolders.Count > 0 || (cfg.IconStyle ?? "default") != "default" || !string.IsNullOrEmpty(cfg.AnimatedWallpaper);
                Backups.Snapshot(true);
                foreach (var f in cfg.DesktopFolders.ToList()) FolderStore.Dissolve(cfg, f);
                cfg.IconStyle = "default";
                cfg.AnimatedWallpaper = "";
                cfg.StartWithWindows = false;
                try { CursorThemes.Restore(cfg); } catch { } // curseurs de Windows
                ClaudeLien.Forget();
                cfg.DockClaude = false; cfg.ClaudeAsked = true;
                foldersEdited = true;
                Save();
                if (undo)
                {
                    if (!GaletRunning) StartGalet();
                    Wait(5000);
                }

                // 2. Le dock s'arrête : il remet la barre des tâches Windows.
                if (GaletRunning)
                {
                    StopGalet();
                    for (int i = 0; i < 60 && GaletRunning; i++) Wait(150);
                    if (GaletRunning) problem = "Le dock ne s'est pas arrêté : ferme-le puis relance la désinstallation.";
                }
                // Les fenêtres de l'explorateur de Galet ; jamais de force, une copie peut être en cours.
                if (problem == null) Installer.CloseRunning("GaletDock", Path.Combine(Installer.Dir, "GaletDock.exe"), false);
                if (problem == null)
                {
                    // 3. Démarrage automatique et raccourci.
                    try { Startup.Enabled = false; } catch { }
                    try { FolderLink.Off(); } catch { } // les dossiers se rouvrent avec Windows
                    foreach (var lnk in new[] { "Galet.lnk" })
                        try { File.Delete(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Programs), lnk)); } catch { }

                    // 4. Réglages (au choix).
                    if (deleteSettings)
                    {
                        string settings = GaletConfig.Folder;
                        try { Directory.Delete(settings, true); }
                        catch (Exception ex) { problem = "Le dossier des réglages n'a pas pu être supprimé entièrement :\n" + settings + "\n(" + ex.Message + ")"; }
                    }
                }
            }
            catch (Exception ex) { problem = ex.Message; }
            uninstalling = false;
            ui.IsEnabled = true;
            toastTimer.Start();
            Cursor = null;

            if (problem != null && GaletRunning)
            {
                Ask("La désinstallation s’est arrêtée", problem, false, "Compris");
                return;
            }

            // 5. Le dossier d'installation : ce programme s'y trouve, donc il est supprimé juste après sa fermeture.
            string here = AppDomain.CurrentDomain.BaseDirectory.TrimEnd('\\');
            bool installed = string.Equals(here, Installer.Dir.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase);
            if (installed)
            {
                try
                {
                    Process.Start(new ProcessStartInfo("cmd.exe", "/c ping -n 4 127.0.0.1 >nul & rmdir /s /q \"" + here + "\"")
                    {
                        UseShellExecute = false, CreateNoWindow = true,
                        WorkingDirectory = Environment.GetFolderPath(Environment.SpecialFolder.Windows)
                    });
                }
                catch { }
            }
            Ask("Galet est désinstallé", (problem ?? "Windows est comme avant.") +
                (installed ? "" : "\n\nCette copie n’a pas été supprimée, tu peux effacer le dossier toi-même :\n" + here), false, "Fermer");
            Application.Current.Shutdown();
        }
    }
}
