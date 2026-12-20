using System.Diagnostics.CodeAnalysis;
using System.Text;
using OmniSync.Core.Sync;
using OmniSync.Infrastructure.Data;
using OmniSync.Infrastructure.Execution;
using OmniSync.Infrastructure.Local;

namespace OmniSync.Infrastructure.Tests;

/// <summary>Une carpeta real, base de datos real y nube simulada.</summary>
internal sealed class Rig : IDisposable, IRecycleBin
{
    private const string Pair = "par";

    private readonly TempFolder _temp = new();
    private int _cursor;
    private SyncStore? _store;

    public Rig()
    {
        Root = _temp.Full("carpeta");
        Directory.CreateDirectory(Root);
        Bin = _temp.Full("papelera");
        Directory.CreateDirectory(Bin);
        Reopen();
    }

    public string Database => _temp.Full("estado.db");

    /// <summary>Como un arranque nuevo del programa.</summary>
    [MemberNotNull(nameof(Store), nameof(Executor))]
    public void Reopen()
    {
        _store?.Dispose();
        Store = _store = SyncStore.Open(Database);
        Executor = new PlanExecutor(Store, Cloud, this, new SyncPairContext(Pair, Root, FakeCloud.RootId, PersonId, "Carpeta"));
    }

    public string Root { get; }

    /// <summary>La carpeta de la persona, donde queda la papelera propia; sin ella se borra a la papelera de OneDrive.</summary>
    public string? PersonId { get; set; }

    public string Bin { get; }

    public FakeCloud Cloud { get; } = new();

    public SyncStore Store { get; private set; }

    public PlanExecutor Executor { get; private set; }

    public bool BinAvailable { get; set; } = true;

    public bool TryRecycle(string path)
    {
        if (!BinAvailable)
        {
            return false;
        }

        var target = Path.Combine(Bin, Guid.NewGuid().ToString("N"));
        if (Directory.Exists(path))
        {
            Directory.Move(path, target);
        }
        else
        {
            File.Move(path, target);
        }

        return true;
    }

    public string Full(string path) => Path.Combine(Root, path);

    public SyncRunner Runner() => new(Store, Cloud, this, new SyncPairContext(Pair, Root, FakeCloud.RootId, PersonId, "Carpeta"), "PC1");

