using System.Runtime.InteropServices.WindowsRuntime;
using Windows.Media;
using Windows.Storage.Streams;

namespace OldFi;

/// <summary>Teclas multimedia y tarjeta de reproducción de Windows.</summary>
public sealed class MediaKeys
{
    private readonly SystemMediaTransportControls? _controls;

    public MediaKeys(IntPtr window, Action<SystemMediaTransportControlsButton> pressed)
    {
        try
        {
            _controls = SystemMediaTransportControlsInterop.GetForWindow(window);
            _controls.IsEnabled = true;
            _controls.IsPlayEnabled = _controls.IsPauseEnabled = true;
            _controls.IsNextEnabled = _controls.IsPreviousEnabled = true;
            _controls.ButtonPressed += (_, e) => pressed(e.Button);
        }
        catch (Exception) { _controls = null; /* Sin integración: la app funciona igual. */ }
    }

    public void SetPlaying(bool playing)
    {
        if (_controls != null) _controls.PlaybackStatus = playing ? MediaPlaybackStatus.Playing : MediaPlaybackStatus.Paused;
    }

    public async Task SetTrackAsync(string title, string artist, string album, byte[]? cover)
    {
        if (_controls == null) return;
        try
        {
            var u = _controls.DisplayUpdater;
            u.Type = MediaPlaybackType.Music;
            u.MusicProperties.Title = title;
            u.MusicProperties.Artist = artist;
            u.MusicProperties.AlbumTitle = album;
            u.Thumbnail = null;
            if (cover != null)
            {
                var stream = new InMemoryRandomAccessStream();
                await stream.WriteAsync(cover.AsBuffer());
                stream.Seek(0);
                u.Thumbnail = RandomAccessStreamReference.CreateFromStream(stream);
            }
            u.Update();
        }
        catch (System.Runtime.InteropServices.COMException) { }
    }
}
