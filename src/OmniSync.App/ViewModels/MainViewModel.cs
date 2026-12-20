using System.Collections.ObjectModel;
using System.ComponentModel;
using System.IO;
using System.Runtime.CompilerServices;
using System.Windows;
using OmniSync.Infrastructure.Auth;
using OmniSync.Infrastructure.Data;
using OmniSync.Infrastructure.Engine;

namespace OmniSync.App.ViewModels;

public enum Screen
{
    SignIn,
    Person,
    Folders,
    Status,
}

/// <summary>El estado de la ventana. Sin servicio solo sirve para mostrar datos de ejemplo.</summary>
public sealed class MainViewModel(SyncService? service, MicrosoftAccount? account) : INotifyPropertyChanged, IDisposable
{
    private CancellationTokenSource _sync = new();
    private bool _syncing;
    private Screen _step;
    private string _accountName = "";
    private string _person = "";
    private string _error = "";
    private string _busy = "";

    public event PropertyChangedEventHandler? PropertyChanged;

    public Screen Step
    {
        get => _step;
        set => Set(ref _step, value);
    }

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
        set => Set(ref _error, value);
    }

    /// <summary>Vacío cuando se puede usar la ventana.</summary>
    public string Busy
    {
        get => _busy;
        set
        {
            Set(ref _busy, value);
            Raise(nameof(Idle));
        }
    }

    public bool Idle => Busy.Length == 0;

    public bool Paused => service?.Config.Paused ?? false;

    public string PauseText => Paused ? "Reanudar" : "Pausar";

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

    public ObservableCollection<FolderChoice> Choices { get; } = [];

    public ObservableCollection<FolderRow> Folders { get; } = [];

    public ObservableCollection<ActivityRow> Activity { get; } = [];

    public Visibility NoActivityVisibility => Activity.Count == 0 ? Visibility.Visible : Visibility.Collapsed;

    /// <summary>El archivo en curso, o la cuenta si no se está sincronizando.</summary>
    public string Current =>
        Folders.Select(f => f.Current).FirstOrDefault(c => c.Length > 0)
        ?? (Person.Length == 0 ? "Sin configurar" : $"{Person} · {AccountName}");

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
            await account!.SignOutAsync();
            AccountName = "";
            Step = Screen.SignIn;
        });
    }

    public async Task ChoosePersonAsync(string name)
    {
        await RunAsync("Preparando tu carpeta en OneDrive…", async () =>
        {
            await service!.SetPersonAsync(name, CancellationToken.None);
            Person = service.Config.Person!;
            ShowChoices(selectAll: true);
        });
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

        Step = Screen.Folders;
    }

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
        if (service is null || _syncing || Step != Screen.Status || Paused)
        {
            return;
        }

        _syncing = true;
        try
        {
            await service.SyncAllAsync(_sync.Token);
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
            Show(service.Status);
            ShowActivity(service.Activity);
        }
    }

    public void Show(IEnumerable<FolderStatus> statuses)
    {
        var rows = statuses.Select(s => new FolderRow(s)).ToList();
        Folders.Clear();
        rows.ForEach(Folders.Add);
        Raise(nameof(Summary));
        Raise(nameof(Paused));
        Raise(nameof(PauseText));
        Raise(nameof(Current));
    }

    public void ShowActivity(IReadOnlyList<ActivityEntry> entries)
    {
        Activity.Clear();
        foreach (var entry in entries)
        {
            Activity.Add(new ActivityRow(entry));
        }

        Raise(nameof(NoActivityVisibility));
    }

    public void Dispose() => _sync.Dispose();

    private async Task EnterAsync(string accountName)
    {
        AccountName = accountName;
        await service!.UseAccountAsync(accountName);
        if (service.Config.Person is { } person)
        {
            Person = person;
            Step = Screen.Status;
            Refresh();
            return;
        }

        People.Clear();
        foreach (var name in await service.ListPeopleAsync(CancellationToken.None))
        {
            People.Add(name);
        }

        Step = Screen.Person;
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
