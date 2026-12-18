using System.Numerics;

namespace OldFi.Core.Audio;

/// <summary>Decodificador FLAC. Entrega exactamente las muestras originales (verificable con el MD5 del archivo).</summary>
public sealed class FlacDecoder : IAudioDecoder
{
    private static readonly byte[] Crc8 = BuildCrc8();
    private static readonly ushort[] Crc16 = BuildCrc16();

    private readonly MemoryFile _file;
    private readonly CancellationToken _token;
    private readonly byte[] _data;
    private readonly int _frameBound;
    private readonly long[][] _ch;

    // Lector de bits
    private int _pos;
    private ulong _cache;
    private int _bits;

    // Bloque decodificado pendiente de entregar
    private int _blockSize, _blockRead;
    private long _blockStart, _nextSample;
    private int _nextOffset;

    public FlacMetadata Info { get; }
    public int SampleRate => Info.SampleRate;
    public int Channels => Info.Channels;
    public int BitsPerSample => Info.BitsPerSample;
    public long TotalFrames => Info.TotalFrames;
    public string FormatName => "FLAC";
    public bool IsLossless => true;

    /// <summary>Bloques dañados que se sustituyeron por silencio.</summary>
    public int DamagedBlocks { get; private set; }

    public static bool IsFlac(MemoryFile f, CancellationToken token)
    {
        var d = f.Data;
        if (d.Length < 42) return false;
        if (d.AsSpan(0, 4).SequenceEqual("fLaC"u8)) return true;
        if (!d.AsSpan(0, 3).SequenceEqual("ID3"u8)) return false;
        long at = 10L + (((d[6] & 0x7F) << 21) | ((d[7] & 0x7F) << 14) | ((d[8] & 0x7F) << 7) | (d[9] & 0x7F));
        if (at + 4 > d.Length) return false;
        f.Ensure(at + 4, token);
        return d.AsSpan((int)at, 4).SequenceEqual("fLaC"u8);
    }

    public FlacDecoder(MemoryFile file, CancellationToken token = default)
    {
        _file = file;
        _token = token;
        _data = file.Data;
        Info = FlacMetadata.Read(new MemoryFileStream(file, token), withPicture: false);
        int worst = Math.Max(Info.MaxBlock, 4096) * Channels * (BitsPerSample + 1) / 8 + 1024;
        _frameBound = Math.Max(worst, Info.MaxFrameSize);
        _ch = new long[Channels][];
        for (int i = 0; i < Channels; i++) _ch[i] = new long[65536];
        _nextOffset = (int)Info.AudioOffset;
    }

    public int Read(int[] buffer, int maxFrames)
    {
        while (_blockRead >= _blockSize)
            if (!NextBlock()) return 0;

        int n = Math.Min(maxFrames, _blockSize - _blockRead);
        int channels = Channels;
        for (int c = 0; c < channels; c++)
        {
            var src = _ch[c];
            for (int i = 0, o = c, s = _blockRead; i < n; i++, o += channels, s++) buffer[o] = (int)src[s];
        }
        _blockRead += n;
        return n;
    }

    private bool NextBlock()
    {
        if (TotalFrames > 0 && _nextSample >= TotalFrames) return false;
        if (_nextOffset >= _data.Length) return false;
        if (!TryDecodeFrame(_nextOffset))
        {
            // Bloque dañado: buscar el siguiente válido y rellenar el hueco con silencio.
            int found = FindFrame(_nextOffset + 1, _data.Length);
            if (found < 0) return false;
            DamagedBlocks++;
            long gap = _blockStart - _nextSample;
            if (gap is > 0 and <= 65536)
            {
                foreach (var c in _ch) Array.Clear(c);
                _blockStart = _nextSample;
                _blockSize = (int)gap;
                _blockRead = 0;
                _nextSample += gap;
                _nextOffset = found;
                return true;
            }
        }
        _blockRead = 0;
        _nextSample = _blockStart + _blockSize;
        return true;
    }

