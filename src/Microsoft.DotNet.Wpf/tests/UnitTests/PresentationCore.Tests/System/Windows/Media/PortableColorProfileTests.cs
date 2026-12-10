// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using System.Buffers.Binary;
using System.Linq;
using System.Text;
using System.Windows.Media.Imaging;

namespace System.Windows.Media;

// Color contexts, colors and bitmaps with ICC profiles. The exact values are those of the managed conversion; Windows uses its color system.
public sealed class PortableColorProfileTests
{
    private const string OnlyPortable = "Windows converts with its own color system.";

    public static bool IsPortable => BitmapSource.UsesPortablePixelStorage;

    private static byte[] Profile(string space, params (string Tag, byte[] Data)[] tags)
    {
        var data = new MemoryStream();
        data.Write(new byte[128 + 4 + (tags.Length * 12)]);
        var offsets = tags.Select(tag =>
        {
            int offset = (int)data.Position;
            data.Write(tag.Data);
            return offset;
        }).ToArray();
        byte[] bytes = data.ToArray();
        void Name(int offset, string name) => Encoding.ASCII.GetBytes(name).CopyTo(bytes, offset);
        void Number(int offset, int value) => BinaryPrimitives.WriteInt32BigEndian(bytes.AsSpan(offset), value);
        Number(0, bytes.Length);
        Number(8, 0x02100000);
        Name(12, "mntr");
        Name(16, space);
        Name(20, "XYZ ");
        Name(36, "acsp");
        Number(128, tags.Length);
        for (int i = 0; i < tags.Length; i++)
        {
            Name(132 + (i * 12), tags[i].Tag);
            Number(136 + (i * 12), offsets[i]);
            Number(140 + (i * 12), tags[i].Data.Length);
        }

        return bytes;
    }

    private static byte[] Tag(string type, params double[] values)
    {
        byte[] bytes = new byte[8 + (values.Length * 4)];
        Encoding.ASCII.GetBytes(type).CopyTo(bytes, 0);
        for (int i = 0; i < values.Length; i++)
        {
            BinaryPrimitives.WriteInt32BigEndian(bytes.AsSpan(8 + (i * 4)), (int)Math.Round(values[i] * 65536));
        }

        return bytes;
    }

    private static byte[] Gamma(double gamma) => [.. "curv"u8, 0, 0, 0, 0, 0, 0, 0, 1, (byte)gamma, (byte)((gamma - (int)gamma) * 256)];

    // Adobe RGB (1998), adapted to D50.
    private static byte[] WideRgb() => Profile("RGB ", ("rXYZ", Tag("XYZ ", 0.60974, 0.31111, 0.01947)), ("gXYZ", Tag("XYZ ", 0.20528, 0.62567, 0.06087)),
        ("bXYZ", Tag("XYZ ", 0.14919, 0.06322, 0.74457)), ("rTRC", Gamma(2.19921875)), ("gTRC", Gamma(2.19921875)), ("bTRC", Gamma(2.19921875)));

    private static ColorContext Open(byte[] profile, Action<Uri>? use = null)
    {
        string path = Path.GetTempFileName();
        try
        {
            File.WriteAllBytes(path, profile);
            var uri = new Uri(path);
            use?.Invoke(uri);
            return new ColorContext(uri);
        }
        finally
        {
            File.Delete(path);
        }
    }

    private static byte[] Convert(ColorContext from, ColorContext to, params byte[] bgra)
    {
        BitmapSource source = BitmapSource.Create(bgra.Length / 4, 1, 120, 120, PixelFormats.Bgra32, null, bgra, bgra.Length);
        var converted = new ColorConvertedBitmap(source, from, to, PixelFormats.Bgra32);
        Assert.Equal(source.PixelWidth, converted.PixelWidth);
        byte[] result = new byte[bgra.Length];
        converted.CopyPixels(result, result.Length, 0);
        return result;
    }

    [Fact]
    public void TheStandardContext_IsAnOpenableProfile()
    {
        var context = new ColorContext(PixelFormats.Bgra32);
        Assert.Equal(context, new ColorContext(PixelFormats.Bgr24));
        using Stream stream = context.OpenProfileStream();
        byte[] header = new byte[40];
        stream.ReadExactly(header);
        Assert.Equal("acsp", Encoding.ASCII.GetString(header, 36, 4));
    }

    [Fact]
    public void TheSameProfile_KeepsThePixels()
    {
        byte[] pixels = [1, 2, 3, 4, 250, 128, 7, 255];
        Assert.Equal(pixels, Convert(new ColorContext(PixelFormats.Bgra32), new ColorContext(PixelFormats.Bgra32), pixels));
    }