    public void Write(string path, string content)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Full(path))!);
        File.WriteAllText(Full(path), content);
    }

    public string Read(string path) => File.ReadAllText(Full(path));

    public RemoteNode CloudFile(string name, string content, string parent = FakeCloud.RootId) =>
        Cloud.Add(parent, name, Encoding.UTF8.GetBytes(content));

    public SyncPlan Plan()
    {
        // Equivale a consultar los cambios de la nube.
        // Solo cuenta lo que cuelga de la carpeta sincronizada: lo movido fuera (la papelera) es un borrado.
        var inTree = Cloud.Nodes.Values.Where(InTree).ToList();
        var known = Store.GetRemoteItems(Pair, FakeCloud.RootId).Items.Select(i => i.RemoteId);
        Store.ApplyRemoteChanges(Pair, inTree, known.Except(inTree.Select(n => n.Id)).ToList(), "c" + _cursor++);

        var scan = FolderScanner.Scan(Root);
        var (complete, remote) = Store.GetRemoteItems(Pair, FakeCloud.RootId);
        var (deleted, baseCount) = Store.GetCycle(Pair);
        return SyncPlanner.Plan(new SyncSnapshot
        {
            DeletedThisCycle = deleted,
            BaseCountAtCycleStart = baseCount,
            Base = Store.GetBase(Pair),
            Local = scan.Items,
            Remote = remote,
            ExcludedPaths = scan.Excluded,
            LocalComplete = scan.Complete,
            RemoteComplete = complete,
            DeviceName = "PC1",
        });
    }

    private bool InTree(RemoteNode node)
    {
        for (var parent = node.ParentId; parent is not null; parent = Cloud.Nodes.TryGetValue(parent, out var up) ? up.ParentId : null)
        {
            if (parent == FakeCloud.RootId)
            {
                return true;
            }
        }

        return false;
    }

    public async Task Sync()
    {
        for (var round = 0; round < 30; round++)
        {
            var plan = Plan();
            Assert.Equal(PlanStatus.Ready, plan.Status);
            if (plan.Operations.Count == 0)
            {
                Store.EndCycle(Pair);
                return;
            }

            await Executor.CancelAbandonedUploadsAsync(plan); // Como hace SyncRunner.
            var result = await Executor.ExecuteAsync(plan);
            Assert.Empty(result.Skipped.Select(s => $"{s.Path}: {s.Reason}"));
        }

        Assert.Fail("No termina de sincronizar.");
    }

    /// <summary>Lo que ve el usuario: sin las descargas a medias, que se comprueban aparte.</summary>
    public string[] LocalState() => Directory.EnumerateFileSystemEntries(Root, "*", SearchOption.AllDirectories)
        .Where(p => !p.EndsWith(".omnisync-part", StringComparison.Ordinal))
        .Select(p => Path.GetRelativePath(Root, p).Replace('\\', '/') + (File.Exists(p) ? "=" + File.ReadAllText(p) : "/"))
        .Order(StringComparer.Ordinal)
        .ToArray();

    public string[] CloudState() => Cloud.Nodes.Values
        .Select(n => CloudPath(n) + (n.Kind == ItemKind.File ? "=" + Encoding.UTF8.GetString(Cloud.Contents[n.Id]) : "/"))
        .Order(StringComparer.Ordinal)
        .ToArray();

    private string CloudPath(RemoteNode node) =>
        node.ParentId == FakeCloud.RootId ? node.Name : CloudPath(Cloud.Nodes[node.ParentId]) + "/" + node.Name;

    public void Dispose()
    {
        Store.Dispose();
        _temp.Dispose();
    }
}

public sealed class PlanExecutorTests : IDisposable
{
    private readonly Rig _rig = new();

    public void Dispose() => _rig.Dispose();

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_cut_upload_is_resumed_only_if_the_file_did_not_change(bool changed)
    {
        using var rig = new Rig();
        rig.Write("grande.bin", "contenido");
        rig.Cloud.CutUpload = true;
        await rig.Executor.ExecuteAsync(rig.Plan(), default);
        if (changed)
        {
            rig.Write("grande.bin", "otro contenido");
        }

        rig.Store.Dispose();
        rig.Reopen();
        await rig.Sync();

        Assert.Equal(changed ? null : "https://subidas.example/sesion", rig.Cloud.ResumedFrom);
        Assert.Single(rig.Cloud.Nodes);
    }

    [Theory]
    [InlineData("0123")]
    [InlineData("XXXX")]
    public async Task A_partial_download_is_continued_and_a_damaged_one_is_redone(string already)
    {
        using var rig = new Rig();
        rig.CloudFile("a.txt", "0123456789");
        var part = PartialDownload.PathFor(rig.Full("a.txt"), FakeCloud.Describe("0123456789"u8.ToArray()));
        File.WriteAllText(part, already);

        // Si lo que había estaba mal, el primer intento lo descarta y el siguiente lo baja entero.
        var first = await rig.Executor.ExecuteAsync(rig.Plan());
        Assert.Equal(already == "0123" ? 0 : 1, first.Skipped.Count);
        await rig.Sync();

        Assert.Equal("0123456789", rig.Read("a.txt"));
        Assert.False(File.Exists(part));
        Assert.Equal(already == "0123" ? 4 : 0, rig.Cloud.ResumedAt);
    }

