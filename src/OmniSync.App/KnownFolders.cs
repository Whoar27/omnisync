using System.IO;
using OmniSync.Infrastructure.Engine;
using static System.Environment;

namespace OmniSync.App;

/// <summary>Las carpetas de Windows de este usuario y las que están protegidas.</summary>
public static class KnownFolders
{
    /// <summary>El nombre es el de la nube: igual en todos los equipos, aunque cambie el idioma.</summary>
    public static IEnumerable<(string Name, string Path)> All() =>
        new (string Name, SpecialFolder Folder)[]
        {
            ("Escritorio", SpecialFolder.DesktopDirectory),
            ("Documentos", SpecialFolder.MyDocuments),
            ("Imágenes", SpecialFolder.MyPictures),
            ("Música", SpecialFolder.MyMusic),
            ("Videos", SpecialFolder.MyVideos),
        }
        .Select(x => (x.Name, Path: GetFolderPath(x.Folder)))
        .Where(x => x.Path.Length > 0 && Directory.Exists(x.Path));

    public static FolderLimits Limits() => new(
        Paths(
            GetFolderPath(SpecialFolder.Windows),
            GetFolderPath(SpecialFolder.ProgramFiles),
            GetFolderPath(SpecialFolder.ProgramFilesX86),
            GetFolderPath(SpecialFolder.CommonApplicationData),
            GetFolderPath(SpecialFolder.ApplicationData),
            GetFolderPath(SpecialFolder.LocalApplicationData)),
        Paths(GetFolderPath(SpecialFolder.UserProfile), GetEnvironmentVariable("OneDrive")));

    public static string? Warning(string path)
    {
        var oneDrive = GetEnvironmentVariable("OneDrive");
        return !string.IsNullOrEmpty(oneDrive) && path.StartsWith(oneDrive + "\\", StringComparison.OrdinalIgnoreCase)
            ? "Ya la sincroniza OneDrive: si la marcas, se guardará dos veces."
            : null;
    }

    private static List<string> Paths(params string?[] paths) => paths.Where(p => !string.IsNullOrEmpty(p)).ToList()!;
}
