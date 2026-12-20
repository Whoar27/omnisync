using OmniSync.Core.Setup;

namespace OmniSync.Core.Tests;

public class StorageRulesTests
{
    [Theory]
    [InlineData(69, 100, StorageLevel.Normal)]
    [InlineData(70, 100, StorageLevel.Warning)]
    [InlineData(90, 100, StorageLevel.Full)]
    [InlineData(120, 100, StorageLevel.Full)]
    [InlineData(5, 0, StorageLevel.Normal)]
    public void Level_depends_on_the_used_share(long used, long total, StorageLevel expected) =>
        Assert.Equal(expected, StorageRules.Level(StorageRules.Percent(used, total)));
}
