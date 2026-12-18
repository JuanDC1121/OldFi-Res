using NAudio.Wave;

namespace OldFi.Core.Audio;

/// <summary>MP3, AAC y otros formatos, mediante los códecs que trae Windows.</summary>
public sealed class SystemCodecDecoder : IAudioDecoder
{
    private readonly StreamMediaFoundationReader _reader;
    private byte[] _bytes = [];

    public int SampleRate => _reader.WaveFormat.SampleRate;
    public int Channels => _reader.WaveFormat.Channels;
    public int BitsPerSample => _reader.WaveFormat.BitsPerSample;
    public long TotalFrames => _reader.Length / _reader.WaveFormat.BlockAlign;
    public string FormatName { get; }
    public bool IsLossless => false;

    public SystemCodecDecoder(MemoryFile file, CancellationToken token)
    {
        FormatName = Path.GetExtension(file.Path).TrimStart('.').ToUpperInvariant();
        file.Ensure(file.Length, token);
        try { _reader = new StreamMediaFoundationReader(new MemoryStream(file.Data, writable: false)); }
        catch (Exception e)
        {
            throw new NotSupportedException("Windows no puede abrir este archivo de audio.", e);
        }
        if (_reader.WaveFormat.BitsPerSample != 16)
            throw new NotSupportedException("Formato de audio no compatible.");
    }

    public int Read(int[] buffer, int maxFrames)
    {
        int align = _reader.WaveFormat.BlockAlign, want = maxFrames * align;
        if (_bytes.Length < want) _bytes = new byte[want];
        int got = _reader.Read(_bytes, 0, want);
        for (int i = 0; i < got / 2; i++) buffer[i] = BitConverter.ToInt16(_bytes, i * 2);
        return got / align;
    }

    public void Seek(long frame) => _reader.Position = frame * _reader.WaveFormat.BlockAlign;
    public void Dispose() => _reader.Dispose();
}
