using System.Buffers.Binary;
using System.Text;

namespace OldFi.Core.Audio;

/// <summary>Cabeceras de un FLAC: formato, etiquetas, carátula y tabla de búsqueda.</summary>
public sealed class FlacMetadata
{
    public int MinBlock, MaxBlock, MaxFrameSize, SampleRate, Channels, BitsPerSample;
    public long TotalFrames;
    public byte[] Md5 = [];
    public long AudioOffset;
    public byte[]? Picture;
    public List<(long Sample, long Offset)> SeekPoints { get; } = [];
    public Dictionary<string, string> Tags { get; } = new(StringComparer.OrdinalIgnoreCase);

    public static FlacMetadata Read(Stream s, bool withPicture)
    {
        var head = new byte[10];
        s.ReadExactly(head, 0, 4);
        if (head.AsSpan(0, 3).SequenceEqual("ID3"u8))
        {
            s.ReadExactly(head, 4, 6);
            long size = ((head[6] & 0x7F) << 21) | ((head[7] & 0x7F) << 14) | ((head[8] & 0x7F) << 7) | (head[9] & 0x7F);
            s.Seek(10 + size, SeekOrigin.Begin);
            s.ReadExactly(head, 0, 4);
        }
        if (!head.AsSpan(0, 4).SequenceEqual("fLaC"u8)) throw new InvalidDataException("No es un archivo FLAC.");

        var m = new FlacMetadata();
        bool last = false, hasInfo = false;
        int pictureRank = -1;
        while (!last)
        {
            s.ReadExactly(head, 0, 4);
            last = (head[0] & 0x80) != 0;
            int type = head[0] & 0x7F;
            int length = (head[1] << 16) | (head[2] << 8) | head[3];
            long next = s.Position + length;
            if (next > s.Length) throw new InvalidDataException("Cabecera FLAC dañada.");
            switch (type)
            {
                case 0:
                    m.ReadStreamInfo(ReadBlock(s, length));
                    hasInfo = true;
                    break;
                case 3:
                    var t = ReadBlock(s, length);
                    for (int i = 0; i + 18 <= t.Length; i += 18)
                    {
                        long sample = BinaryPrimitives.ReadInt64BigEndian(t.AsSpan(i));
                        if (sample >= 0) m.SeekPoints.Add((sample, BinaryPrimitives.ReadInt64BigEndian(t.AsSpan(i + 8))));
                    }
                    break;
                case 4:
                    m.ReadTags(ReadBlock(s, length));
                    break;
                case 6 when withPicture:
                    var (kind, image) = ReadPicture(ReadBlock(s, length));
                    int rank = kind == 3 ? 1 : 0; // 3 = portada
                    if (rank > pictureRank && image.Length > 0) { m.Picture = image; pictureRank = rank; }
                    break;
            }
            s.Seek(next, SeekOrigin.Begin);
        }
        if (!hasInfo || m.SampleRate == 0) throw new InvalidDataException("Cabecera FLAC dañada.");
        m.AudioOffset = s.Position;
        return m;
    }

    private static byte[] ReadBlock(Stream s, int length)
    {
        var b = new byte[length];
        s.ReadExactly(b);
        return b;
    }

    private void ReadStreamInfo(byte[] b)
    {
        if (b.Length < 34) throw new InvalidDataException("Cabecera FLAC dañada.");
        MinBlock = (b[0] << 8) | b[1];
        MaxBlock = (b[2] << 8) | b[3];
        MaxFrameSize = (b[7] << 16) | (b[8] << 8) | b[9];
        ulong v = BinaryPrimitives.ReadUInt64BigEndian(b.AsSpan(10));
        SampleRate = (int)(v >> 44);
        Channels = (int)((v >> 41) & 7) + 1;
        BitsPerSample = (int)((v >> 36) & 31) + 1;
        TotalFrames = (long)(v & 0xFFFFFFFFFUL);
        Md5 = b[18..34];
    }

    private void ReadTags(byte[] b)
    {
        int p = 0;
        int Int()
        {
            if (p + 4 > b.Length) throw new InvalidDataException();
            int v = BinaryPrimitives.ReadInt32LittleEndian(b.AsSpan(p));
            p += 4;
            if (v < 0 || v > b.Length) throw new InvalidDataException();
            return v;
        }
        try
        {
            p += Int();
            int count = Int();
            for (int i = 0; i < count; i++)
            {
                int n = Int();
                if (p + n > b.Length) return;
                string item = Encoding.UTF8.GetString(b, p, n);
                p += n;
                int eq = item.IndexOf('=');
                if (eq <= 0) continue;
                string key = item[..eq], value = item[(eq + 1)..].Trim();
                if (value.Length == 0) continue;
                Tags[key] = Tags.TryGetValue(key, out var old) && old != value ? old + ", " + value : value;
            }
        }
        catch (InvalidDataException) { /* Sin etiquetas legibles: se usará el nombre del archivo. */ }
    }

    private static (int Kind, byte[] Image) ReadPicture(byte[] b)
    {
        try
        {
            int p = 0;
            int Int() { int v = BinaryPrimitives.ReadInt32BigEndian(b.AsSpan(p)); p += 4; return v; }
            int kind = Int();
            int mime = Int(); p += mime;
            int description = Int(); p += description;
            p += 16;
            int size = Int();
            return (kind, b.AsSpan(p, size).ToArray());
        }
        catch (ArgumentException) { return (0, []); }
    }
}