    [Fact]
    public async Task Renaming_a_half_uploaded_file_frees_its_old_name()
    {
        using var rig = new Rig();
        rig.Write("grande.bin", "contenido grande");
        rig.Cloud.CutUpload = true;
        await rig.Runner().RunAsync();

        File.Move(rig.Full("grande.bin"), rig.Full("renombrado.bin"));
        var renamed = await rig.Runner().RunAsync();
        rig.Write("grande.bin", "otro archivo con el nombre de antes");
        var reused = await rig.Runner().RunAsync();

        Assert.Empty(renamed.Skipped);
        Assert.Empty(reused.Skipped);
        Assert.Empty(rig.Cloud.OpenSessions);
        Assert.Equal(rig.LocalState(), rig.CloudState());
    }

    [Fact]
    public void Only_our_abandoned_temporaries_are_removed()
    {
        using var rig = new Rig();
        rig.Write("sub/a.txt.0123456789ABCDEF.omnisync-part", "x");
        rig.Write("b.txt.12.omnisync-part", "x");
        rig.Write("mio.omnisync-part", "x");

        PartialDownload.RemoveLeftovers(rig.Root);

        Assert.Equal("mio.omnisync-part", Path.GetFileName(Assert.Single(
            Directory.GetFiles(rig.Root, "*", SearchOption.AllDirectories))));
    }

    [Fact]
    public async Task Large_transfers_report_how_far_they_are()
    {
        using var rig = new Rig();
        rig.Cloud.Add(FakeCloud.RootId, "grande.bin", new byte[10 * 1024 * 1024]);
        var seen = new List<int>();
        var executor = new PlanExecutor(
            rig.Store, rig.Cloud, rig, new SyncPairContext("par", rig.Root, FakeCloud.RootId),
            percent: (_, value) => seen.Add(value));

        await executor.ExecuteAsync(rig.Plan(), default);

        Assert.Equal([50, 100], seen);
    }

    [Fact]
    public async Task Both_sides_end_up_equal_after_changes_of_every_kind()
    {
        _rig.Write("docs/a.txt", "local");
        var cloudFile = _rig.CloudFile("b.txt", "nube");
        await _rig.Sync();
        Assert.Equal(_rig.CloudState(), _rig.LocalState());

        _rig.Write("docs/a.txt", "local 2");
        _rig.Cloud.Change(cloudFile.Id, Encoding.UTF8.GetBytes("nube 2"));
        await _rig.Sync();
        Assert.Equal(["b.txt=nube 2", "docs/", "docs/a.txt=local 2"], _rig.LocalState());

        Directory.Move(_rig.Full("docs"), _rig.Full("papeles"));
        await _rig.Sync();
        Assert.Equal(["b.txt=nube 2", "papeles/", "papeles/a.txt=local 2"], _rig.CloudState());

        Directory.Delete(_rig.Full("papeles"), recursive: true);
        _rig.Cloud.Remove(cloudFile.Id);
        await _rig.Sync();
        Assert.Empty(_rig.LocalState());
        Assert.Empty(_rig.CloudState());
        Assert.Equal(["a.txt", "papeles"], _rig.Cloud.Recycled);
        // La versión anterior de cada archivo actualizado y el borrado desde la nube.
        Assert.Equal(["nube", "nube 2"], Directory.GetFiles(_rig.Bin).Select(File.ReadAllText).Order());
    }

    [Fact]
    public async Task A_conflict_keeps_both_versions()
    {
        var file = _rig.CloudFile("a.txt", "base");
        await _rig.Sync();

        _rig.Write("a.txt", "mío");
        _rig.Cloud.Change(file.Id, Encoding.UTF8.GetBytes("suyo"));
        await _rig.Sync();

        Assert.Equal(["a-PC1.txt=mío", "a.txt=suyo"], _rig.LocalState());
        Assert.Equal(_rig.LocalState(), _rig.CloudState());
    }

