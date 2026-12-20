using System.Globalization;
using Microsoft.Data.Sqlite;
using OmniSync.Core.Sync;
using OmniSync.Infrastructure.Local;

namespace OmniSync.Infrastructure.Data;

/// <summary>Un elemento de la nube como lo entrega la consulta de cambios: por identificadores.</summary>
public sealed record RemoteNode(string Id, string ParentId, string Name, ItemKind Kind, FileContent? Content = null, string? ETag = null, DateTimeOffset? Modified = null);

/// <summary>Algo que se hizo con un archivo o carpeta, para contárselo a la persona.</summary>
/// <param name="Path">Termina en «/» si es una carpeta.</param>
public sealed record ActivityEntry(
    DateTimeOffset At, string Folder, OperationType Type, string Path, string? RemoteId = null, long Id = 0, FileContent? Content = null);

public sealed record UploadSession(string Path, FileContent Content, string Url);

public sealed record PendingOperation(long Id, OperationType Type, string Path, string? NewPath);

/// <summary>
/// Estado local en SQLite. Cada método que escribe es una sola transacción:
/// ante un corte, queda todo o nada. No es seguro para usarse desde varios hilos a la vez.
/// </summary>
public sealed class SyncStore : IDisposable
{
    private const int SchemaVersion = 5;

    // Microsoft descarta las sesiones de subida a los pocos días.
    private static readonly TimeSpan UploadKept = TimeSpan.FromDays(7);
    private const int ActivityKept = 500;
    private const int DeletionDays = 30;

    private readonly SqliteConnection _connection;

    private SyncStore(SqliteConnection connection, bool recovered)
    {
        _connection = connection;
        Recovered = recovered;
    }

    /// <summary>True si la base anterior estaba dañada y se apartó: no se debe borrar nada.</summary>
    public bool Recovered { get; }

