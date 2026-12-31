using System;
using System.Linq;
using System.Windows.Media.ProGPU.Platform;
using Xunit;

namespace ProGPU.Wpf.Tests.Platform;

public sealed class X11WindowShapeTests
{
    [Theory]
    // Content in a shadow.
    [InlineData("1111 1991 1991 1111", "1,1 2x2")]
    // Rounded corners.
    [InlineData("0990 9999 9999 0990", "1,0 2x1|0,1 4x2|1,3 2x1")]
    // Two parts in one row, then one.
    [InlineData("9009 9009 9999", "0,0 1x2|3,0 1x2|0,2 4x1")]
    // The same part again after a gap.
    [InlineData("9900 0000 9900", "0,0 2x1|0,2 2x1")]
    // Translucent as a whole.
    [InlineData("0000 0440", "1,1 2x1")]
    [InlineData("9999 9999", "0,0 4x2")]
    [InlineData("0000 0000", "")]
    public void TheVisiblePartIsFoundByItsAlpha(string rows, string expected)
    {
        string[] lines = rows.Split(' ');
        byte[] pixels = lines.SelectMany(line => line).SelectMany(digit => new byte[] { 255, 255, 255, (byte)((digit - '0') * 28) }).ToArray();

        string actual = string.Join("|", X11WindowShape.GetVisibleRectangles(pixels, 4, lines.Length)
            .Select(r => $"{r.X},{r.Y} {r.Width}x{r.Height}"));

        Assert.Equal(expected, actual);
    }

    [Fact]
    public void AWindowsRegionHoldsTheEdgesOfTheRectangles()
    {
        X11WindowShape.XRectangle[] rectangles = [new(1, 2, 3, 4), new(5, 6, 1, 1)];

        int[] actual = System.Runtime.InteropServices.MemoryMarshal
            .Cast<byte, int>(WindowsWindowShape.CreateRegionData(rectangles, 10, 20)).ToArray();

        Assert.Equal([32, 1, 2, 32, 0, 0, 10, 20, 1, 2, 4, 6, 5, 6, 6, 7], actual);
    }
}
