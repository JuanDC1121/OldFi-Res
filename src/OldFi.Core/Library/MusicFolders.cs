using System.Runtime.InteropServices;
using OldFi.Core.Audio;

namespace OldFi.Core.Library;

/// <summary>Lee las carpetas tal como están en el disco, en el mismo orden que el Explorador de Windows.</summary>
public static class MusicFolders
{
    public static readonly IComparer<string> NaturalOrder = Comparer<string>.Create(StrCmpLogicalW);

    private static readonly EnumerationOptions Options = new()
    {
        IgnoreInaccessible = true,
        AttributesToSkip = FileAttributes.Hidden | FileAttributes.System
    };

    public static List<string> Subfolders(string folder) => Sorted(Directory.EnumerateDirectories(folder, "*", Options));

    public static List<string> Tracks(string folder) =>
        Sorted(Directory.EnumerateFiles(folder, "*", Options).Where(AudioFormats.IsAudio));

    /// <summary>Canciones de la carpeta y de sus subcarpetas, en el orden en que se ven.</summary>
    public static IEnumerable<string> AllTracks(string folder, CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        foreach (var track in Tracks(folder)) yield return track;
        foreach (var sub in Subfolders(folder))
            foreach (var track in AllTracks(sub, token))
                yield return track;
    }

    private static List<string> Sorted(IEnumerable<string> paths)
    {
        var list = paths.ToList();
        list.Sort((a, b) => NaturalOrder.Compare(Path.GetFileName(a), Path.GetFileName(b)));
        return list;
    }

    [DllImport("shlwapi.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern int StrCmpLogicalW(string? a, string? b);
}
