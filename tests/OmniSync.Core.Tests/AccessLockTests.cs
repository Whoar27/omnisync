using OmniSync.Core.Setup;
using Xunit;

namespace OmniSync.Core.Tests;

public sealed class AccessLockTests
{
    public AccessLockTests() => AccessLock.DefaultIterations = 1_000;

    [Fact]
    public void The_right_password_opens_and_a_wrong_one_does_not()
    {
        var access = AccessLock.Create("una contraseña larga");

        Assert.True(access.Verify("una contraseña larga"));
        Assert.False(access.Verify("una contraseña largA"));
        Assert.False(access.Verify(""));
    }

    [Fact]
    public void The_stored_text_never_contains_the_password()
    {
        var json = AccessLock.Create("secreto-de-prueba").ToJson();

        Assert.DoesNotContain("secreto-de-prueba", json, StringComparison.Ordinal);
    }

    [Fact]
    public void Two_locks_for_the_same_password_differ()
    {
        Assert.NotEqual(AccessLock.Create("la misma clave").Hash, AccessLock.Create("la misma clave").Hash);
    }

    [Fact]
    public void It_survives_being_written_and_read_back()
    {
        var read = AccessLock.Parse(AccessLock.Create("clave de ida y vuelta").ToJson());

        Assert.NotNull(read);
        Assert.True(read.Verify("clave de ida y vuelta"));
    }

    [Theory]
    [InlineData("")]
    [InlineData("no es json")]
    [InlineData("{}")]
    [InlineData("{\"Version\":9,\"Iterations\":1,\"Salt\":\"AA==\",\"Hash\":\"AA==\"}")]
    [InlineData("{\"Version\":1,\"Iterations\":0,\"Salt\":\"AA==\",\"Hash\":\"AA==\"}")]
    [InlineData("{\"Version\":1,\"Iterations\":1,\"Salt\":\"no base64\",\"Hash\":\"AA==\"}")]
    public void Something_unreadable_is_not_a_lock(string text)
    {
        Assert.Null(AccessLock.Parse(text));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("corta")]
    [InlineData("1234567")]
    public void A_short_password_is_refused(string? password)
    {
        Assert.NotNull(AccessLock.Check(password));
    }

    [Fact]
    public void Eight_characters_are_enough()
    {
        Assert.Null(AccessLock.Check("12345678"));
    }

    [Fact]
    public void Names_reserved_for_the_application_are_not_valid()
    {
        Assert.Null(FolderRules.CleanName(".omnisync-acceso"));
        Assert.Null(FolderRules.CleanName("  .OmniSync-lo-que-sea "));
        Assert.Equal("homero", FolderRules.CleanName("homero"));
    }
}
