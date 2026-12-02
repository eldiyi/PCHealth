using System.Windows;
using System.Windows.Media;

namespace PCHealth.App.Controls;

/// <summary>
/// Gráfica de línea de los últimos minutos: el valor más reciente a la derecha, con relleno
/// suave debajo y líneas guía al 25, 50 y 75 % de la escala.
/// </summary>
public sealed class LiveChart : FrameworkElement
{
    public static readonly DependencyProperty ValuesProperty = DependencyProperty.Register(
        nameof(Values), typeof(IReadOnlyList<double>), typeof(LiveChart), new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty MaximumProperty = DependencyProperty.Register(
        nameof(Maximum), typeof(double), typeof(LiveChart), new FrameworkPropertyMetadata(100d, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty CapacityProperty = DependencyProperty.Register(
        nameof(Capacity), typeof(int), typeof(LiveChart), new FrameworkPropertyMetadata(300, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty StrokeProperty = DependencyProperty.Register(
        nameof(Stroke), typeof(Brush), typeof(LiveChart), new FrameworkPropertyMetadata(Brushes.SteelBlue, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty GridBrushProperty = DependencyProperty.Register(
        nameof(GridBrush), typeof(Brush), typeof(LiveChart), new FrameworkPropertyMetadata(Brushes.LightGray, FrameworkPropertyMetadataOptions.AffectsRender));

    /// <summary>Muestras, de la más antigua a la más reciente.</summary>
    public IReadOnlyList<double>? Values { get => (IReadOnlyList<double>?)GetValue(ValuesProperty); set => SetValue(ValuesProperty, value); }
    public double Maximum { get => (double)GetValue(MaximumProperty); set => SetValue(MaximumProperty, value); }
    /// <summary>Cuántas muestras caben a lo ancho (300 = 5 minutos a una por segundo).</summary>
    public int Capacity { get => (int)GetValue(CapacityProperty); set => SetValue(CapacityProperty, value); }
    public Brush Stroke { get => (Brush)GetValue(StrokeProperty); set => SetValue(StrokeProperty, value); }
    public Brush GridBrush { get => (Brush)GetValue(GridBrushProperty); set => SetValue(GridBrushProperty, value); }

    protected override void OnRender(DrawingContext dc)
    {
        double w = ActualWidth, h = ActualHeight;
        if (w < 2 || h < 2) return;
        dc.DrawRectangle(Brushes.Transparent, null, new Rect(RenderSize));

        var grid = new Pen(GridBrush, 1) { DashStyle = DashStyles.Dot };
        foreach (var f in new[] { 0.25, 0.5, 0.75 })
        {
            var y = Math.Round(h * f) + 0.5;
            dc.DrawLine(grid, new Point(0, y), new Point(w, y));
        }

        var values = Values;
        if (values is null || values.Count < 2 || Maximum <= 0) return;
        var count = Math.Min(values.Count, Capacity);
        var step = w / Math.Max(1, Capacity - 1);
        var x0 = w - (count - 1) * step;
        double Y(double v) => h - Math.Clamp(v / Maximum, 0, 1) * (h - 2) - 1;

        var line = new StreamGeometry();
        var area = new StreamGeometry();
        using (var l = line.Open())
        using (var a = area.Open())
        {
            var first = new Point(x0, Y(values[^count]));
            l.BeginFigure(first, false, false);
            a.BeginFigure(new Point(x0, h), true, true);
            a.LineTo(first, false, false);
            for (var i = 1; i < count; i++)
            {
                var p = new Point(x0 + i * step, Y(values[values.Count - count + i]));
                l.LineTo(p, true, true);
                a.LineTo(p, false, false);
            }
            a.LineTo(new Point(w, h), false, false);
        }
        line.Freeze();
        area.Freeze();

        if (Stroke is SolidColorBrush solid)
        {
            var c = solid.Color;
            var fill = new LinearGradientBrush(Color.FromArgb(0x55, c.R, c.G, c.B), Color.FromArgb(0x05, c.R, c.G, c.B), 90);
            fill.Freeze();
            dc.DrawGeometry(fill, null, area);
        }
        dc.DrawGeometry(null, new Pen(Stroke, 1.6) { LineJoin = PenLineJoin.Round }, line);
    }
}
