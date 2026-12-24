using System.ComponentModel;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace PCHealth.Core.Smart;

/// <summary>Llamadas a la API de Windows necesarias para hablar directamente con los discos.</summary>
internal static class Native
{
    private const uint GENERIC_READ = 0x8000_0000;
    private const uint GENERIC_WRITE = 0x4000_0000;
    private const uint FILE_SHARE_READ = 0x1;
    private const uint FILE_SHARE_WRITE = 0x2;
    private const uint OPEN_EXISTING = 3;

    public const int ERROR_ACCESS_DENIED = 5;

    public const uint IOCTL_ATA_PASS_THROUGH = 0x0004_D02C;
    public const uint SMART_RCV_DRIVE_DATA = 0x0007_C088;
    public const uint IOCTL_SCSI_PASS_THROUGH = 0x0004_D004;
    public const uint IOCTL_STORAGE_QUERY_PROPERTY = 0x002D_1400;

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern SafeFileHandle CreateFileW(
        string fileName, uint desiredAccess, uint shareMode, IntPtr securityAttributes,
        uint creationDisposition, uint flagsAndAttributes, IntPtr templateFile);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DeviceIoControl(
        SafeFileHandle device, uint ioControlCode,
        byte[] inBuffer, int inBufferSize,
        byte[] outBuffer, int outBufferSize,
        out int bytesReturned, IntPtr overlapped);

    /// <summary>
    /// Abre \\.\PhysicalDriveN. Las IOCTL de SMART exigen que el handle tenga acceso de
    /// lectura+escritura (por eso hace falta ser administrador), pero en ningún momento
    /// se escribe en el disco: solo se envían comandos de consulta.
    /// </summary>
    public static SafeFileHandle OpenPhysicalDrive(int number, bool readWrite)
    {
        var access = readWrite ? GENERIC_READ | GENERIC_WRITE : 0u;
        var handle = CreateFileW($@"\\.\PhysicalDrive{number}", access,
            FILE_SHARE_READ | FILE_SHARE_WRITE, IntPtr.Zero, OPEN_EXISTING, 0, IntPtr.Zero);
        if (handle.IsInvalid)
        {
            var err = Marshal.GetLastPInvokeError();
            handle.Dispose();
            throw new Win32Exception(err);
        }
        return handle;
    }

    /// <summary>
    /// Abre \\.\C: sin pedir lectura ni escritura: basta para las consultas de propiedades
    /// (IOCTL_STORAGE_QUERY_PROPERTY) y no necesita administrador. Null si no se puede abrir.
    /// </summary>
    public static SafeFileHandle? TryOpenVolume(char letter)
    {
        var handle = CreateFileW($@"\\.\{letter}:", 0u,
            FILE_SHARE_READ | FILE_SHARE_WRITE, IntPtr.Zero, OPEN_EXISTING, 0, IntPtr.Zero);
        if (!handle.IsInvalid) return handle;
        handle.Dispose();
        return null;
    }

    /// <summary>Envía una IOCTL usando el mismo buffer como entrada y salida.</summary>
    public static bool TryIoctl(SafeFileHandle h, uint code, byte[] buffer, out int win32Error)
        => TryIoctl(h, code, buffer, buffer, out win32Error);

    public static bool TryIoctl(SafeFileHandle h, uint code, byte[] input, byte[] output, out int win32Error)
    {
        var ok = DeviceIoControl(h, code, input, input.Length, output, output.Length, out _, IntPtr.Zero);
        win32Error = ok ? 0 : Marshal.GetLastPInvokeError();
        return ok;
    }
}
