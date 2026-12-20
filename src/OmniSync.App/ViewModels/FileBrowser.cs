using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Globalization;
using System.IO;
using System.Windows.Media;
using OmniSync.Core.Sync;

namespace OmniSync.App.ViewModels;

public sealed class FileEntry(string name, string path, bool isFolder, string detail, bool? synced = null)
{
    public string State => synced switch { true => "Sincronizado", false => "Pendiente", null => "" };

    public bool IsSynced => synced == true;

    public string Name { get; } = name;

    public string Path { get; } = path;

    public bool IsFolder { get; } = isFolder;

    public string Detail { get; } = detail;

    public ImageSource? Image => FileIcons.For(Name, IsFolder);
}

/// <summary>Recorre las carpetas sincronizadas. Solo mira: no cambia ni borra nada.</summary>
/// <param name="synced">Dice si algo de una carpeta raíz está sincronizado; null si aún no se sabe.</param>
public sealed class FileBrowser(Func<string, string, long, long, bool?>? synced = null) : INotifyPropertyChanged
{
    private readonly List<(string Name, string Path)> _roots = [];

    // Vacía es la lista de carpetas sincronizadas.
    private string _current = "";

    public event PropertyChangedEventHandler? PropertyChanged;

    public ObservableCollection<FileEntry> Entries { get; } = [];

    public string Location => _current.Length == 0 ? "Carpetas sincronizadas" : _current;

    public string Note { get; private set; } = "";

    public bool CanGoUp => _current.Length > 0;

    public void SetRoots(IEnumerable<(string Name, string Path)> roots)
    {
        ArgumentNullException.ThrowIfNull(roots);
        var list = roots.ToList();
        if (list.SequenceEqual(_roots))
        {
            return;
        }

        _roots.Clear();
        _roots.AddRange(list);
        if (_current.Length > 0 && !_roots.Any(r => IsInside(_current, r.Path)))
        {
            _current = "";
        }

        Reload();
    }

    public void Open(FileEntry entry)
    {
        ArgumentNullException.ThrowIfNull(entry);

        if (!entry.IsFolder)
        {
            Shell.Open(entry.Path);
            return;
        }

        _current = entry.Path;
        Reload();
    }

    public void Up()
    {
        _current = _roots.Any(r => string.Equals(r.Path, _current, StringComparison.OrdinalIgnoreCase))
            ? ""
            : System.IO.Path.GetDirectoryName(_current) ?? "";
        Reload();
    }

    public void OpenInExplorer()
    {
        var folder = _current.Length > 0 ? _current : _roots.FirstOrDefault().Path;
        if (folder is not null && Directory.Exists(folder))
        {
            Shell.Open(folder);
        }
    }

    public void Reload()
    {
        Entries.Clear();
        Note = "";
        try
        {
            foreach (var entry in List())
            {
                Entries.Add(entry);
            }

            if (Entries.Count == 0)
            {
                Note = "No hay nada aquí.";
            }
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            Note = "No se puede leer: " + error.Message;
        }

        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(string.Empty));
    }

    private static bool IsInside(string path, string root) =>
        path.Equals(root, StringComparison.OrdinalIgnoreCase)
        || path.StartsWith(root + "\\", StringComparison.OrdinalIgnoreCase);

    private IEnumerable<FileEntry> List()
    {
        if (_current.Length == 0)
        {
            return _roots.Select(r => new FileEntry(r.Name, r.Path, true, r.Path));
        }

        var root = _roots.FirstOrDefault(r => IsInside(_current, r.Path)).Path;
        return new DirectoryInfo(_current).EnumerateFileSystemInfos()
            .Where(i => !SyncPlanner.IsIgnoredName(i.Name))
            .OrderByDescending(i => i is DirectoryInfo)
            .ThenBy(i => i.Name, StringComparer.CurrentCultureIgnoreCase)
            .Select(i => new FileEntry(
                i.Name,
                i.FullName,
                i is DirectoryInfo,
                i is FileInfo file
                    ? $"{Sizes.Text(file.Length)} · {file.LastWriteTime.ToString("g", CultureInfo.CurrentCulture)}"
                    : "",
                root is null
                    ? null
                    : synced?.Invoke(
                        root,
                        System.IO.Path.GetRelativePath(root, i.FullName),
                        i is FileInfo sized ? sized.Length : 0,
                        i.LastWriteTimeUtc.Ticks)))
            .ToList();
    }
}
