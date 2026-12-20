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

    public static async Task<int> RunAsync(Func<CancellationToken, Task<string>> getToken)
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

        try
        {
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
            var taken = false;
            try
            {
                await drive.RestoreAsync(gone.RemoteId, null, default);
            }
            catch (CloudException error)
            {
                taken = error.NameTaken;
                Console.WriteLine($"     sin cambiar el nombre: {error.Message}");
            }

            Check("Restaurar sobre un nombre ocupado se rechaza", taken);
            await drive.RestoreAsync(gone.RemoteId, "restaurado.txt", default);
            await Sync(one, two);
            Check("Restaurar con otro nombre conserva los dos", Same() && File.Exists(two.Full("restaurado.txt"))
                && File.ReadAllText(two.Full("restaurado.txt")) == "tres"
                && File.ReadAllText(two.Full(gone.Path)) == "otro con el mismo nombre");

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
        }
        finally
        {
            one.Store.Dispose();
            two.Store.Dispose();
            foreach (var folder in new[] { testRoot.Id, outside.Id })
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
