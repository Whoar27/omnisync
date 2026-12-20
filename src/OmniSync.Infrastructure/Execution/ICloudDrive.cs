using OmniSync.Infrastructure.Data;

namespace OmniSync.Infrastructure.Execution;

/// <summary>La nube no está como se esperaba o rechazó la operación. Se vuelve a planificar.</summary>
public sealed class CloudException : Exception
{
    public CloudException()
    {
    }

    /// <summary>El elemento ya no existe en la nube (por ejemplo, ya no está en su papelera).</summary>
    public bool Missing { get; init; }

    /// <summary>La cuenta no ofrece esa operación (OneDrive responde «API not found»): repetirla no sirve.</summary>
    public bool Unsupported { get; init; }

    public CloudException(string message)
        : base(message)
    {
    }

    public CloudException(string message, Exception inner)
        : base(message, inner)
    {
    }
}

/// <param name="Cursor">Desde dónde pedir los cambios la próxima vez.</param>
/// <param name="Reset">
/// El cursor anterior caducó y esto es el listado completo: ya no se puede saber qué se borró.
/// </param>
public sealed record RemoteChanges(
    IReadOnlyList<RemoteNode> Changed, IReadOnlyList<string> RemovedIds, string Cursor, bool Reset = false);

/// <summary>Lo que hace falta para continuar una subida grande y seguir su avance.</summary>
/// <param name="ResumeUrl">Sesión de una subida anterior del mismo contenido, o null.</param>
/// <param name="SessionChanged">Recibe la sesión nueva para guardarla, o null si dejó de servir.</param>
/// <param name="Sent">Bytes que la nube ya confirmó.</param>
public sealed record UploadTransfer(string? ResumeUrl, Action<string?> SessionChanged, Action<long>? Sent = null);

/// <summary>La carpeta OmniSync y las de cada persona dentro de ella.</summary>
public interface ICloudFolders
{
    /// <summary>Espacio usado y total del OneDrive, en bytes.</summary>
    Task<(long Used, long Total)> GetQuotaAsync(CancellationToken cancellationToken);

    /// <summary>Identificador de la carpeta OmniSync; la crea si no existe.</summary>
    Task<string> EnsureAppFolderAsync(CancellationToken cancellationToken);

    Task<IReadOnlyList<RemoteNode>> ListFoldersAsync(string parentId, CancellationToken cancellationToken);

    /// <summary>La carpeta con ese nombre, sin distinguir mayúsculas; la crea si no existe.</summary>
    Task<RemoteNode> EnsureFolderAsync(string parentId, string name, CancellationToken cancellationToken);
}

/// <summary>
/// Operaciones sobre la nube. Las que cambian algo son condicionales: si la versión no coincide
/// o el nombre ya existe, lanzan <see cref="CloudException"/> sin hacer nada.
/// </summary>
public interface ICloudDrive
{
    Task<RemoteChanges> GetChangesAsync(string rootId, string? cursor, CancellationToken cancellationToken);

    Task<RemoteNode> CreateFolderAsync(string parentId, string name, CancellationToken cancellationToken);

    /// <param name="replaceETag">Null para un archivo nuevo, que no debe existir.</param>
    /// <summary>Abandona una subida a medias. Mientras exista, su nombre queda reservado.</summary>
    Task CancelUploadAsync(string url, CancellationToken cancellationToken);

    Task<RemoteNode> UploadAsync(
        string parentId, string name, Stream content, string? replaceETag, UploadTransfer? transfer, CancellationToken cancellationToken);

    /// <summary>
    /// Escribe desde la posición actual del destino: lo anterior ya se descargó. Si no se puede pedir
    /// solo el resto, vacía el destino y lo escribe entero.
    /// </summary>
    Task DownloadAsync(string id, Stream destination, CancellationToken cancellationToken);

    Task<RemoteNode> MoveAsync(string id, string newParentId, string newName, string? eTag, CancellationToken cancellationToken);

    Task<bool> HasChildrenAsync(string folderId, CancellationToken cancellationToken);

    /// <summary>
    /// Saca de la papelera de la nube; solo existe en cuentas personales. Si ya estaba fuera, no hace nada.
    /// Si su nombre estaba ocupado, OneDrive renombra al que lo ocupaba ("nombre(1)").
    /// </summary>
    Task RestoreAsync(string id, CancellationToken cancellationToken);

    /// <summary>El elemento con ese identificador, o null si ya no existe fuera de la papelera.</summary>
    Task<RemoteNode?> GetNodeAsync(string id, CancellationToken cancellationToken);

    /// <summary>Lo que hay con ese nombre dentro de la carpeta, o null.</summary>
    Task<RemoteNode?> FindChildAsync(string parentId, string name, CancellationToken cancellationToken);

    /// <summary>Si existe fuera de la papelera.</summary>
    Task<bool> IsLiveAsync(string id, CancellationToken cancellationToken);

    /// <summary>
    /// Borra para siempre algo que está fuera de la papelera (en la papelera no funciona). Solo al
    /// vaciar la Papelera de la aplicación.
    /// </summary>
    Task DestroyAsync(string id, CancellationToken cancellationToken);

    /// <summary>Envía a la papelera de la nube.</summary>
    Task RecycleAsync(string id, string? eTag, CancellationToken cancellationToken);
}
