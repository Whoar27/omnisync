using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using OmniSync.Core.Sync;
using OmniSync.Infrastructure.Data;

namespace OmniSync.App.ViewModels;

/// <summary>Una línea de la actividad reciente.</summary>
public sealed class ActivityRow(ActivityEntry entry, string? root = null)
{
    private ICommand? _open;

    public ActivityEntry Entry => entry;

    public bool IsFolder => entry.Path.EndsWith('/');

    /// <summary>En la Papelera, las carpetas se pueden abrir.</summary>
    public Visibility EnterVisibility => IsFolder ? Visibility.Visible : Visibility.Hidden;

    /// <summary>Lo borrado antes de guardar su identificador no se puede restaurar.</summary>
    public Visibility RestoreVisibility => entry.RemoteId is null ? Visibility.Collapsed : Visibility.Visible;

    /// <summary>Abre el archivo, o su carpeta si ya no está. Lo borrado no se abre.</summary>
    public ICommand Open => _open ??= new RelayCommand(
        () => Shell.Open(Target!),
        () => entry.Type is not (OperationType.RecycleLocal or OperationType.RecycleRemote) && Target is not null);

    public bool CanOpen => Open.CanExecute(null);

    private string? Target
    {
        get
        {
            if (root is null)
            {
                return null;
            }

            var full = Path.GetFullPath(Path.Combine(root, entry.Path.TrimEnd('/')));
            return Path.Exists(full) ? full
                : Directory.Exists(Path.GetDirectoryName(full)) ? Path.GetDirectoryName(full)
                : null;
        }
    }

    public string Name => entry.Path.TrimEnd('/').Split('/')[^1];

    public ImageSource? Image => FileIcons.For(Name, entry.Path.EndsWith('/'));

    public string What => entry.Type switch
    {
        OperationType.Upload => "Guardado en la nube",
        OperationType.Download => "Descargado a este equipo",
        OperationType.KeepBoth => "Cambió en dos sitios: se guardaron las dos versiones",
        OperationType.RecycleLocal => "Se borró en otro equipo",
        OperationType.RecycleRemote => "Lo borraste en este equipo",
        OperationType.MoveLocal => "Movido o renombrado en este equipo",
        OperationType.MoveRemote => "Movido o renombrado en otro equipo",
        OperationType.CreateLocalFolder => "Carpeta nueva desde otro equipo",
        OperationType.CreateRemoteFolder => "Carpeta nueva creada aquí",
        _ => "",
    };

    private string Location
    {
        get
        {
            var path = entry.Path.TrimEnd('/');
            var cut = path.LastIndexOf('/');
            return cut < 0 ? entry.Folder : entry.Folder + "/" + path[..cut];
        }
    }

    /// <summary>Carpeta y momento: la hora si es de hoy, la fecha si no.</summary>
    public string Where => Location + " · "
        + entry.At.ToString(entry.At.Date == DateTime.Today ? "t" : "g", CultureInfo.CurrentCulture);
}
