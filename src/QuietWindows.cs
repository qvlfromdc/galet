using System;
using System.IO;
using System.Runtime.InteropServices;

namespace Galet
{
    /// <summary>
    /// Coupe les bannières de Windows avec son propre mode « Ne pas déranger ». Les messages arrivent toujours dans le centre
    /// de notifications : les bulles de Galet les y lisent. Le réglage d'avant est rendu quand on l'arrête.
    /// </summary>
    static class QuietWindows
    {
        [ComImport, Guid("6bff4732-81ec-4ffb-ae67-b6c1bc29631f"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IQuietHours
        {
            [PreserveSig] int GetProfile([MarshalAs(UnmanagedType.LPWStr)] out string profile);
            [PreserveSig] int SetProfile([MarshalAs(UnmanagedType.LPWStr)] string profile);
        }

        const string Silent = "Microsoft.QuietHoursProfile.AlarmsOnly"; // seules les alarmes passent
        static string StateFile { get { return Path.Combine(GaletConfig.Folder, "notifications-windows.txt"); } }
        static DateTime checkedAt;

        static IQuietHours Open() { return (IQuietHours)Activator.CreateInstance(Type.GetTypeFromCLSID(new Guid("f53321fa-34f8-4b7f-b9a3-361877cb94cf"))); }

        /// <summary>Coupe les bannières ; revérifié de temps en temps, Windows pouvant les rallumer.</summary>
        public static void On()
        {
            if ((DateTime.UtcNow - checkedAt).TotalSeconds < 30 && checkedAt <= DateTime.UtcNow) return;
            checkedAt = DateTime.UtcNow;
            try
            {
                var q = Open();
                string now;
                if (q.GetProfile(out now) != 0 || now == Silent) return;
                if (!File.Exists(StateFile)) File.WriteAllText(StateFile, now ?? "");
                int hr = q.SetProfile(Silent);
                Log.Write(hr == 0 ? "Bannières de Windows coupées." : "Bannières de Windows : erreur 0x" + hr.ToString("X8"));
            }
            catch (Exception ex) { Log.Write("Bannières de Windows : " + ex.Message); }
        }

        public static void Off()
        {
            checkedAt = DateTime.MinValue;
            try
            {
                if (!File.Exists(StateFile)) return; // on n'y a pas touché
                string before = File.ReadAllText(StateFile).Trim();
                var q = Open();
                string now;
                // Changé à la main entre-temps : on respecte.
                if (q.GetProfile(out now) == 0 && now == Silent && before.Length > 0) q.SetProfile(before);
                File.Delete(StateFile);
                Log.Write("Bannières de Windows rendues.");
            }
            catch (Exception ex) { Log.Write("Bannières de Windows : " + ex.Message); }
        }
    }
}
