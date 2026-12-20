using System.Windows;
using System.Windows.Media;
using OmniSync.Core.Sync;
using OmniSync.Infrastructure.Engine;

namespace OmniSync.App.ViewModels;

/// <summary>El archivo que se está subiendo o descargando ahora.</summary>
public sealed class TransferRow(Transfer transfer)
{
    public string Name => transfer.Path.Split('/')[^1];

    public ImageSource? Image => FileIcons.For(Name, false);

    public int Percent => transfer.Percent ?? 0;

    // Los archivos pequeños terminan antes de poder medir nada: van sin barra.
    public Visibility BarVisibility => transfer.Percent is null ? Visibility.Collapsed : Visibility.Visible;

    public string What => transfer.Type switch
    {
        OperationType.Upload => "Guardando en la nube",
        OperationType.Download => "Descargando a este equipo",
        _ => "Cambió en los dos lados: descargando la otra versión",
    } + (transfer.Percent is null ? "…" : $" · {transfer.Percent} %");

    public string Where => transfer.Count > 1
        ? $"{transfer.Folder} · {transfer.Number} de {transfer.Count}"
        : transfer.Folder;
}
