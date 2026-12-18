using System.Runtime.InteropServices;
using NAudio.CoreAudioApi;
using NAudio.Wave;

namespace OldFi.Core.Audio;

public sealed record OutputFormat(string Device, bool Exclusive, int SampleRate, int Channels, int ContainerBits, int ValidBits,
    bool Bluetooth = false);

/// <summary>PCM entero con los bits válidos declarados aparte (por ejemplo, 24 bits dentro de 32).</summary>
[StructLayout(LayoutKind.Sequential, Pack = 2)]
internal sealed class PcmFormat : WaveFormat
{
    private readonly short _validBits;
    private readonly int _channelMask;
    private readonly Guid _subFormat = new("00000001-0000-0010-8000-00aa00389b71");

    public PcmFormat(int rate, int channels, int container, int valid) : base(rate, container, channels)
    {
        waveFormatTag = WaveFormatEncoding.Extensible;
        extraSize = 22;
        _validBits = (short)valid;
        _channelMask = channels switch { 1 => 0x4, 2 => 0x3, 4 => 0x33, 6 => 0x3F, 8 => 0x63F, _ => (1 << channels) - 1 };
    }
}

/// <summary>
/// Salida WASAPI. Intenta siempre el modo exclusivo a la frecuencia original; si el dispositivo no puede,
/// usa el mezclador de Windows y lo indica en <see cref="Format"/>.
/// Debe crearse y usarse en el mismo hilo.
/// </summary>
internal sealed class WasapiOutput : IDisposable
{
    // Pedir el nombre a Windows tarda hasta 0,3 s.
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, string> Names = new();

    private const int NotAligned = unchecked((int)0x88890019);
    private const int DeviceInUse = unchecked((int)0x8889000A);

    private readonly MMDevice _device;
    private readonly AudioClient _client;
    private readonly AudioRenderClient _render;
    private readonly EventWaitHandle _event = new(false, EventResetMode.AutoReset);
    private bool _started;

    public OutputFormat Format { get; } = null!;
    public int BufferFrames { get; }
    public int BytesPerFrame => Format.Channels * Format.ContainerBits / 8;

    public WasapiOutput(string? deviceId, int rate, int channels, int bits, bool exclusive)
    {
        using var enumerator = new MMDeviceEnumerator();
        _device = FindDevice(enumerator, deviceId);
        string name = Names.GetOrAdd(_device.ID, _ => _device.FriendlyName);
        int outChannels = channels == 1 ? 2 : channels;
        bool bluetooth = IsBluetooth(_device);
        try
        {
            if (exclusive)
            {
                foreach (var (container, valid) in Candidates(bits))
                {
                    var format = new PcmFormat(rate, outChannels, container, valid);
                    if (!Supports(format)) continue;
                    if (OpenExclusive(format) is not { } opened) continue;
                    _client = opened;
                    Format = new OutputFormat(name, true, rate, outChannels, container, valid, bluetooth);
                    break;
                }
            }
            if (_client == null)
            {
                _client = _device.AudioClient;
                _client.Initialize(AudioClientShareMode.Shared,
                    AudioClientStreamFlags.EventCallback | AudioClientStreamFlags.AutoConvertPcm | AudioClientStreamFlags.SrcDefaultQuality,
                    100 * 10000L, 0, new PcmFormat(rate, outChannels, 32, 32), Guid.Empty);
                Format = new OutputFormat(name, false, rate, outChannels, 32, 32, bluetooth);
            }
            BufferFrames = _client.BufferSize;
            _client.SetEventHandle(_event.SafeWaitHandle.DangerousGetHandle());
            _render = _client.AudioRenderClient;
        }
        catch (COMException e)
        {
            Dispose();
            throw new AudioOutputException(Describe(e.HResult), e);
        }
        catch { Dispose(); throw; }
    }

    /// <summary>Mira por qué bus está conectado el dispositivo: BTHENUM, BTHLEDEVICE, BTHHFENUM…</summary>
    private static bool IsBluetooth(MMDevice device)
    {
        try
        {
            var bus = new PropertyKey(new Guid("a45c254e-df1c-4efd-8020-67d146a850e0"), 24);
            return device.Properties.Contains(bus) && device.Properties[bus].Value is string s
                && s.StartsWith("BTH", StringComparison.OrdinalIgnoreCase);
        }
        catch (COMException) { return false; }
    }

