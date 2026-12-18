using System.IO;
using System.Text.Json;
using OldFi.Core.Library;

namespace OldFi;

public sealed class Settings
{
    public static readonly string Folder =
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "OldFi");

    private static readonly string File = Path.Combine(Folder, "settings.json");

    public List<string> Roots { get; set; } = [];
    public string? DeviceId { get; set; }
    public bool Exclusive { get; set; } = true;
    public double Balance { get; set; }
    public double Volume { get; set; } = 100;
    public SeekStyle SeekStyle { get; set; }
    public double TreeWidth { get; set; } = 260;
    public double PanelWidth { get; set; } = 330;
    public bool EqEnabled { get; set; } = true;
    public double[] EqGains { get; set; } = new double[10];
    public ThemeChoice Theme { get; set; }
    public bool CoverColors { get; set; } = true;
    public bool Shuffle { get; set; }
    public RepeatMode Repeat { get; set; }
    public string? LastFolder { get; set; }
    public string? LastTrack { get; set; }
    public double LastPosition { get; set; }
    public double Width { get; set; } = 1240;
    public double Height { get; set; } = 780;
    public bool ShowPanel { get; set; } = true;

    public static Settings Load()
    {
        try
        {
            if (System.IO.File.Exists(File))
                return JsonSerializer.Deserialize<Settings>(System.IO.File.ReadAllText(File)) ?? new();
        }
        catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException) { }
        return new();
    }

    public void Save() => SafeFile.Write(File, JsonSerializer.Serialize(this, new JsonSerializerOptions { WriteIndented = true }));
}
