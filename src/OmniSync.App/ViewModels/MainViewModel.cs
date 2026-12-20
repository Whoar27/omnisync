using Microsoft.Identity.Client;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.IO;
using System.Runtime.CompilerServices;
using System.Windows;
using OmniSync.Core.Setup;
using OmniSync.App.Themes;
using OmniSync.Core.Sync;
using OmniSync.Infrastructure.Auth;
using OmniSync.Infrastructure.Data;
using OmniSync.Infrastructure.Engine;
using OmniSync.Infrastructure.Execution;

namespace OmniSync.App.ViewModels;

public enum Screen
{
    SignIn,
    Person,
    Folders,
    Status,
    Password,
}

public enum Section
{
    Home,
    Folders,
    Shared,
    Files,
    Trash,
    Settings,
}

/// <summary>El estado de la ventana. Sin servicio solo sirve para mostrar datos de ejemplo.</summary>
public sealed class MainViewModel(SyncService? service, MicrosoftAccount? account) : INotifyPropertyChanged, IDisposable
{
    private CancellationTokenSource _sync = new();
    private bool _syncing;
    private bool _again;
    private DateTime _storageChecked;
    private static readonly TimeSpan StorageEvery = TimeSpan.FromMinutes(5);
    private Screen _step;
    private string _accountName = "";
    private string _person = "";
    private string _error = "";
    private string _busy = "";

    public event PropertyChangedEventHandler? PropertyChanged;

    private Section _section;
    private AppTheme? _theme;
    private string _storage = "";

    public Screen Step
    {
        get => _step;
        set
        {
            Set(ref _step, value);
            Raise(nameof(SetupVisibility));
        }
    }

    private IReadOnlyList<ActivityEntry> _shown = [];

    public Visibility MessageVisibility =>
        Busy.Length == 0 && Error.Length == 0 ? Visibility.Collapsed : Visibility.Visible;

    public Visibility SetupVisibility => Step == Screen.Status ? Visibility.Collapsed : Visibility.Visible;

    public Section Section
    {
        get => _section;
        set
        {
            Set(ref _section, value);
            if (value == Section.Files)
            {
                Browser.Reload();
            }
            else if (value == Section.Shared)
            {
                _ = LoadSharedAsync();
            }
            else if (value == Section.Settings)
            {
                _ = LoadStorageAsync();
            }
        }
    }

    private FileBrowser? _browser;

    /// <summary>Solo para las capturas, que no tienen nada sincronizado de verdad.</summary>
    internal Func<string, bool?>? SampleState { get; set; }

    public FileBrowser Browser => _browser ??= new FileBrowser((root, path, size, modified) =>
        service?.Config.Folders.FirstOrDefault(f => string.Equals(f.LocalPath, root, StringComparison.OrdinalIgnoreCase))
            is { } folder
            ? service.IsSynced(folder.Id, path, size, modified)
            : SampleState?.Invoke(path), new WindowsRecycleBin().TryRecycle);

    public string StorageText
    {
        get => _storage;
        set => Set(ref _storage, value);
    }

    public double StoragePercent { get; private set; }

    public StorageLevel StorageLevel => StorageRules.Level(StoragePercent);

    public Visibility StorageVisibility => StorageText.Length == 0 ? Visibility.Collapsed : Visibility.Visible;

    public void ShowStorage(long used, long total)
    {
        StoragePercent = StorageRules.Percent(used, total);
        StorageText = $"{Sizes.Text(used)} de {Sizes.Text(total)} ({StoragePercent:0} %)";
        Raise(nameof(StoragePercent));
        Raise(nameof(StorageLevel));
        Raise(nameof(StorageVisibility));
    }

    public string PersonText => $"Carpeta en OneDrive: OmniSync/{Person}";

    public bool StartWithWindows
    {
        get => AutoStart.Enabled;
        set
        {
            try
            {
                AutoStart.Enabled = value;
            }
            catch (Exception error) when (error is UnauthorizedAccessException or System.Security.SecurityException or IOException)
            {
                Error = "No se pudo cambiar el arranque con Windows: " + error.Message;
            }

            Raise(nameof(StartWithWindows));
        }
    }

    private bool? _startInTray;

