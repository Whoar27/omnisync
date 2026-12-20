using System.Globalization;
using OmniSync.Core.Sync;
using OmniSync.Infrastructure.Data;

namespace OmniSync.App.ViewModels;

/// <summary>Una línea de la actividad reciente.</summary>
public sealed class ActivityRow(ActivityEntry entry)
{
    public string Name => entry.Path[(entry.Path.LastIndexOf('/') + 1)..];

    public string What => entry.Type switch
    {
        OperationType.Upload => "Subido a OneDrive",
        OperationType.Download => "Descargado a este equipo",
        OperationType.KeepBoth => "Cambió en los dos lados: se guardaron ambos",
        OperationType.RecycleLocal => "A la Papelera de Windows (se borró en OneDrive)",
        OperationType.RecycleRemote => "A la papelera de OneDrive (se borró aquí)",
        OperationType.MoveLocal => "Movido o renombrado en este equipo",
        OperationType.MoveRemote => "Movido o renombrado en OneDrive",
        OperationType.CreateLocalFolder => "Carpeta creada en este equipo",
        OperationType.CreateRemoteFolder => "Carpeta creada en OneDrive",
        _ => "",
    };

    /// <summary>Carpeta y momento: la hora si es de hoy, la fecha si no.</summary>
    public string Where => entry.Folder + " · "
        + entry.At.ToString(entry.At.Date == DateTime.Today ? "t" : "g", CultureInfo.CurrentCulture);
}