    public void Seek(long frame)
    {
        frame = TotalFrames > 0 ? Math.Clamp(frame, 0, TotalFrames) : Math.Max(frame, 0);
        long loSample = 0, hiSample = TotalFrames;
        int lo = (int)Info.AudioOffset, hi = _data.Length;

        foreach (var (sample, offset) in Info.SeekPoints)
        {
            long at = Info.AudioOffset + offset;
            if (offset < 0 || at >= _data.Length) continue;
            if (sample <= frame && sample >= loSample) { loSample = sample; lo = (int)at; }
            else if (sample > frame && sample < hiSample) { hiSample = sample; hi = (int)at; }
        }

        // Sin tabla (o con puntos muy separados): aproximar por interpolación.
        for (int i = 0; i < 24 && hiSample > loSample && frame - loSample > 8L * Info.MaxBlock && hi - lo > _frameBound; i++)
        {
            double part = (double)(frame - loSample) / (hiSample - loSample);
            int from = (int)Math.Clamp(lo + (long)((hi - lo) * part) - _frameBound / 2, lo + 1, hi - 1);
            int found = FindFrame(from, hi);
            if (found < 0) hi = from;
            else if (_blockStart > frame) { hi = from; hiSample = _blockStart; }
            else { lo = found; loSample = _blockStart; }
        }

        _nextOffset = lo;
        _nextSample = loSample;
        _blockSize = _blockRead = 0;
        while (NextBlock())
        {
            if (_nextSample > frame) { _blockRead = (int)Math.Max(0, frame - _blockStart); return; }
            _blockRead = _blockSize;
        }
    }

    /// <summary>Busca una trama válida (CRC-8 y CRC-16 correctos) y la deja decodificada.</summary>
    private int FindFrame(int from, int limit)
    {
        for (int p = from; p < limit - 1; p++)
        {
            if ((p & 0xFFFF) == 0 || p == from) _file.Ensure(p + 0x10002L, _token);
            if (_data[p] != 0xFF || (_data[p + 1] & 0xFE) != 0xF8) continue;
            if (TryDecodeFrame(p)) return p;
        }
        return -1;
    }

    private bool TryDecodeFrame(int offset)
    {
        _file.Ensure((long)offset + _frameBound, _token);
        try { return DecodeFrame(offset); }
        catch (InvalidDataException) { return false; }
    }

