using System.ComponentModel;
using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using Microsoft.Win32;
using Windows.Media;

namespace OldFi;

public partial class MainWindow : Window
{
    private readonly MainViewModel _vm;
    private bool _overlayOpen;

    public MainWindow(string? openFolder)
    {
        _vm = new MainViewModel(openFolder);
        DataContext = _vm;
        InitializeComponent();
        Width = Math.Min(Math.Max(_vm.Settings.Width, MinWidth), SystemParameters.WorkArea.Width);
        Height = Math.Min(Math.Max(_vm.Settings.Height, MinHeight), SystemParameters.WorkArea.Height);
        _vm.Crumbs.CollectionChanged += (_, _) => Dispatcher.BeginInvoke(CrumbScroll.ScrollToRightEnd);
        SourceInitialized += (_, _) => _vm.Theme.PaintTitleBar(this);
        SourceInitialized += (_, _) =>
            _vm.MediaKeys = new MediaKeys(new WindowInteropHelper(this).Handle, b => Dispatcher.BeginInvoke(() => OnMediaKey(b)));
        Seek.SeekStarted += () => _vm.IsSeeking = true;
        Seek.SeekCompleted += seconds => { _vm.SeekTo(seconds); _vm.IsSeeking = false; };
        Loaded += async (_, _) => await _vm.StartAsync();
    }

    // ---------- Ventana adaptable ----------

    private void OnSizeChanged(object sender, SizeChangedEventArgs e) => ApplyLayout();

    /// <summary>
    /// Grande: árbol, canciones y panel. Mediana: árbol y canciones. Estrecha: solo canciones.
    /// Muy baja: minirreproductor. El panel se abre por encima cuando no cabe al lado.
    /// </summary>
    private void ApplyLayout()
    {
        double w = Root.ActualWidth, h = Root.ActualHeight;
        if (w == 0) return;
        bool mini = h < 300, wide = w >= 1120, medium = w >= 760;

        Main.Visibility = mini ? Visibility.Collapsed : Visibility.Visible;
        MainRow.Height = mini ? new GridLength(0) : new GridLength(1, GridUnitType.Star);
        BarRow.Height = mini ? new GridLength(1, GridUnitType.Star) : GridLength.Auto;

        if (wide) _overlayOpen = false;
        bool side = wide && _vm.Settings.ShowPanel;
        // Los anchos elegidos se respetan mientras quede sitio para las canciones.
        double panel = side ? Math.Clamp(_vm.Settings.PanelWidth, 300, Math.Min(620, w - 180 - ListMinimum)) : 0;
        double treeMax = Math.Min(560, w - panel - ListMinimum);
        double tree = medium ? Math.Clamp(_vm.Settings.TreeWidth, 180, treeMax) : 0;
        Limit(TreeColumn, tree, medium ? 180 : 0, medium ? treeMax : 0);
        Limit(PanelColumn, panel, side ? 300 : 0, side ? Math.Min(620, w - tree - ListMinimum) : 0);
        TreePane.Visibility = TreeSplitter.Visibility = Show(medium);
        PanelSplitter.Visibility = Show(side);
        Panel1.Visibility = Show(side || _overlayOpen);
        Grid.SetColumn(Panel1, wide ? 2 : 0);
        Grid.SetColumnSpan(Panel1, wide ? 1 : 3);
        Panel1.HorizontalAlignment = wide ? HorizontalAlignment.Stretch : HorizontalAlignment.Right;
        Panel1.Width = wide ? double.NaN : Math.Min(w, 360);

        VolumeBox.Visibility = Show(medium);
        ExtraColumn.Width = medium ? new GridLength(1, GridUnitType.Star) : GridLength.Auto;
        ShuffleButton.Visibility = RepeatButton1.Visibility = Show(w >= 520);
        PanelButton.Visibility = Show(!mini);
        FolderTitleText.FontSize = medium ? 26 : 21;
        _vm.IsNarrow = w < 620;
        Dispatcher.BeginInvoke(CrumbScroll.ScrollToRightEnd); // La carpeta actual, siempre a la vista.
    }

    private const double ListMinimum = 380;

    private static void Limit(ColumnDefinition column, double width, double min, double max)
    {
        (column.MinWidth, column.MaxWidth) = (0, double.PositiveInfinity);
        column.Width = new GridLength(width);
        (column.MaxWidth, column.MinWidth) = (Math.Max(min, max), min);
    }

