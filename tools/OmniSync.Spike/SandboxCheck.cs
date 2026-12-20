namespace OmniSync.Spike;

/// <summary>Comprueba, sin conexión, que la protección deja pasar solo lo previsto.</summary>
internal static class SandboxCheck
{
    public static int Run()
    {
        const string Api = "https://graph.microsoft.com/v1.0/me";
        var owned = new HashSet<string> { "mio" };
        var failures = 0;

        void Expect(bool allowed, HttpMethod method, string url, string? body = null)
        {
            if (SandboxHandler.IsAllowed(method, new Uri(url), body, owned) != allowed)
            {
                Console.WriteLine($"FALLO {method} {url} (debía {(allowed ? "permitirse" : "bloquearse")})");
                failures++;
            }
        }

        Expect(true, HttpMethod.Put, $"{Api}/drive/root:/OmniSync/pruebas/a.txt:/content");
        Expect(true, HttpMethod.Post, $"{Api}/drive/root/children", SandboxHandler.FolderBody("OmniSync"));
        Expect(true, HttpMethod.Delete, $"{Api}/drive/items/mio");

        Expect(false, HttpMethod.Get, $"{Api}/drive/root/children");
        Expect(false, HttpMethod.Get, $"{Api}/drive/root/delta");
        Expect(false, HttpMethod.Get, $"{Api}/drive/root:/Documentos/a.txt");
        Expect(false, HttpMethod.Put, $"{Api}/drive/root:/a.txt:/content");
        Expect(false, HttpMethod.Put, $"{Api}/drive/root:/OmniSync/otro/a.txt:/content");
        Expect(false, HttpMethod.Put, $"{Api}/drive/root:/OmniSync/pruebas-x/a.txt:/content");
        Expect(false, HttpMethod.Put, $"{Api}/drive/root:/OmniSync/pruebas/../../a.txt:/content");
        Expect(false, HttpMethod.Put, $"{Api}/drive/root:/OmniSync/pruebas/%2E%2E/%2E%2E/a.txt:/content");
        Expect(false, HttpMethod.Post, $"{Api}/drive/root/children", SandboxHandler.FolderBody("Otra"));
        Expect(false, HttpMethod.Delete, $"{Api}/drive/items/ajeno");
        Expect(false, HttpMethod.Patch, $"{Api}/drive/items/mio");
        Expect(false, HttpMethod.Get, "https://example.com/v1.0/me");

        Console.WriteLine(failures == 0 ? "Protección correcta." : $"{failures} fallos.");
        return failures == 0 ? 0 : 1;
    }
}
