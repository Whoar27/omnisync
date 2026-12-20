using OmniSync.Core.Trash;

namespace OmniSync.Core.Tests;

public sealed class TrashRulesTests
{
    [Fact]
    public void What_was_inside_a_deleted_folder_hangs_from_it()
    {
        var parents = TrashRules.Parents(
        [
            new Deleted(1, "Docs", "a/b/x.txt"),
            new Deleted(2, "Docs", "a/b/"),
            new Deleted(3, "Docs", "a/"),
            new Deleted(4, "Otra", "a/y.txt"),
            new Deleted(5, "Docs", "a/z.txt"), // Borrado después, de una carpeta nueva con el mismo nombre.
        ]);

        Assert.Equal(2, parents[1]);
        Assert.Equal(3, parents[2]);
        Assert.False(parents.ContainsKey(3));
        Assert.False(parents.ContainsKey(4));
        Assert.False(parents.ContainsKey(5));
    }

    [Theory]
    [InlineData("informe.pdf", false, "informe (restaurado).pdf")]
    [InlineData(".gitignore", false, ".gitignore (restaurado)")]
    [InlineData("fotos.2025", true, "fotos.2025 (restaurado)")]
    public void A_restored_name_keeps_the_extension(string name, bool isFolder, string expected) =>
        Assert.Equal(expected, TrashRules.FreeName(name, isFolder, _ => false));

    [Fact]
    public void A_restored_name_skips_the_taken_ones() =>
        Assert.Equal("a (restaurado 2).txt", TrashRules.FreeName("a.txt", false, n => n == "a (restaurado).txt"));
}
