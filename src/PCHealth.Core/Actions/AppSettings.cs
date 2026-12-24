using System.Text.Json;

namespace PCHealth.Core.Actions;

/// <summary>
/// Ajustes del usuario en <c>%LOCALAPPDATA%\PCHealth\ajustes.json</c> (o la ruta de <c>PCHEALTH_SETTINGS</c>).
/// </summary>
public sealed record AppSettings
{
    /// <summary>
    /// Modo de acciones: PCHealth puede borrar, limpiar, desactivar programas del inicio y abrir desinstaladores.
    /// Desactivado por defecto: sin él, PCHealth solo mira.
    /// </summary>
    public bool ActionsEnabled { get; init; }

    /// <summary>Ya se ha cerrado la bienvenida del primer arranque («Entendido» en Resumen).</summary>
    public bool WelcomeSeen { get; init; }

    /// <summary>Comprobar en GitHub si hay una versión nueva al abrir la app.</summary>
    public bool CheckForUpdates { get; init; } = true;

    /// <summary>Al cerrar la ventana, PCHealth sigue en la bandeja (para salir: «Salir» en el menú del icono).</summary>
    public bool KeepInTray { get; init; }

    /// <summary>Notificación de Windows cuando el historial ve que algo empeora.</summary>
    public bool TrayNotifications { get; init; } = true;

    /// <summary>Ya se ha explicado (una vez) que la app sigue en la bandeja tras cerrar la ventana.</summary>
    public bool TrayHintSeen { get; init; }

    /// <summary>Tema: <c>claro</c>, <c>oscuro</c> o nada (el de Windows). <c>--tema</c> manda sobre esto.</summary>
    public string? Theme { get; init; }

    /// <summary>Modo ligero: <c>si</c>, <c>no</c> o nada (según la memoria y el disco). <c>--ligero</c> manda sobre esto.</summary>
    public string? LightMode { get; init; }

    /// <summary>Tamaño del texto en % (<c>100</c>, <c>115</c>, <c>130</c>) o nada (el de Windows).</summary>
    public string? TextSize { get; init; }

    /// <summary>Avisos dados por solucionados con «Ya lo he solucionado» (ver <see cref="Diagnostics.RemedyKind.Dismiss"/>).</summary>
    public IReadOnlyList<string> DismissedFindings { get; init; } = [];

    /// <summary>
    /// Aviso de Sensores cerrado con la «x» (<see cref="Sensors.SensorAccess.NoticeKey"/>). Si cambia la situación
    /// (por ejemplo, se instala PawnIO pero falta abrir como administrador), sale el aviso nuevo.
    /// </summary>
    public string? HiddenSensorNotice { get; init; }

    public static string DefaultPath =>
        Environment.GetEnvironmentVariable("PCHEALTH_SETTINGS") is { Length: > 0 } custom
            ? custom
            : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "PCHealth", "ajustes.json");

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { WriteIndented = true };

    /// <summary>Lee los ajustes; si no existen o están dañados, los de por defecto.</summary>
    public static AppSettings Load(string? path = null)
    {
        try
        {
            var file = path ?? DefaultPath;
            return File.Exists(file) ? JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(file), Json) ?? new() : new();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            return new();
        }
    }

    public void Save(string? path = null)
    {
        var file = path ?? DefaultPath;
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(file))!);
        File.WriteAllText(file, JsonSerializer.Serialize(this, Json));
    }
}
