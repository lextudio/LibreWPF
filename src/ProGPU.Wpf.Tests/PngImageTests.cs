using System.Buffers.Binary;
using System.IO.Compression;
using System.Windows.Media.ProGPU;
using Xunit;

namespace ProGPU.Wpf.Tests;

public sealed class PngImageTests
{
    [Fact]
    public void EncodesRowsThatDecodeToTheSamePixels()
    {
        byte[] rgba = [1, 2, 3, 255, 4, 5, 6, 255, 7, 8, 9, 0, 10, 11, 12, 128, 13, 14, 15, 1, 16, 17, 18, 2];
        byte[] png = PngImage.Encode(rgba, width: 2, height: 3);

        Assert.Equal([0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A], png[..8]);
        Assert.Equal(2, BinaryPrimitives.ReadInt32BigEndian(png.AsSpan(16)));
        Assert.Equal(3, BinaryPrimitives.ReadInt32BigEndian(png.AsSpan(20)));

        // The checksum of an empty IEND chunk is a constant of the format.
        Assert.Equal([0, 0, 0, 0, 0x49, 0x45, 0x4E, 0x44, 0xAE, 0x42, 0x60, 0x82], png[^12..]);

        int dataLength = BinaryPrimitives.ReadInt32BigEndian(png.AsSpan(33));
        Assert.Equal("IDAT"u8.ToArray(), png[37..41]);
        using var zlib = new ZLibStream(new MemoryStream(png, 41, dataLength), CompressionMode.Decompress);
        using var rows = new MemoryStream();
        zlib.CopyTo(rows);
        byte[] expected = [0, .. rgba[..8], 0, .. rgba[8..16], 0, .. rgba[16..]];
        Assert.Equal(expected, rows.ToArray());
    }

    [Fact]
    public void ConvertsPremultipliedBgraToStraightRgba()
    {
        byte[] pixels = [10, 20, 30, 255, 64, 32, 0, 128, 0, 0, 0, 0];
        PngImage.ConvertPremultipliedToRgba(pixels, swapRedAndBlue: true);
        Assert.Equal([30, 20, 10, 255, 0, 64, 128, 128, 0, 0, 0, 0], pixels);
    }
}
