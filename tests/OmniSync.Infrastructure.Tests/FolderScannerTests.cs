using System.Diagnostics;
using OmniSync.Core.Sync;
using OmniSync.Infrastructure.Local;

namespace OmniSync.Infrastructure.Tests;

public sealed class FolderScannerTests : IDisposable
{
    private readonly TempFolder _temp = new();

    public void Dispose() => _temp.Dispose();

    [Fact]
    public void Finds_files_and_folders_with_relative_paths()
    {
        _temp.Write("docs/a.txt", "hola");
        _temp.Write("docs/~$a.docx", "temporal");

        var scan = FolderScanner.Scan(_temp.Root);

        Assert.True(scan.Complete);
        Assert.Equal(["docs", "docs/a.txt"], scan.Items.Select(i => i.Path).Order());
        Assert.All(scan.Items, i => Assert.NotNull(i.LocalId));
        Assert.Equal(4, scan.Items.Single(i => i.Kind == ItemKind.File).Content!.Value.Size);
    }

    [Fact]
    public void A_missing_folder_is_incomplete_not_empty()
    {
        var scan = FolderScanner.Scan(_temp.Full("no-existe"));

        Assert.False(scan.Complete);
    }

    [Fact]
    public void A_renamed_file_keeps_its_identifier()
    {
        var file = _temp.Write("a.txt", "hola");
        var before = FolderScanner.Scan(_temp.Root).Items.Single();

        File.Move(file, _temp.Full("b.txt"));

        Assert.Equal(before.LocalId, FolderScanner.Scan(_temp.Root).Items.Single().LocalId);
    }

    [Fact]
    public void A_file_being_written_is_reported_as_unreadable()
    {
        var file = _temp.Write("a.txt", "hola");
        using var writer = new FileStream(file, FileMode.Open, FileAccess.Write, FileShare.ReadWrite);

        var scan = FolderScanner.Scan(_temp.Root);

        Assert.True(scan.Complete);
        Assert.Null(scan.Items.Single().Content);
    }

    [Fact]
    public void The_cache_is_used_only_while_size_and_date_match()
    {
        var file = _temp.Write("a.txt", "hola");
        var first = FolderScanner.Scan(_temp.Root);
        var fake = new Dictionary<string, CachedHash> { ["a.txt"] = first.Cache["a.txt"] with { Hash = "guardado" } };

        Assert.Equal("guardado", FolderScanner.Scan(_temp.Root, fake).Items.Single().Content!.Value.Hash);

        File.WriteAllText(file, "adiós a todos");

        Assert.NotEqual("guardado", FolderScanner.Scan(_temp.Root, fake).Items.Single().Content!.Value.Hash);
    }

    [Fact]
    public void Junctions_are_not_followed()
    {
        using var outside = new TempFolder();
        outside.Write("secreto.txt", "fuera");
        var link = _temp.Full("enlace");
        using (var process = Process.Start(new ProcessStartInfo("cmd.exe", $"/c mklink /J \"{link}\" \"{outside.Root}\"")
        {
            CreateNoWindow = true,
            RedirectStandardOutput = true,
        })!)
        {
            process.WaitForExit();
            Assert.Equal(0, process.ExitCode);
        }

        try
        {
            var scan = FolderScanner.Scan(_temp.Root);

            Assert.Empty(scan.Items);
            Assert.Contains("enlace", scan.Excluded);
        }
        finally
        {
            Directory.Delete(link); // Solo quita el enlace, no su destino.
        }
    }
}
