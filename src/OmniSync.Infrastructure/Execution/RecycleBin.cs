using System.Runtime.InteropServices;

namespace OmniSync.Infrastructure.Execution;

public interface IRecycleBin
{
    /// <summary>False si no se envió a la papelera. Nunca borra definitivamente.</summary>
    bool TryRecycle(string path);
}

public sealed class WindowsRecycleBin : IRecycleBin
{
    private const uint Delete = 3;
    private const ushort Silent = 0x0004;
    private const ushort NoConfirmation = 0x0010;
    private const ushort AllowUndo = 0x0040;
    private const ushort NoErrorUi = 0x0400;

    // Si algo no cabe en la papelera, Windows pregunta en vez de borrarlo sin más.
    private const ushort WantNukeWarning = 0x4000;

    public bool TryRecycle(string path)
    {
        var full = Path.GetFullPath(path);

        // Las unidades de red y extraíbles no tienen papelera: ahí Windows borraría para siempre.
        if (full.StartsWith(@"\\", StringComparison.Ordinal) || new DriveInfo(Path.GetPathRoot(full)!).DriveType != DriveType.Fixed)
        {
            return false;
        }

        var operation = new FileOperation
        {
            Function = Delete,
            From = full + "\0\0",
            Flags = Silent | NoConfirmation | AllowUndo | NoErrorUi | WantNukeWarning,
        };

        return SHFileOperationW(ref operation) == 0 && operation.Aborted == 0 && !Path.Exists(full);
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct FileOperation
    {
        public nint Window;
        public uint Function;
        [MarshalAs(UnmanagedType.LPWStr)]
        public string From;
        public nint To;
        public ushort Flags;
        public int Aborted;
        public nint NameMappings;
        public nint ProgressTitle;
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern int SHFileOperationW(ref FileOperation operation);
}
