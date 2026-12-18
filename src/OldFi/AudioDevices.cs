using System.Runtime.InteropServices;
using NAudio.CoreAudioApi;

namespace OldFi;

public static class AudioDevices
{
    /// <summary>Salidas de audio conectadas. Tarda cerca de un segundo: llamar en segundo plano.</summary>
    public static List<DeviceChoice> List()
    {
        var list = new List<DeviceChoice> { new(null, "Predeterminado de Windows") };
        try
        {
            using var enumerator = new MMDeviceEnumerator();
            foreach (var d in enumerator.EnumerateAudioEndPoints(DataFlow.Render, DeviceState.Active))
                using (d) list.Add(new(d.ID, d.FriendlyName));
        }
        catch (COMException) { }
        return list;
    }
}
