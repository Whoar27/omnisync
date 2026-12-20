using System.Security.Principal;
using System.Text;
using OmniSync.Core.Sync;

namespace OmniSync.Infrastructure.Local;

/// <summary>Lo que sigue en la papelera de este equipo.</summary>
public interface IRecycledFiles
{
    /// <summary>Rutas donde está el contenido de lo que se borró desde <paramref name="originalPath"/>.</summary>
    IEnumerable<string> Find(string originalPath);

    /// <summary>
    /// Borra para siempre las copias de <paramref name="originalPath"/> idénticas a
    /// <paramref name="content"/>. Lo que no coincide se queda.
    /// </summary>
    /// <returns>Cuántas copias quedan sin borrar.</returns>
    int Delete(string originalPath, FileContent? content);

    /// <summary>Retira la carpeta borrada si ya no guarda ningún archivo.</summary>
    void DeleteEmptyFolder(string originalPath);
}

/// <summary>
/// Lee $Recycle.Bin: cada "$Ixxx" dice de dónde salió lo que guarda su "$Rxxx" (un archivo, o una
/// carpeta con lo que tenía dentro).
/// </summary>
/// <param name="binFolder">La papelera que corresponde a una ruta.</param>
public sealed class WindowsRecycledFiles(Func<string, string?>? binFolder = null) : IRecycledFiles
{
    private readonly Func<string, string?> _binFolder = binFolder ?? DefaultBin;

    // Cada índice se escribe una vez: no hace falta releerlo por cada archivo restaurado.
    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, string?> _origins = new();

    public IEnumerable<string> Find(string originalPath)
    {
        ArgumentNullException.ThrowIfNull(originalPath);

        var bin = _binFolder(originalPath);
        if (bin is null || !Directory.Exists(bin))
        {
            return [];
        }

        var found = new List<(DateTime When, string Path)>();
        try
        {
            foreach (var index in Directory.EnumerateFiles(bin, "$I*"))
            {
                if (_origins.GetOrAdd(index, ReadOrigin) is not { } origin)
                {
                    continue;
                }

                var rest = string.Equals(originalPath, origin, StringComparison.OrdinalIgnoreCase) ? ""
                    : originalPath.StartsWith(origin + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)
                        ? originalPath[(origin.Length + 1)..]
                        : null;
                if (rest is null)
                {
                    continue;
                }

                var content = Path.Combine(bin, "$R" + Path.GetFileName(index)[2..]);
                var path = rest.Length == 0 ? content : Path.Combine(content, rest);
                if (File.Exists(path))
                {
                    found.Add((File.GetLastWriteTimeUtc(index), path));
                }
            }
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            // Sin acceso a la papelera se descarga de la nube.
        }

        return found.OrderByDescending(f => f.When).Select(f => f.Path).ToList();
    }

    public int Delete(string originalPath, FileContent? content)
    {
        var kept = 0;
        foreach (var path in Find(originalPath))
        {
            try
            {
                // Sin huella no se sabe si es la misma versión que la de la Papelera de la aplicación.
                if (content is null || FileHasher.TryRead(path) != content)
                {
                    kept++;
                    continue;
                }

                File.SetAttributes(path, FileAttributes.Normal);
                File.Delete(path);
                var name = Path.GetFileName(path);
                if (name.StartsWith("$R", StringComparison.Ordinal))
                {
                    File.Delete(Path.Combine(Path.GetDirectoryName(path)!, "$I" + name[2..]));
                }
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                kept++;
            }
        }

        return kept;
    }

    public void DeleteEmptyFolder(string originalPath)
    {
        ArgumentNullException.ThrowIfNull(originalPath);

        var bin = _binFolder(originalPath);
        if (bin is null || !Directory.Exists(bin))
        {
            return;
        }

        // Atravesar un enlace podría llevar fuera de la papelera.
        var everything = new EnumerationOptions { RecurseSubdirectories = true, AttributesToSkip = 0 };
        try
        {
            foreach (var index in Directory.EnumerateFiles(bin, "$I*"))
            {
                var content = Path.Combine(bin, "$R" + Path.GetFileName(index)[2..]);
                if (string.Equals(_origins.GetOrAdd(index, ReadOrigin), originalPath, StringComparison.OrdinalIgnoreCase)
                    && Directory.Exists(content)
                    && new DirectoryInfo(content).EnumerateFileSystemInfos("*", everything)
                        .All(i => i is DirectoryInfo && !i.Attributes.HasFlag(FileAttributes.ReparsePoint)))
                {
                    Directory.Delete(content, recursive: true);
                    File.Delete(index);
                }
            }
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            // Queda una carpeta vacía en la Papelera de Windows.
        }
    }

    private static string? DefaultBin(string path)
    {
        if (!OperatingSystem.IsWindows() || Path.GetPathRoot(path) is not { Length: > 0 } root)
        {
            return null;
        }

        using var user = WindowsIdentity.GetCurrent();
        return user.User is { } sid ? Path.Combine(root, "$Recycle.Bin", sid.Value) : null;
    }

    private static string? ReadOrigin(string index)
    {
        try
        {
            var data = File.ReadAllBytes(index);
            if (data.Length < 28)
            {
                return null;
            }

            // Versión 2: longitud y ruta a partir del byte 24. Versión 1: ruta fija desde el 24.
            var (start, length) = BitConverter.ToInt64(data, 0) == 2
                ? (28, BitConverter.ToInt32(data, 24) * 2)
                : (24, data.Length - 24);
            if (length <= 0 || start + length > data.Length)
            {
                return null;
            }

            var text = Encoding.Unicode.GetString(data, start, length);
            var end = text.IndexOf('\0', StringComparison.Ordinal);
            return end < 0 ? text : text[..end];
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }
}