    private static MMDevice FindDevice(MMDeviceEnumerator enumerator, string? id)
    {
        if (id != null)
        {
            try
            {
                var chosen = enumerator.GetDevice(id);
                if (chosen.State == DeviceState.Active) return chosen;
            }
            catch (COMException) { /* Ya no existe: usar el predeterminado. */ }
        }
        try { return enumerator.GetDefaultAudioEndpoint(DataFlow.Render, Role.Multimedia); }
        catch (COMException e) { throw new AudioOutputException("No hay ningún dispositivo de audio disponible.", e); }
    }

    /// <summary>
    /// Formatos que conservan todos los bits de la canción. Se prefieren los de 24 bits también para canciones de 16:
    /// el relleno no cambia las muestras y deja margen para que el volumen y el ecualizador no pierdan detalle.
    /// </summary>
    private static IEnumerable<(int Container, int Valid)> Candidates(int bits)
    {
        if (bits <= 24)
        {
            yield return (32, 24);
            yield return (24, 24);
        }
        yield return (32, 32);
        if (bits <= 16) yield return (16, 16);
    }

    private bool Supports(WaveFormat format)
    {
        using var probe = _device.AudioClient;
        try { return probe.IsFormatSupported(AudioClientShareMode.Exclusive, format); }
        catch (COMException e) when (e.HResult == DeviceInUse) { throw; }
        catch (COMException) { return false; }
    }

    private AudioClient? OpenExclusive(WaveFormat format)
    {
        const AudioClientStreamFlags flags = AudioClientStreamFlags.EventCallback;
        var client = _device.AudioClient;
        // Un búfer holgado aguanta mejor los picos de CPU; si el controlador no lo admite, el suyo por defecto.
        foreach (long wanted in new[] { 400_000L, client.DefaultDevicePeriod })
        {
            long period = wanted;
            for (int attempt = 0; attempt < 2; attempt++)
            {
                try
                {
                    client.Initialize(AudioClientShareMode.Exclusive, flags, period, period, format, Guid.Empty);
                    return client;
                }
                catch (COMException e) when (e.HResult == DeviceInUse)
                {
                    client.Dispose();
                    throw;
                }
                catch (COMException e)
                {
                    int frames = e.HResult == NotAligned ? client.BufferSize : 0;
                    client.Dispose();
                    client = _device.AudioClient;
                    if (frames == 0) break;
                    period = (long)Math.Round(10_000_000.0 * frames / format.SampleRate);
                }
            }
        }
        client.Dispose();
        return null;
    }

    public bool WaitForSpace(int milliseconds) => _event.WaitOne(milliseconds);

    public int FramesNeeded => Format.Exclusive ? BufferFrames : BufferFrames - _client.CurrentPadding;

    public unsafe void Write(int frames, SpanAction fill)
    {
        if (frames <= 0) return;
        IntPtr p = _render.GetBuffer(frames);
        fill(new Span<byte>((void*)p, frames * BytesPerFrame), frames);
        _render.ReleaseBuffer(frames, AudioClientBufferFlags.None);
    }

    public delegate void SpanAction(Span<byte> target, int frames);

    public void Start()
    {
        _client.Start();
        _started = true;
    }

    public static string Describe(int hresult) => unchecked((uint)hresult) switch
    {
        0x8889000A => "Otra aplicación está usando el dispositivo de audio en modo exclusivo. Ciérrala y vuelve a intentarlo.",
        0x88890004 => "El dispositivo de audio se desconectó.",
        0x88890008 => "El dispositivo no admite el formato de esta canción.",
        _ => $"El dispositivo de audio devolvió un error (0x{hresult:X8})."
    };

    public void Dispose()
    {
        if (_started)
            try { _client.Stop(); } catch (COMException) { }
        _render?.Dispose();
        _client?.Dispose();
        _device.Dispose();
        _event.Dispose();
    }
}

public sealed class AudioOutputException(string message, Exception? inner = null) : Exception(message, inner);