    public bool StartInTray
    {
        get => _startInTray ?? service?.Config.StartInTray ?? false;
        set
        {
            _startInTray = value;
            service?.SetStartInTray(value);
            Raise(nameof(StartInTray));
        }
    }

    /// <summary>Posición en la lista: según Windows, claro, oscuro.</summary>
    public int ThemeIndex
    {
        get => (int)(_theme ?? service?.Config.Theme ?? AppTheme.System);
        set
        {
            _theme = (AppTheme)value;
            ThemeManager.Apply(_theme.Value);
            service?.SetTheme(_theme.Value);
            Raise(nameof(ThemeIndex));
        }
    }

    public static string DeviceText => "Este equipo: " + Environment.MachineName;

    public static string VersionText =>
        "OmniSync " + typeof(MainViewModel).Assembly.GetName().Version?.ToString(3);

    /// <summary>Cancelar solo tiene sentido al añadir carpetas más tarde.</summary>
    public Visibility CancelVisibility { get; private set; } = Visibility.Collapsed;

    public ObservableCollection<FolderRow> Attention { get; } = [];

    public ObservableCollection<ActivityRow> Trash { get; } = [];

    public Visibility NoTrashVisibility => Trash.Count == 0 ? Visibility.Visible : Visibility.Collapsed;

    public string AccountName
    {
        get => _accountName;
        set => Set(ref _accountName, value);
    }

    public string Person
    {
        get => _person;
        set => Set(ref _person, value);
    }

    public string Error
    {
        get => _error;
        set
        {
            Set(ref _error, value);
            Raise(nameof(MessageVisibility));
        }
    }

    /// <summary>Vacío cuando se puede usar la ventana.</summary>
    public string Busy
    {
        get => _busy;
        set
        {
            Set(ref _busy, value);
            Raise(nameof(Idle));
            Raise(nameof(MessageVisibility));
        }
    }

    public bool Idle => Busy.Length == 0;

    public bool Paused => service?.Config.Paused ?? false;

    public string PauseText => Paused ? "Reanudar" : "Pausar";

    public string FlyoutTitle => Person.Length == 0 ? "OmniSync" : $"OmniSync · {Person}";

    /// <summary>Paused, Attention, Busy o Ok: decide el símbolo del panel.</summary>
    public string Health =>
        Paused ? "Paused"
        : Folders.Any(f => f.State is FolderState.Problem or FolderState.NeedsConfirmation) ? "Attention"
        : Folders.Any(f => f.State == FolderState.Syncing) ? "Busy"
        : "Ok";

    public string Summary
    {
        get
        {
            if (Paused)
            {
                return "Sincronización en pausa";
            }

            if (Folders.Count == 0)
            {
                return "No hay carpetas sincronizadas";
            }

            if (Folders.Any(f => f.State is FolderState.Problem or FolderState.NeedsConfirmation))
            {
                return "Hay carpetas que necesitan atención";
            }

            return Folders.All(f => f.State == FolderState.UpToDate) ? "Todo está al día" : "Sincronizando…";
        }
    }

    public ObservableCollection<string> People { get; } = [];

    internal void RefreshPeopleView()
    {
        Raise(nameof(PeopleVisibility));
        Raise(nameof(NewPersonTitle));
    }

    public Visibility PeopleVisibility => People.Count == 0 ? Visibility.Collapsed : Visibility.Visible;

    public string NewPersonTitle => People.Count == 0 ? "Escribe tu nombre" : "O escribe un nombre nuevo";

    public ObservableCollection<FolderChoice> Choices { get; } = [];

    public ObservableCollection<FolderRow> Folders { get; } = [];

    public ObservableCollection<ActivityRow> Activity { get; } = [];

    public ObservableCollection<ActivityRow> FlyoutActivity { get; } = [];

    private bool _history;
    private bool _flyoutHistory;

    /// <summary>Por defecto solo se ve lo de la última hora; el historial se pide aparte.</summary>
    public bool ShowHistory
    {
        get => _history;
        set
        {
            Set(ref _history, value);
            RebuildActivity();
            Raise(nameof(ActivityTitle));
            Raise(nameof(HistoryGlyph));
            Raise(nameof(HistoryTip));
            Raise(nameof(NoActivityText));
        }
    }

