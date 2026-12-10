// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using System.IO;
using System.Linq;

namespace System.Windows.Media.Imaging;

// Values are those of WIC unless a test returns early without portable storage: scaling and dithering only promise a similar picture.
public sealed class PortableBitmapTransformTests
{
    private static BitmapSource Source(int width, int height, PixelFormat format, byte[] pixels, BitmapPalette? palette = null, double dpiX = 96, double dpiY = 96) =>
        BitmapSource.Create(width, height, dpiX, dpiY, format, palette, pixels, ((width * format.BitsPerPixel) + 7) / 8);

    private static byte[] Pixels(BitmapSource source)
    {
        int stride = ((source.PixelWidth * source.Format.BitsPerPixel) + 7) / 8;
        byte[] pixels = new byte[stride * source.PixelHeight];
        source.CopyPixels(pixels, stride, 0);
        return pixels;
    }

    private static byte[] Floats(params float[] values) => values.SelectMany(BitConverter.GetBytes).ToArray();

    private static float[] ToFloats(byte[] bytes) => Enumerable.Range(0, bytes.Length / 4).Select(i => BitConverter.ToSingle(bytes, i * 4)).ToArray();

    private static byte[] Convert(PixelFormat from, byte[] pixels, PixelFormat to) =>
        Pixels(new FormatConvertedBitmap(Source(pixels.Length * 8 / from.BitsPerPixel, 1, from, pixels), to, null, 0));

    // ---- CroppedBitmap -----------------------------------------------------------------------------------------------------------------------

    [Fact]
    public void Crop_TakesTheRectangle_AndKeepsFormatAndResolution()
    {
        byte[] pixels = Enumerable.Range(0, 4 * 3).Select(i => (byte)i).ToArray();
        var cropped = new CroppedBitmap(Source(4, 3, PixelFormats.Gray8, pixels, null, 120, 144), new Int32Rect(1, 1, 2, 2));

        Assert.Equal(2, cropped.PixelWidth);
        Assert.Equal(2, cropped.PixelHeight);
        Assert.Equal(PixelFormats.Gray8, cropped.Format);
        Assert.Equal(120, cropped.DpiX);
        Assert.Equal(144, cropped.DpiY);
        Assert.Equal(new byte[] { 5, 6, 9, 10 }, Pixels(cropped));
    }

    [Fact]
    public void Crop_OfPackedPixels_ShiftsTheBits()
    {
        var cropped = new CroppedBitmap(Source(10, 1, PixelFormats.BlackWhite, [0b0001_1010, 0b1100_0000]), new Int32Rect(3, 0, 7, 1));

        Assert.Equal(0b1101_0110, Pixels(cropped)[0] & 0b1111_1110);
    }

    [Fact]
    public void Crop_WithAnEmptyRectangle_TakesEverything_AndAnInvalidOneThrows()
    {
        BitmapSource source = Source(2, 2, PixelFormats.Gray8, [1, 2, 3, 4]);

        Assert.Equal(new byte[] { 1, 2, 3, 4 }, Pixels(new CroppedBitmap(source, Int32Rect.Empty)));
        Assert.ThrowsAny<ArgumentException>(() => new CroppedBitmap(source, new Int32Rect(1, 1, 2, 1)));
        Assert.ThrowsAny<ArgumentException>(() => new CroppedBitmap(source, new Int32Rect(-1, 0, 1, 1)));
        Assert.ThrowsAny<ArgumentException>(() => new CroppedBitmap(source, new Int32Rect(int.MaxValue, 0, 2, 1)));
    }

    // ---- TransformedBitmap -------------------------------------------------------------------------------------------------------------------

