using System.Collections.Concurrent;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace PCHealth.App.Theme;

/// <summary>
/// Iconos pequeños del sistema (los del Explorador) por extensión. Se piden con
/// SHGFI_USEFILEATTRIBUTES, así que Windows no abre el archivo: solo mira la extensión.
/// Se guardan en caché, porque una carpeta puede tener miles de archivos del mismo tipo.
/// </summary>
public static class ShellIcons
{
    private const string FolderKey = "<carpeta>";
    private static readonly ConcurrentDictionary<string, ImageSource?> Cache = new(StringComparer.OrdinalIgnoreCase);

    public static ImageSource? Folder => Get(FolderKey, isDirectory: true);

    public static ImageSource? ForExtension(string extension) =>
        Get(string.IsNullOrEmpty(extension) ? "." : extension, isDirectory: false);

    private static ImageSource? Get(string key, bool isDirectory) => Cache.GetOrAdd(key, k =>
    {
        var info = new ShFileInfo();
        var flags = ShgfiIcon | ShgfiSmallIcon | ShgfiUseFileAttributes;
        var path = isDirectory ? "carpeta" : "archivo" + k;
        var attributes = isDirectory ? FileAttributeDirectory : FileAttributeNormal;
        if (SHGetFileInfo(path, attributes, ref info, (uint)Marshal.SizeOf<ShFileInfo>(), flags) == IntPtr.Zero || info.hIcon == IntPtr.Zero)
            return null;
        try
        {
            var image = Imaging.CreateBitmapSourceFromHIcon(info.hIcon, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
            image.Freeze();
            return image;
        }
        catch (COMException)
        {
            return null;
        }
        finally
        {
            DestroyIcon(info.hIcon);
        }
    });

    private const uint ShgfiIcon = 0x100, ShgfiSmallIcon = 0x1, ShgfiUseFileAttributes = 0x10;
    private const uint FileAttributeDirectory = 0x10, FileAttributeNormal = 0x80;

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct ShFileInfo
    {
        public IntPtr hIcon;
        public int iIcon;
        public uint dwAttributes;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)] public string szDisplayName;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 80)] public string szTypeName;
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr SHGetFileInfo(string path, uint attributes, ref ShFileInfo info, uint size, uint flags);

    [DllImport("user32.dll")]
    private static extern bool DestroyIcon(IntPtr handle);
}
