using System.Runtime.InteropServices;

namespace OldFi.Core.Audio;

public sealed record SourceFormat(string Name, bool Lossless, int SampleRate, int Channels, int Bits, long TotalFrames)
{
    public TimeSpan Duration => TimeSpan.FromSeconds((double)TotalFrames / SampleRate);
}

/// <summary>Una canción sonando: un hilo decodifica por adelantado y otro alimenta el dispositivo.</summary>
internal sealed class PlaybackSession
{
    private readonly MemoryFile _file;
    private readonly string? _deviceId;
    private readonly bool _exclusive;
    private TimeSpan _start;
    private readonly PlaybackSession? _previous;
    private readonly CancellationTokenSource _cts = new();
    private readonly Thread _thread;
    private readonly object _gate = new();

    private IAudioDecoder? _decoder;
    private int[] _ring = [];
    private int _head, _count; // en tramas
    private int _capacity;
    private long _basePosition, _played, _pendingSeek = -1;
    private bool _decodedAll;
    private int _latencyFrames;
    private Exception? _decodeError;

    public double Balance;
    public double Volume = 1;
    public double[]? Equalizer;
    public int Dropouts { get; private set; }
    public SourceFormat? Source { get; private set; }
    public OutputFormat? Output { get; private set; }

    public event Action<PlaybackSession>? Opened;
    public event Action<PlaybackSession>? Finished;
    public event Action<PlaybackSession, Exception>? Failed;

    public PlaybackSession(MemoryFile file, string? deviceId, bool exclusive, TimeSpan start, double balance, PlaybackSession? previous)
    {
        (_file, _deviceId, _exclusive, _start, Balance, _previous) = (file, deviceId, exclusive, start, balance, previous);
        _thread = new Thread(Run) { IsBackground = true, Name = "OldFi salida" };
    }

    public void Begin() => _thread.Start();

    /// <summary>Pide parar sin bloquear; la sesión siguiente espera a que esta suelte el dispositivo.</summary>
    public void Stop() => _cts.Cancel();

    public bool Join(int milliseconds) => _thread.Join(milliseconds);

    public TimeSpan Position
    {
        get
        {
            lock (_gate)
            {
                if (Source is not { } s) return _start;
                if (_pendingSeek >= 0) return TimeSpan.FromSeconds((double)_pendingSeek / s.SampleRate);
                long frame = _basePosition + Math.Max(0, _played - _latencyFrames);
                return TimeSpan.FromSeconds((double)frame / s.SampleRate);
            }
        }
    }

    public void Seek(TimeSpan position)
    {
        lock (_gate)
        {
            if (Source is not { } s) { _start = position; return; } // Aún abriendo: empezará ahí.
            _pendingSeek = Math.Clamp((long)(position.TotalSeconds * s.SampleRate), 0, Math.Max(0, s.TotalFrames - 1));
            _head = _count = 0;
            Monitor.PulseAll(_gate);
        }
    }

