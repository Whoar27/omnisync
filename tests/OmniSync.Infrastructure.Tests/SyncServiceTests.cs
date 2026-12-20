using OmniSync.Infrastructure.Data;
using OmniSync.Core.Sync;
using OmniSync.Infrastructure.Engine;
using OmniSync.Infrastructure.Execution;
using OmniSync.Infrastructure.Local;

namespace OmniSync.Infrastructure.Tests;

public sealed class SyncServiceTests : IDisposable, IRecycleBin, IRecycledFiles
{
    private readonly TempFolder _temp = new();
    private readonly FakeCloud _cloud = new();
    private readonly SyncService _service;

    public SyncServiceTests() => _service = Create();

    public void Dispose()
    {
        _service.Dispose();
        _temp.Dispose();
    }

    public bool TryRecycle(string path)
    {
        Directory.CreateDirectory(_temp.Full("papelera"));
        File.Move(path, _temp.Full("papelera/" + Guid.NewGuid().ToString("N")));
        return true;
    }

    // Lo que habría en la Papelera de Windows: ruta original y dónde quedó el contenido.
    private readonly Dictionary<string, string> _recycled = new(StringComparer.OrdinalIgnoreCase);

    public IEnumerable<string> Find(string originalPath) =>
        _recycled.TryGetValue(originalPath, out var copy) ? [copy] : [];

    private readonly List<string> _deletedForGood = [];

    public int Delete(string originalPath, FileContent? content)
    {
        _deletedForGood.Add(originalPath);
        return 0;
    }

    void IRecycledFiles.DeleteEmptyFolder(string originalPath) => _deletedForGood.Add(originalPath);

    private void Recycle(string root, string path, string text)
    {
        var copy = _temp.Full("papelera/" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_temp.Full("papelera"));
        File.WriteAllText(copy, text);
        _recycled[Path.Combine(root, path.Replace('/', Path.DirectorySeparatorChar))] = copy;
    }

    private SyncService Create() => new(
        new ConfigStore(_temp.Full("config.json")), SyncStore.Open(_temp.Full("estado.db")),
        _cloud, _cloud, this, new FolderLimits([], []), "PC1", this);

    private async Task<SyncFolder> AddAsync(string name, int files)
    {
        Directory.CreateDirectory(_temp.Full(name));
        for (var i = 0; i < files; i++)
        {
            _temp.Write($"{name}/f{i}.txt", name + i);
        }

        await _service.SetPersonAsync("homero", default);
        await _service.AddFolderAsync(_temp.Full(name), name, default);
        return _service.Config.Folders[^1];
    }

    [Fact]
    public async Task Each_folder_syncs_inside_the_folder_of_the_person()
    {
        await AddAsync("Documentos", 2);
        await AddAsync("Fotos", 1);

        await _service.SyncAllAsync(default);

        Assert.All(_service.Status, s => Assert.Equal(FolderState.UpToDate, s.State));
        var person = _cloud.Nodes.Values.Single(n => n.Name == "homero");
        Assert.Equal(["Documentos", "Fotos"], _cloud.Nodes.Values.Where(n => n.ParentId == person.Id).Select(n => n.Name).Order());
        Assert.Equal(6, _cloud.Nodes.Count);
    }

    [Fact]
    public async Task Signing_out_forgets_the_account_person_and_folders_but_keeps_files_and_appearance()
    {
        await _service.UseAccountAsync("uno@ejemplo.com");
        _service.SetTheme(AppTheme.Dark);
        _service.SetStartInTray(true);
        var folder = await AddAsync("Documentos", files: 2);

        await _service.SignOutAsync();

        Assert.Null(_service.Config.Account);
        Assert.Null(_service.Config.Person);
        Assert.Empty(_service.Config.Folders);
        Assert.Equal(AppTheme.Dark, _service.Config.Theme);
        Assert.True(_service.Config.StartInTray);
        Assert.True(File.Exists(Path.Combine(folder.LocalPath, "f0.txt")));
    }

    [Fact]
    public async Task Removing_and_adding_a_folder_again_deletes_nothing()
    {
        var folder = await AddAsync("Documentos", 2);
        await _service.SyncAllAsync(default);

        await _service.RemoveFolderAsync(folder.Id);
        File.Delete(_temp.Full("Documentos/f0.txt"));
        await _service.AddFolderAsync(_temp.Full("Documentos"), "Documentos", default);
        await _service.SyncAllAsync(default);

        Assert.True(File.Exists(_temp.Full("Documentos/f0.txt")));
        Assert.Empty(_cloud.Recycled);
    }

