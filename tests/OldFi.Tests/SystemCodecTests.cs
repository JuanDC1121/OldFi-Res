using NAudio.MediaFoundation;
using NAudio.Wave;
using OldFi.Core.Audio;

namespace OldFi.Tests;

/// <summary>MP3 y M4A: se crean con los códecs de Windows y se vuelven a leer con el reproductor.</summary>
public class SystemCodecTests
{
    private sealed class Tone : IWaveProvider
    {
        private int _frame;
        public WaveFormat WaveFormat { get; } = new(44100, 16, 2);
        public int Read(byte[] buffer, int offset, int count)
        {
            int n = Math.Min(count / 4, 44100 * 4 - _frame);
            for (int i = 0; i < n; i++, _frame++)
            {
                short v = (short)(10000 * Math.Sin(2 * Math.PI * 440 * _frame / 44100));
                BitConverter.TryWriteBytes(buffer.AsSpan(offset + i * 4), v);
                BitConverter.TryWriteBytes(buffer.AsSpan(offset + i * 4 + 2), v);
            }
            return n * 4;
        }
    }

    [Theory]
    [InlineData(".mp3")]
    [InlineData(".m4a")]
    public void Lee_salta_y_conserva_el_nivel(string extension)
    {
        var path = Path.Combine(Path.GetTempPath(), $"oldfi-{Guid.NewGuid():N}{extension}");
        try
        {
            MediaFoundationApi.Startup();
            if (extension == ".mp3") MediaFoundationEncoder.EncodeToMp3(new Tone(), path, 192000);
            else MediaFoundationEncoder.EncodeToAac(new Tone(), path, 192000);

            using var file = new MemoryFile(path);
            using var d = AudioFormats.Open(file, default);
            Assert.False(d.IsLossless);
            Assert.Equal((44100, 2), (d.SampleRate, d.Channels));
            Assert.InRange(d.TotalFrames, 44100 * 3.8, 44100 * 4.3);

            Assert.InRange(Level(d), 6500, 7600); // 10000 / √2
            d.Seek(44100 * 2);
            Assert.InRange(Level(d), 6500, 7600);
            var block = new int[8192];
            long rest = 0;
            int n;
            while ((n = d.Read(block, 4096)) > 0) rest += n;
            Assert.InRange(rest, 44100 * 0.6, 44100 * 1.6);
        }
        finally { File.Delete(path); }
    }

    /// <summary>Valor eficaz de medio segundo, tras saltar otro medio.</summary>
    private static double Level(IAudioDecoder d)
    {
        var block = new int[8192];
        double sum = 0;
        long frames = 0, used = 0;
        while (frames < 44100)
        {
            int n = d.Read(block, 4096);
            if (n == 0) break;
            frames += n;
            if (frames < 22050) continue;
            for (int i = 0; i < n; i++) sum += (double)block[i * 2] * block[i * 2];
            used += n;
        }
        return Math.Sqrt(sum / used);
    }
}
