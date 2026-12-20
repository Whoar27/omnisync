// Programa de apoyo para las pruebas: sincroniza y se queda parado a mitad de una transferencia,
// para que la prueba lo mate como si se hubiera ido la luz.
using System.Text;
using OmniSync.Core.Sync;
using OmniSync.Infrastructure.Data;
using OmniSync.Infrastructure.Execution;

if (args is not [var root, var database, var remoteId, var cloudText, var signal])
{
    Console.WriteLine("Uso: <carpeta> <base de datos> <id remoto> <texto en la nube> <archivo de aviso>");
    return 2;
}

var bytes = Encoding.UTF8.GetBytes(cloudText);
using var hash = new QuickXorHash();
var node = new RemoteNode(
    remoteId, "raiz", "a.txt", ItemKind.File, new FileContent(bytes.Length, Convert.ToBase64String(hash.ComputeHash(bytes))), "nueva");

using var store = SyncStore.Open(database);
var cloud = new HangingCloud(node, bytes, signal);
var runner = new SyncRunner(store, cloud, new NoRecycleBin(), new SyncPairContext("par", root, "raiz"), "PC1");
await runner.RunAsync();
return 1; // No debería llegar aquí.

internal sealed class NoRecycleBin : IRecycleBin
{
    public bool TryRecycle(string path) => false;
}

internal sealed class HangingCloud(RemoteNode node, byte[] bytes, string signal) : ICloudDrive
{
    public Task<RemoteChanges> GetChangesAsync(string rootId, string? cursor, CancellationToken cancellationToken) =>
        Task.FromResult(new RemoteChanges([node], [], "cursor"));

    public Task DownloadAsync(string id, Stream destination, CancellationToken cancellationToken)
    {
        destination.Write(bytes, 0, bytes.Length / 2);
        destination.Flush();
        return Hang();
    }

    public Task RestoreAsync(string id, CancellationToken cancellationToken) => Task.CompletedTask;

    public Task<RemoteNode?> GetNodeAsync(string id, CancellationToken cancellationToken) =>
        Task.FromResult<RemoteNode?>(null);

    public Task<RemoteNode?> FindChildAsync(string parentId, string name, CancellationToken cancellationToken) =>
        Task.FromResult<RemoteNode?>(null);

    public Task<bool> IsLiveAsync(string id, CancellationToken cancellationToken) => Task.FromResult(true);

    public Task DestroyAsync(string id, CancellationToken cancellationToken) => Task.CompletedTask;

    public Task CancelUploadAsync(string url, CancellationToken cancellationToken) => Task.CompletedTask;

    public async Task<RemoteNode> UploadAsync(
        string parentId, string name, Stream content, string? replaceETag, UploadTransfer? transfer, CancellationToken cancellationToken)
    {
        await content.CopyToAsync(Stream.Null, cancellationToken);
        await Hang();
        return node;
    }

    public Task<RemoteNode> CreateFolderAsync(string parentId, string name, CancellationToken cancellationToken) =>
        throw new NotSupportedException();

    public Task<RemoteNode> MoveAsync(string id, string newParentId, string newName, string? eTag, CancellationToken cancellationToken) =>
        throw new NotSupportedException();

    public Task<bool> HasChildrenAsync(string folderId, CancellationToken cancellationToken) => throw new NotSupportedException();

    public Task RecycleAsync(string id, string? eTag, CancellationToken cancellationToken) => throw new NotSupportedException();

    private async Task Hang()
    {
        await File.WriteAllTextAsync(signal, "listo");
        await Task.Delay(Timeout.Infinite);
    }
}
