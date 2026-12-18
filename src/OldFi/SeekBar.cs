using System.Windows;
using System.Windows.Automation.Peers;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;

namespace OldFi;

public enum SeekStyle { Wave, Snake, Classic }

/// <summary>Barra de posición con tres aspectos: onda de la canción, serpiente en movimiento o línea clásica.</summary>
public sealed class SeekBar : RangeBase
{
    private const double Pad = 7;
    private const double UnplayedOpacity = 0.38;

    public static readonly DependencyProperty PeaksProperty = Register<float[]?>(nameof(Peaks), null, (b, _) => b._shape = null);
    public static readonly DependencyProperty BarStyleProperty = Register(nameof(BarStyle), SeekStyle.Wave, (b, _) => { b.InvalidateMeasure(); b.UpdateAnimation(); });
    public static readonly DependencyProperty IsPlayingProperty = Register(nameof(IsPlaying), false, (b, _) => b.UpdateAnimation());
    public static readonly DependencyProperty FillProperty = Register<Brush?>(nameof(Fill), null);
    public static readonly DependencyProperty RailProperty = Register<Brush?>(nameof(Rail), null);
    public static readonly DependencyProperty KnobProperty = Register<Brush?>(nameof(Knob), null);

    private Geometry? _shape;
    private Size _shapeSize;
    private bool _animating, _dragging;
    private double _amplitude, _phase;
    private TimeSpan _lastFrame;

    public float[]? Peaks { get => (float[]?)GetValue(PeaksProperty); set => SetValue(PeaksProperty, value); }
    public SeekStyle BarStyle { get => (SeekStyle)GetValue(BarStyleProperty); set => SetValue(BarStyleProperty, value); }
    public bool IsPlaying { get => (bool)GetValue(IsPlayingProperty); set => SetValue(IsPlayingProperty, value); }
    public Brush? Fill { get => (Brush?)GetValue(FillProperty); set => SetValue(FillProperty, value); }
    public Brush? Rail { get => (Brush?)GetValue(RailProperty); set => SetValue(RailProperty, value); }
    public Brush? Knob { get => (Brush?)GetValue(KnobProperty); set => SetValue(KnobProperty, value); }

    public event Action? SeekStarted;
    public event Action<double>? SeekCompleted;

    public SeekBar()
    {
        Focusable = false;
        Cursor = Cursors.Hand;
        IsVisibleChanged += (_, _) => UpdateAnimation();
        Unloaded += (_, _) => StopAnimation();
    }

    private static DependencyProperty Register<T>(string name, T value, Action<SeekBar, T>? changed = null) =>
        DependencyProperty.Register(name, typeof(T), typeof(SeekBar), new FrameworkPropertyMetadata(value,
            FrameworkPropertyMetadataOptions.AffectsRender, (d, e) => changed?.Invoke((SeekBar)d, (T)e.NewValue)));

    protected override AutomationPeer OnCreateAutomationPeer() => new RangeBaseAutomationPeer(this);

    protected override Size MeasureOverride(Size available) =>
        new(double.IsInfinity(available.Width) ? 200 : available.Width, BarStyle switch { SeekStyle.Wave => 40, SeekStyle.Snake => 26, _ => 20 });

    protected override Size ArrangeOverride(Size size) => size;

    protected override void OnValueChanged(double oldValue, double newValue)
    {
        base.OnValueChanged(oldValue, newValue);
        InvalidateVisual();
    }

    protected override void OnMaximumChanged(double oldValue, double newValue)
    {
        base.OnMaximumChanged(oldValue, newValue);
        InvalidateVisual();
    }

    // ---------- Ratón ----------

