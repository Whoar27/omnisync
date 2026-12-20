namespace OmniSync.Core.Sync;

/// <summary>
/// Comparación de tres vías (base, local, nube). No toca disco ni red.
/// Un plan es una ronda: lo que dependa de otra operación se deja para la siguiente.
/// </summary>
public static class SyncPlanner
{
    private const int MassDeletionAbsolute = 50;
    private const int MassDeletionMinimum = 10;

    private static readonly StringComparer PathComparer = StringComparer.OrdinalIgnoreCase;

    public static SyncPlan Plan(SyncSnapshot snapshot)
    {
        ArgumentNullException.ThrowIfNull(snapshot);

        if (!snapshot.LocalComplete)
        {
            return Paused("", "La carpeta local no está disponible o no se pudo escanear completa.");
        }

        if (!snapshot.RemoteComplete)
        {
            return Paused("", "La carpeta en la nube no está disponible o el listado está incompleto.");
        }

        var baseItems = snapshot.BaseTrusted ? snapshot.Base : [];

        var badPath = FindBadPath(baseItems.Select(i => i.Path))
            ?? FindBadPath(snapshot.Local.Select(i => i.Path))
            ?? FindBadPath(snapshot.Remote.Select(i => i.Path));
        if (badPath is not null)
        {
            return Paused(badPath, "Ruta no válida o repetida (incluso si solo cambian las mayúsculas).");
        }

        baseItems = baseItems.Where(i => !IsIgnored(i.Path, snapshot.ExcludedPaths)).ToList();
        snapshot = snapshot with
        {
            Local = snapshot.Local.Where(i => !IsIgnored(i.Path, snapshot.ExcludedPaths)).ToList(),
            Remote = snapshot.Remote.Where(i => !IsIgnored(i.Path, snapshot.ExcludedPaths)).ToList(),
        };

        var issues = new List<SyncIssue>();
        var operations = Match(baseItems, snapshot.Local, snapshot.Remote)
            .Select(entry => Decide(entry, issues))
            .OfType<SyncOperation>()
            .ToList();

        NameConflictCopies(operations, snapshot);
        ProtectFolders(operations, snapshot);
        var wanted = operations.ToList();
        var blocked = DeferOccupiedTargets(operations, snapshot);
        DeferWithoutParent(operations, snapshot);
        DeferAfterFolderMove(operations);
        var held = HoldMassDeletions(
            operations,
            snapshot.ApprovedDeletions,
            snapshot.DeletedThisCycle,
            Math.Max(baseItems.Count, snapshot.BaseCountAtCycleStart));

        if (operations.Count == 0 && held.Count == 0)
        {
            UnblockNameClash(operations, blocked, snapshot);

            if (operations.Count == 0 && issues.Count == 0)
            {
                ForgetStuckMoves(operations, wanted);
            }
        }

        return new SyncPlan(PlanStatus.Ready, Order(operations), held, issues);
    }

    /// <summary>Archivos del sistema y temporales que nunca se sincronizan.</summary>
    public static bool IsIgnoredName(string name)
    {
        ArgumentNullException.ThrowIfNull(name);

        return name.StartsWith("~$", StringComparison.Ordinal)
            || name.EndsWith(".tmp", StringComparison.OrdinalIgnoreCase)
            || name.EndsWith(".omnisync-part", StringComparison.OrdinalIgnoreCase)
            || name.EndsWith(".omnisync-old", StringComparison.OrdinalIgnoreCase)
            || name.Equals("desktop.ini", StringComparison.OrdinalIgnoreCase)
            || name.Equals("thumbs.db", StringComparison.OrdinalIgnoreCase);
    }

    private static bool IsIgnored(string path, IReadOnlySet<string> excluded) =>
        path.Split('/').Any(IsIgnoredName)
        || excluded.Any(e => Same(path, e) || IsUnder(path, e));

    private static SyncPlan Paused(string path, string reason) =>
        new(PlanStatus.Paused, [], [], [new SyncIssue(path, reason)]);

