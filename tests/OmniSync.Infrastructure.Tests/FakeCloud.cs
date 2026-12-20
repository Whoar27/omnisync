using OmniSync.Core.Sync;
using OmniSync.Infrastructure.Data;
using OmniSync.Infrastructure.Execution;

namespace OmniSync.Infrastructure.Tests;

/// <summary>Nube en memoria con las mismas condiciones que exige <see cref="ICloudDrive"/>.</summary>
internal sealed class FakeCloud : ICloudDrive, ICloudFolders
{
    public const string RootId = "raiz";

    private int _next;

    public Dictionary<string, RemoteNode> Nodes { get; } = [];

    public Dictionary<string, byte[]> Contents { get; } = [];

    public List<string> Recycled { get; } = [];

    /// <summary>Se ejecuta durante una descarga, para simular cortes o cambios simultáneos.</summary>
    public Action? DuringDownload { get; set; }

    public static FileContent Describe(byte[] bytes)
    {
        using var hash = new QuickXorHash();
        return new FileContent(bytes.Length, Convert.ToBase64String(hash.ComputeHash(bytes)));
    }

    public RemoteNode Add(string parentId, string name, byte[]? content = null)
    {
        var id = "n" + ++_next;
        var node = new RemoteNode(id, parentId, name, content is null ? ItemKind.Folder : ItemKind.File,
            content is null ? null : Describe(content), "v" + ++_next);
        Nodes[id] = node;
        if (content is not null)
        {
            Contents[id] = content;
        }

        return node;
    }

    public RemoteNode Change(string id, byte[] content)
    {
        Contents[id] = content;
        return Nodes[id] = Nodes[id] with { Content = Describe(content), ETag = "v" + ++_next };
    }

    public void Remove(string id)
    {
        foreach (var child in Nodes.Values.Where(n => n.ParentId == id).ToList())
        {
            Remove(child.Id);
        }

        Nodes.Remove(id);
        Contents.Remove(id);
    }

    private void RequireFree(string parentId, string name, string? except = null)
    {
        if (parentId != RootId && !Nodes.ContainsKey(parentId))
        {
            throw new CloudException("No existe la carpeta.");
        }

        if (Nodes.Values.Any(n => n.Id != except && n.ParentId == parentId && string.Equals(n.Name, name, StringComparison.OrdinalIgnoreCase)))
        {
            throw new CloudException("El nombre ya existe.");
        }
    }

    private RemoteNode Current(string id, string? eTag) =>
        Nodes.TryGetValue(id, out var node) && (eTag is null || node.ETag == eTag)
            ? node
            : throw new CloudException("La versión no coincide.");

    /// <summary>La próxima consulta dirá que el cursor caducó.</summary>
    public bool ExpireCursor { get; set; }

    private readonly Dictionary<string, HashSet<string>> _listed = [];
    private readonly Dictionary<string, HashSet<string>> _byCursor = [];

    public Task<RemoteChanges> GetChangesAsync(string rootId, string? cursor, CancellationToken cancellationToken)
    {
        var inside = Nodes.Values.Where(n => IsUnder(n, rootId)).ToList();
        var ids = inside.Select(n => n.Id).ToHashSet();
        // Cada equipo avanza con su propio cursor: lo que uno ve no se lo quita al otro.
        var removed = (cursor is not null && _byCursor.TryGetValue(cursor, out var seen) ? seen
            : _listed.TryGetValue(rootId, out var latest) ? latest : null)?.Except(ids).ToList() ?? [];
        _listed[rootId] = ids;
        var reset = ExpireCursor;
        ExpireCursor = false;
        var next = "c" + ++_next;
        _byCursor[next] = ids;
        return Task.FromResult(new RemoteChanges(inside, removed, next, reset));
    }

    private bool IsUnder(RemoteNode node, string rootId) =>
        node.ParentId == rootId || (Nodes.TryGetValue(node.ParentId, out var parent) && IsUnder(parent, rootId));

    public Task<(long Used, long Total)> GetQuotaAsync(CancellationToken cancellationToken) =>
        Task.FromResult((Contents.Values.Sum(c => (long)c.Length), 1_000_000L));

    public Task<string> EnsureAppFolderAsync(CancellationToken cancellationToken) => Task.FromResult(RootId);

