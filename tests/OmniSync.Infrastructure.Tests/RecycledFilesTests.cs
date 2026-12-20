using System.Text;
using OmniSync.Infrastructure.Local;

namespace OmniSync.Infrastructure.Tests;

public sealed class RecycledFilesTests : IDisposable
{
    private readonly string _bin = Directory.CreateTempSubdirectory("omnisync-papelera-").FullName;

    public void Dispose() => Directory.Delete(_bin, recursive: true);

    [Fact]
    public void Finds_a_deleted_file_and_one_inside_a_deleted_folder()
    {
        Add("AAA.txt", @"C:\datos\suelto.txt");
        File.WriteAllText(Path.Combine(_bin, "$RAAA.txt"), "x");
        Add("BBB", @"C:\datos\carpeta");
        Directory.CreateDirectory(Path.Combine(_bin, "$RBBB", "sub"));
        File.WriteAllText(Path.Combine(_bin, "$RBBB", "sub", "a.bin"), "y");
        var recycled = new WindowsRecycledFiles(_ => _bin);

        Assert.Equal([Path.Combine(_bin, "$RAAA.txt")], recycled.Find(@"C:\DATOS\suelto.txt"));
        Assert.Equal([Path.Combine(_bin, "$RBBB", "sub", "a.bin")], recycled.Find(@"C:\datos\carpeta\sub\a.bin"));
        Assert.Empty(recycled.Find(@"C:\datos\carpeta-otra\a.bin"));
    }

    [Fact]
    public void Deletes_only_identical_copies()
    {
        var same = Path.Combine(_bin, "$RSAME.txt");
        var other = Path.Combine(_bin, "$ROTHER.txt");
        Add("SAME.txt", @"C:\datos\a.txt");
        Add("OTHER.txt", @"C:\datos\a.txt");
        File.WriteAllText(same, "igual");
        File.WriteAllText(other, "distinto");
        var recycled = new WindowsRecycledFiles(_ => _bin);
        var content = FileHasher.TryRead(same)!.Value;

        Assert.Equal(1, recycled.Delete(@"C:\datos\a.txt", content));

        Assert.False(File.Exists(same));
        Assert.False(File.Exists(Path.Combine(_bin, "$ISAME.txt")));
        Assert.True(File.Exists(other));
        Assert.Equal(1, recycled.Delete(@"C:\datos\a.txt", null));
        Assert.True(File.Exists(other));
    }

    [Fact]
    public void A_deleted_folder_goes_only_when_it_keeps_no_file()
    {
        Add("DIR", @"C:\datos\carpeta");
        var inside = Path.Combine(_bin, "$RDIR", "sub");
        Directory.CreateDirectory(inside);
        File.WriteAllText(Path.Combine(inside, "sin-sincronizar.txt"), "única copia");
        var recycled = new WindowsRecycledFiles(_ => _bin);

        recycled.DeleteEmptyFolder(@"C:\datos\carpeta");
        Assert.True(Directory.Exists(inside));

        File.Delete(Path.Combine(inside, "sin-sincronizar.txt"));
        recycled.DeleteEmptyFolder(@"C:\datos\carpeta");
        Assert.False(Directory.Exists(Path.Combine(_bin, "$RDIR")));
    }

    private void Add(string id, string origin)
    {
        var name = Encoding.Unicode.GetBytes(origin + "\0");
        File.WriteAllBytes(
            Path.Combine(_bin, "$I" + id),
            [.. BitConverter.GetBytes(2L), .. new byte[16], .. BitConverter.GetBytes(name.Length / 2), .. name]);
    }
}