    public bool FlyoutHistory
    {
        get => _flyoutHistory;
        set
        {
            Set(ref _flyoutHistory, value);
            RebuildActivity();
            Raise(nameof(FlyoutTitleVisibility));
        }
    }

    public string ActivityTitle => ShowHistory ? "Historial" : "Actividad reciente";

    public string HistoryGlyph => ShowHistory ? "\uE72B" : "\uE81C";

    public string HistoryTip => ShowHistory ? "Ver solo lo reciente" : "Ver el historial";

    public string NoActivityText =>
        ShowHistory ? "Todavía no hay actividad." : "Todo en orden: no hay cambios en la última hora.";

    public Visibility FlyoutTitleVisibility => FlyoutHistory ? Visibility.Visible : Visibility.Collapsed;

    public string FlyoutNoActivityText =>
        FlyoutHistory ? "Todavía no hay actividad." : "Sin cambios en la última hora.";

    public Visibility NoActivityVisibility =>
        Activity.Count == 0 && Transfer is null ? Visibility.Visible : Visibility.Collapsed;

    public Visibility FlyoutNoActivityVisibility =>
        FlyoutActivity.Count == 0 && Transfer is null ? Visibility.Visible : Visibility.Collapsed;

    private static readonly TimeSpan Recent = TimeSpan.FromHours(1);

    /// <summary>Se llama también con el paso del tiempo: lo que pasa de una hora sale solo de la lista.</summary>
    public void RebuildActivity()
    {
        Fill(Activity, ShowHistory);
        Fill(FlyoutActivity, FlyoutHistory);
        Raise(nameof(NoActivityVisibility));
        Raise(nameof(FlyoutNoActivityVisibility));
        Raise(nameof(FlyoutNoActivityText));
    }

    private void Fill(ObservableCollection<ActivityRow> rows, bool everything)
    {
        var limit = DateTimeOffset.Now - Recent;
        var want = _shown.Where(e => everything || e.At >= limit).ToList();
        if (rows.Select(r => r.Entry).SequenceEqual(want))
        {
            return;
        }

        rows.Clear();
        foreach (var entry in want)
        {
            rows.Add(Row(entry));
        }
    }

    /// <summary>El archivo en curso, o la cuenta si no se está sincronizando.</summary>
    public TransferRow? Transfer { get; private set; }

    public Visibility TransferVisibility => Transfer is null ? Visibility.Collapsed : Visibility.Visible;

    public void ShowTransfer(Transfer? transfer)
    {
        Transfer = transfer is null ? null : new TransferRow(transfer);
        Raise(nameof(Transfer));
        Raise(nameof(TransferVisibility));
        Raise(nameof(NoActivityVisibility));
        Raise(nameof(FlyoutNoActivityVisibility));
        Raise(nameof(Current));
    }

    // Con una fila de transferencia a la vista, repetirlo arriba sobra.
    public string Current =>
        Folders.Select(f => f.Current).FirstOrDefault(c => c.Length > 0 && Transfer is null)
        ?? (Person.Length == 0 ? "Sin configurar" : Person);

    public async Task StartAsync()
    {
        await RunAsync("Abriendo…", async () =>
        {
            var name = await account!.GetNameAsync();
            if (name is null)
            {
                Step = Screen.SignIn;
                return;
            }

            await EnterAsync(name);
        });
        await SyncAsync();
    }

