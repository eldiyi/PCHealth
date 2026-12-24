using PCHealth.Core.Network;

namespace PCHealth.Core.Diagnostics.Checks;

// ============================================================================ red

/// <summary>
/// Lo que se ve sin salir del equipo: un cable que va a 100 Mb/s, una señal Wi-Fi débil o un estándar Wi-Fi antiguo.
/// La prueba de conexión (ping, DNS, descarga) no forma parte del diagnóstico: se lanza a mano en Sensores.
/// </summary>
public sealed class NetworkCheck(Func<CancellationToken, IReadOnlyList<NetworkConnection>>? source = null)
    : DataHealthCheck<IReadOnlyList<NetworkConnection>>(source)
{
    /// <summary>Por debajo de esta señal, la conexión va lenta y se corta.</summary>
    public const int WeakSignalPercent = 40;

    public override string Id => "system.network";
    public override string Name => "Red";
    public override DiagnosticCategory Category => DiagnosticCategory.Sistema;

    protected override IReadOnlyList<NetworkConnection> Read(CancellationToken ct) => NetworkReader.Read();

    protected override IEnumerable<Finding> Evaluate(IReadOnlyList<NetworkConnection> data, DiagnosticContext ctx) => Evaluate(data);

    private static readonly Remedy OpenNetwork = Remedy.Settings("Abrir Red e Internet", "ms-settings:network");

    public static IEnumerable<Finding> Evaluate(IReadOnlyList<NetworkConnection> connections)
    {
        foreach (var c in connections)
        {
            if (c is { Kind: ConnectionKind.Cable, SpeedBitsPerSecond: > 0 and <= 100_000_000 })
                yield return new Finding("system.network.cable-slow", Severity.Suggestion,
                    $"El cable de red va a {c.SpeedBitsPerSecond / 1_000_000} Mb/s",
                    "Casi todos los equipos y routers admiten 1.000 Mb/s por cable. A esta velocidad no aprovechas una fibra de más " +
                    "de 100 Mb, y suele indicar un cable viejo (categoría 5), doblado o mal encajado.",
                    "Cambia el cable por uno de categoría 5e o 6 (lo pone en el propio cable) y comprueba que entra hasta el fondo " +
                    "en el equipo y en el router.",
                    c.Description, Remedies: [OpenNetwork]);

            if (c.Wifi is { } w && w.SignalPercent < WeakSignalPercent)
                yield return new Finding("system.network.wifi-weak", Severity.Suggestion,
                    $"La señal Wi-Fi es débil ({w.SignalPercent} %)",
                    "Con poca señal, Internet va más lento de lo que tienes contratado y se corta, sobre todo en videollamadas y juegos.",
                    "Acerca el equipo al router o quita lo que haya en medio. Si no puede ser, un repetidor Wi-Fi o un cable de red lo arreglan.",
                    w.Ssid ?? c.Description, Remedies: [OpenNetwork]);

            if (c.Wifi is { IsOld: true } old)
                yield return new Finding("system.network.wifi-old", Severity.Suggestion,
                    $"El Wi-Fi usa un estándar antiguo ({old.StandardText})",
                    "Este estándar es de antes de 2009 y no pasa de 54 Mb/s, aunque tengas contratada mucha más velocidad.",
                    "Si el router es moderno, el adaptador Wi-Fi del equipo es el que limita: uno USB de Wi-Fi 5 o 6 cuesta poco. " +
                    "Si el router también es antiguo, pide a tu compañía que te lo cambien.",
                    old.Ssid ?? c.Description, Remedies: [OpenNetwork]);
        }
    }
}