    [Fact]
    public async Task Held_deletions_can_be_confirmed_or_undone()
    {
        var folder = await AddAsync("Documentos", 12);
        await _service.SyncAllAsync(default);
        void DeleteAll() => Directory.GetFiles(_temp.Full("Documentos")).ToList().ForEach(File.Delete);

        DeleteAll();
        await _service.SyncAllAsync(default);
        Assert.Equal(FolderState.NeedsConfirmation, _service.Status[0].State);

        await _service.KeepFilesAsync(folder.Id);
        await _service.SyncAllAsync(default);
        Assert.Equal(12, Directory.GetFiles(_temp.Full("Documentos")).Length);
        Assert.Empty(_cloud.Recycled);

        DeleteAll();
        await _service.SyncAllAsync(default);
        await _service.ApproveDeletionsAsync(folder.Id);
        await _service.SyncAllAsync(default);
        Assert.Equal(12, _cloud.Recycled.Count);
    }

    [Fact]
    public async Task Another_account_starts_over_without_deleting()
    {
        await _service.UseAccountAsync("uno@ejemplo.com");
        await AddAsync("Documentos", 2);
        await _service.SyncAllAsync(default);

        await _service.UseAccountAsync("otra@ejemplo.com");

        Assert.Empty(_service.Config.Folders);
        Assert.Null(_service.Config.Person);
        Assert.Equal(2, Directory.GetFiles(_temp.Full("Documentos")).Length);
        Assert.Empty(_cloud.Recycled);
    }

    [Fact]
    public async Task It_knows_which_files_are_already_in_the_cloud()
    {
        await AddAsync("Documentos", 1);
        var folder = _service.Config.Folders[0];
        var file = new FileInfo(Directory.GetFiles(folder.LocalPath)[0]);
        bool? State() => _service.IsSynced(folder.Id, file.Name, file.Length, file.LastWriteTimeUtc.Ticks);
        Assert.Null(State());

        await _service.SyncAllAsync(default);
        Assert.True(State());

        File.AppendAllText(file.FullName, "más");
        file.Refresh();
        Assert.False(State());
    }

