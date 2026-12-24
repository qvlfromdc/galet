using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;

namespace Galet
{
    /// <summary>
    /// Petits sons de l'interface, fabriqués par calcul (aucun fichier audio) : lancement d'une appli, corbeille vidée,
    /// raccourci rangé, fenêtre calée, dossier ouvert, nouvelle notification. Plusieurs « packs » au choix.
    /// </summary>
    static class UiSound
    {
        /// <summary>Identifiant et nom affiché de chaque pack ("off" : silence).</summary>
        public static readonly string[][] Packs =
        {
            new[] { "off", "Aucun" }, new[] { "doux", "Doux" }, new[] { "bulle", "Bulle" }, new[] { "bois", "Bois" },
            new[] { "cristal", "Cristal" }, new[] { "retro", "Rétro" }
        };

        public static string Pack = "off";
        public static double Volume = 0.5;

        [DllImport("winmm.dll", EntryPoint = "PlaySoundW")] static extern bool PlaySound(IntPtr data, IntPtr module, uint flags);
        const uint SND_ASYNC = 0x1, SND_NODEFAULT = 0x2, SND_MEMORY = 0x4;

        // Chaque son joué reste épinglé en mémoire : Windows le lit pendant qu'on continue.
        static readonly Dictionary<string, GCHandle> cache = new Dictionary<string, GCHandle>();

        public static void Configure(string pack, double volume)
        {
            Pack = string.IsNullOrEmpty(pack) ? "off" : pack;
            Volume = volume <= 0 ? 0.5 : Math.Min(1, volume);
        }

        /// <summary>Joue le son d'un événement : launch, trash, store, snap, open, notify.</summary>
        public static void Play(string ev)
        {
            try
            {
                if (Pack == "off") return;
                string key = Pack + "|" + ev + "|" + Math.Round(Volume * 20);
                GCHandle h;
                lock (cache)
                {
                    if (!cache.TryGetValue(key, out h))
                    {
                        var wav = Wav(Pack, ev, Volume);
                        if (wav == null) return;
                        if (cache.Count > 80) return; // garde-fou (volume changé des dizaines de fois)
                        h = GCHandle.Alloc(wav, GCHandleType.Pinned);
                        cache[key] = h;
                    }
                }
                PlaySound(h.AddrOfPinnedObject(), IntPtr.Zero, SND_ASYNC | SND_NODEFAULT | SND_MEMORY);
            }
            catch { }
        }

        // ------------------------------------------------------------------ Partition de chaque événement

        /// <summary>Une note : fréquence (Hz), début et durée (s), force.</summary>
        struct Note { public double F, At, Len, Amp; public Note(double f, double at, double len, double amp) { F = f; At = at; Len = len; Amp = amp; } }

        static Note[] Score(string ev)
        {
            switch (ev)
            {
                case "launch": return new[] { new Note(523.25, 0, .16, .9), new Note(783.99, .075, .26, 1) };
                case "open": return new[] { new Note(659.25, 0, .14, .8) };
                case "store": return new[] { new Note(783.99, 0, .12, .8), new Note(523.25, .07, .22, .9) };
                case "trash": return new[] { new Note(440, 0, .11, .9), new Note(329.63, .08, .11, .85), new Note(220, .16, .26, 1) };
                case "snap": return new[] { new Note(392, 0, .09, .75) };
                case "notify": return new[] { new Note(880, 0, .13, .8), new Note(1174.66, .1, .3, .9) };
            }
            return null;
        }

        // ------------------------------------------------------------------ Synthèse

        const int Rate = 44100;

        public static byte[] Wav(string pack, string ev, double volume)
        {
            var notes = Score(ev);
            if (notes == null) return null;
            double total = 0;
            foreach (var n in notes) total = Math.Max(total, n.At + n.Len * Tail(pack));
            var mix = new double[(int)((total + 0.03) * Rate)];
            var rnd = new Random(7);
            foreach (var n in notes)
            {
                double len = n.Len * Tail(pack);
                int start = (int)(n.At * Rate), count = (int)(len * Rate);
                double phase = 0;
                for (int i = 0; i < count && start + i < mix.Length; i++)
                {
                    double t = i / (double)Rate, u = t / len; // u : 0 → 1 sur la durée de la note
                    double f = n.F, v;
                    switch (pack)
                    {
                        case "bulle":
                            f = n.F * (0.72 + 0.55 * Math.Min(1, u * 2.2));           // la note « monte » comme une bulle
                            phase += 2 * Math.PI * f / Rate;
                            v = Math.Sin(phase) * Math.Exp(-u * 5.5);
                            break;
                        case "bois":
                            phase += 2 * Math.PI * (f * 0.5) / Rate;                   // plus grave, frappe sèche
                            v = (Math.Sin(phase) + 0.45 * Math.Sin(phase * 4) * Math.Exp(-t * 90) + 0.25 * (rnd.NextDouble() * 2 - 1) * Math.Exp(-t * 260)) * Math.Exp(-u * 7);
                            break;
                        case "cristal":
                            phase += 2 * Math.PI * (f * 2) / Rate;                     // clochette : partiels non harmoniques
                            v = (Math.Sin(phase) + 0.42 * Math.Sin(phase * 2.76) * Math.Exp(-u * 4) + 0.2 * Math.Sin(phase * 5.4) * Math.Exp(-u * 8)) * Math.Exp(-u * 4.2) * 0.75;
                            break;
                        case "retro":
                            phase += 2 * Math.PI * f / Rate;                           // onde carrée, façon vieille console
                            v = (Math.Sin(phase) >= 0 ? 1 : -1) * 0.42 * (u < 0.8 ? 1 : (1 - u) / 0.2);
                            break;
                        default: // doux
                            phase += 2 * Math.PI * f / Rate;
                            v = (Math.Sin(phase) + 0.18 * Math.Sin(phase * 2)) * Math.Exp(-u * 4.6);
                            break;
                    }
                    double attack = Math.Min(1, t / 0.004);                           // pas de « clic » au début
                    double release = Math.Min(1, (len - t) / 0.01);
                    mix[start + i] += v * n.Amp * attack * Math.Max(0, release);
                }
            }
            double gain = 0.45 * Math.Max(0.05, Math.Min(1, volume));
            using (var ms = new MemoryStream())
            using (var w = new BinaryWriter(ms))
            {
                int bytes = mix.Length * 2;
                w.Write(new[] { 'R', 'I', 'F', 'F' }); w.Write(36 + bytes); w.Write(new[] { 'W', 'A', 'V', 'E' });
                w.Write(new[] { 'f', 'm', 't', ' ' }); w.Write(16); w.Write((short)1); w.Write((short)1);
                w.Write(Rate); w.Write(Rate * 2); w.Write((short)2); w.Write((short)16);
                w.Write(new[] { 'd', 'a', 't', 'a' }); w.Write(bytes);
                foreach (var s in mix) w.Write((short)Math.Round(Math.Max(-1, Math.Min(1, s * gain)) * 32767));
                return ms.ToArray();
            }
        }

        /// <summary>Certains packs laissent résonner les notes plus longtemps.</summary>
        static double Tail(string pack) { return pack == "cristal" ? 2.2 : pack == "bois" ? 0.8 : pack == "retro" ? 0.7 : 1; }
    }
}
