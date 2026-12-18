using OldFi.Core.Audio;
using OldFi.Core.Library;

namespace OldFi.Tests;

public class PcmConverterTests
{
    private static int Read24(byte[] b, int at) => ((b[at] << 8) | (b[at + 1] << 16) | (b[at + 2] << 24)) >> 8;

    [Fact]
    public void Centrado_conserva_cada_muestra()
    {
        int[] samples = [0, 1, -1, 8388607, -8388608, 123456, -654321, 42];
        var out32 = new byte[32];
        new PcmConverter(24, 2, 2, 32, 24).Convert(samples, out32, 4, 0);
        for (int i = 0; i < 8; i++) Assert.Equal(samples[i], BitConverter.ToInt32(out32, i * 4) >> 8);

        var out24 = new byte[24];
        new PcmConverter(24, 2, 2, 24, 24).Convert(samples, out24, 4, 0);
        for (int i = 0; i < 8; i++) Assert.Equal(samples[i], Read24(out24, i * 3));

        int[] cd = [32767, -32768];
        var out16 = new byte[4];
        new PcmConverter(16, 2, 2, 16, 16).Convert(cd, out16, 1, 0);
        Assert.Equal(32767, BitConverter.ToInt16(out16, 0));
        Assert.Equal(-32768, BitConverter.ToInt16(out16, 2));
    }

    [Theory]
    [InlineData(0.5, 500000, 1000000)]
    [InlineData(-0.25, 1000000, 750000)]
    [InlineData(1, 0, 1000000)]
    [InlineData(-1, 1000000, 0)]
    public void El_balance_baja_solo_el_lado_contrario(double balance, int left, int right)
    {
        var b = new byte[8];
        new PcmConverter(24, 2, 2, 32, 24).Convert([1000000, 1000000], b, 1, balance);
        Assert.Equal(left, BitConverter.ToInt32(b, 0) >> 8);
        Assert.Equal(right, BitConverter.ToInt32(b, 4) >> 8);
    }

    [Fact]
    public void Al_volver_al_centro_vuelve_a_ser_exacto()
    {
        var c = new PcmConverter(24, 2, 2, 32, 24);
        var b = new byte[8];
        c.Convert([999, -999], b, 1, 0.3);
        c.Convert([999, -999], b, 1, 0);
        c.Convert([999, -999], b, 1, 0);
        Assert.Equal(999, BitConverter.ToInt32(b, 0) >> 8);
        Assert.Equal(-999, BitConverter.ToInt32(b, 4) >> 8);
    }

    [Fact]
    public void Mono_suena_por_los_dos_lados()
    {
        var b = new byte[4];
        new PcmConverter(16, 1, 2, 16, 16).Convert([1234], b, 1, 0);
        Assert.Equal(1234, BitConverter.ToInt16(b, 0));
        Assert.Equal(1234, BitConverter.ToInt16(b, 2));
    }
}

public class PlayQueueTests
{
    private static PlayQueue Queue(params string[] items)
    {
        var q = new PlayQueue(new Random(7));
        q.Set(items, items[0]);
        return q;
    }

    [Fact]
    public void Avanza_en_orden_y_termina()
    {
        var q = Queue("a", "b");
        Assert.Equal("b", q.PeekNext());
        Assert.Equal("b", q.MoveNext(true));
        Assert.Null(q.PeekNext());
        Assert.Null(q.MoveNext(true));
        Assert.Equal("b", q.Current);
    }

    [Fact]
    public void Repetir_una_solo_afecta_al_final_automatico()
    {
        var q = Queue("a", "b");
        q.Repeat = RepeatMode.One;
        Assert.Equal("a", q.MoveNext(true));
        Assert.Equal("b", q.MoveNext(false));
        Assert.Equal("a", q.MoveNext(false));
    }

