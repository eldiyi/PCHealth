using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using Microsoft.Win32;
using PCHealth.Core.Accessibility;

namespace PCHealth.App.Theme;

/// <summary><see cref="ContrastPreview"/> enseña los colores de contraste alto sin ponerlo en Windows (solo --tema contraste).</summary>
public enum AppTheme { System, Light, Dark, ContrastPreview }

/// <summary>
/// Tema claro u oscuro. Por defecto sigue al de Windows y cambia en vivo cuando el usuario lo cambia.
/// Los colores propios van en Theme/Light.xaml y Theme/Dark.xaml (mismas claves, DynamicResource);
/// los controles estándar los pinta el tema Fluent de WPF. Con un tema de contraste alto de Windows se usan
/// sus colores en su lugar (ver <see cref="HighContrastPalette"/>), elija lo que elija el usuario en Ajustes.
/// </summary>
public static class ThemeManager
{
    private static AppTheme _requested = AppTheme.System;
    private static ResourceDictionary? _current;

    public static bool IsDark { get; private set; }

    /// <summary>¿Se están usando los colores de contraste alto?</summary>
    public static bool IsHighContrast { get; private set; }

    public static event EventHandler? Changed;

    public static void Initialize(AppTheme theme)
    {
        _requested = theme;
        SystemEvents.UserPreferenceChanged += (_, e) =>
        {
            // El contraste alto se sigue siempre; el claro u oscuro de Windows, solo si no se ha elegido otro.
            if (e.Category is UserPreferenceCategory.General or UserPreferenceCategory.Color or UserPreferenceCategory.Accessibility)
                Application.Current.Dispatcher.BeginInvoke(Apply);
        };
        Apply();
    }

    /// <summary>Cambia el tema con la app abierta (desde Ajustes).</summary>
    public static void Set(AppTheme theme)
    {
        _requested = theme;
        Apply();
    }

    /// <summary>«claro», «oscuro» o cualquier otra cosa (el de Windows), como en --tema y ajustes.json.</summary>
    public static AppTheme Parse(string? name) => name?.ToLowerInvariant() switch
    {
        "claro" or "light" => AppTheme.Light,
        "oscuro" or "dark" => AppTheme.Dark,
        "contraste" => AppTheme.ContrastPreview,
        _ => AppTheme.System,
    };

    /// <summary>¿Usa Windows el modo oscuro para las aplicaciones?</summary>
    public static bool SystemPrefersDark()
    {
        using var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
        return key?.GetValue("AppsUseLightTheme") is int light && light == 0;
    }

    private static void Apply()
    {
        var contrast = SystemParameters.HighContrast || _requested == AppTheme.ContrastPreview;
        var dark = contrast ? Luminance(Role(ContrastRole.Window)) < 0.5 : _requested switch
        {
            AppTheme.Dark => true,
            AppTheme.Light => false,
            _ => SystemPrefersDark(),
        };
        // Con contraste alto se rehace siempre: el usuario puede haber cambiado sus colores.
        if (_current is not null && dark == IsDark && !contrast && !IsHighContrast) return;
        IsDark = dark;
        IsHighContrast = contrast;

        var app = Application.Current;
#pragma warning disable WPF0001 // ThemeMode (Fluent) sigue marcado como experimental
        app.ThemeMode = dark ? ThemeMode.Dark : ThemeMode.Light;
#pragma warning restore WPF0001

        // Nuestros colores van al final para ganar a los del tema Fluent con las mismas claves.
        var dict = contrast
            ? HighContrastDictionary()
            : new ResourceDictionary { Source = new Uri($"pack://application:,,,/Theme/{(dark ? "Dark" : "Light")}.xaml") };
        if (_current is not null) app.Resources.MergedDictionaries.Remove(_current);
        app.Resources.MergedDictionaries.Add(dict);
        _current = dict;

        foreach (Window w in app.Windows) ApplyFrame(w);
        Changed?.Invoke(null, EventArgs.Empty);
    }

    private static ResourceDictionary HighContrastDictionary()
    {
        var dict = new ResourceDictionary();
        foreach (var (key, role) in HighContrastPalette.Roles)
        {
            var brush = new SolidColorBrush(Role(role));
            brush.Freeze();
            dict[key] = brush;
        }
        return dict;
    }

    /// <summary>Color de Windows para ese papel; en la vista previa, los del tema «Acuático».</summary>
    private static Color Role(ContrastRole role)
    {
        if (!SystemParameters.HighContrast)
            return (Color)ColorConverter.ConvertFromString(HighContrastPalette.Aquatic[role]);
        return role switch
        {
            ContrastRole.Window => SystemColors.WindowColor,
            ContrastRole.WindowText => SystemColors.WindowTextColor,
            ContrastRole.GrayText => SystemColors.GrayTextColor,
            ContrastRole.HotTrack => SystemColors.HotTrackColor,
            ContrastRole.Highlight => SystemColors.HighlightColor,
            ContrastRole.HighlightText => SystemColors.HighlightTextColor,
            _ => Colors.Transparent,
        };
    }

    private static double Luminance(Color c) =>
        ColorContrast.Luminance(new ColorContrast.Rgb(c.R, c.G, c.B));

    /// <summary>Barra de título oscura o clara y fondo Mica (Windows 11; en Windows 10 no hace nada).</summary>
    public static void ApplyFrame(Window window)
    {
        var hwnd = new WindowInteropHelper(window).Handle;
        if (hwnd == IntPtr.Zero)
        {
            window.SourceInitialized -= OnSourceInitialized;
            window.SourceInitialized += OnSourceInitialized;
            return;
        }
        var dark = IsDark ? 1 : 0;
        DwmSetWindowAttribute(hwnd, DwmwaUseImmersiveDarkMode, ref dark, sizeof(int));
        var backdrop = DwmsbtMainWindow;
        DwmSetWindowAttribute(hwnd, DwmwaSystemBackdropType, ref backdrop, sizeof(int));
    }

    private static void OnSourceInitialized(object? sender, EventArgs e)
    {
        if (sender is Window w) ApplyFrame(w);
    }

    private const int DwmwaUseImmersiveDarkMode = 20, DwmwaSystemBackdropType = 38, DwmsbtMainWindow = 2;

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);
}
