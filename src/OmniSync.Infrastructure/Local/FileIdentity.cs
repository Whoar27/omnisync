using System.Globalization;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace OmniSync.Infrastructure.Local;

/// <summary>Identificador que Windows mantiene al renombrar o mover dentro del mismo disco.</summary>
internal static class FileIdentity
{
    private const uint ShareAll = 0x7;
    private const uint OpenExisting = 3;
    private const uint BackupSemantics = 0x02000000; // Necesario para abrir carpetas.
    private const uint OpenReparsePoint = 0x00200000;

    public static string? TryGet(string path)
    {
        // Sin permisos de lectura: solo consulta atributos, no bloquea ni descarga nada.
        using var handle = CreateFileW(path, 0, ShareAll, 0, OpenExisting, BackupSemantics | OpenReparsePoint, 0);
        if (handle.IsInvalid || !GetFileInformationByHandle(handle, out var info))
        {
            return null;
        }

        var index = ((ulong)info.FileIndexHigh << 32) | info.FileIndexLow;
        return string.Create(CultureInfo.InvariantCulture, $"{info.VolumeSerialNumber:x8}:{index:x16}");
    }

    [StructLayout(LayoutKind.Sequential, Pack = 4)]
    private struct Information
    {
        public uint FileAttributes;
        public long CreationTime;
        public uint LastAccessLow, LastAccessHigh, LastWriteLow, LastWriteHigh;
        public uint VolumeSerialNumber;
        public uint FileSizeHigh, FileSizeLow;
        public uint NumberOfLinks;
        public uint FileIndexHigh, FileIndexLow;
    }

    // CreationTime ocupa dos uint seguidos; con Pack 4 la estructura coincide con la de Windows.
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern SafeFileHandle CreateFileW(
        string fileName, uint access, uint share, nint security, uint disposition, uint flags, nint template);

    [DllImport("kernel32.dll", SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetFileInformationByHandle(SafeFileHandle handle, out Information information);
}
