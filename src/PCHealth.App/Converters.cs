using System.Globalization;
using System.Windows;
using System.Windows.Data;
using System.Windows.Media;
using PCHealth.Core.Accessibility;

namespace PCHealth.App;

/// <summary>
/// Color del texto encima de una etiqueta de color (fondo = el pincel enlazado): blanco o casi negro,
/// el que se lea mejor (ver <see cref="StatusColors.TextOn"/>).
/// </summary>
public sealed class TextOnConverter : IValueConverter
{
    private static readonly SolidColorBrush White = Theme.Palette.Brush(Colors.White);
    private static readonly SolidColorBrush Dark = Theme.Palette.Brush(Theme.Palette.Hex(StatusColors.DarkText));

    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
    {
        if (value is not SolidColorBrush { Color: var c }) return White;
        return StatusColors.TextOn($"#{c.R:X2}{c.G:X2}{c.B:X2}") == StatusColors.White ? White : Dark;
    }

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}

/// <summary>true → false y al revés.</summary>
public sealed class NotConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture) => value is not true;
    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) => value is not true;
}

/// <summary>Visible solo si todos los valores son true.</summary>
public sealed class AllTrueToVisibilityConverter : IMultiValueConverter
{
    public object Convert(object[] values, Type targetType, object parameter, CultureInfo culture) =>
        values.All(v => v is true) ? Visibility.Visible : Visibility.Collapsed;

    public object[] ConvertBack(object value, Type[] targetTypes, object parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}

/// <summary>true → oculto, false → visible.</summary>
public sealed class NotVisibilityConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture) =>
        value is true ? Visibility.Collapsed : Visibility.Visible;

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) =>
        value is not Visibility.Visible;
}