    private void OnPaneResized(object sender, RoutedEventArgs e)
    {
        if (TreeColumn.ActualWidth > 0) _vm.Settings.TreeWidth = TreeColumn.ActualWidth;
        if (PanelColumn.ActualWidth > 0) _vm.Settings.PanelWidth = PanelColumn.ActualWidth;
        ApplyLayout();
    }

    private void OnResetTree(object sender, MouseButtonEventArgs e) { _vm.Settings.TreeWidth = 260; ApplyLayout(); }
    private void OnResetPanel(object sender, MouseButtonEventArgs e) { _vm.Settings.PanelWidth = 330; ApplyLayout(); }

    private static Visibility Show(bool visible) => visible ? Visibility.Visible : Visibility.Collapsed;

    private void OnTogglePanel(object sender, RoutedEventArgs e)
    {
        if (Root.ActualWidth >= 1120) _vm.Settings.ShowPanel = !_vm.Settings.ShowPanel;
        else _overlayOpen = !_overlayOpen;
        ApplyLayout();
    }

    // ---------- Carpetas ----------

    private async void OnAddFolder(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFolderDialog { Title = "Elige una carpeta de música" };
        if (dialog.ShowDialog(this) == true) await _vm.AddRootAsync(dialog.FolderName);
    }

    private async void OnTreeSelected(object sender, RoutedPropertyChangedEventArgs<object> e)
    {
        if (e.NewValue is FolderNode node) await _vm.SelectFromTreeAsync(node);
    }

    private async void OnCrumb(object sender, RoutedEventArgs e) =>
        await _vm.OpenFolderAsync(((Crumb)((FrameworkElement)sender).DataContext).Path);

    private async void OnGoUp(object sender, RoutedEventArgs e) => await _vm.GoUpAsync();
    private async void OnRefresh(object sender, RoutedEventArgs e) => await _vm.RefreshAsync();

