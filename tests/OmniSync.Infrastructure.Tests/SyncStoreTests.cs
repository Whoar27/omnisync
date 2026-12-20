using OmniSync.Core.Sync;
using OmniSync.Infrastructure.Data;
using OmniSync.Infrastructure.Local;

namespace OmniSync.Infrastructure.Tests;

public sealed class SyncStoreTests : IDisposable
{
    private const string Pair = "par";

    private readonly TempFolder _temp = new();

    public void Dispose() => _temp.Dispose();

    private SyncStore Open() => SyncStore.Open(_temp.Full("estado.db"));

    private static BaseItem Item(string path, ItemKind kind = ItemKind.File) =>
        new(path, kind, "r:" + path, "l:" + path, kind == ItemKind.File ? new FileContent(1, "h") : null);

    [Fact]
    public void An_interrupted_operation_stays_pending_and_the_base_does_not_change()
    {
        using (var store = Open())
        {
            store.Begin(Pair, new SyncOperation(OperationType.Upload, "a"));
        }

        using var reopened = Open();

        Assert.Equal("a", Assert.Single(reopened.Pending(Pair)).Path);
        Assert.Empty(reopened.GetBase(Pair));
    }

    [Fact]
    public void Completing_saves_the_base_and_closes_the_operation()
    {
        using var store = Open();
        var id = store.Begin(Pair, new SyncOperation(OperationType.Upload, "a"));

        store.Complete(id, Pair, removedPath: null, Item("a"));

        Assert.Equal(Item("a"), Assert.Single(store.GetBase(Pair)));
        Assert.Empty(store.Pending(Pair));
    }

    [Fact]
    public void Moving_a_folder_moves_what_is_inside_and_nothing_else()
    {
        using var store = Open();
        foreach (var item in new[] { Item("d", ItemKind.Folder), Item("d/a"), Item("d-otra/b") })
        {
            store.Complete(store.Begin(Pair, new SyncOperation(OperationType.RecordBase, item.Path)), Pair, null, item);
        }

        store.CompleteMove(store.Begin(Pair, new SyncOperation(OperationType.MoveRemote, "d", "e")), Pair, "d", "e");

        Assert.Equal(["d-otra/b", "e", "e/a"], store.GetBase(Pair).Select(i => i.Path).Order(StringComparer.Ordinal));
    }

    [Fact]
    public void Deletions_of_the_cycle_survive_a_restart()
    {
        using (var store = Open())
        {
            foreach (var path in new[] { "a", "b", "c" })
            {
                store.Complete(store.Begin(Pair, new SyncOperation(OperationType.RecordBase, path)), Pair, null, Item(path));
            }

            foreach (var path in new[] { "a", "b" })
            {
                store.Complete(store.Begin(Pair, new SyncOperation(OperationType.RecycleLocal, path)), Pair, path, null);
            }
        }

        using var reopened = Open();

        Assert.Equal((2, 3), reopened.GetCycle(Pair));
        reopened.EndCycle(Pair);
        Assert.Equal((0, 0), reopened.GetCycle(Pair));
    }

    [Fact]
    public void An_older_database_is_copied_and_upgraded_without_losing_data()
    {
        using (var store = Open())
        {
            store.Complete(store.Begin(Pair, new SyncOperation(OperationType.Upload, "a")), Pair, null, Item("a"));
        }

        // La deja como la creaba la versión 1.
        using (var old = new Microsoft.Data.Sqlite.SqliteConnection($"Data Source={_temp.Full("estado.db")};Pooling=False"))
        {
            old.Open();
            using var command = old.CreateCommand();
            command.CommandText = "DROP TABLE activity; DROP TABLE upload_session; PRAGMA user_version = 1;";
            command.ExecuteNonQuery();
        }

        using var upgraded = Open();

        Assert.False(upgraded.Recovered);
        Assert.Equal("a", Assert.Single(upgraded.GetBase(Pair)).Path);
        Assert.Empty(upgraded.GetActivity(10));
        Assert.Single(Directory.GetFiles(_temp.Root, "estado.db.v1-*"));
    }

