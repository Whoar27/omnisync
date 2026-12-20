namespace OmniSync.Core.Trash;

/// <summary>Un borrado. Las carpetas terminan en "/"; las rutas usan "/".</summary>
public sealed record Deleted(long Id, string Folder, string Path);

/// <summary>Cómo se ordena la Papelera y qué nombre recibe lo restaurado.</summary>
public static class TrashRules
{
    /// <summary>
    /// De cada borrado que iba dentro de una carpeta borrada, el borrado de esa carpeta. Una carpeta
    /// solo se borra ya vacía, así que lo de dentro se anotó siempre antes (tiene un número menor).
    /// </summary>
    public static IReadOnlyDictionary<long, long> Parents(IReadOnlyCollection<Deleted> items)
    {
        ArgumentNullException.ThrowIfNull(items);

        var folders = items
            .Where(i => i.Path.EndsWith('/'))
            .GroupBy(i => Key(i.Folder, i.Path))
            .ToDictionary(g => g.Key, g => g.Select(i => i.Id).Order().ToList());
        var parents = new Dictionary<long, long>();

        foreach (var item in items)
        {
            var path = item.Path.TrimEnd('/');
            for (var cut = path.LastIndexOf('/'); cut > 0; cut = path.LastIndexOf('/', cut - 1))
            {
                if (folders.TryGetValue(Key(item.Folder, path[..(cut + 1)]), out var ids)
                    && ids.FirstOrDefault(id => id > item.Id) is var found and > 0)
                {
                    parents[item.Id] = found;
                    break;
                }
            }
        }

        return parents;
    }

    /// <summary>La carpeta de la nube, dentro de la de cada persona, donde van a parar los borrados.</summary>
    public const string CloudFolder = ".omnisync-papelera";

    /// <summary>
    /// Las carpetas por las que se llega en la nube al sitio de un borrado, desde la carpeta de la persona:
    /// la papelera, la carpeta sincronizada y las carpetas originales del archivo.
    /// </summary>
    public static IReadOnlyList<string> CloudSegments(string folderName, string path)
    {
        ArgumentNullException.ThrowIfNull(folderName);
        ArgumentNullException.ThrowIfNull(path);

        var parts = path.TrimEnd('/').Split('/');
        return [CloudFolder, folderName, .. parts[..^1]];
    }

    /// <summary>
    /// El nombre con el que un borrado entra en la papelera. El primer intento es el original; si ya hay otro
    /// borrado con ese nombre, lleva la fecha y, si hace falta, un número.
    /// </summary>
    public static string CloudName(string name, DateTimeOffset at, int attempt)
    {
        ArgumentNullException.ThrowIfNull(name);

        if (attempt <= 0)
        {
            return name;
        }

        var extension = Path.GetExtension(name);
        if (extension.Length == name.Length)
        {
            extension = "";
        }

        var stem = name[..^extension.Length];
        var stamp = at.UtcDateTime.ToString("yyyyMMdd-HHmmss", System.Globalization.CultureInfo.InvariantCulture);
        return attempt == 1 ? $"{stem} (borrado {stamp}){extension}" : $"{stem} (borrado {stamp}-{attempt}){extension}";
    }

    /// <summary>El nombre que tenía antes de entrar en la papelera (quita el «(borrado …)» que se añade al repetirse).</summary>
    public static string OriginalName(string stored)
    {
        ArgumentNullException.ThrowIfNull(stored);

        return System.Text.RegularExpressions.Regex.Replace(
            stored, @" \(borrado \d{8}-\d{6}(-\d+)?\)", "", System.Text.RegularExpressions.RegexOptions.None, TimeSpan.FromSeconds(1));
    }

    /// <summary>El primer "nombre (restaurado)", "nombre (restaurado 2)"… que no esté ocupado.</summary>
    public static string FreeName(string name, bool isFolder, Func<string, bool> taken)
    {
        ArgumentNullException.ThrowIfNull(name);
        ArgumentNullException.ThrowIfNull(taken);

        var extension = isFolder ? "" : Path.GetExtension(name);
        if (extension.Length == name.Length)
        {
            extension = ""; // ".gitignore" es todo nombre.
        }

        var stem = name[..^extension.Length];
        for (var number = 1; ; number++)
        {
            var candidate = number == 1 ? $"{stem} (restaurado){extension}" : $"{stem} (restaurado {number}){extension}";
            if (!taken(candidate))
            {
                return candidate;
            }
        }
    }

    private static string Key(string folder, string path) => (folder + "\n" + path).ToUpperInvariant();
}
