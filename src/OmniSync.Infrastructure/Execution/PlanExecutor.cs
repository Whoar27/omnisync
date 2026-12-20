using OmniSync.Core.Sync;
using OmniSync.Core.Trash;
using OmniSync.Infrastructure.Data;
using OmniSync.Infrastructure.Local;

namespace OmniSync.Infrastructure.Execution;

/// <param name="PersonFolderId">
/// La carpeta de la persona en la nube. Si se da, lo borrado no va a la papelera de OneDrive sino a la carpeta
/// <c>.omnisync-papelera</c> de esa persona, de donde se puede devolver sin depender de OneDrive.
/// </param>
/// <param name="FolderName">Nombre de la carpeta sincronizada, para ordenar su papelera.</param>
public sealed record SyncPairContext(
    string Id, string LocalRoot, string RemoteRootId, string? PersonFolderId = null, string FolderName = "");

public sealed record ExecutionResult(int Done, IReadOnlyList<SyncIssue> Skipped);

/// <summary>
/// Lleva a cabo un plan. Cada operación se anota antes de empezar, vuelve a comprobar que todo siga
/// como se vio al planificar y solo cambia la base cuando terminó bien.
/// </summary>
/// <param name="progress">Avisa antes (false) y después (true) de cada operación que sale bien.</param>
/// <param name="percent">Avance de las transferencias grandes, de 0 a 100.</param>
public sealed class PlanExecutor(
    SyncStore store,
    ICloudDrive cloud,
    IRecycleBin recycleBin,
    SyncPairContext pair,
    Action<SyncOperation, bool>? progress = null,
    Action<SyncOperation, int>? percent = null)
{
    private const string OldSuffix = ".omnisync-old";

    // Por debajo de esto termina antes de que dé tiempo a leer un porcentaje.
    public const long PercentFrom = 8 * 1024 * 1024;

    private sealed class ChangedException(string message) : Exception(message);

    /// <summary>
    /// Cancela las subidas a medias que ya no se van a continuar: el archivo se renombró, se borró o
    /// cambió. Si se quedan, OneDrive no deja usar su nombre.
    /// </summary>
    public async Task CancelAbandonedUploadsAsync(SyncPlan plan, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(plan);

        foreach (var session in store.GetUploadSessions(pair.Id))
        {
            var wanted = plan.Operations.Any(o => o.Type == OperationType.Upload
                && string.Equals(o.Path, session.Path, StringComparison.OrdinalIgnoreCase)
                && o.Local?.Content == session.Content);
            if (wanted)
            {
                continue;
            }

            try
            {
                await cloud.CancelUploadAsync(session.Url, cancellationToken);
                store.ForgetUploadSession(pair.Id, session.Path);
            }
            catch (CloudException)
            {
                // Se intenta de nuevo en el próximo ciclo.
            }
        }
    }

    public async Task<ExecutionResult> ExecuteAsync(SyncPlan plan, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(plan);

        var (_, remote) = store.GetRemoteItems(pair.Id, pair.RemoteRootId);
        var ids = remote.ToDictionary(i => i.Path, i => i.RemoteId, StringComparer.OrdinalIgnoreCase);
        var skipped = new List<SyncIssue>();
        var done = 0;

        foreach (var operation in plan.Operations)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var journal = store.Begin(pair.Id, operation);
            try
            {
                progress?.Invoke(operation, false);
                await RunAsync(journal, operation, ids, cancellationToken);
                done++;
                progress?.Invoke(operation, true);
            }
            catch (Exception error) when (error is ChangedException or CloudException or IOException or UnauthorizedAccessException)
            {
                // Los temporales propios se limpian; la siguiente ronda vuelve a decidir.
                CleanUp(journal, operation);
                store.Abandon(journal);
                skipped.Add(new SyncIssue(operation.Path, error.Message));
            }
        }

        return new ExecutionResult(done, skipped);
    }

    /// <summary>Se llama al arrancar, antes de planificar.</summary>
    public void Recover()
    {
        foreach (var pending in store.Pending(pair.Id))
        {
            CleanUp(pending.Id, new SyncOperation(pending.Type, pending.Path, pending.NewPath));
            store.Abandon(pending.Id);
        }
    }

    /// <summary>
    /// Devuelve a la vista cualquier versión local apartada que no haya llegado a comprobarse. Las
    /// descargas a medias se quedan para continuarlas.
    /// </summary>
    private void CleanUp(long journal, SyncOperation operation)
    {
        if (operation.Type is not (OperationType.Download or OperationType.KeepBoth))
        {
            return;
        }

        var target = Full(operation.Path);
        if (!Directory.Exists(Path.GetDirectoryName(target)))
        {
            return;
        }

        var old = Temporary(target, journal, OldSuffix);
        if (File.Exists(old))
        {
            File.Move(old, Path.Exists(target) ? FreeName(target, "recuperado") : target);
        }
    }

    private async Task RunAsync(long journal, SyncOperation op, Dictionary<string, string> ids, CancellationToken token)
    {
        switch (op.Type)
        {
            case OperationType.CreateLocalFolder:
            {
                var full = Full(op.Path);
                Require(!File.Exists(full), "Ahora hay un archivo con ese nombre.");
                Directory.CreateDirectory(full);
                Confirm(journal, op, new BaseItem(op.Path, ItemKind.Folder, op.Remote!.RemoteId, FileIdentity.TryGet(full)));
                break;
            }

            case OperationType.CreateRemoteFolder:
            {
                var full = Full(op.Path);
                Require(Directory.Exists(full), "La carpeta local ya no existe.");
                var node = await cloud.CreateFolderAsync(ParentId(op.Path, ids), Name(op.Path), token);
                ids[op.Path] = node.Id;
                Confirm(journal, op, new BaseItem(op.Path, ItemKind.Folder, node.Id, FileIdentity.TryGet(full)), node);
                break;
            }

            case OperationType.Upload:
            {
                var full = Full(op.Path);
                RemoteNode node;

                // Mientras está abierto así, nadie puede escribir en él.
                await using (var stream = new FileStream(full, FileMode.Open, FileAccess.Read, FileShare.Read))
                {
                    Require(Hash(stream) == op.Local!.Content, "El archivo cambió desde que se planificó.");
                    stream.Position = 0;
                    var parent = ParentId(op.Path, ids);
                    var content = op.Local!.Content!.Value;

                    // Solo se continúa una subida anterior del mismo contenido hacia el mismo destino.
                    var target = $"{parent}|{op.Remote?.ETag}";
                    var transfer = new UploadTransfer(
                        store.GetUploadSession(pair.Id, op.Path, content, target),
                        url =>
                        {
                            if (url is null)
                            {
                                store.ForgetUploadSession(pair.Id, op.Path);
                            }
                            else
                            {
                                store.SaveUploadSession(pair.Id, op.Path, content, target, url);
                            }
                        },
                        Percent(op, content.Size));
                    node = await cloud.UploadAsync(parent, Name(op.Path), stream, op.Remote?.ETag, transfer, token);
                }

                store.ForgetUploadSession(pair.Id, op.Path);
                Require(node.Content == op.Local.Content, "La nube no recibió el mismo contenido.");
                ids[op.Path] = node.Id;
                Confirm(journal, op, new BaseItem(op.Path, ItemKind.File, node.Id, FileIdentity.TryGet(full), node.Content), node);
                break;
            }

            case OperationType.Download:
            {
                var full = Full(op.Path);
                var part = await DownloadAsync(op, full, token);
                Replace(journal, part, full, op.Local?.Content);
                Confirm(journal, op, new BaseItem(op.Path, ItemKind.File, op.Remote!.RemoteId, FileIdentity.TryGet(full), op.Remote.Content));
                break;
            }

            case OperationType.KeepBoth:
            {
                var full = Full(op.Path);
                var copy = Full(op.NewPath!);
                var part = await DownloadAsync(op, full, token);
                Require(FileHasher.TryRead(full) == op.Local!.Content, "El archivo cambió desde que se planificó.");
                File.Move(full, copy);
                File.Move(part, full);
                Confirm(journal, op, new BaseItem(op.Path, ItemKind.File, op.Remote!.RemoteId, FileIdentity.TryGet(full), op.Remote.Content));
                break;
            }

            case OperationType.MoveLocal:
            {
                var (from, to) = (Full(op.Path), Full(op.NewPath!));
                Require(string.Equals(from, to, StringComparison.OrdinalIgnoreCase) || !Path.Exists(to), "El destino ya está ocupado.");
                if (Directory.Exists(from))
                {
                    MoveFolder(from, to);
                }
                else
                {
                    File.Move(from, to);
                }

                if (op.Base is null)
                {
                    store.Abandon(journal);
                }
                else
                {
                    store.CompleteMove(journal, pair.Id, op.Base.Path, op.NewPath!);
                }

                break;
            }

            case OperationType.MoveRemote:
            {
                var node = await cloud.MoveAsync(
                    op.Remote!.RemoteId, ParentId(op.NewPath!, ids), Name(op.NewPath!), op.Remote.ETag, token);
                ids.Remove(op.Path);
                ids[op.NewPath!] = node.Id;
                store.CompleteMove(journal, pair.Id, op.Base!.Path, op.NewPath!, node);
                break;
            }

            case OperationType.RecycleLocal:
            {
                var full = Full(op.Path);
                if (op.Base!.Kind == ItemKind.Folder)
                {
                    Require(
                        Directory.EnumerateFileSystemEntries(full).All(e => SyncPlanner.IsIgnoredName(Path.GetFileName(e))),
                        "La carpeta ya no está vacía.");
                }
                else
                {
                    Require(FileHasher.TryRead(full) == op.Local!.Content, "El archivo cambió desde que se planificó.");
                }

                Require(recycleBin.TryRecycle(full), "No se pudo enviar a la Papelera de reciclaje.");
                Confirm(journal, op, null);
                break;
            }

            case OperationType.RecycleRemote:
            {
                Require(!Path.Exists(Full(op.Base!.Path)), "Volvió a aparecer en el equipo.");
                if (op.Base.Kind == ItemKind.Folder)
                {
                    Require(!await cloud.HasChildrenAsync(op.Remote!.RemoteId, token), "La carpeta en la nube ya no está vacía.");
                }

                if (pair.PersonFolderId is not null && op.Base!.Kind == ItemKind.File)
                {
                    await MoveToTrashAsync(op, token);
                }
                else
                {
                    await cloud.RecycleAsync(op.Remote!.RemoteId, op.Remote.ETag, token);
                }

                store.Complete(journal, pair.Id, op.Base.Path, null, remoteRemovedId: op.Remote!.RemoteId);
                break;
            }

            case OperationType.RecordBase:
                Confirm(journal, op, new BaseItem(
                    op.Path, op.Local!.Kind, op.Remote!.RemoteId, op.Local.LocalId, op.Local.Content));
                break;

            case OperationType.UpdateBasePath:
                Confirm(journal, op, op.Base! with { Path = op.NewPath! });
                break;

            case OperationType.ForgetBase:
                Confirm(journal, op, null);
                break;

            default:
                throw new InvalidOperationException($"Operación desconocida: {op.Type}");
        }
    }

    /// <summary>
    /// Mueve el archivo a la papelera de la persona, conservando la ruta que tenía. Es un movimiento
    /// condicionado a la versión: si el archivo cambió, no se mueve. Lo único que se crea son carpetas.
    /// </summary>
    private async Task MoveToTrashAsync(SyncOperation op, CancellationToken token)
    {
        var parent = pair.PersonFolderId!;
        foreach (var segment in TrashRules.CloudSegments(pair.FolderName, op.Base!.Path))
        {
            parent = await EnsureFolderAsync(parent, segment, token);
        }

        var leaf = op.Base.Path.Split('/')[^1];
        for (var attempt = 0; ; attempt++)
        {
            var name = TrashRules.CloudName(leaf, DateTimeOffset.UtcNow, attempt);
            if (await cloud.FindChildAsync(parent, name, token) is not null)
            {
                continue; // Ya hay otro borrado con ese nombre.
            }

            try
            {
                await cloud.MoveAsync(op.Remote!.RemoteId, parent, name, op.Remote.ETag, token);
                return;
            }
            catch (CloudException)
            {
                // Si alguien ocupó el nombre justo ahora, se prueba con el siguiente; si no, es otro motivo.
                if (attempt >= 5 || await cloud.FindChildAsync(parent, name, token) is null)
                {
                    throw;
                }
            }
        }
    }

    private async Task<string> EnsureFolderAsync(string parent, string name, CancellationToken token)
    {
        if (await cloud.FindChildAsync(parent, name, token) is { } found)
        {
            return found.Kind == ItemKind.Folder ? found.Id : throw new CloudException($"«{name}» no es una carpeta.");
        }

        try
        {
            return (await cloud.CreateFolderAsync(parent, name, token)).Id;
        }
        catch (CloudException)
        {
            // Otro equipo la creó a la vez.
            return (await cloud.FindChildAsync(parent, name, token))?.Id ?? throw new CloudException($"No se pudo crear «{name}».");
        }
    }

    private void Confirm(long journal, SyncOperation op, BaseItem? saved, RemoteNode? remote = null) =>
        store.Complete(journal, pair.Id, op.Base?.Path, saved, remote);

    private async Task<string> DownloadAsync(SyncOperation op, string target, CancellationToken token)
    {
        var expected = op.Remote!.Content
            ?? throw new ChangedException("La nube todavía no da la huella de ese archivo.");
        var part = PartialDownload.PathFor(target, expected);
        PartialDownload.RemoveOtherVersions(target, part);

        var complete = false;
        await using (var stream = new FileStream(part, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None))
        {
            // Se continúa desde lo que ya hay; si sobra, no es de fiar.
            if (stream.Length > expected.Size)
            {
                stream.SetLength(0);
            }

            stream.Position = stream.Length;
            if (stream.Position < expected.Size || expected.Size == 0)
            {
                var report = Percent(op, expected.Size);
                if (stream.Position > 0)
                {
                    report?.Invoke(stream.Position);
                }

                await cloud.DownloadAsync(
                    op.Remote.RemoteId, report is null ? stream : new ProgressStream(stream, report), token);
            }

            stream.Flush(flushToDisk: true);
            stream.Position = 0;

            // Se comprueba el archivo entero, no solo el último tramo.
            complete = Hash(stream) == expected;
        }

        if (!complete)
        {
            // Lo que llegó de menos se conserva para continuar; lo que está mal se descarta.
            if (new FileInfo(part).Length >= expected.Size)
            {
                File.Delete(part);
            }

            throw new ChangedException("La descarga llegó incompleta o distinta.");
        }

        return part;
    }

    private Action<long>? Percent(SyncOperation op, long size)
    {
        if (percent is null || size < PercentFrom)
        {
            return null;
        }

        var last = -1;
        return done =>
        {
            var value = (int)Math.Min(100, done * 100 / size);
            if (value != last)
            {
                percent(op, last = value);
            }
        };
    }

    /// <summary>
    /// Sustituye el archivo de una vez. La versión anterior va a la papelera; si alguien la cambió en
    /// el último instante o no hay papelera, se queda junto al archivo.
    /// </summary>
    private void Replace(long journal, string part, string target, FileContent? expected)
    {
        if (expected is null)
        {
            File.Move(part, target); // Falla si apareció algo con ese nombre.
            return;
        }

        Require(FileHasher.TryRead(target) == expected, "El archivo cambió desde que se planificó.");
        var old = Temporary(target, journal, OldSuffix);
        File.Replace(part, target, old);

        var unchanged = FileHasher.TryRead(old) == expected;

        // Con un nombre reconocible, para poder restaurarla desde la papelera.
        var kept = FreeName(target, unchanged ? "anterior" : "recuperado");
        File.Move(old, kept);
        if (unchanged)
        {
            recycleBin.TryRecycle(kept); // Si falla, la copia se conserva y se sincroniza.
        }
    }

    private static void MoveFolder(string from, string to)
    {
        if (!string.Equals(from, to, StringComparison.OrdinalIgnoreCase))
        {
            Directory.Move(from, to);
            return;
        }

        // Windows no permite cambiar solo las mayúsculas de una carpeta en un paso.
        var middle = from + "." + Guid.NewGuid().ToString("N");
        Directory.Move(from, middle);
        Directory.Move(middle, to);
    }

    private static string Temporary(string target, long journal, string suffix) => $"{target}.{journal}{suffix}";

    private static string FreeName(string target, string label)
    {
        var folder = Path.GetDirectoryName(target)!;
        var (stem, extension) = (Path.GetFileNameWithoutExtension(target), Path.GetExtension(target));
        var candidate = Path.Combine(folder, $"{stem}-{label}{extension}");
        for (var number = 2; Path.Exists(candidate); number++)
        {
            candidate = Path.Combine(folder, $"{stem}-{label}-{number}{extension}");
        }

        return candidate;
    }

    private static FileContent Hash(Stream stream)
    {
        using var hash = new QuickXorHash();
        var value = Convert.ToBase64String(hash.ComputeHash(stream));
        return new FileContent(stream.Length, value);
    }

    private static void Require(bool condition, string reason)
    {
        if (!condition)
        {
            throw new ChangedException(reason);
        }
    }

    private string Full(string relative)
    {
        var root = Path.GetFullPath(pair.LocalRoot);
        var full = Path.GetFullPath(Path.Combine(root, relative));
        Require(full.StartsWith(Path.TrimEndingDirectorySeparator(root) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase),
            "La ruta sale de la carpeta sincronizada.");
        return full;
    }

    private static string Name(string path) => path[(path.LastIndexOf('/') + 1)..];

    private string ParentId(string path, Dictionary<string, string> ids)
    {
        var slash = path.LastIndexOf('/');
        if (slash < 0)
        {
            return pair.RemoteRootId;
        }

        Require(ids.TryGetValue(path[..slash], out var id), "Aún no existe la carpeta de destino en la nube.");
        return id!;
    }
}
