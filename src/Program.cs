using System;
using System.Threading;
using System.Windows;
using System.Windows.Markup;

// Cible .NET Framework 4.8 : active la gestion du DPI par écran de WPF (rendu net sur chaque écran).
[assembly: System.Runtime.Versioning.TargetFramework(".NETFramework,Version=v4.8", FrameworkDisplayName = ".NET Framework 4.8")]

namespace Galet
{
    static class Program
    {
        const string MutexName = "Local\\Galet.Dock.SingleInstance";
        const string QuitEventName = "Local\\Galet.Dock.Quit";
        public const string ReloadEventName = "Local\\Galet.Dock.Reload";

        /// <summary>"--garder-barre" : ne pas masquer la barre des tâches Windows (pratique pour tester).</summary>
        public static bool KeepTaskbar;

        [STAThread]
        static int Main(string[] args)
        {
            // L'explorateur de fichiers : un programme à part, le dock n'est pas concerné.
            int files = Array.IndexOf(args, "--fichiers");
            if (files >= 0) return ExploFenetre.Start(files + 1 < args.Length ? args[files + 1] : null);

            // Un dossier ouvert d'un double-clic (voir FolderLink).
            int folder = Array.IndexOf(args, "--dossier");
            if (folder >= 0)
            {
                string path = folder + 1 < args.Length ? FolderLink.Clean(args[folder + 1]) : null;
                if (path != null && WindowsExplorer.Navigate(path)) return 0;
                return ExploFenetre.Start(path);
            }

            KeepTaskbar = Array.IndexOf(args, "--garder-barre") >= 0;
            bool quit = args.Length > 0 && (args[0] == "--quitter" || args[0] == "--quit");

            bool relaunch = Array.IndexOf(args, "--relance") >= 0;
            bool created;
            using (var mutex = new Mutex(true, MutexName, out created))
            {
                if (!created && relaunch)
                {
                    // Redémarrage après un plantage : on attend que l'ancienne instance ait libéré la place.
                    try { created = mutex.WaitOne(TimeSpan.FromSeconds(20)); }
                    catch (AbandonedMutexException) { created = true; }
                }
                if (!created)
                {
                    // Galet tourne déjà : "--quitter" lui demande de s'arrêter proprement.
                    if (quit)
                    {
                        EventWaitHandle ev;
                        if (EventWaitHandle.TryOpenExisting(QuitEventName, out ev)) { ev.Set(); ev.Dispose(); }
                    }
                    return 0;
                }
                if (quit) return 0;
                OldClient.Retire(); // deux docks ne tournent jamais ensemble
                if (Updater.InstallPending()) return 0; // la nouvelle version s'installe et relance le dock

                var quitEvent = new EventWaitHandle(false, EventResetMode.AutoReset, QuitEventName);
                Fluid.Setup();
                var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
                app.Resources.MergedDictionaries.Add((ResourceDictionary)XamlReader.Parse(Styles));

                AppDomain.CurrentDomain.UnhandledException += delegate (object s, UnhandledExceptionEventArgs e)
                {
                    Log.Write("Erreur fatale : " + e.ExceptionObject);
                    WindowsTaskbar.Restore();
                    RelaunchSelf(); // Galet (dock + fond animé) doit tourner en continu
                };
                AppDomain.CurrentDomain.ProcessExit += delegate { WindowsTaskbar.Restore(); };
                app.DispatcherUnhandledException += delegate (object s, System.Windows.Threading.DispatcherUnhandledExceptionEventArgs e)
                {
                    Log.Write("Erreur : " + e.Exception);
                    e.Handled = true;
                };
                app.SessionEnding += delegate { WindowsTaskbar.Restore(); };

                var waiter = new Thread(delegate ()
                {
                    quitEvent.WaitOne();
                    app.Dispatcher.BeginInvoke(new Action(delegate { if (Shell.App != null) Shell.Shutdown(); else app.Shutdown(); }));
                }) { IsBackground = true };
                waiter.Start();

                // Le lanceur de réglages signale « config modifiée » : on applique sans redémarrer.
                var reloadEvent = new EventWaitHandle(false, EventResetMode.AutoReset, ReloadEventName);
                var reloader = new Thread(delegate ()
                {
                    while (true)
                    {
                        reloadEvent.WaitOne();
                        app.Dispatcher.BeginInvoke(new Action(delegate { if (Shell.App != null) Shell.ReloadConfig(); }));
                    }
                }) { IsBackground = true };
                reloader.Start();

                app.Startup += delegate { Shell.Start(app); Heartbeat.Relaunch = RelaunchSelf; Heartbeat.Start(); Updater.Start(); WhatsNew.AfterUpdate(); };
                app.Run();
                WindowsTaskbar.Restore();
                return 0;
            }
        }