    private void MoveTo(MouseEventArgs e)
    {
        double part = (e.GetPosition(this).X - Pad) / Math.Max(1, ActualWidth - 2 * Pad);
        SetCurrentValue(ValueProperty, Math.Clamp(part, 0, 1) * Maximum);
    }

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        if (!CaptureMouse()) return;
        _dragging = true;
        SeekStarted?.Invoke();
        MoveTo(e);
        e.Handled = true;
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        if (_dragging) MoveTo(e);
    }

    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
    {
        if (!_dragging) return;
        MoveTo(e);
        ReleaseMouseCapture(); // Termina en OnLostMouseCapture.
        e.Handled = true;
    }

    protected override void OnLostMouseCapture(MouseEventArgs e)
    {
        if (!_dragging) return;
        _dragging = false;
        SeekCompleted?.Invoke(Value);
    }

    // ---------- Animación de la serpiente ----------

    private void UpdateAnimation()
    {
        bool wanted = BarStyle == SeekStyle.Snake && IsVisible && (IsPlaying || _amplitude > 0);
        if (wanted && !_animating)
        {
            _lastFrame = TimeSpan.Zero;
            CompositionTarget.Rendering += OnFrame;
            _animating = true;
        }
        else if (!wanted) StopAnimation();
    }

    private void StopAnimation()
    {
        if (_animating) CompositionTarget.Rendering -= OnFrame;
        _animating = false;
    }

    private void OnFrame(object? sender, EventArgs e)
    {
        var now = ((RenderingEventArgs)e).RenderingTime;
        if (_lastFrame == TimeSpan.Zero) { _lastFrame = now; return; }
        double seconds = (now - _lastFrame).TotalSeconds;
        if (seconds < 0.03) return;
        _lastFrame = now;
        double target = IsPlaying ? 1 : 0;
        _amplitude += (target - _amplitude) * Math.Min(1, seconds * 6);
        if (!IsPlaying && _amplitude < 0.02) _amplitude = 0;
        // Respeta el ajuste de Windows que desactiva las animaciones.
        if (SystemParameters.ClientAreaAnimation) _phase = (_phase + seconds * 3.2) % (2 * Math.PI);
        InvalidateVisual();
        if (_amplitude == 0) UpdateAnimation();
    }

    // ---------- Dibujo ----------

    protected override void OnRender(DrawingContext dc)
    {
        double w = ActualWidth, h = ActualHeight;
        dc.DrawRectangle(Brushes.Transparent, null, new Rect(0, 0, w, h)); // Toda la altura responde al ratón.
        if (w < 3 * Pad) return;
        double part = Maximum > 0 ? Math.Clamp(Value / Maximum, 0, 1) : 0;
        double x = Pad + part * (w - 2 * Pad), middle = h / 2;

        switch (BarStyle)
        {
            case SeekStyle.Wave when Peaks != null: DrawWave(dc, x, w, h); break;
            case SeekStyle.Snake: DrawSnake(dc, x, w, middle); break;
            default: DrawLine(dc, x, w, middle); break;
        }
    }

    private void DrawWave(DrawingContext dc, double x, double w, double h)
    {
        var size = new Size(w, h);
        if (_shape == null || _shapeSize != size) (_shape, _shapeSize) = (BuildWave(Peaks!, w, h), size);

        dc.PushClip(new RectangleGeometry(new Rect(x, 0, w - x, h)));
        dc.PushOpacity(UnplayedOpacity);
        dc.DrawGeometry(Rail, null, _shape);
        dc.Pop();
        dc.Pop();

        dc.PushClip(new RectangleGeometry(new Rect(0, 0, x, h)));
        dc.DrawGeometry(Fill, null, _shape);
        dc.Pop();
        dc.DrawRoundedRectangle(Knob, null, new Rect(x - 1, 2, 2, h - 4), 1, 1);
    }

    private static StreamGeometry BuildWave(float[] peaks, double w, double h)
    {
        const double pitch = 4, thickness = 2.5;
        int bars = Math.Max(1, (int)((w - 2 * Pad) / pitch));
        var g = new StreamGeometry();
        using (var c = g.Open())
        {
            for (int i = 0; i < bars; i++)
            {
                int from = i * peaks.Length / bars, to = Math.Max(from + 1, (i + 1) * peaks.Length / bars);
                float level = 0;
                for (int k = from; k < to; k++) level = Math.Max(level, peaks[k]);
                // Realza las diferencias: la música actual suena casi siempre cerca del máximo.
                double bar = Math.Max(2.5, Math.Pow(level, 1.6) * (h - 6)), left = Pad + i * pitch, top = (h - bar) / 2, r = thickness / 2;
                var arc = new Size(r, r);
                c.BeginFigure(new Point(left, top + r), true, true);
                c.ArcTo(new Point(left + thickness, top + r), arc, 0, false, SweepDirection.Clockwise, false, false);
                c.LineTo(new Point(left + thickness, top + bar - r), false, false);
                c.ArcTo(new Point(left, top + bar - r), arc, 0, false, SweepDirection.Clockwise, false, false);
            }
        }
        g.Freeze();
        return g;
    }

    private void DrawSnake(DrawingContext dc, double x, double w, double middle)
    {
        DrawRest(dc, x, w, middle);
        var body = new StreamGeometry();
        using (var c = body.Open())
        {
            bool first = true;
            for (double p = Pad; ; p += 2)
            {
                p = Math.Min(p, x);
                // Se aplana junto a la cabeza y en la cola para unirse al punto con suavidad.
                double calm = Math.Min(1, Math.Min(x - p, p - Pad) / 14);
                var point = new Point(p, middle + Math.Sin(p * 2 * Math.PI / 30 - _phase) * 5 * _amplitude * calm);
                if (first) c.BeginFigure(point, false, false); else c.LineTo(point, true, true);
                first = false;
                if (p >= x) break;
            }
        }
        body.Freeze();
        dc.DrawGeometry(null, new Pen(Fill, 3.5) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round, LineJoin = PenLineJoin.Round }, body);
        dc.DrawEllipse(Fill, null, new Point(x, middle), 6.5, 6.5);
    }

    private void DrawLine(DrawingContext dc, double x, double w, double middle)
    {
        DrawRest(dc, x, w, middle);
        dc.DrawRoundedRectangle(Fill, null, new Rect(Pad, middle - 2, Math.Max(0, x - Pad), 4), 2, 2);
        dc.DrawEllipse(Knob, null, new Point(x, middle), 6.5, 6.5);
    }

    private void DrawRest(DrawingContext dc, double x, double w, double middle)
    {
        dc.PushOpacity(UnplayedOpacity);
        dc.DrawRoundedRectangle(Rail, null, new Rect(x, middle - 2, Math.Max(0, w - Pad - x), 4), 2, 2);
        dc.Pop();
    }
}