    private void Run()
    {
        Thread? decodeThread = null;
        bool finished = false;
        Exception? error = null;
        int task = 0;
        IntPtr mmcss = AvSetMmThreadCharacteristics("Pro Audio", ref task);
        try
        {
            _previous?._thread.Join();
            _decoder = AudioFormats.Open(_file, _cts.Token);
            var d = _decoder;
            var source = new SourceFormat(d.FormatName, d.IsLossless, d.SampleRate, d.Channels, d.BitsPerSample, d.TotalFrames);

            using var output = new WasapiOutput(_deviceId, d.SampleRate, d.Channels, d.BitsPerSample, _exclusive);
            var format = output.Format;
            var converter = new PcmConverter(d.BitsPerSample, d.Channels, format.Channels, format.ContainerBits, format.ValidBits, d.SampleRate);
            _latencyFrames = output.BufferFrames;
            _capacity = d.SampleRate * 2;
            _ring = new int[_capacity * d.Channels];
            lock (_gate)
            {
                if (_start > TimeSpan.Zero)
                    _pendingSeek = Math.Clamp((long)(_start.TotalSeconds * d.SampleRate), 0, Math.Max(0, d.TotalFrames - 1));
                Source = source;
                Output = format;
            }
            Opened?.Invoke(this);

            decodeThread = new Thread(Decode) { IsBackground = true, Name = "OldFi decodificador", Priority = ThreadPriority.AboveNormal };
            decodeThread.Start();

            // Margen inicial para no empezar con cortes.
            lock (_gate)
                while (!_decodedAll && (_pendingSeek >= 0 || _count < Math.Max(output.BufferFrames * 2, d.SampleRate / 4)))
                {
                    _cts.Token.ThrowIfCancellationRequested();
                    Monitor.Wait(_gate, 50);
                }

            var scratch = new int[output.BufferFrames * d.Channels];
            int drained = 0;
            bool started = false;
            while (!_cts.IsCancellationRequested)
            {
                if (started && !output.WaitForSpace(2000))
                    throw new AudioOutputException("El dispositivo de audio dejó de responder.");
                int needed = output.FramesNeeded;
                if (needed > 0)
                {
                    int got = Take(scratch, needed, d.Channels, out bool ended);
                    Array.Clear(scratch, got * d.Channels, (needed - got) * d.Channels);
                    output.Write(needed, (target, frames) => converter.Convert(scratch, target, frames, Volatile.Read(ref Balance), Volatile.Read(ref Equalizer),
                        Volatile.Read(ref Volume)));
                    if (got < needed && ended) drained += needed - got;
                    else if (got == needed) drained = 0;
                }
                if (!started) { output.Start(); started = true; }
                if (drained >= output.BufferFrames * 2) { finished = true; break; }
            }
        }
        catch (OperationCanceledException) { }
        catch (COMException e) { error = new AudioOutputException(WasapiOutput.Describe(e.HResult), e); }
        catch (Exception e) { error = e; }
        finally
        {
            bool stopped = _cts.IsCancellationRequested;
            _cts.Cancel();
            decodeThread?.Join();
            _decoder?.Dispose();
            if (mmcss != IntPtr.Zero) AvRevertMmThreadCharacteristics(mmcss);
            error ??= _decodeError;
            if (!stopped && error != null) Failed?.Invoke(this, error);
            else if (!stopped && finished) Finished?.Invoke(this);
        }
    }

    private int Take(int[] target, int frames, int channels, out bool ended)
    {
        lock (_gate)
        {
            int n = _pendingSeek >= 0 ? 0 : Math.Min(frames, _count);
            int first = Math.Min(n, _capacity - _head);
            Array.Copy(_ring, _head * channels, target, 0, first * channels);
            Array.Copy(_ring, 0, target, first * channels, (n - first) * channels);
            _head = (_head + n) % _capacity;
            _count -= n;
            _played += n;
            ended = _decodedAll && _pendingSeek < 0;
            if (n < frames && !ended && _pendingSeek < 0) Dropouts++;
            Monitor.PulseAll(_gate);
            return n;
        }
    }

    private void Decode()
    {
        try
        {
            var d = _decoder!;
            int channels = d.Channels;
            var block = new int[4096 * channels];
            while (!_cts.IsCancellationRequested)
            {
                long seek;
                lock (_gate)
                {
                    while (_pendingSeek < 0 && (_decodedAll || _capacity - _count < 4096))
                    {
                        if (_cts.IsCancellationRequested) return;
                        Monitor.Wait(_gate, 100);
                    }
                    seek = _pendingSeek;
                }
                if (seek >= 0) d.Seek(seek);
                int n = d.Read(block, 4096);
                lock (_gate)
                {
                    if (_pendingSeek >= 0)
                    {
                        if (_pendingSeek != seek) continue; // Otro salto mientras tanto: este ya no vale.
                        _pendingSeek = -1;
                        _basePosition = seek;
                        _played = 0;
                        _head = _count = 0;
                        _decodedAll = false;
                    }
                    if (n == 0) _decodedAll = true;
                    int tail = (_head + _count) % _capacity, first = Math.Min(n, _capacity - tail);
                    Array.Copy(block, 0, _ring, tail * channels, first * channels);
                    Array.Copy(block, first * channels, _ring, 0, (n - first) * channels);
                    _count += n;
                    Monitor.PulseAll(_gate);
                }
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception e)
        {
            _decodeError = e;
            lock (_gate) { _decodedAll = true; Monitor.PulseAll(_gate); }
        }
    }

    [DllImport("avrt.dll", CharSet = CharSet.Unicode, EntryPoint = "AvSetMmThreadCharacteristicsW")]
    private static extern IntPtr AvSetMmThreadCharacteristics(string name, ref int index);

    [DllImport("avrt.dll")]
    private static extern bool AvRevertMmThreadCharacteristics(IntPtr handle);
}