    private bool DecodeFrame(int offset)
    {
        _pos = offset; _cache = 0; _bits = 0;
        if (ReadBits(14) != 0x3FFE || ReadBits(1) != 0) return false;
        bool variable = ReadBits(1) == 1;
        uint sizeCode = ReadBits(4), rateCode = ReadBits(4), chCode = ReadBits(4), bpsCode = ReadBits(3);
        if (ReadBits(1) != 0 || sizeCode == 0 || rateCode == 15 || chCode > 10 || bpsCode == 3) return false;
        long number = ReadCodedNumber();
        if (number < 0) return false;
        int size = sizeCode switch
        {
            1 => 192,
            <= 5 => 576 << (int)(sizeCode - 2),
            6 => (int)ReadBits(8) + 1,
            7 => (int)ReadBits(16) + 1,
            _ => 256 << (int)(sizeCode - 8)
        };
        int rate = rateCode switch
        {
            0 => SampleRate, 1 => 88200, 2 => 176400, 3 => 192000, 4 => 8000, 5 => 16000, 6 => 22050, 7 => 24000,
            8 => 32000, 9 => 44100, 10 => 48000, 11 => 96000,
            12 => (int)ReadBits(8) * 1000, 13 => (int)ReadBits(16), _ => (int)ReadBits(16) * 10
        };
        int bps = bpsCode switch { 0 => BitsPerSample, 1 => 8, 2 => 12, 4 => 16, 5 => 20, 6 => 24, _ => 32 };
        int channels = chCode < 8 ? (int)chCode + 1 : 2;
        int headerEnd = BytePosition;
        byte crc = 0;
        for (int i = offset; i < headerEnd; i++) crc = Crc8[crc ^ _data[i]];
        if (crc != ReadBits(8)) return false;
        if (channels != Channels || bps != BitsPerSample || rate != SampleRate) return false;

        for (int c = 0; c < channels; c++)
        {
            bool side = (chCode == 8 && c == 1) || (chCode == 9 && c == 0) || (chCode == 10 && c == 1);
            ReadSubframe(_ch[c], size, side ? bps + 1 : bps);
        }

        int skip = _bits & 7;
        if (skip > 0) ReadBits(skip);
        int end = BytePosition;
        uint expected = ReadBits(16);
        uint sum = 0;
        for (int i = offset; i < end; i++) sum = (ushort)((sum << 8) ^ Crc16[(sum >> 8) ^ _data[i]]);
        if (sum != expected) return false;

        if (chCode >= 8)
        {
            var (a, b) = (_ch[0], _ch[1]);
            switch (chCode)
            {
                case 8: for (int i = 0; i < size; i++) b[i] = a[i] - b[i]; break;
                case 9: for (int i = 0; i < size; i++) a[i] += b[i]; break;
                case 10:
                    for (int i = 0; i < size; i++)
                    {
                        long s = b[i], m = (a[i] << 1) | (s & 1);
                        a[i] = (m + s) >> 1;
                        b[i] = (m - s) >> 1;
                    }
                    break;
            }
        }

        _blockSize = size;
        _blockStart = variable ? number : number * Info.MaxBlock;
        _nextOffset = end + 2;
        return true;
    }

    private void ReadSubframe(long[] s, int size, int bps)
    {
        if (ReadBits(1) != 0) throw new InvalidDataException();
        int type = (int)ReadBits(6);
        int wasted = ReadBits(1) == 1 ? ReadUnary() + 1 : 0;
        bps -= wasted;
        if (bps <= 0) throw new InvalidDataException();

        if (type == 0)
        {
            Array.Fill(s, ReadSigned(bps), 0, size);
        }
        else if (type == 1)
        {
            for (int i = 0; i < size; i++) s[i] = ReadSigned(bps);
        }
        else if (type is >= 8 and <= 12)
        {
            int order = type - 8;
            if (order > size) throw new InvalidDataException();
            for (int i = 0; i < order; i++) s[i] = ReadSigned(bps);
            ReadResidual(s, size, order);
            switch (order)
            {
                case 1: for (int i = 1; i < size; i++) s[i] += s[i - 1]; break;
                case 2: for (int i = 2; i < size; i++) s[i] += 2 * s[i - 1] - s[i - 2]; break;
                case 3: for (int i = 3; i < size; i++) s[i] += 3 * (s[i - 1] - s[i - 2]) + s[i - 3]; break;
                case 4: for (int i = 4; i < size; i++) s[i] += 4 * (s[i - 1] + s[i - 3]) - 6 * s[i - 2] - s[i - 4]; break;
            }
        }
        else if (type >= 32)
        {
            int order = type - 31;
            if (order > size) throw new InvalidDataException();
            for (int i = 0; i < order; i++) s[i] = ReadSigned(bps);
            int precision = (int)ReadBits(4) + 1;
            if (precision == 16) throw new InvalidDataException();
            int shift = (int)ReadSigned(5);
            if (shift < 0) throw new InvalidDataException();
            // Coeficientes invertidos para recorrer la memoria hacia delante.
            Span<long> k = stackalloc long[order];
            for (int i = order - 1; i >= 0; i--) k[i] = ReadSigned(precision);
            ReadResidual(s, size, order);
            for (int i = order; i < size; i++)
            {
                long sum = 0;
                var past = s.AsSpan(i - order, k.Length);
                for (int j = 0; j < k.Length; j++) sum += k[j] * past[j];
                s[i] += sum >> shift;
            }
        }
        else throw new InvalidDataException();

        if (wasted > 0)
            for (int i = 0; i < size; i++) s[i] <<= wasted;
    }

