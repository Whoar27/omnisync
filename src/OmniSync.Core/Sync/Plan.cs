namespace OmniSync.Core.Sync;

public sealed record SyncSnapshot
{
    public IReadOnlyList<BaseItem> Base { get; init; } = [];

    public IReadOnlyList<LocalItem> Local { get; init; } = [];

    public IReadOnlyList<RemoteItem> Remote { get; init; } = [];

    /// <summary>La carpeta raíz existe y el escaneo terminó completo y sin errores de listado.</summary>
    public required bool LocalComplete { get; init; }

    /// <summary>La carpeta raíz existe en la nube y el listado está completo.</summary>
    public required bool RemoteComplete { get; init; }

    /// <summary>False si la base de datos se perdió o está dañada: se ignora y no se borra nada.</summary>
    public bool BaseTrusted { get; init; } = true;

    /// <summary>Borrados masivos que la persona ya confirmó, por identificador remoto.</summary>
    /// <summary>Borrados ya hechos en este ciclo, para que repartirlos en rondas no evite el umbral.</summary>
    public int DeletedThisCycle { get; init; }

    /// <summary>Tamaño de la base antes del primer borrado del ciclo; 0 si aún no hubo ninguno.</summary>
    public int BaseCountAtCycleStart { get; init; }

    public IReadOnlySet<string> ApprovedDeletions { get; init; } = new HashSet<string>();

    /// <summary>
    /// Rutas que no se sincronizan (enlaces, archivos solo en línea). Ni ellas ni su contenido
    /// generan operaciones, y una carpeta que las contenga no se borra.
    /// </summary>
    public IReadOnlySet<string> ExcludedPaths { get; init; } = new HashSet<string>();

    public required string DeviceName { get; init; }
}

// El orden de los valores no es el de ejecución; el plan ya viene ordenado.
public enum OperationType
{
    CreateLocalFolder,
    CreateRemoteFolder,
    MoveLocal,
    MoveRemote,
    Download,
    Upload,

    /// <summary>Renombrar el archivo local a <see cref="SyncOperation.NewPath"/> y descargar el remoto.</summary>
    KeepBoth,
    RecycleLocal,
    RecycleRemote,

    /// <summary>Ambos lados ya coinciden: solo anotar la base.</summary>
    RecordBase,

    /// <summary>Ambos lados se movieron igual: actualizar solo la ruta de la base.</summary>
    UpdateBasePath,
    ForgetBase,
}

/// <summary>
/// Lleva lo que se vio al planificar, para que el ejecutor vuelva a comprobarlo antes de actuar.
/// Al confirmar una operación, el ejecutor sustituye la entrada <see cref="Base"/> (nunca añade otra).
/// Un movimiento de carpeta arrastra las rutas base de su contenido; UpdateBasePath solo la suya.
/// </summary>
public sealed record SyncOperation(
    OperationType Type,
    string Path,
    string? NewPath = null,
    LocalItem? Local = null,
    RemoteItem? Remote = null,
    BaseItem? Base = null);

public enum PlanStatus
{
    Ready,

    /// <summary>No es seguro hacer nada con este par.</summary>
    Paused,
}

public sealed record SyncIssue(string Path, string Reason);

/// <param name="HeldDeletions">Borrados retenidos hasta que la persona los confirme.</param>
public sealed record SyncPlan(
    PlanStatus Status,
    IReadOnlyList<SyncOperation> Operations,
    IReadOnlyList<SyncOperation> HeldDeletions,
    IReadOnlyList<SyncIssue> Issues);
