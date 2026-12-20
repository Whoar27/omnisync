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

    [Fact]
    public void A_deletion_goes_to_trash_folder_then_synced_folder_then_its_own_directories()
    {
        Assert.Equal([".omnisync-papelera", "Documentos", "informes", "2026"], TrashRules.CloudSegments("Documentos", "informes/2026/a.txt"));
        Assert.Equal([".omnisync-papelera", "Documentos"], TrashRules.CloudSegments("Documentos", "a.txt"));
    }

    [Fact]
    public void The_first_name_in_trash_is_the_original_and_later_ones_carry_the_date()
    {
        var at = new DateTimeOffset(2026, 12, 20, 15, 30, 5, TimeSpan.Zero);

        Assert.Equal("a.txt", TrashRules.CloudName("a.txt", at, 0));
        Assert.Equal("a (borrado 20261220-153005).txt", TrashRules.CloudName("a.txt", at, 1));
        Assert.Equal("a (borrado 20261220-153005-2).txt", TrashRules.CloudName("a.txt", at, 2));
        Assert.Equal(".env (borrado 20261220-153005)", TrashRules.CloudName(".env", at, 1));
    }

    [Theory]
    [InlineData("a.txt", "a.txt")]
    [InlineData("a (borrado 20261220-153005).txt", "a.txt")]
    [InlineData("a (borrado 20261220-153005-2).txt", "a.txt")]
    [InlineData(".env (borrado 20261220-153005)", ".env")]
    [InlineData("informe (borrado) final.txt", "informe (borrado) final.txt")]
    public void The_original_name_is_recovered_from_the_trash_name(string stored, string original) =>
        Assert.Equal(original, TrashRules.OriginalName(stored));
}
