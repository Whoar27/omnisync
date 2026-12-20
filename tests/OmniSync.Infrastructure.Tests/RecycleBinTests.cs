using OmniSync.Core.Setup;
using OmniSync.Infrastructure.Execution;

namespace OmniSync.Infrastructure.Tests;

public sealed class RecycleBinTests : IDisposable
{
    private readonly TempFolder _temp = new();

    public void Dispose() => _temp.Dispose();

    // Los ajustes se simulan: no se toca la configuración de la Papelera de este equipo.
    [Theory]
    [InlineData(true, long.MaxValue)]
    [InlineData(false, 3)]
    public void A_disabled_or_too_small_bin_leaves_the_file_where_it_is(bool disabled, long capacity)
    {
        _temp.Write("sub/a.txt", "contenido");
        var file = Path.Combine(_temp.Root, "sub", "a.txt");
        var bin = new WindowsRecycleBin(_ => new RecycleSettings(disabled, capacity));

        Assert.False(bin.TryRecycle(file));
        Assert.False(bin.TryRecycle(Path.GetDirectoryName(file)!));
        Assert.Equal("contenido", File.ReadAllText(file));
    }

    [Fact]
    public void The_settings_of_this_computer_can_be_read()
    {
        var settings = WindowsRecycleSettings.Read(Path.GetPathRoot(_temp.Root)!);

        Assert.True(settings.Capacity > 0);
    }
}
