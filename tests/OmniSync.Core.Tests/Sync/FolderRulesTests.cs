using OmniSync.Core.Setup;

namespace OmniSync.Core.Tests.Sync;

public class FolderRulesTests
{
    [Theory]
    [InlineData(@"C:\", false)]
    [InlineData(@"C:\Windows\Temp", false)]
    [InlineData(@"C:\Users\ana", false)]
    [InlineData(@"C:\Users", false)]
    [InlineData(@"C:\Users\ana\Documentos\dentro", false)]
    [InlineData(@"C:\Users\ana\documentos\", false)]
    [InlineData(@"C:\Users\ana\Documentos2", true)]
    [InlineData(@"D:\Trabajo", true)]
    public void Only_safe_and_separate_folders_are_accepted(string path, bool accepted)
    {
        var problem = FolderRules.Check(path, [@"C:\Users\ana\Documentos"], [@"C:\Windows"], [@"C:\Users\ana"]);

        Assert.Equal(accepted, problem is null);
    }

    [Theory]
    [InlineData("  homero ", "homero")]
    [InlineData("..", null)]
    [InlineData("a/b", null)]
    [InlineData("", null)]
    public void Names_are_cleaned_or_rejected(string name, string? expected) =>
        Assert.Equal(expected, FolderRules.CleanName(name));
}
