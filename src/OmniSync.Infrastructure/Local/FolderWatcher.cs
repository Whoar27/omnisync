using OmniSync.Core.Sync;

namespace OmniSync.Infrastructure.Local;

/// <summary>
/// Avisa cuando algo cambia en las carpetas, tras un momento de calma. Solo sirve para reaccionar
/// antes: la verdad sigue saliendo de escanear, así que perder un aviso no pierde nada.
/// </summary>
public sealed class FolderWatcher : IDisposable
{
    private readonly TimeSpan _quiet;
    private readonly Timer _timer;
    private readonly Dictionary<string, FileSystemWatcher> _watchers = new(StringComparer.OrdinalIgnoreCase);
    private readonly Lock _lock = new();

    public FolderWatcher(TimeSpan quiet, Action changed)
    {
        ArgumentNullException.ThrowIfNull(changed);

        _quiet = quiet;
        _timer = new Timer(_ => changed());
    }

    /// <summary>Se puede llamar a menudo: solo cambia lo que haga falta.</summary>
    public void Watch(IEnumerable<string> folders)
    {
        ArgumentNullException.ThrowIfNull(folders);

        var wanted = folders.Where(Directory.Exists).ToHashSet(StringComparer.OrdinalIgnoreCase);
        lock (_lock)
        {
            foreach (var gone in _watchers.Keys.Where(k => !wanted.Contains(k)).ToList())
            {
                Stop(gone);
            }

            foreach (var folder in wanted.Where(f => !_watchers.ContainsKey(f)))
            {
                Start(folder);
            }
        }
    }

    public void Dispose()
    {
        lock (_lock)
        {
            foreach (var folder in _watchers.Keys.ToList())
            {
                Stop(folder);
            }
        }

        _timer.Dispose();
    }

    private void Start(string folder)
    {
        try
        {
            var watcher = new FileSystemWatcher(folder) { IncludeSubdirectories = true, InternalBufferSize = 64 * 1024 };
            watcher.Created += OnChange;
            watcher.Changed += OnChange;
            watcher.Deleted += OnChange;
            watcher.Renamed += OnChange;
            watcher.Error += (_, _) =>
            {
                // Se perdieron avisos o la carpeta desapareció: se revisa y se volverá a vigilar.
                lock (_lock)
                {
                    Stop(folder);
                }

                Schedule();
            };
            watcher.EnableRaisingEvents = true;
            _watchers[folder] = watcher;
        }
        catch (Exception error) when (error is IOException or ArgumentException or UnauthorizedAccessException)
        {
            // Sin avisos en esta carpeta; la revisión periódica sigue funcionando.
        }
    }

    private void Stop(string folder)
    {
        if (_watchers.Remove(folder, out var watcher))
        {
            watcher.Dispose();
        }
    }

    private void OnChange(object sender, FileSystemEventArgs e)
    {
        if (!SyncPlanner.IsIgnoredName(Path.GetFileName(e.FullPath)))
        {
            Schedule();
        }
    }

    private void Schedule()
    {
        try
        {
            _timer.Change(_quiet, Timeout.InfiniteTimeSpan);
        }
        catch (ObjectDisposedException)
        {
            // Un aviso rezagado al cerrar.
        }
    }
}
