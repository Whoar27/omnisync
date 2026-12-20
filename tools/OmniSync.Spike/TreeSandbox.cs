using System.Text.Json;
using System.Text.RegularExpressions;

namespace OmniSync.Spike;

/// <summary>
/// Para sincronizar de verdad: solo deja actuar sobre una carpeta de pruebas y lo que nazca dentro.
/// Aprende los identificadores de las respuestas cuyo padre ya era conocido.
/// </summary>
internal sealed partial class TreeSandbox(HttpMessageHandler inner, string testsFolderId) : DelegatingHandler(inner)
{
    private const string Items = "/v1.0/me/drive/items/";

    private readonly HashSet<string> _owned = new(StringComparer.Ordinal) { testsFolderId };
    private readonly HashSet<string> _issued = new(StringComparer.Ordinal); // Direcciones que dio Graph.

    [GeneratedRegex("^(?<id>[^/:]+)((?<action>/(content|children|delta|restore|permanentDelete))|(?<named>:/[^/:]+:/(content|createUploadSession))|(?<child>:/[^/:]+))?$")]
    private static partial Regex ItemPath();

    [GeneratedRegex("^/v1\\.0/drives/[^/:]+/items/(?<rest>[^/:]+/permanentDelete)$")]
    private static partial Regex DrivePath();

    public bool IsAllowed(HttpMethod method, Uri uri, bool withToken, string? body)
    {
        // Sin token solo se usan las direcciones temporales que entregó Graph.
        if (!withToken)
        {
            return (method == HttpMethod.Get || method == HttpMethod.Put) && _issued.Contains(uri.AbsoluteUri);
        }

        if (uri.Scheme != Uri.UriSchemeHttps || uri.Host != "graph.microsoft.com")
        {
            return false;
        }

        if (method == HttpMethod.Get && _issued.Contains(uri.AbsoluteUri))
        {
            return true;
        }

        var path = Uri.UnescapeDataString(uri.AbsolutePath);
        if (method == HttpMethod.Get && path == "/v1.0/me/drive")
        {
            return true; // Identificador de la unidad.
        }

        // El borrado definitivo va por /drives/{id}; vale lo mismo que /me/drive.
        var byDrive = DrivePath().Match(path);
        if (byDrive.Success)
        {
            path = Items + byDrive.Groups["rest"].Value;
        }

        if (!path.StartsWith(Items, StringComparison.Ordinal) || path.Contains("..", StringComparison.Ordinal))
        {
            return false;
        }

        var match = ItemPath().Match(path[Items.Length..]);
        var id = match.Groups["id"].Value;
        if (!match.Success || !_owned.Contains(id))
        {
            return false;
        }

        var (action, named) = (match.Groups["action"].Value, match.Groups["named"].Value);
        if (method == HttpMethod.Get)
        {
            if (match.Groups["child"].Success)
            {
                return true; // Un hijo por nombre, solo para leerlo.
            }

            // Solo lectura: el elemento, o un hijo suyo por nombre.
            return named.Length == 0;
        }

        if (match.Groups["child"].Success)
        {
            return false; // Por nombre solo se lee.
        }

        if (method == HttpMethod.Post)
        {
            return action is "/children" or "/restore" or "/permanentDelete" || named.EndsWith(":/createUploadSession", StringComparison.Ordinal);
        }

        if (method == HttpMethod.Put)
        {
            return named.EndsWith(":/content", StringComparison.Ordinal);
        }

        // La carpeta de pruebas no se mueve ni se borra.
        if (action.Length > 0 || named.Length > 0 || match.Groups["child"].Success || id == testsFolderId)
        {
            return false;
        }

        return method == HttpMethod.Delete || (method == HttpMethod.Patch && MovesInside(body));
    }

    private bool MovesInside(string? body)
    {
        if (body is null)
        {
            return false;
        }

        using var document = JsonDocument.Parse(body);
        return document.RootElement.TryGetProperty("parentReference", out var parent)
            && parent.TryGetProperty("id", out var id)
            && _owned.Contains(id.GetString()!);
    }

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var body = request.Method == HttpMethod.Patch && request.Content is not null
            ? await request.Content.ReadAsStringAsync(cancellationToken)
            : null;

        if (!IsAllowed(request.Method, request.RequestUri!, request.Headers.Authorization is not null, body))
        {
            throw new InvalidOperationException($"Petición bloqueada: {request.Method} {request.RequestUri!.AbsolutePath}");
        }

        var response = await base.SendAsync(request, cancellationToken);
        if (response.Headers.Location is { } location)
        {
            _issued.Add(location.AbsoluteUri);
        }

        if (response.Content.Headers.ContentType?.MediaType == "application/json")
        {
            await response.Content.LoadIntoBufferAsync(cancellationToken);
            Learn(await response.Content.ReadAsStringAsync(cancellationToken));
        }

        return response;
    }

    private void Learn(string json)
    {
        using var document = JsonDocument.Parse(json);
        var root = document.RootElement;
        if (root.ValueKind != JsonValueKind.Object)
        {
            return;
        }

        foreach (var name in (string[])["@odata.nextLink", "@odata.deltaLink", "uploadUrl"])
        {
            if (root.TryGetProperty(name, out var link))
            {
                _issued.Add(new Uri(link.GetString()!).AbsoluteUri);
            }
        }

        var found = root.TryGetProperty("value", out var value) ? value.EnumerateArray().ToList() : [root];
        var learned = true;
        while (learned)
        {
            learned = false;
            foreach (var item in found)
            {
                if (item.TryGetProperty("id", out var id)
                    && item.TryGetProperty("parentReference", out var parent)
                    && parent.TryGetProperty("id", out var parentId)
                    && _owned.Contains(parentId.GetString()!))
                {
                    learned |= _owned.Add(id.GetString()!);
                }
            }
        }
    }
}
