using System.IO;
using System.Security.Cryptography;
using System.Text;
using OldFi.Core.Audio;

namespace OldFi;

/// <summary>Guarda la silueta de cada canción (600 bytes) para no volver a calcularla.</summary>
public static class WaveStore
{
    private static readonly string Folder = Path.Combine(Settings.Folder, "waves");

    private static string FileFor(string path)
    {
        var f = new FileInfo(path);
        var key = SHA256.HashData(Encoding.UTF8.GetBytes($"{path.ToLowerInvariant()}|{f.Length}|{f.LastWriteTimeUtc.Ticks}"));
        return Path.Combine(Folder, Convert.ToHexString(key, 0, 16) + ".wave");
    }

    public static float[]? Load(string path)
    {
        try
        {
            var file = FileFor(path);
            if (!File.Exists(file)) return null;
            var bytes = File.ReadAllBytes(file);
            return bytes.Length == Waveform.Bars ? Array.ConvertAll(bytes, b => b / 255f) : null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return null; }
    }

    public static void Save(string path, float[] wave)
    {
        try
        {
            Directory.CreateDirectory(Folder);
            File.WriteAllBytes(FileFor(path), Array.ConvertAll(wave, v => (byte)Math.Round(v * 255)));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }
}
