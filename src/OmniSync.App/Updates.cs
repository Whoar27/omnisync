using System.IO;
using System.Text.Json;
using Velopack;

namespace OmniSync.App;

/// <summary>
/// Busca versiones nuevas cada pocas horas, las descarga y las instala solas. La aplicación se reinicia solo cuando
/// no hay nada sincronizándose; si se cortara por cualquier motivo, la sincronización continúa donde estaba (el diario
/// lo permite). Sin instalar, o sin dirección de actualizaciones, no hace nada.
/// </summary>
/// <param name="isIdle">Verdadero cuando no se está sincronizando ni transfiriendo nada.</param>
internal sealed class Updates(Func<bool> isIdle) : IDisposable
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

    private async Task CheckAsync()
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

                // Se espera a un momento tranquilo: hasta una hora; si no llega, se vuelve a intentar en la próxima ronda.
                for (var wait = 0; wait < 60; wait++)
                {
                    if (isIdle())
                    {
                        await Task.Delay(TimeSpan.FromSeconds(5));
                        if (isIdle())
                        {
                            manager.ApplyUpdatesAndRestart(found);
                            return;
                        }
                    }

                    await Task.Delay(TimeSpan.FromMinutes(1));
                }
            }
        }
#pragma warning disable CA1031 // Una actualización que falla nunca debe molestar: se reintenta en la próxima ronda.
        catch (Exception)
#pragma warning restore CA1031
        {
        }
    }
}
