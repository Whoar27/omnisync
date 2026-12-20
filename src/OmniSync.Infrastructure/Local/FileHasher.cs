using OmniSync.Core.Sync;

namespace OmniSync.Infrastructure.Local;

public static class FileHasher
{
    /// <summary>Null si está en uso, sin permiso o cambió mientras se leía.</summary>
    public static FileContent? TryRead(string path)
    {
        try
        {
            // FileShare.Read: si otro programa lo tiene abierto para escribir, no se abre.
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 20, FileOptions.SequentialScan);
            var modified = File.GetLastWriteTimeUtc(path);
            var size = stream.Length;

            using var hash = new QuickXorHash();
            var value = Convert.ToBase64String(hash.ComputeHash(stream));

            return stream.Length == size && File.GetLastWriteTimeUtc(path) == modified
                ? new FileContent(size, value)
                : null;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }
}