    public static TheoryData<double, double, double, int, byte[]> Orientations => new()
    {
        // scale x, scale y, angle, new width, pixels. The source is 1 2 3 over 4 5 6.
        { 1, 1, 0, 3, [1, 2, 3, 4, 5, 6] },
        { 1, 1, 90, 2, [4, 1, 5, 2, 6, 3] },
        { 1, 1, 180, 3, [6, 5, 4, 3, 2, 1] },
        { 1, 1, 270, 2, [3, 6, 2, 5, 1, 4] },
        { -1, 1, 0, 3, [3, 2, 1, 6, 5, 4] },
        { 1, -1, 0, 3, [4, 5, 6, 1, 2, 3] },
        { -1, 1, 90, 2, [6, 3, 5, 2, 4, 1] },
        { 1, -1, 90, 2, [1, 4, 2, 5, 3, 6] },
    };

    private static TransformedBitmap Orient(BitmapSource source, double scaleX, double scaleY, double angle) =>
        new(source, new TransformGroup { Children = { new ScaleTransform(scaleX, scaleY), new RotateTransform(angle) } });

    [Theory]
    [MemberData(nameof(Orientations))]
    public void Rotate_And_Flip(double scaleX, double scaleY, double angle, int width, byte[] expected)
    {
        TransformedBitmap gray = Orient(Source(3, 2, PixelFormats.Gray8, [1, 2, 3, 4, 5, 6]), scaleX, scaleY, angle);
        Assert.Equal(width, gray.PixelWidth);
        Assert.Equal(6 / width, gray.PixelHeight);
        Assert.Equal(expected, Pixels(gray));

        // The same with three bytes and with four bits for each pixel.
        byte[] colors = Enumerable.Range(1, 6).SelectMany(i => new[] { (byte)i, (byte)(i + 10), (byte)(i + 20) }).ToArray();
        Assert.Equal(
            expected.SelectMany(i => new[] { i, (byte)(i + 10), (byte)(i + 20) }),
            Pixels(Orient(Source(3, 2, PixelFormats.Bgr24, colors), scaleX, scaleY, angle)));

        TransformedBitmap packed = Orient(Source(3, 2, PixelFormats.Gray4, [0x12, 0x30, 0x45, 0x60]), scaleX, scaleY, angle);
        int stride = (width + 1) / 2;
        byte[] packedPixels = Pixels(packed);
        Assert.Equal(expected, Enumerable.Range(0, 6).Select(i => (byte)((packedPixels[(i / width * stride) + (i % width / 2)] >> (i % width % 2 == 0 ? 4 : 0)) & 15)));
    }

    [Fact]
    public void AQuarterTurn_ExchangesTheResolutions()
    {
        BitmapSource source = Source(3, 2, PixelFormats.Gray8, new byte[6], null, 96, 192);

        Assert.Equal(192, Orient(source, 1, 1, 90).DpiX);
        Assert.Equal(96, Orient(source, 1, 1, 180).DpiX);
    }

    [Fact]
    public void Scale_KeepsFormatAndResolution_AndRoundsTheSize()
    {
        var scaled = new TransformedBitmap(Source(5, 3, PixelFormats.Bgr24, Enumerable.Repeat((byte)77, 48).ToArray(), null, 120, 144), new ScaleTransform(0.5, 2));

        Assert.Equal(3, scaled.PixelWidth);
        Assert.Equal(6, scaled.PixelHeight);
        Assert.Equal(PixelFormats.Bgr24, scaled.Format);
        Assert.Equal(120, scaled.DpiX);
        Assert.Equal(144, scaled.DpiY);
        Assert.All(Enumerable.Range(0, 6 * 9), i => Assert.Equal(77, Pixels(scaled)[i]));

        // Never smaller than one pixel.
        Assert.Equal(1, new TransformedBitmap(scaled, new ScaleTransform(0.001, 0.001)).PixelWidth);
    }