        static DateTime started = DateTime.UtcNow;

        /// <summary>Relance Galet après un plantage (pas en boucle : seulement s'il a tourné au moins 30 secondes).</summary>
        static bool RelaunchSelf()
        {
            try
            {
                if ((DateTime.UtcNow - started).TotalSeconds < 30) { Log.Write("Plantage trop tôt après le démarrage : pas de relance automatique."); return false; }
                string exe = System.Diagnostics.Process.GetCurrentProcess().MainModule.FileName;
                System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(exe, "--relance") { UseShellExecute = false });
                Log.Write("Galet relancé automatiquement.");
                return true;
            }
            catch (Exception ex) { Log.Write("Relance impossible : " + ex.Message); return false; }
        }

        internal const string Styles = @"
<ResourceDictionary xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation'
                    xmlns:x='http://schemas.microsoft.com/winfx/2006/xaml'>
  <Style TargetType='ContextMenu'>
    <Setter Property='OverridesDefaultStyle' Value='True'/>
    <Setter Property='HasDropShadow' Value='False'/>
    <Setter Property='FontFamily' Value='Segoe UI Variable Text, Segoe UI'/>
    <Setter Property='Template'>
      <Setter.Value>
        <ControlTemplate TargetType='ContextMenu'>
          <Border Margin='14' Padding='5' CornerRadius='12' Background='{DynamicResource MenuBg}'
                  BorderBrush='{DynamicResource MenuBorder}' BorderThickness='1'>
            <Border.Effect><DropShadowEffect BlurRadius='26' ShadowDepth='6' Direction='270' Opacity='0.22'/></Border.Effect>
            <StackPanel IsItemsHost='True' KeyboardNavigation.DirectionalNavigation='Cycle'/>
          </Border>
        </ControlTemplate>
      </Setter.Value>
    </Setter>
  </Style>
  <Style TargetType='MenuItem'>
    <Setter Property='OverridesDefaultStyle' Value='True'/>
    <Setter Property='Foreground' Value='{DynamicResource MenuInk}'/>
    <Setter Property='FontSize' Value='13'/>
    <Setter Property='Template'>
      <Setter.Value>
        <ControlTemplate TargetType='MenuItem'>
          <Border x:Name='Bd' CornerRadius='7' Padding='8,7,16,7' Background='Transparent' MinWidth='210'>
            <Grid>
              <Grid.ColumnDefinitions><ColumnDefinition Width='22'/><ColumnDefinition Width='*'/></Grid.ColumnDefinitions>
              <TextBlock x:Name='Check' Text='&#xE73E;' FontFamily='Segoe Fluent Icons, Segoe MDL2 Assets' FontSize='12'
                         VerticalAlignment='Center' Visibility='Hidden'/>
              <ContentPresenter Grid.Column='1' ContentSource='Header' RecognizesAccessKey='False' VerticalAlignment='Center'/>
            </Grid>
          </Border>
          <ControlTemplate.Triggers>
            <Trigger Property='IsHighlighted' Value='True'>
              <Setter TargetName='Bd' Property='Background' Value='{DynamicResource MenuHover}'/>
            </Trigger>
            <Trigger Property='IsChecked' Value='True'>
              <Setter TargetName='Check' Property='Visibility' Value='Visible'/>
            </Trigger>
          </ControlTemplate.Triggers>
        </ControlTemplate>
      </Setter.Value>
    </Setter>
  </Style>
  <Style x:Key='GaletSep' TargetType='Separator'>
    <Setter Property='OverridesDefaultStyle' Value='True'/>
    <Setter Property='Template'>
      <Setter.Value>
        <ControlTemplate TargetType='Separator'>
          <Border Height='1' Margin='10,4' Background='{DynamicResource MenuSep}'/>
        </ControlTemplate>
      </Setter.Value>
    </Setter>
  </Style>
</ResourceDictionary>";
    }
}
