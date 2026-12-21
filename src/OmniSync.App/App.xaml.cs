using System.ComponentModel;
using System.IO;
using System.Net.Http;
using System.Text.Json;
using System.Windows;
using System.Windows.Threading;
using OmniSync.App.Themes;
using OmniSync.App.ViewModels;
using OmniSync.Infrastructure.Auth;
using OmniSync.Infrastructure.Data;
using OmniSync.Infrastructure.Engine;
using OmniSync.Infrastructure.Execution;
using OmniSync.Infrastructure.Graph;
using OmniSync.Infrastructure.Local;
using Velopack;
using Forms = System.Windows.Forms;

namespace OmniSync.App;

public partial class App : Application, IDisposable
{
    private const string InstanceName = "OmniSync.Instancia";
    private static readonly TimeSpan Quiet = TimeSpan.FromSeconds(3);
    private static readonly TimeSpan Interval = TimeSpan.FromSeconds(60);

    private Mutex? _instance;
    private EventWaitHandle? _show;
    private RegisteredWaitHandle? _showWait;
    private HttpClient? _http;
    private SyncService? _service;
    private MainViewModel? _model;
    private Forms.NotifyIcon? _tray;
    private bool _exiting;
    private bool _refreshQueued;
    private TrayFlyout? _flyout;
    private FolderWatcher? _watcher;
    private HashSet<string> _alerted = [];

    [STAThread]
    private static void Main(string[] args)
    {
        // Solo con la aplicación instalada: sin instalar (desarrollo) no hace nada.
        VelopackApp.Build()
            .OnBeforeUninstallFastCallback(_ => Installation.BeforeUninstall())
            .Run();

        App app = new();
        app.InitializeComponent();
        app.Run();
    }

    protected override async void OnStartup(StartupEventArgs e)
    {
        ArgumentNullException.ThrowIfNull(e);
        base.OnStartup(e);
        AppProfile.Start(e.Args);
        ThemeManager.Start(this);
        ThemeManager.Apply(AppTheme.System);

#if DEBUG
        if (e.Args is ["--capturas", var target])
        {
            Screenshots.Save(target);
            Shutdown();
            return;
        }
#endif

        // Dos instancias sobre las mismas carpetas se estorbarían: la segunda solo muestra la primera.
        _show = new EventWaitHandle(false, EventResetMode.AutoReset, InstanceName + AppProfile.InstanceSuffix + ".Mostrar");
        _instance = new Mutex(initiallyOwned: true, InstanceName + AppProfile.InstanceSuffix, out var first);
        if (!first)
        {
            _show.Set();
            Shutdown();
            return;
        }

        try
        {
            _model = await CreateModelAsync();
        }
#pragma warning disable CA1031 // Si no puede arrancar, se explica el motivo y se cierra.
        catch (Exception error)
#pragma warning restore CA1031
        {
            Dialog.Inform(null, "OmniSync no pudo iniciar", error.Message);
            Shutdown();
            return;
        }

        ThemeManager.Apply(_service!.Config.Theme);
        var window = new MainWindow(_model);
        window.Closing += OnWindowClosing;
        MainWindow = window;
        CreateTray();

        _showWait = ThreadPool.RegisterWaitForSingleObject(
            _show, (_, _) => Dispatcher.BeginInvoke(ShowWindow), null, Timeout.Infinite, executeOnlyOnce: false);

        _flyout = new TrayFlyout(_model, ShowWindow, Quit);
        _watcher = new FolderWatcher(Quiet, () => Dispatcher.BeginInvoke(async () => await _model.SyncAsync()));
        _service!.Changed += (_, _) => Dispatcher.BeginInvoke(QueueRefresh);
        var timer = new DispatcherTimer { Interval = Interval };
        timer.Tick += async (_, _) => await _model.SyncAsync();
        timer.Start();

        // Al arrancar con Windows, o si así se eligió, no se muestra la ventana, salvo que falte algo por configurar.
        var background = e.Args.Contains(AutoStart.BackgroundArgument) || _service.Config.StartInTray;
        if (!background)
        {
            window.Show();
        }

        await _model.StartAsync();
        QueueRefresh(); // Empieza a vigilar aunque no haya habido cambios.
        _updates = new Updates(() => Dispatcher.Invoke(() => _service!.Status.All(s => s.State != FolderState.Syncing) && _model!.Transfer is null));
        _updates.Start();
        if (background && _model.Step != Screen.Status)
        {
            ShowWindow();
        }
    }

    protected override void OnExit(ExitEventArgs e)
    {
        Dispose();
        base.OnExit(e);
    }

    public void Dispose()
    {
        _showWait?.Unregister(null);
        _updates?.Dispose();
        _tray?.Dispose();
        _watcher?.Dispose();
        _model?.Dispose();
        _http?.Dispose();
        _show?.Dispose();
        _instance?.Dispose();

        // El servicio no se cierra aquí: puede quedar un ciclo terminando y la base aguanta el corte.
        GC.SuppressFinalize(this);
    }

    private sealed record Registration(string ClientId, string RedirectUri);

