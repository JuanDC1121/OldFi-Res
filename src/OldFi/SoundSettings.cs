using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using Microsoft.Win32;
using OldFi.Core.Audio;

namespace OldFi;

/// <summary>Una banda del ecualizador, en pasos de medio decibelio.</summary>
public sealed class EqBand(int index, double gain, Action changed) : Observable
{
    private double _gain = gain;

    public string Label { get; } = Equalizer.Frequencies[index] is var f && f >= 1000 ? $"{f / 1000:0}k" : $"{Math.Floor(f):0}";
    public string FullName => $"Banda de {Label} Hz";

    public double Gain
    {
        get => _gain;
        set
        {
            double v = Math.Round(Math.Clamp(value, -Equalizer.MaxGain, Equalizer.MaxGain) * 2) / 2;
            bool moved = Set(ref _gain, v);
            Raise(nameof(GainText));
            if (moved) changed();
        }
    }

    public string GainText => _gain > 0 ? $"+{_gain:0.#} dB" : $"{_gain:0.#} dB";

    /// <summary>Cambia el valor sin avisar, para aplicar un ajuste completo de una vez.</summary>
    public void SetQuietly(double value)
    {
        _gain = value;
        Raise(nameof(Gain));
        Raise(nameof(GainText));
    }
}

public sealed record EqPreset(string Name, double[]? Gains)
{
    public static readonly EqPreset[] All =
    [
        new("Plano", [0, 0, 0, 0, 0, 0, 0, 0, 0, 0]),
        new("Más graves", [5, 5, 4, 2, 0, 0, 0, 0, 0, 0]),
        new("Menos graves", [-6, -5, -3, -1, 0, 0, 0, 0, 0, 0]),
        new("Más agudos", [0, 0, 0, 0, 0, 0, 1, 2.5, 4, 5]),
        new("Voz clara", [-3, -2, -1, 0, 1.5, 3, 3, 2, 0, -1]),
        new("Graves y agudos", [4, 3.5, 2, 0, -1, -1, 0, 2, 3.5, 4]),
        new("Tololoche y metales", [2, 4, 3, 0, -1, 1, 2.5, 2, 1, 0]),
        new("Personalizado", null)
    ];
}

/// <summary>
/// Windows elige solo el códec Bluetooth, por este orden: aptX Adaptive, AAC, aptX y SBC. La única preferencia
/// que se puede cambiar es desactivar AAC, con un valor del registro que Microsoft no documenta.
/// </summary>
public static class BluetoothCodec
{
    private const string Key = @"SYSTEM\CurrentControlSet\Services\BthA2dp\Parameters";
    private const string Value = "BluetoothAacEnable";

    public static bool AacEnabled
    {
        get
        {
            using var key = Registry.LocalMachine.OpenSubKey(Key);
            return key?.GetValue(Value) is not 0;
        }
    }

    /// <summary>Pide permiso de administrador. Devuelve false si se rechaza o falla.</summary>
    public static async Task<bool> SetAacAsync(bool enabled)
    {
        string arguments = enabled
            ? $@"delete ""HKLM\{Key}"" /v {Value} /f"
            : $@"add ""HKLM\{Key}"" /v {Value} /t REG_DWORD /d 0 /f";
        try
        {
            using var process = Process.Start(new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "reg.exe"), arguments)
            {
                UseShellExecute = true, Verb = "runas", WindowStyle = ProcessWindowStyle.Hidden
            });
            if (process == null) return false;
            await process.WaitForExitAsync();
            return AacEnabled == enabled;
        }
        catch (Win32Exception) { return false; }
    }
}