    [Fact]
    public void Scale_AveragesWhenSmaller_AndInterpolatesWhenLarger()
    {
        if (!BitmapSource.UsesPortablePixelStorage)
        {
            return;
        }

        BitmapSource source = Source(4, 2, PixelFormats.Gray8, [0, 100, 200, 240, 20, 120, 220, 220]);
        Assert.Equal(new byte[] { 60, 220 }, Pixels(new TransformedBitmap(source, new ScaleTransform(0.5, 0.5))));

        // 4 pixels into 3: a pixel and a third for each.
        Assert.Equal(new byte[] { 25, 150, 230 }, Pixels(new TransformedBitmap(Source(4, 1, PixelFormats.Gray8, [0, 100, 200, 240]), new ScaleTransform(0.75, 1))));
        Assert.Equal(new byte[] { 0, 25, 75, 100 }, Pixels(new TransformedBitmap(Source(2, 1, PixelFormats.Gray8, [0, 100]), new ScaleTransform(2, 1))));
    }

    [Fact]
    public void Scale_DoesNotMixInTheColorOfTransparentPixels()
    {
        if (!BitmapSource.UsesPortablePixelStorage)
        {
            return;
        }

        byte[] green = [0, 255, 0, 0, 0, 0, 255, 255];
        Assert.Equal(new byte[] { 0, 0, 255, 128 }, Pixels(new TransformedBitmap(Source(2, 1, PixelFormats.Bgra32, green), new ScaleTransform(0.5, 1))));

        byte[] premultiplied = [0, 0, 0, 0, 0, 0, 255, 255];
        Assert.Equal(new byte[] { 0, 0, 128, 128 }, Pixels(new TransformedBitmap(Source(2, 1, PixelFormats.Pbgra32, premultiplied), new ScaleTransform(0.5, 1))));
    }

    [Fact]
    public void Scale_OfAPalette_GivesNewColors_AndOfFloats_KeepsLargeValues()
    {
        if (!BitmapSource.UsesPortablePixelStorage)
        {
            return;
        }

        var palette = new BitmapPalette(new[] { Colors.Black, Color.FromRgb(200, 100, 50) });
        var indexed = new TransformedBitmap(Source(2, 1, PixelFormats.Indexed1, [0b0100_0000], palette), new ScaleTransform(0.5, 1));
        Assert.Equal(PixelFormats.Bgra32, indexed.Format);
        Assert.Equal(new byte[] { 25, 50, 100, 255 }, Pixels(indexed));

        var floats = new TransformedBitmap(Source(2, 1, PixelFormats.Rgb128Float, Floats(4, 0, 0, 1, 2, 0, 1, 1)), new ScaleTransform(0.5, 1));
        Assert.Equal(new float[] { 3, 0, 0.5f, 1 }, ToFloats(Pixels(floats)));
    }

    // ---- FormatConvertedBitmap ---------------------------------------------------------------------------------------------------------------

    [Fact]
    public void Convert_ToGray_UsesTheLuminanceOfLinearLight()
    {
        // Blue, green, red, black, yellow, magenta, cyan, white. Wine's tests record these values of Windows.
        byte[] colors = [255, 0, 0, 0, 255, 0, 0, 0, 255, 0, 0, 0, 0, 255, 255, 255, 0, 255, 255, 255, 0, 255, 255, 255];

        byte[] expectedBytes = [76, 220, 127, 0, 247, 145, 230, 255];
        byte[] actualBytes = Convert(PixelFormats.Bgr24, colors, PixelFormats.Gray8);
        Assert.All(Enumerable.Range(0, 8), i => Assert.InRange(actualBytes[i], Math.Max(0, expectedBytes[i] - 1), expectedBytes[i])); // cyan is 229.499

        float[] expected = [0.0722f, 0.7152f, 0.2126f, 0, 0.9278f, 0.2848f, 0.7874f, 1];
        float[] actual = ToFloats(Convert(PixelFormats.Bgr24, colors, PixelFormats.Gray32Float));
        Assert.All(Enumerable.Range(0, 8), i => Assert.Equal(expected[i], actual[i], 0.00001f));
    }

