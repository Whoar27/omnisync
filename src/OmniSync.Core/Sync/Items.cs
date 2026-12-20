namespace OmniSync.Core.Sync;

public enum ItemKind
{
    File,
    Folder,
}

/// <summary>Identidad del contenido de un archivo. Las fechas nunca intervienen.</summary>
public readonly record struct FileContent(long Size, string Hash);

/// <summary>Las rutas son relativas al par sincronizado y usan '/'.</summary>
/// <param name="Content">En un archivo, null significa que no se pudo leer.</param>
public sealed record LocalItem(string Path, ItemKind Kind, string? LocalId = null, FileContent? Content = null);

/// <param name="Content">En un archivo, null significa que la nube aún no entrega su hash.</param>
public sealed record RemoteItem(string Path, ItemKind Kind, string RemoteId, FileContent? Content = null, string? ETag = null);

/// <summary>Último estado que se confirmó igual en los dos lados.</summary>
public sealed record BaseItem(string Path, ItemKind Kind, string RemoteId, string? LocalId = null, FileContent? Content = null);
