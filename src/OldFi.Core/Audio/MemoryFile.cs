namespace OldFi.Core.Audio;

/// <summary>
/// Archivo que se carga entero en memoria en segundo plano. Quien lee espera solo a los bytes
/// que necesita, así la música empieza enseguida y después ya no depende del disco ni de la red.
/// </summary>
public sealed class MemoryFile : IDisposable
{
    private const int ChunkSize = 256 * 1024;
    private readonly object _gate = new();
    private readonly CancellationTokenSource _cts = new();
    private int _available;
    private Exception? _error;

    public string Path { get; }
    public byte[] Data { get; }
    public int Length => Data.Length;
    public Task Loading { get; }
    public bool Failed { get { lock (_gate) return _error != null; } }

    public MemoryFile(string path)
    {
        Path = path;
        var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete,
            1, FileOptions.SequentialScan);
        try
        {
            if (stream.Length > Array.MaxLength)
                throw new NotSupportedException("El archivo es demasiado grande (más de 2 GB).");
            Data = new byte[stream.Length];
        }
        catch { stream.Dispose(); throw; }
        Loading = Task.Run(() => Load(stream));
    }

    public MemoryFile(byte[] data)
    {
        Path = "";
        Data = data;
        _available = data.Length;
        Loading = Task.CompletedTask;
    }

    private void Load(FileStream stream)
    {
        try
        {
            using (stream)
            {
                int pos = 0;
                while (pos < Length && !_cts.IsCancellationRequested)
                {
                    int n = stream.Read(Data, pos, Math.Min(ChunkSize, Length - pos));
                    if (n == 0) throw new EndOfStreamException("El archivo está incompleto.");
                    pos += n;
                    lock (_gate) { _available = pos; Monitor.PulseAll(_gate); }
                }
            }
        }
        catch (Exception e)
        {
            lock (_gate) { _error = e; Monitor.PulseAll(_gate); }
        }
    }

    /// <summary>Espera hasta tener cargados los bytes anteriores a <paramref name="end"/>.</summary>
    public void Ensure(long end, CancellationToken token)
    {
        int target = (int)Math.Min(end, Length);
        lock (_gate)
        {
            while (_available < target)
            {
                token.ThrowIfCancellationRequested();
                if (_cts.IsCancellationRequested) throw new OperationCanceledException();
                if (_error != null) throw new IOException("No se pudo leer el archivo: " + _error.Message, _error);
                Monitor.Wait(_gate, 50);
            }
        }
    }

    public void Dispose() => _cts.Cancel();
}

/// <summary>Vista de solo lectura de un <see cref="MemoryFile"/> que espera a los datos que falten.</summary>
internal sealed class MemoryFileStream(MemoryFile file, CancellationToken token) : Stream
{
    private long _position;

    public override bool CanRead => true;
    public override bool CanSeek => true;
    public override bool CanWrite => false;
    public override long Length => file.Length;
    public override long Position { get => _position; set => _position = value; }

    public override int Read(byte[] buffer, int offset, int count) => Read(buffer.AsSpan(offset, count));

    public override int Read(Span<byte> buffer)
    {
        int n = (int)Math.Max(0, Math.Min(buffer.Length, Length - _position));
        if (n == 0) return 0;
        file.Ensure(_position + n, token);
        file.Data.AsSpan((int)_position, n).CopyTo(buffer);
        _position += n;
        return n;
    }

    public override long Seek(long offset, SeekOrigin origin) => _position = origin switch
    {
        SeekOrigin.Begin => offset,
        SeekOrigin.Current => _position + offset,
        _ => Length + offset
    };

    public override void Flush() { }
    public override void SetLength(long value) => throw new NotSupportedException();
    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
}