    [Fact]
    public void Convert_OfEveryGrayLevel_IsExact()
    {
        byte[] levels = Enumerable.Range(0, 256).Select(i => (byte)i).ToArray();
        foreach (PixelFormat format in new[] { PixelFormats.Gray16, PixelFormats.Gray32Float, PixelFormats.Bgra32, PixelFormats.Pbgra32, PixelFormats.Bgr101010, PixelFormats.Rgb48, PixelFormats.Prgba128Float })
        {
            Assert.Equal(levels, Convert(format, Convert(PixelFormats.Gray8, levels, format), PixelFormats.Gray8));
        }
    }

    public static TheoryData<string, byte[], string, byte[]> Conversions => new()
    {
        { "Bgra32", [255, 0, 0, 80], "Pbgra32", [80, 0, 0, 80] },
        { "Pbgra32", [80, 0, 0, 80], "Bgra32", [255, 0, 0, 80] },
        { "Pbgra32", [0, 0, 0, 0], "Bgra32", [0, 0, 0, 0] },
        { "Bgra32", [1, 2, 3, 80], "Rgb24", [3, 2, 1] },
        { "Pbgra32", [1, 2, 3, 80], "Bgr24", [1, 2, 3] }, // as it is, which is the picture on black
        { "Bgr32", [1, 2, 3, 80], "Bgra32", [1, 2, 3, 255] },
        { "Rgb24", [1, 2, 3], "Bgr24", [3, 2, 1] },
        { "Bgr24", [255, 0, 0], "Bgr555", [0x1F, 0x00] },
        { "Bgr24", [0, 0, 255], "Bgr565", [0x00, 0xF8] },
        { "Bgr565", [0xE0, 0x07], "Bgr24", [0, 255, 0] },
        { "Bgr24", [0, 0, 255], "Rgb48", [255, 255, 0, 0, 0, 0] },
        { "Rgba64", [128, 0, 128, 0, 128, 255, 128, 255], "Bgra32", [255, 0, 0, 255] },
        { "BlackWhite", [0b0100_0000], "Gray8", [0, 255, 0, 0, 0, 0, 0, 0] },
        { "Gray8", [0, 255, 255, 0, 255, 0, 0, 255], "BlackWhite", [0b0110_1001] },
        { "Gray8", [0, 85, 170, 255], "Gray2", [0b0001_1011] },
    };

    [Theory]
    [MemberData(nameof(Conversions))]
    public void Convert_BetweenFormats(string from, byte[] pixels, string to, byte[] expected)
    {
        static PixelFormat Format(string name) => (PixelFormat)typeof(PixelFormats).GetProperty(name)!.GetValue(null)!;

        Assert.Equal(expected, Convert(Format(from), pixels, Format(to)));
    }

    [Fact]
    public void Convert_ToFloats_GivesLinearLight()
    {
        // Wine's tests record these values of Windows: 0x3EFD over an alpha of 0x8080.
        byte[] source = [0xFD, 0x3E, 0, 0, 0, 0, 0x80, 0x80];
        float[] straight = ToFloats(Convert(PixelFormats.Prgba64, source, PixelFormats.Rgba128Float));
        float[] premultiplied = ToFloats(Convert(PixelFormats.Prgba64, source, PixelFormats.Prgba128Float));

        Assert.Equal(0.205065f, straight[0], 0.0001f);
        Assert.Equal(0.501961f, straight[3], 0.0001f);
        Assert.Equal(0.102935f, premultiplied[0], 0.0001f);
    }

    [Fact]
    public void Convert_BetweenFloats_KeepsValuesOutsideZeroToOne()
    {
        Assert.Equal(new float[] { 4, -1, 0.5f, 0.5f }, ToFloats(Convert(PixelFormats.Prgba128Float, Floats(2, -0.5f, 0.25f, 0.5f), PixelFormats.Rgba128Float)));
    }

