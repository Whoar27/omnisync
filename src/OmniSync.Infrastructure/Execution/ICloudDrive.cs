using OmniSync.Infrastructure.Data;

namespace OmniSync.Infrastructure.Execution;

/// <summary>La nube no está como se esperaba o rechazó la operación. Se vuelve a planificar.</summary>
public sealed class CloudException : Exception
{
    public CloudException()
    {
    }

    public CloudException(string message)
        : base(message)
    {
    }

    public CloudException(string message, Exception inner)
        : base(message, inner)
    {
    }
}

/// <summary>
/// Operaciones sobre la nube. Las que cambian algo son condicionales: si la versión no coincide
/// o el nombre ya existe, lanzan <see cref="CloudException"/> sin hacer nada.
/// </summary>
public interface ICloudDrive
{
    Task<RemoteNode> CreateFolderAsync(string parentId, string name, CancellationToken cancellationToken);

    /// <param name="replaceETag">Null para un archivo nuevo, que no debe existir.</param>
    Task<RemoteNode> UploadAsync(string parentId, string name, Stream content, string? replaceETag, CancellationToken cancellationToken);

    Task DownloadAsync(string id, Stream destination, CancellationToken cancellationToken);

    Task<RemoteNode> MoveAsync(string id, string newParentId, string newName, string? eTag, CancellationToken cancellationToken);

    Task<bool> HasChildrenAsync(string folderId, CancellationToken cancellationToken);

    /// <summary>Envía a la papelera de la nube.</summary>
    Task RecycleAsync(string id, string? eTag, CancellationToken cancellationToken);
}
