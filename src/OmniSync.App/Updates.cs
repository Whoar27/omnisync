using System.IO;
using System.Text.Json;
using Velopack;

namespace OmniSync.App;

/// <summary>
/// Busca versiones nuevas cada pocas horas y las deja descargadas. Se aplican al volver a abrir la aplicación:
/// nunca se reinicia a mitad de una sincronización. Sin instalar, o sin dirección de actualizaciones, no hace nada.
/// </summary>
internal sealed class Updates : IDisposable
{
    private static readonly TimeSpan Every = TimeSpan.FromHours(6);

    private System.Threading.Timer? _timer;

    public void Start()
    {
        if (Source() is null)
        {
            return;
        }

        _timer = new System.Threading.Timer(async _ => await CheckAsync(), null, TimeSpan.FromMinutes(2), Every);
    }

    public void Dispose() => _timer?.Dispose();

    /// <summary>La dirección o carpeta con las versiones, de <c>omnisync.json</c> (clave <c>updates</c>). Null si no hay.</summary>
    private static string? Source()
    {
        var file = Path.Combine(AppContext.BaseDirectory, "omnisync.json");
        if (!File.Exists(file))
        {
            return null;
        }

        try
        {
            using var json = JsonDocument.Parse(File.ReadAllText(file));
            return json.RootElement.TryGetProperty("updates", out var value) && value.GetString() is { Length: > 0 } text ? text : null;
        }
        catch (Exception error) when (error is JsonException or IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    private static async Task CheckAsync()
    {
        try
        {
            var manager = new UpdateManager(Source()!);
            if (!manager.IsInstalled)
            {
                return;
            }

            if (await manager.CheckForUpdatesAsync() is { } found)
            {
                await manager.DownloadUpdatesAsync(found);
            }
        }
#pragma warning disable CA1031 // Una actualización que falla nunca debe molestar: se reintenta en la próxima ronda.
        catch (Exception)
#pragma warning restore CA1031
        {
        }
    }
}