    [Fact]
    public async Task The_file_in_transit_is_published_only_while_it_travels()
    {
        await AddAsync("Documentos", 2);
        var seen = new List<Transfer?>();
        _service.Changed += (_, _) => seen.Add(_service.CurrentTransfer);

        await _service.SyncAllAsync(default);

        Assert.Contains(seen, t => t is { Type: OperationType.Upload, Percent: null });
        Assert.Equal(["1/2", "2/2"], seen.OfType<Transfer>().Select(t => $"{t.Number}/{t.Count}").Distinct());
        Assert.Null(_service.CurrentTransfer);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Deleted_things_can_be_brought_back(bool wholeFolder)
    {
        await AddAsync("Documentos", 3);
        var root = _service.Config.Folders[0].LocalPath;
        Directory.CreateDirectory(Path.Combine(root, "sub"));
        File.WriteAllText(Path.Combine(root, "sub", "a.txt"), "contenido");
        await _service.SyncAllAsync(default);
        if (wholeFolder)
        {
            Directory.Delete(Path.Combine(root, "sub"), recursive: true);
        }
        else
        {
            File.Delete(Path.Combine(root, "sub", "a.txt"));
        }

        await _service.SyncAllAsync(default);
        var deleted = _service.Deletions.Single(d => d.Path == (wholeFolder ? "sub/" : "sub/a.txt"));

        Assert.Equal(0, (await _service.RestoreAsync(deleted, default)).Failed);
        await _service.SyncAllAsync(default);

        Assert.Equal("contenido", File.ReadAllText(Path.Combine(root, "sub", "a.txt")));
        Assert.Empty(_service.Deletions);
    }

    [Fact]
    public async Task One_file_of_a_deleted_folder_comes_back_and_the_rest_stays_in_the_trash()
    {
        var root = await SyncedAsync(("sub/a.txt", "uno"), ("sub/b.txt", "dos"));
        Directory.Delete(Path.Combine(root, "sub"), recursive: true);
        await _service.SyncAllAsync(default);

        await _service.RestoreAsync(_service.Deletions.Single(d => d.Path == "sub/a.txt"), default);
        await _service.SyncAllAsync(default);

        Assert.Equal("uno", File.ReadAllText(Path.Combine(root, "sub", "a.txt")));
        Assert.False(File.Exists(Path.Combine(root, "sub", "b.txt")));
        Assert.Equal(["sub/", "sub/b.txt"], _service.Deletions.Select(d => d.Path).Order());

        await _service.RestoreAsync(_service.Deletions.Single(d => d.Path == "sub/"), default);
        await _service.SyncAllAsync(default);

        Assert.Equal("dos", File.ReadAllText(Path.Combine(root, "sub", "b.txt")));
        Assert.Empty(_service.Deletions);
    }

    [Theory]
    [InlineData(false)] // El nuevo todavía no se ha subido.
    [InlineData(true)]
    public async Task Restoring_over_a_newer_file_with_the_same_name_keeps_both(bool uploaded)
    {
        var root = await SyncedAsync(("a.txt", "viejo"));
        File.Delete(Path.Combine(root, "a.txt"));
        await _service.SyncAllAsync(default);
        File.WriteAllText(Path.Combine(root, "a.txt"), "nuevo");
        if (uploaded)
        {
            await _service.SyncAllAsync(default);
        }

        var deleted = _service.Deletions.Single();
        Assert.Equal("a (restaurado).txt", _service.PreviewRestore(deleted).NewName);
        await _service.RestoreAsync(deleted, default);
        await _service.SyncAllAsync(default);

        // El archivo actual no se mueve ni se renombra, ni aquí ni en OneDrive.
        Assert.Equal("nuevo", File.ReadAllText(Path.Combine(root, "a.txt")));
        Assert.Equal("viejo", File.ReadAllText(Path.Combine(root, "a (restaurado).txt")));
        Assert.DoesNotContain(_cloud.Nodes.Values, n => n.Name.Contains("(1)", StringComparison.Ordinal));
        Assert.Equal(
            ["a (restaurado).txt", "a.txt"],
            _cloud.Nodes.Values.Where(n => n.Name.StartsWith('a')).Select(n => n.Name).Order());
    }

    [Fact]
    public async Task What_is_still_in_the_recycle_bin_is_not_downloaded_again()
    {
        var root = await SyncedAsync(("sub/a.txt", "uno"), ("sub/b.txt", "dos"));
        Recycle(root, "sub/a.txt", "uno");
        Recycle(root, "sub/b.txt", "otra cosa"); // La copia de la papelera no coincide: se descarga.
        Directory.Delete(Path.Combine(root, "sub"), recursive: true);
        await _service.SyncAllAsync(default);

        await _service.RestoreAsync(_service.Deletions.Single(d => d.Path == "sub/"), default);
        await _service.SyncAllAsync(default);

        Assert.Equal("uno", File.ReadAllText(Path.Combine(root, "sub", "a.txt")));
        Assert.Equal("dos", File.ReadAllText(Path.Combine(root, "sub", "b.txt")));
        Assert.Equal(
            ["sub/b.txt"],
            _service.Activity.Where(a => a.Type == OperationType.Download).Select(a => a.Path));
        Assert.Empty(Directory.EnumerateFiles(root, "*.omnisync-part", SearchOption.AllDirectories));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task What_the_cloud_cannot_restore_comes_back_from_this_computer_or_stays_in_the_trash(bool inRecycleBin)
    {
        var root = await SyncedAsync(("sub/a.txt", "uno"), ("sub/b.txt", "dos"));
        if (inRecycleBin)
        {
            Recycle(root, "sub/b.txt", "dos");
        }

        Directory.Delete(Path.Combine(root, "sub"), recursive: true);
        await _service.SyncAllAsync(default);
        _cloud.Purge(_service.Deletions.Single(d => d.Path == "sub/b.txt").RemoteId!);

        var result = await _service.RestoreAsync(_service.Deletions.Single(d => d.Path == "sub/"), default);
        await _service.SyncAllAsync(default);

        Assert.Equal(inRecycleBin ? 0 : 1, result.Failed);
        Assert.Equal(inRecycleBin, File.Exists(Path.Combine(root, "sub", "b.txt")));
        Assert.Equal(inRecycleBin ? [] : ["sub/", "sub/b.txt"], _service.Deletions.Select(d => d.Path).Order());
        Assert.Equal("uno", File.ReadAllText(Path.Combine(root, "sub", "a.txt")));
    }

    [Fact]
    public async Task Emptying_the_trash_deletes_only_what_it_lists_and_never_something_in_use()
    {
        var root = await SyncedAsync(("a.txt", "uno"), ("b.txt", "dos"), ("queda.txt", "tres"));
        File.Delete(Path.Combine(root, "a.txt"));
        File.Delete(Path.Combine(root, "b.txt"));
        await _service.SyncAllAsync(default);
        var back = _service.Deletions.Single(d => d.Path == "b.txt");
        await _cloud.RestoreAsync(back.RemoteId!, default); // Alguien lo restauró desde la web.
        var gone = _service.Deletions.Single(d => d.Path == "a.txt").RemoteId!;

        var result = await _service.EmptyTrashAsync(default);
        await _service.SyncAllAsync(default);

        Assert.Equal((2, 0), (result.Removed, result.Failed));
        Assert.False(_cloud.InBin(gone));
        Assert.DoesNotContain(gone, _cloud.Nodes.Keys);
        Assert.Equal([Path.Combine(root, "a.txt")], _deletedForGood);
        Assert.Equal("dos", File.ReadAllText(Path.Combine(root, "b.txt")));
        Assert.Equal("tres", File.ReadAllText(Path.Combine(root, "queda.txt")));
        Assert.Empty(_service.Deletions);
    }

    [Fact]
    public async Task Emptying_the_trash_removes_a_deleted_folder_with_what_it_had_and_downloads_nothing()
    {
        var root = await SyncedAsync(("sub/a.txt", "uno"), ("sub/b.txt", "dos"), ("queda.txt", "tres"));
        Directory.Delete(Path.Combine(root, "sub"), recursive: true);
        await _service.SyncAllAsync(default);
        var before = _service.Activity.Count(a => a.Type == OperationType.Download);

        var result = await _service.EmptyTrashAsync(default);
        await _service.SyncAllAsync(default);

        Assert.Equal((3, 0), (result.Removed, result.Failed));
        Assert.Empty(_service.Deletions);
        Assert.Contains(_cloud.Nodes.Values, n => n.Name == "queda.txt");
        Assert.DoesNotContain(_cloud.Nodes.Values, n => n.Name is "a.txt" or "b.txt");
        Assert.DoesNotContain(_cloud.Nodes.Values, n => n.Name == "sub");
        Assert.False(Directory.Exists(Path.Combine(root, "sub")));
        Assert.Equal(before, _service.Activity.Count(a => a.Type == OperationType.Download));
    }

    [Fact]
    public async Task Emptying_the_trash_gives_the_current_file_its_name_back()
    {
        var root = await SyncedAsync(("a.txt", "viejo"));
        File.Delete(Path.Combine(root, "a.txt"));
        await _service.SyncAllAsync(default);
        File.WriteAllText(Path.Combine(root, "a.txt"), "nuevo");
        await _service.SyncAllAsync(default);

        await _service.EmptyTrashAsync(default);
        await _service.SyncAllAsync(default);

        Assert.Equal(["a.txt"], _cloud.Nodes.Values.Where(n => n.Name.StartsWith('a')).Select(n => n.Name));
        Assert.Equal("nuevo", File.ReadAllText(Path.Combine(root, "a.txt")));
    }

    private async Task<string> SyncedAsync(params (string Path, string Text)[] files)
    {
        await AddAsync("Documentos", 3);
        var root = _service.Config.Folders[0].LocalPath;
        foreach (var (path, text) in files)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(Path.Combine(root, path))!);
            File.WriteAllText(Path.Combine(root, path), text);
        }

        await _service.SyncAllAsync(default);
        return root;
    }

