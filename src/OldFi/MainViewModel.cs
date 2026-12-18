using System.Collections.ObjectModel;
using System.Globalization;
using System.IO;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using OldFi.Core.Audio;
using OldFi.Core.Library;
using OldFi.Core.Theming;

namespace OldFi;

public sealed class MainViewModel : Observable, IDisposable
{
    private readonly Dispatcher _ui = Dispatcher.CurrentDispatcher;
    private readonly PlayerEngine _engine = new();
    private readonly PlayQueue _queue = new();
    private readonly TrackInfoCache _cache = new(Path.Combine(Settings.Folder, "metadata.json"));
    private readonly DispatcherTimer _timer;
    private readonly DispatcherTimer _searchDelay;
    private CancellationTokenSource _browse = new();
    private int _failuresInARow;
    private bool _selectingInTree;

    public Settings Settings { get; } = Settings.Load();
    public MediaKeys? MediaKeys { get; set; }
    public ThemeService Theme { get; } = new();

    public MainViewModel(string? openFolder)
    {
        _cache.Load();
        _queue.Shuffle = Settings.Shuffle;
        _queue.Repeat = Settings.Repeat;
        _engine.Balance = Settings.Balance;
        if (Settings.EqGains.Length != 10) Settings.EqGains = new double[10];
        EqBands = [.. Enumerable.Range(0, 10).Select(i => new EqBand(i, Settings.EqGains[i], OnBandMoved))];
        ApplyEqualizer();
        ApplyVolume();
        ApplyTheme();
        _engine.SetOutput(Settings.DeviceId, Settings.Exclusive);
        _engine.Opened += (s, o) => OnUi(() => { _failuresInARow = 0; ShowSignal(s, o); });
        _engine.Finished += () => OnUi(() => Advance(automatic: true));
        _engine.Failed += e => OnUi(() => OnFailed(e));

        if (openFolder != null && !Settings.Roots.Contains(openFolder, StringComparer.OrdinalIgnoreCase))
        {
            Settings.Roots.Add(openFolder);
            Settings.LastFolder = openFolder;
            Settings.Save();
        }
        foreach (var r in Settings.Roots) Roots.Add(new FolderNode(r, isRoot: true));
        _ = RefreshDevicesAsync();

        _timer = new DispatcherTimer(TimeSpan.FromMilliseconds(200), DispatcherPriority.Background, (_, _) => Tick(), _ui);
        _searchDelay = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(300) };
        _searchDelay.Tick += (_, _) => { _searchDelay.Stop(); _ = RefreshAsync(); };
    }

    public async Task StartAsync()
    {
        var folder = Settings.LastFolder is { } f && Directory.Exists(f) ? f : Roots.FirstOrDefault()?.Path;
        await OpenFolderAsync(folder);
        if (Settings.LastTrack is { } track && File.Exists(track) && _engine.State == PlayerState.Stopped)
        {
            _queue.Set(await Task.Run(() => MusicFolders.Tracks(Path.GetDirectoryName(track)!)), track);
            Position = Settings.LastPosition;
            _engine.Prepare(track, TimeSpan.FromSeconds(Settings.LastPosition));
            _ = LoadWaveAsync(track);
            await ShowTrackAsync(track);
        }
    }

    /// <summary>Ejecuta en la interfaz solo si, al llegar, sigue sonando la misma reproducción.</summary>
    private void OnUi(Action action)
    {
        int generation = _engine.Generation;
        _ui.BeginInvoke(() => { if (generation == _engine.Generation) action(); });
    }

    // ---------- Carpetas ----------

    public ObservableCollection<FolderNode> Roots { get; } = [];
    public ObservableCollection<object> Items { get; } = [];
    public ObservableCollection<Crumb> Crumbs { get; } = [];

    /// <summary>Carpeta abierta; null es la pantalla con todas las carpetas añadidas.</summary>
    public string? CurrentFolder { get; private set; }
    public string FolderTitle { get => _folderTitle; private set => Set(ref _folderTitle, value); }
    private string _folderTitle = "";
    public string Summary { get => _summary; private set => Set(ref _summary, value); }
    private string _summary = "";
    public string Message { get => _message; private set { if (Set(ref _message, value)) Raise(nameof(HasMessage)); } }
    private string _message = "";
    public bool HasMessage => Message.Length > 0;
    public bool HasRoots => Roots.Count > 0;
    public bool NeedsFolder => Roots.Count == 0;
    public bool CanPlayFolder { get => _canPlayFolder; private set => Set(ref _canPlayFolder, value); }
    private bool _canPlayFolder;
    public bool CanGoUp => CurrentFolder != null;

    public string Search
    {
        get => _search;
        set
        {
            if (!Set(ref _search, value)) return;
            _searchDelay.Stop();
            _searchDelay.Start();
        }
    }
    private string _search = "";

    public async Task AddRootAsync(string path)
    {
        path = Path.TrimEndingDirectorySeparator(path);
        if (!Settings.Roots.Contains(path, StringComparer.OrdinalIgnoreCase))
        {
            Settings.Roots.Add(path);
            Roots.Add(new FolderNode(path, isRoot: true));
            Settings.Save();
            RaiseRoots();
        }
        await OpenFolderAsync(path);
    }

    /// <summary>Deja de mostrar la carpeta. No toca los archivos.</summary>
    public async Task RemoveRootAsync(string path)
    {
        Settings.Roots.RemoveAll(r => r.Equals(path, StringComparison.OrdinalIgnoreCase));
        if (Roots.FirstOrDefault(r => r.Path == path) is { } node) Roots.Remove(node);
        Settings.Save();
        RaiseRoots();
        await OpenFolderAsync(null);
    }

    private void RaiseRoots()
    {
        Raise(nameof(HasRoots));
        Raise(nameof(NeedsFolder));
    }

    public Task SelectFromTreeAsync(FolderNode node) =>
        _selectingInTree || node.Path == CurrentFolder ? Task.CompletedTask : OpenFolderAsync(node.Path);

    public Task GoUpAsync()
    {
        if (CurrentFolder == null) return Task.CompletedTask;
        bool root = Settings.Roots.Contains(CurrentFolder, StringComparer.OrdinalIgnoreCase);
        return OpenFolderAsync(root ? null : Path.GetDirectoryName(CurrentFolder));
    }

    public async Task OpenFolderAsync(string? path)
    {
        CurrentFolder = path;
        _search = "";
        Raise(nameof(Search));
        Raise(nameof(CanGoUp));
        Settings.LastFolder = path;
        FolderTitle = path == null ? "Mi música" : FolderNode.FolderName(path);
        BuildCrumbs(path);
        await RefreshAsync();
        await SelectInTreeAsync(path);
    }

    private string? RootOf(string path) => Settings.Roots
        .Where(r => path.Equals(r, StringComparison.OrdinalIgnoreCase)
            || path.StartsWith(Path.TrimEndingDirectorySeparator(r) + "\\", StringComparison.OrdinalIgnoreCase))
        .MaxBy(r => r.Length);

    private void BuildCrumbs(string? path)
    {
        Crumbs.Clear();
        Crumbs.Add(new("Mi música", null));
        if (path == null) return;
        var parts = new Stack<Crumb>();
        var root = RootOf(path);
        for (string? p = path; p != null; p = Path.GetDirectoryName(p))
        {
            parts.Push(new(FolderNode.FolderName(p), p));
            if (root == null || p.Length <= root.Length) break;
        }
        foreach (var c in parts) Crumbs.Add(c);
    }

    private async Task SelectInTreeAsync(string? path)
    {
        if (path == null || RootOf(path) is not { } root) return;
        var node = Roots.FirstOrDefault(r => r.Path.Equals(root, StringComparison.OrdinalIgnoreCase));
        while (node != null && !node.Path.Equals(path, StringComparison.OrdinalIgnoreCase))
        {
            node.IsExpanded = true;
            await node.LoadAsync();
            node = node.Children.FirstOrDefault(c => c != null &&
                (path.Equals(c.Path, StringComparison.OrdinalIgnoreCase) || path.StartsWith(c.Path + "\\", StringComparison.OrdinalIgnoreCase)));
        }
        if (node == null || CurrentFolder != path) return;
        _selectingInTree = true;
        node.IsSelected = true;
        if (node.IsRoot) node.IsExpanded = true;
        _selectingInTree = false;
    }

    /// <summary>Vuelve a leer la carpeta abierta (o la búsqueda en ella).</summary>
    public async Task RefreshAsync()
    {
        _browse.Cancel();
        _browse = new CancellationTokenSource();
        var token = _browse.Token;
        string? folder = CurrentFolder;
        string search = Search.Trim();
        Message = "";
        try
        {
            List<string> folders, tracks;
            if (search.Length > 0)
            {
                Summary = "Buscando…";
                var where = folder != null ? [folder] : Settings.Roots.ToArray();
                (folders, tracks) = await Task.Run(() => Find(where, search, token), token);
            }
            else if (folder == null)
            {
                (folders, tracks) = ([.. Settings.Roots], []);
            }
            else
            {
                Summary = "Leyendo…";
                (folders, tracks) = await Task.Run(() => (MusicFolders.Subfolders(folder), MusicFolders.Tracks(folder)), token);
            }
            if (token.IsCancellationRequested) return;

            Items.Clear();
            foreach (var f in folders) Items.Add(new FolderRow(f, folder == null && search.Length == 0));
            var rows = tracks.Select((t, i) => new TrackRow(t, i + 1, _cache.Known(t)) { IsCurrent = t == _engine.CurrentPath }).ToList();
            foreach (var r in rows) Items.Add(r);
            CanPlayFolder = Items.Count > 0;
            Summarize(folders.Count, rows);
            if (Items.Count == 0 && HasRoots)
                Message = search.Length > 0 ? $"No hay nada que coincida con «{search}»." : "Esta carpeta no tiene música.";
            await LoadInfoAsync(rows, token);
            if (!token.IsCancellationRequested) Summarize(folders.Count, rows);
        }
        catch (OperationCanceledException) { }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            if (token.IsCancellationRequested) return;
            Items.Clear();
            CanPlayFolder = false;
            Summary = "";
            Message = "No se puede abrir esta carpeta. Si está en Google Drive o en un disco externo, comprueba que esté conectado.";
        }
    }

    private void Summarize(int folders, List<TrackRow> rows)
    {
        var parts = new List<string>();
        if (folders > 0) parts.Add(Text.Folders(folders));
        if (rows.Count > 0)
        {
            parts.Add(Text.Songs(rows.Count));
            double seconds = rows.Sum(r => r.Info?.Seconds ?? 0);
            if (seconds > 0 && rows.All(r => r.Info != null))
            {
                int minutes = (int)Math.Round(seconds / 60);
                parts.Add(minutes >= 60 ? $"{minutes / 60} h {minutes % 60} min" : $"{minutes} min");
            }
        }
        Summary = string.Join(" · ", parts);
    }

    private async Task LoadInfoAsync(List<TrackRow> rows, CancellationToken token)
    {
        await Parallel.ForEachAsync(rows, new ParallelOptions { MaxDegreeOfParallelism = 4, CancellationToken = token }, async (row, t) =>
        {
            try
            {
                var info = _cache.Get(row.Path);
                await _ui.InvokeAsync(() => row.Info = info, DispatcherPriority.Background, t);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        });
        _ = Task.Run(_cache.Save, CancellationToken.None);
    }

    private (List<string>, List<string>) Find(string[] folders, string text, CancellationToken token)
    {
        var compare = CultureInfo.CurrentCulture.CompareInfo;
        const CompareOptions options = CompareOptions.IgnoreCase | CompareOptions.IgnoreNonSpace;
        var words = text.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        bool Matches(string s) => words.All(w => compare.IndexOf(s, w, options) >= 0);

        var foundFolders = new List<string>();
        var foundTracks = new List<string>();
        void Walk(string folder)
        {
            token.ThrowIfCancellationRequested();
            foreach (var t in MusicFolders.Tracks(folder))
            {
                var i = _cache.Known(t);
                if (Matches($"{Path.GetFileName(t)} {i?.Title} {i?.Artist} {i?.Album}")) foundTracks.Add(t);
            }
            foreach (var f in MusicFolders.Subfolders(folder))
            {
                if (Matches(Path.GetFileName(f))) foundFolders.Add(f);
                Walk(f);
            }
        }
        foreach (var f in folders) Walk(f);
        return (foundFolders, foundTracks);
    }

    // ---------- Reproducción ----------

    public ObservableCollection<TrackRow> UpNext { get; } = [];

    public bool IsPlaying => _engine.State == PlayerState.Playing;
    public string PlayGlyph => IsPlaying ? "\uE769" : "\uE768";
    public string PlayHint => IsPlaying ? "Pausar (Espacio)" : "Reproducir (Espacio)";
    public bool HasTrack => _engine.CurrentPath != null;

    public string NowTitle { get => _nowTitle; private set => Set(ref _nowTitle, value); }
    private string _nowTitle = "OldFi-Res";
    public string NowArtist { get => _nowArtist; private set => Set(ref _nowArtist, value); }
    private string _nowArtist = "Elige una canción";
    public string NowAlbum { get => _nowAlbum; private set => Set(ref _nowAlbum, value); }
    private string _nowAlbum = "";
    public ImageSource? Cover { get => _cover; private set => Set(ref _cover, value); }
    private ImageSource? _cover;

    public double Position { get => _position; set { if (Set(ref _position, value)) Raise(nameof(PositionText)); } }
    private double _position;
    public double Duration { get => _duration; private set { if (Set(ref _duration, value)) Raise(nameof(DurationText)); } }
    private double _duration = 1;
    public string PositionText => Text.Time(TimeSpan.FromSeconds(Position));
    public string DurationText => HasTrack ? Text.Time(TimeSpan.FromSeconds(Duration)) : "0:00";
    public bool IsSeeking { get; set; }

    public void PlayTrack(TrackRow row)
    {
        _queue.Set(Items.OfType<TrackRow>().Select(t => t.Path), row.Path);
        PlayCurrent();
    }

    /// <summary>Reproduce la carpeta con sus subcarpetas, o los resultados de la búsqueda.</summary>
    public async Task PlayFolderAsync(string? folder, bool shuffle)
    {
        try
        {
            List<string> tracks;
            if (folder == null && Search.Trim().Length > 0) tracks = [.. Items.OfType<TrackRow>().Select(t => t.Path)];
            else
            {
                var from = (folder ?? CurrentFolder) is { } f ? [f] : Settings.Roots.ToArray();
                tracks = await Task.Run(() => from.SelectMany(x => MusicFolders.AllTracks(x)).ToList());
            }
            if (tracks.Count == 0) { Message = "No hay canciones para reproducir aquí."; return; }
            Shuffle = shuffle;
            _queue.Set(tracks, shuffle ? tracks[Random.Shared.Next(tracks.Count)] : tracks[0]);
            PlayCurrent();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Message = "No se pudo leer la carpeta."; }
    }

    private void PlayCurrent()
    {
        if (_queue.Current is not { } path) return;
        Message = "";
        Position = 0;
        try { _engine.Play(path); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or NotSupportedException)
        {
            OnFailed(e);
            return;
        }
        _ = ShowTrackAsync(path);
        _ = LoadWaveAsync(path);
        _ = _engine.PreloadAsync(_queue.PeekNext());
    }

    private async Task ShowTrackAsync(string path)
    {
        foreach (var t in Items.OfType<TrackRow>()) t.IsCurrent = t.Path == path;
        RaiseState();
        RefreshUpNext();
        var known = _cache.Known(path);
        NowTitle = known?.Title ?? TrackInfo.CleanName(path);
        NowArtist = known?.Artist ?? "";
        NowAlbum = known?.Album ?? "";
        if (known is { Seconds: > 0 }) Duration = known.Seconds;
        try
        {
            var (info, bytes, image) = await Task.Run(() =>
            {
                var cover = TrackInfo.ReadCover(path);
                var bitmap = LoadImage(cover);
                return (_cache.Get(path), cover, (bitmap, ThemeService.SeedFrom(bitmap)));
            });
            if (_engine.CurrentPath != path) return;
            NowTitle = info.Title;
            NowArtist = info.Artist.Length > 0 ? info.Artist : FolderNode.FolderName(Path.GetDirectoryName(path)!);
            NowAlbum = info.Album;
            if (info.Seconds > 0) Duration = info.Seconds;
            (Cover, _seed) = image;
            ApplyTheme();
            if (MediaKeys != null) await MediaKeys.SetTrackAsync(NowTitle, NowArtist, NowAlbum, bytes);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    private static BitmapImage? LoadImage(byte[]? bytes)
    {
        if (bytes == null) return null;
        try
        {
            var image = new BitmapImage();
            image.BeginInit();
            image.CacheOption = BitmapCacheOption.OnLoad;
            image.DecodePixelWidth = 640;
            image.StreamSource = new MemoryStream(bytes);
            image.EndInit();
            image.Freeze();
            return image;
        }
        catch (Exception e) when (e is NotSupportedException or IOException or ArgumentException) { return null; }
    }

    private void OnFailed(Exception e)
    {
        Message = e.Message;
        if (e is AudioOutputException) { _engine.Pause(); RaiseState(); return; }
        // Canción ilegible: se pasa a la siguiente, sin recorrer la cola entera si todo falla.
        if (++_failuresInARow < 3 && _queue.MoveNext(false) != null)
        {
            PlayCurrent();
            Message = $"Se omitió una canción que no se pudo leer. {e.Message}";
        }
        else { _engine.Stop(); RaiseState(); }
    }

    public void TogglePlay()
    {
        if (_engine.State == PlayerState.Playing) _engine.Pause();
        else if (_engine.State == PlayerState.Paused)
        {
            Message = "";
            try
            {
                _engine.Resume();
                if (Wave == null && _engine.CurrentPath is { } path) _ = LoadWaveAsync(path);
                _ = _engine.PreloadAsync(_queue.PeekNext());
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or NotSupportedException) { OnFailed(e); }
        }
        else if (_queue.Current != null) PlayCurrent();
        RaiseState();
        SavePosition();
    }

    public void Advance(bool automatic = false)
    {
        if (_queue.MoveNext(automatic) != null) { PlayCurrent(); return; }
        if (!automatic) return;
        _engine.Stop();
        Position = 0;
        RaiseState();
    }

    public void Previous()
    {
        if (Position > 4) { SeekTo(0); return; }
        if (_queue.MovePrevious() != null) PlayCurrent();
    }

    public void SeekTo(double seconds)
    {
        if (!HasTrack) return;
        seconds = Math.Clamp(seconds, 0, Duration);
        Position = seconds;
        _engine.Seek(TimeSpan.FromSeconds(seconds));
    }

    public void PlayFromQueue(TrackRow row)
    {
        if (_queue.JumpTo(row.Number) != null) PlayCurrent();
    }

    public async Task EnqueueAsync(object item, bool next)
    {
        try
        {
            var paths = item switch
            {
                TrackRow t => [t.Path],
                FolderRow f => await Task.Run(() => MusicFolders.AllTracks(f.Path).ToList()),
                _ => new List<string>()
            };
            if (paths.Count == 0) return;
            if (next) _queue.PlayNext(paths); else _queue.Append(paths);
            if (_engine.State == PlayerState.Stopped) PlayCurrent();
            RefreshUpNext();
            _ = _engine.PreloadAsync(_queue.PeekNext());
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Message = "No se pudo leer la carpeta."; }
    }

    private void RefreshUpNext()
    {
        UpNext.Clear();
        int from = _queue.Index + 1;
        for (int i = from; i < Math.Min(_queue.Items.Count, from + 100); i++)
            UpNext.Add(new TrackRow(_queue.Items[i], i, _cache.Known(_queue.Items[i])));
        Raise(nameof(UpNextTitle));
    }

    public string UpNextTitle => Math.Max(0, _queue.Items.Count - _queue.Index - 1) is var n and > 0
        ? $"A continuación · {n}" : "No hay más canciones en la cola";

    public bool Shuffle
    {
        get => _queue.Shuffle;
        set
        {
            _queue.Shuffle = Settings.Shuffle = value;
            Raise();
            RefreshUpNext();
            _ = _engine.PreloadAsync(_queue.PeekNext());
        }
    }

    public void CycleRepeat()
    {
        _queue.Repeat = Settings.Repeat = (RepeatMode)(((int)_queue.Repeat + 1) % 3);
        Raise(nameof(RepeatGlyph));
        Raise(nameof(RepeatOn));
        Raise(nameof(RepeatHint));
        _ = _engine.PreloadAsync(_queue.PeekNext());
    }

    public string RepeatGlyph => _queue.Repeat == RepeatMode.One ? "\uE8ED" : "\uE8EE";
    public bool RepeatOn => _queue.Repeat != RepeatMode.Off;
    public string RepeatHint => _queue.Repeat switch
    {
        RepeatMode.Off => "Repetir: no", RepeatMode.All => "Repetir: toda la cola", _ => "Repetir: esta canción"
    };

    private void RaiseState()
    {
        Raise(nameof(IsPlaying));
        Raise(nameof(PlayGlyph));
        Raise(nameof(PlayHint));
        Raise(nameof(HasTrack));
        Raise(nameof(DurationText));
        MediaKeys?.SetPlaying(IsPlaying);
    }

    // ---------- Sonido ----------

    private SourceFormat? _source;
    private OutputFormat? _output;

    public ObservableCollection<DeviceChoice> Devices { get; } = [];

    public DeviceChoice? SelectedDevice
    {
        get => _selectedDevice;
        set
        {
            if (value == null || !Set(ref _selectedDevice, value)) return;
            Settings.DeviceId = value.Id;
            _engine.SetOutput(value.Id, Exclusive);
        }
    }
    private DeviceChoice? _selectedDevice;

    public bool Exclusive
    {
        get => Settings.Exclusive;
        set
        {
            Settings.Exclusive = value;
            Raise();
            Message = "";
            _engine.SetOutput(Settings.DeviceId, value);
            RaiseSignal();
        }
    }

    public async Task RefreshDevicesAsync()
    {
        var list = await Task.Run(AudioDevices.List);
        if (list.SequenceEqual(Devices)) return;
        Devices.Clear();
        foreach (var d in list) Devices.Add(d);
        // Si el elegido está desconectado se muestra el predeterminado, pero se recuerda la elección.
        _selectedDevice = list.FirstOrDefault(d => d.Id == Settings.DeviceId) ?? list[0];
        Raise(nameof(SelectedDevice));
    }

    /// <summary>De -100 (izquierda) a 100 (derecha).</summary>
    public double Balance
    {
        get => _engine.Balance * 100;
        set
        {
            double v = Math.Abs(value) < 3 ? 0 : Math.Round(value); // Imán en el centro.
            _engine.Balance = Settings.Balance = v / 100;
            Raise();
            Raise(nameof(BalanceText));
            Raise(nameof(IsBalanced));
            RaiseSignal();
        }
    }

    public bool IsBalanced => _engine.Balance == 0;
    public string BalanceText => _engine.Balance switch
    {
        0 => "Centro",
        > 0 => $"Izquierdo al {100 - Balance:0} %",
        _ => $"Derecho al {100 + Balance:0} %"
    };

    /// <summary>Volumen propio de OldFi, de 0 a 100. El de Windows no se toca.</summary>
    public double Volume
    {
        get => Settings.Volume;
        set
        {
            Settings.Volume = Math.Clamp(Math.Round(value), 0, 100);
            if (Settings.Volume > 0) _muted = null;
            ApplyVolume();
        }
    }
    private double? _muted;

    private void ApplyVolume()
    {
        // Curva cúbica: el control se nota parejo al oído en todo el recorrido.
        _engine.Volume = Math.Pow(Settings.Volume / 100, 3);
        Raise(nameof(Volume));
        Raise(nameof(VolumeText));
        Raise(nameof(VolumeGlyph));
        RaiseSignal();
    }

    public void ToggleMute()
    {
        if (Volume > 0) { double before = Volume; Volume = 0; _muted = before; }
        else Volume = _muted ?? 50;
    }

    public string VolumeText => $"{Volume:0} %";
    public string VolumeGlyph => Volume == 0 ? "\uE74F" : Volume < 34 ? "\uE993" : Volume < 67 ? "\uE994" : "\uE995";

    private void ShowSignal(SourceFormat source, OutputFormat output)
    {
        (_source, _output) = (source, output);
        if (source.TotalFrames > 0) Duration = source.Duration.TotalSeconds;
        RaiseSignal();
    }

    // ---------- Barra de reproducción ----------

    private CancellationTokenSource _waveWork = new();

    public float[]? Wave { get => _wave; private set => Set(ref _wave, value); }
    private float[]? _wave;

    public string[] SeekStyleNames { get; } = ["Onda de la canción", "Serpiente", "Clásica"];
    public SeekStyle SeekStyle => Settings.SeekStyle;
    public int SeekStyleIndex
    {
        get => (int)Settings.SeekStyle;
        set
        {
            Settings.SeekStyle = (SeekStyle)Math.Max(0, value);
            Raise();
            Raise(nameof(SeekStyle));
            if (_engine.CurrentPath is { } path && Wave == null) _ = LoadWaveAsync(path);
        }
    }

    /// <summary>Muestra la onda guardada o la calcula en segundo plano con el archivo que ya está en memoria.</summary>
    private async Task LoadWaveAsync(string path)
    {
        _waveWork.Cancel();
        _waveWork = new CancellationTokenSource();
        var token = _waveWork.Token;
        Wave = null;
        if (SeekStyle != SeekStyle.Wave) return;
        var saved = await Task.Run(() => WaveStore.Load(path));
        if (token.IsCancellationRequested) return;
        if (saved != null) { Wave = saved; return; }
        if (_engine.CurrentFile is not { } file || file.Path != path) return; // En pausa tras abrir la app: al reproducir.

        void Show(float[] w) => _ui.BeginInvoke(() => { if (!token.IsCancellationRequested) Wave = w; });
        new Thread(() =>
        {
            try
            {
                using var decoder = AudioFormats.Open(file, token);
                if (Waveform.Analyze(decoder, Show, token) is not { } wave) return;
                Show(wave);
                WaveStore.Save(path, wave);
            }
            catch (Exception e) when (e is OperationCanceledException or IOException or InvalidDataException or NotSupportedException)
            {
                // Sin onda se dibuja la línea clásica; si la canción está dañada, ya avisa el reproductor.
            }
        }) { IsBackground = true, Name = "OldFi onda", Priority = ThreadPriority.BelowNormal }.Start();
    }

    // ---------- Ecualizador ----------

    public EqBand[] EqBands { get; }
    public EqPreset[] EqPresets => EqPreset.All;

    public bool EqEnabled
    {
        get => Settings.EqEnabled;
        set { Settings.EqEnabled = value; Raise(); ApplyEqualizer(); }
    }

    public EqPreset SelectedPreset
    {
        get
        {
            var now = EqBands.Select(b => b.Gain).ToArray();
            return EqPreset.All.FirstOrDefault(p => p.Gains?.SequenceEqual(now) == true) ?? EqPreset.All[^1];
        }
        set
        {
            if (value?.Gains is not { } gains) { Raise(); return; }
            for (int i = 0; i < 10; i++) EqBands[i].SetQuietly(gains[i]);
            OnBandMoved();
        }
    }

    private void OnBandMoved()
    {
        Settings.EqGains = [.. EqBands.Select(b => b.Gain)];
        if (!Settings.EqEnabled) { Settings.EqEnabled = true; Raise(nameof(EqEnabled)); }
        ApplyEqualizer();
        Raise(nameof(SelectedPreset));
    }

    private void ApplyEqualizer()
    {
        _engine.Equalizer = Settings.EqEnabled ? Settings.EqGains : null;
        RaiseSignal();
    }

    private bool IsEqualized => !Equalizer.IsFlat(_engine.Equalizer);

    // ---------- Bluetooth ----------

    public string CodecText => BluetoothCodec.AacEnabled
        ? "Orden de Windows: AAC primero; si tu dispositivo no lo admite, aptX y después SBC."
        : "AAC está desactivado: Windows usará aptX si tu dispositivo lo admite; si no, SBC.";
    public string CodecAction => BluetoothCodec.AacEnabled ? "Preferir aptX (desactivar AAC)" : "Volver a activar AAC";
    public string CodecNote { get => _codecNote; private set { if (Set(ref _codecNote, value)) Raise(nameof(HasCodecNote)); } }
    private string _codecNote = "";
    public bool HasCodecNote => CodecNote.Length > 0;

    public async Task ToggleAacAsync()
    {
        bool done = await BluetoothCodec.SetAacAsync(!BluetoothCodec.AacEnabled);
        CodecNote = done ? "Listo. Apaga y enciende el Bluetooth de Windows para que se aplique." : "No se cambió nada: hace falta el permiso de administrador.";
        Raise(nameof(CodecText));
        Raise(nameof(CodecAction));
    }

    // ---------- Tema ----------

    private ColorSeed? _seed;
    public string[] ThemeNames { get; } = ["Igual que Windows", "Claro", "Oscuro"];

    public int ThemeIndex
    {
        get => (int)Settings.Theme;
        set { Settings.Theme = (ThemeChoice)Math.Max(0, value); Raise(); ApplyTheme(); }
    }

    public bool CoverColors
    {
        get => Settings.CoverColors;
        set { Settings.CoverColors = value; Raise(); ApplyTheme(); }
    }

    private void ApplyTheme() => Theme.Apply(Settings.Theme, Settings.CoverColors ? _seed : null);

    private void RaiseSignal()
    {
        foreach (var p in new[] { nameof(SourceText), nameof(OutputText), nameof(OutputDevice), nameof(Status), nameof(StatusHint), nameof(IsPure), nameof(HasSignal) })
            Raise(p);
    }

    public bool HasSignal => _source != null;
    public string SourceText => _source is { } s ? $"{s.Name} · {s.Bits} bits · {Text.Khz(s.SampleRate)}" : "—";
    public string OutputDevice => _output?.Device ?? "—";
    public string OutputText => _output switch
    {
        null => "—",
        { Exclusive: false } => "Compartida · mezclador de Windows",
        var o => $"WASAPI exclusivo · {o.ValidBits} bits · {Text.Khz(o.SampleRate)}"
    };
    public bool IsPure => _source is { Lossless: true } && _output is { Exclusive: true, Bluetooth: false } && IsBalanced && !IsEqualized && _engine.Volume == 1;
    public string Status => (_source, _output) switch
    {
        (null, _) or (_, null) => "SIN SEÑAL",
        (_, { Bluetooth: true }) => "BLUETOOTH",
        (_, { Exclusive: false }) => "MEZCLADOR",
        _ when IsEqualized => "ECUALIZADOR",
        _ when !IsBalanced => "BALANCE ACTIVO",
        _ when _engine.Volume < 1 => "VOLUMEN PROPIO",
        ({ Lossless: false }, _) => "CON PÉRDIDA",
        _ => "BIT-PERFECT"
    };
    public string StatusHint => Status switch
    {
        "BIT-PERFECT" => "Las muestras llegan al controlador del dispositivo idénticas a las del archivo.",
        "BLUETOOTH" => "Bluetooth comprime el audio al enviarlo. OldFi-Res le entrega la mejor calidad que acepta el dispositivo.",
        "ECUALIZADOR" => "El ecualizador cambia el sonido, así que ya no es idéntico al archivo. Ponlo plano para recuperarlo.",
        "BALANCE ACTIVO" => "El balance baja un lado, así que el audio ya no es idéntico al archivo. Céntralo para recuperarlo.",
        "VOLUMEN PROPIO" => "OldFi-Res baja el volumen con cálculo de alta precisión. Al 100 % las muestras salen idénticas al archivo.",
        "MEZCLADOR" => "El audio pasa por el mezclador de Windows, que puede cambiar la frecuencia de muestreo.",
        "CON PÉRDIDA" => "El archivo original está comprimido con pérdida.",
        _ => "Reproduce una canción para ver la ruta de la señal."
    };

    // ---------- Varios ----------

    /// <summary>Ventana estrecha: se ocultan las columnas secundarias.</summary>
    public bool IsNarrow { get => _isNarrow; set { if (Set(ref _isNarrow, value)) Raise(nameof(IsRoomy)); } }
    private bool _isNarrow;
    public bool IsRoomy => !IsNarrow;

    private int _ticks;
    private void Tick()
    {
        if (!IsSeeking && HasTrack) Position = Math.Min(_engine.Position.TotalSeconds, Duration);
        if (++_ticks % 50 == 0 && IsPlaying) SavePosition();
    }

    public void SavePosition()
    {
        Settings.LastTrack = _engine.CurrentPath;
        Settings.LastPosition = _engine.Position.TotalSeconds;
        Settings.Save();
    }

    public void Dispose()
    {
        _timer.Stop();
        SavePosition();
        _browse.Cancel();
        _cache.Save();
        _engine.Dispose();
        Theme.Dispose();
        _waveWork.Cancel();
    }
}