    public async Task SignInAsync()
    {
        await RunAsync("Termina de iniciar sesión en el navegador…", async () =>
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(5));
            await EnterAsync(await account!.SignInAsync(timeout.Token));
        });
        await SyncAsync();
    }

    public async Task SignOutAsync()
    {
        CancelSync();
        await RunAsync("Cerrando sesión…", async () =>
        {
            await service!.SignOutAsync();
            await account!.SignOutAsync();
            AccountName = "";
            Person = "";
            Step = Screen.SignIn;
            Refresh();
        });
    }

    // ---- La contraseña de la persona ----

    private bool _resume;

    public string PasswordPerson { get; private set; } = "";

    public bool CreatingPassword { get; private set; }

    public string PasswordTitle => CreatingPassword ? "Crea tu contraseña" : "Escribe tu contraseña";

    public string PasswordHelp => CreatingPassword
        ? $"Será la llave de la carpeta de «{PasswordPerson}». Se te pedirá cada vez que elijas este nombre en un equipo. Mínimo {AccessLock.MinLength} caracteres."
        : $"Para abrir la carpeta de «{PasswordPerson}».";

    public Visibility ConfirmVisibility => CreatingPassword ? Visibility.Visible : Visibility.Collapsed;

    /// <summary>Al completar la contraseña de quien ya estaba configurado no hay a dónde volver.</summary>
    public Visibility BackVisibility => _resume ? Visibility.Collapsed : Visibility.Visible;

    internal void AskPassword(string person, bool creating, bool resume)
    {
        PasswordPerson = person;
        CreatingPassword = creating;
        _resume = resume;
        Raise(nameof(PasswordPerson));
        Raise(nameof(CreatingPassword));
        Raise(nameof(PasswordTitle));
        Raise(nameof(PasswordHelp));
        Raise(nameof(ConfirmVisibility));
        Raise(nameof(BackVisibility));
        Step = Screen.Password;
    }

    /// <summary>Primero se mira si la persona ya tiene contraseña: según eso se pide o se crea.</summary>
    public async Task ChoosePersonAsync(string name)
    {
        await RunAsync("Comprobando…", async () =>
        {
            var clean = FolderRules.CleanName(name) ?? throw new ArgumentException("Ese nombre no es válido.");
            var has = await service!.PersonHasPasswordAsync(clean, CancellationToken.None);
            AskPassword(clean, creating: !has, resume: false);
        });
    }

    public async Task ConfirmPasswordAsync(string password, string confirm)
    {
        if (CreatingPassword && password != confirm)
        {
            Error = "Las dos contraseñas no coinciden.";
            return;
        }

        await RunAsync("Comprobando…", async () =>
        {
            await service!.SetPersonAsync(PasswordPerson, password, CancellationToken.None);
            Person = service.Config.Person!;
            if (_resume)
            {
                _resume = false;
                Step = Screen.Status;
                Refresh();
                return;
            }

            ShowChoices(selectAll: true);
        });
        await SyncAsync();
    }

    /// <returns>El motivo si no se pudo cambiar; null si se cambió.</returns>
    public async Task<string?> ChangePasswordAsync(string current, string next)
    {
        try
        {
            await service!.ChangePasswordAsync(current, next, CancellationToken.None);
            return null;
        }
        catch (Exception error) when (error is InvalidOperationException or ArgumentException or CloudException
            or System.Net.Http.HttpRequestException or OperationCanceledException)
        {
            return error.Message;
        }
    }

    public void BackToPeople()
    {
        Error = "";
        Step = Screen.Person;
    }

    /// <param name="selectAll">Solo al configurar por primera vez se ofrecen ya marcadas.</param>
    public void ShowChoices(bool selectAll = false)
    {
        Choices.Clear();
        foreach (var (name, path) in KnownFolders.All())
        {
            if (service!.Config.Folders.Any(f => string.Equals(f.LocalPath, path, StringComparison.OrdinalIgnoreCase)))
            {
                continue;
            }

            var choice = new FolderChoice(name, path, KnownFolders.Warning(path), service.CheckFolder(path));
            choice.Selected &= selectAll;
            Choices.Add(choice);
        }

        CancelVisibility = selectAll ? Visibility.Collapsed : Visibility.Visible;
        Raise(nameof(CancelVisibility));
        Step = Screen.Folders;
    }

    public void CancelChoices() => Step = Screen.Status;

    private ActivityRow Row(ActivityEntry entry) => new(
        entry, service?.Config.Folders.FirstOrDefault(f => f.Name == entry.Folder)?.LocalPath);

    private IReadOnlyList<ActivityEntry> _shownTrash = [];
    private long _trashFolder; // El borrado de la carpeta abierta en la Papelera; 0 es la raíz.

    public string TrashPath { get; private set; } = "";

    public bool CanTrashUp => _trashFolder != 0;

    public void ShowTrash(IReadOnlyList<ActivityEntry> deletions)
    {
        ArgumentNullException.ThrowIfNull(deletions);
        if (deletions.SequenceEqual(_shownTrash))
        {
            return;
        }

        _shownTrash = deletions;
        ListTrash();
    }

    public void OpenTrash(ActivityRow row)
    {
        ArgumentNullException.ThrowIfNull(row);
        if (row.IsFolder)
        {
            _trashFolder = row.Entry.Id;
            ListTrash();
        }
    }

    public void TrashUp()
    {
        _trashFolder = SyncService.TrashParents(_shownTrash).GetValueOrDefault(_trashFolder);
        ListTrash();
    }

    private void ListTrash()
    {
        var parents = SyncService.TrashParents(_shownTrash);
        var open = _shownTrash.FirstOrDefault(d => d.Id == _trashFolder);
        _trashFolder = open?.Id ?? 0;
        TrashPath = open is null ? "" : $"En {open.Folder}/{open.Path.TrimEnd('/')}";

        Trash.Clear();
        foreach (var entry in _shownTrash
            .Where(d => parents.GetValueOrDefault(d.Id) == _trashFolder)
            .OrderByDescending(d => open is not null && d.Path.EndsWith('/'))
            .ThenByDescending(d => d.Id))
        {
            Trash.Add(Row(entry));
        }

        Raise(nameof(TrashPath));
        Raise(nameof(CanTrashUp));
        Raise(nameof(CanEmptyTrash));
        Raise(nameof(NoTrashVisibility));
    }

    public int TrashCount => _shownTrash.Count(d => !d.Path.EndsWith('/'));

    public bool CanEmptyTrash => _shownTrash.Count > 0 && TrashIdle;

    private string _trashLocal = "";

    /// <summary>Lo que se está haciendo con la Papelera; vacío si nada.</summary>
    public string TrashWork { get; private set; } = "";

    public double TrashPercent { get; private set; }

    public Visibility TrashWorkVisibility => TrashWork.Length == 0 ? Visibility.Collapsed : Visibility.Visible;

    public bool TrashIdle => TrashWork.Length == 0;

    private void ShowTrashWork()
    {
        var (text, done, total) = service?.TrashWork ?? (null, 0, 0);
        TrashWork = text ?? _trashLocal;
        TrashPercent = total == 0 ? 0 : 100.0 * done / total;
        Raise(nameof(TrashWork));
        Raise(nameof(TrashPercent));
        Raise(nameof(TrashWorkVisibility));
        Raise(nameof(TrashIdle));
        Raise(nameof(CanEmptyTrash));
    }

    public async Task<string> EmptyTrashAsync()
    {
        // Lo que está subiéndose se interrumpe y continúa después: así se empieza enseguida.
        _trashLocal = "Vaciando la papelera…";
        ShowTrashWork();
        CancelSync();
        try
        {
            var result = await service!.EmptyTrashAsync(CancellationToken.None);
            _ = LoadStorageAsync();
            return result.Unsupported
                ? "No se pudo borrar definitivamente. Lo que hay en la papelera desaparecerá solo al cumplirse los 30 días."
                : result.Failed > 0
                    ? $"No se pudieron borrar {result.Failed} elementos; siguen en la papelera. {result.FirstFailure}".Trim()
                    : "";
        }
        catch (Exception error) when (error is OperationCanceledException or MsalException)
        {
            return error.Message;
        }
        finally
        {
            _trashLocal = "";
            ShowTrashWork();
            _ = SyncAsync();
        }
    }

    public RestorePreview PreviewRestore(ActivityEntry entry) => service!.PreviewRestore(entry);

    /// <summary>Qué pasó, para contárselo a la persona.</summary>
    public async Task<(bool Done, string Message)> RestoreAsync(ActivityEntry entry)
    {
        _trashLocal = "Restaurando…";
        ShowTrashWork();
        try
        {
            var result = await service!.RestoreAsync(entry, CancellationToken.None);
            _ = SyncAsync();
            var message = result.NewName is null ? "" : $"Ya había algo con ese nombre: se restauró como «{result.NewName}».";
            return (true, result.Failed == 0
                ? message
                : $"{message} No se pudieron restaurar {result.Failed} elementos; siguen en la Papelera. {result.FirstFailure}".Trim());
        }
        catch (Exception error) when (error is CloudException or OperationCanceledException or MsalException)
        {
            return (false, error.Message);
        }
        finally
        {
            _trashLocal = "";
            ShowTrashWork();
        }
    }

    public async Task LoadStorageAsync()
    {
        if (service is null)
        {
            return;
        }

        _storageChecked = DateTime.UtcNow;
        try
        {
            var (used, total) = await service.GetQuotaAsync(CancellationToken.None);
            ShowStorage(used, total);
        }
        catch (Exception error) when (error is CloudException or OperationCanceledException)
        {
            // Es solo informativo: se deja el último dato conocido.
        }
    }

    // ---- Compartidos ----

    public ObservableCollection<SharedRow> SharedItems { get; } = [];

    public bool NoShared => SharedItems.Count == 0;

    public string? CheckFolder(string path) => service!.CheckFolder(path);

    public async Task LoadSharedAsync()
    {
        if (service is null || Step != Screen.Status)
        {
            return;
        }

        try
        {
            var items = await service.ListSharedAsync(CancellationToken.None);
            SharedItems.Clear();
            foreach (var item in items)
            {
                SharedItems.Add(new SharedRow(item));
            }

            Raise(nameof(NoShared));
        }
        catch (Exception error) when (error is CloudException or InvalidOperationException or OperationCanceledException
            or System.Net.Http.HttpRequestException)
        {
            Error = error.Message;
        }
    }

    /// <summary>Las demás personas de la cuenta, para elegir con quién compartir.</summary>
    public async Task<IReadOnlyList<string>> OtherPeopleAsync()
    {
        var people = await service!.ListPeopleAsync(CancellationToken.None);
        return [.. people.Where(p => !string.Equals(p, service.Config.Person, StringComparison.OrdinalIgnoreCase))];
    }

    private async Task SharedActionAsync(string busy, Func<Task> action)
    {
        await RunAsync(busy, action);
        await LoadSharedAsync();
        Refresh();
        _ = SyncAsync();
    }

    public Task CreateSharedAsync(string path, string name, IEnumerable<string> members) =>
        SharedActionAsync("Creando la carpeta compartida…", () => service!.CreateSharedAsync(path, name, members, CancellationToken.None));

    public Task JoinSharedAsync(string path, string name) =>
        SharedActionAsync("Preparando la carpeta…", () => service!.JoinSharedAsync(path, name, CancellationToken.None));

    public Task SetSharedMembersAsync(string name, IEnumerable<string> members) =>
        SharedActionAsync("Guardando quién tiene acceso…", () => service!.SetSharedMembersAsync(name, members, CancellationToken.None));

    public Task LeaveSharedAsync(string name) =>
        SharedActionAsync("Saliendo de la carpeta…", () => service!.LeaveSharedAsync(name, CancellationToken.None));

    public Task StopSharedAsync(string name) => SharedActionAsync("Quitando la carpeta…", async () =>
    {
        if (service!.Config.Folders.FirstOrDefault(f => f.Shared && string.Equals(f.Name, name, StringComparison.OrdinalIgnoreCase)) is { } folder)
        {
            await service.RemoveFolderAsync(folder.Id);
        }
    });

    public void AddChoice(string path)
    {
        var problem = service!.CheckFolder(path);
        var name = Path.GetFileName(Path.TrimEndingDirectorySeparator(path));
        Choices.Add(new FolderChoice(name, path, KnownFolders.Warning(path), problem) { Selected = problem is null });
    }

    public async Task ConfirmChoicesAsync()
    {
        await RunAsync("Preparando las carpetas…", async () =>
        {
            foreach (var choice in Choices.Where(c => c.Selected && c.Allowed).ToList())
            {
                await service!.AddFolderAsync(choice.Path, choice.Name, CancellationToken.None);
                Choices.Remove(choice);
            }

            Step = Screen.Status;
        });
        Refresh();
        await SyncAsync();
    }

    public async Task SyncAsync()
    {
        if (service is null || Step != Screen.Status || Paused)
        {
            return;
        }

        if (_syncing)
        {
            _again = true;
            return;
        }

        _syncing = true;
        try
        {
            do
            {
                _again = false;
                await service.SyncAllAsync(_sync.Token);
            }
            while (_again && !Paused);

            if (DateTime.UtcNow - _storageChecked > StorageEvery)
            {
                await LoadStorageAsync();
            }
        }
        catch (OperationCanceledException)
        {
            // Pausa o salida: lo que quedó a medias se revisa en el próximo ciclo.
        }
        finally
        {
            _syncing = false;
            Refresh();
        }
    }

    public async Task TogglePauseAsync()
    {
        var pause = !Paused;
        if (pause)
        {
            CancelSync();
        }

        await RunAsync(pause ? "Pausando…" : "Reanudando…", () => service!.SetPausedAsync(pause));
        Refresh();
        await SyncAsync();
    }

    public async Task RemoveAsync(string id)
    {
        CancelSync();
        await RunAsync("Quitando la carpeta…", () => service!.RemoveFolderAsync(id));
        Refresh();
        await SyncAsync();
    }

    public async Task ResolveDeletionsAsync(string id, bool delete)
    {
        await RunAsync("Guardando tu decisión…",
            () => delete ? service!.ApproveDeletionsAsync(id) : service!.KeepFilesAsync(id));
        await SyncAsync();
    }

    public void CancelSync()
    {
        _sync.Cancel();
        _sync.Dispose();
        _sync = new CancellationTokenSource();
    }

    public void Refresh()
    {
        if (service is not null)
        {
            ShowTransfer(service.CurrentTransfer);
            Show(service.Status);
            ShowActivity(service.Activity);
            ShowTrash(service.Deletions);
            ShowTrashWork();
        }
    }

    public void Show(IEnumerable<FolderStatus> statuses)
    {
        var rows = statuses.Select(s => new FolderRow(s)).ToList();
        Folders.Clear();
        rows.ForEach(Folders.Add);
        Attention.Clear();
        foreach (var row in rows.Where(r => r.State is FolderState.Problem or FolderState.NeedsConfirmation))
        {
            Attention.Add(row);
        }

        var roots = rows.Select(r => (r.Name, r.Path)).ToList();
        var syncing = rows.Any(r => r.State == FolderState.Syncing);
        if (!syncing)
        {
            Browser.SetRoots(roots);
        }
        Raise(nameof(Summary));
        Raise(nameof(Health));
        Raise(nameof(FlyoutTitle));
        Raise(nameof(Paused));
        Raise(nameof(PauseText));
        Raise(nameof(Current));
    }

    public void ShowActivity(IReadOnlyList<ActivityEntry> entries)
    {
        ArgumentNullException.ThrowIfNull(entries);
        if (!entries.SequenceEqual(_shown))
        {
            _shown = entries;
            Browser.Reload();
        }

        RebuildActivity();
    }

    public void Dispose() => _sync.Dispose();

    private async Task EnterAsync(string accountName)
    {
        AccountName = accountName;
        await service!.UseAccountAsync(accountName);
        _ = LoadStorageAsync();
        if (service.Config.Person is { } person)
        {
            Person = person;

            // Quien ya estaba configurado sin contraseña tiene que crearla antes de seguir.
            if (await MissingPasswordAsync(person))
            {
                AskPassword(person, creating: true, resume: true);
                return;
            }

            Step = Screen.Status;
            Refresh();
            return;
        }

        People.Clear();
        foreach (var name in await service.ListPeopleAsync(CancellationToken.None))
        {
            People.Add(name);
        }

        Raise(nameof(PeopleVisibility));
        Raise(nameof(NewPersonTitle));
        Step = Screen.Person;
    }

    private async Task<bool> MissingPasswordAsync(string person)
    {
        try
        {
            return !await service!.PersonHasPasswordAsync(person, CancellationToken.None);
        }
        catch (Exception error) when (error is CloudException or System.Net.Http.HttpRequestException or OperationCanceledException)
        {
            return false; // Sin red no se puede comprobar: se sigue como hasta ahora.
        }
    }

    private async Task RunAsync(string busy, Func<Task> action)
    {
        Error = "";
        Busy = busy;
        try
        {
            await action();
        }
#pragma warning disable CA1031 // Cualquier fallo se muestra en la ventana en vez de cerrar la aplicación.
        catch (Exception error)
#pragma warning restore CA1031
        {
            Error = error is OperationCanceledException ? "Se canceló la operación." : error.Message;
        }
        finally
        {
            Busy = "";
        }
    }

    private void Set<T>(ref T field, T value, [CallerMemberName] string? name = null)
    {
        field = value;
        Raise(name!);
    }

    private void Raise(string name) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}
