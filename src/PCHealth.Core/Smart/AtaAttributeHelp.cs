namespace PCHealth.Core.Smart;

/// <summary>
/// Explicaciones sencillas de los atributos SMART que importan, para no obligar a nadie a buscarlos.
/// </summary>
public static class AtaAttributeHelp
{
    private static readonly Dictionary<byte, string> Help = new()
    {
        [0x01] = "Errores al leer. En discos Seagate el valor bruto es enorme y normal; mira el valor «actual», no el bruto.",
        [0x05] = "Sectores dañados que el disco ha sustituido por otros de reserva. Cualquier número mayor que 0 indica desgaste; si sube, haz copia de seguridad.",
        [0x09] = "Horas que lleva encendido el disco en toda su vida.",
        [0x0A] = "Veces que el motor no arrancó a la primera. Si sube, puede fallar la mecánica o la alimentación.",
        [0x0C] = "Cuántas veces se ha encendido el disco.",
        [0xA9] = "Porcentaje de vida que le queda a la memoria del SSD según el fabricante.",
        [0xAA] = "Bloques de reserva del SSD que quedan para sustituir a los que se gasten.",
        [0xAB] = "Fallos al escribir en la memoria del SSD.",
        [0xAC] = "Fallos al borrar bloques del SSD.",
        [0xAD] = "Desgaste medio de las celdas del SSD.",
        [0xAE] = "Veces que se cortó la corriente sin apagar el disco correctamente.",
        [0xB1] = "Desgaste de las celdas del SSD (cuanto más bajo el valor actual, más gastado).",
        [0xB3] = "Bloques de reserva que el SSD ya ha tenido que usar.",
        [0xB7] = "Veces que el enlace SATA bajó de velocidad; suele indicar un cable o puerto con problemas.",
        [0xB8] = "Datos que se corrompieron dentro del propio disco antes de llegar al equipo. Debería ser 0.",
        [0xBB] = "Errores de lectura que el disco no pudo corregir. Debería ser 0; si no, hay datos en riesgo.",
        [0xBC] = "Órdenes que el disco tardó demasiado en responder; puede ser el cable o el propio disco.",
        [0xBE] = "Temperatura del aire dentro del disco (en algunos modelos, 100 menos la temperatura).",
        [0xBF] = "Golpes o vibraciones fuertes detectados (portátiles).",
        [0xC0] = "Veces que los cabezales se retiraron por un apagado brusco.",
        [0xC1] = "Veces que los cabezales se aparcaron. Los discos aguantan cientos de miles.",
        [0xC2] = "Temperatura del disco. El valor bruto suele llevar además la mínima y la máxima.",
        [0xC3] = "Errores corregidos por hardware. Valor bruto alto es normal en muchos modelos.",
        [0xC4] = "Veces que el disco intentó reasignar sectores dañados.",
        [0xC5] = "Sectores dudosos que el disco aún no ha podido leer bien. Si no bajan a 0, el disco se está deteriorando.",
        [0xC6] = "Sectores que no se pudieron leer ni corregir en las pruebas internas. Debería ser 0.",
        [0xC7] = "Errores en la transmisión por el cable SATA. Si suben, cambia el cable o el puerto; el disco suele estar bien.",
        [0xC8] = "Errores al escribir.",
        [0xCA] = "Porcentaje de vida del SSD que ya se ha gastado.",
        [0xE7] = "Porcentaje de vida que le queda al SSD.",
        [0xE8] = "Reserva disponible del SSD para sustituir celdas gastadas.",
        [0xE9] = "Desgaste de la memoria del SSD.",
        [0xF1] = "Total de datos escritos en toda la vida del disco.",
        [0xF2] = "Total de datos leídos en toda la vida del disco.",
    };

    /// <summary>Atributos que de verdad dicen algo de la salud o el desgaste del disco.</summary>
    private static readonly HashSet<byte> Important =
    [
        0x05, 0x09, 0x0A, 0x0C, 0xA9, 0xAA, 0xAD, 0xB1, 0xB3, 0xB8, 0xBB, 0xBC,
        0xC2, 0xC4, 0xC5, 0xC6, 0xC7, 0xCA, 0xE7, 0xE8, 0xE9, 0xF1,
    ];

    public static string? Explain(byte id) => Help.GetValueOrDefault(id);

    public static bool IsImportant(byte id) => Important.Contains(id);
}
