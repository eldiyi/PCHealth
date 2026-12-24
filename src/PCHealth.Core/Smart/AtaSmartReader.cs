using System.Buffers.Binary;
using System.ComponentModel;
using Microsoft.Win32.SafeHandles;
using PCHealth.Core.Models;

namespace PCHealth.Core.Smart;

/// <summary>
/// Lee los atributos SMART de discos ATA/SATA enviando el comando SMART (0xB0) al disco.
/// Se prueban tres vías, igual que hace CrystalDiskInfo:
///   1. IOCTL_ATA_PASS_THROUGH (la más compatible con el driver estándar storahci).
///   2. SMART_RCV_DRIVE_DATA (interfaz antigua, aún soportada por algunos drivers).
///   3. SAT: el comando ATA envuelto en un comando SCSI (ATA PASS-THROUGH de 12 bytes). Es lo que entienden
///      la mayoría de cajas y adaptadores USB a SATA; los USB a NVMe usan órdenes propias de cada fabricante.
/// </summary>
internal static class AtaSmartReader
{
    private const byte SMART_CMD = 0xB0;
    private const byte READ_ATTRIBUTES = 0xD0;
    private const byte READ_THRESHOLDS = 0xD1;
    private const int SectorSize = 512;

    public static IReadOnlyList<AtaSmartAttribute> Read(SafeFileHandle h)
    {
        var values = ReadSmartSector(h, READ_ATTRIBUTES);
        byte[]? thresholds = null;
        try { thresholds = ReadSmartSector(h, READ_THRESHOLDS); }
        catch (Win32Exception) { /* Sin umbrales seguimos teniendo los valores. */ }

        return Parse(values, thresholds);
    }

    /// <summary>
    /// Ambos sectores (valores y umbrales) tienen 30 entradas de 12 bytes a partir del offset 2.
    /// Valores:  [id][flags:2][actual][peor][raw:6][reservado]
    /// Umbrales: [id][umbral][reservado:10]
    /// </summary>
    internal static List<AtaSmartAttribute> Parse(ReadOnlySpan<byte> values, ReadOnlySpan<byte> thresholds)
    {
        var thresholdById = new Dictionary<byte, byte>();
        if (!thresholds.IsEmpty)
        {
            for (var i = 0; i < 30; i++)
            {
                var e = thresholds.Slice(2 + i * 12, 12);
                if (e[0] != 0) thresholdById[e[0]] = e[1];
            }
        }

        var result = new List<AtaSmartAttribute>();
        for (var i = 0; i < 30; i++)
        {
            var e = values.Slice(2 + i * 12, 12);
            var id = e[0];
            if (id == 0) continue;

            ulong raw = 0;
            for (var b = 5; b >= 0; b--) raw = (raw << 8) | e[5 + b];

            result.Add(new AtaSmartAttribute(
                Id: id,
                Name: AtaAttributeNames.Get(id),
                Current: e[3],
                Worst: e[4],
                Threshold: thresholdById.GetValueOrDefault(id),
                Raw: raw,
                Flags: BinaryPrimitives.ReadUInt16LittleEndian(e.Slice(1, 2))));
        }
        return result;
    }

    private static byte[] ReadSmartSector(SafeFileHandle h, byte feature)
    {
        if (TryAtaPassThrough(h, feature, out var data, out var err1)) return data;
        if (TrySmartRcv(h, feature, out data, out var err2)) return data;
        if (TryScsiAtaPassThrough(h, feature, out data, out var err3)) return data;
        throw new Win32Exception(err1 != 0 ? err1 : err2 != 0 ? err2 : err3);
    }

    // ---- Vía 1: ATA_PASS_THROUGH_EX (estructura de 48 bytes en x64) ----
    private static bool TryAtaPassThrough(SafeFileHandle h, byte feature, out byte[] data, out int error)
    {
        const int headerSize = 48;
        const ushort ATA_FLAGS_DRDY_REQUIRED = 0x01, ATA_FLAGS_DATA_IN = 0x02;

        var buf = new byte[headerSize + SectorSize];
        var s = buf.AsSpan();
        BinaryPrimitives.WriteUInt16LittleEndian(s[0..], headerSize);                         // Length
        BinaryPrimitives.WriteUInt16LittleEndian(s[2..], ATA_FLAGS_DRDY_REQUIRED | ATA_FLAGS_DATA_IN);
        BinaryPrimitives.WriteUInt32LittleEndian(s[8..], SectorSize);                          // DataTransferLength
        BinaryPrimitives.WriteUInt32LittleEndian(s[12..], 3);                                  // TimeOutValue (s)
        BinaryPrimitives.WriteUInt64LittleEndian(s[24..], headerSize);                         // DataBufferOffset
        // CurrentTaskFile (offset 40): Features, SectorCount, LBA low/mid/high, Device, Command
        s[40] = feature; s[41] = 1; s[42] = 1; s[43] = 0x4F; s[44] = 0xC2; s[45] = 0xA0; s[46] = SMART_CMD;

        if (!Native.TryIoctl(h, Native.IOCTL_ATA_PASS_THROUGH, buf, out error))
        {
            data = [];
            return false;
        }
        // Registro de estado devuelto (offset 46): bit 0 = ERR.
        if ((buf[46] & 0x01) != 0)
        {
            error = 1117; // ERROR_IO_DEVICE
            data = [];
            return false;
        }
        data = buf[headerSize..];
        return true;
    }

