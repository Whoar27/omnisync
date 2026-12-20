using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace OmniSync.App;

/// <summary>
/// El icono que Windows usa para cada tipo de archivo. Solo se pregunta por la extensión, así que
/// sirve también para archivos ya borrados y no toca el disco. Se usa desde el hilo de la interfaz.
/// </summary>
internal static class FileIcons
{
    private const uint Icon = 0x100;
    private const uint UseAttributes = 0x10;

    private static readonly Dictionary<string, ImageSource?> Cache = new(StringComparer.OrdinalIgnoreCase);

    public static ImageSource? For(string name, bool isFolder)
    {
        var key = isFolder ? "/" : Path.GetExtension(name);
        if (!Cache.TryGetValue(key, out var image))
        {
            Cache[key] = image = Load(isFolder ? "carpeta" : "archivo" + key, isFolder ? FileAttributes.Directory : FileAttributes.Normal);
        }

        return image;
    }

    private static BitmapSource? Load(string name, FileAttributes attributes)
    {
        var info = default(Information);
        if (SHGetFileInfoW(name, (uint)attributes, ref info, (uint)Marshal.SizeOf<Information>(), Icon | UseAttributes) == 0
            || info.Handle == 0)
        {
            return null;
        }

        try
        {
            var image = Imaging.CreateBitmapSourceFromHIcon(info.Handle, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
            image.Freeze();
            return image;
        }
        finally
        {
            DestroyIcon(info.Handle);
        }
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct Information
    {
        public nint Handle;
        public int Index;
        public uint Attributes;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)]
        public string DisplayName;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 80)]
        public string TypeName;
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern nint SHGetFileInfoW(string path, uint attributes, ref Information info, uint size, uint flags);

    [DllImport("user32.dll")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DestroyIcon(nint handle);
}
