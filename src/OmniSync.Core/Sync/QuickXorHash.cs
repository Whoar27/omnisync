using System.Security.Cryptography;

namespace OmniSync.Core.Sync;

/// <summary>Hash que OneDrive calcula para cada archivo (160 bits, no criptográfico).</summary>
public sealed class QuickXorHash : HashAlgorithm
{
    private const int Bytes = 20;
    private const int Bits = Bytes * 8;
    private const int Shift = 11;

    private readonly byte[] _data = new byte[Bytes];
    private long _length;

    public QuickXorHash() => HashSizeValue = Bits;

    public override void Initialize()
    {
        Array.Clear(_data);
        _length = 0;
    }

    protected override void HashCore(byte[] array, int ibStart, int cbSize)
    {
        var position = (int)(_length % Bits * Shift % Bits);
        foreach (var value in array.AsSpan(ibStart, cbSize))
        {
            var index = position / 8;
            var shifted = value << (position % 8);
            _data[index] ^= (byte)shifted;
            _data[(index + 1) % Bytes] ^= (byte)(shifted >> 8);
            position = (position + Shift) % Bits;
        }

        _length += cbSize;
    }

    protected override byte[] HashFinal()
    {
        var result = (byte[])_data.Clone();
        for (var i = 0; i < sizeof(long); i++)
        {
            result[Bytes - sizeof(long) + i] ^= (byte)(_length >> (8 * i));
        }

        return result;
    }
}
