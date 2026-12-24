using System;
using System.Collections.Generic;
using System.IO;
using System.Media;

namespace Galet
{
    /// <summary>
    /// Sons de l'interface, synthétisés à la volée (pas de fichiers) : courts, doux et à faible volume.
    /// </summary>
    static class Sounds
    {
        public static bool Enabled = true;

        // Chaque son : suite de notes (fréquence Hz, durée ms), enveloppe douce.
        public static readonly byte[] Tap = Make(new[] { 1320.0 }, new[] { 28 }, 0.10);
        public static readonly byte[] Tick = Make(new[] { 1760.0 }, new[] { 22 }, 0.08);
        public static readonly byte[] On = Make(new[] { 880.0, 1318.5 }, new[] { 45, 70 }, 0.11);
        public static readonly byte[] Off = Make(new[] { 1174.7, 784.0 }, new[] { 45, 70 }, 0.09);
        public static readonly byte[] Page = Glide(520, 880, 90, 0.07);
        public static readonly byte[] Success = Make(new[] { 1046.5, 1318.5, 1568.0 }, new[] { 70, 70, 160 }, 0.11);
        public static readonly byte[] Open = Make(new[] { 659.3, 987.8, 1318.5 }, new[] { 80, 80, 220 }, 0.08);

        static readonly Dictionary<byte[], SoundPlayer> players = new Dictionary<byte[], SoundPlayer>();

        public static void Play(byte[] wav)
        {
            if (!Enabled || wav == null) return;
            try
            {
                SoundPlayer p;
                if (!players.TryGetValue(wav, out p)) { p = new SoundPlayer(new MemoryStream(wav)); p.Load(); players[wav] = p; }
                p.Play();
            }
            catch { }
        }

        const int Rate = 44100;

        static byte[] Make(double[] freqs, int[] ms, double volume)
        {
            var samples = new List<short>();
            for (int n = 0; n < freqs.Length; n++)
            {
                int count = Rate * ms[n] / 1000;
                for (int i = 0; i < count; i++)
                {
                    double t = (double)i / Rate;
                    double env = Math.Min(1, i / (Rate * 0.004)) * Math.Exp(-5.0 * i / count); // attaque rapide, extinction douce
                    double v = Math.Sin(2 * Math.PI * freqs[n] * t) * 0.85 + Math.Sin(4 * Math.PI * freqs[n] * t) * 0.15;
                    samples.Add((short)(v * env * volume * short.MaxValue));
                }
            }
            return Wav(samples);
        }

        static byte[] Glide(double f0, double f1, int ms, double volume)
        {
            var samples = new List<short>();
            int count = Rate * ms / 1000;
            double phase = 0;
            for (int i = 0; i < count; i++)
            {
                double k = (double)i / count;
                phase += 2 * Math.PI * (f0 + (f1 - f0) * k) / Rate;
                double env = Math.Sin(Math.PI * k);
                samples.Add((short)(Math.Sin(phase) * env * volume * short.MaxValue));
            }
            return Wav(samples);
        }

        static byte[] Wav(List<short> samples)
        {
            using (var ms = new MemoryStream())
            using (var w = new BinaryWriter(ms))
            {
                int data = samples.Count * 2;
                w.Write(new[] { (byte)'R', (byte)'I', (byte)'F', (byte)'F' }); w.Write(36 + data);
                w.Write(new[] { (byte)'W', (byte)'A', (byte)'V', (byte)'E' });
                w.Write(new[] { (byte)'f', (byte)'m', (byte)'t', (byte)' ' }); w.Write(16); w.Write((short)1); w.Write((short)1);
                w.Write(Rate); w.Write(Rate * 2); w.Write((short)2); w.Write((short)16);
                w.Write(new[] { (byte)'d', (byte)'a', (byte)'t', (byte)'a' }); w.Write(data);
                foreach (var s in samples) w.Write(s);
                return ms.ToArray();
            }
        }
    }
}
