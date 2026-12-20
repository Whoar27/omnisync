using System.Buffers;

namespace OmniSync.Core.Setup;

/// <summary>Qué carpetas y nombres se admiten. Las rutas llegan completas, con el formato de Windows.</summary>
public static class FolderRules
{
    private const int MaxNameLength = 64;

    private static readonly SearchValues<char> Forbidden = SearchValues.Create("\\/:*?\"<>|");

    /// <summary>El nombre limpio para usarlo como carpeta, o null si no sirve.</summary>
    /// <summary>Los nombres que empiezan así son de la aplicación (por ejemplo, el candado de cada persona).</summary>
    public const string Reserved = ".omnisync";

    public static string? CleanName(string? name)
    {
        var clean = name?.Trim().TrimEnd('.').Trim() ?? "";
        return clean.Length is 0 or > MaxNameLength
            || clean.StartsWith(Reserved, StringComparison.OrdinalIgnoreCase)
            || clean.AsSpan().IndexOfAny(Forbidden) >= 0
            || clean.Any(char.IsControl)
            ? null
            : clean;
    }

    /// <summary>Null si se puede sincronizar; si no, el motivo.</summary>
    /// <param name="path">Carpeta que se quiere añadir.</param>
    /// <param name="current">Carpetas que ya se sincronizan.</param>
    /// <param name="systemFolders">Ni ellas ni nada de su interior se sincroniza.</param>
    /// <param name="containers">Se admite lo que tengan dentro, pero no ellas enteras.</param>
    public static string? Check(
        string path,
        IEnumerable<string> current,
        IEnumerable<string> systemFolders,
        IEnumerable<string> containers)
    {
        ArgumentNullException.ThrowIfNull(path);
        ArgumentNullException.ThrowIfNull(current);
        ArgumentNullException.ThrowIfNull(systemFolders);
        ArgumentNullException.ThrowIfNull(containers);

        var folder = Normalize(path);
        if (folder.Length <= 2)
        {
            return "No se puede sincronizar un disco entero.";
        }

        if (systemFolders.Any(s => IsSameOrInside(folder, Normalize(s)) || IsSameOrInside(Normalize(s), folder)))
        {
            return "Es una carpeta del sistema o contiene una.";
        }

        if (containers.Any(c => IsSameOrInside(Normalize(c), folder)))
        {
            return "Es demasiado amplia: elige una carpeta que esté dentro.";
        }

        return current.Select(Normalize).Any(c => IsSameOrInside(folder, c) || IsSameOrInside(c, folder))
            ? "Se solapa con una carpeta que ya se sincroniza."
            : null;
    }

    private static string Normalize(string path) => path.Replace('/', '\\').TrimEnd('\\');

    private static bool IsSameOrInside(string path, string folder) =>
        folder.Length > 0
        && (path.Equals(folder, StringComparison.OrdinalIgnoreCase)
            || path.StartsWith(folder + "\\", StringComparison.OrdinalIgnoreCase));
}