    [Fact(Skip = OnlyPortable, SkipUnless = nameof(IsPortable))]
    public void AWideSpace_IsConvertedAndClipped()
    {
        ColorContext wide = Open(WideRgb()), srgb = new(PixelFormats.Bgra32);

        // White and black stay, and so does a gray apart from the tone curve. A green of sRGB is inside of Adobe RGB, but not the reverse.
        byte[] toWide = Convert(srgb, wide, 255, 255, 255, 255, 0, 0, 0, 255, 0, 255, 0, 9);
        AssertClose([255, 255, 255, 255, 0, 0, 0, 255, 60, 255, 144, 9], toWide, 2);
        AssertClose([0, 255, 0, 255], Convert(wide, srgb, 0, 255, 0, 255), 1);

        byte[] pixels = [30, 100, 200, 255, 90, 90, 90, 255];
        AssertClose(pixels, Convert(wide, srgb, Convert(srgb, wide, pixels)), 2);
    }

    [Fact(Skip = OnlyPortable, SkipUnless = nameof(IsPortable))]
    public void AGrayProfile_ConvertsBothWays()
    {
        ColorContext gray = Open(Profile("GRAY", ("kTRC", Gamma(1))));
        byte[] toGray = Convert(new ColorContext(PixelFormats.Bgra32), gray, 188, 188, 188, 255);
        AssertClose([128, 128, 128, 255], toGray, 2);
        AssertClose([188, 188, 188, 255], Convert(gray, new ColorContext(PixelFormats.Bgra32), toGray), 2);
    }

    [Fact(Skip = OnlyPortable, SkipUnless = nameof(IsPortable))]
    public void AParametricCurve_IsTheSrgbCurve()
    {
        byte[] curve = Tag("para", 0, 2.4, 1 / 1.055, 0.055 / 1.055, 1 / 12.92, 0.04045);
        curve[9] = 3;
        ColorContext gray = Open(Profile("GRAY", ("kTRC", curve)));
        byte[] pixels = [5, 5, 5, 255, 100, 100, 100, 255, 240, 240, 240, 255];
        AssertClose(pixels, Convert(new ColorContext(PixelFormats.Bgra32), gray, pixels), 1);
    }

    [Fact(Skip = OnlyPortable, SkipUnless = nameof(IsPortable))]
    public void AColorWithAProfile_HasItsSrgbValues()
    {
        Color color = default;
        Open(WideRgb(), uri => color = Color.FromValues([0.5f, 0.5f, 0.5f], uri));
        Assert.Equal(255, color.A);
        Assert.InRange(color.ScR, 0.20f, 0.23f);
        Assert.Equal(color.ScR, color.ScB, 2);
    }

    private static byte[] Samples(int count, Func<int, int> sample) =>
        [.. Enumerable.Range(0, count).Select(sample).SelectMany(value => new[] { (byte)(value >> 8), (byte)value })];

    // The corners of the table: black ink alone makes a color dark, and a dark color is printed with black ink alone.
    private static byte[] InkToLab(int white, int neutral) => Samples(16 * 3, i => i % 3 == 0 ? (i / 3 % 2 == 0 ? white : 0) : neutral);

    private static byte[] LabToInk() => Samples(8 * 4, i => i % 4 == 3 && i / 16 == 0 ? 0xFFFF : 0);

    private static byte[] OldTable(int inputs, int outputs, byte[] table)
    {
        byte[] head = new byte[52];
        "mft2"u8.CopyTo(head);
        (head[8], head[9], head[10], head[49], head[51]) = ((byte)inputs, (byte)outputs, 2, 2, 2);
        return [.. head, .. Samples(inputs * 2, i => i % 2 * 0xFFFF), .. table, .. Samples(outputs * 2, i => i % 2 * 0xFFFF)];
    }

    private static byte[] NewTable(string type, int inputs, int outputs, byte[] table)
    {
        byte[] identity = [.. "curv"u8, 0, 0, 0, 0, 0, 0, 0, 0];
        byte[] grid = new byte[20];
        grid.AsSpan(0, inputs).Fill(2);
        grid[16] = 2;
        byte[] curves = [.. identity, .. identity, .. identity]; // at 32, used for B and M
        byte[] matrix = Tag("", 1, 0, 0, 0, 1, 0, 0, 0, 1, 0, 0, 0)[8..]; // at 68
        byte[] head = [.. Encoding.ASCII.GetBytes(type), 0, 0, 0, 0, (byte)inputs, (byte)outputs, 0, 0, 0, 0, 0, 32, 0, 0, 0, 68, 0, 0, 0, 32, 0, 0, 0, 116, 0, 0, 0, 0];
        return [.. head, .. curves, .. matrix, .. grid, .. table];
    }

