using System.Net;
using System.Text;
using OmniSync.Infrastructure.Execution;
using OmniSync.Infrastructure.Graph;

namespace OmniSync.Infrastructure.Tests;

public sealed class GraphDriveTests
{
    private const string Api = "https://graph.microsoft.com/v1.0/me/drive";

    private sealed record Sent(HttpMethod Method, string Url, bool WithToken, string? IfMatch, string? Range, long Length);

    private sealed class Handler(Func<Sent, HttpResponseMessage> answer) : HttpMessageHandler
    {
        public List<Sent> Requests { get; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var body = request.Content is null ? [] : await request.Content.ReadAsByteArrayAsync(cancellationToken);
            var sent = new Sent(
                request.Method,
                request.RequestUri!.AbsoluteUri,
                request.Headers.Authorization is not null,
                request.Headers.TryGetValues("If-Match", out var values) ? values.Single() : null,
                request.Content?.Headers.ContentRange?.ToString(),
                body.Length);
            Requests.Add(sent);
            return answer(sent);
        }
    }

    private readonly List<TimeSpan> _waits = [];

    private (GraphDrive Drive, Handler Handler) Create(Func<Sent, HttpResponseMessage> answer)
    {
        var handler = new Handler(answer);
        var drive = new GraphDrive(new HttpClient(handler), _ => Task.FromResult("token"), (wait, _) =>
        {
            _waits.Add(wait);
            return Task.CompletedTask;
        });
        return (drive, handler);
    }

    private static HttpResponseMessage Json(string json, HttpStatusCode status = HttpStatusCode.OK) =>
        new(status) { Content = new StringContent(json, Encoding.UTF8, "application/json") };

    private static string FileJson(string id, string name, int size = 3) =>
        $$$$"""{"id":"{{{{id}}}}","name":"{{{{name}}}}","size":{{{{size}}}},"eTag":"v1","parentReference":{"id":"raiz"},"file":{"hashes":{"quickXorHash":"h"}}}""";

    [Fact]
    public async Task Changes_follow_every_page_and_keep_the_last_state_of_each_item()
    {
        var (drive, handler) = Create(r => r.Url.EndsWith("/delta", StringComparison.Ordinal)
            ? Json($$"""{"value":[{{FileJson("1", "a")}},{{FileJson("2", "b")}}],"@odata.nextLink":"{{Api}}/pagina2"}""")
            : Json($$$"""{"value":[{"id":"2","deleted":{}},{{{FileJson("1", "c")}}}],"@odata.deltaLink":"{{{Api}}}/cursor"}"""));

        var changes = await drive.GetChangesAsync("raiz", null, default);

        Assert.Equal("c", Assert.Single(changes.Changed).Name);
        Assert.Equal(["2"], changes.RemovedIds);
        Assert.Equal(Api + "/cursor", changes.Cursor);
        Assert.False(changes.Reset);
        Assert.Equal(2, handler.Requests.Count);
    }

    [Fact]
    public async Task An_expired_cursor_lists_everything_again_and_says_so()
    {
        var (drive, _) = Create(r => r.Url.EndsWith("viejo", StringComparison.Ordinal)
            ? new HttpResponseMessage(HttpStatusCode.Gone)
            : Json($$"""{"value":[],"@odata.deltaLink":"{{Api}}/nuevo"}"""));

        Assert.True((await drive.GetChangesAsync("raiz", Api + "/viejo", default)).Reset);
    }

    [Fact]
    public async Task The_token_never_leaves_graph()
    {
        var (drive, handler) = Create(_ => new HttpResponseMessage(HttpStatusCode.OK));

        await Assert.ThrowsAsync<CloudException>(() => drive.GetChangesAsync("raiz", "https://example.com/robo", default));

        Assert.Empty(handler.Requests);
    }

    [Fact]
    public async Task It_waits_what_the_service_asks_before_retrying()
    {
        var calls = 0;
        var (drive, _) = Create(_ =>
        {
            if (++calls > 1)
            {
                return Json("""{"value":[]}""");
            }

            var busy = new HttpResponseMessage(HttpStatusCode.TooManyRequests);
            busy.Headers.RetryAfter = new(TimeSpan.FromSeconds(7));
            return busy;
        });

        Assert.False(await drive.HasChildrenAsync("1", default));
        Assert.Equal([TimeSpan.FromSeconds(7)], _waits);
    }

    [Fact]
    public async Task A_changed_version_is_reported_and_not_retried()
    {
        var (drive, handler) = Create(_ => new HttpResponseMessage(HttpStatusCode.PreconditionFailed));

        await Assert.ThrowsAsync<CloudException>(() => drive.RecycleAsync("1", "v1", default));

        Assert.Equal("v1", Assert.Single(handler.Requests).IfMatch);
    }