    // ---- Vía 3: SCSI_PASS_THROUGH con un CDB «ATA PASS-THROUGH (12)» (SAT, para discos USB) ----
    internal const int ScsiHeaderSize = 56;  // sizeof(SCSI_PASS_THROUGH) en x64
    internal const int ScsiSenseSize = 32;
    internal const int ScsiDataOffset = ScsiHeaderSize + ScsiSenseSize;

    /// <summary>La petición completa: cabecera SCSI_PASS_THROUGH, hueco para el «sense» y el sector de datos.</summary>
    internal static byte[] BuildSatRequest(byte feature)
    {
        const byte SCSI_IOCTL_DATA_IN = 1;
        var buf = new byte[ScsiDataOffset + SectorSize];
        var s = buf.AsSpan();
        BinaryPrimitives.WriteUInt16LittleEndian(s[0..], ScsiHeaderSize);    // Length
        s[6] = 12;                                                           // CdbLength
        s[7] = ScsiSenseSize;                                                // SenseInfoLength
        s[8] = SCSI_IOCTL_DATA_IN;                                           // DataIn
        BinaryPrimitives.WriteUInt32LittleEndian(s[12..], SectorSize);       // DataTransferLength
        BinaryPrimitives.WriteUInt32LittleEndian(s[16..], 3);                // TimeOutValue (s)
        BinaryPrimitives.WriteUInt64LittleEndian(s[24..], ScsiDataOffset);   // DataBufferOffset
        BinaryPrimitives.WriteUInt32LittleEndian(s[32..], ScsiHeaderSize);   // SenseInfoOffset

        // CDB (offset 36): 0xA1, protocolo 4 (PIO de lectura), T_DIR=1 BYT_BLOK=1 T_LENGTH=2 (en el contador de sectores),
        // y los registros ATA como en las otras vías.
        var cdb = s.Slice(36, 12);
        cdb[0] = 0xA1; cdb[1] = 4 << 1; cdb[2] = 0x0E;
        cdb[3] = feature; cdb[4] = 1; cdb[5] = 1; cdb[6] = 0x4F; cdb[7] = 0xC2; cdb[8] = 0xA0; cdb[9] = SMART_CMD;
        return buf;
    }

    private static bool TryScsiAtaPassThrough(SafeFileHandle h, byte feature, out byte[] data, out int error)
    {
        var buf = BuildSatRequest(feature);
        if (!Native.TryIoctl(h, Native.IOCTL_SCSI_PASS_THROUGH, buf, out error))
        {
            data = [];
            return false;
        }
        // ScsiStatus (offset 2) distinto de 0: el adaptador no entiende el comando (CHECK CONDITION).
        var payload = buf[ScsiDataOffset..];
        if (buf[2] != 0 || payload.All(b => b == 0))
        {
            error = 50; // ERROR_NOT_SUPPORTED
            data = [];
            return false;
        }
        data = payload;
        return true;
    }

    // ---- Vía 2: SENDCMDINPARAMS / SENDCMDOUTPARAMS (empaquetadas a 1 byte) ----
    private static bool TrySmartRcv(SafeFileHandle h, byte feature, out byte[] data, out int error)
    {
        var input = new byte[33];
        BinaryPrimitives.WriteUInt32LittleEndian(input, SectorSize); // cBufferSize
        // IDEREGS (offset 4)
        input[4] = feature; input[5] = 1; input[6] = 1; input[7] = 0x4F; input[8] = 0xC2; input[9] = 0xA0; input[10] = SMART_CMD;

        const int outHeader = 16; // cBufferSize(4) + DRIVERSTATUS(12)
        var output = new byte[outHeader + SectorSize];
        if (!Native.TryIoctl(h, Native.SMART_RCV_DRIVE_DATA, input, output, out error))
        {
            data = [];
            return false;
        }
        data = output[outHeader..];
        return true;
    }
}