    private void ReadResidual(long[] s, int size, int order)
    {
        uint method = ReadBits(2);
        if (method > 1) throw new InvalidDataException();
        int paramBits = method == 0 ? 4 : 5;
        uint escape = method == 0 ? 15u : 31u;
        int partitionOrder = (int)ReadBits(4);
        int per = size >> partitionOrder;
        if (per << partitionOrder != size || per < order) throw new InvalidDataException();

        int i = order;
        for (int p = 0; p < 1 << partitionOrder; p++)
        {
            int end = (p + 1) * per;
            uint param = ReadBits(paramBits);
            if (param == escape)
            {
                int raw = (int)ReadBits(5);
                for (; i < end; i++) s[i] = raw == 0 ? 0 : ReadSigned(raw);
            }
            else
            {
                int n = (int)param;
                for (; i < end; i++)
                {
                    ulong v = ((ulong)ReadUnary() << n) | ReadBits(n);
                    s[i] = (long)(v >> 1) ^ -(long)(v & 1);
                }
            }
        }
    }

    /// <summary>Número de trama o de muestra, codificado al estilo UTF-8.</summary>
    private long ReadCodedNumber()
    {
        uint first = ReadBits(8);
        if (first < 0x80) return first;
        int ones = BitOperations.LeadingZeroCount(~(first << 24));
        if (ones is < 2 or > 7) return -1;
        long v = first & (0x7Fu >> ones);
        for (int i = 1; i < ones; i++)
        {
            uint b = ReadBits(8);
            if ((b & 0xC0) != 0x80) return -1;
            v = (v << 6) | (b & 0x3F);
        }
        return v;
    }

    private int BytePosition => _pos - _bits / 8;

    private void Refill()
    {
        var d = _data;
        while (_bits <= 56 && _pos < d.Length)
        {
            _cache |= (ulong)d[_pos++] << (56 - _bits);
            _bits += 8;
        }
    }

    private uint ReadBits(int n)
    {
        if (n == 0) return 0;
        if (_bits < n)
        {
            Refill();
            if (_bits < n) throw new InvalidDataException();
        }
        uint v = (uint)(_cache >> (64 - n));
        _cache <<= n;
        _bits -= n;
        return v;
    }

    private long ReadSigned(int n)
    {
        if (n <= 32) return (long)((ulong)ReadBits(n) << (64 - n)) >> (64 - n);
        long high = ReadSigned(n - 32);
        return (high << 32) | ReadBits(32);
    }

    private int ReadUnary()
    {
        int count = 0;
        while (_cache == 0)
        {
            count += _bits;
            _bits = 0;
            Refill();
            if (_bits == 0) throw new InvalidDataException();
        }
        int zeros = BitOperations.LeadingZeroCount(_cache);
        _cache = (_cache << zeros) << 1;
        _bits -= zeros + 1;
        return count + zeros;
    }

    private static byte[] BuildCrc8()
    {
        var t = new byte[256];
        for (int i = 0; i < 256; i++)
        {
            int c = i;
            for (int b = 0; b < 8; b++) c = (c & 0x80) != 0 ? (c << 1) ^ 0x07 : c << 1;
            t[i] = (byte)c;
        }
        return t;
    }

    private static ushort[] BuildCrc16()
    {
        var t = new ushort[256];
        for (int i = 0; i < 256; i++)
        {
            int c = i << 8;
            for (int b = 0; b < 8; b++) c = (c & 0x8000) != 0 ? (c << 1) ^ 0x8005 : c << 1;
            t[i] = (ushort)c;
        }
        return t;
    }

    public void Dispose() { }
}
