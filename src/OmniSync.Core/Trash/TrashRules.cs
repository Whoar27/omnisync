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
