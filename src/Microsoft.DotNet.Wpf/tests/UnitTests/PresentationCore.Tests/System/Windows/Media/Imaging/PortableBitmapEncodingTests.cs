// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

namespace System.Windows.Media.Imaging;

// Run in separate processes with LIBREWPF_TEST_MEDIA_BACKEND=Portable and
// WindowsMil. Selection is frozen by the shared test module before WPF startup.
public sealed class PortableBitmapEncodingTests
{
    [Fact]
    public void IndexedFramePreservesOwnedPixelsPaletteDpiAndCloneState()
    {
        Color[] colors = [Colors.Black, Colors.Red, Colors.Green, Colors.White];
        var palette = new BitmapPalette(colors);
        colors[0] = Colors.Blue;
        Assert.Equal(Colors.Black, palette.Colors[0]);

        byte[] pixels = [0, 1, 99, 99, 2, 3, 99, 99];
        var source = new WriteableBitmap(BitmapSource.Create(
            2, 2, 144, 192, PixelFormats.Indexed8, palette, pixels, 4));
        var frame = BitmapFrame.Create(source);
        var clone = frame.Clone();
        var currentClone = frame.CloneCurrentValue();
        Assert.Equal(BitmapSource.UsesPortablePixelStorage, frame._managedPixelBuffer != null);
        if (BitmapSource.UsesPortablePixelStorage)
        {
            Assert.NotSame(source._managedPixelBuffer, frame._managedPixelBuffer);
            Assert.NotSame(frame._managedPixelBuffer, clone._managedPixelBuffer);
            Assert.NotSame(frame._managedPixelBuffer, currentClone._managedPixelBuffer);
            Assert.Same(palette, BitmapPalette.CreateFromBitmapSource(frame));
            var copiedPalette = new BitmapPalette(frame, 3);
            Assert.Equal(new[] { Colors.Black, Colors.Red, Colors.Green }, copiedPalette.Colors);
            Assert.Throws<PlatformNotSupportedException>(() => palette.InternalPalette);
            Assert.Throws<PlatformNotSupportedException>(() => BitmapPalette.CreateInternalPalette());

            // Portable frames own a snapshot, not the source's mutable storage.
            source.WritePixels(new Int32Rect(0, 0, 1, 1), new byte[] { 3 }, 1, 0);
        }
        else
        {
            Assert.False(palette.InternalPalette.IsInvalid);
        }

        foreach (BitmapSource copy in new BitmapSource[] { frame, clone, currentClone })
        {
            Assert.Equal(PixelFormats.Indexed8, copy.Format);
            Assert.Equal(144, copy.DpiX);
            Assert.Equal(192, copy.DpiY);
            Assert.Equal(palette.Colors, copy.Palette.Colors);
            byte[] output = new byte[4];
            copy.CopyPixels(output, 2, 0);
            Assert.Equal(new byte[] { 0, 1, 2, 3 }, output);
            copy.Freeze();
            Assert.True(copy.IsFrozen);
        }
    }

    [Fact]
    public void PackageImagingPathSavesAndDecodesIndexedBmp()
    {
        var palette = new BitmapPalette(new[] { Colors.Black, Colors.Red, Colors.Green, Colors.White });
        byte[] pixels = [0, 1, 2, 3];
        var source = BitmapSource.Create(2, 2, 144, 192, PixelFormats.Indexed8, palette, pixels, 2);
        var encoder = new BmpBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(source));
        using var stream = new MemoryStream();
        encoder.Save(stream);
        byte[] encoded = stream.ToArray();
        Assert.Equal((byte)'B', encoded[0]);
        Assert.Equal((byte)'M', encoded[1]);
        long savedLength = stream.Length;
        Assert.Throws<InvalidOperationException>(() => encoder.Save(stream));
        Assert.Equal(savedLength, stream.Length);

