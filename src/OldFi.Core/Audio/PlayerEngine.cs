namespace OldFi.Core.Audio;

public enum PlayerState { Stopped, Playing, Paused }

/// <summary>
/// Control de reproducción. Los métodos se llaman desde un solo hilo (el de la interfaz) y no bloquean;
/// los eventos llegan desde hilos de audio.
/// </summary>
public sealed class PlayerEngine : IDisposable
{
    private PlaybackSession? _session;
    private MemoryFile? _current, _next;
    private TimeSpan _pausedAt;
    private double _balance;

    /// <summary>Cambia con cada arranque o parada; sirve para descartar avisos atrasados.</summary>
    public int Generation { get; private set; }

    public PlayerState State { get; private set; }
    public string? CurrentPath { get; private set; }
    public string? DeviceId { get; private set; }
    public bool Exclusive { get; private set; } = true;

    public event Action<SourceFormat, OutputFormat>? Opened;
    public event Action? Finished;
    public event Action<Exception>? Failed;

    public TimeSpan Position => State == PlayerState.Playing && _session != null ? _session.Position : _pausedAt;
    public int Dropouts => _session?.Dropouts ?? 0;

    /// <summary>De -1 (solo izquierda) a 1 (solo derecha). En 0 el audio no se modifica.</summary>
    public double Balance
    {
        get => _balance;
        set
        {
            _balance = Math.Clamp(value, -1, 1);
            if (_session != null) Volatile.Write(ref _session.Balance, _balance);
        }
    }

    /// <summary>Ganancia general, de 0 a 1. En 1 el audio no se modifica. No toca el volumen de Windows.</summary>
    public double Volume
    {
        get => _volume;
        set
        {
            _volume = Math.Clamp(value, 0, 1);
            if (_session != null) Volatile.Write(ref _session.Volume, _volume);
        }
    }
    private double _volume = 1;

    /// <summary>Archivo que está sonando, ya en memoria o cargándose.</summary>
    public MemoryFile? CurrentFile => _current?.Path == CurrentPath ? _current : null;

    /// <summary>Ganancia en dB de las 10 bandas; null o todo a cero deja el audio intacto.</summary>
    public double[]? Equalizer
    {
        get => _equalizer;
        set
        {
            _equalizer = value;
            if (_session != null) Volatile.Write(ref _session.Equalizer, value);
        }
    }
    private double[]? _equalizer;

    public void Play(string path, TimeSpan start = default)
    {
        MemoryFile file;
        if (_current is { Failed: false } c && c.Path == path) file = c;
        else if (_next is { Failed: false } n && n.Path == path) { file = n; _next = null; }
        else file = new MemoryFile(path);

        if (!ReferenceEquals(file, _current)) _current?.Dispose();
        _current = file;
        CurrentPath = path;
        Begin(start);
    }

    /// <summary>Prepara en pausa una canción para continuarla después.</summary>
    public void Prepare(string path, TimeSpan position)
    {
        Stop();
        CurrentPath = path;
        _pausedAt = position;
        State = PlayerState.Paused;
    }

    private void Begin(TimeSpan start)
    {
        var previous = EndSession();
        _pausedAt = start;
        var s = new PlaybackSession(_current!, DeviceId, Exclusive, start, _balance, previous) { Equalizer = _equalizer, Volume = _volume };
        s.Opened += x => { if (x == _session) Opened?.Invoke(x.Source!, x.Output!); };
        s.Finished += x => { if (x == _session) Finished?.Invoke(); };
        s.Failed += (x, e) => { if (x == _session) Failed?.Invoke(e); };
        _session = s;
        State = PlayerState.Playing;
        s.Begin();
    }

    /// <summary>Pausa y libera el dispositivo para que las demás aplicaciones puedan sonar.</summary>
    public void Pause()
    {
        if (State != PlayerState.Playing) return;
        _pausedAt = Position;
        EndSession();
        State = PlayerState.Paused;
    }

    public void Resume()
    {
        if (State != PlayerState.Paused || CurrentPath == null) return;
        Play(CurrentPath, _pausedAt);
    }

    public void Stop()
    {
        EndSession();
        _pausedAt = TimeSpan.Zero;
        State = PlayerState.Stopped;
    }

    public void Seek(TimeSpan position)
    {
        _pausedAt = position;
        if (State == PlayerState.Playing) _session?.Seek(position);
    }

    public void SetOutput(string? deviceId, bool exclusive)
    {
        if (deviceId == DeviceId && exclusive == Exclusive) return;
        (DeviceId, Exclusive) = (deviceId, exclusive);
        if (State == PlayerState.Playing) Begin(Position);
    }

    /// <summary>Carga en memoria la canción siguiente, cuando la actual ya está completa.</summary>
    public async Task PreloadAsync(string? path)
    {
        if (_next?.Path == path) return;
        _next?.Dispose();
        _next = null;
        if (path == null || path == CurrentPath || _current is not { } current) return;
        await current.Loading;
        if (!ReferenceEquals(current, _current) || _next != null) return;
        try { _next = new MemoryFile(path); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or NotSupportedException)
        {
            // Si de verdad no se puede abrir, se avisará al intentar reproducirla.
        }
    }

    private PlaybackSession? EndSession()
    {
        Generation++;
        var s = _session;
        _session = null;
        s?.Stop();
        _last = s ?? _last;
        return _last;
    }
    private PlaybackSession? _last;

    public void Dispose()
    {
        EndSession()?.Join(1500);
        _current?.Dispose();
        _next?.Dispose();
    }
}