    private static byte[] Cmyk(byte[] toLab, byte[] fromLab)
    {
        byte[] profile = Profile("CMYK", ("A2B0", toLab), ("B2A0", fromLab));
        "Lab "u8.CopyTo(profile.AsSpan(20));
        return profile;
    }

    private static byte[] Convert(ColorContext from, PixelFormat fromFormat, ColorContext to, PixelFormat toFormat, params byte[] pixels)
    {
        int size = fromFormat.BitsPerPixel / 8, width = pixels.Length / size;
        var converted = new ColorConvertedBitmap(BitmapSource.Create(width, 1, 96, 96, fromFormat, null, pixels, pixels.Length), from, to, toFormat);
        byte[] result = new byte[width * toFormat.BitsPerPixel / 8];
        converted.CopyPixels(result, result.Length, 0);
        return result;
    }

    [Theory(Skip = OnlyPortable, SkipUnless = nameof(IsPortable))]
    [InlineData(false)]
    [InlineData(true)]
    public void ACmykProfile_ConvertsWithItsTables(bool isNewTable)
    {
        byte[] profile = isNewTable
            ? Cmyk(NewTable("mAB ", 4, 3, InkToLab(0xFFFF, 0x8080)), NewTable("mBA ", 3, 4, LabToInk()))
            : Cmyk(OldTable(4, 3, InkToLab(0xFF00, 0x8000)), OldTable(3, 4, LabToInk()));
        ColorContext srgb = new(PixelFormats.Bgra32);
        Color color = default;
        ColorContext cmyk = Open(profile, uri => color = Color.FromValues([0, 0, 0, 0.5f], uri));

        // Half of the black ink is an L of 50, and that is a gray of 119.
        AssertClose([255, 255, 255, 255, 119, 119, 119, 255, 0, 0, 0, 255],
            Convert(cmyk, PixelFormats.Cmyk32, srgb, PixelFormats.Bgra32, 0, 0, 0, 0, 0, 0, 0, 128, 0, 0, 0, 255), 2);
        AssertClose([0, 0, 0, 0, 0, 0, 0, 128, 0, 0, 0, 255],
            Convert(srgb, PixelFormats.Bgra32, cmyk, PixelFormats.Cmyk32, 255, 255, 255, 255, 119, 119, 119, 255, 0, 0, 0, 255), 2);
        Assert.Equal([1, 2, 3, 4], Convert(cmyk, PixelFormats.Cmyk32, cmyk, PixelFormats.Cmyk32, 1, 2, 3, 4));

        Assert.InRange(color.R, 117, 121);
        Assert.Equal(color.R, color.G);
        float[] ink = (color * 1).GetNativeColorValues();
        Assert.Equal(4, ink.Length);
        Assert.Equal(0.5f, ink[3], 0.02f);
    }

    [Fact(Skip = OnlyPortable, SkipUnless = nameof(IsPortable))]
    public void AProfileThatDoesNotFit_IsRefused()
    {
        byte[] toLab = OldTable(4, 3, InkToLab(0xFF00, 0x8000)), fromLab = OldTable(3, 4, LabToInk());
        ColorContext srgb = new(PixelFormats.Bgra32), cmyk = Open(Cmyk(toLab, fromLab));
        Assert.NotEqual(cmyk, srgb);
        Assert.Throws<NotSupportedException>(() => Convert(cmyk, srgb, 1, 2, 3, 4));
        Assert.Throws<NotSupportedException>(() => Convert(srgb, PixelFormats.Cmyk32, srgb, PixelFormats.Bgra32, 1, 2, 3, 4));
        Assert.Throws<NotSupportedException>(() => Convert(srgb, PixelFormats.Bgra32, cmyk, PixelFormats.Bgra32, 1, 2, 3, 4));

        foreach (byte[] broken in new[] { toLab[..^1], toLab[..100], toLab[..40], new byte[64], fromLab, NewTable("mAB ", 4, 3, new byte[9]) })
        {
            ColorContext context = Open(Cmyk(broken, fromLab));
            Assert.Throws<FileFormatException>(() => Convert(context, PixelFormats.Cmyk32, srgb, PixelFormats.Bgra32, 1, 2, 3, 4));
        }

        Assert.Throws<FileFormatException>(() => Open([1, 2, 3]));
    }

    private static void AssertClose(byte[] expected, byte[] actual, int tolerance)
    {
        Assert.Equal(expected.Length, actual.Length);
        for (int i = 0; i < expected.Length; i++)
        {
            Assert.True(Math.Abs(expected[i] - actual[i]) <= tolerance, $"{string.Join(' ', expected)} <> {string.Join(' ', actual)}");
        }
    }
}