    private async Task<MainViewModel> CreateModelAsync()
    {
        var file = Path.Combine(AppContext.BaseDirectory, "omnisync.json");
        var registration = (File.Exists(file) ? JsonSerializer.Deserialize<Registration>(await File.ReadAllTextAsync(file)) : null)
            ?? throw new InvalidOperationException("Falta omnisync.json con el identificador de la aplicación de Microsoft.");

        var data = AppProfile.DataFolder();
        Directory.CreateDirectory(data);

        var account = await MicrosoftAccount.CreateAsync(registration.ClientId, registration.RedirectUri, data);
        _http = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false }) { Timeout = TimeSpan.FromMinutes(5) };
        var drive = new GraphDrive(_http, account.GetTokenAsync);
        _service = new SyncService(
            new ConfigStore(Path.Combine(data, "config.json")),
            SyncStore.Open(Path.Combine(data, "estado.db")),
            drive,
            drive,
            new WindowsRecycleBin(),
            KnownFolders.Limits(),
            Environment.MachineName,
            new WindowsRecycledFiles());
        return new MainViewModel(_service, account);
    }

    // Con muchos archivos llegan muchos avisos seguidos: se atienden juntos.
    private void QueueRefresh()
    {
        if (_refreshQueued)
        {
            return;
        }

        _refreshQueued = true;
        Dispatcher.BeginInvoke(DispatcherPriority.Background, () =>
        {
            _refreshQueued = false;
            _model!.Refresh();
            _watcher!.Watch(_service!.Config.Folders.Select(f => f.LocalPath));
            UpdateTray();
            UpdateExplorerEntry();
        });
    }

    private Updates? _updates;
    private string? _entryShown;

    /// <summary>La entrada «OmniSync» del Explorador sigue a las carpetas configuradas. Los perfiles de prueba no la crean.</summary>
    private void UpdateExplorerEntry()
    {
        if (AppProfile.Name is not null || _service is null)
        {
            return;
        }

        var folders = _service.Config.Person is null
            ? []
            : _service.Config.Folders.Select(f => (f.Name, f.LocalPath)).ToList();
        var signature = string.Join('|', folders.Select(f => f.Name + "=" + f.LocalPath));
        if (signature == _entryShown)
        {
            return;
        }

        try
        {
            var hub = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "OmniSync");
            new ExplorerNavigation(hub, Environment.ProcessPath ?? "").Apply(folders);
            _entryShown = signature;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or System.Runtime.InteropServices.COMException
            or System.Security.SecurityException or InvalidOperationException)
        {
            // Es un detalle de comodidad: si no se puede, la aplicación sigue igual y se reintenta en el próximo cambio.
        }
    }

    private void UpdateTray()
    {
        var text = "OmniSync" + AppProfile.Suffix + ": " + _model!.Summary;
        _tray!.Text = text.Length > 63 ? text[..63] : text; // NotifyIcon admite hasta 63 caracteres.

        // Un aviso cuando algo pasa a necesitar atención, no en cada ciclo.
        var attention = _model.Folders
            .Where(f => f.State is FolderState.Problem or FolderState.NeedsConfirmation)
            .ToList();
        if (attention.FirstOrDefault(f => !_alerted.Contains(f.Id)) is { } folder)
        {
            _tray.ShowBalloonTip(5000, folder.Name, folder.Message, Forms.ToolTipIcon.Warning);
        }

        if (!_model.Folders.Any(f => f.State == FolderState.Syncing))
        {
            _alerted = attention.Select(f => f.Id).ToHashSet();
        }
    }

    internal static System.Drawing.Icon LoadTrayIcon()
    {
        using var stream = GetResourceStream(new Uri("/OmniSync;component/Assets/omnisync.ico", UriKind.Relative)).Stream;
        return new System.Drawing.Icon(stream, Forms.SystemInformation.SmallIconSize);
    }

    private void CreateTray()
    {
        var menu = new Forms.ContextMenuStrip();
        menu.Items.Add("Abrir OmniSync", null, (_, _) => ShowWindow());
        menu.Items.Add("Sincronizar ahora", null, async (_, _) => await _model!.SyncAsync());
        menu.Items.Add("Salir", null, (_, _) => Quit());

        _tray = new Forms.NotifyIcon
        {
            Icon = LoadTrayIcon(),
            Text = "OmniSync" + AppProfile.Suffix,
            ContextMenuStrip = menu,
            Visible = true,
        };
        _tray.MouseClick += (_, e) =>
        {
            if (e.Button == Forms.MouseButtons.Left)
            {
                _flyout?.Toggle();
            }
        };
        _tray.BalloonTipClicked += (_, _) => ShowWindow();
    }

    // Cerrar la ventana la deja en la bandeja: la sincronización sigue.
    private void OnWindowClosing(object? sender, CancelEventArgs e)
    {
        if (!_exiting)
        {
            e.Cancel = true;
            MainWindow.Hide();
        }
    }

    private void ShowWindow()
    {
        MainWindow.Show();
        MainWindow.WindowState = WindowState.Normal;
        MainWindow.Activate();
    }

    private void Quit()
    {
        var sending = _service?.CurrentTransfer is not null
            ? " Hay un archivo a medias: continuará cuando vuelvas a abrir OmniSync."
            : "";
        if (!Dialog.Confirm(
            MainWindow,
            "¿Salir de OmniSync?",
            "Mientras esté cerrado no se sincroniza nada: lo que cambies no tendrá copia de seguridad y podrías perderlo si le pasa algo a este equipo." + sending,
            "Salir"))
        {
            return;
        }

        _exiting = true;
        _model?.CancelSync();
        Shutdown();
    }
}