    [Fact]
    public async Task It_tells_what_each_sync_did_and_remembers_it()
    {
        await AddAsync("Documentos", 2);

        await _service.SyncAllAsync(default);
        Assert.Equal("2 subidos", _service.Status[0].Detail);

        await _service.SyncAllAsync(default);
        Assert.Equal("Sin cambios", _service.Status[0].Detail);
        Assert.StartsWith("2 subidos a las ", _service.Status[0].LastChange, StringComparison.Ordinal);

        using var again = Create();
        Assert.Equal(["f0.txt", "f1.txt"], again.Activity.Select(a => a.Path).Order());
    }

    [Fact]
    public async Task Folders_are_marked_as_such_in_the_activity()
    {
        await AddAsync("Documentos", 0);
        _temp.Write("Documentos/sub/a.txt", "a");

        await _service.SyncAllAsync(default);

        Assert.Equal(["sub/", "sub/a.txt"], _service.Activity.Select(a => a.Path).Order());
    }

    [Fact]
    public async Task Overlapping_folders_are_rejected()
    {
        await AddAsync("Documentos", 0);
        Directory.CreateDirectory(_temp.Full("Documentos/dentro"));

        await Assert.ThrowsAsync<InvalidOperationException>(
            () => _service.AddFolderAsync(_temp.Full("Documentos/dentro"), "dentro", default));
    }

    [Fact]
    public async Task The_settings_survive_a_restart_and_a_pause_stops_syncing()
    {
        await AddAsync("Documentos", 1);
        await _service.SetPausedAsync(true);

        using var again = Create();
        await again.SyncAllAsync(default);

        Assert.True(again.Config.Paused);
        Assert.Equal("Documentos", Assert.Single(again.Config.Folders).Name);
        Assert.DoesNotContain(_cloud.Nodes.Values, n => n.Name == "f0.txt");
    }
}
