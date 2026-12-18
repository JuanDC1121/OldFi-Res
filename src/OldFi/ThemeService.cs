using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Microsoft.Win32;
using OldFi.Core.Theming;

namespace OldFi;

public enum ThemeChoice { Windows, Light, Dark }

/// <summary>Aplica los colores de la interfaz según el tema elegido y la carátula.</summary>
public sealed class ThemeService : IDisposable
{
    private static readonly string[] AccentKeys =
    [
        "CheckBoxCheckBackgroundFillChecked", "CheckBoxCheckBackgroundFillCheckedPointerOver", "CheckBoxCheckBackgroundFillCheckedPressed",
        "CheckBoxCheckBackgroundStrokeChecked", "CheckBoxCheckBackgroundStrokeCheckedPointerOver", "CheckBoxCheckBackgroundStrokeCheckedPressed",
        "ComboBoxBorderBrushFocused", "ComboBoxItemPillFillBrush", "TextControlFocusedBorderBrush", "TextControlSelectionHighlightColor",
        "TreeViewItemSelectionIndicatorForeground"
    ];

    private readonly Application _app = Application.Current;
    private ThemeChoice _choice;
    private ColorSeed? _seed;

    public ThemeService() => SystemEvents.UserPreferenceChanged += OnWindowsChanged;

    private void OnWindowsChanged(object sender, UserPreferenceChangedEventArgs e)
    {
        if (e.Category == UserPreferenceCategory.General)
            _app.Dispatcher.BeginInvoke(() => { if (_choice == ThemeChoice.Windows) Apply(_choice, _seed); });
    }

    private static bool WindowsIsDark() =>
        Registry.GetValue(@"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize", "AppsUseLightTheme", 1) is 0;

    public void Apply(ThemeChoice choice, ColorSeed? seed)
    {
        (_choice, _seed) = (choice, seed);
        bool dark = choice == ThemeChoice.Dark || (choice == ThemeChoice.Windows && WindowsIsDark());
        var mode = dark ? ThemeMode.Dark : ThemeMode.Light;
        if (_app.ThemeMode != mode) _app.ThemeMode = mode;

        var colors = Palette.Build(dark, seed);
        foreach (var (key, c) in colors) SetBrush(key, c);
        foreach (var key in AccentKeys) SetBrush(key, colors["Accent"]);
        SetBrush("TextOnAccentFillColorPrimaryBrush", colors["OnAccent"]);
        foreach (Window w in _app.Windows) PaintTitleBar(w);
    }

    private void SetBrush(string key, Rgb c)
    {
        var brush = new SolidColorBrush(Color.FromRgb(c.R, c.G, c.B));
        brush.Freeze();
        _app.Resources[key] = brush;
    }

    /// <summary>La barra de título, del mismo color que la ventana (Windows 11).</summary>
    public void PaintTitleBar(Window window)
    {
        var handle = new WindowInteropHelper(window).Handle;
        if (handle == IntPtr.Zero) return;
        Set(35, "Bg");
        Set(36, "Text1");

        void Set(int attribute, string key)
        {
            var c = ((SolidColorBrush)_app.Resources[key]).Color;
            int value = c.R | (c.G << 8) | (c.B << 16);
            DwmSetWindowAttribute(handle, attribute, ref value, sizeof(int));
        }
    }

    /// <summary>Color principal de una carátula. Se puede llamar en segundo plano si la imagen está congelada.</summary>
    public static ColorSeed? SeedFrom(BitmapSource? image)
    {
        if (image == null) return null;
        double scale = 64.0 / Math.Max(image.PixelWidth, image.PixelHeight);
        BitmapSource small = scale < 1 ? new TransformedBitmap(image, new ScaleTransform(scale, scale)) : image;
        small = new FormatConvertedBitmap(small, PixelFormats.Bgra32, null, 0);
        var pixels = new byte[small.PixelWidth * small.PixelHeight * 4];
        small.CopyPixels(pixels, small.PixelWidth * 4, 0);
        return Palette.FromImage(pixels);
    }

    public void Dispose() => SystemEvents.UserPreferenceChanged -= OnWindowsChanged;

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr window, int attribute, ref int value, int size);
}