    private async void OnListDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton == MouseButton.Left && RowFrom(e.OriginalSource) is { } item) await OpenAsync(item);
    }

    private object? RowFrom(object source)
    {
        // Un doble clic sobre el botón «reproducir» de la carpeta no debe abrirla además.
        for (var o = source as DependencyObject; o != null; o = System.Windows.Media.VisualTreeHelper.GetParent(o))
        {
            if (o is Button) return null;
            if (o is ListBoxItem row) return List.ItemContainerGenerator.ItemFromContainer(row);
        }
        return null;
    }

    private async Task OpenAsync(object item)
    {
        if (item is FolderRow f) await _vm.OpenFolderAsync(f.Path);
        else if (item is TrackRow t) _vm.PlayTrack(t);
    }

    private async void OnListKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter || e.OriginalSource is Button || List.SelectedItem is not { } item) return;
        e.Handled = true;
        await OpenAsync(item);
    }

    private async void OnPlayFolderRow(object sender, RoutedEventArgs e) =>
        await _vm.PlayFolderAsync(((FolderRow)((FrameworkElement)sender).DataContext).Path, false);

    private async void OnPlayAll(object sender, RoutedEventArgs e) => await _vm.PlayFolderAsync(null, false);
    private async void OnShuffleAll(object sender, RoutedEventArgs e) => await _vm.PlayFolderAsync(null, true);

    // ---------- Menú contextual ----------

    private void OnListMenu(object sender, ContextMenuEventArgs e)
    {
        if (List.SelectedItem == null) { e.Handled = true; return; }
        bool root = List.SelectedItem is FolderRow { IsRoot: true };
        var menu = (ContextMenu)FindResource(root ? "RootMenu" : "TrackMenu");
        if (List.ContextMenu == menu) return;
        e.Handled = true;
        List.ContextMenu = menu;
        menu.PlacementTarget = List;
        menu.IsOpen = true;
    }

    private async void OnMenuPlay(object sender, RoutedEventArgs e)
    {
        if (List.SelectedItem is FolderRow f) await _vm.PlayFolderAsync(f.Path, false);
        else if (List.SelectedItem is TrackRow t) _vm.PlayTrack(t);
    }

    private async void OnMenuNext(object sender, RoutedEventArgs e)
    {
        if (List.SelectedItem is { } item) await _vm.EnqueueAsync(item, next: true);
    }

    private async void OnMenuAppend(object sender, RoutedEventArgs e)
    {
        if (List.SelectedItem is { } item) await _vm.EnqueueAsync(item, next: false);
    }

    private void OnMenuReveal(object sender, RoutedEventArgs e)
    {
        string? path = List.SelectedItem switch { FolderRow f => f.Path, TrackRow t => t.Path, _ => null };
        if (path != null) Process.Start("explorer.exe", $"/select,\"{path}\"");
    }

    private async void OnMenuRemoveRoot(object sender, RoutedEventArgs e)
    {
        if (List.SelectedItem is FolderRow { IsRoot: true } f) await _vm.RemoveRootAsync(f.Path);
    }

    // ---------- Reproducción ----------

    private void OnTogglePlay(object sender, RoutedEventArgs e) => _vm.TogglePlay();
    private void OnNext(object sender, RoutedEventArgs e) => _vm.Advance();
    private void OnPrevious(object sender, RoutedEventArgs e) => _vm.Previous();
    private void OnRepeat(object sender, RoutedEventArgs e) => _vm.CycleRepeat();
    private void OnCenterBalance(object sender, RoutedEventArgs e) => _vm.Balance = 0;
    private void OnFlattenBand(object sender, MouseButtonEventArgs e) =>
        ((EqBand)((FrameworkElement)sender).DataContext).Gain = 0;
    private async void OnToggleAac(object sender, RoutedEventArgs e) => await _vm.ToggleAacAsync();
    private void OnDevicesOpened(object? sender, EventArgs e) => _ = _vm.RefreshDevicesAsync();

    private void OnQueueItem(object sender, RoutedEventArgs e) =>
        _vm.PlayFromQueue((TrackRow)((FrameworkElement)sender).DataContext);

    private void OnMute(object sender, RoutedEventArgs e) => _vm.ToggleMute();

    private void OnVolumeWheel(object sender, MouseWheelEventArgs e)
    {
        _vm.Volume += e.Delta > 0 ? 2 : -2;
        e.Handled = true;
    }

    private void OnMediaKey(SystemMediaTransportControlsButton button)
    {
        switch (button)
        {
            case SystemMediaTransportControlsButton.Play when !_vm.IsPlaying:
            case SystemMediaTransportControlsButton.Pause when _vm.IsPlaying: _vm.TogglePlay(); break;
            case SystemMediaTransportControlsButton.Next: _vm.Advance(); break;
            case SystemMediaTransportControlsButton.Previous: _vm.Previous(); break;
        }
    }

    private async void OnKeyDown(object sender, KeyEventArgs e)
    {
        bool ctrl = Keyboard.Modifiers == ModifierKeys.Control, shift = Keyboard.Modifiers == ModifierKeys.Shift;
        bool plain = Keyboard.Modifiers == ModifierKeys.None, typing = Keyboard.FocusedElement is TextBox;
        Action? action = e.Key switch
        {
            Key.F when ctrl => () => { SearchBox.Focus(); SearchBox.SelectAll(); },
            Key.Right when ctrl && !typing => () => _vm.Advance(),
            Key.Left when ctrl && !typing => _vm.Previous,
            Key.Up when ctrl && !typing => () => _vm.Volume += 5,
            Key.Down when ctrl && !typing => () => _vm.Volume -= 5,
            Key.Right when shift && !typing => () => _vm.SeekTo(_vm.Position + 10),
            Key.Left when shift && !typing => () => _vm.SeekTo(_vm.Position - 10),
            Key.Space when plain && !typing && Keyboard.FocusedElement is not (System.Windows.Controls.Primitives.ButtonBase or ComboBox) => _vm.TogglePlay,
            Key.Escape when typing && _vm.Search.Length > 0 => () => _vm.Search = "",
            Key.Escape when _overlayOpen => () => { _overlayOpen = false; ApplyLayout(); },
            _ => null
        };
        if (action != null) { e.Handled = true; action(); }
        else if (e.Key == Key.F5) { e.Handled = true; await _vm.RefreshAsync(); }
        else if (e.Key == Key.Back && !typing) { e.Handled = true; await _vm.GoUpAsync(); }
    }

    private void OnClosing(object? sender, CancelEventArgs e)
    {
        var size = WindowState == WindowState.Normal ? new Size(Width, Height) : RestoreBounds.Size;
        (_vm.Settings.Width, _vm.Settings.Height) = (size.Width, size.Height);
        _vm.Dispose();
    }
}