    [Fact]
    public async Task Without_a_recycle_bin_the_previous_version_is_kept()
    {
        var file = _rig.CloudFile("a.txt", "base");
        await _rig.Sync();
        _rig.BinAvailable = false;

        _rig.Cloud.Change(file.Id, Encoding.UTF8.GetBytes("nueva"));
        await _rig.Sync();

        Assert.Equal(["a-anterior.txt=base", "a.txt=nueva"], _rig.LocalState());
        Assert.Equal(_rig.LocalState(), _rig.CloudState());
    }

    [Fact]
    public async Task A_file_edited_after_planning_is_not_overwritten()
    {
        var file = _rig.CloudFile("a.txt", "base");
        await _rig.Sync();
        _rig.Cloud.Change(file.Id, Encoding.UTF8.GetBytes("de la nube"));
        var plan = _rig.Plan();

        _rig.Write("a.txt", "recién escrito");
        var result = await _rig.Executor.ExecuteAsync(plan);

        Assert.Single(result.Skipped);
        Assert.Equal(["a.txt=recién escrito"], _rig.LocalState());
        await _rig.Sync();
        Assert.Equal(["a-PC1.txt=recién escrito", "a.txt=de la nube"], _rig.LocalState());
    }

    [Fact]
    public async Task A_file_edited_while_downloading_is_not_overwritten()
    {
        var file = _rig.CloudFile("a.txt", "base");
        await _rig.Sync();
        _rig.Cloud.Change(file.Id, Encoding.UTF8.GetBytes("de la nube"));
        _rig.Cloud.DuringDownload = () => _rig.Write("a.txt", "a mitad de descarga");

        var result = await _rig.Executor.ExecuteAsync(_rig.Plan());

        Assert.Single(result.Skipped);
        Assert.Equal(["a.txt=a mitad de descarga"], _rig.LocalState());
    }

    [Fact]
    public async Task A_cancelled_download_leaves_the_old_file_and_is_continued_later()
    {
        var file = _rig.CloudFile("a.txt", "base");
        await _rig.Sync();
        _rig.Cloud.Change(file.Id, Encoding.UTF8.GetBytes("versión nueva"));
        _rig.Cloud.DuringDownload = () => throw new OperationCanceledException();
        var plan = _rig.Plan();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => _rig.Executor.ExecuteAsync(plan));

        Assert.Equal("base", _rig.Read("a.txt"));
        Assert.Single(_rig.Store.Pending("par"));
        _rig.Executor.Recover();
        Assert.Equal(["a.txt=base"], _rig.LocalState());
        Assert.Single(Directory.GetFiles(_rig.Root, "*.omnisync-part"));
        Assert.Empty(_rig.Store.Pending("par"));

