using System.Collections.ObjectModel;
using System.ComponentModel;
using System.IO;
using System.Runtime.CompilerServices;
using OldFi.Core.Library;

namespace OldFi;

public abstract class Observable : INotifyPropertyChanged
{
    public event PropertyChangedEventHandler? PropertyChanged;

    protected void Raise([CallerMemberName] string? name = null) => PropertyChanged?.Invoke(this, new(name));

    protected bool Set<T>(ref T field, T value, [CallerMemberName] string? name = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value)) return false;
        field = value;
        Raise(name);
        return true;
    }
}

/// <summary>Carpeta del árbol. Las subcarpetas se leen al desplegarla.</summary>
public sealed class FolderNode(string path, bool isRoot = false) : Observable
{
    private bool _expanded, _selected;
    private Task? _loading;

    public string Path { get; } = path;
    public string Name { get; } = FolderName(path);
    public bool IsRoot { get; } = isRoot;
    public ObservableCollection<FolderNode?> Children { get; } = [null]; // null: aún sin leer

    public bool IsExpanded
    {
        get => _expanded;
        set { if (Set(ref _expanded, value) && value) _ = LoadAsync(); }
    }

    public bool IsSelected { get => _selected; set => Set(ref _selected, value); }

    public Task LoadAsync() => _loading ??= Load();

    private async Task Load()
    {
        List<string> folders = [];
        try { folders = await Task.Run(() => MusicFolders.Subfolders(Path)); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { _loading = null; }
        Children.Clear();
        foreach (var f in folders) Children.Add(new FolderNode(f));
    }

    public static string FolderName(string path) =>
        System.IO.Path.GetFileName(System.IO.Path.TrimEndingDirectorySeparator(path)) is { Length: > 0 } n ? n : path;
}

public sealed class FolderRow(string path, bool isRoot = false)
{
    public string Path { get; } = path;
    public string Name { get; } = FolderNode.FolderName(path);
    public bool IsRoot { get; } = isRoot;
}

public sealed class TrackRow : Observable
{
    private TrackInfo? _info;
    private bool _current;

    public string Path { get; }
    public int Number { get; }
    public string FileName => System.IO.Path.GetFileName(Path);

    public TrackRow(string path, int number, TrackInfo? known)
    {
        (Path, Number, _info) = (path, number, known);
    }

    public TrackInfo? Info
    {
        get => _info;
        set { if (Set(ref _info, value)) Raise(""); }
    }

    public bool IsCurrent { get => _current; set => Set(ref _current, value); }

    public string Title => _info?.Title ?? TrackInfo.CleanName(Path);
    public string Artist => _info?.Artist is { Length: > 0 } a ? a : FolderNode.FolderName(System.IO.Path.GetDirectoryName(Path)!);
    public string Quality => _info is { Bits: > 0 } i ? $"{i.Bits} bits · {Text.Khz(i.SampleRate)}"
        : System.IO.Path.GetExtension(Path).TrimStart('.').ToUpperInvariant();
    public bool IsHiRes => _info is { Bits: > 16 } or { SampleRate: > 48000 };
    public string Duration => _info is { Seconds: > 0 } i ? Text.Time(TimeSpan.FromSeconds(i.Seconds)) : "";
}

public sealed record Crumb(string Name, string? Path);

public sealed record DeviceChoice(string? Id, string Name);

public static class Text
{
    public static string Khz(int rate) => (rate / 1000.0).ToString("0.###") + " kHz";

    public static string Time(TimeSpan t) => t.TotalHours >= 1 ? t.ToString(@"h\:mm\:ss") : t.ToString(@"m\:ss");

    public static string Songs(int n) => n == 1 ? "1 canción" : $"{n} canciones";
    public static string Folders(int n) => n == 1 ? "1 carpeta" : $"{n} carpetas";
}
