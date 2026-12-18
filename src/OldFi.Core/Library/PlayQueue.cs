namespace OldFi.Core.Library;

public enum RepeatMode { Off, All, One }

/// <summary>Cola de reproducción. El orden aleatorio se decide de antemano, así se sabe cuál precargar.</summary>
public sealed class PlayQueue
{
    private readonly Random _random;
    private readonly List<string> _original = [];
    private List<string> _order = [];
    private bool _shuffle;

    public PlayQueue(Random? random = null) => _random = random ?? Random.Shared;

    public int Index { get; private set; } = -1;
    public IReadOnlyList<string> Items => _order;
    public string? Current => Index >= 0 && Index < _order.Count ? _order[Index] : null;
    public RepeatMode Repeat { get; set; }

    public bool Shuffle
    {
        get => _shuffle;
        set
        {
            if (_shuffle == value) return;
            _shuffle = value;
            Arrange(Current);
        }
    }

    public void Set(IEnumerable<string> paths, string? first)
    {
        _original.Clear();
        _original.AddRange(paths);
        Arrange(first);
    }

    private void Arrange(string? first)
    {
        _order = [.. _original];
        if (_order.Count == 0) { Index = -1; return; }
        if (_shuffle)
        {
            for (int i = _order.Count - 1; i > 0; i--)
            {
                int j = _random.Next(i + 1);
                (_order[i], _order[j]) = (_order[j], _order[i]);
            }
            if (first != null && _order.Remove(first)) _order.Insert(0, first);
            Index = 0;
        }
        else Index = first == null ? 0 : Math.Max(0, _order.IndexOf(first));
    }

    /// <summary>Índice siguiente, o -1 si la cola termina.</summary>
    private int NextIndex(bool automatic)
    {
        if (_order.Count == 0) return -1;
        if (automatic && Repeat == RepeatMode.One) return Index;
        if (Index + 1 < _order.Count) return Index + 1;
        return Repeat == RepeatMode.Off ? -1 : 0;
    }

    public string? PeekNext() => NextIndex(true) is var i and >= 0 ? _order[i] : null;

    /// <param name="automatic">true si la canción terminó sola; false si se pulsó «siguiente».</param>
    public string? MoveNext(bool automatic)
    {
        int i = NextIndex(automatic);
        if (i < 0) return null;
        Index = i;
        return Current;
    }

    public string? MovePrevious()
    {
        if (_order.Count == 0) return null;
        if (Index > 0) Index--;
        else if (Repeat != RepeatMode.Off) Index = _order.Count - 1;
        return Current;
    }

    public string? JumpTo(int index)
    {
        if (index < 0 || index >= _order.Count) return null;
        Index = index;
        return Current;
    }

    public void PlayNext(IEnumerable<string> paths) => Insert(paths, Index + 1);
    public void Append(IEnumerable<string> paths) => Insert(paths, _order.Count);

    private void Insert(IEnumerable<string> paths, int at)
    {
        var list = paths.ToList();
        _order.InsertRange(Math.Min(at, _order.Count), list);
        int original = Current != null && at == Index + 1 ? _original.IndexOf(Current) + 1 : _original.Count;
        _original.InsertRange(original, list);
        if (Index < 0 && _order.Count > 0) Index = 0;
    }
}