    [Fact]
    public void Aleatorio_no_repite_y_al_quitarlo_recupera_el_orden()
    {
        var items = Enumerable.Range(0, 30).Select(i => i.ToString()).ToArray();
        var q = Queue(items);
        q.JumpTo(10);
        q.Shuffle = true;
        Assert.Equal("10", q.Current);
        Assert.Equal(items.Order(), q.Items.Order());
        Assert.NotEqual(items, q.Items);
        Assert.Equal(q.PeekNext(), q.MoveNext(true));
        var playing = q.Current;
        q.Shuffle = false;
        Assert.Equal(items, q.Items);
        Assert.Equal(playing, q.Current);
    }

    [Fact]
    public void Reproducir_a_continuacion_y_anadir_al_final()
    {
        var q = Queue("a", "b");
        q.PlayNext(["x"]);
        q.Append(["z"]);
        Assert.Equal(["a", "x", "b", "z"], q.Items);
    }
}

public class LibraryTests
{
    [Fact]
    public void Respeta_el_orden_de_los_numeros()
    {
        var dir = Directory.CreateTempSubdirectory("oldfi");
        try
        {
            foreach (var n in new[] { "10 - c.flac", "2 - b.flac", "1 - a.flac", "nota.txt" }) File.WriteAllText(Path.Combine(dir.FullName, n), "");
            var sub = dir.CreateSubdirectory("Sub");
            File.WriteAllText(Path.Combine(sub.FullName, "1 - d.flac"), "");
            Assert.Equal(["1 - a.flac", "2 - b.flac", "10 - c.flac", "1 - d.flac"], MusicFolders.AllTracks(dir.FullName).Select(Path.GetFileName));
        }
        finally { dir.Delete(true); }
    }

    [Theory]
    [InlineData("01 - LETAL - Junior H.flac", "LETAL - Junior H")]
    [InlineData("703 - Homer.flac", "Homer")]
    [InlineData("100k - Fuerza Regida.flac", "100k - Fuerza Regida")]
    [InlineData("22.flac", "22")]
    public void Nombre_sin_numero(string file, string expected) => Assert.Equal(expected, TrackInfo.CleanName(file));
}

public class VolumeAndWaveformTests
{
    [Fact]
    public void El_volumen_baja_los_dos_lados_y_al_maximo_es_exacto()
    {
        var b = new byte[8];
        var c = new PcmConverter(24, 2, 2, 32, 24);
        c.Convert([8000000, -4000000], b, 1, 0, null, 0.125);
        Assert.Equal(1000000, BitConverter.ToInt32(b, 0) >> 8);
        Assert.Equal(-500000, BitConverter.ToInt32(b, 4) >> 8);
        c.Convert([8000000, -4000000], b, 1, 0);
        c.Convert([8000001, -4000001], b, 1, 0);
        Assert.Equal(8000001, BitConverter.ToInt32(b, 0) >> 8);
        Assert.Equal(-4000001, BitConverter.ToInt32(b, 4) >> 8);
    }

    [Fact]
    public void Volumen_cero_es_silencio_absoluto()
    {
        var b = new byte[4];
        new PcmConverter(16, 2, 2, 16, 16).Convert([30000, -30000], b, 1, 0, null, 0);
        Assert.Equal(new byte[4], b);
    }

    private sealed class HalfLoud : IAudioDecoder
    {
        private long _at;
        public int SampleRate => 48000;
        public int Channels => 2;
        public int BitsPerSample => 16;
        public long TotalFrames => 60000;
        public string FormatName => "";
        public bool IsLossless => true;
        public int Read(int[] buffer, int maxFrames)
        {
            int n = (int)Math.Min(maxFrames, TotalFrames - _at);
            for (int i = 0; i < n; i++, _at++) buffer[i * 2] = buffer[i * 2 + 1] = _at < 30000 ? 5000 : 20000;
            return n;
        }
        public void Seek(long frame) => _at = frame;
        public void Dispose() { }
    }

    [Fact]
    public void La_onda_refleja_el_nivel_de_cada_tramo()
    {
        var w = Waveform.Analyze(new HalfLoud(), null, default)!;
        Assert.All(w.Take(300), v => Assert.Equal(0.25f, v, 3));
        Assert.All(w.Skip(300), v => Assert.Equal(1f, v, 3));
    }
}