        stream.Position = 0;
        var decoded = new BmpBitmapDecoder(stream, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad).Frames[0];
        stream.Dispose();
        Assert.Equal(BitmapSource.UsesPortablePixelStorage, decoded._managedPixelBuffer != null);
        Assert.Equal(2, decoded.PixelWidth);
        Assert.Equal(2, decoded.PixelHeight);
        Assert.InRange(Math.Abs(decoded.DpiX - 144), 0, 0.03);
        Assert.InRange(Math.Abs(decoded.DpiY - 192), 0, 0.03);
        Assert.Equal(PixelFormats.Indexed8, decoded.Format);
        byte[] actual = new byte[4];
        decoded.CopyPixels(actual, 2, 0);
        Assert.Equal(pixels, actual);
        for (int i = 0; i < palette.Colors.Count; i++)
        {
            Assert.Equal(palette.Colors[i], decoded.Palette.Colors[i]);
        }
    }

    [Fact]
    public void PortablePaletteAnalysisAndUnsupportedCodecAdmissionStayManaged()
    {
        if (!BitmapSource.UsesPortablePixelStorage)
        {
            return; // WIC palette ordering/quantization is a separate native contract.
        }

        byte[] pixels = [1, 2, 3, 255, 4, 5, 6, 255];
        var source = BitmapSource.Create(2, 1, 96, 96, PixelFormats.Bgra32, null, pixels, 8);
        var palette = new BitmapPalette(source, 2);
        Assert.Equal(new[] { Color.FromRgb(3, 2, 1), Color.FromRgb(6, 5, 4) }, palette.Colors);
        Assert.Equal(4, BitmapPalettes.Gray4.Colors.Count);
        Assert.Equal(Color.FromRgb(85, 85, 85), BitmapPalettes.Gray4.Colors[1]);
        Assert.Equal(216, BitmapPalettes.WebPalette.Colors.Count);
        Assert.Throws<PlatformNotSupportedException>(() => BitmapPalettes.Gray4.InternalPalette);

        var missingPixels = new BitmapImage();
        Assert.Throws<PlatformNotSupportedException>(() => BitmapFrame.Create(missingPixels, null, null, null));
        Assert.Throws<PlatformNotSupportedException>(() => new BitmapPalette(missingPixels, 2));

        BitmapEncoder[] unsupported = [new GifBitmapEncoder(), new TiffBitmapEncoder()];
        foreach (BitmapEncoder encoder in unsupported)
        {
            encoder.Frames.Add(BitmapFrame.Create(source));
            using var stream = new MemoryStream();
            Assert.Throws<PlatformNotSupportedException>(() => encoder.Save(stream));
            Assert.Equal(0, stream.Length);
            Assert.Throws<PlatformNotSupportedException>(() => encoder.CodecInfo);
        }
        Assert.Throws<PlatformNotSupportedException>(() => new BmpBitmapEncoder().CodecInfo);
    }

    // ---- PNG and JPEG: these cases hold for WIC too ------------------------------------------------------------------------------------------

    private static BitmapFrame SaveAndDecode(BitmapEncoder encoder, BitmapSource source)
    {
        encoder.Frames.Add(BitmapFrame.Create(source));
        var stream = new MemoryStream();
        encoder.Save(stream);
        stream.Position = 0;
        return BitmapDecoder.Create(stream, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad).Frames[0];
    }

    // Width 13 and height 11 leave partial bytes, partial JPEG blocks and uneven passes of an interlaced PNG.
    private static byte[] Pattern(int width, int height, Func<int, int, (int B, int G, int R, int A)> color)
    {
        byte[] pixels = new byte[width * height * 4];
        for (int y = 0; y < height; y++)
        {
            for (int x = 0; x < width; x++)
            {
                var (b, g, r, a) = color(x, y);
                new[] { (byte)b, (byte)g, (byte)r, (byte)a }.CopyTo(pixels, ((y * width) + x) * 4);
            }
        }

        return pixels;
    }

    private static byte[] Pixels(BitmapSource source)
    {
        int stride = ((source.PixelWidth * source.Format.BitsPerPixel) + 7) / 8;
        byte[] pixels = new byte[stride * source.PixelHeight];
        source.CopyPixels(pixels, stride, 0);
        return pixels;
    }

    [Theory]
    [InlineData(PngInterlaceOption.Default)]
    [InlineData(PngInterlaceOption.Off)]
    [InlineData(PngInterlaceOption.On)]
    public void PngKeepsColorsAlphaAndResolution(PngInterlaceOption interlace)
    {
        byte[] pixels = Pattern(13, 11, (x, y) => (x * 19, y * 23, (x * y) % 256, 255 - (x * 7)));
        BitmapSource source = BitmapSource.Create(13, 11, 144, 192, PixelFormats.Bgra32, null, pixels, 13 * 4);

        BitmapFrame decoded = SaveAndDecode(new PngBitmapEncoder { Interlace = interlace }, source);

        Assert.Equal(13, decoded.PixelWidth);
        Assert.Equal(11, decoded.PixelHeight);
        Assert.Equal(PixelFormats.Bgra32, decoded.Format);
        Assert.Equal(pixels, Pixels(decoded));
        Assert.InRange(Math.Abs(decoded.DpiX - 144), 0, 0.03);
        Assert.InRange(Math.Abs(decoded.DpiY - 192), 0, 0.03);
    }

    [Fact]
    public void PngOfARenderTargetFormat_StoresStraightAlpha()
    {
        // Half-transparent red is (0, 0, 128, 128) premultiplied; PNG stores the color itself.
        BitmapSource source = BitmapSource.Create(2, 1, 96, 96, PixelFormats.Pbgra32, null, new byte[] { 0, 0, 128, 128, 0, 0, 0, 0 }, 8);

        BitmapFrame decoded = SaveAndDecode(new PngBitmapEncoder(), source);

        Assert.Equal(PixelFormats.Bgra32, decoded.Format);
        Assert.Equal(new byte[] { 0, 0, 255, 128, 0, 0, 0, 0 }, Pixels(decoded));
    }

    public static TheoryData<string, byte[], byte[]> PortableFormats => new()
    {
        // format, the two source pixels, the decoded Bgra32 pixels
        { "BlackWhite", [0b0100_0000], [0, 0, 0, 255, 255, 255, 255, 255] },
        { "Gray2", [0b0110_0000], [85, 85, 85, 255, 170, 170, 170, 255] },
        { "Gray4", [0x1E], [17, 17, 17, 255, 238, 238, 238, 255] },
        { "Gray8", [7, 200], [7, 7, 7, 255, 200, 200, 200, 255] },
        { "Gray16", [0x34, 0x12, 0xFF, 0xFF], [0x12, 0x12, 0x12, 255, 255, 255, 255, 255] },
        { "Bgr555", [0x1F, 0x00, 0x00, 0x7C], [255, 0, 0, 255, 0, 0, 255, 255] },
        { "Bgr565", [0xE0, 0x07, 0x00, 0xF8], [0, 255, 0, 255, 0, 0, 255, 255] },
        { "Bgr24", [1, 2, 3, 4, 5, 6], [1, 2, 3, 255, 4, 5, 6, 255] },
        { "Rgb24", [1, 2, 3, 4, 5, 6], [3, 2, 1, 255, 6, 5, 4, 255] },
        { "Bgr32", [1, 2, 3, 0, 4, 5, 6, 9], [1, 2, 3, 255, 4, 5, 6, 255] },
        { "Bgr101010", [0xFF, 0x03, 0, 0, 0, 0, 0xF0, 0x3F], [255, 0, 0, 255, 0, 0, 255, 255] },
        { "Rgb48", [0, 1, 0, 2, 0, 3, 0, 4, 0, 5, 0, 6], [3, 2, 1, 255, 6, 5, 4, 255] },
        { "Rgba64", [0, 1, 0, 2, 0, 3, 0, 4, 0, 5, 0, 6, 0, 7, 0, 8], [3, 2, 1, 4, 7, 6, 5, 8] },
        { "Rgb128Float", [0, 0, 128, 63, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 64, 0, 0, 128, 191, 0, 0, 128, 63, 0, 0, 0, 0], [0, 0, 255, 255, 255, 0, 255, 255] },
    };

    [Theory]
    [MemberData(nameof(PortableFormats))]
    public void PngSavesEveryRgbAndGrayFormat(string format, byte[] pixels, byte[] expected)
    {
        if (!BitmapSource.UsesPortablePixelStorage)
        {
            return; // The portable decoder always returns Bgra32; WIC keeps the depth of the file.
        }

        var pixelFormat = (PixelFormat)typeof(PixelFormats).GetProperty(format)!.GetValue(null)!;
        BitmapSource source = BitmapSource.Create(2, 1, 96, 96, pixelFormat, null, pixels, pixels.Length);

        Assert.Equal(expected, Pixels(SaveAndDecode(new PngBitmapEncoder(), source)));
        Assert.Equal(expected, Pixels(SaveAndDecode(new PngBitmapEncoder { Interlace = PngInterlaceOption.On }, source)));
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(4)]
    [InlineData(8)]
    public void PngKeepsThePaletteOfAnIndexedBitmap(int bits)
    {
        if (!BitmapSource.UsesPortablePixelStorage)
        {
            return;
        }

        var palette = new BitmapPalette(new[] { Color.FromArgb(0, 9, 8, 7), Colors.Red });
        PixelFormat format = bits switch { 1 => PixelFormats.Indexed1, 2 => PixelFormats.Indexed2, 4 => PixelFormats.Indexed4, _ => PixelFormats.Indexed8 };
        byte[] pixels = bits == 8 ? [0, 1] : [(byte)(1 << (8 - (2 * bits)))];
        BitmapSource source = BitmapSource.Create(2, 1, 96, 96, format, palette, pixels, pixels.Length);

        Assert.Equal(new byte[] { 7, 8, 9, 0, 0, 0, 255, 255 }, Pixels(SaveAndDecode(new PngBitmapEncoder { Interlace = PngInterlaceOption.On }, source)));
    }

    [Fact]
    public void AnUnsupportedFormat_WritesNothing()
    {
        if (!BitmapSource.UsesPortablePixelStorage)
        {
            return;
        }

        BitmapSource source = BitmapSource.Create(1, 1, 96, 96, PixelFormats.Cmyk32, null, new byte[4], 4);
        foreach (BitmapEncoder encoder in new BitmapEncoder[] { new PngBitmapEncoder(), new JpegBitmapEncoder() })
        {
            encoder.Frames.Add(BitmapFrame.Create(source));
            using var stream = new MemoryStream();
            Assert.Throws<NotSupportedException>(() => encoder.Save(stream));
            Assert.Equal(0, stream.Length);
        }
    }

    private static int MaximumDifference(byte[] expected, byte[] actual, int pixelSize)
    {
        Assert.Equal(expected.Length / 4, actual.Length / pixelSize);
        int difference = 0;
        for (int i = 0; i < expected.Length / 4; i++)
        {
            for (int channel = 0; channel < 3; channel++)
            {
                difference = Math.Max(difference, Math.Abs(expected[(i * 4) + channel] - actual[(i * pixelSize) + channel]));
            }
        }

        return difference;
    }

    [Fact]
    public void JpegIsCloseToTheSource_AndSmallerWithALowerQuality()
    {
        byte[] pixels = Pattern(61, 43, (x, y) => (x * 4, y * 5, 255 - (x * 2) - (y * 2), 255));
        BitmapSource source = BitmapSource.Create(61, 43, 144, 192, PixelFormats.Bgra32, null, pixels, 61 * 4);
        long[] lengths = new long[3];
        int[] qualities = [100, 75, 5];
        for (int i = 0; i < qualities.Length; i++)
        {
            var encoder = new JpegBitmapEncoder { QualityLevel = qualities[i] };
            encoder.Frames.Add(BitmapFrame.Create(source));
            using var stream = new MemoryStream();
            encoder.Save(stream);
            lengths[i] = stream.Length;
        }

        BitmapFrame decoded = SaveAndDecode(new JpegBitmapEncoder { QualityLevel = 100 }, source);

        Assert.True(lengths[0] > lengths[1] && lengths[1] > lengths[2]);
        Assert.Equal(61, decoded.PixelWidth);
        Assert.Equal(43, decoded.PixelHeight);
        Assert.Equal(144, decoded.DpiX);
        Assert.Equal(192, decoded.DpiY);
        Assert.InRange(MaximumDifference(pixels, Pixels(decoded), decoded.Format.BitsPerPixel / 8), 0, 8);
    }

    [Fact]
    public void JpegOfNoise_UsesEveryKindOfCode()
    {
        // Hard edges and noise give large coefficients, long runs of zeros and 0xFF bytes in the data.
        var random = new Random(1);
        byte[] pixels = Pattern(64, 64, (x, y) => y < 32 ? (random.Next(256), random.Next(256), random.Next(256), 255) : x % 8 == 7 && y % 8 == 7 ? (255, 255, 255, 255) : (0, 0, 0, 255));
        BitmapSource source = BitmapSource.Create(64, 64, 96, 96, PixelFormats.Bgra32, null, pixels, 64 * 4);

        BitmapFrame decoded = SaveAndDecode(new JpegBitmapEncoder { QualityLevel = 100 }, source);

        if (BitmapSource.UsesPortablePixelStorage) // WIC halves the chroma resolution.
        {
            Assert.InRange(MaximumDifference(pixels, Pixels(decoded), 4), 0, 8);
        }
    }

    [Fact]
    public void JpegOfAGrayBitmap_HasOneComponent()
    {
        byte[] pixels = [0, 60, 120, 180, 240, 255, 30, 90];
        var encoder = new JpegBitmapEncoder { QualityLevel = 100 };
        encoder.Frames.Add(BitmapFrame.Create(BitmapSource.Create(8, 1, 96, 96, PixelFormats.Gray8, null, pixels, 8)));
        using var stream = new MemoryStream();
        encoder.Save(stream);
        byte[] encoded = stream.ToArray();
        int frame = encoded.AsSpan().IndexOf(new byte[] { 0xFF, 0xC0 });

        Assert.Equal(1, encoded[frame + 9]);
        stream.Position = 0;
        byte[] decoded = Pixels(BitmapDecoder.Create(stream, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad).Frames[0]);
        int pixelSize = decoded.Length / 8;
        for (int i = 0; i < pixels.Length; i++)
        {
            Assert.InRange(Math.Abs(pixels[i] - decoded[i * pixelSize]), 0, 3);
        }
    }

    [Theory]
    [InlineData(Rotation.Rotate0, false, false, "ABCD")]
    [InlineData(Rotation.Rotate90, false, false, "CADB")]
    [InlineData(Rotation.Rotate180, false, false, "DCBA")]
    [InlineData(Rotation.Rotate270, false, false, "BDAC")]
    [InlineData(Rotation.Rotate0, true, false, "BADC")]
    [InlineData(Rotation.Rotate0, false, true, "CDAB")]
    [InlineData(Rotation.Rotate90, true, false, "DBCA")]
    public void JpegAppliesRotationAndFlip(Rotation rotation, bool flipHorizontal, bool flipVertical, string corners)
    {
        // Four gray quarters of 16 x 8 pixels: A B over C D.
        byte[] levels = [0, 80, 160, 240];
        byte[] pixels = Pattern(32, 16, (x, y) => { int v = levels[(x / 16) + (y / 8 * 2)]; return (v, v, v, 255); });
        BitmapSource source = BitmapSource.Create(32, 16, 96, 96, PixelFormats.Bgra32, null, pixels, 32 * 4);
        var encoder = new JpegBitmapEncoder { QualityLevel = 100, Rotation = rotation, FlipHorizontal = flipHorizontal, FlipVertical = flipVertical };

        BitmapFrame decoded = SaveAndDecode(encoder, source);

        bool swapped = rotation is Rotation.Rotate90 or Rotation.Rotate270;
        Assert.Equal(swapped ? 16 : 32, decoded.PixelWidth);
        Assert.Equal(swapped ? 32 : 16, decoded.PixelHeight);
        byte[] actual = Pixels(decoded);
        int pixelSize = decoded.Format.BitsPerPixel / 8;
        for (int corner = 0; corner < 4; corner++)
        {
            int x = (corner % 2 == 0 ? 1 : 3) * decoded.PixelWidth / 4, y = (corner / 2 == 0 ? 1 : 3) * decoded.PixelHeight / 4;
            Assert.InRange(Math.Abs(levels[corners[corner] - 'A'] - actual[((y * decoded.PixelWidth) + x) * pixelSize]), 0, 4);
        }
    }

    [Fact]
    public void SavingDoesNotCloseTheStream_AndOneEncoderSavesOnce()
    {
        BitmapSource source = BitmapSource.Create(1, 1, 96, 96, PixelFormats.Bgra32, null, new byte[] { 1, 2, 3, 255 }, 4);
        foreach (BitmapEncoder encoder in new BitmapEncoder[] { new PngBitmapEncoder(), new JpegBitmapEncoder() })
        {
            encoder.Frames.Add(BitmapFrame.Create(source));
            using var stream = new MemoryStream();
            encoder.Save(stream);
            Assert.True(stream.CanWrite);
            Assert.Throws<InvalidOperationException>(() => encoder.Save(stream));
        }
    }
}
