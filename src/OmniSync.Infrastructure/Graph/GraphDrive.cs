using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using OmniSync.Core.Sync;
using OmniSync.Infrastructure.Data;
using OmniSync.Infrastructure.Execution;

namespace OmniSync.Infrastructure.Graph;

/// <summary>
/// OneDrive a través de Microsoft Graph, siempre por identificadores. El token solo viaja a Graph:
/// las direcciones temporales de subida y descarga se usan sin él.
/// </summary>
/// <param name="http">Debe tener las redirecciones automáticas desactivadas.</param>
public sealed class GraphDrive(
    HttpClient http,
    Func<CancellationToken, Task<string>> getToken,
    Func<TimeSpan, CancellationToken, Task>? delay = null) : ICloudDrive, ICloudFolders
{
    /// <summary>Microsoft exige múltiplos de 320 KiB.</summary>
    public const int FragmentSize = 32 * 320 * 1024;

    private const string Host = "https://graph.microsoft.com/";
    private const string Api = Host + "v1.0/me/drive";
    private const string Conflict = "@microsoft.graph.conflictBehavior";
    private const int Attempts = 5;

    private static readonly string EmptyHash = ComputeEmptyHash();

    private readonly Func<TimeSpan, CancellationToken, Task> _delay = delay ?? Task.Delay;

    public async Task<RemoteChanges> GetChangesAsync(string rootId, string? cursor, CancellationToken cancellationToken)
    {
        var reset = false;
        var url = cursor ?? $"{Api}/items/{Escape(rootId)}/delta";

        // Un elemento puede venir varias veces: vale la última.
        var latest = new Dictionary<string, RemoteNode?>(StringComparer.Ordinal);
        while (true)
        {
            using var response = await SendAsync(() => Request(HttpMethod.Get, url), cancellationToken);
            if (response.StatusCode == HttpStatusCode.Gone && !reset)
            {
                reset = true;
                latest.Clear();
                url = $"{Api}/items/{Escape(rootId)}/delta";
                continue;
            }

            var page = await ReadAsync(response, cancellationToken);
            foreach (var item in page.GetProperty("value").EnumerateArray())
            {
                latest[item.GetProperty("id").GetString()!] = item.TryGetProperty("deleted", out _) ? null : ToNode(item);
            }

            if (page.TryGetProperty("@odata.nextLink", out var next))
            {
                url = next.GetString()!;
                continue;
            }

            return new RemoteChanges(
                [.. latest.Values.OfType<RemoteNode>()],
                [.. latest.Where(x => x.Value is null).Select(x => x.Key)],
                page.GetProperty("@odata.deltaLink").GetString()!,
                reset);
        }
    }

    public async Task<(long Used, long Total)> GetQuotaAsync(CancellationToken cancellationToken)
    {
        using var response = await SendAsync(() => Request(HttpMethod.Get, $"{Api}?$select=quota"), cancellationToken);
        var quota = (await ReadAsync(response, cancellationToken)).GetProperty("quota");
        return (quota.GetProperty("used").GetInt64(), quota.GetProperty("total").GetInt64());
    }

    public async Task<string> EnsureAppFolderAsync(CancellationToken cancellationToken)
    {
        const string name = "OmniSync";
        using var found = await SendAsync(() => Request(HttpMethod.Get, $"{Api}/root:/{name}"), cancellationToken);
        if (found.StatusCode != HttpStatusCode.NotFound)
        {
            return Folder(await ReadAsync(found, cancellationToken), name).Id;
        }

        var body = new JsonObject { ["name"] = name, ["folder"] = new JsonObject(), [Conflict] = "fail" };
        using var created = await SendAsync(
            () => Request(HttpMethod.Post, $"{Api}/root/children", Json(body)), cancellationToken);
        return Node(await ReadAsync(created, cancellationToken)).Id;
    }

    public async Task<IReadOnlyList<RemoteNode>> ListFoldersAsync(string parentId, CancellationToken cancellationToken)
    {
        var result = new List<RemoteNode>();
        string? url = $"{Api}/items/{Escape(parentId)}/children";
        while (url is not null)
        {
            var current = url;
            using var response = await SendAsync(() => Request(HttpMethod.Get, current), cancellationToken);
            var page = await ReadAsync(response, cancellationToken);
            result.AddRange(page.GetProperty("value").EnumerateArray()
                .Select(ToNode).OfType<RemoteNode>().Where(n => n.Kind == ItemKind.Folder));
            url = page.TryGetProperty("@odata.nextLink", out var next) ? next.GetString() : null;
        }

        return result;
    }

    public async Task<RemoteNode> EnsureFolderAsync(string parentId, string name, CancellationToken cancellationToken) =>
        (await ListFoldersAsync(parentId, cancellationToken))
            .FirstOrDefault(f => string.Equals(f.Name, name, StringComparison.OrdinalIgnoreCase))
        ?? await CreateFolderAsync(parentId, name, cancellationToken);

    public async Task<RemoteNode> CreateFolderAsync(string parentId, string name, CancellationToken cancellationToken)
    {
        var body = new JsonObject { ["name"] = name, ["folder"] = new JsonObject(), [Conflict] = "fail" };
        using var response = await SendAsync(
            () => Request(HttpMethod.Post, $"{Api}/items/{Escape(parentId)}/children", Json(body)), cancellationToken);
        return Node(await ReadAsync(response, cancellationToken));
    }

    public async Task CancelUploadAsync(string url, CancellationToken cancellationToken)
    {
        try
        {
            using var response = await http.DeleteAsync(new Uri(url), cancellationToken);
            if (!response.IsSuccessStatusCode && response.StatusCode is not (HttpStatusCode.NotFound or HttpStatusCode.Gone))
            {
                throw Rejected(response);
            }
        }
        catch (Exception error) when (IsNetwork(error, cancellationToken))
        {
            throw new CloudException("No se pudo cancelar una subida anterior.", error);
        }
    }

    public async Task<RemoteNode> UploadAsync(
        string parentId, string name, Stream content, string? replaceETag, UploadTransfer? transfer, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(content);

        var target = $"{Api}/items/{Escape(parentId)}:/{Escape(name)}:";
        var behavior = replaceETag is null ? "fail" : "replace";
        JsonElement result;

        if (content.Length == 0)
        {
            // Las sesiones de subida no admiten archivos vacíos.
            using var response = await SendAsync(
                () => Request(HttpMethod.Put, $"{target}/content?{Conflict}={behavior}", new ByteArrayContent([]), replaceETag),
                cancellationToken);
            result = await ReadAsync(response, cancellationToken);
        }
        else
        {
            var url = transfer?.ResumeUrl;
            var offset = url is null ? null : await ReceivedAsync(url, cancellationToken);
            if (offset > 0)
            {
                transfer?.Sent?.Invoke(offset.Value);
            }

            if (url is null || offset is null)
            {
                var body = new JsonObject { ["item"] = new JsonObject { [Conflict] = behavior } };
                using var response = await SendAsync(
                    () => Request(HttpMethod.Post, $"{target}/createUploadSession", Json(body), replaceETag), cancellationToken);
                url = (await ReadAsync(response, cancellationToken)).GetProperty("uploadUrl").GetString()!;
                offset = 0;

                // Lo que cabe en un fragmento se vuelve a enviar entero: no hay nada que reanudar.
                if (content.Length > FragmentSize)
                {
                    transfer?.SessionChanged(url);
                }
            }

            result = await UploadFragmentsAsync(url, content, offset.Value, transfer, cancellationToken);
        }

        var node = Node(result);

        // La respuesta a veces llega sin el hash; se pide de nuevo para poder comprobarlo.
        return node.Content is null ? await GetAsync(node.Id, cancellationToken) : node;
    }

    public async Task DownloadAsync(string id, Stream destination, CancellationToken cancellationToken)
    {
        using var redirect = await SendAsync(
            () => Request(HttpMethod.Get, $"{Api}/items/{Escape(id)}/content"), cancellationToken);
        var location = redirect.Headers.Location
            ?? throw new CloudException($"No se pudo descargar ({(int)redirect.StatusCode}).");

        try
        {
            var from = destination.CanSeek ? destination.Position : 0;
            using var request = new HttpRequestMessage(HttpMethod.Get, location);
            if (from > 0)
            {
                request.Headers.Range = new RangeHeaderValue(from, null);
            }

            using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
            if (!response.IsSuccessStatusCode)
            {
                throw new CloudException($"La descarga falló ({(int)response.StatusCode}).");
            }

            // Si no llega justo el tramo pedido, se empieza de cero.
            if (from > 0 && (response.StatusCode != HttpStatusCode.PartialContent || response.Content.Headers.ContentRange?.From != from))
            {
                if (response.StatusCode == HttpStatusCode.PartialContent)
                {
                    throw new CloudException("La descarga llegó por un tramo distinto del pedido.");
                }

                destination.SetLength(0);
                destination.Position = 0;
            }

            await response.Content.CopyToAsync(destination, cancellationToken);
        }
        catch (Exception error) when (IsNetwork(error, cancellationToken))
        {
            throw new CloudException("Se cortó la descarga.", error);
        }
    }

    public async Task<RemoteNode> MoveAsync(
        string id, string newParentId, string newName, string? eTag, CancellationToken cancellationToken)
    {
        var body = new JsonObject
        {
            ["name"] = newName,
            ["parentReference"] = new JsonObject { ["id"] = newParentId },
        };
        using var response = await SendAsync(
            () => Request(HttpMethod.Patch, $"{Api}/items/{Escape(id)}?{Conflict}=fail", Json(body), eTag), cancellationToken);
        return Node(await ReadAsync(response, cancellationToken));
    }

    public async Task<bool> HasChildrenAsync(string folderId, CancellationToken cancellationToken)
    {
        using var response = await SendAsync(
            () => Request(HttpMethod.Get, $"{Api}/items/{Escape(folderId)}/children?$top=1&$select=id"), cancellationToken);
        var page = await ReadAsync(response, cancellationToken);
        return page.GetProperty("value").GetArrayLength() > 0;
    }

    public async Task RestoreAsync(string id, CancellationToken cancellationToken)
    {
        for (var attempt = 1; ; attempt++)
        {
            using var response = await SendAsync(
                () => Request(HttpMethod.Post, $"{Api}/items/{Escape(id)}/restore", Json(new JsonObject())), cancellationToken);
            if (response.IsSuccessStatusCode)
            {
                return;
            }

            var body = await response.Content.ReadAsStringAsync(cancellationToken);
            var code = ErrorCode(body);

            // Restaurar algo que ya está fuera de la papelera da este choque: está donde debe.
            if (code == "nameAlreadyExists" && await IsLiveAsync(id, cancellationToken))
            {
                return;
            }

            // Varias restauraciones seguidas en la misma carpeta pueden chocar: se reintenta.
            if (attempt < 4
                && response.StatusCode is HttpStatusCode.Conflict or HttpStatusCode.Locked or HttpStatusCode.InternalServerError)
            {
                await Task.Delay(Backoff(attempt), cancellationToken);
                continue;
            }

            throw new CloudException(response.StatusCode switch
            {
                HttpStatusCode.NotFound => "Ya no se puede recuperar.",
                HttpStatusCode.BadRequest when IsUnsupported(body) => UnsupportedText,
                HttpStatusCode.InsufficientStorage => "No hay espacio en la cuenta.",
                _ => $"No se pudo restaurar ({(int)response.StatusCode} {code}).",
            })
            {
                Missing = response.StatusCode == HttpStatusCode.NotFound,
                Unsupported = response.StatusCode == HttpStatusCode.BadRequest && IsUnsupported(body),
            };
        }
    }

    public async Task<RemoteNode?> FindChildAsync(string parentId, string name, CancellationToken cancellationToken)
    {
        using var response = await SendAsync(
            () => Request(HttpMethod.Get, $"{Api}/items/{Escape(parentId)}:/{Uri.EscapeDataString(name)}"), cancellationToken);
        return response.StatusCode == HttpStatusCode.NotFound ? null : Node(await ReadAsync(response, cancellationToken));
    }

    public async Task<RemoteNode?> GetNodeAsync(string id, CancellationToken cancellationToken)
    {
        using var response = await SendAsync(() => Request(HttpMethod.Get, $"{Api}/items/{Escape(id)}"), cancellationToken);
        return response.StatusCode == HttpStatusCode.NotFound ? null : Node(await ReadAsync(response, cancellationToken));
    }

    public async Task<bool> IsLiveAsync(string id, CancellationToken cancellationToken)
    {
        using var response = await SendAsync(
            () => Request(HttpMethod.Get, $"{Api}/items/{Escape(id)}?$select=id"), cancellationToken);
        return response.StatusCode == HttpStatusCode.NotFound ? false
            : response.IsSuccessStatusCode ? true
            : throw Rejected(response);
    }

    public async Task DestroyAsync(string id, CancellationToken cancellationToken)
    {
        using var drive = await SendAsync(() => Request(HttpMethod.Get, $"{Api}?$select=id"), cancellationToken);
        var driveId = (await ReadAsync(drive, cancellationToken)).GetProperty("id").GetString()!;
        using var response = await SendAsync(
            () => Request(HttpMethod.Post,
                $"https://graph.microsoft.com/v1.0/drives/{Escape(driveId)}/items/{Escape(id)}/permanentDelete"),
            cancellationToken);
        if (response.StatusCode != HttpStatusCode.NoContent)
        {
            var body = await response.Content.ReadAsStringAsync(cancellationToken);
            var unsupported = response.StatusCode == HttpStatusCode.BadRequest && IsUnsupported(body);
            throw new CloudException(response.StatusCode == HttpStatusCode.InsufficientStorage
                ? "No hay espacio en la cuenta."
                : unsupported ? UnsupportedText : $"No se pudo borrar para siempre ({(int)response.StatusCode} {ErrorCode(body)}).")
            {
                Unsupported = unsupported,
            };
        }
    }

    private const string UnsupportedText =
        "Esta cuenta no permite borrar para siempre. Lo que borres desaparecerá solo al cumplirse los 30 días.";

    /// <summary>OneDrive responde 400 «API not found» cuando la cuenta no ofrece la operación.</summary>
    private static bool IsUnsupported(string body)
    {
        try
        {
            using var json = JsonDocument.Parse(body);
            return json.RootElement.GetProperty("error").GetProperty("message").GetString()
                ?.Contains("API not found", StringComparison.OrdinalIgnoreCase) == true;
        }
        catch (Exception error) when (error is JsonException or KeyNotFoundException or InvalidOperationException)
        {
            return false;
        }
    }

    private static string ErrorCode(string body)
    {
        try
        {
            using var json = JsonDocument.Parse(body);
            return json.RootElement.GetProperty("error").GetProperty("code").GetString() ?? "";
        }
        catch (Exception error) when (error is JsonException or KeyNotFoundException or InvalidOperationException)
        {
            return "";
        }
    }

    public async Task RecycleAsync(string id, string? eTag, CancellationToken cancellationToken)
    {
        using var response = await SendAsync(
            () => Request(HttpMethod.Delete, $"{Api}/items/{Escape(id)}", null, eTag), cancellationToken);
        if (response.StatusCode != HttpStatusCode.NoContent)
        {
            throw Rejected(response);
        }
    }

    private static HttpRequestMessage Request(HttpMethod method, string url, HttpContent? content = null, string? eTag = null)
    {
        // Las direcciones de los cursores vienen de la base de datos: el token no sale de Graph.
        if (!url.StartsWith(Host, StringComparison.Ordinal))
        {
            throw new CloudException("Dirección ajena a Microsoft Graph.");
        }

        var request = new HttpRequestMessage(method, url) { Content = content };
        if (eTag is not null)
        {
            request.Headers.TryAddWithoutValidation("If-Match", eTag);
        }

        return request;
    }

    private static bool IsTransient(HttpStatusCode status) =>
        status == HttpStatusCode.TooManyRequests || ((int)status >= 500 && status != HttpStatusCode.InsufficientStorage);

    private static bool IsNetwork(Exception error, CancellationToken cancellationToken) =>
        error is HttpRequestException or IOException
        || (error is OperationCanceledException && !cancellationToken.IsCancellationRequested); // Tiempo agotado.

    private static TimeSpan Backoff(int attempt) => TimeSpan.FromSeconds(Math.Pow(2, attempt - 1));

    private static CloudException Rejected(HttpResponseMessage response) =>
        new(response.StatusCode == HttpStatusCode.InsufficientStorage
            ? "No hay espacio en la cuenta."
            : $"OneDrive rechazó la operación ({(int)response.StatusCode}).");

    private static async Task<JsonElement> ReadAsync(HttpResponseMessage response, CancellationToken cancellationToken)
    {
        if (!response.IsSuccessStatusCode)
        {
            throw Rejected(response);
        }

        try
        {
            using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync(cancellationToken));
            return document.RootElement.Clone();
        }
        catch (JsonException error)
        {
            throw new CloudException("Respuesta ilegible de OneDrive.", error);
        }
    }

    private static long NextOffset(JsonElement session) => long.Parse(
        session.GetProperty("nextExpectedRanges")[0].GetString()!.Split('-')[0], CultureInfo.InvariantCulture);

    private static RemoteNode Folder(JsonElement item, string name) =>
        Node(item) is { Kind: ItemKind.Folder } folder
            ? folder
            : throw new CloudException($"En OneDrive hay un archivo llamado «{name}» donde debe ir la carpeta.");

    private static RemoteNode Node(JsonElement item) =>
        ToNode(item) ?? throw new CloudException("OneDrive devolvió un elemento inesperado.");

    /// <summary>Null para lo que no es archivo ni carpeta (blocs de notas, accesos directos).</summary>
    private static RemoteNode? ToNode(JsonElement item)
    {
        var folder = item.TryGetProperty("folder", out _);
        var isFile = item.TryGetProperty("file", out var file);
        if (!folder && !isFile)
        {
            return null;
        }

        FileContent? content = null;
        if (isFile)
        {
            var size = item.TryGetProperty("size", out var value) ? value.GetInt64() : 0;
            if (file.TryGetProperty("hashes", out var hashes) && hashes.TryGetProperty("quickXorHash", out var hash))
            {
                content = new FileContent(size, hash.GetString()!);
            }
            else if (size == 0)
            {
                content = new FileContent(0, EmptyHash);
            }
        }

        var parent = item.TryGetProperty("parentReference", out var reference) && reference.TryGetProperty("id", out var id)
            ? id.GetString()!
            : "";
        return new RemoteNode(
            item.GetProperty("id").GetString()!,
            parent,
            item.GetProperty("name").GetString()!,
            folder ? ItemKind.Folder : ItemKind.File,
            content,
            item.TryGetProperty("eTag", out var eTag) ? eTag.GetString() : null,
            item.TryGetProperty("lastModifiedDateTime", out var modified) && modified.TryGetDateTimeOffset(out var when) ? when : null);
    }

    private static string ComputeEmptyHash()
    {
        using var hash = new QuickXorHash();
        return Convert.ToBase64String(hash.ComputeHash(Array.Empty<byte>()));
    }

    private static StringContent Json(JsonObject body) => new(body.ToJsonString(), Encoding.UTF8, "application/json");

    private static string Escape(string value) => Uri.EscapeDataString(value);

    private async Task<RemoteNode> GetAsync(string id, CancellationToken cancellationToken)
    {
        using var response = await SendAsync(() => Request(HttpMethod.Get, $"{Api}/items/{Escape(id)}"), cancellationToken);
        return Node(await ReadAsync(response, cancellationToken));
    }

    /// <summary>Cuánto tiene la nube de una subida anterior; null si esa sesión ya no sirve.</summary>
    private async Task<long?> ReceivedAsync(string url, CancellationToken cancellationToken)
    {
        try
        {
            using var response = await http.GetAsync(new Uri(url), cancellationToken);
            if (IsTransient(response.StatusCode))
            {
                throw Rejected(response); // La sesión se conserva para otro intento.
            }

            if (!response.IsSuccessStatusCode)
            {
                return null;
            }

            var session = await ReadAsync(response, cancellationToken);
            return session.TryGetProperty("nextExpectedRanges", out var ranges) && ranges.GetArrayLength() > 0
                ? NextOffset(session)
                : null;
        }
        catch (Exception error) when (IsNetwork(error, cancellationToken))
        {
            throw new CloudException("No se pudo consultar la subida anterior.", error);
        }
    }

    private async Task<JsonElement> UploadFragmentsAsync(
        string url, Stream content, long offset, UploadTransfer? transfer, CancellationToken cancellationToken)
    {
        var buffer = new byte[(int)Math.Min(FragmentSize, content.Length)];
        var failures = 0;
        while (true)
        {
            content.Position = offset;
            var length = await content.ReadAtLeastAsync(buffer, buffer.Length, throwOnEndOfStream: false, cancellationToken);
            if (length == 0)
            {
                throw new CloudException("La nube no confirmó la subida.");
            }

            try
            {
                using var fragment = new ByteArrayContent(buffer, 0, length);
                fragment.Headers.ContentRange = new ContentRangeHeaderValue(offset, offset + length - 1, content.Length);
                using var response = await http.PutAsync(new Uri(url), fragment, cancellationToken);
                if (response.StatusCode is HttpStatusCode.OK or HttpStatusCode.Created)
                {
                    return await ReadAsync(response, cancellationToken);
                }

                if (response.StatusCode == HttpStatusCode.Accepted)
                {
                    offset = NextOffset(await ReadAsync(response, cancellationToken));
                    failures = 0;
                    transfer?.Sent?.Invoke(offset);
                    continue;
                }

                if (!IsTransient(response.StatusCode) && response.StatusCode != HttpStatusCode.RequestedRangeNotSatisfiable)
                {
                    transfer?.SessionChanged(null);
                    throw Rejected(response);
                }
            }
            catch (Exception error) when (IsNetwork(error, cancellationToken))
            {
                // Puede haber llegado una parte: se pregunta abajo.
            }

            if (++failures >= Attempts)
            {
                throw new CloudException("La subida falló repetidamente.");
            }

            // Se pregunta cuánto llegó y se continúa desde ahí.
            await _delay(Backoff(failures), cancellationToken);
            try
            {
                using var status = await http.GetAsync(new Uri(url), cancellationToken);
                offset = NextOffset(await ReadAsync(status, cancellationToken));
            }
            catch (Exception error) when (IsNetwork(error, cancellationToken))
            {
                // Se reintenta desde el mismo punto.
            }
        }
    }

    private async Task<HttpResponseMessage> SendAsync(Func<HttpRequestMessage> create, CancellationToken cancellationToken)
    {
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                using var request = create();
                request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", await getToken(cancellationToken));
                var response = await http.SendAsync(request, cancellationToken);
                if (!IsTransient(response.StatusCode) || attempt == Attempts)
                {
                    return response;
                }

                var wait = response.Headers.RetryAfter?.Delta ?? Backoff(attempt);
                response.Dispose();
                await _delay(wait, cancellationToken);
            }
            catch (Exception error) when (IsNetwork(error, cancellationToken))
            {
                if (attempt == Attempts)
                {
                    throw new CloudException("No hay conexión con OneDrive.", error);
                }

                await _delay(Backoff(attempt), cancellationToken);
            }
        }
    }
}
