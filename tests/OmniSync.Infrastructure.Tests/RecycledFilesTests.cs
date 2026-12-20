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

    private void Add(string id, string origin)
    {
        var name = Encoding.Unicode.GetBytes(origin + "\0");
        File.WriteAllBytes(
            Path.Combine(_bin, "$I" + id),
            [.. BitConverter.GetBytes(2L), .. new byte[16], .. BitConverter.GetBytes(name.Length / 2), .. name]);
    }
}