    private static string? FindBadPath(IEnumerable<string> paths)
    {
        var seen = new HashSet<string>(PathComparer);
        foreach (var path in paths)
        {
            var invalid = string.IsNullOrEmpty(path)
                || path.Contains('\\', StringComparison.Ordinal)
                || path.Contains(':', StringComparison.Ordinal)
                || path.Split('/').Any(part => part is "" or "." or "..");

            if (invalid || !seen.Add(path))
            {
                return path;
            }
        }

        return null;
    }

    private sealed class Entry
    {
        public BaseItem? Base { get; init; }

        public LocalItem? Local { get; set; }

        public RemoteItem? Remote { get; set; }
    }

    private static List<Entry> Match(
        IReadOnlyList<BaseItem> baseItems,
        IReadOnlyList<LocalItem> local,
        IReadOnlyList<RemoteItem> remote)
    {
        var entries = baseItems.Select(b => new Entry { Base = b }).ToList();
        var freeLocal = local.ToList();
        var freeRemote = remote.ToList();

        // Local: primero la misma ruta (muchos programas guardan reemplazando el archivo,
        // lo que cambia su identificador); después el identificador, para reconocer renombrados.
        Claim(entries, freeLocal, e => e.Local is null, (e, l) => Same(e.Base!.Path, l.Path) && e.Base.Kind == l.Kind, (e, l) => e.Local = l);
        Claim(entries, freeLocal, e => e.Local is null && e.Base!.LocalId is not null, (e, l) => e.Base!.LocalId == l.LocalId && e.Base.Kind == l.Kind, (e, l) => e.Local = l);

        // Nube: el identificador es fiable; la ruta cubre "borrado y creado de nuevo".
        Claim(entries, freeRemote, e => e.Remote is null, (e, r) => e.Base!.RemoteId == r.RemoteId && e.Base.Kind == r.Kind, (e, r) => e.Remote = r);
        Claim(entries, freeRemote, e => e.Remote is null, (e, r) => Same(e.Base!.Path, r.Path) && e.Base.Kind == r.Kind, (e, r) => e.Remote = r);

        // Elementos sin base: se emparejan por ruta.
        var newRemote = freeRemote.ToDictionary(r => r.Path, PathComparer);
        foreach (var l in freeLocal)
        {
            var entry = new Entry { Local = l };
            if (newRemote.TryGetValue(l.Path, out var r) && r.Kind == l.Kind)
            {
                entry.Remote = r;
                newRemote.Remove(l.Path);
            }

            entries.Add(entry);
        }

        entries.AddRange(newRemote.Values.Select(r => new Entry { Remote = r }));
        return entries;
    }

    private static void Claim<T>(
        List<Entry> entries,
        List<T> free,
        Func<Entry, bool> wants,
        Func<Entry, T, bool> matches,
        Action<Entry, T> assign)
    {
        foreach (var entry in entries.Where(wants))
        {
            var index = free.FindIndex(item => matches(entry, item));
            if (index >= 0)
            {
                assign(entry, free[index]);
                free.RemoveAt(index);
            }
        }
    }