    [Fact]
    public async Task Large_files_go_in_fragments_and_resume_after_a_failure()
    {
        var size = GraphDrive.FragmentSize + 100;
        var fragments = 0;
        var (drive, handler) = Create(r =>
        {
            if (r.Url.Contains("createUploadSession", StringComparison.Ordinal))
            {
                return Json("""{"uploadUrl":"https://subidas.example/s"}""");
            }

            if (r.Method == HttpMethod.Get)
            {
                return Json($$"""{"nextExpectedRanges":["{{GraphDrive.FragmentSize}}-"]}""");
            }

            return ++fragments switch
            {
                1 => Json($$"""{"nextExpectedRanges":["{{GraphDrive.FragmentSize}}-{{size - 1}}"]}""", HttpStatusCode.Accepted),
                2 => new HttpResponseMessage(HttpStatusCode.BadGateway),
                _ => Json(FileJson("1", "grande.bin", size), HttpStatusCode.Created),
            };
        });

        var node = await drive.UploadAsync("raiz", "año #1.bin", new MemoryStream(new byte[size]), "v1", null, default);

        Assert.Equal(size, node.Content!.Value.Size);
        Assert.Equal($"{Api}/items/raiz:/a%C3%B1o%20%231.bin:/createUploadSession", handler.Requests[0].Url);
        Assert.Equal("v1", handler.Requests[0].IfMatch);
        Assert.Equal([true, false, false, false, false], handler.Requests.Select(r => r.WithToken));
        Assert.Equal($"bytes {GraphDrive.FragmentSize}-{size - 1}/{size}", handler.Requests[^1].Range);
        Assert.Equal(100, handler.Requests[^1].Length);
    }

    [Fact]
    public async Task The_download_address_is_used_without_the_token()
    {
        var (drive, handler) = Create(r =>
        {
            if (!r.Url.StartsWith(Api, StringComparison.Ordinal))
            {
                return Json("datos");
            }

            var redirect = new HttpResponseMessage(HttpStatusCode.Redirect);
            redirect.Headers.Location = new Uri("https://descargas.example/x");
            return redirect;
        });
        using var destination = new MemoryStream();

        await drive.DownloadAsync("1", destination, default);

        Assert.Equal("datos", Encoding.UTF8.GetString(destination.ToArray()));
        Assert.False(handler.Requests[^1].WithToken);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_previous_upload_session_is_continued_only_while_it_lives(bool alive)
    {
        const int size = GraphDrive.FragmentSize + 100;
        var sessions = new List<string?>();
        var (drive, handler) = Create(r =>
        {
            if (r.Url.Contains("createUploadSession", StringComparison.Ordinal))
            {
                return Json("""{"uploadUrl":"https://subidas.example/nueva"}""");
            }

            if (r.Method == HttpMethod.Get)
            {
                return alive
                    ? Json($$"""{"nextExpectedRanges":["{{GraphDrive.FragmentSize}}-"]}""")
                    : new HttpResponseMessage(HttpStatusCode.NotFound);
            }

            return r.Range!.EndsWith($"{size - 1}/{size}", StringComparison.Ordinal)
                ? Json(FileJson("1", "grande.bin", size), HttpStatusCode.Created)
                : Json($$"""{"nextExpectedRanges":["{{GraphDrive.FragmentSize}}-"]}""", HttpStatusCode.Accepted);
        });

        await drive.UploadAsync(
            "raiz", "grande.bin", new MemoryStream(new byte[size]), null,
            new UploadTransfer("https://subidas.example/anterior", sessions.Add), default);

        Assert.Equal(alive ? 0 : 1, handler.Requests.Count(r => r.Url.Contains("createUploadSession", StringComparison.Ordinal)));
        Assert.Equal(alive ? 1 : 2, handler.Requests.Count(r => r.Method == HttpMethod.Put));
        Assert.Equal(alive ? [] : ["https://subidas.example/nueva"], sessions);
    }

    [Theory]
    [InlineData(true, "abcdef")]
    [InlineData(false, "abcdef")]
    public async Task A_download_asks_only_for_the_rest_and_starts_over_if_it_gets_everything(bool partial, string expected)
    {
        var (drive, handler) = Create(r =>
        {
            if (r.Url.StartsWith(Api, StringComparison.Ordinal))
            {
                var redirect = new HttpResponseMessage(HttpStatusCode.Redirect);
                redirect.Headers.Location = new Uri("https://descargas.example/x");
                return redirect;
            }

            var response = new HttpResponseMessage(partial ? HttpStatusCode.PartialContent : HttpStatusCode.OK)
            {
                Content = new StringContent(partial ? "def" : "abcdef"),
            };
            if (partial)
            {
                response.Content.Headers.ContentRange = new System.Net.Http.Headers.ContentRangeHeaderValue(3, 5, 6);
            }

            return response;
        });
        using var destination = new MemoryStream();
        destination.Write("abc"u8);

        await drive.DownloadAsync("1", destination, default);

        Assert.Equal(expected, Encoding.UTF8.GetString(destination.ToArray()));
        Assert.Equal(2, handler.Requests.Count);
    }

    [Theory]
    [InlineData(HttpStatusCode.NoContent)]
    [InlineData(HttpStatusCode.NotFound)]
    public async Task An_abandoned_upload_is_cancelled_without_the_token(HttpStatusCode answer)
    {
        var (drive, handler) = Create(_ => new HttpResponseMessage(answer));

        await drive.CancelUploadAsync("https://subidas.example/s", default);

        var sent = Assert.Single(handler.Requests);
        Assert.Equal((HttpMethod.Delete, false), (sent.Method, sent.WithToken));
    }
}
