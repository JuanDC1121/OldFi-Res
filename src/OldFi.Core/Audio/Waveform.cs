using System.Diagnostics;

namespace OldFi.Core.Audio;

/// <summary>Silueta de una canción: el nivel de cada tramo, de 0 a 1, para dibujar la barra de reproducción.</summary>
public static class Waveform
{
    public const int Bars = 600;

    /// <param name="progress">Recibe la silueta a medio hacer varias veces por segundo.</param>
    public static float[]? Analyze(IAudioDecoder decoder, Action<float[]>? progress, CancellationToken token)
    {
        long total = decoder.TotalFrames;
        if (total <= 0) return null;
        int channels = decoder.Channels, n;
        var block = new int[4096 * channels];
        var sums = new double[Bars];
        var counts = new long[Bars];
        long frame = 0;
        var clock = Stopwatch.StartNew();

        while ((n = decoder.Read(block, 4096)) > 0)
        {
            token.ThrowIfCancellationRequested();
            for (int i = 0, at = 0; i < n; i++, frame++)
            {
                double power = 0;
                for (int c = 0; c < channels; c++, at++) power += (double)block[at] * block[at];
                int bar = (int)Math.Min(Bars - 1, frame * Bars / total);
                sums[bar] += power;
                counts[bar]++;
            }
            if (progress != null && clock.ElapsedMilliseconds > 150)
            {
                progress(Normalize(sums, counts));
                clock.Restart();
            }
        }
        return Normalize(sums, counts);
    }

    private static float[] Normalize(double[] sums, long[] counts)
    {
        var level = new float[Bars];
        for (int i = 0; i < Bars; i++) level[i] = counts[i] == 0 ? 0 : (float)Math.Sqrt(sums[i] / counts[i]);
        float max = level.Max();
        if (max > 0)
            for (int i = 0; i < Bars; i++) level[i] /= max;
        return level;
    }
}
