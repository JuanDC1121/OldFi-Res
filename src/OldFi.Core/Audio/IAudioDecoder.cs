namespace OldFi.Core.Audio;

public interface IAudioDecoder : IDisposable
{
    int SampleRate { get; }
    int Channels { get; }
    int BitsPerSample { get; }
    long TotalFrames { get; }
    string FormatName { get; }
    bool IsLossless { get; }

    /// <summary>Muestras intercaladas con la profundidad original. Devuelve tramas leídas; 0 al terminar.</summary>
    int Read(int[] buffer, int maxFrames);

    void Seek(long frame);
}

public static class AudioFormats
{
    private static readonly HashSet<string> Supported =
        new(StringComparer.OrdinalIgnoreCase) { ".flac", ".wav", ".mp3", ".m4a", ".aac", ".wma" };

    public static bool IsAudio(string path) => Supported.Contains(Path.GetExtension(path));

    public static IAudioDecoder Open(MemoryFile file, CancellationToken token)
    {
        file.Ensure(12, token);
        var d = file.Data;
        if (FlacDecoder.IsFlac(file, token)) return new FlacDecoder(file, token);
        if (d.Length > 12 && d.AsSpan(0, 4).SequenceEqual("RIFF"u8) && d.AsSpan(8, 4).SequenceEqual("WAVE"u8)
            && WavDecoder.TryOpen(file, token) is { } wav) return wav;
        return new SystemCodecDecoder(file, token);
    }
}
