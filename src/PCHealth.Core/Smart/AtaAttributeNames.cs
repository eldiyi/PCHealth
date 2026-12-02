namespace PCHealth.Core.Smart;

/// <summary>Nombres de los atributos SMART ATA más comunes.</summary>
/// <remarks>Algunos IDs son específicos de cada fabricante; estos son los significados más extendidos.</remarks>
public static class AtaAttributeNames
{
    public const byte RawReadErrorRate = 0x01;
    public const byte ReallocatedSectors = 0x05;
    public const byte PowerOnHours = 0x09;
    public const byte PowerCycleCount = 0x0C;
    public const byte ReportedUncorrectable = 0xBB;
    public const byte AirflowTemperature = 0xBE;
    public const byte Temperature = 0xC2;
    public const byte ReallocationEvents = 0xC4;
    public const byte CurrentPendingSectors = 0xC5;
    public const byte OfflineUncorrectable = 0xC6;
    public const byte UdmaCrcErrors = 0xC7;
    public const byte SsdLifeLeft = 0xE7;

    private static readonly Dictionary<byte, string> Names = new()
    {
        [0x01] = "Tasa de errores de lectura",
        [0x02] = "Rendimiento",
        [0x03] = "Tiempo de arranque del motor",
        [0x04] = "Arranques/paradas del motor",
        [0x05] = "Sectores reasignados",
        [0x07] = "Tasa de errores de búsqueda",
        [0x08] = "Rendimiento de búsqueda",
        [0x09] = "Horas encendido",
        [0x0A] = "Reintentos de giro",
        [0x0B] = "Reintentos de calibración",
        [0x0C] = "Ciclos de encendido",
        [0xA9] = "Vida restante (SSD)",
        [0xAA] = "Bloques de reserva disponibles",
        [0xAB] = "Fallos de programación",
        [0xAC] = "Fallos de borrado",
        [0xAD] = "Recuento de desgaste",
        [0xAE] = "Apagados inesperados",
        [0xB1] = "Recuento de nivelación de desgaste",
        [0xB3] = "Bloques de reserva usados",
        [0xB5] = "Fallos de programación",
        [0xB6] = "Fallos de borrado",
        [0xB7] = "Bajadas de velocidad SATA",
        [0xB8] = "Errores de extremo a extremo",
        [0xBB] = "Errores incorregibles reportados",
        [0xBC] = "Tiempos de espera de comando",
        [0xBD] = "Escrituras a gran altura",
        [0xBE] = "Temperatura del flujo de aire",
        [0xBF] = "Errores por golpes (G-sense)",
        [0xC0] = "Retracciones por apagado",
        [0xC1] = "Ciclos de carga/descarga",
        [0xC2] = "Temperatura",
        [0xC3] = "ECC por hardware recuperado",
        [0xC4] = "Eventos de reasignación",
        [0xC5] = "Sectores pendientes",
        [0xC6] = "Sectores incorregibles",
        [0xC7] = "Errores CRC UltraDMA",
        [0xC8] = "Tasa de errores de escritura",
        [0xCA] = "Vida usada (SSD)",
        [0xE7] = "Vida restante (SSD)",
        [0xE8] = "Reserva disponible",
        [0xE9] = "Desgaste del medio",
        [0xF0] = "Horas de vuelo del cabezal",
        [0xF1] = "Total LBAs escritos",
        [0xF2] = "Total LBAs leídos",
    };

    public static string Get(byte id) => Names.TryGetValue(id, out var n) ? n : "Específico del fabricante";
}