    private static SyncOperation? Decide(Entry entry, List<SyncIssue> issues)
    {
        var (b, l, r) = (entry.Base, entry.Local, entry.Remote);

        // Lo que no se puede leer no se toca: no es un borrado ni un cambio.
        if (l is { Kind: ItemKind.File, Content: null })
        {
            issues.Add(new SyncIssue(l.Path, "No se pudo leer el archivo local."));
            return null;
        }

        if (r is { Kind: ItemKind.File, Content: null })
        {
            issues.Add(new SyncIssue(r.Path, "La nube todavía no entrega el hash del archivo."));
            return null;
        }

        SyncOperation Op(OperationType type, string path, string? newPath = null) => new(type, path, newPath, l, r, b);

        if (b is null)
        {
            if (l is not null && r is not null)
            {
                return l.Content == r.Content ? Op(OperationType.RecordBase, l.Path) : Op(OperationType.KeepBoth, l.Path);
            }

            return l is not null ? Push(Op, l) : Pull(Op, r!);
        }

        if (l is null && r is null)
        {
            return Op(OperationType.ForgetBase, b.Path);
        }

        if (l is null)
        {
            // Modificar o mover gana a borrar.
            var changed = r!.Path != b.Path || r.Content != b.Content;
            return changed ? Pull(Op, r) : Op(OperationType.RecycleRemote, r.Path);
        }

        if (r is null)
        {
            var changed = l.Path != b.Path || l.Content != b.Content;
            return changed ? Push(Op, l) : Op(OperationType.RecycleLocal, l.Path);
        }

        // Primero se igualan las rutas; el contenido se resuelve en la ronda siguiente.
        if (l.Path != r.Path)
        {
            // Si ambos renombraron distinto, gana el nombre de la nube.
            return r.Path != b.Path
                ? Op(OperationType.MoveLocal, l.Path, r.Path)
                : Op(OperationType.MoveRemote, r.Path, l.Path);
        }

        if (l.Path != b.Path)
        {
            return Op(OperationType.UpdateBasePath, b.Path, l.Path);
        }

        var localChanged = l.Content != b.Content;
        var remoteChanged = r.Content != b.Content;

        if (localChanged && remoteChanged)
        {
            return l.Content == r.Content ? Op(OperationType.RecordBase, l.Path) : Op(OperationType.KeepBoth, l.Path);
        }

        if (localChanged)
        {
            return Op(OperationType.Upload, l.Path);
        }

        if (remoteChanged)
        {
            return Op(OperationType.Download, r.Path);
        }

        // El contenido es el mismo, pero cambió un identificador.
        var newIdentity = r.RemoteId != b.RemoteId || (l.LocalId is not null && l.LocalId != b.LocalId);
        return newIdentity ? Op(OperationType.RecordBase, l.Path) : null;
    }

    private static SyncOperation Push(Func<OperationType, string, string?, SyncOperation> op, LocalItem item) =>
        op(item.Kind == ItemKind.Folder ? OperationType.CreateRemoteFolder : OperationType.Upload, item.Path, null);

    private static SyncOperation Pull(Func<OperationType, string, string?, SyncOperation> op, RemoteItem item) =>
        op(item.Kind == ItemKind.Folder ? OperationType.CreateLocalFolder : OperationType.Download, item.Path, null);

    private static void NameConflictCopies(List<SyncOperation> operations, SyncSnapshot snapshot)
    {
        var taken = UsedPaths(snapshot);
        for (var i = 0; i < operations.Count; i++)
        {
            if (operations[i].Type == OperationType.KeepBoth)
            {
                operations[i] = operations[i] with { NewPath = ConflictName(operations[i].Path, snapshot.DeviceName, taken) };
            }
        }
    }

    private static HashSet<string> UsedPaths(SyncSnapshot snapshot) => snapshot.Local.Select(i => i.Path)
        .Concat(snapshot.Remote.Select(i => i.Path))
        .Concat(snapshot.Base.Select(i => i.Path))
        .ToHashSet(PathComparer);

    private static string ConflictName(string path, string device, HashSet<string> taken)
    {
        var slash = path.LastIndexOf('/');
        var folder = path[..(slash + 1)];
        var name = path[(slash + 1)..];
        var dot = name.LastIndexOf('.');
        var (stem, extension) = dot > 0 ? (name[..dot], name[dot..]) : (name, "");

        var candidate = $"{folder}{stem}-{device}{extension}";
        for (var number = 2; !taken.Add(candidate); number++)
        {
            candidate = $"{folder}{stem}-{device}-{number}{extension}";
        }

        return candidate;
    }