        _rig.Cloud.DuringDownload = null;
        await _rig.Sync();
        Assert.NotEqual(0, _rig.Cloud.ResumedAt);
        Assert.Empty(Directory.GetFiles(_rig.Root, "*.omnisync-part"));
        Assert.Equal("versión nueva", _rig.Read("a.txt"));
    }

    [Theory]
    [InlineData(true, new[] { "a-recuperado.txt=anterior", "a.txt=nueva" })]
    [InlineData(false, new[] { "a.txt=anterior" })]
    public void A_version_set_aside_by_a_power_cut_is_brought_back(bool replaced, string[] expected)
    {
        var id = _rig.Store.Begin("par", new SyncOperation(OperationType.Download, "a.txt"));
        _rig.Write($"a.txt.{id}.omnisync-old", "anterior");
        if (replaced)
        {
            _rig.Write("a.txt", "nueva");
        }

        _rig.Executor.Recover();

        Assert.Equal(expected, _rig.LocalState());
    }

    [Fact]
    public async Task A_deletion_is_cancelled_if_the_cloud_file_changed()
    {
        var file = _rig.CloudFile("a.txt", "base");
        await _rig.Sync();
        File.Delete(_rig.Full("a.txt"));
        var plan = _rig.Plan();

        _rig.Cloud.Change(file.Id, Encoding.UTF8.GetBytes("editado en la web"));
        var result = await _rig.Executor.ExecuteAsync(plan);

        Assert.Single(result.Skipped);
        await _rig.Sync();
        Assert.Equal("editado en la web", _rig.Read("a.txt"));
        Assert.Empty(_rig.Cloud.Recycled);
    }

    [Fact]
    public void The_windows_recycle_bin_removes_the_file()
    {
        using var temp = new TempFolder();
        var file = temp.Write("omnisync-prueba-papelera.txt", "se puede eliminar");

        Assert.True(new WindowsRecycleBin().TryRecycle(file));
        Assert.False(File.Exists(file));
    }

    [Fact]
    public async Task Random_changes_converge_on_a_real_folder()
    {
        for (var seed = 0; seed < 150; seed++)
        {
            using var rig = new Rig();
            var random = new Random(seed);
            rig.Write("d/a", "orig-a");
            rig.Write("d/s/b", "orig-b");
            rig.Write("c", "orig-c");
            await rig.Sync();

            var written = new List<string>();
            for (var i = random.Next(1, 8); i > 0; i--)
            {
                var content = $"nuevo-{i}";
                if (random.Next(2) == 0)
                {
                    MutateLocal(rig, random, content);
                }
                else
                {
                    MutateCloud(rig, random, content);
                }
            }

            var mustSurvive = rig.LocalState().Concat(rig.CloudState())
                .Where(e => e.Contains("=nuevo-", StringComparison.Ordinal))
                .Select(e => e[(e.IndexOf('=', StringComparison.Ordinal) + 1)..])
                .Distinct()
                .ToList();

            try
            {
                await rig.Sync();
                Assert.Equal(rig.CloudState(), rig.LocalState());
                Assert.All(mustSurvive, c => Assert.Contains(rig.LocalState(), e => e.EndsWith("=" + c, StringComparison.Ordinal)));
            }
            catch (Exception error)
            {
                Assert.Fail($"Semilla {seed}: {error.Message}");
            }
        }
    }

    private static void MutateLocal(Rig rig, Random random, string content)
    {
        var entries = Directory.EnumerateFileSystemEntries(rig.Root, "*", SearchOption.AllDirectories).Order().ToList();
        var folders = entries.Where(Directory.Exists).Append(rig.Root).ToList();
        var target = Path.Combine(folders[random.Next(folders.Count)], "n" + random.Next(4));
        var path = entries.Count > 0 ? entries[random.Next(entries.Count)] : null;

        switch (random.Next(5))
        {
            case 0 when !Path.Exists(target):
                File.WriteAllText(target, content);
                break;
            case 1 when File.Exists(path):
                File.WriteAllText(path, content);
                break;
            case 2 when File.Exists(path):
                File.Delete(path);
                break;
            case 2 when Directory.Exists(path):
                Directory.Delete(path, recursive: true);
                break;
            case 3 when path is not null && !Path.Exists(target) && !target.StartsWith(path + "\\", StringComparison.Ordinal):
                if (File.Exists(path))
                {
                    File.Move(path, target);
                }
                else
                {
                    Directory.Move(path, target);
                }

                break;
            case 4 when !Path.Exists(target):
                Directory.CreateDirectory(target);
                break;
        }
    }

    private static void MutateCloud(Rig rig, Random random, string content)
    {
        var cloud = rig.Cloud;
        var nodes = cloud.Nodes.Values.OrderBy(n => n.Id, StringComparer.Ordinal).ToList();
        var folders = nodes.Where(n => n.Kind == ItemKind.Folder).Select(n => n.Id).Append(FakeCloud.RootId).ToList();
        var parent = folders[random.Next(folders.Count)];
        var name = "n" + random.Next(4);
        var free = !nodes.Any(n => n.ParentId == parent && n.Name == name);
        var node = nodes.Count > 0 ? nodes[random.Next(nodes.Count)] : null;

        bool InsideItself()
        {
            for (var id = parent; id != FakeCloud.RootId; id = cloud.Nodes[id].ParentId)
            {
                if (id == node!.Id)
                {
                    return true;
                }
            }

            return false;
        }

        switch (random.Next(5))
        {
            case 0 when free:
                cloud.Add(parent, name, Encoding.UTF8.GetBytes(content));
                break;
            case 1 when node?.Kind == ItemKind.File:
                cloud.Change(node.Id, Encoding.UTF8.GetBytes(content));
                break;
            case 2 when node is not null:
                cloud.Remove(node.Id);
                break;
            case 3 when node is not null && free && !InsideItself():
                cloud.Nodes[node.Id] = node with { ParentId = parent, Name = name, ETag = node.ETag + "m" };
                break;
            case 4 when free:
                cloud.Add(parent, name);
                break;
        }
    }

    private string TrashPathOf(RemoteNode node)
    {
        var names = new List<string>();
        for (var current = node; ; current = _rig.Cloud.Nodes[current.ParentId!])
        {
            names.Insert(0, current.Name);
            if (current.ParentId == _rig.PersonId)
            {
                return string.Join('/', names);
            }
        }
    }

    [Fact]
    public async Task A_deleted_file_moves_to_the_trash_folder_of_the_person_instead_of_going_to_the_cloud_bin()
    {
        _rig.PersonId = _rig.Cloud.Add("fuera", "persona").Id;
        _rig.Reopen();
        _rig.Write("docs/a.txt", "uno");
        await _rig.Sync();
        var id = _rig.Cloud.Nodes.Values.Single(n => n.Name == "a.txt").Id;

        File.Delete(_rig.Full("docs/a.txt"));
        await _rig.Sync();

        Assert.DoesNotContain("a.txt", _rig.Cloud.Recycled);
        Assert.Equal(".omnisync-papelera/Carpeta/docs/a.txt", TrashPathOf(_rig.Cloud.Nodes[id]));
        Assert.Equal("uno", Encoding.UTF8.GetString(_rig.Cloud.Contents[id]));
    }

    [Fact]
    public async Task Deleting_the_same_name_twice_keeps_both_in_the_trash()
    {
        _rig.PersonId = _rig.Cloud.Add("fuera", "persona").Id;
        _rig.Reopen();
        _rig.Write("a.txt", "primero");
        await _rig.Sync();
        File.Delete(_rig.Full("a.txt"));
        await _rig.Sync();
        _rig.Write("a.txt", "segundo");
        await _rig.Sync();
        File.Delete(_rig.Full("a.txt"));
        await _rig.Sync();

        var inTrash = _rig.Cloud.Nodes.Values.Where(n => n.Kind == ItemKind.File).ToList();
        Assert.Equal(2, inTrash.Count);
        Assert.Equal(["primero", "segundo"], inTrash.Select(n => Encoding.UTF8.GetString(_rig.Cloud.Contents[n.Id])).Order());
        Assert.Equal(2, inTrash.Select(n => n.Name).Distinct().Count());
    }

    [Fact]
    public async Task A_deleted_folder_leaves_nothing_behind_and_its_files_wait_in_the_trash()
    {
        _rig.PersonId = _rig.Cloud.Add("fuera", "persona").Id;
        _rig.Reopen();
        _rig.Write("sub/a.txt", "uno");
        _rig.Write("sub/b.txt", "dos");
        await _rig.Sync();

        Directory.Delete(_rig.Full("sub"), recursive: true);
        await _rig.Sync();

        Assert.DoesNotContain(_rig.Cloud.Nodes.Values, n => n.Name == "sub" && TrashPathOf(n).StartsWith("sub", StringComparison.Ordinal));
        Assert.Equal(
            [".omnisync-papelera/Carpeta/sub/a.txt", ".omnisync-papelera/Carpeta/sub/b.txt"],
            _rig.Cloud.Nodes.Values.Where(n => n.Kind == ItemKind.File).Select(TrashPathOf).Order());
    }
}
