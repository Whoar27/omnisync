using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using Microsoft.Identity.Client;
using Microsoft.Identity.Client.Extensions.Msal;
using OmniSync.Core.Sync;
using OmniSync.Spike;

const string Api = "https://graph.microsoft.com/v1.0/me";

if (args is ["--probar-proteccion"])
{
    return SandboxCheck.Run();
}

var probing = args is ["--papelera", _];
var syncing = probing || args is ["--sincronizar", _];
if (syncing)
{
    args = [args[1]];
}

if (args.Length != 1 || !File.Exists(args[0]))
{
    Console.WriteLine("Uso: OmniSync.Spike [--sincronizar] <archivo .env> | --probar-proteccion");
    return 2;
}

var settings = File.ReadAllLines(args[0])
    .Where(line => !line.TrimStart().StartsWith('#'))
    .Select(line => line.Split('=', 2))
    .Where(parts => parts.Length == 2)
    .ToDictionary(parts => parts[0].Trim(), parts => parts[1].Trim().Trim('"'));

var app = PublicClientApplicationBuilder
    .Create(settings["OMNISYNC_CLIENT_ID"])
    .WithAuthority("https://login.microsoftonline.com/consumers")
    .WithRedirectUri(settings["OMNISYNC_REDIRECT_URI"])
    .Build();

var cacheFolder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "OmniSync", "spike");
var cache = await MsalCacheHelper.CreateAsync(new StorageCreationPropertiesBuilder("tokens.bin", cacheFolder).Build());
cache.RegisterCache(app.UserTokenCache);

string[] scopes = ["User.Read", "Files.ReadWrite"];
AuthenticationResult login;
var account = (await app.GetAccountsAsync()).FirstOrDefault();
try
{
    login = await app.AcquireTokenSilent(scopes, account).ExecuteAsync();
}
catch (MsalUiRequiredException)
{
    Console.WriteLine("Abriendo el navegador para iniciar sesión (5 minutos)...");
    using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(5));
    login = await app.AcquireTokenInteractive(scopes).WithUseEmbeddedWebView(false).ExecuteAsync(timeout.Token);
}

if (syncing)
{
    return await LiveSync.RunAsync(probing: probing, getToken: async token =>
        (await app.AcquireTokenSilent(scopes, login.Account).ExecuteAsync(token)).AccessToken);
}

var sandbox = new SandboxHandler(new HttpClientHandler { AllowAutoRedirect = false });
using var graph = new HttpClient(sandbox);
using var plain = new HttpClient(); // Descargas: la dirección temporal no lleva el token.
var failures = 0;

void Check(string name, bool ok, string detail = "")
{
    Console.WriteLine($"{(ok ? "OK   " : "FALLO")} {name} {detail}");
    failures += ok ? 0 : 1;
}

async Task<(HttpStatusCode Status, JsonElement Json, Uri? Location)> Send(
    HttpMethod method, string url, HttpContent? content = null, string? ifMatch = null)
{
    using var request = new HttpRequestMessage(method, url) { Content = content };
    request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", login.AccessToken);
    if (ifMatch is not null)
    {
        request.Headers.TryAddWithoutValidation("If-Match", ifMatch);
    }

    using var response = await graph.SendAsync(request);
    var text = await response.Content.ReadAsStringAsync();
    var json = text.StartsWith('{') ? JsonDocument.Parse(text).RootElement.Clone() : default;
    return (response.StatusCode, json, response.Headers.Location);
}

async Task<JsonElement> EnsureFolder(string path, string createUrl, string name)
{
    var found = await Send(HttpMethod.Get, $"{Api}/drive/root:/{path}");
    if (found.Status == HttpStatusCode.NotFound)
    {
        var body = new StringContent(SandboxHandler.FolderBody(name), Encoding.UTF8, "application/json");
        found = await Send(HttpMethod.Post, createUrl, body);
    }

    if (!found.Json.TryGetProperty("folder", out _))
    {
        throw new InvalidOperationException($"No se pudo preparar la carpeta {path}: {found.Status}");
    }

    return found.Json;
}

Console.WriteLine($"Sesión iniciada como {login.Account.Username}");

await EnsureFolder(SandboxHandler.Root, $"{Api}/drive/root/children", SandboxHandler.Root);
var tests = await EnsureFolder(SandboxHandler.Tests, $"{Api}/drive/root:/{SandboxHandler.Root}:/children", "pruebas");
var testsId = tests.GetProperty("id").GetString()!;
sandbox.OwnedIds.Add(testsId);
Check("Carpeta OmniSync/pruebas", true);

var original = new byte[300_000];
Random.Shared.NextBytes(original);
using var hasher = new QuickXorHash();
var localHash = Convert.ToBase64String(hasher.ComputeHash(original));
var name = $"prueba-{DateTime.Now:yyyyMMdd-HHmmss}.bin";
var itemUrl = $"{Api}/drive/root:/{SandboxHandler.Tests}/{name}";

var upload = await Send(HttpMethod.Put, $"{itemUrl}:/content?@microsoft.graph.conflictBehavior=fail", new ByteArrayContent(original));
Check("Subir archivo", upload.Status == HttpStatusCode.Created, upload.Status.ToString());
var id = upload.Json.GetProperty("id").GetString()!;
sandbox.OwnedIds.Add(id);

var meta = await Send(HttpMethod.Get, $"{Api}/drive/items/{id}");
var serverHash = meta.Json.GetProperty("file").TryGetProperty("hashes", out var hashes)
    && hashes.TryGetProperty("quickXorHash", out var value) ? value.GetString() : null;
Check("El hash calculado coincide con el de OneDrive", serverHash == localHash, serverHash is null ? "(la nube no lo entregó)" : "");

var content = await Send(HttpMethod.Get, $"{Api}/drive/items/{id}/content");
var downloaded = content.Location is null ? [] : await plain.GetByteArrayAsync(content.Location);
Check("Descarga idéntica", downloaded.AsSpan().SequenceEqual(original), $"{downloaded.Length} bytes");

var stale = await Send(HttpMethod.Delete, $"{Api}/drive/items/{id}", ifMatch: "\"version-antigua\"");
Check("No borra si la versión cambió", stale.Status == HttpStatusCode.PreconditionFailed, stale.Status.ToString());

var delta = await Send(HttpMethod.Get, $"{Api}/drive/items/{testsId}/delta");
var listed = delta.Status == HttpStatusCode.OK
    && delta.Json.GetProperty("value").EnumerateArray().Any(i => i.GetProperty("id").GetString() == id);
Check("Consulta de cambios sobre una subcarpeta", listed, delta.Status.ToString());

var current = await Send(HttpMethod.Get, $"{Api}/drive/items/{id}");
var delete = await Send(HttpMethod.Delete, $"{Api}/drive/items/{id}", ifMatch: current.Json.GetProperty("eTag").GetString());
Check("Enviar a la papelera de OneDrive", delete.Status == HttpStatusCode.NoContent, delete.Status.ToString());

Console.WriteLine(failures == 0 ? "Todo correcto." : $"{failures} comprobaciones fallaron.");
return failures == 0 ? 0 : 1;