    /// <summary>
    /// Borrar una carpeta se lleva todo lo que contiene, así que solo se hace si cada elemento
    /// que hay dentro también se va a borrar.
    /// </summary>
    private static void ProtectFolders(List<SyncOperation> operations, SyncSnapshot snapshot)
    {
        // De la más profunda a la menos, para que la decisión de una hija llegue a la madre.
        var folders = operations
            .Where(o => o.Type is OperationType.RecycleLocal or OperationType.RecycleRemote)
            .Where(o => o.Base!.Kind == ItemKind.Folder)
            .OrderByDescending(o => Depth(o.Path))
            .ToList();

        foreach (var folder in folders)
        {
            var remoteSide = folder.Type == OperationType.RecycleRemote;
            var contents = remoteSide
                ? snapshot.Remote.Select(i => i.Path)
                : snapshot.Local.Select(i => i.Path);
            var inside = contents.Where(p => IsUnder(p, folder.Path)).ToList();

            var recycled = operations
                .Where(o => o.Type == folder.Type)
                .Select(o => o.Path)
                .ToHashSet(PathComparer);

            var keepsExcluded = snapshot.ExcludedPaths.Any(p => IsUnder(p, folder.Path));
            if (!keepsExcluded && inside.All(recycled.Contains))
            {
                continue;
            }

            var index = operations.IndexOf(folder);
            // Algo nuevo, cambiado o movido hacia dentro obliga a recuperar la carpeta.
            var (transfer, create, move) = remoteSide
                ? (OperationType.Download, OperationType.CreateLocalFolder, OperationType.MoveLocal)
                : (OperationType.Upload, OperationType.CreateRemoteFolder, OperationType.MoveRemote);
            var hasContentToKeep = operations.Any(o =>
                ((o.Type == transfer || o.Type == create) && IsUnder(o.Path, folder.Path))
                || (o.Type == move && IsUnder(o.NewPath!, folder.Path)));

            if (hasContentToKeep)
            {
                operations[index] = folder with
                {
                    Type = remoteSide ? OperationType.CreateLocalFolder : OperationType.CreateRemoteFolder,
                };
            }
            else
            {
                operations.RemoveAt(index);
            }
        }
    }

    /// <summary>
    /// Mover una carpeta cambia las rutas de todo su contenido. Se hace una por ronda y lo que
    /// dependa de sus rutas espera a la siguiente.
    /// </summary>
    private static void DeferAfterFolderMove(List<SyncOperation> operations)
    {
        var move = operations
            .Where(o => IsFolderMove(o) && !IsUnder(o.NewPath!, o.Path))
            .OrderBy(o => Depth(o.Path))
            .ThenBy(o => o.Path, PathComparer)
            .FirstOrDefault();

        // Los demás movimientos de carpeta esperan, incluidos los que aún son imposibles.
        operations.RemoveAll(o => o != move && IsFolderMove(o));

        if (move is not null)
        {
            string[] roots = [move.Path, move.NewPath!];
            operations.RemoveAll(o =>
                o != move
                && roots.Any(root => IsUnder(o.Path, root) || (o.NewPath is not null && IsUnder(o.NewPath, root))));
        }

        static bool IsFolderMove(SyncOperation o) =>
            o.Type is OperationType.MoveLocal or OperationType.MoveRemote && o.Base?.Kind == ItemKind.Folder;
    }

    /// <summary>
    /// Último recurso para movimientos que dependen unos de otros: se olvida la relación anterior.
    /// Sin base no se borra nada; cada lado recibe lo que le falte, aunque queden copias de más.
    /// </summary>
    private static void ForgetStuckMoves(List<SyncOperation> operations, List<SyncOperation> wanted) =>
        operations.AddRange(wanted
            .Where(o => o.Type is OperationType.MoveLocal or OperationType.MoveRemote && o.Base is not null)
            .Select(o => new SyncOperation(OperationType.ForgetBase, o.Base!.Path, Base: o.Base)));

    /// <summary>No se crea ni se mueve nada encima de algo que todavía ocupa ese nombre.</summary>
    private static List<SyncOperation> DeferOccupiedTargets(List<SyncOperation> operations, SyncSnapshot snapshot)
    {
        var local = snapshot.Local.Select(i => i.Path).ToHashSet(PathComparer);
        var remote = snapshot.Remote.Select(i => i.Path).ToHashSet(PathComparer);

        var blocked = operations.Where(o => o.Type switch
        {
            OperationType.CreateLocalFolder or OperationType.Download when o.Local is null => local.Contains(o.Path),
            OperationType.CreateRemoteFolder or OperationType.Upload when o.Remote is null => remote.Contains(o.Path),
            OperationType.MoveLocal => !Same(o.Path, o.NewPath!) && local.Contains(o.NewPath!),
            OperationType.MoveRemote => !Same(o.Path, o.NewPath!) && remote.Contains(o.NewPath!),
            _ => false,
        }).ToList();

        operations.RemoveAll(blocked.Contains);
        return blocked;
    }

