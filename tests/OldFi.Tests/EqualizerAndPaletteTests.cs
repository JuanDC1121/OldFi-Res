using OldFi.Core.Audio;
using OldFi.Core.Theming;

namespace OldFi.Tests;

public class EqualizerTests
{
    private static double[] Gains(params (int Band, double Db)[] set)
    {
        var g = new double[10];
        foreach (var (band, db) in set) g[band] = db;
        return g;
    }

    /// <summary>Nivel de salida, en dB, de un tono puro tras el ecualizador.</summary>
    private static double Measure(double[] gains, double frequency, int rate)
    {
        var eq = new Equalizer(rate, 2);
        int block = 1000, blocks = rate / block;
        double input = 0, output = 0;
        var s = new double[block * 2];
        for (int b = 0, t = 0; b < blocks; b++)
        {
            double sum = 0;
            for (int i = 0; i < block; i++, t++)
            {
                s[i * 2] = s[i * 2 + 1] = 1000 * Math.Sin(2 * Math.PI * frequency * t / rate);
                sum += s[i * 2] * s[i * 2];
            }
            eq.Process(s, block, gains);
            if (b < blocks / 2) continue;
            input += sum;
            for (int i = 0; i < block; i++) output += s[i * 2 + 1] * s[i * 2 + 1];
        }
        return 10 * Math.Log10(output / input);
    }

    [Theory]
    [InlineData(44100)]
    [InlineData(48000)]
    [InlineData(96000)]
    public void Cada_banda_cambia_su_frecuencia_lo_indicado(int rate)
    {
        for (int b = 0; b < 10; b++)
            Assert.Equal(-9, Measure(Gains((b, -9)), Equalizer.Frequencies[b], rate), 0.1);
    }

    [Fact]
    public void Al_subir_una_banda_el_maximo_no_pasa_del_nivel_original()
    {
        var gains = Gains((1, 12), (2, 12), (3, 8));
        double peak = -99;
        for (double f = 25; f < 20000; f *= 1.12) peak = Math.Max(peak, Measure(gains, f, 48000));
        Assert.InRange(peak, -0.5, 0.1); // Ni satura ni baja más de lo necesario.
    }

    [Fact]
    public void Plano_no_toca_ni_un_bit_y_al_aplanar_vuelve_a_ser_exacto()
    {
        var random = new Random(3);
        var samples = new int[960];
        for (int i = 0; i < samples.Length; i++) samples[i] = random.Next(-8388608, 8388607);
        var c = new PcmConverter(24, 2, 2, 32, 24);
        var b = new byte[samples.Length * 4];
        bool Exact() => Enumerable.Range(0, samples.Length).All(i => BitConverter.ToInt32(b, i * 4) >> 8 == samples[i]);

        c.Convert(samples, b, 480, 0, new double[10]);
        Assert.True(Exact());
        for (int i = 0; i < 20; i++) c.Convert(samples, b, 480, 0, Gains((4, 6)));
        Assert.False(Exact());
        var flat = new double[10];
        for (int i = 0; i < 120; i++) c.Convert(samples, b, 480, 0, flat);
        Assert.True(Exact());
    }

    [Fact]
    public void Mover_una_banda_mientras_suena_no_da_chasquidos()
    {
        var eq = new Equalizer(48000, 1);
        var s = new double[480];
        double last = 0, jump = 0;
        double[] up = Gains((5, 12)), down = Gains((5, -12));
        for (int block = 0, t = 0; block < 100; block++)
        {
            for (int i = 0; i < 480; i++, t++) s[i] = Math.Sin(2 * Math.PI * 100 * t / 48000);
            eq.Process(s, 480, block % 20 < 10 ? up : down);
            foreach (var v in s) { jump = Math.Max(jump, Math.Abs(v - last)); last = v; }
        }
        Assert.True(jump < 0.03, jump.ToString()); // El propio tono avanza como mucho 0,0131 por muestra.
    }
}

public class PaletteTests
{
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void El_texto_se_lee_con_cualquier_caratula(bool dark)
    {
        var seeds = Enumerable.Range(0, 72).SelectMany(i => new[] { 0.05, 0.15, 0.3 }.Select(c => (ColorSeed?)new ColorSeed(i * Math.PI / 36, c))).Append(null);
        foreach (var seed in seeds)
        {
            var p = Palette.Build(dark, seed);
            foreach (var back in new[] { "Bg", "Surface", "Card", "Hover" })
                foreach (var front in new[] { "Text1", "Text2", "Text3", "Accent", "Good" })
                    Assert.True(Rgb.Contrast(p[front], p[back]) >= 4.5, $"{front} sobre {back}, {seed}: {Rgb.Contrast(p[front], p[back]):0.00}");
            Assert.True(Rgb.Contrast(p["OnAccent"], p["Accent"]) >= 4.5, $"OnAccent, {seed}");
        }
    }

    private static byte[] Image(params (byte R, byte G, byte B, int Count)[] parts) =>
        parts.SelectMany(p => Enumerable.Repeat(new[] { p.B, p.G, p.R, (byte)255 }, p.Count)).SelectMany(x => x).ToArray();

    [Fact]
    public void Elige_el_color_vivo_e_ignora_las_imagenes_grises()
    {
        Assert.Null(Palette.FromImage(Image((0, 0, 0, 500), (130, 130, 130, 500))));
        var seed = Palette.FromImage(Image((15, 15, 15, 800), (200, 30, 30, 200)));
        Assert.NotNull(seed);
        var accent = Palette.Build(true, seed)["Accent"];
        Assert.True(accent.R > accent.G && accent.R > accent.B);
    }
}