    public static SyncStore Open(string file)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(file))!);
        try
        {
            return new SyncStore(Connect(file), recovered: false);
        }
        catch (SqliteException error) when (error.SqliteErrorCode is 11 or 26) // Dañada o no es una base.
        {
            // Se conserva para poder revisarla; nunca se elimina.
            var suffix = ".dañada-" + DateTime.UtcNow.ToString("yyyyMMddHHmmssfff", CultureInfo.InvariantCulture);
            foreach (var part in new[] { "", "-wal", "-shm" })
            {
                if (File.Exists(file + part))
                {
                    File.Move(file + part, file + suffix + part);
                }
            }

            return new SyncStore(Connect(file), recovered: true);
        }
    }

    private static SqliteConnection Connect(string file)
    {
        var connection = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = file, Pooling = false }.ToString());
        try
        {
            connection.Open();
            Run(connection, "PRAGMA journal_mode=WAL; PRAGMA synchronous=FULL;");
            if ((string)Scalar(connection, "PRAGMA quick_check")! != "ok")
            {
                throw new SqliteException("La base de datos está dañada.", 11);
            }

            var version = (long)Scalar(connection, "PRAGMA user_version")!;
            if (version > SchemaVersion)
            {
                throw new InvalidOperationException("La base de datos es de una versión más nueva de OmniSync.");
            }

            if (version == 0)
            {
                using var transaction = connection.BeginTransaction();
                Run(connection, """
                    CREATE TABLE base_item (
                        pair TEXT, key TEXT, path TEXT NOT NULL, kind INTEGER NOT NULL,
                        remote_id TEXT NOT NULL, local_id TEXT, size INTEGER, hash TEXT,
                        PRIMARY KEY (pair, key));
                    CREATE TABLE remote_node (
                        pair TEXT, id TEXT, parent_id TEXT NOT NULL, name TEXT NOT NULL,
                        kind INTEGER NOT NULL, size INTEGER, hash TEXT, etag TEXT,
                        PRIMARY KEY (pair, id));
                    CREATE TABLE remote_cursor (pair TEXT PRIMARY KEY, cursor TEXT NOT NULL);
                    CREATE TABLE hash_cache (
                        pair TEXT, path TEXT, size INTEGER, modified INTEGER, local_id TEXT, hash TEXT,
                        PRIMARY KEY (pair, path));
                    CREATE TABLE operation (
                        id INTEGER PRIMARY KEY AUTOINCREMENT, pair TEXT NOT NULL, type INTEGER NOT NULL,
                        path TEXT NOT NULL, new_path TEXT);
                    CREATE TABLE cycle (pair TEXT PRIMARY KEY, deleted INTEGER NOT NULL, base_count INTEGER NOT NULL);
                    PRAGMA user_version = 1;
                    """);
                transaction.Commit();
            }

            // Antes de migrar una base con datos se guarda una copia.
            if (version > 0 && version < SchemaVersion)
            {
                using var copy = connection.CreateCommand();
                copy.CommandText = "VACUUM INTO $f";
                copy.Parameters.AddWithValue(
                    "$f", $"{file}.v{version}-" + DateTime.UtcNow.ToString("yyyyMMddHHmmssfff", CultureInfo.InvariantCulture));
                copy.ExecuteNonQuery();
            }

            if (version < 2)
            {
                using var transaction = connection.BeginTransaction();
                Run(connection, """
                    CREATE TABLE activity (
                        id INTEGER PRIMARY KEY AUTOINCREMENT, at INTEGER NOT NULL, folder TEXT NOT NULL,
                        type INTEGER NOT NULL, path TEXT NOT NULL);
                    PRAGMA user_version = 2;
                    """);
                transaction.Commit();
            }

            if (version < 3)
            {
                using var transaction = connection.BeginTransaction();
                Run(connection, """
                    CREATE TABLE upload_session (
                        pair TEXT, key TEXT, size INTEGER NOT NULL, hash TEXT NOT NULL, target TEXT NOT NULL,
                        url TEXT NOT NULL, created INTEGER NOT NULL, PRIMARY KEY (pair, key));
                    PRAGMA user_version = 3;
                    """);
                transaction.Commit();
            }

            if (version < 4)
            {
                // Para poder restaurar lo borrado hay que saber qué elemento de la nube era.
                using var transaction = connection.BeginTransaction();
                Run(connection, """
                    ALTER TABLE activity ADD COLUMN remote_id TEXT;
                    PRAGMA user_version = 4;
                    """);
                transaction.Commit();
            }

            if (version < 5)
            {
                // Con el tamaño y la huella se reconoce la copia que quedó en la papelera del equipo.
                using var transaction = connection.BeginTransaction();
                Run(connection, """
                    ALTER TABLE activity ADD COLUMN size INTEGER;
                    ALTER TABLE activity ADD COLUMN hash TEXT;
                    PRAGMA user_version = 5;
                    """);
                transaction.Commit();
            }

            return connection;
        }
        catch
        {
            connection.Dispose();
            throw;
        }
    }

    public IReadOnlyList<BaseItem> GetBase(string pair) => Query(
        "SELECT path, kind, remote_id, local_id, size, hash FROM base_item WHERE pair = $p",
        r => new BaseItem(r.GetString(0), (ItemKind)r.GetInt32(1), r.GetString(2), Text(r, 3), Content(r, 4)),
        ("$p", pair));

    // ---- Diario de operaciones ----

    /// <summary>Se llama antes de tocar un archivo.</summary>
    public long Begin(string pair, SyncOperation operation)
    {
        ArgumentNullException.ThrowIfNull(operation);

        Execute(
            "INSERT INTO operation (pair, type, path, new_path) VALUES ($p, $t, $a, $n)",
            ("$p", pair), ("$t", (int)operation.Type), ("$a", operation.Path), ("$n", operation.NewPath));
        return (long)Scalar(_connection, "SELECT last_insert_rowid()")!;
    }

    /// <summary>
    /// Cierra la operación y actualiza la base a la vez. Solo se llama cuando ya se comprobó el resultado.
    /// </summary>
    /// <param name="removedPath">Entrada de base que la operación sustituye o elimina.</param>
    /// <param name="saved">Estado confirmado; null si el elemento ya no existe.</param>
    /// <param name="remoteSaved">Cómo quedó en la nube, para no planificar sobre datos viejos.</param>
    /// <param name="remoteRemovedId">Elemento que ya no está en la nube.</param>
    public void Complete(
        long operationId,
        string pair,
        string? removedPath,
        BaseItem? saved,
        RemoteNode? remoteSaved = null,
        string? remoteRemovedId = null) => InTransaction(() =>
    {
        SaveRemote(pair, remoteSaved, remoteRemovedId);
        CountDeletion(operationId, pair);

        if (removedPath is not null)
        {
            Execute("DELETE FROM base_item WHERE pair = $p AND key = $k", ("$p", pair), ("$k", Key(removedPath)));
        }

        if (saved is not null)
        {
            Save(pair, saved);
        }

        Abandon(operationId);
    });

    /// <summary>Como <see cref="Complete"/> para un movimiento: arrastra lo que haya dentro.</summary>
    public void CompleteMove(long operationId, string pair, string from, string to, RemoteNode? remoteSaved = null) => InTransaction(() =>
    {
        SaveRemote(pair, remoteSaved, null);

        var prefix = Key(from) + "/";
        var moved = GetBase(pair)
            .Where(i => Key(i.Path) == Key(from) || Key(i.Path).StartsWith(prefix, StringComparison.Ordinal))
            .ToList();

        foreach (var item in moved)
        {
            Execute("DELETE FROM base_item WHERE pair = $p AND key = $k", ("$p", pair), ("$k", Key(item.Path)));
        }

        foreach (var item in moved)
        {
            Save(pair, item with { Path = to + item.Path[from.Length..] });
        }

        Abandon(operationId);
    });

    /// <summary>Descarta la anotación sin cambiar la base: la siguiente ronda vuelve a decidir.</summary>
    public void Abandon(long operationId) => Execute("DELETE FROM operation WHERE id = $i", ("$i", operationId));

    /// <summary>Borrados hechos en el ciclo en curso y tamaño de la base antes del primero.</summary>
    public (int Deleted, int BaseCount) GetCycle(string pair) => Query(
        "SELECT deleted, base_count FROM cycle WHERE pair = $p",
        r => (r.GetInt32(0), r.GetInt32(1)),
        ("$p", pair)).SingleOrDefault();

    /// <summary>Se llama cuando ya no queda nada por hacer.</summary>
    public void EndCycle(string pair) => Execute("DELETE FROM cycle WHERE pair = $p", ("$p", pair));

    // Antes de quitar la entrada de la base, para que el tamaño inicial la incluya.
    private void CountDeletion(long operationId, string pair) => Execute(
        """
        INSERT INTO cycle (pair, deleted, base_count)
        SELECT $p, 1, (SELECT COUNT(*) FROM base_item WHERE pair = $p)
        FROM operation WHERE id = $i AND type IN ($l, $r)
        ON CONFLICT (pair) DO UPDATE SET deleted = deleted + 1
        """,
        ("$p", pair), ("$i", operationId),
        ("$l", (int)OperationType.RecycleLocal), ("$r", (int)OperationType.RecycleRemote));

    /// <summary>Operaciones que quedaron a medias, para revisarlas al arrancar.</summary>
    public IReadOnlyList<PendingOperation> Pending(string pair) => Query(
        "SELECT id, type, path, new_path FROM operation WHERE pair = $p ORDER BY id",
        r => new PendingOperation(r.GetInt64(0), (OperationType)r.GetInt32(1), r.GetString(2), Text(r, 3)),
        ("$p", pair));

    // ---- Subidas a medias ----

    /// <param name="content">Lo que se va a subir ahora: si cambió, la sesión no sirve.</param>
    /// <param name="target">Carpeta de destino y versión que se reemplaza.</param>
    public string? GetUploadSession(string pair, string path, FileContent content, string target) => Query(
        "SELECT url FROM upload_session WHERE pair = $p AND key = $k AND size = $s AND hash = $h AND target = $t AND created > $c",
        r => r.GetString(0),
        ("$p", pair), ("$k", Key(path)), ("$s", content.Size), ("$h", content.Hash), ("$t", target),
        ("$c", (DateTimeOffset.UtcNow - UploadKept).ToUnixTimeSeconds())).SingleOrDefault();

    public void SaveUploadSession(string pair, string path, FileContent content, string target, string url) => Execute(
        "INSERT OR REPLACE INTO upload_session VALUES ($p, $k, $s, $h, $t, $u, $c)",
        ("$p", pair), ("$k", Key(path)), ("$s", content.Size), ("$h", content.Hash), ("$t", target), ("$u", url),
        ("$c", DateTimeOffset.UtcNow.ToUnixTimeSeconds()));

    /// <summary>Todas las subidas a medias de un par. La ruta viene en mayúsculas.</summary>
    public IReadOnlyList<UploadSession> GetUploadSessions(string pair) => Query(
        "SELECT key, size, hash, url FROM upload_session WHERE pair = $p",
        r => new UploadSession(r.GetString(0), new FileContent(r.GetInt64(1), r.GetString(2)), r.GetString(3)),
        ("$p", pair));

    public void ForgetUploadSession(string pair, string path) =>
        Execute("DELETE FROM upload_session WHERE pair = $p AND key = $k", ("$p", pair), ("$k", Key(path)));

    // ---- Actividad ----

    /// <returns>El número de la anotación.</returns>
    public long AddActivity(ActivityEntry entry)
    {
        ArgumentNullException.ThrowIfNull(entry);

        long id = 0;
        InTransaction(() =>
        {
            Execute(
                "INSERT INTO activity (at, folder, type, path, remote_id, size, hash) VALUES ($a, $f, $t, $p, $r, $s, $h)",
                ("$a", entry.At.ToUnixTimeMilliseconds()), ("$f", entry.Folder), ("$t", (int)entry.Type), ("$p", entry.Path),
                ("$r", entry.RemoteId), ("$s", entry.Content?.Size), ("$h", entry.Content?.Hash));
            id = Query("SELECT last_insert_rowid()", r => r.GetInt64(0)).Single();
            // Lo borrado es la Papelera: se conserva mientras OneDrive lo guarda, unos 30 días.
            Execute(
                $"DELETE FROM activity WHERE id <= $k AND type NOT IN ({(int)OperationType.RecycleLocal}, {(int)OperationType.RecycleRemote})",
                ("$k", id - ActivityKept));
            Execute(
                $"DELETE FROM activity WHERE at < $old AND type IN ({(int)OperationType.RecycleLocal}, {(int)OperationType.RecycleRemote}) AND instr(COALESCE(remote_id, ''), '@') = 0",
                ("$old", entry.At.AddDays(-DeletionDays).ToUnixTimeMilliseconds()));
            // Lo de la papelera propia (@) lo pasa a la de OneDrive la aplicación al cumplirse los días;
            // esto solo es el seguro por si nunca pudo hacerlo.
            Execute(
                $"DELETE FROM activity WHERE at < $old AND type IN ({(int)OperationType.RecycleLocal}, {(int)OperationType.RecycleRemote})",
                ("$old", entry.At.AddDays(-DeletionDays - 15).ToUnixTimeMilliseconds()));
        });
        return id;
    }

    /// <summary>De la más reciente a la más antigua.</summary>
    public IReadOnlyList<ActivityEntry> GetActivity(int limit) => ReadActivity("", limit);

    public IReadOnlyList<ActivityEntry> GetDeletions(int limit) => ReadActivity(
        $"WHERE type IN ({(int)OperationType.RecycleLocal}, {(int)OperationType.RecycleRemote})", limit);

    public void SetActivityRemoteId(long id, string remoteId) =>
        Execute("UPDATE activity SET remote_id = $r WHERE id = $i", ("$r", remoteId), ("$i", id));

    public void RemoveActivity(long id) => Execute("DELETE FROM activity WHERE id = $i", ("$i", id));

    private List<ActivityEntry> ReadActivity(string filter, int limit) => Query(
        $"SELECT at, folder, type, path, remote_id, id, size, hash FROM activity {filter} ORDER BY id DESC LIMIT $l",
        r => new ActivityEntry(
            DateTimeOffset.FromUnixTimeMilliseconds(r.GetInt64(0)).ToLocalTime(),
            r.GetString(1), (OperationType)r.GetInt32(2), r.GetString(3), Text(r, 4), r.GetInt64(5),
            Text(r, 7) is { } hash ? new FileContent(r.GetInt64(6), hash) : null),
        ("$l", limit));

    // ---- Nube ----

    public string? GetCursor(string pair) =>
        Query("SELECT cursor FROM remote_cursor WHERE pair = $p", r => r.GetString(0), ("$p", pair)).SingleOrDefault();

    /// <summary>Guarda los cambios y el cursor juntos: el cursor nunca se adelanta.</summary>
    public void ApplyRemoteChanges(
        string pair, IEnumerable<RemoteNode> changed, IEnumerable<string> removedIds, string cursor) => InTransaction(() =>
    {
        ArgumentNullException.ThrowIfNull(changed);
        ArgumentNullException.ThrowIfNull(removedIds);

        foreach (var id in removedIds)
        {
            Execute("DELETE FROM remote_node WHERE pair = $p AND id = $i", ("$p", pair), ("$i", id));
        }

        foreach (var node in changed)
        {
            SaveRemote(pair, node, null);
        }

        Execute("INSERT OR REPLACE INTO remote_cursor VALUES ($p, $c)", ("$p", pair), ("$c", cursor));
    });

    /// <summary>Quita del estado base esos elementos: dejan de poder darse por borrados.</summary>
    public void ForgetItems(string pair, IEnumerable<string> remoteIds) => InTransaction(() =>
    {
        ArgumentNullException.ThrowIfNull(remoteIds);

        foreach (var id in remoteIds)
        {
            Execute("DELETE FROM base_item WHERE pair = $p AND remote_id = $i", ("$p", pair), ("$i", id));
        }

        Execute("DELETE FROM cycle WHERE pair = $p", ("$p", pair));
    });

    /// <summary>
    /// Olvida la nube y el estado base a la vez. Después nada puede darse por borrado: lo que solo
    /// esté en un lado se copia al otro y lo distinto se conserva dos veces.
    /// </summary>
    public void ResetPair(string pair) => InTransaction(() =>
    {
        foreach (var table in (string[])["base_item", "remote_node", "remote_cursor", "cycle"])
        {
            Execute($"DELETE FROM {table} WHERE pair = $p", ("$p", pair));
        }
    });

    /// <summary>
    /// Reconstruye las rutas desde la raíz del par. Si algún elemento no llega hasta ella, el listado
    /// está incompleto.
    /// </summary>
    public (bool Complete, IReadOnlyList<RemoteItem> Items) GetRemoteItems(string pair, string rootId)
    {
        var nodes = Query(
            "SELECT id, parent_id, name, kind, size, hash, etag FROM remote_node WHERE pair = $p AND id <> $r",
            r => new RemoteNode(r.GetString(0), r.GetString(1), r.GetString(2), (ItemKind)r.GetInt32(3), Content(r, 4), Text(r, 6)),
            ("$p", pair), ("$r", rootId));

        var children = nodes.ToLookup(n => n.ParentId, StringComparer.Ordinal);
        var items = new List<RemoteItem>();
        var pending = new Stack<(string Id, string Prefix)>([(rootId, "")]);
        while (pending.TryPop(out var current))
        {
            foreach (var node in children[current.Id])
            {
                var path = current.Prefix + node.Name;
                items.Add(new RemoteItem(path, node.Kind, node.Id, node.Content, node.ETag));
                pending.Push((node.Id, path + "/"));
            }
        }

        return (items.Count == nodes.Count && GetCursor(pair) is not null, items);
    }

    // ---- Caché de hash ----

    public IReadOnlyDictionary<string, CachedHash> GetHashCache(string pair) => Query(
        "SELECT path, size, modified, local_id, hash FROM hash_cache WHERE pair = $p",
        r => (Path: r.GetString(0), Value: new CachedHash(r.GetInt64(1), r.GetInt64(2), Text(r, 3), r.GetString(4))),
        ("$p", pair)).ToDictionary(x => x.Path, x => x.Value, StringComparer.OrdinalIgnoreCase);

    public void SaveHashCache(string pair, IReadOnlyDictionary<string, CachedHash> cache) => InTransaction(() =>
    {
        ArgumentNullException.ThrowIfNull(cache);

        Execute("DELETE FROM hash_cache WHERE pair = $p", ("$p", pair));
        foreach (var (path, value) in cache)
        {
            Execute(
                "INSERT INTO hash_cache VALUES ($p, $a, $s, $m, $l, $h)",
                ("$p", pair), ("$a", path), ("$s", value.Size), ("$m", value.ModifiedTicks), ("$l", value.LocalId), ("$h", value.Hash));
        }
    });

    public void Dispose() => _connection.Dispose();

    // ---- Utilidades ----

    private void Save(string pair, BaseItem item) => Execute(
        "INSERT OR REPLACE INTO base_item VALUES ($p, $k, $a, $t, $r, $l, $s, $h)",
        ("$p", pair), ("$k", Key(item.Path)), ("$a", item.Path), ("$t", (int)item.Kind), ("$r", item.RemoteId),
        ("$l", item.LocalId), ("$s", item.Content?.Size), ("$h", item.Content?.Hash));

    private void SaveRemote(string pair, RemoteNode? node, string? removedId)
    {
        if (removedId is not null)
        {
            Execute("DELETE FROM remote_node WHERE pair = $p AND id = $i", ("$p", pair), ("$i", removedId));
        }

        if (node is not null)
        {
            Execute(
                "INSERT OR REPLACE INTO remote_node VALUES ($p, $i, $a, $n, $k, $s, $h, $e)",
                ("$p", pair), ("$i", node.Id), ("$a", node.ParentId), ("$n", node.Name), ("$k", (int)node.Kind),
                ("$s", node.Content?.Size), ("$h", node.Content?.Hash), ("$e", node.ETag));
        }
    }

    private static string Key(string path) => path.ToUpperInvariant();

    private static string? Text(SqliteDataReader reader, int column) =>
        reader.IsDBNull(column) ? null : reader.GetString(column);

    private static FileContent? Content(SqliteDataReader reader, int column) =>
        reader.IsDBNull(column) || reader.IsDBNull(column + 1)
            ? null
            : new FileContent(reader.GetInt64(column), reader.GetString(column + 1));

    private SqliteTransaction? _transaction;

    private void InTransaction(Action action)
    {
        using var transaction = _connection.BeginTransaction();
        _transaction = transaction;
        try
        {
            action();
            transaction.Commit();
        }
        finally
        {
            _transaction = null;
        }
    }

    private SqliteCommand Command(string sql, (string Name, object? Value)[] parameters)
    {
        var command = _connection.CreateCommand();
        command.CommandText = sql;
        command.Transaction = _transaction;
        foreach (var (name, value) in parameters)
        {
            command.Parameters.AddWithValue(name, value ?? DBNull.Value);
        }

        return command;
    }

    private void Execute(string sql, params (string, object?)[] parameters)
    {
        using var command = Command(sql, parameters);
        command.ExecuteNonQuery();
    }

    private List<T> Query<T>(string sql, Func<SqliteDataReader, T> map, params (string, object?)[] parameters)
    {
        using var command = Command(sql, parameters);
        using var reader = command.ExecuteReader();
        var result = new List<T>();
        while (reader.Read())
        {
            result.Add(map(reader));
        }

        return result;
    }

    private static void Run(SqliteConnection connection, string sql)
    {
        using var command = connection.CreateCommand();
        command.CommandText = sql;
        command.ExecuteNonQuery();
    }

    private static object? Scalar(SqliteConnection connection, string sql)
    {
        using var command = connection.CreateCommand();
        command.CommandText = sql;
        return command.ExecuteScalar();
    }
}
