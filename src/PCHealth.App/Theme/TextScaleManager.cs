using System.Windows;
using System.Windows.Media;
using Microsoft.Win32;
using PCHealth.Core.Accessibility;

namespace PCHealth.App.Theme;

/// <summary>
/// Agranda todas las ventanas (texto, botones e iconos a la vez, para que nada se descuadre) según
/// Ajustes › Tamaño del texto o, por defecto, según «Tamaño del texto» de Windows, que WPF no aplica solo.
/// </summary>
public static class TextScaleManager
{
    private static string? _setting;

    public static double Scale { get; private set; } = 1;

    public static void Initialize(string? setting)
    {
        _setting = setting;
        EventManager.RegisterClassHandler(typeof(Window), FrameworkElement.LoadedEvent,
            new RoutedEventHandler((sender, _) => ApplyTo((Window)sender)));
        SystemEvents.UserPreferenceChanged += (_, e) =>
        {
            if (_setting is null && e.Category is UserPreferenceCategory.Accessibility or UserPreferenceCategory.General or UserPreferenceCategory.Window)
                Application.Current.Dispatcher.BeginInvoke(Recompute);
        };
        Recompute();
    }

    /// <summary>Desde Ajustes: "100", "115", "130" o <c>null</c> (como Windows).</summary>
    public static void Set(string? setting)
    {
        _setting = setting;
        Recompute();
    }

    private static void Recompute()
    {
        var scale = TextScale.Resolve(_setting, _setting is null ? TextScale.ReadWindowsPercent() : null);
        if (scale == Scale) return;
        Scale = scale;
        foreach (Window w in Application.Current.Windows) ApplyTo(w);
    }

    private static void ApplyTo(Window window)
    {
        if (window.Content is not FrameworkElement root) return;
        root.LayoutTransform = Scale == 1 ? Transform.Identity : new ScaleTransform(Scale, Scale);
    }
}
