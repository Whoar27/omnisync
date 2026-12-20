using System.Runtime.Versioning;
using Microsoft.Win32;
using OmniSync.Infrastructure.Local;

namespace OmniSync.Infrastructure.Tests;

/// <summary>Usa un lugar propio del registro, no el del Explorador: nada de esto aparece en el panel de nadie.</summary>
[SupportedOSPlatform("windows")]
public sealed class ExplorerNavigationTests : IDisposable
{
    private readonly TempFolder _temp = new();
    private readonly string _registry = @"Software\OmniSync.Tests\" + Guid.NewGuid().ToString("N");
    private readonly ExplorerNavigation _navigation;
    private readonly string _hub;

    public ExplorerNavigationTests()
    {
        _hub = _temp.Full("hub");
        _navigation = new ExplorerNavigation(_hub, @"C:\OmniSync\OmniSync.exe", _registry);
    }

    public void Dispose()
    {
        Registry.CurrentUser.DeleteSubKeyTree(@"Software\OmniSync.Tests", throwOnMissingSubKey: false);
        _temp.Dispose();
    }

    private string Folder(string name)
    {
        var path = _temp.Full(name);
        Directory.CreateDirectory(path);
        return path;
    }

    private static string[] Names(string folder) =>
        [.. Directory.EnumerateFileSystemEntries(folder).Select(p => Path.GetFileName(p)).Order(StringComparer.Ordinal)];

    [Fact]
    public void It_registers_one_entry_that_opens_the_hub_and_creates_a_shortcut_per_folder()
    {
        _navigation.Apply([("Documentos", Folder("Documentos")), ("Familia", Folder("Familia"))]);

        Assert.Equal(["Documentos.lnk", "Familia.lnk"], Names(_hub));
        using var key = Registry.CurrentUser.OpenSubKey($@"{_registry}\Classes\CLSID\{{5D2A8C3E-6B1F-4E7A-9C40-1F8E2B7D3A65}}");
        Assert.NotNull(key);
        Assert.Equal("OmniSync", key.GetValue(""));
        Assert.Equal(1, key.GetValue("System.IsPinnedToNameSpaceTree"));
        using var bag = key.OpenSubKey(@"Instance\InitPropertyBag");
        Assert.Equal(_hub, bag!.GetValue("TargetFolderPath"));
    }

    [Fact]
    public void Changing_the_folders_adds_and_removes_only_its_own_shortcuts()
    {
        var docs = Folder("Documentos");
        _navigation.Apply([("Documentos", docs), ("Familia", Folder("Familia"))]);
        File.WriteAllText(Path.Combine(_hub, "mio.txt"), "no es de OmniSync");

        _navigation.Apply([("Documentos", docs), ("Nueva", Folder("Nueva"))]);

        Assert.Equal(["Documentos.lnk", "Nueva.lnk", "mio.txt"], Names(_hub));
        Assert.Equal("no es de OmniSync", File.ReadAllText(Path.Combine(_hub, "mio.txt")));
    }

    [Fact]
    public void A_shortcut_that_somebody_else_made_with_the_same_name_is_left_alone()
    {
        Directory.CreateDirectory(_hub);
        var theirs = Path.Combine(_hub, "Documentos.lnk");
        File.WriteAllText(theirs, "no es un acceso directo de verdad");

        _navigation.Apply([("Documentos", Folder("Documentos")), ("Otra", Folder("Otra"))]);
        _navigation.Remove();

        // No es de OmniSync: ni se sustituye ni se borra.
        Assert.Equal("no es un acceso directo de verdad", File.ReadAllText(theirs));
    }

    [Fact]
    public void With_no_folders_everything_goes_away_but_the_files_in_them_stay()
    {
        var docs = Folder("Documentos");
        File.WriteAllText(Path.Combine(docs, "a.txt"), "importante");
        _navigation.Apply([("Documentos", docs)]);

        _navigation.Apply([]);

        Assert.False(Directory.Exists(_hub));
        Assert.Null(Registry.CurrentUser.OpenSubKey($@"{_registry}\Classes\CLSID\{{5D2A8C3E-6B1F-4E7A-9C40-1F8E2B7D3A65}}"));
        Assert.Equal("importante", File.ReadAllText(Path.Combine(docs, "a.txt")));
    }

    [Fact]
    public void Removing_keeps_the_hub_folder_if_it_holds_something_that_is_not_ours()
    {
        _navigation.Apply([("Documentos", Folder("Documentos"))]);
        File.WriteAllText(Path.Combine(_hub, "mio.txt"), "no es de OmniSync");

        _navigation.Remove();

        Assert.Equal(["mio.txt"], Names(_hub));
    }

    [Fact]
    public void Applying_twice_changes_nothing()
    {
        var docs = Folder("Documentos");
        _navigation.Apply([("Documentos", docs)]);
        var stamp = File.GetLastWriteTimeUtc(Path.Combine(_hub, "Documentos.lnk"));

        _navigation.Apply([("Documentos", docs)]);

        Assert.Equal(stamp, File.GetLastWriteTimeUtc(Path.Combine(_hub, "Documentos.lnk")));
    }
}
