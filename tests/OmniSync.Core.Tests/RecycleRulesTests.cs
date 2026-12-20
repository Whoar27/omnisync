using OmniSync.Core.Setup;

namespace OmniSync.Core.Tests;

public class RecycleRulesTests
{
    [Theory]
    [InlineData(false, 1000, 999, true)]
    [InlineData(false, 1000, 1000, false)]
    [InlineData(false, 1000, 5000, false)]
    [InlineData(false, 0, 0, false)]
    [InlineData(true, 1000, 1, false)]
    public void Only_what_will_stay_in_the_bin_is_accepted(bool disabled, long capacity, long size, bool expected) =>
        Assert.Equal(expected, RecycleRules.Fits(new RecycleSettings(disabled, capacity), size));
}
