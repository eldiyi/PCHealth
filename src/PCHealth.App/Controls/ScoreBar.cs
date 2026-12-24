using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace PCHealth.App.Controls;

/// <summary>
/// Barra fina de la puntuación: un carril con los extremos redondeados que se llena hasta el valor.
/// Al cambiar el valor la barra avanza una vez; sin animaciones en Windows, salta directamente.
/// </summary>
public sealed class ScoreBar : FrameworkElement
{
    public static readonly DependencyProperty ValueProperty = DependencyProperty.Register(
        nameof(Value), typeof(double), typeof(ScoreBar),
        new PropertyMetadata(0.0, (d, e) => ((ScoreBar)d).AnimateTo((double)e.NewValue)));

    /// <summary>De 0 a 100.</summary>
    public double Value
    {
        get => (double)GetValue(ValueProperty);
        set => SetValue(ValueProperty, value);
    }

    public static readonly DependencyProperty FillProperty = DependencyProperty.Register(
        nameof(Fill), typeof(Brush), typeof(ScoreBar),
        new FrameworkPropertyMetadata(Brushes.Gray, FrameworkPropertyMetadataOptions.AffectsRender));

    public Brush Fill
    {
        get => (Brush)GetValue(FillProperty);
        set => SetValue(FillProperty, value);
    }

    public static readonly DependencyProperty TrackProperty = DependencyProperty.Register(
        nameof(Track), typeof(Brush), typeof(ScoreBar),
        new FrameworkPropertyMetadata(Brushes.LightGray, FrameworkPropertyMetadataOptions.AffectsRender));

    public Brush Track
    {
        get => (Brush)GetValue(TrackProperty);
        set => SetValue(TrackProperty, value);
    }

    public static readonly DependencyProperty ThicknessProperty = DependencyProperty.Register(
        nameof(Thickness), typeof(double), typeof(ScoreBar),
        new FrameworkPropertyMetadata(6.0, FrameworkPropertyMetadataOptions.AffectsMeasure | FrameworkPropertyMetadataOptions.AffectsRender));

    public double Thickness
    {
        get => (double)GetValue(ThicknessProperty);
        set => SetValue(ThicknessProperty, value);
    }

    /// <summary>Lo que se dibuja ahora mismo (sigue a <see cref="Value"/> con la animación).</summary>
    private static readonly DependencyProperty ShownProperty = DependencyProperty.Register(
        "Shown", typeof(double), typeof(ScoreBar),
        new FrameworkPropertyMetadata(0.0, FrameworkPropertyMetadataOptions.AffectsRender));

    private void AnimateTo(double value)
    {
        value = Math.Clamp(value, 0, 100);
        if (!SystemParameters.ClientAreaAnimation || !App.Light.Animations)
        {
            BeginAnimation(ShownProperty, null);
            SetValue(ShownProperty, value);
            return;
        }
        BeginAnimation(ShownProperty, new DoubleAnimation(value, TimeSpan.FromMilliseconds(700))
        {
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut },
        });
    }

    protected override Size MeasureOverride(Size available) => new(0, Thickness);

    protected override void OnRender(DrawingContext dc)
    {
        var w = ActualWidth;
        var h = Thickness;
        if (w <= h) return;
        var y = (ActualHeight - h) / 2;
        dc.DrawRoundedRectangle(Track, null, new Rect(0, y, w, h), h / 2, h / 2);
        var shown = (double)GetValue(ShownProperty);
        if (shown > 0.5) dc.DrawRoundedRectangle(Fill, null, new Rect(0, y, Math.Max(h, w * shown / 100), h), h / 2, h / 2);
    }
}
