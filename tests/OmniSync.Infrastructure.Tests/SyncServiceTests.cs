using OmniSync.Core.Trash;
using OmniSync.Core.Setup;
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

    private const string Password = "la-clave-de-homero";

    public SyncServiceTests()
    {
        AccessLock.DefaultIterations = 1_000;
        _service = Create();
    }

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

        await _service.SetPersonAsync("homero", Password, default);
        await _service.AddFolderAsync(_temp.Full(name), name, default);
        return _service.Config.Folders[^1];
    }

    private static string Id(ActivityEntry entry) => entry.RemoteId!.TrimStart('~', '@');

    /// <summary>Cuántos archivos hay dentro de la papelera propia de la nube.</summary>
    private int InTrashCount() => _cloud.Nodes.Values.Count(n => n.Kind == ItemKind.File && UnderTrash(n));

    private bool UnderTrash(RemoteNode node)
    {
        for (var parent = node.ParentId; parent is not null && _cloud.Nodes.TryGetValue(parent, out var up); parent = up.ParentId)
        {
            if (up.Name == TrashRules.CloudFolder)
            {
                return true;
            }
        }

        return false;
    }

    private RemoteNode? AccessNode(string person)
    {
        var folder = _cloud.Nodes.Values.FirstOrDefault(n => n.ParentId == FakeCloud.RootId && n.Name == person);
        return folder is null ? null : _cloud.Nodes.Values.FirstOrDefault(n => n.ParentId == folder.Id && n.Name == SyncService.AccessFile);
    }

    [Fact]
    public async Task A_new_person_needs_a_password_and_it_is_stored_only_as_a_fingerprint()
    {
        Assert.False(await _service.PersonHasPasswordAsync("homero", default));

        await _service.SetPersonAsync("homero", Password, default);

        Assert.True(await _service.PersonHasPasswordAsync("homero", default));
        var text = System.Text.Encoding.UTF8.GetString(_cloud.Contents[AccessNode("homero")!.Id]);
        Assert.DoesNotContain(Password, text, StringComparison.Ordinal);
        Assert.Equal("homero", _service.Config.Person);
    }

    [Fact]
    public async Task Changing_the_password_replaces_the_lock_and_the_old_one_stops_working()
    {
        await _service.SetPersonAsync("homero", Password, default);

        await _service.ChangePasswordAsync(Password, "una-clave-nueva", default);

        await _service.SignOutAsync();
        await Assert.ThrowsAsync<InvalidOperationException>(() => _service.SetPersonAsync("homero", Password, default));
        await _service.SetPersonAsync("homero", "una-clave-nueva", default);
        Assert.Single(_cloud.Nodes.Values, n => n.Name == SyncService.AccessFile);
    }

    [Fact]
    public async Task A_wrong_current_password_or_a_weak_new_one_changes_nothing()
    {
        await _service.SetPersonAsync("homero", Password, default);
        var before = _cloud.Contents[AccessNode("homero")!.Id].ToArray();

        await Assert.ThrowsAsync<InvalidOperationException>(() => _service.ChangePasswordAsync("no-es-esta-clave", "una-clave-nueva", default));
        await Assert.ThrowsAsync<ArgumentException>(() => _service.ChangePasswordAsync(Password, "corta", default));

        Assert.Equal(before, _cloud.Contents[AccessNode("homero")!.Id]);
    }

    [Fact]
    public async Task Changing_the_password_needs_a_person_who_already_entered()
    {
        await Assert.ThrowsAsync<InvalidOperationException>(() => _service.ChangePasswordAsync(Password, "una-clave-nueva", default));
    }

    [Fact]
    public async Task A_weak_password_creates_nothing_in_the_cloud()
    {
        await Assert.ThrowsAsync<ArgumentException>(() => _service.SetPersonAsync("homero", "corta", default));

        Assert.Empty(_cloud.Nodes);
        Assert.Null(_service.Config.Person);
    }

    [Fact]
    public async Task Choosing_an_existing_person_asks_for_the_same_password()
    {
        await _service.SetPersonAsync("homero", Password, default);
        await _service.SignOutAsync();

        var error = await Assert.ThrowsAsync<InvalidOperationException>(
            () => _service.SetPersonAsync("HOMERO", "otra-contraseña-distinta", default));

        Assert.Contains("contraseña", error.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Null(_service.Config.Person);

        await _service.SetPersonAsync("HOMERO", Password, default);
        Assert.Equal("homero", _service.Config.Person);
    }

    [Fact]
    public async Task A_person_who_already_existed_without_a_password_must_create_one()
    {
        _cloud.Add(FakeCloud.RootId, "marge");

        Assert.False(await _service.PersonHasPasswordAsync("marge", default));
        await Assert.ThrowsAsync<ArgumentException>(() => _service.SetPersonAsync("marge", "corta", default));
        Assert.Null(AccessNode("marge"));

        await _service.SetPersonAsync("marge", Password, default);

        Assert.NotNull(AccessNode("marge"));
    }

    [Fact]
    public async Task An_unreadable_lock_is_never_replaced()
    {
        var folder = _cloud.Add(FakeCloud.RootId, "bart");
        var broken = _cloud.Add(folder.Id, SyncService.AccessFile, "esto no es un candado"u8.ToArray());

        await Assert.ThrowsAsync<CloudException>(() => _service.SetPersonAsync("bart", Password, default));
        await Assert.ThrowsAsync<CloudException>(() => _service.PersonHasPasswordAsync("bart", default));

        Assert.Equal("esto no es un candado", System.Text.Encoding.UTF8.GetString(_cloud.Contents[broken.Id]));
        Assert.Null(_service.Config.Person);
    }

    [Fact]
    public async Task The_lock_does_not_show_up_as_a_person_or_get_synced()
    {
        await _service.SetPersonAsync("homero", Password, default);
        var folder = await AddAsync("Documentos", files: 1);
        await _service.SyncAllAsync(default);

        Assert.Equal(["homero"], await _service.ListPeopleAsync(default));
        Assert.NotNull(AccessNode("homero"));
        Assert.False(File.Exists(Path.Combine(folder.LocalPath, SyncService.AccessFile)));
    }

    [Fact]
    public async Task Each_folder_syncs_inside_the_folder_of_the_person()
    {
        await AddAsync("Documentos", 2);
        await AddAsync("Fotos", 1);

        await _service.SyncAllAsync(default);

        Assert.All(_service.Status, s => Assert.Equal(FolderState.UpToDate, s.State));
        var person = _cloud.Nodes.Values.Single(n => n.Name == "homero");
        Assert.Equal(
            [SyncService.AccessFile, "Documentos", "Fotos"],
            _cloud.Nodes.Values.Where(n => n.ParentId == person.Id).Select(n => n.Name).Order(StringComparer.Ordinal));
        Assert.Equal(7, _cloud.Nodes.Count); // La carpeta de la persona, su candado, dos carpetas y tres archivos.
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
        Assert.Equal(12, InTrashCount());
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
        _cloud.Remove(Id(_service.Deletions.Single(d => d.Path == "sub/b.txt"))); // Ya no existe en la nube.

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
        // Alguien lo sacó de la papelera y lo dejó en su sitio.
        await _cloud.MoveAsync(Id(back), _service.Config.Folders[0].CloudId, "b.txt", null, default);
        var gone = Id(_service.Deletions.Single(d => d.Path == "a.txt"));

        var result = await _service.EmptyTrashAsync(default);
        await _service.SyncAllAsync(default);

        Assert.Equal((2, 0), (result.Removed, result.Failed));
        Assert.True(_cloud.InBin(gone)); // Pasó a la papelera de OneDrive.
        Assert.DoesNotContain(gone, _cloud.Nodes.Keys);
        Assert.Equal([Path.Combine(root, "a.txt")], _deletedForGood);
        Assert.Equal("dos", File.ReadAllText(Path.Combine(root, "b.txt")));
        Assert.Equal("tres", File.ReadAllText(Path.Combine(root, "queda.txt")));
        Assert.Empty(_service.Deletions);
    }

    [Fact]
    public async Task Deleting_for_good_sends_the_files_to_the_cloud_bin_and_leaves_no_empty_trash_folders()
    {
        var root = await SyncedAsync(("sub/a.txt", "uno"), ("b.txt", "dos"));
        File.Delete(Path.Combine(root, "sub", "a.txt"));
        File.Delete(Path.Combine(root, "b.txt"));
        await _service.SyncAllAsync(default);
        var listed = _service.Deletions.Select(Id).ToList();
        Assert.Equal(2, InTrashCount());

        var result = await _service.EmptyTrashAsync(default);

        Assert.Equal((2, 0), (result.Removed, result.Failed));
        Assert.All(listed, id => Assert.True(_cloud.InBin(id)));
        Assert.DoesNotContain(_cloud.Nodes.Values, n => UnderTrash(n) && n.Kind == ItemKind.File);
        Assert.Equal(0, _cloud.Destroys); // No se usa el borrado definitivo de OneDrive.
        // Solo queda la raíz de la papelera propia.
        Assert.DoesNotContain(_cloud.Nodes.Values, n => n.Kind == ItemKind.Folder && UnderTrash(n));
        Assert.Empty(_service.Deletions);
    }

    [Fact]
    public async Task The_trash_list_is_read_from_the_cloud_so_another_computer_sees_it()
    {
        var root = await SyncedAsync(("sub/a.txt", "uno"), ("b.txt", "dos"));
        File.Delete(Path.Combine(root, "sub", "a.txt"));
        await _service.SyncAllAsync(default);
        File.Delete(Path.Combine(root, "b.txt"));
        await _service.SyncAllAsync(default);
        var ids = _service.Deletions.Select(Id).Order().ToList();

        // Otro equipo de la misma persona: otra base de datos, la misma nube y la misma configuración.
        var second = new SyncService(
            new ConfigStore(_temp.Full("config.json")), SyncStore.Open(_temp.Full("otra.db")),
            _cloud, _cloud, this, new FolderLimits([], []), "PC2", this);
        Assert.Empty(second.Deletions);

        await second.RefreshTrashAsync(default);

        Assert.Equal(["b.txt", "sub/a.txt"], second.Deletions.Select(d => d.Path).Order());
        Assert.Equal(ids, second.Deletions.Select(Id).Order());
        Assert.All(second.Deletions, d => Assert.True(d.Content is not null));

        await second.RefreshTrashAsync(default);
        Assert.Equal(2, second.Deletions.Count); // Repetirlo no duplica nada.

        // Si desde otro equipo se restaura o se borra definitivamente, desaparece de esta lista.
        await _service.RestoreAsync(_service.Deletions.Single(d => d.Path == "b.txt"), default);
        await second.RefreshTrashAsync(default);
        Assert.Equal(["sub/a.txt"], second.Deletions.Select(d => d.Path));
        second.Dispose();
    }

    [Fact]
    public async Task What_stays_in_the_trash_past_the_limit_moves_on_to_the_cloud_bin_by_itself()
    {
        var root = await SyncedAsync(("a.txt", "uno"), ("b.txt", "dos"));
        File.Delete(Path.Combine(root, "a.txt"));
        await _service.SyncAllAsync(default);
        var old = Id(_service.Deletions.Single());

        await _service.ExpireTrashAsync(default);
        Assert.Single(_service.Deletions); // Aún no han pasado los días.
        Assert.False(_cloud.InBin(old));

        _service.TrashDays = -1; // Como si hubieran pasado.
        await _service.ExpireTrashAsync(default);

        Assert.Empty(_service.Deletions);
        Assert.True(_cloud.InBin(old));
        Assert.Equal("dos", File.ReadAllText(Path.Combine(root, "b.txt"))); // Lo vivo no se toca.
        Assert.Empty(_deletedForGood); // Y las copias de este equipo no se tocan sin que lo pida el usuario.
    }

    [Fact]
    public async Task What_was_deleted_can_be_restored_by_moving_it_back_without_touching_the_cloud_bin()
    {
        var root = await SyncedAsync(("sub/a.txt", "uno"));
        File.Delete(Path.Combine(root, "sub", "a.txt"));
        await _service.SyncAllAsync(default);
        var id = Id(_service.Deletions.Single());

        await _service.RestoreAsync(_service.Deletions.Single(), default);
        await _service.SyncAllAsync(default);

        Assert.Equal("uno", File.ReadAllText(Path.Combine(root, "sub", "a.txt")));
        Assert.False(_cloud.InBin(id));
        Assert.Equal(0, InTrashCount());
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

    // ---- Carpetas compartidas entre personas de la misma cuenta ----

    private SyncService Other(string person, string password = "la-clave-de-otra-persona")
    {
        var service = new SyncService(
            new ConfigStore(_temp.Full(person + ".json")), SyncStore.Open(_temp.Full(person + ".db")),
            _cloud, _cloud, this, new FolderLimits([], []), "PC-" + person, this);
        service.SetPersonAsync(person, password, default).GetAwaiter().GetResult();
        return service;
    }

    private string Local(string name, params (string Path, string Text)[] files)
    {
        var root = _temp.Full(name);
        Directory.CreateDirectory(root);
        foreach (var (path, text) in files)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(Path.Combine(root, path))!);
            File.WriteAllText(Path.Combine(root, path), text);
        }

        return root;
    }

    private RemoteNode SharedRoot() => _cloud.Nodes.Values.Single(n => n.ParentId == FakeCloud.RootId && n.Name == "Compartido");

    [Fact]
    public async Task A_shared_folder_lives_in_the_common_space_and_only_its_members_see_it()
    {
        await _service.SetPersonAsync("homero", Password, default);
        using var marge = Other("marge");
        using var bart = Other("bart");

        await _service.CreateSharedAsync(Local("Familia", ("nota.txt", "hola")), "Familia", ["marge"], default);

        Assert.Equal(["Familia"], (await _service.ListSharedAsync(default)).Select(f => f.Name));
        var seenByMarge = Assert.Single(await marge.ListSharedAsync(default));
        Assert.Equal(("Familia", "homero", false, false), (seenByMarge.Name, seenByMarge.Owner, seenByMarge.IsOwner, seenByMarge.SyncedHere));
        Assert.Empty(await bart.ListSharedAsync(default));
        Assert.Contains(await _service.ListSharedAsync(default), f => f.IsOwner && f.SyncedHere);
        Assert.Single(_cloud.Nodes.Values, n => n.ParentId == SharedRoot().Id && n.Name == "Familia");
    }

    [Fact]
    public async Task A_member_joins_and_receives_the_files_and_the_changes_go_both_ways()
    {
        await _service.SetPersonAsync("homero", Password, default);
        using var marge = Other("marge");
        var homeroRoot = Local("Familia", ("nota.txt", "hola"));
        await _service.CreateSharedAsync(homeroRoot, "Familia", ["marge"], default);
        await _service.SyncAllAsync(default);

        var margeRoot = Local("FamiliaMarge");
        await marge.JoinSharedAsync(margeRoot, "Familia", default);
        await marge.SyncAllAsync(default);
        Assert.Equal("hola", File.ReadAllText(Path.Combine(margeRoot, "nota.txt")));

        File.WriteAllText(Path.Combine(margeRoot, "de-marge.txt"), "de marge");
        await marge.SyncAllAsync(default);
        await _service.SyncAllAsync(default);
        Assert.Equal("de marge", File.ReadAllText(Path.Combine(homeroRoot, "de-marge.txt")));
    }

    [Fact]
    public async Task Somebody_who_is_not_a_member_cannot_join()
    {
        await _service.SetPersonAsync("homero", Password, default);
        using var bart = Other("bart");
        await _service.CreateSharedAsync(Local("Familia"), "Familia", [], default);

        await Assert.ThrowsAsync<InvalidOperationException>(() => bart.JoinSharedAsync(Local("Intruso"), "Familia", default));

        Assert.Empty(bart.Config.Folders);
    }

    [Fact]
    public async Task A_name_that_already_exists_is_not_taken_over_when_creating()
    {
        await _service.SetPersonAsync("homero", Password, default);
        using var marge = Other("marge");
        await marge.CreateSharedAsync(Local("Familia", ("a.txt", "de marge")), "Familia", [], default);

        await Assert.ThrowsAsync<InvalidOperationException>(() => _service.CreateSharedAsync(Local("Otra"), "Familia", [], default));

        Assert.Empty(_service.Config.Folders);
    }

    [Fact]
    public async Task Only_the_owner_changes_who_has_access_and_a_removed_member_stops_syncing_but_keeps_the_files()
    {
        await _service.SetPersonAsync("homero", Password, default);
        using var marge = Other("marge");
        await _service.CreateSharedAsync(Local("Familia", ("nota.txt", "hola")), "Familia", ["marge"], default);
        await _service.SyncAllAsync(default);
        var margeRoot = Local("FamiliaMarge");
        await marge.JoinSharedAsync(margeRoot, "Familia", default);
        await marge.SyncAllAsync(default);

        await Assert.ThrowsAsync<InvalidOperationException>(() => marge.SetSharedMembersAsync("Familia", ["marge", "bart"], default));
        await _service.SetSharedMembersAsync("Familia", [], default);
        await marge.SyncAllAsync(default);

        Assert.Empty(marge.Config.Folders);
        Assert.Empty(await marge.ListSharedAsync(default));
        Assert.Equal("hola", File.ReadAllText(Path.Combine(margeRoot, "nota.txt"))); // Lo que ya tenía en su equipo no se borra.
        Assert.Single(_service.Config.Folders);
    }

    [Fact]
    public async Task A_member_can_leave_but_the_owner_cannot()
    {
        await _service.SetPersonAsync("homero", Password, default);
        using var marge = Other("marge");
        await _service.CreateSharedAsync(Local("Familia"), "Familia", ["marge"], default);
        await marge.JoinSharedAsync(Local("FamiliaMarge"), "Familia", default);

        await Assert.ThrowsAsync<InvalidOperationException>(() => _service.LeaveSharedAsync("Familia", default));
        await marge.LeaveSharedAsync("Familia", default);

        Assert.Empty(marge.Config.Folders);
        Assert.Empty(await marge.ListSharedAsync(default));
        Assert.Single(await _service.ListSharedAsync(default));
        Assert.Empty((await _service.ListSharedAsync(default))[0].Members);
    }

    [Fact]
    public async Task A_damaged_members_file_is_never_overwritten()
    {
        await _service.SetPersonAsync("homero", Password, default);
        await _service.CreateSharedAsync(Local("Familia"), "Familia", [], default);
        var file = _cloud.Nodes.Values.Single(n => n.Name == "Familia.json");
        _cloud.Change(file.Id, "esto no es un archivo válido"u8.ToArray());

        await Assert.ThrowsAsync<CloudException>(() => _service.SetSharedMembersAsync("Familia", ["marge"], default));

        Assert.Equal("esto no es un archivo válido", System.Text.Encoding.UTF8.GetString(_cloud.Contents[file.Id]));
        using var marge = Other("marge");
        Assert.Empty(await marge.ListSharedAsync(default)); // Con un archivo dañado nadie lo ve.
    }

    [Fact]
    public async Task What_is_deleted_in_a_shared_folder_waits_in_its_trash_and_every_member_can_restore_it()
    {
        await _service.SetPersonAsync("homero", Password, default);
        using var marge = Other("marge");
        // Con varios archivos, que se borre uno no llega al límite que pide confirmación.
        var homeroRoot = Local("Familia", ("nota.txt", "hola"), ("a.txt", "1"), ("b.txt", "2"), ("c.txt", "3"), ("d.txt", "4"), ("e.txt", "5"));
        await _service.CreateSharedAsync(homeroRoot, "Familia", ["marge"], default);
        await _service.SyncAllAsync(default);
        var margeRoot = Local("FamiliaMarge");
        await marge.JoinSharedAsync(margeRoot, "Familia", default);
        await marge.SyncAllAsync(default);

        File.Delete(Path.Combine(homeroRoot, "nota.txt"));
        await _service.SyncAllAsync(default);
        Assert.False(_cloud.InBin(Id(_service.Deletions.Single())));
        Assert.Equal(SharedRoot().Id, _cloud.Nodes.Values.Single(n => n.Name == ".omnisync-papelera").ParentId);

        await marge.SyncAllAsync(default);
        await marge.RefreshTrashAsync(default);
        var seen = Assert.Single(marge.Deletions);
        Assert.Equal(("Familia", "nota.txt"), (seen.Folder, seen.Path));

        var restored = await marge.RestoreAsync(seen, default);
        Assert.True(restored.Failed == 0, restored.FirstFailure);
        Assert.Null(restored.NewName);
        await marge.SyncAllAsync(default);
        await _service.SyncAllAsync(default);
        Assert.Equal("hola", File.ReadAllText(Path.Combine(margeRoot, "nota.txt")));
        Assert.Equal("hola", File.ReadAllText(Path.Combine(homeroRoot, "nota.txt")));
    }

    [Fact]
    public async Task Nobody_can_be_called_like_the_common_space_and_it_is_not_listed_as_a_person()
    {
        await Assert.ThrowsAsync<ArgumentException>(() => _service.SetPersonAsync("Compartido", Password, default));
        await _service.SetPersonAsync("homero", Password, default);
        await _service.CreateSharedAsync(Local("Familia"), "Familia", [], default);

        Assert.Equal(["homero"], await _service.ListPeopleAsync(default));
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
