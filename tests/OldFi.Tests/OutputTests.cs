using OldFi.Core.Audio;
using Xunit.Abstractions;

namespace OldFi.Tests;

/// <summary>Abre el dispositivo real con archivos de silencio. Se activa con OLDFI_TEST_OUTPUT=1;
/// OLDFI_TEST_DEVICE elige el dispositivo por una parte de su nombre.</summary>
public class OutputTests(ITestOutputHelper log)
{
    private static string Silence(int rate, int bits, double seconds)
    {
        int block = 2 * bits / 8, size = (int)(rate * seconds) * block;
        var path = Path.Combine(Path.GetTempPath(), $"oldfi-{Guid.NewGuid():N}.wav");
        using var w = new BinaryWriter(File.Create(path));
        w.Write("RIFF"u8); w.Write(36 + size); w.Write("WAVEfmt "u8);
        w.Write(16); w.Write((short)1); w.Write((short)2); w.Write(rate); w.Write(rate * block); w.Write((short)block); w.Write((short)bits);
        w.Write("data"u8); w.Write(size); w.Write(new byte[size]);
        return path;
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Abre_reproduce_salta_pausa_y_termina(bool mode)
    {
        if (Environment.GetEnvironmentVariable("OLDFI_TEST_OUTPUT") != "1") return;
        string? device = null;
        if (Environment.GetEnvironmentVariable("OLDFI_TEST_DEVICE") is { Length: > 0 } wanted)
        {
            using var devices = new NAudio.CoreAudioApi.MMDeviceEnumerator();
            device = devices.EnumerateAudioEndPoints(NAudio.CoreAudioApi.DataFlow.Render, NAudio.CoreAudioApi.DeviceState.Active)
                .First(d => d.FriendlyName.Contains(wanted, StringComparison.OrdinalIgnoreCase)).ID;
        }
        foreach (bool exclusive in new[] { mode })
            foreach (var (rate, bits) in new[] { (44100, 16), (48000, 16), (48000, 24), (96000, 24) })
            {
                var path = Silence(rate, bits, 5);
                try
                {
                    using var engine = new PlayerEngine();
                    engine.SetOutput(device, exclusive);
                    using var finished = new ManualResetEventSlim();
                    OutputFormat? output = null;
                    Exception? error = null;
                    using var opened = new ManualResetEventSlim();
                    engine.Opened += (_, o) => { output = o; opened.Set(); };
                    engine.Finished += finished.Set;
                    engine.Failed += e => { error = e; finished.Set(); opened.Set(); };

                    var clock = System.Diagnostics.Stopwatch.StartNew();
                    engine.Play(path);
                    opened.Wait(5000);
                    long opening = clock.ElapsedMilliseconds;
                    Thread.Sleep(900);
                    Assert.True(error == null, error?.ToString());
                    double first = engine.Position.TotalSeconds;
                    engine.Pause();
                    Assert.InRange(engine.Position.TotalSeconds, first, first + 0.2);
                    engine.Resume(); // El salto llega mientras el dispositivo se abre: no debe perderse.
                    engine.Seek(TimeSpan.FromSeconds(4));
                    Thread.Sleep(200);
                    Assert.InRange(engine.Position.TotalSeconds, 3.99, 4.25);
                    bool ended = finished.Wait(5000);
                    log.WriteLine($"{rate}/{bits} exclusivo={exclusive} -> {output}; abrir: {opening} ms; a los 0,9 s: {first:0.00}; cortes: {engine.Dropouts}");
                    Assert.True(ended && error == null, error?.ToString() ?? "No terminó");
                    Assert.InRange(first, 0.3, 1.0);
                    Assert.Equal(0, engine.Dropouts);
                }
                finally { File.Delete(path); }
            }
    }
}
