using OmniSync.Core.Sync;

namespace OmniSync.Core.Tests.Sync;

public class QuickXorHashTests
{
    [Fact]
    public void Empty_content_is_all_zeros()
    {
        using var hash = new QuickXorHash();

        Assert.Equal(new byte[20], hash.ComputeHash(Array.Empty<byte>()));
    }

    [Fact]
    public void One_byte_is_mixed_with_the_length()
    {
        using var hash = new QuickXorHash();
        var expected = new byte[20];
        expected[0] = 0x61;
        expected[12] = 1;

        Assert.Equal(expected, hash.ComputeHash("a"u8.ToArray()));
    }

    [Fact]
    public void Reading_in_blocks_gives_the_same_result()
    {
        var content = new byte[100_000];
        new Random(1).NextBytes(content);
        using var whole = new QuickXorHash();
        using var blocks = new QuickXorHash();

        for (var offset = 0; offset < content.Length; offset += 777)
        {
            blocks.TransformBlock(content, offset, Math.Min(777, content.Length - offset), null, 0);
        }

        blocks.TransformFinalBlock([], 0, 0);

        Assert.Equal(whole.ComputeHash(content), blocks.Hash);
    }
}
