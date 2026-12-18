using System.Buffers.Binary;

namespace OldFi.Core.Audio;

/// <summary>WAV PCM de 16, 24 o 32 bits.</summary>
public sealed class WavDecoder : IAudioDecoder
{
    private readonly MemoryFile _file;
    private readonly CancellationToken _token;
    private readonly int _start, _frameBytes;
    private long _frame;

    public int SampleRate { get; }
    public int Channels { get; }
    public int BitsPerSample { get; }
    public long TotalFrames { get; }
    public string FormatName => "WAV";
    public bool IsLossless => true;

    private WavDecoder(MemoryFile file, CancellationToken token, int rate, int channels, int bits, int start, long length)
    {
        (_file, _token, _start) = (file, token, start);
        (SampleRate, Channels, BitsPerSample) = (rate, channels, bits);
        _frameBytes = channels * bits / 8;
        TotalFrames = length / _frameBytes;
    }

    /// <summary>Devuelve null si el WAV no es PCM entero (por ejemplo, de coma flotante).</summary>
    public static WavDecoder? TryOpen(MemoryFile file, CancellationToken token)
    {
        var d = file.Data;
        long p = 12;
        int rate = 0, channels = 0, bits = 0;
        while (p + 8 <= d.Length)
        {
            file.Ensure(p + 8, token);
            var id = d.AsSpan((int)p, 4);
            long size = BinaryPrimitives.ReadUInt32LittleEndian(d.AsSpan((int)p + 4));
            p += 8;
            if (id.SequenceEqual("fmt "u8) && size >= 16 && p + size <= d.Length)
            {
                file.Ensure(p + size, token);
                var f = d.AsSpan((int)p, (int)size);
                int tag = BinaryPrimitives.ReadUInt16LittleEndian(f);
                if (tag == 0xFFFE && size >= 26) tag = BinaryPrimitives.ReadUInt16LittleEndian(f[24..]);
                if (tag != 1) return null;
                channels = BinaryPrimitives.ReadUInt16LittleEndian(f[2..]);
                rate = BinaryPrimitives.ReadInt32LittleEndian(f[4..]);
                bits = BinaryPrimitives.ReadUInt16LittleEndian(f[14..]);
            }
            else if (id.SequenceEqual("data"u8))
            {
                if (channels is < 1 or > 8 || rate <= 0 || bits is not (16 or 24 or 32)) return null;
                return new WavDecoder(file, token, rate, channels, bits, (int)p, Math.Min(size, d.Length - p));
            }
            p += size + (size & 1);
        }
        return null;
    }

    public int Read(int[] buffer, int maxFrames)
    {
        int n = (int)Math.Min(maxFrames, TotalFrames - _frame);
        if (n <= 0) return 0;
        int at = (int)(_start + _frame * _frameBytes);
        _file.Ensure(at + (long)n * _frameBytes, _token);
        var d = _file.Data;
        int count = n * Channels;
        switch (BitsPerSample)
        {
            case 16: for (int i = 0; i < count; i++, at += 2) buffer[i] = (short)(d[at] | (d[at + 1] << 8)); break;
            case 24: for (int i = 0; i < count; i++, at += 3) buffer[i] = ((d[at] << 8) | (d[at + 1] << 16) | (d[at + 2] << 24)) >> 8; break;
            default: for (int i = 0; i < count; i++, at += 4) buffer[i] = BitConverter.ToInt32(d, at); break;
        }
        _frame += n;
        return n;
    }

    public void Seek(long frame) => _frame = Math.Clamp(frame, 0, TotalFrames);
    public void Dispose() { }
}
