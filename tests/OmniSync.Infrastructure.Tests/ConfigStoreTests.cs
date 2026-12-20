using OmniSync.Infrastructure.Engine;
using Xunit;

namespace OmniSync.Infrastructure.Tests;

public sealed class ConfigStoreTests
{
    [Fact]
    public void Opening_in_the_tray_is_off_by_default_and_is_remembered()
    {
        using var temp = new TempFolder();
        var store = new ConfigStore(temp.Full("config.json"));

        Assert.False(store.Load().StartInTray);

        store.Save(store.Load() with { StartInTray = true });

        Assert.True(new ConfigStore(temp.Full("config.json")).Load().StartInTray);
    }
}
