using System.Globalization;
using System.Text.Json;

namespace OmniSync.Infrastructure.Engine;

/// <param name="Id">Único por alta: una carpeta que se vuelve a añadir empieza sin historia.</param>
/// <param name="Name">Nombre en la nube, dentro de la carpeta de la persona (o del espacio común si es compartida).</param>
/// <param name="Shared">Vive en <c>OmniSync/Compartido</c> y la ven las personas con acceso.</param>
public sealed record SyncFolder(string Id, string Name, string LocalPath, string CloudId, bool Shared = false);

public enum AppTheme
{
    System,
    Light,
    Dark,
}

public sealed record AppConfig
{
    public AppTheme Theme { get; init; }

    /// <summary>Al abrir la aplicación no se muestra la ventana: queda en la bandeja.</summary>
    public bool StartInTray { get; init; }

    /// <summary>Cuenta de Microsoft a la que pertenecen las carpetas configuradas.</summary>
    public string? Account { get; init; }

    public string? Person { get; init; }

    public string? PersonFolderId { get; init; }

    public IReadOnlyList<SyncFolder> Folders { get; init; } = [];

    public bool Paused { get; init; }
}

/// <summary>Ajustes en JSON. Se guardan en un temporal y se reemplaza el archivo de una vez.</summary>
public sealed class ConfigStore(string file)
{
    private static readonly JsonSerializerOptions Options = new() { WriteIndented = true };

    public AppConfig Load()
    {
        if (!File.Exists(file))
        {
            return new AppConfig();
        }

        try
        {
            return JsonSerializer.Deserialize<AppConfig>(File.ReadAllText(file), Options) ?? new AppConfig();
        }
        catch (JsonException)
        {
            // Se aparta; al configurar de nuevo las carpetas empiezan sin historia y nada se borra.
            File.Move(file, file + ".dañado-" + DateTime.UtcNow.ToString("yyyyMMddHHmmssfff", CultureInfo.InvariantCulture));
            return new AppConfig();
        }
    }

    public void Save(AppConfig config)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(file))!);
        var temporary = file + ".tmp";
        using (var stream = File.Create(temporary))
        {
            JsonSerializer.Serialize(stream, config, Options);
            stream.Flush(flushToDisk: true);
        }

        File.Move(temporary, file, overwrite: true);
    }
}
