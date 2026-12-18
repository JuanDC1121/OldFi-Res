namespace OldFi.Core.Audio;

/// <summary>
/// Pasa las muestras al formato del dispositivo. Con el balance centrado, el ecualizador plano y el volumen al máximo solo
/// rellena con ceros los bits que sobran, así que el valor de cada muestra no cambia.
/// </summary>
public sealed class PcmConverter(int sourceBits, int sourceChannels, int outputChannels, int containerBits, int validBits,
    int sampleRate = 48000)
{
    private readonly Random _random = new(1);
    private readonly Equalizer _equalizer = new(sampleRate, outputChannels);
    private double[] _work = [];
    private readonly double[] _gain = new double[outputChannels];
    private bool _started;

    public int BytesPerFrame => outputChannels * containerBits / 8;

    /// <param name="balance">De -1 (solo izquierda) a 1 (solo derecha); 0 es el centro.</param>
    public static (double Left, double Right) Gains(double balance)
    {
        balance = Math.Clamp(balance, -1, 1);
        return (balance > 0 ? 1 - balance : 1, balance < 0 ? 1 + balance : 1);
    }

    /// <param name="equalizer">Ganancia en dB de cada banda de <see cref="Equalizer"/>, o null.</param>
    /// <param name="volume">Ganancia general, de 0 a 1.</param>
    public void Convert(ReadOnlySpan<int> source, Span<byte> target, int frames, double balance, double[]? equalizer = null, double volume = 1)
    {
        var (left, right) = Gains(balance);
        double GainOf(int channel) => volume * (channel == 0 ? left : channel == 1 ? right : 1);
        if (!_started)
            for (int c = 0; c < outputChannels; c++) _gain[c] = GainOf(c);
        _started = true;

        int count = frames * outputChannels;
        if (_work.Length < count) _work = new double[count];
        for (int f = 0, i = 0; f < frames; f++)
            for (int c = 0; c < outputChannels; c++)
                _work[i++] = source[f * sourceChannels + Math.Min(c, sourceChannels - 1)];

        bool equalized = _equalizer.Process(_work, frames, equalizer);
        bool untouched = true;
        for (int c = 0; c < outputChannels; c++)
        {
            double from = _gain[c], to = GainOf(c);
            if (from == 1 && to == 1) continue;
            untouched = false;
            // La rampa evita chasquidos mientras se mueve un control.
            double step = (to - from) / Math.Max(frames, 1);
            for (int f = 0, i = c; f < frames; f++, i += outputChannels) _work[i] *= from + step * f;
            _gain[c] = to;
        }

        if (equalized || !untouched)
        {
            double scale = Math.Pow(2, validBits - sourceBits), max = Math.Pow(2, validBits - 1);
            bool dither = validBits < 24;
            int pad = containerBits - validBits;
            for (int i = 0; i < count; i++)
            {
                double v = _work[i] * scale;
                if (dither && v != 0) v += _random.NextDouble() - _random.NextDouble();
                Store(target, i, (int)Math.Clamp(Math.Round(v), -max, max - 1) << pad);
            }
        }
        else
        {
            int shift = containerBits - sourceBits;
            for (int f = 0, i = 0; f < frames; f++)
                for (int c = 0; c < outputChannels; c++)
                    Store(target, i++, source[f * sourceChannels + Math.Min(c, sourceChannels - 1)] << shift);
        }
    }

    private void Store(Span<byte> target, int index, int value)
    {
        switch (containerBits)
        {
            case 16:
                target[index * 2] = (byte)value;
                target[index * 2 + 1] = (byte)(value >> 8);
                break;
            case 24:
                target[index * 3] = (byte)value;
                target[index * 3 + 1] = (byte)(value >> 8);
                target[index * 3 + 2] = (byte)(value >> 16);
                break;
            default:
                BitConverter.TryWriteBytes(target[(index * 4)..], value);
                break;
        }
    }
}