    [Fact]
    public void Convert_ToAPalette_PicksItsColors_AndDithersOthers()
    {
        var palette = new BitmapPalette(new[] { Colors.Black, Colors.White, Colors.Red, Colors.Transparent });
        BitmapSource source = Source(4, 1, PixelFormats.Bgra32, [0, 0, 255, 255, 255, 255, 255, 255, 0, 0, 0, 255, 9, 9, 9, 10]);
        var converted = new FormatConvertedBitmap(source, PixelFormats.Indexed2, palette, 50);

        Assert.Equal(new byte[] { 0b10_01_00_11 }, Pixels(converted));
        Assert.Equal(4, converted.Palette.Colors.Count);

        // A quarter of the light in sRGB values gives a quarter of white pixels.
        var blackAndWhite = new BitmapPalette(new[] { Colors.Black, Colors.White });
        byte[] dithered = Pixels(new FormatConvertedBitmap(
            Source(64, 64, PixelFormats.Gray8, Enumerable.Repeat((byte)64, 64 * 64).ToArray()), PixelFormats.Indexed1, blackAndWhite, 0));
        int white = dithered.Sum(b => System.Numerics.BitOperations.PopCount(b));
        if (BitmapSource.UsesPortablePixelStorage)
        {
            Assert.InRange(white, 980, 1080);
        }

        Assert.ThrowsAny<ArgumentException>(() => new FormatConvertedBitmap(source, PixelFormats.Indexed8, null, 0));
        Assert.ThrowsAny<ArgumentException>(() => new FormatConvertedBitmap(source, PixelFormats.Indexed1, palette, 0));
    }

    [Fact]
    public void Convert_ToTheSameFormat_CopiesThePixels()
    {
        byte[] pixels = [1, 2, 3, 4];
        Assert.Equal(pixels, Convert(PixelFormats.Cmyk32, pixels, PixelFormats.Cmyk32));
        Assert.Equal(pixels, Convert(PixelFormats.Pbgra32, pixels, PixelFormats.Pbgra32));
    }

    // ---- BitmapPalette -----------------------------------------------------------------------------------------------------------------------

    [Fact]
    public void Palette_OfABitmapWithFewColors_HasExactlyThese()
    {
        var palette = new BitmapPalette(Source(4, 1, PixelFormats.Bgr24, [0, 0, 255, 0, 255, 0, 0, 0, 255, 9, 8, 7]), 4);

        Assert.Equal(3, palette.Colors.Distinct().Count());
        Assert.Contains(Colors.Red, palette.Colors);
        Assert.Contains(Colors.Lime, palette.Colors);
        Assert.Contains(Color.FromRgb(7, 8, 9), palette.Colors);
    }

    [Theory]
    [InlineData(2)]
    [InlineData(16)]
    [InlineData(255)]
    public void Palette_OfABitmapWithManyColors_RepresentsAllOfIt(int count)
    {
        // A gradient from black to blue over one from black to red: the first pixels alone say nothing about the rest.
        byte[] pixels = Enumerable.Range(0, 256 * 256)
            .SelectMany(i => i < 256 * 128 ? new byte[] { (byte)(i % 256), 0, (byte)(i / 256 / 2) } : [0, 0, (byte)(i % 256)]).ToArray();
        BitmapSource source = Source(256, 256, PixelFormats.Bgr24, pixels);
        var palette = new BitmapPalette(source, count);

        Assert.InRange(palette.Colors.Count, count / 2, count);
        Assert.All(palette.Colors, color => Assert.Equal(255, color.A));

        int distance = 0;
        for (int i = 0; i < pixels.Length; i += 3)
        {
            distance = Math.Max(distance, palette.Colors.Min(c => Math.Abs(c.B - pixels[i]) + Math.Abs(c.G - pixels[i + 1]) + Math.Abs(c.R - pixels[i + 2])));
        }

        Assert.InRange(distance, 0, count switch { 2 => 300, 16 => 80, _ => 30 });
    }

    [Fact]
    public void Palette_OfAnIndexedBitmap_HasTheColorsOfItsPalette()
    {
        if (!BitmapSource.UsesPortablePixelStorage)
        {
            return;
        }

        var source = new BitmapPalette(new[] { Colors.Red, Color.FromRgb(200, 100, 50) });
        var palette = new BitmapPalette(Source(2, 1, PixelFormats.Indexed1, [0b0100_0000], source), 256);

        Assert.Equal(source.Colors, palette.Colors);
    }