    [Fact]
    public void Remote_paths_are_rebuilt_from_identifiers()
    {
        using var store = Open();
        store.ApplyRemoteChanges(
            Pair,
            [new RemoteNode("2", "1", "a.txt", ItemKind.File), new RemoteNode("1", "raiz", "d", ItemKind.Folder)],
            [],
            "c1");

        store.ApplyRemoteChanges(Pair, [new RemoteNode("1", "raiz", "e", ItemKind.Folder)], [], "c2");

        var (complete, items) = store.GetRemoteItems(Pair, "raiz");
        Assert.True(complete);
        Assert.Equal(["e", "e/a.txt"], items.Select(i => i.Path).Order());
    }

    [Fact]
    public void A_listing_with_orphans_is_incomplete()
    {
        using var store = Open();
        store.ApplyRemoteChanges(Pair, [new RemoteNode("2", "falta", "a", ItemKind.File)], [], "c1");

        Assert.False(store.GetRemoteItems(Pair, "raiz").Complete);
    }

    [Fact]
    public void The_cursor_does_not_advance_if_saving_fails()
    {
        using var store = Open();
        store.ApplyRemoteChanges(Pair, [], [], "c1");

        static IEnumerable<RemoteNode> Broken()
        {
            yield return new RemoteNode("1", "raiz", "a", ItemKind.File);
            throw new IOException("corte");
        }

        Assert.Throws<IOException>(() => store.ApplyRemoteChanges(Pair, Broken(), [], "c2"));
        Assert.Equal("c1", store.GetCursor(Pair));
        Assert.Empty(store.GetRemoteItems(Pair, "raiz").Items);
    }

    [Fact]
    public void A_damaged_database_is_set_aside_not_deleted()
    {
        _temp.Write("estado.db", new string('x', 8192));

        using var store = Open();

        Assert.True(store.Recovered);
        Assert.Single(Directory.GetFiles(_temp.Root, "estado.db.dañada-*"));
    }

    [Fact]
    public void Scan_store_and_planner_work_together()
    {
        var root = _temp.Full("carpeta");
        _temp.Write("carpeta/a.txt", "hola");
        using var store = Open();

        SyncPlan PlanNow()
        {
            var scan = FolderScanner.Scan(root, store.GetHashCache(Pair));
            store.SaveHashCache(Pair, scan.Cache);
            var (complete, remote) = store.GetRemoteItems(Pair, "raiz");
            return SyncPlanner.Plan(new SyncSnapshot
            {
                Base = store.GetBase(Pair),
                Local = scan.Items,
                Remote = remote,
                ExcludedPaths = scan.Excluded,
                LocalComplete = scan.Complete,
                RemoteComplete = complete,
                BaseTrusted = !store.Recovered,
                DeviceName = "PC1",
            });
        }

        // Sin haber consultado nunca la nube no se hace nada.
        Assert.Equal(PlanStatus.Paused, PlanNow().Status);

        store.ApplyRemoteChanges(Pair, [], [], "c1");
        var upload = Assert.Single(PlanNow().Operations);
        Assert.Equal(OperationType.Upload, upload.Type);

        // Simula que la subida terminó y quedó confirmada.
        var content = upload.Local!.Content;
        var id = store.Begin(Pair, upload);
        store.ApplyRemoteChanges(Pair, [new RemoteNode("1", "raiz", "a.txt", ItemKind.File, content)], [], "c2");
        store.Complete(id, Pair, null, new BaseItem("a.txt", ItemKind.File, "1", upload.Local.LocalId, content));

        Assert.Empty(PlanNow().Operations);

        File.Delete(Path.Combine(root, "a.txt"));
        Assert.Equal(OperationType.RecycleRemote, Assert.Single(PlanNow().Operations).Type);

        // Si la carpeta entera desaparece, no se interpreta como borrado.
        Directory.Delete(root);
        Assert.Equal(PlanStatus.Paused, PlanNow().Status);
    }
}
