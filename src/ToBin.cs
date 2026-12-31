using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;

namespace Galet
{
    /// <summary>Envoie des fichiers à la Corbeille de Windows (jamais d'effacement définitif).</summary>
    static class ToBin
    {
        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        struct SHFILEOPSTRUCT
        {
            public IntPtr hwnd; public uint wFunc; public string pFrom, pTo; public ushort fFlags;
            public bool fAnyOperationsAborted; public IntPtr hNameMappings; public string lpszProgressTitle;
        }
        [DllImport("shell32.dll", CharSet = CharSet.Unicode)] static extern int SHFileOperation(ref SHFILEOPSTRUCT op);

        static bool There(string p) { return File.Exists(p) || Directory.Exists(p); }

        /// <summary>Vrai si plus aucun de ces fichiers n'est à sa place.</summary>
        public static bool Send(IEnumerable<string> files)
        {
            var list = files.Where(There).ToList();
            if (list.Count == 0) return true;
            var from = new StringBuilder();
            foreach (var f in list) from.Append(Path.GetFullPath(f).TrimEnd('\\')).Append('\0');
            from.Append('\0');
            var op = new SHFILEOPSTRUCT
            {
                wFunc = 3 /*FO_DELETE*/, pFrom = from.ToString(),
                // Corbeille, sans question ; Windows prévient quand même si un fichier ne peut pas y aller.
                fFlags = 0x0040 /*ALLOWUNDO*/ | 0x0010 /*NOCONFIRMATION*/ | 0x0004 /*SILENT*/ | 0x0400 /*NOERRORUI*/ | 0x4000 /*WANTNUKEWARNING*/
            };
            int r = SHFileOperation(ref op);
            return r == 0 && !op.fAnyOperationsAborted && !list.Any(There);
        }
    }
}