    [Fact]
    public void Palette_WorksForEveryFormat_AndIgnoresTransparentPixelsWhenItMustChoose()
    {
        byte[] gray = Enumerable.Range(0, 512).Select(i => (byte)(i / 2)).ToArray();
        Assert.Equal(128, new BitmapPalette(Source(256, 1, PixelFormats.Gray16, gray), 256).Colors.Distinct().Count() / 2);

        // Transparent green next to a ramp of opaque red.
        byte[] pixels = Enumerable.Range(0, 256).SelectMany(i => i < 128 ? new byte[] { 0, 255, (byte)i, 0 } : [0, 0, (byte)i, 255]).ToArray();
        Assert.All(new BitmapPalette(Source(256, 1, PixelFormats.Bgra32, pixels), 8).Colors, color => Assert.Equal(0, color.G));
    }

    // ---- Chains ------------------------------------------------------------------------------------------------------------------------------

    [Fact]
    public void Chains_Clones_And_FrozenBitmaps_KeepThePixels()
    {
        var cropped = new CroppedBitmap(Source(3, 1, PixelFormats.Bgr24, [9, 9, 9, 1, 2, 3, 4, 5, 6]), new Int32Rect(1, 0, 2, 1));
        var chain = new FormatConvertedBitmap(new TransformedBitmap(cropped, new RotateTransform(180)), PixelFormats.Bgra32, null, 0);
        byte[] expected = [4, 5, 6, 255, 1, 2, 3, 255];

        Assert.Equal(expected, Pixels(chain));
        Assert.Equal(expected, Pixels(chain.Clone()));
        Assert.Equal(expected, Pixels(new CachedBitmap(chain, BitmapCreateOptions.None, BitmapCacheOption.OnLoad)));
        Assert.Equal(expected, Pixels(new WriteableBitmap(chain)));
        Assert.Equal(expected, Pixels(BitmapFrame.Create(chain)));
        chain.Freeze();
        Assert.Equal(expected, Pixels(chain));
        Assert.Equal(expected, Pixels((BitmapSource)chain.GetAsFrozen()));
    }

    [Fact]
    public void BitmapImage_AppliesSourceRect_DecodeSize_AndRotation()
    {
        var encoder = new PngBitmapEncoder();
        byte[] pixels = Enumerable.Range(0, 4 * 2).SelectMany(i => new[] { (byte)(i % 4 / 2 * 100), (byte)(i / 4 * 100), (byte)0, (byte)255 }).ToArray();
        encoder.Frames.Add(BitmapFrame.Create(Source(4, 2, PixelFormats.Bgra32, pixels)));
        var stream = new MemoryStream();
        encoder.Save(stream);

        BitmapImage cropped = Load(image => image.SourceRect = new Int32Rect(2, 0, 2, 2));
        Assert.Equal((2, 2), (cropped.PixelWidth, cropped.PixelHeight));
        Assert.Equal(100, Pixels(cropped)[0]);

        BitmapImage small = Load(image => image.DecodePixelWidth = 2);
        Assert.Equal((2, 1), (small.PixelWidth, small.PixelHeight));
        Assert.Equal(new byte[] { 0, 50, 0, 255, 100, 50, 0, 255 }, Pixels(small));

        BitmapImage rotated = Load(image => image.Rotation = Rotation.Rotate90);
        Assert.Equal((2, 4), (rotated.PixelWidth, rotated.PixelHeight));
        Assert.Equal(new byte[] { 0, 100, 0, 255, 0, 0, 0, 255 }, Pixels(rotated)[..8]);

        BitmapImage Load(Action<BitmapImage> set)
        {
            stream.Position = 0;
            var image = new BitmapImage();
            image.BeginInit();
            image.CacheOption = BitmapCacheOption.OnLoad;
            image.StreamSource = stream;
            set(image);
            image.EndInit();
            return image;
        }
    }
}
