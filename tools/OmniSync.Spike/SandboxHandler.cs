namespace OmniSync.Spike;

/// <summary>
/// Cierra el paso a cualquier petición fuera de la carpeta OmniSync, antes de que salga del equipo.
/// Las escrituras, además, solo se admiten dentro de OmniSync/pruebas.
/// </summary>
internal sealed class SandboxHandler(HttpMessageHandler inner) : DelegatingHandler(inner)
{
    public const string Root = "OmniSync";
    public const string Tests = Root + "/pruebas";

    private const string Api = "https://graph.microsoft.com/v1.0/me";

    /// <summary>Identificadores que este programa vio dentro de la carpeta de pruebas.</summary>
    public HashSet<string> OwnedIds { get; } = new(StringComparer.Ordinal);

    public static bool IsAllowed(HttpMethod method, Uri uri, string? body, IReadOnlySet<string> ownedIds)
    {
        var url = uri.AbsoluteUri;
        if (uri.AbsolutePath.Contains("..", StringComparison.Ordinal) || !url.StartsWith(Api, StringComparison.Ordinal))
        {
            return false;
        }

        var path = Uri.UnescapeDataString(uri.AbsolutePath)["/v1.0/me".Length..];
        var read = method == HttpMethod.Get;

        if (read && path.Length == 0)
        {
            return true; // Perfil: solo para mostrar con qué cuenta se entró.
        }

        // Único caso en la raíz del disco: crear la carpeta OmniSync si no existe, sin reemplazar nada.
        if (method == HttpMethod.Post && path == "/drive/root/children")
        {
            return body == FolderBody(Root);
        }

        // La carpeta pruebas se crea dentro de OmniSync.
        if (method == HttpMethod.Post && path == $"/drive/root:/{Root}:/children")
        {
            return body == FolderBody("pruebas");
        }

        if (path == $"/drive/root:/{Tests}" || path.StartsWith($"/drive/root:/{Tests}/", StringComparison.Ordinal))
        {
            return read || method == HttpMethod.Put;
        }

        if (read && path == $"/drive/root:/{Root}")
        {
            return true;
        }

        var parts = path.Split('/');
        return parts.Length >= 4 && parts[1] == "drive" && parts[2] == "items" && ownedIds.Contains(parts[3])
            && (read || (method == HttpMethod.Delete && parts.Length == 4));
    }

    public static string FolderBody(string name) =>
        $$"""{"name":"{{name}}","folder":{},"@microsoft.graph.conflictBehavior":"fail"}""";

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var body = request.Method == HttpMethod.Post && request.Content is not null
            ? await request.Content.ReadAsStringAsync(cancellationToken)
            : null;

        if (!IsAllowed(request.Method, request.RequestUri!, body, OwnedIds))
        {
            throw new InvalidOperationException($"Petición bloqueada fuera de {Root}: {request.Method} {request.RequestUri!.AbsolutePath}");
        }

        return await base.SendAsync(request, cancellationToken);
    }
}