    /// <summary>
    /// Si un choque de nombres impide avanzar (archivo contra carpeta, o algo movido donde otro lado
    /// creó algo), se aparta lo local con otro nombre. La ronda siguiente sincroniza ambos.
    /// </summary>
    private static void UnblockNameClash(
        List<SyncOperation> operations,
        List<SyncOperation> blocked,
        SyncSnapshot snapshot)
    {
        foreach (var operation in blocked)
        {
            var target = operation.NewPath ?? operation.Path;
            var occupant = snapshot.Local.FirstOrDefault(i => Same(i.Path, target));
            if (occupant is null || occupant is { Kind: ItemKind.File, Content: null })
            {
                continue;
            }

            var newPath = ConflictName(occupant.Path, snapshot.DeviceName, UsedPaths(snapshot));
            operations.Add(new SyncOperation(OperationType.MoveLocal, occupant.Path, newPath, occupant));
            return;
        }
    }

    /// <summary>Si la carpeta que debe contenerlo aún no existe ni se crea en esta ronda, espera.</summary>
    private static void DeferWithoutParent(List<SyncOperation> operations, SyncSnapshot snapshot)
    {
        var local = Folders(snapshot.Local.Select(i => (i.Path, i.Kind)), OperationType.CreateLocalFolder);
        var remote = Folders(snapshot.Remote.Select(i => (i.Path, i.Kind)), OperationType.CreateRemoteFolder);

        // Al quitar la creación de una carpeta, sus hijas también se quedan sin destino.
        foreach (var operation in operations.OrderBy(o => Depth(o.NewPath ?? o.Path)).ToList())
        {
            var (folders, target) = operation.Type switch
            {
                OperationType.CreateLocalFolder or OperationType.Download => (local, operation.Path),
                OperationType.CreateRemoteFolder or OperationType.Upload => (remote, operation.Path),
                OperationType.MoveLocal => (local, operation.NewPath),
                OperationType.MoveRemote => (remote, operation.NewPath),
                _ => (local, null),
            };

            var slash = target?.LastIndexOf('/') ?? -1;
            if (slash >= 0 && !folders.Contains(target![..slash]))
            {
                operations.Remove(operation);
                folders.Remove(target);
            }
        }

        HashSet<string> Folders(IEnumerable<(string Path, ItemKind Kind)> existing, OperationType create) => existing
            .Where(i => i.Kind == ItemKind.Folder)
            .Select(i => i.Path)
            .Concat(operations.Where(o => o.Type == create).Select(o => o.Path))
            .ToHashSet(PathComparer);
    }

    private static List<SyncOperation> HoldMassDeletions(
        List<SyncOperation> operations,
        IReadOnlySet<string> approved,
        int alreadyDeleted,
        int baseCount)
    {
        var deletions = operations
            .Where(o => o.Type is OperationType.RecycleLocal or OperationType.RecycleRemote)
            .ToList();
        var pending = deletions.Where(o => !approved.Contains(o.Base!.RemoteId)).ToList();

        var total = pending.Count + alreadyDeleted;
        var massive = pending.Count > 0
            && (total > MassDeletionAbsolute || (total >= MassDeletionMinimum && total * 4 > baseCount));
        if (!massive)
        {
            return [];
        }

        // Se retienen todos, también las carpetas: borrar una se llevaría su contenido.
        operations.RemoveAll(deletions.Contains);
        return deletions;
    }

    private static List<SyncOperation> Order(List<SyncOperation> operations) => operations
        .OrderBy(Phase)
        .ThenBy(o => Phase(o) == 3 ? -Depth(o.Path) : Depth(o.Path))
        .ThenBy(o => o.Path, PathComparer)
        .ToList();

    private static int Phase(SyncOperation operation) => operation.Type switch
    {
        OperationType.CreateLocalFolder or OperationType.CreateRemoteFolder => 0,
        OperationType.MoveLocal or OperationType.MoveRemote => 1,
        OperationType.RecycleLocal or OperationType.RecycleRemote => 3,
        _ => 2,
    };

    private static int Depth(string path) => path.Count(c => c == '/');

    private static bool Same(string a, string b) => PathComparer.Equals(a, b);

    private static bool IsUnder(string path, string folder) =>
        path.StartsWith(folder + "/", StringComparison.OrdinalIgnoreCase);
}
