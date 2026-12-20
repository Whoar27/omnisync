using OmniSync.Core.Setup;

namespace OmniSync.Core.Tests;

public sealed class SharedFolderTests
{
    [Fact]
    public void The_owner_and_the_listed_members_can_see_it_and_nobody_else()
    {
        var shared = SharedFolder.Create("homero", ["marge", "Lisa"]);

        Assert.True(shared.IsMember("homero"));
        Assert.True(shared.IsMember("MARGE"));
        Assert.True(shared.IsMember("lisa"));
        Assert.False(shared.IsMember("bart"));
        Assert.True(shared.IsOwner("Homero"));
        Assert.False(shared.IsOwner("marge"));
    }

    [Fact]
    public void Members_are_deduplicated_and_never_include_the_owner()
    {
        var shared = SharedFolder.Create("homero", ["marge", "Marge", "homero", " "]);

        Assert.Equal(["marge"], shared.Members);
    }

    [Fact]
    public void Leaving_removes_only_that_person()
    {
        var shared = SharedFolder.Create("homero", ["marge", "lisa"]).Without("Marge");

        Assert.Equal(["lisa"], shared.Members);
        Assert.False(shared.IsMember("marge"));
    }

    [Fact]
    public void It_survives_a_round_trip_through_json()
    {
        var shared = SharedFolder.Create("homero", ["marge", "lisa"]);

        var read = SharedFolder.Parse(shared.ToJson());

        Assert.NotNull(read);
        Assert.Equal("homero", read.Owner);
        Assert.Equal(shared.Members, read.Members);
    }

    [Theory]
    [InlineData("")]
    [InlineData("no es json")]
    [InlineData("{}")]
    [InlineData("{\"Version\":9,\"Owner\":\"a\",\"Members\":[]}")]
    [InlineData("{\"Version\":1,\"Owner\":\"\",\"Members\":[]}")]
    [InlineData("{\"Version\":1,\"Owner\":\"a\",\"Members\":null}")]
    [InlineData("{\"Version\":1,\"Owner\":\"a\",\"Members\":[\"\"]}")]
    public void Anything_that_is_not_a_valid_file_is_rejected(string text) => Assert.Null(SharedFolder.Parse(text));
}
