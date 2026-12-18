using System.Security.Cryptography;
using OldFi.Core.Audio;
using OldFi.Core.Library;

namespace OldFi.Tests;

/// <summary>
/// Pruebas con canciones reales. Se activan con la variable OLDFI_TEST_MUSIC (una carpeta con FLAC);
/// sin ella no comprueban nada. Solo leen los archivos.
/// </summary>
public class RealMusicTests
{
    /// <summary>Una canción de cada carpeta, para cubrir todos los formatos sin tardar demasiado.</summary>
    private static List<string> Songs()
    {
        var root = Environment.GetEnvironmentVariable("OLDFI_TEST_MUSIC");
        if (string.IsNullOrEmpty(root)) return [];
        return MusicFolders.AllTracks(root).Where(p => p.EndsWith(".flac", StringComparison.OrdinalIgnoreCase))
            .GroupBy(Path.GetDirectoryName).Select(g => g.First()).ToList();
    }

    [Fact]
    public void Decodificar_da_exactamente_el_audio_original()
    {
        Parallel.ForEach(Songs(), new ParallelOptions { MaxDegreeOfParallelism = 3 }, path =>
        {
            using var d = new FlacDecoder(new MemoryFile(path));
            int bytes = (d.BitsPerSample + 7) / 8, n;
            var samples = new int[4096 * d.Channels];
            var raw = new byte[samples.Length * bytes];
            using var md5 = IncrementalHash.CreateHash(HashAlgorithmName.MD5);
            long frames = 0;
            while ((n = d.Read(samples, 4096)) > 0)
            {
                int at = 0;
                for (int i = 0; i < n * d.Channels; i++)
                    for (int b = 0; b < bytes; b++) raw[at++] = (byte)(samples[i] >> (8 * b));
                md5.AppendData(raw, 0, at);
                frames += n;
            }
            Assert.Equal(0, d.DamagedBlocks);
            Assert.Equal(d.TotalFrames, frames);
            if (d.Info.Md5.Any(x => x != 0))
                Assert.Equal(Convert.ToHexString(d.Info.Md5), Convert.ToHexString(md5.GetHashAndReset()));
        });
    }

    [Fact]
    public void Saltar_cae_en_la_muestra_exacta()
    {
        foreach (var path in Songs().Take(4))
        {
            using var d = new FlacDecoder(new MemoryFile(path));
            int window = 2000;
            long[] points = [0, 1, 4095, 4096, d.TotalFrames / 3, d.TotalFrames / 2 + 777, d.TotalFrames - window];
            var expected = new Dictionary<long, int[]>();
            var all = new int[d.TotalFrames * d.Channels];
            var block = new int[4096 * d.Channels];
            int n, at = 0;
            while ((n = d.Read(block, 4096)) > 0) { Array.Copy(block, 0, all, at, n * d.Channels); at += n * d.Channels; }

            foreach (bool useTable in new[] { true, false })
            {
                if (!useTable) d.Info.SeekPoints.Clear();
                foreach (long p in points.Reverse().Concat(points))
                {
                    d.Seek(p);
                    int got = 0;
                    while (got < window && (n = d.Read(block, window - got)) > 0)
                    {
                        Assert.True(all.AsSpan((int)(p + got) * d.Channels, n * d.Channels).SequenceEqual(block.AsSpan(0, n * d.Channels)),
                            $"Salto a {p} en {Path.GetFileName(path)}");
                        got += n;
                    }
                    Assert.Equal(window, got);
                }
            }
        }
    }
}