    public Task<IReadOnlyList<RemoteNode>> ListFoldersAsync(string parentId, CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyList<RemoteNode>>(
            Nodes.Values.Where(n => n.ParentId == parentId && n.Kind == ItemKind.Folder).ToList());

    public Task<RemoteNode> EnsureFolderAsync(string parentId, string name, CancellationToken cancellationToken) =>
        Task.FromResult(
            Nodes.Values.FirstOrDefault(n => n.ParentId == parentId && string.Equals(n.Name, name, StringComparison.OrdinalIgnoreCase))
            ?? Add(parentId, name));

    public Task<RemoteNode> CreateFolderAsync(string parentId, string name, CancellationToken cancellationToken)
    {
        RequireFree(parentId, name);
        return Task.FromResult(Add(parentId, name));
    }

    /// <summary>Desde dónde se pidió la última descarga.</summary>
    public long ResumedAt { get; private set; }

    /// <summary>La próxima subida abre una sesión y se corta.</summary>
    public bool CutUpload { get; set; }

    /// <summary>La sesión que se pidió continuar en la última subida.</summary>
    public string? ResumedFrom { get; private set; }

    /// <summary>Subidas sin terminar: como en OneDrive, reservan su nombre.</summary>
    public Dictionary<string, string> OpenSessions { get; } = [];

    public Task CancelUploadAsync(string url, CancellationToken cancellationToken)
    {
        OpenSessions.Remove(url);
        return Task.CompletedTask;
    }

    public Task<RemoteNode> UploadAsync(
        string parentId, string name, Stream content, string? replaceETag, UploadTransfer? transfer, CancellationToken cancellationToken)
    {
        ResumedFrom = transfer?.ResumeUrl;
        var key = $"{parentId}/{name}".ToUpperInvariant();
        if (OpenSessions.Any(s => s.Value == key && s.Key != transfer?.ResumeUrl))
        {
            throw new CloudException("El nombre está reservado por otra subida (409).");
        }

        if (CutUpload)
        {
            CutUpload = false;
            OpenSessions["https://subidas.example/sesion"] = key;
            transfer?.SessionChanged("https://subidas.example/sesion");
            throw new CloudException("Se cortó la subida.");
        }

        OpenSessions.Remove(transfer?.ResumeUrl ?? "");

        using var memory = new MemoryStream();
        content.CopyTo(memory);
        if (replaceETag is null)
        {
            RequireFree(parentId, name);
            return Task.FromResult(Add(parentId, name, memory.ToArray()));
        }

        var existing = Nodes.Values.SingleOrDefault(n => n.ParentId == parentId && n.Name == name);
        Current(existing?.Id ?? "", replaceETag);
        return Task.FromResult(Change(existing!.Id, memory.ToArray()));
    }

    public async Task DownloadAsync(string id, Stream destination, CancellationToken cancellationToken)
    {
        var bytes = Contents[id];
        ResumedAt = destination.Position;
        var from = (int)destination.Position;
        var middle = Math.Max(from, bytes.Length / 2);
        await destination.WriteAsync(bytes.AsMemory(from, middle - from), cancellationToken);
        DuringDownload?.Invoke();
        await destination.WriteAsync(bytes.AsMemory(middle), cancellationToken);
    }

    public Task<RemoteNode> MoveAsync(string id, string newParentId, string newName, string? eTag, CancellationToken cancellationToken)
    {
        var node = Current(id, eTag);
        RequireFree(newParentId, newName, id);
        return Task.FromResult(Nodes[id] = node with { ParentId = newParentId, Name = newName, ETag = "v" + ++_next });
    }

    public Task<bool> HasChildrenAsync(string folderId, CancellationToken cancellationToken) =>
        Task.FromResult(Nodes.Values.Any(n => n.ParentId == folderId));

    private readonly Dictionary<string, (RemoteNode Node, byte[]? Content)> _bin = [];

    /// <summary>Como si se hubiera vaciado de la papelera.</summary>
    public void Purge(string id) => _bin.Remove(id);

    public bool InBin(string id) => _bin.ContainsKey(id);

    public Task<RemoteNode?> FindChildAsync(string parentId, string name, CancellationToken cancellationToken) =>
        Task.FromResult(Nodes.Values.FirstOrDefault(
            n => n.ParentId == parentId && string.Equals(n.Name, name, StringComparison.OrdinalIgnoreCase)));

    public Task<RemoteNode?> GetNodeAsync(string id, CancellationToken cancellationToken) =>
        Task.FromResult(Nodes.TryGetValue(id, out var node) ? node : null);

    public Task<bool> IsLiveAsync(string id, CancellationToken cancellationToken) => Task.FromResult(Nodes.ContainsKey(id));

    /// <summary>Como una cuenta personal sin la operación de borrar para siempre.</summary>
    public bool DestroyUnsupported { get; set; }

    public int Destroys { get; private set; }

    public Task DestroyAsync(string id, CancellationToken cancellationToken)
    {
        Destroys++;
        if (DestroyUnsupported)
        {
            throw new CloudException("No disponible.") { Unsupported = true };
        }

        if (!Nodes.ContainsKey(id))
        {
            throw new CloudException("No existe.");
        }

        Nodes.Remove(id);
        Contents.Remove(id);
        return Task.CompletedTask;
    }

    public Task RestoreAsync(string id, CancellationToken cancellationToken)
    {
        if (Nodes.ContainsKey(id))
        {
            return Task.CompletedTask; // Ya estaba fuera de la papelera.
        }

        if (!_bin.TryGetValue(id, out var item))
        {
            throw new CloudException("Ya no está en la papelera.") { Missing = true };
        }

        // Como OneDrive: si el nombre está ocupado, el que lo ocupaba pasa a llamarse "nombre(1)".
        var occupant = Nodes.Values.FirstOrDefault(
            n => n.ParentId == item.Node.ParentId && string.Equals(n.Name, item.Node.Name, StringComparison.OrdinalIgnoreCase));
        if (occupant is not null)
        {
            var dot = occupant.Name.LastIndexOf('.');
            var renamed = dot <= 0 ? occupant.Name + "(1)" : occupant.Name[..dot] + "(1)" + occupant.Name[dot..];
            Nodes[occupant.Id] = occupant with { Name = renamed, ETag = "v" + ++_next };
        }

        _bin.Remove(id);
        Nodes[id] = item.Node with { ETag = "v" + ++_next };
        if (item.Content is not null)
        {
            Contents[id] = item.Content;
        }

        return Task.CompletedTask;
    }

    public Task RecycleAsync(string id, string? eTag, CancellationToken cancellationToken)
    {
        var node = Current(id, eTag);
        _bin[id] = (node, Contents.GetValueOrDefault(id));
        Recycled.Add(node.Name);
        Remove(id);
        return Task.CompletedTask;
    }
}
