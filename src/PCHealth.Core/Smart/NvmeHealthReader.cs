using System.Buffers.Binary;
using System.ComponentModel;
using Microsoft.Win32.SafeHandles;
using PCHealth.Core.Models;

namespace PCHealth.Core.Smart;

/// <summary>
/// Lee el log de salud NVMe (Log Page 02h) con IOCTL_STORAGE_QUERY_PROPERTY, que es la vía
/// oficial del driver NVMe de Windows (stornvme) desde Windows 10.
/// </summary>
internal static class NvmeHealthReader
{
    private const int StorageDeviceProtocolSpecificProperty = 50;
    private const int PropertyStandardQuery = 0;
    private const int ProtocolTypeNvme = 3;
    private const int NVMeDataTypeLogPage = 2;
    private const int NvmeLogPageHealthInfo = 0x02;

    private const int QueryHeaderSize = 8;           // PropertyId + QueryType
    private const int ProtocolDataSize = 40;         // STORAGE_PROTOCOL_SPECIFIC_DATA
    private const int LogSize = 512;

    public static NvmeHealthLog Read(SafeFileHandle h)
    {
        var buf = new byte[QueryHeaderSize + ProtocolDataSize + LogSize];
        var s = buf.AsSpan();

        BinaryPrimitives.WriteInt32LittleEndian(s[0..], StorageDeviceProtocolSpecificProperty);
        BinaryPrimitives.WriteInt32LittleEndian(s[4..], PropertyStandardQuery);

        var p = s[QueryHeaderSize..];
        BinaryPrimitives.WriteInt32LittleEndian(p[0..], ProtocolTypeNvme);        // ProtocolType
        BinaryPrimitives.WriteInt32LittleEndian(p[4..], NVMeDataTypeLogPage);     // DataType
        BinaryPrimitives.WriteUInt32LittleEndian(p[8..], NvmeLogPageHealthInfo);  // ProtocolDataRequestValue
        BinaryPrimitives.WriteUInt32LittleEndian(p[12..], 0);                     // ProtocolDataRequestSubValue
        BinaryPrimitives.WriteUInt32LittleEndian(p[16..], ProtocolDataSize);      // ProtocolDataOffset
        BinaryPrimitives.WriteUInt32LittleEndian(p[20..], LogSize);               // ProtocolDataLength

        if (!Native.TryIoctl(h, Native.IOCTL_STORAGE_QUERY_PROPERTY, buf, out var err))
            throw new Win32Exception(err);

        // La respuesta es STORAGE_PROTOCOL_DATA_DESCRIPTOR: Version(4) + Size(4) + la misma
        // estructura de 40 bytes, y después los datos en ProtocolDataOffset.
        var offset = BinaryPrimitives.ReadUInt32LittleEndian(s[(QueryHeaderSize + 16)..]);
        var length = BinaryPrimitives.ReadUInt32LittleEndian(s[(QueryHeaderSize + 20)..]);
        if (length < LogSize) throw new InvalidDataException($"Log NVMe incompleto ({length} bytes)");

        return Parse(s.Slice(QueryHeaderSize + (int)offset, LogSize));
    }

    /// <summary>Interpreta el log de salud según la especificación NVMe (campos de 128 bits → 64 bajos).</summary>
    internal static NvmeHealthLog Parse(ReadOnlySpan<byte> log)
    {
        static ulong U64(ReadOnlySpan<byte> s, int at) => BinaryPrimitives.ReadUInt64LittleEndian(s[at..]);

        var kelvin = BinaryPrimitives.ReadUInt16LittleEndian(log[1..]);
        return new NvmeHealthLog(
            CriticalWarning: log[0],
            TemperatureCelsius: kelvin > 0 ? kelvin - 273 : 0,
            AvailableSparePercent: log[3],
            AvailableSpareThresholdPercent: log[4],
            PercentageUsed: log[5],
            DataUnitsRead: U64(log, 32),
            DataUnitsWritten: U64(log, 48),
            PowerCycles: U64(log, 112),
            PowerOnHours: U64(log, 128),
            UnsafeShutdowns: U64(log, 144),
            MediaErrors: U64(log, 160),
            ErrorLogEntries: U64(log, 176),
            WarningTempMinutes: BinaryPrimitives.ReadUInt32LittleEndian(log[192..]),
            CriticalTempMinutes: BinaryPrimitives.ReadUInt32LittleEndian(log[196..]));
    }
}
