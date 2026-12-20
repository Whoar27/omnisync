using System.Globalization;
using OmniSync.Core.Setup;
using OmniSync.Core.Sync;
using OmniSync.Infrastructure.Data;
using OmniSync.Infrastructure.Execution;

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
    string deviceName) : IDisposable
{
    private const int ActivityShown = 100;

    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly Dictionary<string, FolderStatus> _status = [];
    private readonly Dictionary<string, IReadOnlyList<string>> _heldIds = [];
    private readonly Dictionary<string, HashSet<string>> _approved = [];
    private readonly Lock _statusLock = new();
    private readonly HashSet<string> _swept = [];

    // Por carpeta: rutas sincronizadas. Las carpetas van sin datos.
    private readonly Dictionary<string, Dictionary<string, SyncedFile?>> _synced = [];
    private readonly List<ActivityEntry> _activity = [.. store.GetActivity(ActivityShown)];

    private readonly List<ActivityEntry> _deletions = [.. store.GetDeletions(ActivityShown)];

    public event EventHandler? Changed;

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

    /// <summary>
    /// Saca de la papelera de OneDrive lo borrado; la siguiente sincronización lo descarga. Si era
    /// algo de una carpeta borrada, o una carpeta con contenido, se restaura todo lo que haga falta.
    /// </summary>
    /// <returns>Cuántos elementos de dentro no se pudieron restaurar.</returns>
    public async Task<int> RestoreAsync(ActivityEntry entry, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(entry);

        if (entry.RemoteId is null)
        {
            throw new CloudException("Ese borrado es anterior a esta versión: no se puede restaurar desde aquí.");
        }

        var related = Deletions
            .Where(d => d.Folder == entry.Folder && d.RemoteId is not null && d.Id != entry.Id)
            .ToList();
        var parents = related
            .Where(d => d.Path.EndsWith('/') && entry.Path.StartsWith(d.Path, StringComparison.OrdinalIgnoreCase))
            .OrderBy(d => d.Path.Length);
        var children = entry.Path.EndsWith('/')
            ? related.Where(d => d.Path.StartsWith(entry.Path, StringComparison.OrdinalIgnoreCase)).OrderBy(d => d.Path.Length)
            : Enumerable.Empty<ActivityEntry>();

        var restored = new List<ActivityEntry>();
        var failed = 0;
        foreach (var parent in parents.ToList())
        {
            try
            {
                await cloud.RestoreAsync(parent.RemoteId!, cancellationToken);
                restored.Add(parent);
            }
            catch (CloudException)
            {
                // Puede que ya esté; si de verdad falta, fallará lo de dentro.
            }
        }

        await cloud.RestoreAsync(entry.RemoteId, cancellationToken);
        restored.Add(entry);

        foreach (var child in children.ToList())
        {
            try
            {
                await cloud.RestoreAsync(child.RemoteId!, cancellationToken);
                restored.Add(child);
            }
            catch (CloudException)
            {
                failed++;
            }
        }

        lock (_statusLock)
        {
            _deletions.RemoveAll(d => restored.Any(r => r.Id == d.Id));
            _activity.RemoveAll(d => restored.Any(r => r.Id == d.Id));
        }

        // La base de datos solo se toca con el turno, que puede tardar si hay una subida en curso.
        _ = LockedAsync(() =>
        {
            restored.ForEach(r => store.RemoveActivity(r.Id));
            return Task.CompletedTask;
        }, CancellationToken.None);
        Changed?.Invoke(this, EventArgs.Empty);
        return failed;
    }

    public Task<(long Used, long Total)> GetQuotaAsync(CancellationToken cancellationToken) =>
        folders.GetQuotaAsync(cancellationToken);

    /// <summary>Nombres de las personas que ya tienen carpeta en la nube.</summary>
    public async Task<IReadOnlyList<string>> ListPeopleAsync(CancellationToken cancellationToken)
    {
        var root = await folders.EnsureAppFolderAsync(cancellationToken);
        return (await folders.ListFoldersAsync(root, cancellationToken)).Select(f => f.Name).Order().ToList();
    }

    public Task SetPersonAsync(string name, CancellationToken cancellationToken) => LockedAsync(async () =>
    {
        var clean = FolderRules.CleanName(name) ?? throw new ArgumentException("Ese nombre no es válido.", nameof(name));
        if (Config.Folders.Count > 0 && !string.Equals(clean, Config.Person, StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException("Quita las carpetas antes de cambiar de persona.");
        }

        var root = await folders.EnsureAppFolderAsync(cancellationToken);
        var person = await folders.EnsureFolderAsync(root, clean, cancellationToken);
        Save(Config with { Person = person.Name, PersonFolderId = person.Id });
    }, cancellationToken);

    /// <summary>Con otra cuenta las carpetas configuradas ya no valen: se quitan, sin borrar archivos.</summary>
    public Task UseAccountAsync(string account) => LockedAsync(() =>
    {
        if (string.Equals(Config.Account, account, StringComparison.OrdinalIgnoreCase))
        {
            return Task.CompletedTask;
        }

        var previous = Config;
        Save(previous.Account is null ? previous with { Account = account } : new AppConfig { Account = account, Theme = previous.Theme });
        if (previous.Account is not null)
        {
            foreach (var folder in previous.Folders)
            {
                store.ResetPair(folder.Id);
                Forget(folder.Id);
            }
        }

        return Task.CompletedTask;
    }, CancellationToken.None);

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

    public Task SetThemeAsync(AppTheme theme) => LockedAsync(() =>
    {
        Save(Config with { Theme = theme });
        return Task.CompletedTask;
    }, CancellationToken.None);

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

            await SyncAsync(folder, cancellationToken);
        }
    }, cancellationToken);

    public void Dispose()
    {
        store.Dispose();
        _gate.Dispose();
    }

    private void RememberSynced(string folderId)
    {
        var cache = store.GetHashCache(folderId);
        var items = new Dictionary<string, SyncedFile?>(StringComparer.OrdinalIgnoreCase);
        foreach (var item in store.GetBase(folderId))
        {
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
            var entry = new ActivityEntry(
                DateTimeOffset.Now, folder.Name, operation.Type, kind == ItemKind.Folder ? path + "/" : path,
                deletion ? operation.Remote?.RemoteId ?? operation.Base?.RemoteId : null);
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
                store, cloud, recycleBin, new SyncPairContext(folder.Id, folder.LocalPath, folder.CloudId), deviceName,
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
