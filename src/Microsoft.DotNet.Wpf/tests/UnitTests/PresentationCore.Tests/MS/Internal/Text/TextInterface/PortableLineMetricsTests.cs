// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using System.Buffers.Binary;

namespace MS.Internal.Text.TextInterface.Tests;

/// <summary>
/// The numbers of the fonts are those of their own tables, the expected ones those of DirectWrite on Windows 11
/// (GetMetrics and GetGdiCompatibleMetrics).
/// </summary>
public sealed class PortableLineMetricsTests
{
    [Theory]
    // fsSelection, hhea, OS/2 typographic, OS/2 Windows; expected ascent, descent, line gap
    [InlineData(0x0040, 1854, -434, 67, 1491, -431, 307, 1854, 434, 1854, 434, 67)]     // Arial
    [InlineData(0x0040, 1536, -512, 452, 1536, -512, 452, 1950, 550, 1950, 550, 0)]     // Calibri
    [InlineData(0x0040, 1521, -527, 350, 1521, -527, 350, 1884, 514, 1884, 514, 0)]     // Consolas
    [InlineData(0x0000, 1802, -455, 1024, 1802, -246, 1024, 2017, 619, 2017, 619, 645)] // Yu Gothic
    [InlineData(0x00C0, 1595, -455, 353, 1593, -455, 353, 6383, 5045, 1593, 455, 353)]  // Cambria Math
    [InlineData(0x0040, 1500, -500, 100, 0, 0, 0, 0, 0, 1500, 500, 100)]                // no Windows metrics
    public void TheLineMetricsAreThoseOfDirectWrite(
        int selection, int hheaAscent, int hheaDescent, int hheaGap, int typoAscent, int typoDescent, int typoGap,
        int winAscent, int winDescent, int ascent, int descent, int lineGap)
    {
        FontMetrics metrics = Create(
            selection, (hheaAscent, hheaDescent, hheaGap), (typoAscent, typoDescent, typoGap), (winAscent, winDescent));

        Assert.Equal((ascent, descent, lineGap), (metrics.Ascent, metrics.Descent, metrics.LineGap));
    }

    [Theory]
    [InlineData(12, 1877, 512, 0)]
    [InlineData(14, 1902, 585, 0)]
    [InlineData(13.3333, 1997, 614, 0)]
    [InlineData(10.5, 1950, 585, 0)]
    public void TheMetricsOfASizeAreWholePixels(double size, int ascent, int descent, int lineGap)
    {
        FontMetrics calibri = Create(0x0040, (1536, -512, 452), (1536, -512, 452), (1950, 550));

        FontMetrics metrics = calibri.GetGdiCompatibleMetrics(size, default);

        Assert.Equal((ascent, descent, lineGap), (metrics.Ascent, metrics.Descent, metrics.LineGap));
        Assert.Equal((1950, 550), (calibri.Ascent, calibri.Descent));
    }

    [Theory]
    [InlineData(1, 12, 2048, 512)]   // the table: 12 and 3 pixels
    [InlineData(1, 11.5, 2137, 534)] // half a pixel goes up to the next entry
    [InlineData(1, 40, 1843, 410)]   // not in the table: 36 and 8 pixels, rounded
    [InlineData(0, 12, 1877, 512)]   // DirectWrite leaves character set 0 out (Tahoma)
    public void TheTableOfHintedHeightsComesFirst(byte characterSet, double size, int ascent, int descent)
    {
        FontMetrics arial = Create(0x0040, (1854, -434, 67), (1491, -431, 307), (1854, 434));
        byte[] vdmx = Table(28, (2, 1), (4, 1), (10, 12), (12, 2), (16, 11), (18, 11), (20, -3), (22, 12), (24, 12), (26, -3));
        (vdmx[6], vdmx[7], vdmx[8], vdmx[9]) = (characterSet, 1, 1, 1);

        FontMetrics metrics = arial.GetGdiCompatibleMetrics(size, vdmx);

        Assert.Equal((ascent, descent), (metrics.Ascent, metrics.Descent));
    }

    [Fact]
    public void ACutTableOfHintedHeightsIsLeftOut()
    {
        FontMetrics arial = Create(0x0040, (1854, -434, 67), (1491, -431, 307), (1854, 434));
        byte[] vdmx = Table(28, (2, 1), (4, 1), (10, 12), (12, 2), (16, 11), (18, 11), (20, -3), (22, 12), (24, 12), (26, -3));
        (vdmx[6], vdmx[7], vdmx[8], vdmx[9]) = (1, 1, 1, 1);

        for (int length = 0; length < vdmx.Length; length++)
        {
            Assert.Equal(1877, arial.GetGdiCompatibleMetrics(12, vdmx.AsSpan(0, length)).Ascent);
        }
    }

    private static FontMetrics Create(
        int selection, (int Ascent, int Descent, int Gap) hhea, (int Ascent, int Descent, int Gap) typo, (int Ascent, int Descent) win)
    {
        FontMetrics metrics = new()
        {
            DesignUnitsPerEm = 2048,
            Ascent = (ushort)hhea.Ascent,
            Descent = (ushort)-hhea.Descent,
            LineGap = (short)hhea.Gap
        };
        metrics.UseDirectWriteLineMetrics(
            Table(78, (62, selection), (68, typo.Ascent), (70, typo.Descent), (72, typo.Gap), (74, win.Ascent), (76, win.Descent)));
        return metrics;
    }

    private static byte[] Table(int length, params (int Offset, int Value)[] values)
    {
        byte[] table = new byte[length];
        foreach ((int offset, int value) in values)
        {
            BinaryPrimitives.WriteInt16BigEndian(table.AsSpan(offset), unchecked((short)value));
        }

        return table;
    }
}
