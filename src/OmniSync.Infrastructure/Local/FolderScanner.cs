using OmniSync.Core.Sync;

namespace OmniSync.Infrastructure.Local;

/// <summary>Lo que se sabía de un archivo, para no volver a calcular su hash si no cambió.</summary>
public sealed record CachedHash(long Size, long ModifiedTicks, string? LocalId, string Hash);

public sealed record ScanResult(
    bool Complete,
    IReadOnlyList<LocalItem> Items,
    IReadOnlySet<string> Excluded,
    IReadOnlyDictionary<string, CachedHash> Cache,
    string? Problem = null);

/// <summary>
/// Recorre una carpeta. Ante cualquier duda dice que está incompleto: así nada se da por borrado.
/// </summary>
public static class FolderScanner
{
    // Archivos "solo en línea" de un proveedor en la nube: leerlos los descargaría.
    private const FileAttributes RecallOnOpen = (FileAttributes)0x00040000;
    private const FileAttributes RecallOnDataAccess = (FileAttributes)0x00400000;

    public static ScanResult Scan(
        string root,
        IReadOnlyDictionary<string, CachedHash>? cache = null,
        CancellationToken cancellationToken = default)
    {
        var items = new List<LocalItem>();
        var excluded = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var newCache = new Dictionary<string, CachedHash>(StringComparer.OrdinalIgnoreCase);
        var pending = new Stack<(DirectoryInfo Folder, string Prefix)>();
        pending.Push((new DirectoryInfo(root), ""));
        var options = new EnumerationOptions { AttributesToSkip = 0, IgnoreInaccessible = false };

        try
        {
            if (!Directory.Exists(root))
            {
                return Incomplete("La carpeta no existe o el disco no está conectado.");
            }

            while (pending.TryPop(out var current))
            {
                cancellationToken.ThrowIfCancellationRequested();
                foreach (var entry in current.Folder.EnumerateFileSystemInfos("*", options))
                {
                    var path = current.Prefix + entry.Name;
                    var attributes = entry.Attributes;
                    if ((attributes & (FileAttributes.ReparsePoint | FileAttributes.Offline | RecallOnOpen | RecallOnDataAccess)) != 0)
                    {
                        excluded.Add(path);
                        continue;
                    }

                    if (SyncPlanner.IsIgnoredName(entry.Name))
                    {
                        continue;
                    }

                    var id = FileIdentity.TryGet(entry.FullName);
                    if (entry is DirectoryInfo folder)
                    {
                        items.Add(new LocalItem(path, ItemKind.Folder, id));
                        pending.Push((folder, path + "/"));
                    }
                    else
                    {
                        items.Add(new LocalItem(path, ItemKind.File, id, Read((FileInfo)entry, path, id)));
                    }
                }
            }
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            return Incomplete(error.Message);
        }

        return new ScanResult(true, items, excluded, newCache);

        ScanResult Incomplete(string problem) => new(false, [], excluded, newCache, problem);

        FileContent? Read(FileInfo file, string path, string? id)
        {
            var (size, modified) = (file.Length, file.LastWriteTimeUtc.Ticks);
            if (cache is not null && cache.TryGetValue(path, out var known)
                && known.Size == size && known.ModifiedTicks == modified && known.LocalId == id)
            {
                newCache[path] = known;
                return new FileContent(size, known.Hash);
            }

            var content = FileHasher.TryRead(file.FullName);
            if (content is { } read)
            {
                newCache[path] = new CachedHash(read.Size, modified, id, read.Hash);
            }

            return content;
        }
    }
}
