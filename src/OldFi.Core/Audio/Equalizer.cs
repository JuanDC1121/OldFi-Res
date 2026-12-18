namespace OldFi.Core.Audio;

/// <summary>
/// Ecualizador gráfico de 10 bandas (una por octava) en doble precisión. Baja el nivel general lo justo
/// para que las subidas no saturen. Los cambios se aplican con una rampa corta, sin chasquidos.
/// </summary>
public sealed class Equalizer
{
    public const double MaxGain = 12;
    public static readonly double[] Frequencies = [31.25, 62.5, 125, 250, 500, 1000, 2000, 4000, 8000, 16000];

    private const int Step = 64;
    private const double Q = 1.41;
    private static readonly double[] Flat = new double[10];

    private readonly int _rate, _channels, _bands;
    private readonly double[] _gains = new double[10];
    private readonly Biquad[] _filters = new Biquad[10];
    private readonly double[] _s1, _s2;
    private double[]? _target;
    private double _preamp, _targetPreamp;
    private int _flatFrames = int.MaxValue;

    private struct Biquad { public double B0, B1, B2, A1, A2; }

    public Equalizer(int sampleRate, int channels)
    {
        (_rate, _channels) = (sampleRate, channels);
        _bands = Frequencies.Count(f => f < sampleRate * 0.45);
        _s1 = new double[10 * channels];
        _s2 = new double[10 * channels];
    }

    public static bool IsFlat(double[]? gains) => gains == null || Array.TrueForAll(gains, g => g == 0);

    /// <summary>Procesa en el sitio. Devuelve false, sin tocar nada, si está plano.</summary>
    public bool Process(double[] samples, int frames, double[]? gains)
    {
        gains ??= Flat;
        if (!ReferenceEquals(gains, _target))
        {
            bool first = _target == null;
            _target = gains;
            _targetPreamp = -PeakDb(gains, _rate);
            if (first)
            {
                Array.Copy(gains, _gains, 10);
                _preamp = _targetPreamp;
                for (int b = 0; b < _bands; b++) _filters[b] = Design(Frequencies[b], _gains[b], _rate);
            }
        }
        if (IsFlat(gains) && IsFlat(_gains) && _preamp == 0)
        {
            // Dejar que se apague el eco de los filtros antes de volver al audio intacto.
            if (_flatFrames >= _rate / 2) return false;
            _flatFrames += frames;
        }
        else _flatFrames = 0;

        double slope = 240.0 * Step / _rate; // dB por tramo
        for (int start = 0; start < frames; start += Step)
        {
            int n = Math.Min(Step, frames - start);
            for (int b = 0; b < _bands; b++)
            {
                if (_gains[b] == gains[b]) continue;
                _gains[b] = Approach(_gains[b], gains[b], slope);
                _filters[b] = Design(Frequencies[b], _gains[b], _rate);
            }
            for (int b = _bands; b < 10; b++) _gains[b] = gains[b];

            double from = Linear(_preamp);
            _preamp = Approach(_preamp, _targetPreamp, _targetPreamp < _preamp ? slope * 2 : slope);
            double to = Linear(_preamp);

            for (int c = 0; c < _channels; c++)
            {
                for (int i = 0, at = start * _channels + c; i < n; i++, at += _channels)
                    samples[at] *= from + (to - from) * (i + 1) / n;
                for (int b = 0; b < _bands; b++)
                {
                    var f = _filters[b];
                    int k = b * _channels + c;
                    double s1 = _s1[k], s2 = _s2[k];
                    for (int i = 0, at = start * _channels + c; i < n; i++, at += _channels)
                    {
                        double x = samples[at], y = f.B0 * x + s1;
                        s1 = f.B1 * x - f.A1 * y + s2;
                        s2 = f.B2 * x - f.A2 * y;
                        samples[at] = y;
                    }
                    (_s1[k], _s2[k]) = (s1, s2);
                }
            }
        }
        return true;
    }

    private static double Approach(double value, double target, double step) =>
        Math.Abs(target - value) <= step ? target : value + Math.Sign(target - value) * step;

    private static double Linear(double db) => db == 0 ? 1 : Math.Pow(10, db / 20);

    private static Biquad Design(double frequency, double gain, int rate)
    {
        double a = Math.Pow(10, gain / 40), w = 2 * Math.PI * frequency / rate;
        double alpha = Math.Sin(w) / (2 * Q), cos = Math.Cos(w), a0 = 1 + alpha / a;
        return new Biquad
        {
            B0 = (1 + alpha * a) / a0, B1 = -2 * cos / a0, B2 = (1 - alpha * a) / a0,
            A1 = -2 * cos / a0, A2 = (1 - alpha / a) / a0
        };
    }

    /// <summary>Ganancia total, en dB, a una frecuencia (sin contar la bajada del nivel general).</summary>
    public static double ResponseDb(double[] gains, double frequency, int rate)
    {
        double w = 2 * Math.PI * frequency / rate, total = 0;
        var z = System.Numerics.Complex.FromPolarCoordinates(1, -w);
        for (int b = 0; b < 10; b++)
        {
            if (gains[b] == 0 || Frequencies[b] >= rate * 0.45) continue;
            var f = Design(Frequencies[b], gains[b], rate);
            var h = (f.B0 + f.B1 * z + f.B2 * z * z) / (1 + f.A1 * z + f.A2 * z * z);
            total += 20 * Math.Log10(h.Magnitude);
        }
        return total;
    }

    private static double PeakDb(double[] gains, int rate)
    {
        if (IsFlat(gains)) return 0;
        double peak = 0, top = Math.Min(20000, rate * 0.49);
        for (int i = 0; i <= 240; i++)
            peak = Math.Max(peak, ResponseDb(gains, 20 * Math.Pow(top / 20, i / 240.0), rate));
        return peak;
    }
}
