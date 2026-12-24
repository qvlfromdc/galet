using System;
using System.Diagnostics;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace Galet
{
    /// <summary>
    /// Fluidité maximale, quitte à consommer un peu plus :
    /// - les animations WPF sont bridées à 60 images/s par défaut : on les cale sur l'écran le plus rapide (144 Hz…) ;
    /// - Galet passe en priorité « supérieure à la normale » pour ne pas saccader quand le PC travaille ;
    /// - rendu toujours par la carte graphique.
    /// À appeler au tout début, avant la création de la moindre animation.
    /// </summary>
    static class Fluid
    {
        static bool done;

        public static void Setup()
        {
            if (done) return;
            done = true;
            int hz = 60;
            try
            {
                foreach (var s in System.Windows.Forms.Screen.AllScreens)
                {
                    var dm = new DEVMODE { dmSize = (short)System.Runtime.InteropServices.Marshal.SizeOf(typeof(DEVMODE)) };
                    if (EnumDisplaySettings(s.DeviceName, -1 /*ENUM_CURRENT_SETTINGS*/, ref dm) && dm.dmDisplayFrequency > hz)
                        hz = dm.dmDisplayFrequency;
                }
            }
            catch { }
            hz = Math.Max(120, Math.Min(360, hz));
            try { Timeline.DesiredFrameRateProperty.OverrideMetadata(typeof(Timeline), new FrameworkPropertyMetadata { DefaultValue = hz }); }
            catch { }
            try { RenderOptions.ProcessRenderMode = System.Windows.Interop.RenderMode.Default; } catch { }
            try { using (var p = Process.GetCurrentProcess()) p.PriorityClass = ProcessPriorityClass.AboveNormal; } catch { }
        }

        [System.Runtime.InteropServices.DllImport("user32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
        static extern bool EnumDisplaySettings(string device, int mode, ref DEVMODE dm);

        [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential, CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
        struct DEVMODE
        {
            [System.Runtime.InteropServices.MarshalAs(System.Runtime.InteropServices.UnmanagedType.ByValTStr, SizeConst = 32)] public string dmDeviceName;
            public short dmSpecVersion, dmDriverVersion, dmSize, dmDriverExtra;
            public int dmFields, dmPositionX, dmPositionY, dmDisplayOrientation, dmDisplayFixedOutput;
            public short dmColor, dmDuplex, dmYResolution, dmTTOption, dmCollate;
            [System.Runtime.InteropServices.MarshalAs(System.Runtime.InteropServices.UnmanagedType.ByValTStr, SizeConst = 32)] public string dmFormName;
            public short dmLogPixels;
            public int dmBitsPerPel, dmPelsWidth, dmPelsHeight, dmDisplayFlags, dmDisplayFrequency;
            public int dmICMMethod, dmICMIntent, dmMediaType, dmDitherType, dmReserved1, dmReserved2, dmPanningWidth, dmPanningHeight;
        }
    }
}
