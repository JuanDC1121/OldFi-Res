using System.Collections.Concurrent;
using System.Text.Json;
using OldFi.Core.Audio;

namespace OldFi.Core.Library;

public sealed record TrackInfo(string Title, string Artist, string Album, int SampleRate, int Bits, double Seconds)
{
    public static TrackInfo Read(string path)
    {
        if (Path.GetExtension(path).Equals(".flac", StringComparison.OrdinalIgnoreCase))
        {
            try
            {
                using var s = OpenHeader(path);
                var m = FlacMetadata.Read(s, withPicture: false);
                return new TrackInfo(
                    m.Tags.GetValueOrDefault("TITLE") ?? CleanName(path),
                    m.Tags.GetValueOrDefault("ARTIST") ?? "",
                    m.Tags.GetValueOrDefault("ALBUM") ?? "",
                    m.SampleRate, m.BitsPerSample, (double)m.TotalFrames / m.SampleRate);
            }
            catch (InvalidDataException) { }
            catch (EndOfStreamException) { }
        }
        return new TrackInfo(CleanName(path), "", "", 0, 0, 0);
    }

    public static byte[]? ReadCover(string path)
    {
        if (Path.GetExtension(path).Equals(".flac", StringComparison.OrdinalIgnoreCase))
        {
            try
            {
                using var s = OpenHeader(path);
                if (FlacMetadata.Read(s, withPicture: true).Picture is { } picture) return picture;
            }
            catch (Exception e) when (e is IOException or InvalidDataException) { }
        }
        foreach (var name in new[] { "cover.jpg", "folder.jpg", "front.jpg", "cover.png", "folder.png" })
        {
            var image = Path.Combine(Path.GetDirectoryName(path)!, name);
            if (File.Exists(image)) return File.ReadAllBytes(image);
        }
        return null;
    }

    /// <summary>Nombre del archivo sin extensión ni el número del principio.</summary>
    public static string CleanName(string path)
    {
        var name = Path.GetFileNameWithoutExtension(path);
        int i = 0;
        while (i < name.Length && char.IsAsciiDigit(name[i])) i++;
        if (i is 0 or > 3) return name;
        var rest = name[i..].TrimStart(' ', '.', '-', '_');
        return rest.Length > 0 && rest.Length < name.Length - i ? rest : name;
    }

    private static FileStream OpenHeader(string path) =>
        new(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 16 * 1024);
}

/// <summary>Recuerda los datos de cada canción para no releer los archivos en cada arranque.</summary>
public sealed class TrackInfoCache(string file)
{
    private sealed record Entry(long Size, long Modified, TrackInfo Info);

    private ConcurrentDictionary<string, Entry> _entries = new(StringComparer.OrdinalIgnoreCase);
    private volatile bool _dirty;

    public void Load()
    {
        try
        {
            if (!File.Exists(file)) return;
            var data = JsonSerializer.Deserialize<Dictionary<string, Entry>>(File.ReadAllText(file));
            if (data != null) _entries = new(data, StringComparer.OrdinalIgnoreCase);
        }
        catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException) { }
    }

    public void Save()
    {
        if (!_dirty) return;
        _dirty = false;
        SafeFile.Write(file, JsonSerializer.Serialize(_entries));
    }

    public TrackInfo? Known(string path) => _entries.TryGetValue(path, out var e) ? e.Info : null;

    public TrackInfo Get(string path)
    {
        var f = new FileInfo(path);
        long modified = f.LastWriteTimeUtc.Ticks;
        if (_entries.TryGetValue(path, out var e) && e.Size == f.Length && e.Modified == modified) return e.Info;
        var info = TrackInfo.Read(path);
        _entries[path] = new Entry(f.Length, modified, info);
        _dirty = true;
        return info;
    }
}

public static class SafeFile
{
    /// <summary>Escribe en un temporal y lo sustituye, para no dejar el archivo a medias.</summary>
    public static void Write(string path, string text)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path + ".tmp", text);
            File.Move(path + ".tmp", path, overwrite: true);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }
}
