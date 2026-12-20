using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using OmniSync.Infrastructure.Data;
using OmniSync.Infrastructure.Execution;
using OmniSync.Infrastructure.Graph;

namespace OmniSync.Spike;

/// <summary>Dos equipos simulados sincronizan una carpeta nueva dentro de OmniSync/pruebas.</summary>
internal static class LiveSync
{
    private sealed record Device(string Root, SyncStore Store, SyncRunner Runner)
    {
        public string Full(string path) => Path.Combine(Root, path);

        public void Write(string path, string text)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(Full(path))!);
            File.WriteAllText(Full(path), text);
        }

        public string[] State() => Directory.EnumerateFileSystemEntries(Root, "*", SearchOption.AllDirectories)
            .Select(p => Path.GetRelativePath(Root, p).Replace('\\', '/')
                + (File.Exists(p) ? "=" + Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(p))) : "/"))
            .Order(StringComparer.Ordinal)
            .ToArray();
    }

    public static async Task<int> RunAsync(Func<CancellationToken, Task<string>> getToken, bool probing = false)
    {
        var failures = 0;
        void Check(string name, bool ok, string detail = "")
        {
            Console.WriteLine($"{(ok ? "OK   " : "FALLO")} {name} {detail}");
            failures += ok ? 0 : 1;
        }

        // Identificador de OmniSync/pruebas: una sola lectura, por su ruta exacta.
        string testsId;
        using (var direct = new HttpClient())
        {
            using var request = new HttpRequestMessage(
                HttpMethod.Get, "https://graph.microsoft.com/v1.0/me/drive/root:/OmniSync/pruebas");
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", await getToken(default));
            using var response = await direct.SendAsync(request);
            response.EnsureSuccessStatusCode();
            using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
            testsId = json.RootElement.GetProperty("id").GetString()!;
        }

        var sandbox = new TreeSandbox(new HttpClientHandler { AllowAutoRedirect = false }, testsId);
        using var http = new HttpClient(sandbox) { Timeout = TimeSpan.FromMinutes(5) };
        var drive = new GraphDrive(http, getToken);

        var stamp = DateTime.Now.ToString("yyyyMMdd-HHmmss", System.Globalization.CultureInfo.InvariantCulture);
        var testRoot = await drive.CreateFolderAsync(testsId, "sync-" + stamp, default);
        var outside = await drive.CreateFolderAsync(testsId, "fuera-" + stamp, default);
        RemoteNode? person = null;
        var temp = Directory.CreateTempSubdirectory("omnisync-vivo-").FullName;

        Device Create(string name)
        {
            var root = Path.Combine(temp, name);
            Directory.CreateDirectory(root);
            var store = SyncStore.Open(Path.Combine(temp, name + ".db"));
            var pair = new SyncPairContext("par", root, testRoot.Id);
            return new Device(root, store, new SyncRunner(store, drive, new WindowsRecycleBin(), pair, name));
        }

        var (one, two) = (Create("PC1"), Create("PC2"));

        async Task Sync(params Device[] devices)
        {
            foreach (var device in devices)
            {
                var result = await device.Runner.RunAsync();
                foreach (var issue in result.Skipped.Concat(result.Plan.Issues))
                {
                    Console.WriteLine($"     aviso: {issue.Path}: {issue.Reason}");
                }
            }
        }

        bool Same() => one.State().SequenceEqual(two.State());

        async Task<bool> Rejected(Func<Task> action)
        {
            try
            {
                await action();
                return false;
            }
            catch (CloudException)
            {
                return true;
            }
        }

        // Qué hace OneDrive de verdad al restaurar y al borrar para siempre, con archivos diminutos.
        async Task ProbeAsync()
        {
            async Task<RemoteNode> Put(string name, string text) => await drive.UploadAsync(
                testRoot.Id, name, new MemoryStream(Encoding.UTF8.GetBytes(text)), null, null, default);

            async Task List(string title)
            {
                using var request = new HttpRequestMessage(HttpMethod.Get,
                    $"https://graph.microsoft.com/v1.0/me/drive/items/{testRoot.Id}/children?$select=id,name,size");
                request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", await getToken(default));
                using var response = await http.SendAsync(request);
                using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
                Console.WriteLine($"     {title}: " + string.Join(", ", json.RootElement.GetProperty("value").EnumerateArray()
                    .Select(i => $"{i.GetProperty("name").GetString()} ({i.GetProperty("size").GetInt64()} B, {i.GetProperty("id").GetString()![^4..]})")));
            }

            async Task Try(string title, Func<Task> action)
            {
                try
                {
                    await action();
                    Console.WriteLine($"     {title}: sin error");
                }
                catch (CloudException error)
                {
                    Console.WriteLine($"     {title}: {error.Message} [ya no existe={error.Missing}]");
                }
            }

            // El archivo de la contraseña: crear sin pisar, leerlo con tamaño, sustituirlo solo si no cambió.
            {
                const string lockName = ".omnisync-acceso";
                var first = await Put(lockName, "{\"Version\":1}");
                Console.WriteLine($"     candado creado: {first.Content?.Size} B, hash={(first.Content is null ? "no" : "sí")}");
                await Try("crear otro encima (debe fallar)", async () =>
                {
                    try
                    {
                        await Put(lockName, "otro");
                        Console.WriteLine("       ¡NO falló!");
                    }
                    catch (CloudException)
                    {
                        Console.WriteLine("       falló, como debe");
                    }
                });
                var found = await drive.FindChildAsync(testRoot.Id, lockName, default);
                Console.WriteLine($"     buscarlo: {(found is null ? "no está" : $"{found.Kind}, {found.Content?.Size} B, hash={(found.Content is null ? "no" : "sí")}")}");
                using var memory = new MemoryStream();
                await drive.DownloadAsync(found!.Id, memory, default);
                Console.WriteLine($"     descargado: {Encoding.UTF8.GetString(memory.ToArray())}");
                await Try("sustituir con su versión", async () =>
                    await drive.UploadAsync(testRoot.Id, lockName, new MemoryStream("{\"Version\":1,\"n\":2}"u8.ToArray()), found.ETag, null, default));
                await Try("sustituir con una versión vieja (debe fallar)", async () =>
                {
                    try
                    {
                        await drive.UploadAsync(testRoot.Id, lockName, new MemoryStream("zzz"u8.ToArray()), found.ETag, null, default);
                        Console.WriteLine("       ¡NO falló!");
                    }
                    catch (CloudException)
                    {
                        Console.WriteLine("       falló, como debe");
                    }
                });
                await drive.RecycleAsync(found.Id, null, default);
            }

            foreach (var (name, text) in new[] { ("vacio-nuevo.docx", ""), ("con-contenido.docx", "x") })
            {
                var item = await Put(name, text);
                await drive.RecycleAsync(item.Id, null, default);
                await Try($"{name}: sacar de la papelera", () => drive.RestoreAsync(item.Id, default));
                await Try($"{name}: ¿existe?", async () => Console.WriteLine($"       vivo={await drive.IsLiveAsync(item.Id, default)}"));
                await Try($"{name}: borrar para siempre", () => drive.DestroyAsync(item.Id, default));
            }

            var doomed = await Put("revivir-y-borrar.txt", "x");
            await drive.RecycleAsync(doomed.Id, null, default);
            await Try("sacar de la papelera", () => drive.RestoreAsync(doomed.Id, default));
            using (var id = new HttpRequestMessage(HttpMethod.Get, "https://graph.microsoft.com/v1.0/me/drive?$select=id"))
            {
                id.Headers.Authorization = new AuthenticationHeaderValue("Bearer", await getToken(default));
                using var unit = await http.SendAsync(id);
                using var json = JsonDocument.Parse(await unit.Content.ReadAsStringAsync());
                using var purge = new HttpRequestMessage(HttpMethod.Post,
                    $"https://graph.microsoft.com/v1.0/drives/{json.RootElement.GetProperty("id").GetString()}/items/{doomed.Id}/permanentDelete");
                purge.Headers.Authorization = new AuthenticationHeaderValue("Bearer", await getToken(default));
                using var answer = await http.SendAsync(purge);
                Console.WriteLine($"     borrar para siempre fuera de la papelera: {(int)answer.StatusCode} {await answer.Content.ReadAsStringAsync()}");
            }

            await Try("restaurar después", () => drive.RestoreAsync(doomed.Id, default));
            await List("queda");
        }

        try
        {
            if (probing)
            {
                await ProbeAsync();
                return 0;
            }

            one.Write("a.txt", "uno");
            one.Write("docs/b.txt", "dos");
            one.Write("año #1 (50%).txt", "tres");
            one.Write("vacio.txt", "");
            var large = new byte[25 * 1024 * 1024];
            Random.Shared.NextBytes(large);
            File.WriteAllBytes(one.Full("grande.bin"), large);
            await Sync(one, two);
            Check("Subir desde un equipo y bajar en otro (incluye 25 MB y un archivo vacío)", Same() && two.State().Length == 6);

            two.Write("a.txt", "uno cambiado");
            File.WriteAllText(two.Full("vacio.txt"), "ya no");
            await Sync(two, one);
            Check("Un cambio llega al otro equipo", Same() && File.ReadAllText(one.Full("a.txt")) == "uno cambiado");

            one.Write("a.txt", "versión de PC1");
            two.Write("a.txt", "versión de PC2");
            await Sync(two, one, two);
            Check("Cambios simultáneos: se conservan los dos", Same() && File.Exists(two.Full("a-PC1.txt")));

            Directory.Move(one.Full("docs"), one.Full("papeles"));
            await Sync(one, two);
            Check("Renombrar una carpeta", Same() && File.Exists(two.Full("papeles/b.txt")) && !Directory.Exists(two.Full("docs")));

            File.Delete(two.Full("a-PC1.txt"));
            await Sync(two, one);
            Check("Borrar un archivo (va a las papeleras)", Same() && !File.Exists(one.Full("a-PC1.txt")));

            var (_, before) = one.Store.GetRemoteItems("par", testRoot.Id);
            var gone = before.Single(i => i.Path == "año #1 (50%).txt");
            File.Delete(one.Full(gone.Path));
            await Sync(one, two);
            one.Write(gone.Path, "otro con el mismo nombre");
            await Sync(one, two);
            await drive.RestoreAsync(gone.RemoteId, default);
            await Sync(one, two);
            string Hash(string text) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text)));
            Check("Restaurar sobre un nombre ocupado conserva los dos", Same()
                && two.State().Count(e => e.EndsWith('=' + Hash("tres"), StringComparison.Ordinal)) == 1
                && two.State().Count(e => e.EndsWith('=' + Hash("otro con el mismo nombre"), StringComparison.Ordinal)) == 1);

            var (_, items) = one.Store.GetRemoteItems("par", testRoot.Id);
            var target = items.Single(i => i.Path == "a.txt");
            var stale = "\"version-antigua\"";
            Check("No reemplaza si la versión cambió", await Rejected(() =>
                drive.UploadAsync(testRoot.Id, "a.txt", new MemoryStream("x"u8.ToArray()), stale, null, default)));
            Check("No vacía si la versión cambió", await Rejected(() =>
                drive.UploadAsync(testRoot.Id, "a.txt", new MemoryStream(), stale, null, default)));
            Check("No pisa un nombre existente", await Rejected(() =>
                drive.UploadAsync(testRoot.Id, "a.txt", new MemoryStream("x"u8.ToArray()), null, null, default)));
            Check("No mueve si la versión cambió", await Rejected(() =>
                drive.MoveAsync(target.RemoteId, testRoot.Id, "otro.txt", stale, default)));
            Check("No borra si la versión cambió", await Rejected(() => drive.RecycleAsync(target.RemoteId, stale, default)));
            await Sync(one, two);
            Check("Tras los rechazos todo sigue igual", Same() && File.ReadAllText(one.Full("a.txt")) == "versión de PC2");

            await drive.MoveAsync(target.RemoteId, outside.Id, "a.txt", target.ETag, default);
            var after = await one.Runner.RunAsync();
            Check("Un archivo sacado de la carpeta se retira del equipo",
                after.Plan.Issues.Count == 0 && !File.Exists(one.Full("a.txt")),
                after.Plan.Status.ToString());

            // La papelera propia: lo borrado se aparta dentro de la carpeta de la persona, se devuelve moviéndolo
            // y, al borrar definitivamente, pasa a la papelera de OneDrive (que sí lo permite).
            person = await drive.CreateFolderAsync(testsId, "persona-" + stamp, default);
            var docs = await drive.CreateFolderAsync(person.Id, "Docs", default);
            var rootPc3 = Path.Combine(temp, "PC3");
            Directory.CreateDirectory(rootPc3);
            var storePc3 = SyncStore.Open(Path.Combine(temp, "PC3.db"));
            using var _ = storePc3;
            var pc3 = new Device(rootPc3, storePc3, new SyncRunner(
                storePc3, drive, new WindowsRecycleBin(), new SyncPairContext("par3", rootPc3, docs.Id, person.Id, "Docs"), "PC3"));

            async Task<RemoteNode?> Walk(string parent, params string[] names)
            {
                RemoteNode? node = null;
                foreach (var name in names)
                {
                    node = await drive.FindChildAsync(parent, name, default);
                    if (node is null)
                    {
                        return null;
                    }

                    parent = node.Id;
                }

                return node;
            }

            pc3.Write("sub/x.txt", "contenido de prueba");
            await Sync(pc3);
            var live = await Walk(docs.Id, "sub", "x.txt");
            Check("Papelera propia: el archivo llega a la nube", live is not null);

            File.Delete(pc3.Full("sub/x.txt"));
            await Sync(pc3);
            var kept = await Walk(person.Id, ".omnisync-papelera", "Docs", "sub", "x.txt");
            Check("Papelera propia: lo borrado se aparta, con el mismo identificador",
                kept is not null && kept.Id == live!.Id && await Walk(docs.Id, "sub", "x.txt") is null);

            var back = await drive.MoveAsync(kept!.Id, (await Walk(docs.Id, "sub"))!.Id, "x.txt", null, default);
            await Sync(pc3);
            Check("Papelera propia: devolverlo es mover y vuelve a este equipo",
                File.ReadAllText(pc3.Full("sub/x.txt")) == "contenido de prueba" && back.Id == live!.Id);

            File.Delete(pc3.Full("sub/x.txt"));
            await Sync(pc3);
            var again = await Walk(person.Id, ".omnisync-papelera", "Docs", "sub", "x.txt");
            var trashRoot = await Walk(person.Id, ".omnisync-papelera");
            var listing = (await drive.GetChangesAsync(trashRoot!.Id, null, default)).Changed;
            Check("Papelera propia: se puede listar desde la nube, con fecha",
                listing.Any(n => n.Id == again!.Id && n.Modified is not null && n.Content is not null));
            await drive.RecycleAsync(again!.Id, null, default);
            Check("Papelera propia: borrar definitivamente lo pasa a la papelera de OneDrive",
                await Walk(person.Id, ".omnisync-papelera", "Docs", "sub", "x.txt") is null);
        }
        finally
        {
            one.Store.Dispose();
            two.Store.Dispose();
            foreach (var folder in new[] { testRoot.Id, outside.Id, person?.Id }.OfType<string>())
            {
                try
                {
                    await drive.RecycleAsync(folder, null, default);
                }
                catch (CloudException error)
                {
                    Console.WriteLine($"     quedó una carpeta en pruebas: {error.Message}");
                }
            }

            Directory.Delete(temp, recursive: true);
        }

        Console.WriteLine(failures == 0 ? "Todo correcto." : $"{failures} comprobaciones fallaron.");
        return failures == 0 ? 0 : 1;
    }
}
