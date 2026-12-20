using System.Globalization;
using OmniSync.Core.Setup;
using OmniSync.Core.Sync;
using OmniSync.Core.Trash;
using OmniSync.Infrastructure.Data;
using OmniSync.Infrastructure.Execution;
using OmniSync.Infrastructure.Local;

namespace OmniSync.Infrastructure.Engine;

public enum FolderState
{
    Waiting,
    Syncing,
    UpToDate,
    NeedsConfirmation,
    Problem,
}

public sealed record FolderStatus(
    SyncFolder Folder,
    FolderState State,
    string? Message = null,
    DateTimeOffset? LastSync = null,
    IReadOnlyList<string>? HeldDeletions = null,
    string? Detail = null,
    string? LastChange = null);

/// <summary>El archivo que viaja ahora. Percent es null si es demasiado pequeño para medirlo.</summary>
/// <param name="Number">Cuál es, contando desde 1, de las <paramref name="Count"/> de esta carpeta.</param>
public sealed record Transfer(
    string Folder, OperationType Type, string Path, int? Percent, int Number = 1, int Count = 1);

/// <summary>Cómo estaba un archivo cuando quedó igual en los dos lados.</summary>
public sealed record SyncedFile(long Size, long ModifiedTicks);

/// <param name="Location">La carpeta donde estaba, empezando por la sincronizada.</param>
/// <param name="Files">Archivos que iban dentro, si es una carpeta.</param>
/// <param name="NewName">Con qué nombre volverá, si el suyo está ocupado.</param>
/// <param name="Parents">Carpetas borradas que hay que recuperar para ponerlo en su sitio.</param>
/// <param name="Synced">False si esa carpeta ya no se sincroniza aquí: no se descargará.</param>
public sealed record RestorePreview(
    string Name, bool IsFolder, string Location, int Files, string? NewName, int Parents, bool Synced);

/// <param name="Failed">Cosas de dentro que no se pudieron restaurar.</param>
/// <param name="NewName">El nombre que recibió, si no pudo conservar el suyo.</param>
public sealed record RestoreResult(int Failed, string? NewName, string? FirstFailure = null);

/// <param name="KeptLocal">Copias que siguen en la Papelera de Windows por no ser identificables.</param>
public sealed record EmptyResult(int Removed, int Failed, int KeptLocal, string? FirstFailure, bool Unsupported = false);

/// <summary>Carpetas protegidas en este equipo.</summary>
public sealed record FolderLimits(IReadOnlyList<string> System, IReadOnlyList<string> Containers);

/// <summary>
/// Las carpetas configuradas y su sincronización. Todo lo que toca el estado pasa por un turno único,
/// así que la interfaz puede llamar mientras se sincroniza.
/// </summary>
public sealed class SyncService(
    ConfigStore configStore,
    SyncStore store,
    ICloudDrive cloud,
    ICloudFolders folders,
    IRecycleBin recycleBin,
    FolderLimits limits,
    string deviceName,
    IRecycledFiles? recycled = null) : IDisposable
{
    private const int ActivityShown = 100;

    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly SemaphoreSlim _restoring = new(1, 1); // Una restauración cada vez.
    private readonly Dictionary<string, FolderStatus> _status = [];
    private readonly Dictionary<string, IReadOnlyList<string>> _heldIds = [];
    private readonly Dictionary<string, HashSet<string>> _approved = [];
    private readonly Lock _statusLock = new();
    private readonly HashSet<string> _swept = [];

    // Por carpeta: rutas sincronizadas. Las carpetas van sin datos.
    private readonly Dictionary<string, Dictionary<string, SyncedFile?>> _synced = [];
    private readonly Dictionary<string, Dictionary<string, string>> _ids = []; // Carpeta sincronizada, ruta, id en la nube.
    private readonly List<ActivityEntry> _activity = [.. store.GetActivity(ActivityShown)];

    private readonly List<ActivityEntry> _deletions = [.. store.GetDeletions(int.MaxValue)];

    private string? _work;
    private (int Done, int Total) _workProgress;

    public event EventHandler? Changed;

    /// <summary>Lo que se está haciendo en la Papelera ahora mismo, o null.</summary>
    public (string? Text, int Done, int Total) TrashWork
    {
        get
        {
            lock (_statusLock)
            {
                return (_work, _workProgress.Done, _workProgress.Total);
            }
        }
    }

    private void SetWork(string? text, int done = 0, int total = 0)
    {
        lock (_statusLock)
        {
            (_work, _workProgress) = (text, (done, total));
        }

        Changed?.Invoke(this, EventArgs.Empty);
    }

    public AppConfig Config { get; private set; } = configStore.Load();

    public IReadOnlyList<FolderStatus> Status
    {
        get
        {
            lock (_statusLock)
            {
                return Config.Folders
                    .Select(f => _status.TryGetValue(f.Id, out var s) ? s : new FolderStatus(f, FolderState.Waiting))
                    .ToList();
            }
        }
    }

    /// <summary>Lo último que se hizo, de lo más reciente a lo más antiguo.</summary>
    public IReadOnlyList<ActivityEntry> Activity
    {
        get
        {
            lock (_statusLock)
            {
                return [.. _activity];
            }
        }
    }

    private Transfer? _transfer;

    public Transfer? CurrentTransfer
    {
        get
        {
            lock (_statusLock)
            {
                return _transfer;
            }
        }
    }

    private void SetTransfer(Transfer? transfer)
    {
        lock (_statusLock)
        {
            _transfer = transfer;
        }
    }

    /// <summary>
    /// Si ese archivo o carpeta está igual en la nube, según la última sincronización. Null si todavía
    /// no se ha sincronizado desde que se abrió el programa.
    /// </summary>
    public bool? IsSynced(string folderId, string path, long size, long modifiedTicks)
    {
        ArgumentNullException.ThrowIfNull(path);

        lock (_statusLock)
        {
            if (!_synced.TryGetValue(folderId, out var items))
            {
                return null;
            }

            return items.TryGetValue(path.Replace('\\', '/'), out var file)
                && (file is null || (file.Size == size && file.ModifiedTicks == modifiedTicks));
        }
    }

    /// <summary>Lo borrado que se sincronizó, de lo más reciente a lo más antiguo.</summary>
    public IReadOnlyList<ActivityEntry> Deletions
    {
        get
        {
            lock (_statusLock)
            {
                return [.. _deletions];
            }
        }
    }

    /// <summary>De cada borrado que iba dentro de una carpeta borrada, el borrado de esa carpeta.</summary>
    public static IReadOnlyDictionary<long, long> TrashParents(IReadOnlyList<ActivityEntry> deletions) =>
        TrashRules.Parents(deletions.Select(d => new Deleted(d.Id, d.Folder, d.Path)).ToList());

    /// <summary>Lo que va a pasar si se restaura, para preguntar antes.</summary>
    public RestorePreview PreviewRestore(ActivityEntry entry)
    {
        ArgumentNullException.ThrowIfNull(entry);

        var (ancestors, inside) = Related(entry);
        var path = entry.Path.TrimEnd('/');
        var cut = path.LastIndexOf('/');
        var isFolder = entry.Path.EndsWith('/');

        // Una carpeta que ya volvió está en su sitio: no hay nombre que cambiar.
        var newName = IsBack(entry) ? null : NameIfOccupied(entry);
        return new RestorePreview(
            path[(cut + 1)..],
            isFolder,
            cut < 0 ? entry.Folder : $"{entry.Folder}/{path[..cut]}",
            inside.Count(d => !d.Path.EndsWith('/')),
            newName,
            ancestors.Count(a => !IsBack(a)),
            Config.Folders.Any(f => f.Name == entry.Folder));
    }

    /// <summary>
    /// Devuelve lo borrado a su ubicación original. En OneDrive sale de su papelera. En el equipo, si la
    /// copia sigue en la Papelera de Windows y es idéntica, se copia de ahí en vez de descargarla. Si
    /// OneDrive ya no lo tiene pero el equipo sí, se recupera del equipo y se vuelve a subir.
    /// De una carpeta se restaura todo; de algo que iba dentro, además las carpetas que lo contenían.
    /// Nunca reemplaza: si el nombre está ocupado, lo restaurado recibe otro.
    /// </summary>
    public async Task<RestoreResult> RestoreAsync(ActivityEntry entry, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(entry);

        SetWork("Esperando…");
        await _restoring.WaitAsync(cancellationToken);
        var copies = new Dictionary<long, string>();
        try
        {
            SetWork("Restaurando…");
            return await RestoreNowAsync(entry, copies, cancellationToken);
        }
        finally
        {
            SetWork(null);
            // Solo quedan copias hechas aquí que no llegaron a usarse; el original sigue en la Papelera.
            foreach (var copy in copies.Values)
            {
                TryDelete(copy);
            }

            _restoring.Release();
        }
    }

    /// <summary>
    /// Borra para siempre lo que lista la Papelera de la aplicación, y nada más: en OneDrive esos
    /// elementos, y en este equipo sus copias idénticas de la Papelera de Windows. OneDrive no deja
    /// borrar para siempre desde su papelera, así que cada elemento sale primero de ella y se borra
    /// ya fuera; mientras tanto la sincronización espera, para que no llegue a descargarlo.
    /// </summary>
    public async Task<EmptyResult> EmptyTrashAsync(CancellationToken cancellationToken)
    {
        SetWork("Esperando a que termine la sincronización…");
        try
        {
            await _restoring.WaitAsync(cancellationToken);
            try
            {
                EmptyResult? result = null;
                await LockedAsync(async () => result = await EmptyNowAsync(cancellationToken), cancellationToken);
                return result!;
            }
            finally
            {
                _restoring.Release();
            }
        }
        finally
        {
            SetWork(null);
        }
    }

    /// <param name="only">Solo estos elementos; null, todos.</param>
    /// <param name="quiet">Sin avisar de que se está vaciando (la caducidad se hace en segundo plano) y sin tocar las copias del equipo.</param>
    private async Task<EmptyResult> EmptyNowAsync(CancellationToken cancellationToken, Func<ActivityEntry, bool>? only = null, bool quiet = false)
    {
        var all = Deletions.Where(d => only?.Invoke(d) ?? true).ToList();
        var parents = TrashParents(all);
        var kids = all.OrderBy(d => d.Id).ToLookup(d => parents.GetValueOrDefault(d.Id));
        var gone = new List<ActivityEntry>();
        var (kept, failed) = (0, 0);
        string? failure = null;
        var unsupported = false;

        // Antes de sacar nada de la papelera se anota qué está en uso: sacar una carpeta devuelve
        // también lo que tenía dentro, y eso sí debe borrarse.
        var inUse = new Dictionary<long, bool>();
        var emptied = new HashSet<string>(); // Carpetas de la papelera propia de las que salió algo.
        if (!quiet)
        {
            SetWork("Vaciando la papelera…", 0, all.Count);
        }

        foreach (var item in all)
        {
            inUse[item.Id] = IsBack(item) || CloudId(item) is not { } id
                || (InTrash(item)
                    ? !item.Path.EndsWith('/') && await cloud.GetNodeAsync(id, cancellationToken) is { } node
                        && !await StillInTrashAsync(node, cancellationToken)
                    : await cloud.IsLiveAsync(id, cancellationToken));
        }

        // Primero lo de la papelera propia: lo que está en la de OneDrive puede no poder borrarse.
        foreach (var top in kids[0].OrderBy(t => InTrash(t) ? 0 : 1))
        {
            if (unsupported)
            {
                break; // La cuenta no permite borrar para siempre: no se sigue sacando cosas de la papelera.
            }

            await PurgeAsync(top);
        }

        lock (_statusLock)
        {
            _deletions.RemoveAll(d => gone.Any(g => g.Id == d.Id));
            _activity.RemoveAll(d => gone.Any(g => g.Id == d.Id));
        }

        gone.ForEach(g => store.RemoveActivity(g.Id));
        await PruneTrashFoldersAsync(emptied, cancellationToken);
        Changed?.Invoke(this, EventArgs.Empty);
        return new EmptyResult(gone.Count, failed, kept, failure, unsupported);

        void Fail(string path, string message)
        {
            failed++;
            failure ??= $"{path}: {message}";
        }

        // Lo de la papelera propia: cada archivo pasa a la papelera de OneDrive, de donde solo
        // quien administra la cuenta puede recuperarlo. Una carpeta no guarda nada en la nube.
        async Task<bool> PurgeTrashedAsync(ActivityEntry item)
        {
            var insideDone = true;
            foreach (var child in kids[item.Id])
            {
                insideDone &= await PurgeAsync(child);
            }

            if (!insideDone)
            {
                return false;
            }

            if (!item.Path.EndsWith('/') && !inUse[item.Id] && CloudId(item) is { } id)
            {
                try
                {
                    if (await cloud.GetNodeAsync(id, cancellationToken) is { } node)
                    {
                        await cloud.RecycleAsync(id, null, cancellationToken);
                        emptied.Add(node.ParentId);
                    }
                }
                catch (CloudException error)
                {
                    Fail(item.Path, error.Message);
                    return false;
                }
            }

            if (!inUse[item.Id] && !quiet)
            {
                kept += await Task.Run(() => DeleteLocalCopies(item), cancellationToken);
            }

            gone.Add(item);
            if (!quiet)
            {
                SetWork("Vaciando la papelera…", gone.Count, all.Count);
            }

            return true;
        }

        // True si el elemento puede salir de la lista.
        async Task<bool> PurgeAsync(ActivityEntry item)
        {
            if (InTrash(item))
            {
                return await PurgeTrashedAsync(item);
            }

            var leaf = item.Path.TrimEnd('/').Split('/')[^1];
            var isFolder = item.Path.EndsWith('/');
            var id = CloudId(item);
            var parent = ParentRemoteId(item, parents, all);
            var busy = inUse[item.Id];
            RemoteNode? occupant = null;
            var revived = false;

            if (!busy)
            {
                try
                {
                    occupant = parent is null ? null : await cloud.FindChildAsync(parent, leaf, cancellationToken);
                    await cloud.RestoreAsync(id!, cancellationToken);
                    revived = true;
                }
                catch (CloudException error) when (error.Missing)
                {
                    // Ya no está en OneDrive: queda borrarlo del equipo.
                }
                catch (CloudException error)
                {
                    unsupported |= error.Unsupported;
                    Fail(item.Path, error.Message);
                    return false;
                }
            }

            // Lo de dentro, con la carpeta ya fuera de la papelera.
            var insideDone = true;
            foreach (var child in kids[item.Id])
            {
                if (unsupported)
                {
                    insideDone = false;
                    break;
                }

                insideDone &= await PurgeAsync(child);
            }

            if (revived)
            {
                try
                {
                    if (!insideDone || (isFolder && await cloud.HasChildrenAsync(id!, cancellationToken)))
                    {
                        // Quedó algo vivo dentro que no es de la Papelera: no se toca, vuelve a la papelera.
                        await cloud.RecycleAsync(id!, null, cancellationToken);
                        Fail(item.Path, "Tiene dentro archivos que no están en la papelera.");
                        await GiveBackName(occupant, parent, leaf);
                        return false;
                    }

                    await cloud.DestroyAsync(id!, cancellationToken);
                }
                catch (CloudException error)
                {
                    unsupported |= error.Unsupported;
                    Fail(item.Path, error.Message);
                    try
                    {
                        await cloud.RecycleAsync(id!, null, cancellationToken); // Que no quede a medias.
                    }
                    catch (CloudException)
                    {
                        // Si tampoco se puede, sigue en OneDrive y volverá a bajar en la próxima sincronización.
                    }

                    await GiveBackName(occupant, parent, leaf);
                    return false;
                }

                await GiveBackName(occupant, parent, leaf);
            }

            if (!busy && insideDone)
            {
                kept += await Task.Run(() => DeleteLocalCopies(item), cancellationToken);
            }

            gone.Add(item);
            SetWork("Vaciando la papelera…", gone.Count, all.Count);
            return insideDone;
        }

        async Task GiveBackName(RemoteNode? occupant, string? parent, string leaf)
        {
            if (occupant is null || parent is null)
            {
                return;
            }

            try
            {
                await cloud.MoveAsync(occupant.Id, parent, leaf, null, cancellationToken);
            }
            catch (CloudException)
            {
                // Se queda como "nombre(1)": no se pierde nada.
            }
        }
    }

    /// <summary>Quita las carpetas de la papelera propia que se quedaron vacías, sin tocar la raíz de la papelera.</summary>
    private async Task PruneTrashFoldersAsync(IEnumerable<string> start, CancellationToken cancellationToken)
    {
        var done = new HashSet<string>();
        foreach (var first in start)
        {
            try
            {
                for (var id = first; id is not null && done.Add(id);)
                {
                    var node = await cloud.GetNodeAsync(id, cancellationToken);
                    if (node is null || node.Name == TrashRules.CloudFolder || await cloud.HasChildrenAsync(id, cancellationToken))
                    {
                        break;
                    }

                    await cloud.RecycleAsync(id, null, cancellationToken);
                    id = node.ParentId;
                }
            }
            catch (CloudException)
            {
                // Una carpeta vacía de más no estorba: se limpiará la próxima vez.
            }
        }
    }

    private int DeleteLocalCopies(ActivityEntry item)
    {
        if (recycled is null || Config.Folders.FirstOrDefault(f => f.Name == item.Folder) is not { } folder)
        {
            return 0;
        }

        var original = Path.Combine(folder.LocalPath, item.Path.TrimEnd('/').Replace('/', Path.DirectorySeparatorChar));
        if (!item.Path.EndsWith('/'))
        {
            return recycled.Delete(original, item.Content);
        }

        recycled.DeleteEmptyFolder(original);
        return 0;
    }

    /// <summary>Una carpeta ya restaurada se anota "~id": sigue en la lista mientras le quede algo dentro.</summary>
    private static bool IsBack(ActivityEntry entry) => entry.RemoteId is { } id && (id.Length == 0 || id[0] == '~');

    private static string Marked(ActivityEntry entry) => entry.RemoteId is { Length: > 0 } id ? "~" + id.TrimStart('~') : "";

    /// <summary>
    /// Lo borrado con esta versión está en la papelera propia (<c>@id</c>): el elemento sigue en la nube, en
    /// <c>.omnisync-papelera</c>. Lo anterior (<c>id</c>) está en la papelera de OneDrive.
    /// </summary>
    private static bool InTrash(ActivityEntry entry) => entry.RemoteId is { } id && id.TrimStart('~').StartsWith('@');

    private static string? CloudId(ActivityEntry entry) =>
        entry.RemoteId is { Length: > 0 } id && id.TrimStart('~', '@') is { Length: > 0 } clean ? clean : null;

    /// <summary>La carpeta de la nube donde estaba, si se sabe.</summary>
    private string? ParentRemoteId(ActivityEntry item, IReadOnlyDictionary<long, long> parents, IReadOnlyList<ActivityEntry> all)
    {
        if (parents.TryGetValue(item.Id, out var parentId) && all.FirstOrDefault(d => d.Id == parentId) is { } parent
            && CloudId(parent) is { } known)
        {
            return known;
        }

        var path = item.Path.TrimEnd('/');
        var cut = path.LastIndexOf('/');
        if (Config.Folders.FirstOrDefault(f => f.Name == item.Folder) is not { } folder)
        {
            return null;
        }

        if (cut < 0)
        {
            return folder.CloudId;
        }

        lock (_statusLock)
        {
            return _ids.TryGetValue(folder.Id, out var map) && map.TryGetValue(path[..cut], out var id) ? id : null;
        }
    }

    private async Task<RestoreResult> RestoreNowAsync(
        ActivityEntry entry, Dictionary<long, string> copies, CancellationToken cancellationToken)
    {
        if (entry.RemoteId is null)
        {
            throw new CloudException("Este borrado es antiguo y no se puede restaurar desde aquí.");
        }

        var (ancestors, inside) = Related(entry);
        var folder = Config.Folders.FirstOrDefault(f => f.Name == entry.Folder);
        var all = Deletions;
        var trashParents = TrashParents(all);

        // Las copias se preparan antes: así, al salir de la papelera de OneDrive, se colocan al momento
        // y la sincronización no llega a descargarlas.
        if (folder is not null && recycled is not null)
        {
            foreach (var item in inside.Prepend(entry).Where(i => i.Content is not null))
            {
                if (await Task.Run(() => CopyFromRecycleBin(folder, item), cancellationToken) is { } copy)
                {
                    copies[item.Id] = copy;
                }
            }
        }

        var restored = new List<ActivityEntry>();
        var back = new List<ActivityEntry>(); // Carpetas que ya vuelven a existir.
        var renamed = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase); // Carpetas con otro nombre.
        var failures = new List<string>();

        foreach (var parent in ancestors.Where(a => !IsBack(a)))
        {
            try
            {
                Rename(parent, await RestoreOneAsync(parent, null, cancellationToken));
                back.Add(parent);
            }
            catch (CloudException)
            {
                // Puede que ya esté; si de verdad falta, fallará lo de dentro.
            }
        }

        string? name = null;
        if (!IsBack(entry))
        {
            try
            {
                name = await RestoreOneAsync(entry, NameIfOccupied(entry), cancellationToken);
                Rename(entry, name);
                Place(entry, name);
            }
            catch (CloudException) when (copies.ContainsKey(entry.Id))
            {
                name = NameIfOccupied(entry);
                Place(entry, name);
            }
            catch (CloudException) when (inside.Count > 0)
            {
                // Una carpeta que ya está: queda lo de dentro.
            }
        }

        foreach (var child in inside)
        {
            if (IsBack(child))
            {
                continue; // Una carpeta que ya volvió.
            }

            try
            {
                var childName = await RestoreOneAsync(child, null, cancellationToken);
                Rename(child, childName);
                Place(child, childName);
                restored.Add(child);
            }
            catch (CloudException error)
            {
                if (Place(child, null))
                {
                    restored.Add(child); // Vuelve desde el equipo y se subirá.
                }
                else
                {
                    failures.Add($"{child.Path}: {error.Message}");
                }
            }
        }

        // Si algo de dentro falló, la carpeta sigue en la Papelera con lo que falta.
        if (failures.Count == 0)
        {
            restored.Add(entry);
            restored.AddRange(inside.Where(IsBack));
        }
        else
        {
            back.Add(entry);
            ancestors.Add(entry);
        }

        Settle(restored, ancestors, back);
        return new RestoreResult(failures.Count, name, failures.Count == 0 ? null : failures[0]);

        // La ruta relativa de hoy, contando las carpetas que hayan vuelto con otro nombre.
        string Current(string path)
        {
            var cut = path.LastIndexOf('/');
            var parent = cut < 0 ? "" : path[..cut];
            var leaf = path[(cut + 1)..];
            return renamed.TryGetValue(path, out var moved) ? moved
                : parent.Length == 0 ? leaf
                : Current(parent) + "/" + leaf;
        }

        void Rename(ActivityEntry item, string? newName)
        {
            if (newName is null || !item.Path.EndsWith('/'))
            {
                return;
            }

            var path = item.Path.TrimEnd('/');
            var now = Current(path);
            renamed[path] = now[..(now.LastIndexOf('/') + 1)] + newName;
        }

        bool Place(ActivityEntry item, string? newName)
        {
            if (folder is null || !copies.TryGetValue(item.Id, out var copy))
            {
                return false;
            }

            var relative = Current(item.Path.TrimEnd('/'));
            if (newName is not null)
            {
                relative = relative[..(relative.LastIndexOf('/') + 1)] + newName;
            }

            var target = Path.Combine(folder.LocalPath, relative.Replace('/', Path.DirectorySeparatorChar));
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                File.Move(copy, target, overwrite: false);
                copies.Remove(item.Id);
                return true;
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                return false; // La descargará la sincronización.
            }
        }

        // Lo borrado con esta versión está en la papelera propia: se devuelve moviéndolo, sin depender de OneDrive.
        async Task<string?> RestoreFromTrashAsync(ActivityEntry item, string? wanted, CancellationToken token)
        {
            var path = item.Path.TrimEnd('/');
            var original = path[(path.LastIndexOf('/') + 1)..];
            var cut = path.LastIndexOf('/');
            var directories = cut < 0 ? [] : Current(path[..cut]).Split('/', StringSplitOptions.RemoveEmptyEntries);
            var parentId = await EnsureLivePathAsync(await SyncedRootIdAsync(item, token), directories, token);
            var occupant = await cloud.FindChildAsync(parentId, original, token);

            if (item.Path.EndsWith('/'))
            {
                // Una carpeta no guarda nada: se vuelve a crear, o se junta con la que ya haya.
                if (occupant is { Kind: ItemKind.Folder })
                {
                    return null;
                }

                var folderName = occupant is null && wanted is null
                    ? original
                    : wanted ?? TrashRules.FreeName(original, true, n => OccupiedHere(item, n));
                await cloud.CreateFolderAsync(parentId, folderName, token);
                return folderName == original ? null : folderName;
            }

            var id = CloudId(item) ?? throw new CloudException("Este borrado es antiguo y no se puede restaurar desde aquí.");
            var node = await cloud.GetNodeAsync(id, token)
                ?? throw new CloudException("Ya no está en la papelera.") { Missing = true };
            if (!await StillInTrashAsync(node, token))
            {
                return null; // Alguien ya lo sacó de la papelera: está donde esté.
            }

            // «wanted» sale de lo que hay en este equipo: un archivo nuevo aún sin subir también cuenta.
            var name = wanted ?? (occupant is null || occupant.Id == id
                ? original
                : TrashRules.FreeName(original, false, n => OccupiedHere(item, n)));
            var tried = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { original };
            for (var attempt = 0; ; attempt++)
            {
                try
                {
                    await cloud.MoveAsync(id, parentId, name, null, token);
                    return name == original ? null : name;
                }
                catch (CloudException) when (attempt < 4 && name != original)
                {
                    tried.Add(name);
                    name = TrashRules.FreeName(original, false, n => tried.Contains(n) || OccupiedHere(item, n));
                }
            }
        }

        async Task<string?> RestoreOneAsync(ActivityEntry item, string? wanted, CancellationToken token)
        {
            if (InTrash(item))
            {
                return await RestoreFromTrashAsync(item, wanted, token);
            }

            var id = CloudId(item) ?? throw new CloudException("Este borrado es antiguo y no se puede restaurar desde aquí.");
            var original = item.Path.TrimEnd('/').Split('/')[^1];
            var isFolder = item.Path.EndsWith('/');
            var parent = ParentRemoteId(item, trashParents, all);
            var occupant = parent is null ? null : await cloud.FindChildAsync(parent, original, token);

            await cloud.RestoreAsync(id, token);
            if (parent is null)
            {
                return null; // Sin saber su carpeta no se puede ordenar nada: OneDrive decide los nombres.
            }

            if (occupant is not null && occupant.Id != id)
            {
                // OneDrive renombró al que ocupaba el nombre: el restaurado es el que se aparta.
                var tried = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { original };
                var free = wanted ?? TrashRules.FreeName(original, isFolder, n => OccupiedHere(item, n));
                for (var attempt = 0; attempt < 5; attempt++)
                {
                    try
                    {
                        await cloud.MoveAsync(id, parent, free, null, token);
                        break;
                    }
                    catch (CloudException) when (attempt < 4)
                    {
                        tried.Add(free);
                        free = TrashRules.FreeName(original, isFolder, n => tried.Contains(n) || OccupiedHere(item, n));
                    }
                    catch (CloudException)
                    {
                        return null; // Quedan los dos: el restaurado con el nombre original y el otro con "(1)".
                    }
                }

                try
                {
                    await cloud.MoveAsync(occupant.Id, parent, original, null, token);
                }
                catch (CloudException)
                {
                    // Se queda como "nombre(1)": no se pierde nada.
                }

                return free;
            }

            if (wanted is not null)
            {
                try
                {
                    await cloud.MoveAsync(id, parent, wanted, null, token);
                    return wanted;
                }
                catch (CloudException)
                {
                    return null;
                }
            }

            return null;
        }
    }

    /// <summary>La carpeta sincronizada de esa entrada en la nube, aunque ya no se sincronice aquí.</summary>
    private async Task<string> SyncedRootIdAsync(ActivityEntry item, CancellationToken token)
    {
        if (Config.Folders.FirstOrDefault(f => f.Name == item.Folder) is { } folder)
        {
            return folder.CloudId;
        }

        var person = Config.PersonFolderId ?? throw new CloudException("Falta elegir la persona.");
        if (await cloud.FindChildAsync(person, item.Folder, token) is { } own)
        {
            return own.Id;
        }

        var shared = await SharedRootAsync(token);
        return (await cloud.FindChildAsync(shared, item.Folder, token))?.Id
            ?? throw new CloudException($"La carpeta «{item.Folder}» ya no está en la nube.");
    }

    /// <summary>Las carpetas por las que se llega a una ruta, creando las que falten.</summary>
    private async Task<string> EnsureLivePathAsync(string rootId, IEnumerable<string> segments, CancellationToken token)
    {
        var parent = rootId;
        foreach (var segment in segments)
        {
            if (await cloud.FindChildAsync(parent, segment, token) is { } found)
            {
                parent = found.Kind == ItemKind.Folder ? found.Id : throw new CloudException($"«{segment}» no es una carpeta.");
                continue;
            }

            try
            {
                parent = (await cloud.CreateFolderAsync(parent, segment, token)).Id;
            }
            catch (CloudException)
            {
                parent = (await cloud.FindChildAsync(parent, segment, token))?.Id
                    ?? throw new CloudException($"No se pudo crear «{segment}».");
            }
        }

        return parent;
    }

    /// <summary>Si ese elemento sigue dentro de la papelera propia (y no lo sacó alguien a otro sitio).</summary>
    private async Task<bool> StillInTrashAsync(RemoteNode node, CancellationToken token)
    {
        var parentId = node.ParentId;
        for (var depth = 0; depth < 64 && parentId is not null; depth++)
        {
            var parent = await cloud.GetNodeAsync(parentId, token);
            if (parent is null)
            {
                return false;
            }

            if (parent.Name == TrashRules.CloudFolder)
            {
                return true;
            }

            parentId = parent.ParentId;
        }

        return false;
    }

    /// <returns>Una copia idéntica a lo borrado, dentro de la carpeta sincronizada, o null.</returns>
    private string? CopyFromRecycleBin(SyncFolder folder, ActivityEntry item)
    {
        var original = Path.Combine(folder.LocalPath, item.Path.Replace('/', Path.DirectorySeparatorChar));
        foreach (var candidate in recycled!.Find(original))
        {
            var copy = Path.Combine(folder.LocalPath, Guid.NewGuid().ToString("N") + ".omnisync-part");
            try
            {
                if (new FileInfo(candidate).Length != item.Content!.Value.Size)
                {
                    continue;
                }

                File.Copy(candidate, copy);
                File.SetAttributes(copy, FileAttributes.Normal);
                if (FileHasher.TryRead(copy) == item.Content)
                {
                    return copy;
                }
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                // Disco lleno o sin permiso: se descargará.
            }

            TryDelete(copy);
        }

        return null;
    }

    private static void TryDelete(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            // La limpieza de temporales lo retirará.
        }
    }

    /// <summary>Quita de la Papelera lo que volvió.</summary>
    private void Settle(List<ActivityEntry> restored, List<ActivityEntry> ancestors, List<ActivityEntry> back)
    {
        List<ActivityEntry> marked = [];
        lock (_statusLock)
        {
            _deletions.RemoveAll(d => restored.Any(r => r.Id == d.Id));

            // Las carpetas que la contenían siguen en la Papelera mientras les quede algo dentro.
            var parents = TrashParents(_deletions);
            foreach (var parent in ancestors.AsEnumerable().Reverse())
            {
                var at = _deletions.FindIndex(d => d.Id == parent.Id);
                if (at < 0)
                {
                    continue;
                }

                if (!parents.Values.Contains(parent.Id))
                {
                    _deletions.RemoveAt(at);
                    restored.Add(parent);
                    parents = TrashParents(_deletions);
                }
                else if (back.Any(p => p.Id == parent.Id))
                {
                    _deletions[at] = parent with { RemoteId = Marked(parent) };
                    marked.Add(parent);
                }
            }

            _activity.RemoveAll(d => restored.Any(r => r.Id == d.Id));
        }

        // La base de datos solo se toca con el turno, que puede tardar si hay una subida en curso.
        _ = LockedAsync(() =>
        {
            restored.ForEach(r => store.RemoveActivity(r.Id));
            marked.ForEach(m => store.SetActivityRemoteId(m.Id, Marked(m)));
            return Task.CompletedTask;
        }, CancellationToken.None);
        Changed?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>Las carpetas borradas que lo contenían (de fuera hacia dentro) y lo que iba dentro.</summary>
    private (List<ActivityEntry> Ancestors, List<ActivityEntry> Inside) Related(ActivityEntry entry)
    {
        var deletions = Deletions;
        var parents = TrashParents(deletions);
        var byId = deletions.ToDictionary(d => d.Id);

        var ancestors = new List<ActivityEntry>();
        for (var id = entry.Id; parents.TryGetValue(id, out var parent); id = parent)
        {
            ancestors.Insert(0, byId[parent]);
        }

        bool IsInside(long id)
        {
            while (parents.TryGetValue(id, out var parent))
            {
                if (parent == entry.Id)
                {
                    return true;
                }

                id = parent;
            }

            return false;
        }

        // Primero las carpetas de fuera: cada cosa necesita la suya.
        var inside = deletions.Where(d => IsInside(d.Id)).OrderBy(d => d.Path.TrimEnd('/').Count(c => c == '/')).ToList();
        return (ancestors, inside);
    }

    private bool OccupiedHere(ActivityEntry entry, string name)
    {
        if (Config.Folders.FirstOrDefault(f => f.Name == entry.Folder) is not { } folder)
        {
            return false;
        }

        var path = entry.Path.TrimEnd('/');
        return Path.Exists(Path.Combine(folder.LocalPath, path[..(path.LastIndexOf('/') + 1)], name));
    }

    private bool OccupiedByFile(ActivityEntry entry)
    {
        var name = entry.Path.TrimEnd('/').Split('/')[^1];
        return Config.Folders.FirstOrDefault(f => f.Name == entry.Folder) is { } folder
            && File.Exists(Path.Combine(folder.LocalPath, entry.Path.TrimEnd('/').Replace('/', Path.DirectorySeparatorChar)))
            && name.Length > 0;
    }

    private string? NameIfOccupied(ActivityEntry entry)
    {
        if (InTrash(entry) && entry.Path.EndsWith('/') && !OccupiedByFile(entry))
        {
            return null; // Una carpeta que ya existe se junta con la restaurada.
        }

        var name = entry.Path.TrimEnd('/').Split('/')[^1];
        return OccupiedHere(entry, name)
            ? TrashRules.FreeName(name, entry.Path.EndsWith('/'), n => OccupiedHere(entry, n))
            : null;
    }

    public Task<(long Used, long Total)> GetQuotaAsync(CancellationToken cancellationToken) =>
        folders.GetQuotaAsync(cancellationToken);

    /// <summary>Nombres de las personas que ya tienen carpeta en la nube.</summary>
    public async Task<IReadOnlyList<string>> ListPeopleAsync(CancellationToken cancellationToken)
    {
        var root = await folders.EnsureAppFolderAsync(cancellationToken);
        return (await folders.ListFoldersAsync(root, cancellationToken)).Select(f => f.Name).Where(IsPersonName).Order().ToList();
    }

    /// <summary>Lo que no es una persona: el espacio común y lo interno.</summary>
    private static bool IsPersonName(string name) =>
        !string.Equals(name, SharedFolder.RootName, StringComparison.OrdinalIgnoreCase)
        && !name.StartsWith(FolderRules.Reserved, StringComparison.OrdinalIgnoreCase);

    /// <summary>El candado de cada persona: vive en su carpeta, junto a las que sincroniza, y nunca se sincroniza.</summary>
    public const string AccessFile = ".omnisync-acceso";

    private async Task<RemoteNode?> FindPersonAsync(string clean, CancellationToken cancellationToken)
    {
        var root = await folders.EnsureAppFolderAsync(cancellationToken);
        return (await folders.ListFoldersAsync(root, cancellationToken))
            .FirstOrDefault(f => string.Equals(f.Name, clean, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>
    /// Null solo si no hay candado. Si está pero no se puede leer, falla: un error de lectura nunca
    /// se toma por «no hay candado», porque se crearía otro encima.
    /// </summary>
    private async Task<AccessLock?> ReadAccessAsync(string personFolderId, CancellationToken cancellationToken) =>
        (await ReadAccessNodeAsync(personFolderId, cancellationToken))?.Lock;

    private async Task<(AccessLock Lock, RemoteNode Node)?> ReadAccessNodeAsync(string personFolderId, CancellationToken cancellationToken)
    {
        var node = await cloud.FindChildAsync(personFolderId, AccessFile, cancellationToken);
        if (node is null)
        {
            return null;
        }

        const string Unreadable = "No se pudo leer la contraseña de esta persona. No se ha cambiado nada.";
        if (node.Kind != ItemKind.File || node.Content is not { Size: > 0 and <= 4096 })
        {
            throw new CloudException(Unreadable);
        }

        using var memory = new MemoryStream();
        await cloud.DownloadAsync(node.Id, memory, cancellationToken);
        var read = AccessLock.Parse(System.Text.Encoding.UTF8.GetString(memory.ToArray())) ?? throw new CloudException(Unreadable);
        return (read, node);
    }

    /// <summary>Si esa persona ya tiene contraseña. Falso si no existe o nunca la creó.</summary>
    public async Task<bool> PersonHasPasswordAsync(string name, CancellationToken cancellationToken)
    {
        var clean = FolderRules.CleanName(name) ?? throw new ArgumentException("Ese nombre no es válido.", nameof(name));
        var person = await FindPersonAsync(clean, cancellationToken);
        return person is not null && await ReadAccessAsync(person.Id, cancellationToken) is not null;
    }

    /// <summary>
    /// Entra como esa persona. Si no tiene contraseña, esta será la suya; si la tiene, tiene que coincidir.
    /// </summary>
    public Task SetPersonAsync(string name, string password, CancellationToken cancellationToken) => LockedAsync(async () =>
    {
        ArgumentNullException.ThrowIfNull(password);
        var clean = FolderRules.CleanName(name) ?? throw new ArgumentException("Ese nombre no es válido.", nameof(name));
        if (!IsPersonName(clean))
        {
            throw new ArgumentException("Ese nombre está reservado.", nameof(name));
        }

        if (Config.Folders.Count > 0 && !string.Equals(clean, Config.Person, StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException("Quita las carpetas antes de cambiar de persona.");
        }

        var person = await FindPersonAsync(clean, cancellationToken);
        var access = person is null ? null : await ReadAccessAsync(person.Id, cancellationToken);
        if (access is null)
        {
            // Se comprueba antes de crear nada: una contraseña floja no deja carpetas a medias.
            if (AccessLock.Check(password) is { } weak)
            {
                throw new ArgumentException(weak, nameof(password));
            }

            person ??= await folders.EnsureFolderAsync(await folders.EnsureAppFolderAsync(cancellationToken), clean, cancellationToken);
            using var content = new MemoryStream(System.Text.Encoding.UTF8.GetBytes(AccessLock.Create(password).ToJson()));
            try
            {
                await cloud.UploadAsync(person.Id, AccessFile, content, null, null, cancellationToken);
            }
            catch (CloudException)
            {
                // Otro equipo se adelantó: manda el candado que ya está, no el nuestro.
                access = await ReadAccessAsync(person.Id, cancellationToken) ?? throw new CloudException(
                    "No se pudo guardar la contraseña. Inténtalo de nuevo.");
            }
        }

        if (access is not null && !access.Verify(password))
        {
            await Task.Delay(WrongPasswordDelay, cancellationToken); // Frena probar contraseñas a ritmo de máquina.
            throw new InvalidOperationException("La contraseña no es correcta.");
        }

        Save(Config with { Person = person!.Name, PersonFolderId = person.Id });
    }, cancellationToken);

    /// <summary>Cambia la contraseña de la persona actual. Se sustituye el archivo solo si no cambió desde que se leyó.</summary>
    public Task ChangePasswordAsync(string current, string next, CancellationToken cancellationToken) => LockedAsync(async () =>
    {
        ArgumentNullException.ThrowIfNull(current);
        ArgumentNullException.ThrowIfNull(next);
        var personId = Config.PersonFolderId ?? throw new InvalidOperationException("Falta elegir la persona.");
        var (access, node) = await ReadAccessNodeAsync(personId, cancellationToken)
            ?? throw new InvalidOperationException("Esta persona todavía no tiene contraseña.");
        if (!access.Verify(current))
        {
            await Task.Delay(WrongPasswordDelay, cancellationToken);
            throw new InvalidOperationException("La contraseña actual no es correcta.");
        }

        if (AccessLock.Check(next) is { } weak)
        {
            throw new ArgumentException(weak, nameof(next));
        }

        using var content = new MemoryStream(System.Text.Encoding.UTF8.GetBytes(AccessLock.Create(next).ToJson()));
        await cloud.UploadAsync(personId, AccessFile, content, node.ETag, null, cancellationToken);
    }, cancellationToken);

    private static readonly TimeSpan WrongPasswordDelay = TimeSpan.FromSeconds(1);

    /// <summary>Con otra cuenta las carpetas configuradas ya no valen: se quitan, sin borrar archivos.</summary>
    public Task UseAccountAsync(string account) => LockedAsync(() =>
    {
        if (string.Equals(Config.Account, account, StringComparison.OrdinalIgnoreCase))
        {
            return Task.CompletedTask;
        }

        var previous = Config;
        if (previous.Account is null)
        {
            Save(previous with { Account = account });
            return Task.CompletedTask;
        }

        Clear(account);
        return Task.CompletedTask;
    }, CancellationToken.None);

    /// <summary>
    /// Al cerrar sesión no queda nada de la cuenta: ni persona ni carpetas. Solo se conserva cómo se ve y cómo
    /// arranca la aplicación. Los archivos, en el equipo y en la nube, no se tocan.
    /// </summary>
    public Task SignOutAsync() => LockedAsync(() =>
    {
        Clear(null);
        return Task.CompletedTask;
    }, CancellationToken.None);

    private void Clear(string? account)
    {
        var previous = Config;
        Save(new AppConfig { Account = account, Theme = previous.Theme, StartInTray = previous.StartInTray });
        foreach (var folder in previous.Folders)
        {
            store.ResetPair(folder.Id);
            Forget(folder.Id);
        }
    }

    public string? CheckFolder(string path) =>
        FolderRules.Check(path, Config.Folders.Select(f => f.LocalPath), limits.System, limits.Containers);

    public Task AddFolderAsync(string path, string name, CancellationToken cancellationToken) => LockedAsync(async () =>
    {
        var full = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
        var clean = FolderRules.CleanName(name) ?? throw new ArgumentException("Ese nombre no es válido.", nameof(name));
        var parent = Config.PersonFolderId ?? throw new InvalidOperationException("Falta elegir la persona.");

        if (CheckFolder(full) is { } problem)
        {
            throw new InvalidOperationException(problem);
        }

        if (!Directory.Exists(full))
        {
            throw new InvalidOperationException("La carpeta no existe.");
        }

        if (Config.Folders.Any(f => string.Equals(f.Name, clean, StringComparison.OrdinalIgnoreCase)))
        {
            throw new InvalidOperationException($"Ya sincronizas otra carpeta llamada «{clean}».");
        }

        var node = await folders.EnsureFolderAsync(parent, clean, cancellationToken);
        var folder = new SyncFolder(Guid.NewGuid().ToString("N"), node.Name, full, node.Id);
        Save(Config with { Folders = [.. Config.Folders, folder] });
    }, cancellationToken);

    // ---- Carpetas compartidas entre personas de la misma cuenta ----

    /// <summary>Lo que una persona ve de una carpeta compartida.</summary>
    public sealed record SharedInfo(string Name, string Owner, IReadOnlyList<string> Members, bool IsOwner, bool SyncedHere);

    /// <summary>Dentro del espacio común: un archivo por carpeta compartida con quién tiene acceso.</summary>
    public const string MembersFolder = ".omnisync-miembros";

    private string? _sharedRoot;

    private async Task<string> SharedRootAsync(CancellationToken cancellationToken) =>
        _sharedRoot ??= (await folders.EnsureFolderAsync(
            await folders.EnsureAppFolderAsync(cancellationToken), SharedFolder.RootName, cancellationToken)).Id;

    /// <summary>
    /// Null solo si no hay archivo de miembros. Si está pero no se puede leer, falla: nunca se toma por
    /// «sin permisos» ni se sobrescribe.
    /// </summary>
    private async Task<(SharedFolder Shared, RemoteNode Node)?> ReadMembersAsync(string name, CancellationToken cancellationToken)
    {
        var root = await SharedRootAsync(cancellationToken);
        var directory = await cloud.FindChildAsync(root, MembersFolder, cancellationToken);
        var node = directory is null ? null : await cloud.FindChildAsync(directory.Id, name + ".json", cancellationToken);
        if (node is null)
        {
            return null;
        }

        const string Unreadable = "No se pudo leer quién tiene acceso a esa carpeta compartida. No se ha cambiado nada.";
        if (node.Kind != ItemKind.File || node.Content is not { Size: > 0 and <= 65536 })
        {
            throw new CloudException(Unreadable);
        }

        using var memory = new MemoryStream();
        await cloud.DownloadAsync(node.Id, memory, cancellationToken);
        var read = SharedFolder.Parse(System.Text.Encoding.UTF8.GetString(memory.ToArray())) ?? throw new CloudException(Unreadable);
        return (read, node);
    }

    private async Task WriteMembersAsync(string name, SharedFolder shared, string? eTag, CancellationToken cancellationToken)
    {
        var root = await SharedRootAsync(cancellationToken);
        var directory = await folders.EnsureFolderAsync(root, MembersFolder, cancellationToken);
        using var content = new MemoryStream(System.Text.Encoding.UTF8.GetBytes(shared.ToJson()));
        await cloud.UploadAsync(directory.Id, name + ".json", content, eTag, null, cancellationToken);
    }

    private string RequirePerson() => Config.Person ?? throw new InvalidOperationException("Falta elegir la persona.");

    /// <summary>Las carpetas compartidas a las que esta persona tiene acceso. Las de archivo dañado no se ven.</summary>
    public async Task<IReadOnlyList<SharedInfo>> ListSharedAsync(CancellationToken cancellationToken)
    {
        var person = RequirePerson();
        var root = await SharedRootAsync(cancellationToken);
        var result = new List<SharedInfo>();
        foreach (var folder in await folders.ListFoldersAsync(root, cancellationToken))
        {
            if (folder.Name.StartsWith('.'))
            {
                continue;
            }

            try
            {
                if (await ReadMembersAsync(folder.Name, cancellationToken) is { } read && read.Shared.IsMember(person))
                {
                    result.Add(new SharedInfo(
                        folder.Name, read.Shared.Owner, read.Shared.Members, read.Shared.IsOwner(person),
                        Config.Folders.Any(f => f.Shared && f.CloudId == folder.Id)));
                }
            }
            catch (CloudException)
            {
                // Con el archivo dañado, nadie la ve ni la cambia hasta que se arregle.
            }
        }

        return [.. result.OrderBy(r => r.Name, StringComparer.OrdinalIgnoreCase)];
    }

    private async Task<IReadOnlyList<string>> CheckPeopleAsync(IEnumerable<string> members, CancellationToken cancellationToken)
    {
        var chosen = members.ToList();
        var people = await ListPeopleAsync(cancellationToken);
        if (chosen.FirstOrDefault(m => !people.Contains(m, StringComparer.OrdinalIgnoreCase)) is { } unknown)
        {
            throw new InvalidOperationException($"«{unknown}» no es una persona de esta cuenta.");
        }

        return chosen;
    }

    private void CheckNewLocalFolder(string full, string name)
    {
        if (CheckFolder(full) is { } problem)
        {
            throw new InvalidOperationException(problem);
        }

        if (!Directory.Exists(full))
        {
            throw new InvalidOperationException("La carpeta no existe.");
        }

        if (Config.Folders.Any(f => string.Equals(f.Name, name, StringComparison.OrdinalIgnoreCase)))
        {
            throw new InvalidOperationException($"Ya sincronizas otra carpeta llamada «{name}».");
        }
    }

    /// <summary>Crea una carpeta compartida con esta persona como dueña y empieza a sincronizar la carpeta de este equipo.</summary>
    public Task CreateSharedAsync(string path, string name, IEnumerable<string> members, CancellationToken cancellationToken) => LockedAsync(async () =>
    {
        ArgumentNullException.ThrowIfNull(members);
        var person = RequirePerson();
        var full = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
        var clean = FolderRules.CleanName(name) ?? throw new ArgumentException("Ese nombre no es válido.", nameof(name));
        CheckNewLocalFolder(full, clean);
        var shared = SharedFolder.Create(person, await CheckPeopleAsync(members, cancellationToken));

        if (await ReadMembersAsync(clean, cancellationToken) is not null)
        {
            throw new InvalidOperationException($"Ya existe una carpeta compartida llamada «{clean}».");
        }

        var node = await folders.EnsureFolderAsync(await SharedRootAsync(cancellationToken), clean, cancellationToken);
        if (await cloud.HasChildrenAsync(node.Id, cancellationToken))
        {
            throw new InvalidOperationException($"Ya existe una carpeta compartida llamada «{clean}».");
        }

        try
        {
            await WriteMembersAsync(clean, shared, null, cancellationToken);
        }
        catch (CloudException)
        {
            // Otra persona la creó a la vez con ese nombre: gana la que ya estaba.
            throw new InvalidOperationException($"Ya existe una carpeta compartida llamada «{clean}».");
        }

        Save(Config with { Folders = [.. Config.Folders, new SyncFolder(Guid.NewGuid().ToString("N"), node.Name, full, node.Id, Shared: true)] });
    }, cancellationToken);

    /// <summary>Empieza a sincronizar en este equipo una carpeta compartida a la que se tiene acceso.</summary>
    public Task JoinSharedAsync(string path, string name, CancellationToken cancellationToken) => LockedAsync(async () =>
    {
        var person = RequirePerson();
        var full = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
        var read = await ReadMembersAsync(name, cancellationToken);
        if (read is null || !read.Value.Shared.IsMember(person))
        {
            throw new InvalidOperationException("No tienes acceso a esa carpeta.");
        }

        CheckNewLocalFolder(full, name);
        var node = await cloud.FindChildAsync(await SharedRootAsync(cancellationToken), name, cancellationToken)
            ?? throw new InvalidOperationException("Esa carpeta compartida ya no existe.");
        Save(Config with { Folders = [.. Config.Folders, new SyncFolder(Guid.NewGuid().ToString("N"), node.Name, full, node.Id, Shared: true)] });
    }, cancellationToken);

    /// <summary>Solo la dueña cambia quién tiene acceso. El archivo se sustituye solo si no cambió desde que se leyó.</summary>
    public Task SetSharedMembersAsync(string name, IEnumerable<string> members, CancellationToken cancellationToken) => LockedAsync(async () =>
    {
        ArgumentNullException.ThrowIfNull(members);
        var person = RequirePerson();
        var (shared, node) = await ReadMembersAsync(name, cancellationToken)
            ?? throw new InvalidOperationException("Esa carpeta compartida no existe.");
        if (!shared.IsOwner(person))
        {
            throw new InvalidOperationException("Solo quien creó la carpeta compartida puede cambiar quién tiene acceso.");
        }

        await WriteMembersAsync(name, shared.WithMembers(await CheckPeopleAsync(members, cancellationToken)), node.ETag, cancellationToken);
    }, cancellationToken);

    /// <summary>Una persona con acceso se sale: deja de verla y de sincronizarla. Lo que tiene en su equipo se queda.</summary>
    public Task LeaveSharedAsync(string name, CancellationToken cancellationToken) => LockedAsync(async () =>
    {
        var person = RequirePerson();
        var (shared, node) = await ReadMembersAsync(name, cancellationToken)
            ?? throw new InvalidOperationException("Esa carpeta compartida no existe.");
        if (shared.IsOwner(person))
        {
            throw new InvalidOperationException("Quien creó la carpeta compartida no puede salirse de ella.");
        }

        if (shared.IsMember(person))
        {
            await WriteMembersAsync(name, shared.Without(person), node.ETag, cancellationToken);
        }

        if (Config.Folders.FirstOrDefault(f => f.Shared && string.Equals(f.Name, name, StringComparison.OrdinalIgnoreCase)) is { } folder)
        {
            DropFolder(folder);
        }
    }, cancellationToken);

    /// <summary>Sin acceso, deja de sincronizarla. Un error de lectura no cuenta como «sin acceso»: simplemente espera.</summary>
    private async Task<bool> StillMemberAsync(SyncFolder folder, CancellationToken cancellationToken)
    {
        try
        {
            var read = await ReadMembersAsync(folder.Name, cancellationToken);
            if (read is { } found && !found.Shared.IsMember(RequirePerson()))
            {
                DropFolder(folder);
                return false;
            }

            return read is not null; // Sin archivo de miembros no se sincroniza, pero tampoco se quita.
        }
        catch (CloudException)
        {
            return false;
        }
    }

    private void DropFolder(SyncFolder folder)
    {
        Save(Config with { Folders = Config.Folders.Where(f => f.Id != folder.Id).ToList() });
        store.ResetPair(folder.Id);
        Forget(folder.Id);
    }

    /// <summary>Deja de sincronizar. No borra ningún archivo, ni aquí ni en la nube.</summary>
    public Task RemoveFolderAsync(string id) => LockedAsync(async () =>
    {
        foreach (var session in store.GetUploadSessions(id))
        {
            try
            {
                await cloud.CancelUploadAsync(session.Url, CancellationToken.None);
            }
            catch (CloudException)
            {
                // OneDrive la descartará sola a los pocos días.
            }

            store.ForgetUploadSession(id, session.Path);
        }

        Save(Config with { Folders = Config.Folders.Where(f => f.Id != id).ToList() });
        store.ResetPair(id);
        Forget(id);
    }, CancellationToken.None);

    public Task SetPausedAsync(bool paused) => LockedAsync(() =>
    {
        Save(Config with { Paused = paused });
        return Task.CompletedTask;
    }, CancellationToken.None);

    /// <summary>No espera el turno: no toca la sincronización y no debe perderse al cerrar.</summary>
    public void SetTheme(AppTheme theme) => Save(Config with { Theme = theme });

    public void SetStartInTray(bool value) => Save(Config with { StartInTray = value });

    /// <summary>La persona confirma los borrados retenidos: se harán en el siguiente ciclo.</summary>
    public Task ApproveDeletionsAsync(string id) => LockedAsync(() =>
    {
        if (_heldIds.TryGetValue(id, out var held))
        {
            _approved[id] = held.ToHashSet(StringComparer.Ordinal);
        }

        return Task.CompletedTask;
    }, CancellationToken.None);

    /// <summary>La persona no quiere borrar: lo que falta en un lado se vuelve a copiar.</summary>
    public Task KeepFilesAsync(string id) => LockedAsync(() =>
    {
        if (_heldIds.TryGetValue(id, out var held))
        {
            store.ForgetItems(id, held);
            Forget(id);
        }

        return Task.CompletedTask;
    }, CancellationToken.None);

    public Task SyncAllAsync(CancellationToken cancellationToken) => LockedAsync(async () =>
    {
        foreach (var folder in Config.Folders)
        {
            if (Config.Paused)
            {
                break;
            }

            if (folder.Shared && !await StillMemberAsync(folder, cancellationToken))
            {
                continue;
            }

            await SyncAsync(folder, cancellationToken);
        }

        if (!Config.Paused && DateTimeOffset.UtcNow - _lastTrashRead >= TimeSpan.FromMinutes(5))
        {
            _lastTrashRead = DateTimeOffset.UtcNow;
            await RefreshTrashNowAsync(cancellationToken);
        }

        if (!Config.Paused && DateTimeOffset.UtcNow - _lastExpiry >= TimeSpan.FromHours(6))
        {
            _lastExpiry = DateTimeOffset.UtcNow;
            await ExpireTrashNowAsync(cancellationToken);
        }
    }, cancellationToken);

    /// <summary>Los días que algo borrado espera en la Papelera de la aplicación antes de pasar a la de OneDrive.</summary>
    public int TrashDays { get; set; } = 30;

    private DateTimeOffset _lastExpiry = DateTimeOffset.MinValue;
    private DateTimeOffset _lastTrashRead = DateTimeOffset.MinValue;

    /// <summary>
    /// Pone la lista de la Papelera al día con lo que hay en la papelera de la persona en la nube: así
    /// se ve igual en todos sus equipos. Solo cambia la lista; ningún archivo se toca.
    /// </summary>
    public Task RefreshTrashAsync(CancellationToken cancellationToken) => LockedAsync(() => RefreshTrashNowAsync(cancellationToken), cancellationToken);

    private async Task RefreshTrashNowAsync(CancellationToken cancellationToken)
    {
        if (Config.PersonFolderId is not { } person)
        {
            return;
        }

        try
        {
            var files = new Dictionary<string, (string Folder, string Path, RemoteNode Node)>();

            async Task<bool> CollectAsync(string owner, Func<string, bool> visible)
            {
                var trash = await cloud.FindChildAsync(owner, TrashRules.CloudFolder, cancellationToken);
                if (trash is null)
                {
                    return true;
                }

                if (trash.Kind != ItemKind.Folder)
                {
                    return false;
                }

                var nodes = (await cloud.GetChangesAsync(trash.Id, null, cancellationToken)).Changed.ToDictionary(n => n.Id);
                foreach (var node in nodes.Values.Where(n => n.Kind == ItemKind.File))
                {
                    var names = new List<string> { TrashRules.OriginalName(node.Name) };
                    var parent = node.ParentId;
                    while (parent != trash.Id && nodes.TryGetValue(parent, out var up))
                    {
                        names.Insert(0, up.Name);
                        parent = up.ParentId;
                    }

                    if (parent == trash.Id && names.Count >= 2 && visible(names[0]))
                    {
                        files[node.Id] = (names[0], string.Join('/', names.Skip(1)), node);
                    }
                }

                return true;
            }

            if (!await CollectAsync(person, _ => true))
            {
                return;
            }

            // La papelera de lo compartido: solo lo de las carpetas a las que esta persona tiene acceso.
            var appRoot = await folders.EnsureAppFolderAsync(cancellationToken);
            if (await cloud.FindChildAsync(appRoot, SharedFolder.RootName, cancellationToken) is { Kind: ItemKind.Folder } common)
            {
                var visibleShared = (await ListSharedAsync(cancellationToken)).Select(s => s.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
                if (!await CollectAsync(common.Id, visibleShared.Contains))
                {
                    return;
                }
            }

            var known = Deletions.Where(d => InTrash(d) && CloudId(d) is not null).ToList();
            var knownIds = known.Select(CloudId).ToHashSet();
            var added = new List<ActivityEntry>();
            var adopted = new Dictionary<long, ActivityEntry>();
            foreach (var (id, (folder, path, node)) in files.Where(f => !knownIds.Contains(f.Key)).OrderBy(f => f.Value.Node.Modified))
            {
                // Un borrado que este equipo ya anotó (porque llegó de otro equipo como borrado, sin marca de papelera
                // propia) es el mismo archivo: se marca como lo que es, sin duplicarlo.
                if (Deletions.FirstOrDefault(d => !InTrash(d) && !d.Path.EndsWith('/') && CloudId(d) == id) is { } same)
                {
                    store.SetActivityRemoteId(same.Id, "@" + id);
                    adopted[same.Id] = same with { RemoteId = "@" + id };
                    continue;
                }

                var entry = new ActivityEntry(
                    node.Modified ?? DateTimeOffset.Now, folder, OperationType.RecycleRemote, path, "@" + id, Content: node.Content);
                added.Add(entry with { Id = store.AddActivity(entry) });
            }

            // Lo que ya no está en la papelera de la nube (restaurado o borrado desde otro equipo) sale de la lista.
            var gone = known.Where(d => !d.Path.EndsWith('/') && !files.ContainsKey(CloudId(d)!)).ToList();
            gone.ForEach(g => store.RemoveActivity(g.Id));

            if (added.Count > 0 || gone.Count > 0 || adopted.Count > 0)
            {
                lock (_statusLock)
                {
                    for (var i = 0; i < _deletions.Count; i++)
                    {
                        if (adopted.TryGetValue(_deletions[i].Id, out var marked))
                        {
                            _deletions[i] = marked;
                        }
                    }

                    for (var i = 0; i < _activity.Count; i++)
                    {
                        if (adopted.TryGetValue(_activity[i].Id, out var marked))
                        {
                            _activity[i] = marked;
                        }
                    }

                    _deletions.RemoveAll(d => gone.Any(g => g.Id == d.Id));
                    _activity.RemoveAll(d => gone.Any(g => g.Id == d.Id));
                    _deletions.AddRange(added);
                    _deletions.Sort((a, b) => b.Id.CompareTo(a.Id));
                }

                Changed?.Invoke(this, EventArgs.Empty);
            }
        }
        catch (CloudException)
        {
            // Sin conexión se queda la lista que había.
        }
    }

    /// <summary>Lo que lleva más de <see cref="TrashDays"/> días en la papelera propia pasa a la de OneDrive.</summary>
    public Task ExpireTrashAsync(CancellationToken cancellationToken) => LockedAsync(() => ExpireTrashNowAsync(cancellationToken), cancellationToken);

    private async Task ExpireTrashNowAsync(CancellationToken cancellationToken)
    {
        var limit = DateTimeOffset.Now.AddDays(-TrashDays);
        if (!Deletions.Any(d => InTrash(d) && d.At < limit))
        {
            return;
        }

        try
        {
            await EmptyNowAsync(cancellationToken, d => InTrash(d) && d.At < limit, quiet: true);
        }
        catch (CloudException)
        {
            // Sin conexión o con la nube ocupada: se intentará en la próxima ronda.
        }
    }

    public void Dispose()
    {
        store.Dispose();
        _gate.Dispose();
        _restoring.Dispose();
    }

    private void RememberSynced(string folderId)
    {
        var cache = store.GetHashCache(folderId);
        var items = new Dictionary<string, SyncedFile?>(StringComparer.OrdinalIgnoreCase);
        var ids = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var item in store.GetBase(folderId))
        {
            ids[item.Path] = item.RemoteId;
            if (item.Kind == ItemKind.Folder)
            {
                items[item.Path] = null;
            }
            else if (cache.TryGetValue(item.Path, out var seen) && seen.Hash == item.Content?.Hash)
            {
                items[item.Path] = new SyncedFile(seen.Size, seen.ModifiedTicks);
            }
        }

        lock (_statusLock)
        {
            _synced[folderId] = items;
            _ids[folderId] = ids;
        }
    }

    private async Task SyncAsync(SyncFolder folder, CancellationToken cancellationToken)
    {
        var previous = Status.First(s => s.Folder.Id == folder.Id);
        var syncing = previous with { State = FolderState.Syncing, Detail = "Buscando cambios…" };
        Report(syncing);
        var done = new List<OperationType>();

        // Se cuentan las empezadas, salgan bien o no; cada ronda dice cuántas quedan.
        var (started, count) = (0, 0);

        void Planned(SyncPlan plan) => count = started + plan.Operations.Count(o => IsTransfer(o.Type));

        void Progress(SyncOperation operation, bool completed)
        {
            if (Verb(operation.Type) is not { } verb)
            {
                return; // Ajustes internos que no cambian ningún archivo.
            }

            var path = operation.NewPath is { } renamed && operation.Type is OperationType.MoveLocal or OperationType.MoveRemote
                ? renamed
                : operation.Path;
            if (IsTransfer(operation.Type))
            {
                if (!completed)
                {
                    started++;
                }

                var size = operation.Type == OperationType.Upload ? operation.Local?.Content?.Size : operation.Remote?.Content?.Size;
                SetTransfer(completed
                    ? null
                    : new Transfer(folder.Name, operation.Type, path, size >= PlanExecutor.PercentFrom ? 0 : null, started, count));
            }

            if (!completed)
            {
                Report(syncing with { Detail = $"{verb} {path}" });
                return;
            }

            done.Add(operation.Type);
            var kind = operation.Local?.Kind ?? operation.Remote?.Kind ?? operation.Base?.Kind;
            var deletion = operation.Type is OperationType.RecycleLocal or OperationType.RecycleRemote;
            var remoteId = deletion ? operation.Remote?.RemoteId ?? operation.Base?.RemoteId : null;
            if (operation.Type == OperationType.RecycleRemote && remoteId is not null && Config.PersonFolderId is not null)
            {
                remoteId = "@" + remoteId; // Está en la papelera propia, no en la de OneDrive.
            }

            var entry = new ActivityEntry(
                DateTimeOffset.Now, folder.Name, operation.Type, kind == ItemKind.Folder ? path + "/" : path,
                remoteId, Content: deletion ? operation.Base?.Content : null);
            entry = entry with { Id = store.AddActivity(entry) };
            lock (_statusLock)
            {
                if (deletion)
                {
                    _deletions.Insert(0, entry);
                }

                _activity.Insert(0, entry);
                if (_activity.Count > ActivityShown)
                {
                    _activity.RemoveAt(ActivityShown);
                }
            }
        }

        void Percent(SyncOperation operation, int value)
        {
            if (Verb(operation.Type) is { } verb)
            {
                SetTransfer(new Transfer(folder.Name, operation.Type, operation.Path, value, started, count));
                Report(syncing with { Detail = $"{verb} {operation.Path} · {value} %" });
            }
        }

        try
        {
            var runner = new SyncRunner(
                store, cloud, recycleBin, new SyncPairContext(folder.Id, folder.LocalPath, folder.CloudId, folder.Shared ? await SharedRootAsync(cancellationToken) : Config.PersonFolderId, folder.Name), deviceName,
                Progress, Percent, Planned);
            _approved.Remove(folder.Id, out var approved);

            // El escaneo y la base son síncronos: fuera del hilo de la interfaz.
            var result = await Task.Run(() => runner.RunAsync(approved, cancellationToken), cancellationToken);
            SetTransfer(null);
            RememberSynced(folder.Id);

            // Sin nada pendiente, cualquier temporal que quede es de algo que ya no se va a descargar.
            if (result.Plan.Status == PlanStatus.Ready && result.Skipped.Count == 0 && !_swept.Contains(folder.Id))
            {
                PartialDownload.RemoveLeftovers(folder.LocalPath);
                _swept.Add(folder.Id);
            }
            var summary = Summarize(done);
            var lastChange = done.Count > 0
                ? $"{summary} a las {DateTime.Now.ToString("t", CultureInfo.CurrentCulture)}"
                : previous.LastChange;
            Report(Describe(folder, result, previous.LastSync) with { Detail = summary, LastChange = lastChange });
        }
        catch (OperationCanceledException)
        {
            SetTransfer(null);
            Report(previous);
            throw;
        }
#pragma warning disable CA1031 // Un fallo en una carpeta se muestra y no detiene a las demás.
        catch (Exception error)
#pragma warning restore CA1031
        {
            SetTransfer(null);
            Report(new FolderStatus(folder, FolderState.Problem, error.Message, previous.LastSync));
        }
    }

    private static bool IsTransfer(OperationType type) =>
        type is OperationType.Upload or OperationType.Download or OperationType.KeepBoth;

    private static string? Verb(OperationType type) => type switch
    {
        OperationType.Upload => "Subiendo",
        OperationType.Download => "Descargando",
        OperationType.KeepBoth => "Guardando las dos versiones de",
        OperationType.RecycleLocal or OperationType.RecycleRemote => "Enviando a la papelera",
        OperationType.MoveLocal or OperationType.MoveRemote => "Moviendo",
        OperationType.CreateLocalFolder or OperationType.CreateRemoteFolder => "Creando la carpeta",
        _ => null,
    };

    private static string Summarize(List<OperationType> done)
    {
        var parts = new List<string>();
        void Add(string one, string many, params OperationType[] types)
        {
            var count = done.Count(types.Contains);
            if (count > 0)
            {
                parts.Add($"{count} {(count == 1 ? one : many)}");
            }
        }

        Add("subido", "subidos", OperationType.Upload);
        Add("descargado", "descargados", OperationType.Download);
        Add("borrado", "borrados", OperationType.RecycleLocal, OperationType.RecycleRemote);
        Add("movido", "movidos", OperationType.MoveLocal, OperationType.MoveRemote);
        Add("conflicto", "conflictos", OperationType.KeepBoth);
        Add("carpeta nueva", "carpetas nuevas", OperationType.CreateLocalFolder, OperationType.CreateRemoteFolder);
        return parts.Count == 0 ? "Sin cambios" : string.Join(", ", parts);
    }

    private FolderStatus Describe(SyncFolder folder, CycleResult result, DateTimeOffset? lastSync)
    {
        var held = result.Plan.HeldDeletions;
        _heldIds[folder.Id] = held.Select(o => o.Base!.RemoteId).ToList();

        if (held.Count > 0)
        {
            return new FolderStatus(
                folder, FolderState.NeedsConfirmation, $"Hay {held.Count} borrados esperando tu confirmación.",
                lastSync, held.Select(o => o.Path).ToList());
        }

        var issue = result.Skipped.Concat(result.Plan.Issues).FirstOrDefault();
        if (result.Plan.Status != PlanStatus.Ready || issue is not null)
        {
            var message = issue is null ? "En pausa." : issue.Path.Length == 0 ? issue.Reason : $"{issue.Path}: {issue.Reason}";
            return new FolderStatus(folder, FolderState.Problem, message, lastSync);
        }

        return new FolderStatus(folder, FolderState.UpToDate, LastSync: DateTimeOffset.Now);
    }

    private void Report(FolderStatus status)
    {
        lock (_statusLock)
        {
            _status[status.Folder.Id] = status;
        }

        Changed?.Invoke(this, EventArgs.Empty);
    }

    private void Forget(string id)
    {
        lock (_statusLock)
        {
            _status.Remove(id);
        }

        _heldIds.Remove(id);
        _approved.Remove(id);
    }

    private void Save(AppConfig config)
    {
        configStore.Save(config);
        Config = config;
        Changed?.Invoke(this, EventArgs.Empty);
    }

    private async Task LockedAsync(Func<Task> action, CancellationToken cancellationToken)
    {
        await _gate.WaitAsync(cancellationToken);
        try
        {
            await action();
        }
        finally
        {
            _gate.Release();
        }
    }
}
