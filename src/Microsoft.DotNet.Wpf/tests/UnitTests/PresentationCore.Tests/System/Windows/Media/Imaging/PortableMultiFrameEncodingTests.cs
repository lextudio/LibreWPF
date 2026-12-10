// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

namespace System.Windows.Media.Imaging;

// Saves GIF and TIFF files, PNG texts and codec descriptions, and reads them back.
public sealed class PortableMultiFrameEncodingTests
{
    private static BitmapSource Bitmap(int width, int height, Func<int, int, Color> color, double dpi = 96)
    {
        byte[] pixels = new byte[width * height * 4];
        for (int i = 0; i < width * height; i++)
        {
            Color c = color(i % width, i / width);
            new[] { c.B, c.G, c.R, c.A }.CopyTo(pixels, i * 4);
        }

        return BitmapSource.Create(width, height, dpi, dpi, PixelFormats.Bgra32, null, pixels, width * 4);
    }

    private static BitmapDecoder SaveAndDecode(BitmapEncoder encoder, params BitmapSource[] sources)
    {
        foreach (BitmapSource source in sources)
        {
            encoder.Frames.Add(source as BitmapFrame ?? BitmapFrame.Create(source));
        }

        // The file does not start at the start of the stream, which its offsets must not depend on.
        var stream = new MemoryStream();
        stream.Write([1, 2, 3]);
        encoder.Save(stream);
        var copy = new MemoryStream(stream.ToArray()[3..]);
        return BitmapDecoder.Create(copy, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad);
    }

    private static byte[] Pixels(BitmapSource source)
    {
        var converted = new FormatConvertedBitmap(source, PixelFormats.Bgra32, null, 0);
        byte[] pixels = new byte[converted.PixelWidth * converted.PixelHeight * 4];
        converted.CopyPixels(pixels, converted.PixelWidth * 4, 0);
        return pixels;
    }

    private static Color Distinct(int x, int y) => Color.FromRgb((byte)(x * 16), (byte)(y * 16), (byte)(x ^ y));

    [Theory]
    [InlineData(1, 1)]
    [InlineData(2, 1)]
    [InlineData(3, 5)]
    [InlineData(16, 16)]
    [InlineData(300, 200)]
    public void GifKeepsUpTo256Colors(int width, int height)
    {
        BitmapSource source = Bitmap(width, height, (x, y) => Distinct((x * 7 + y) % 16, (x + y * y) % 16));
        BitmapDecoder decoder = SaveAndDecode(new GifBitmapEncoder(), source);
        Assert.Equal(Pixels(source), Pixels(Assert.Single(decoder.Frames)));
    }

    [Fact]
    public void GifOfNoise_FillsTheCodeTableMoreThanOnce()
    {
        var random = new Random(7);
        BitmapSource source = Bitmap(400, 300, (_, _) => Distinct(random.Next(16), random.Next(16)));
        Assert.Equal(Pixels(source), Pixels(SaveAndDecode(new GifBitmapEncoder(), source).Frames[0]));
    }

    [Fact]
    public void GifOfManyColors_IsCloseToTheSource()
    {
        BitmapSource source = Bitmap(128, 128, (x, y) => Color.FromRgb((byte)(x * 2), (byte)(y * 2), 128));
        byte[] expected = Pixels(source), actual = Pixels(SaveAndDecode(new GifBitmapEncoder(), source).Frames[0]);
        double error = 0;
        for (int i = 0; i < expected.Length; i++)
        {
            error += Math.Abs(expected[i] - actual[i]);
        }

        Assert.InRange(error / expected.Length, 0, 8);
    }

    [Fact]
    public void GifFrames_KeepTheirOwnPixelsAndTransparency()
    {
        BitmapSource first = Bitmap(4, 4, (x, y) => Distinct(x, y));
        BitmapSource second = Bitmap(4, 4, (x, _) => x < 2 ? Colors.Red : Color.FromArgb(0, 0, 0, 0));
        BitmapDecoder decoder = SaveAndDecode(new GifBitmapEncoder(), first, second, first);
        Assert.Equal(3, decoder.Frames.Count);
        Assert.Equal(Pixels(first), Pixels(decoder.Frames[0]));
        Assert.Equal(Pixels(first), Pixels(decoder.Frames[2]));
        byte[] pixels = Pixels(decoder.Frames[1]);
        for (int i = 0; i < 16; i++)
        {
            Assert.Equal(i % 4 < 2 ? 255 : 0, pixels[(i * 4) + 3]);
            Assert.True(i % 4 >= 2 || pixels[(i * 4) + 2] == 255);
        }
    }

    [Fact]
    public void TiffPages_KeepPixelsAlphaAndResolution()
    {
        BitmapSource first = Bitmap(5, 3, (x, y) => Color.FromArgb((byte)(x * 60), (byte)(y * 90), 7, 200), 144);
        BitmapSource second = new FormatConvertedBitmap(Bitmap(7, 2, Distinct), PixelFormats.Bgr24, null, 0);
        BitmapDecoder decoder = SaveAndDecode(new TiffBitmapEncoder(), first, second);
        Assert.Equal(2, decoder.Frames.Count);
        Assert.Equal(Pixels(first), Pixels(decoder.Frames[0]));
        Assert.Equal(144, decoder.Frames[0].DpiX, 2);
        Assert.Equal(Pixels(second), Pixels(decoder.Frames[1]));
        Assert.Equal(96, decoder.Frames[1].DpiY, 2);
    }

    [Theory]
    [InlineData(1, 255)]
    [InlineData(4, 255)]
    [InlineData(8, 255)]
    [InlineData(4, 100)]
    public void TiffKeepsTheColorsOfAnIndexedBitmap(int bits, byte alpha)
    {
        PixelFormat format = bits switch { 1 => PixelFormats.Indexed1, 4 => PixelFormats.Indexed4, _ => PixelFormats.Indexed8 };
        var palette = new BitmapPalette([Color.FromArgb(alpha, 10, 20, 30), Color.FromRgb(200, 100, 50)]);
        int stride = ((9 * bits) + 7) / 8;
        byte[] pixels = new byte[stride * 2];
        pixels[0] = 1;
        pixels[stride] = (byte)(1 << (8 - bits));
        BitmapSource source = BitmapSource.Create(9, 2, 96, 96, format, palette, pixels, stride);
        Assert.Equal(Pixels(source), Pixels(SaveAndDecode(new TiffBitmapEncoder(), source).Frames[0]));
    }

    [Fact]
    public void TiffKeepsAGrayBitmap()
    {
        BitmapSource source = BitmapSource.Create(3, 1, 96, 96, PixelFormats.Gray8, null, new byte[] { 0, 99, 255 }, 3);
        Assert.Equal(Pixels(source), Pixels(SaveAndDecode(new TiffBitmapEncoder(), source).Frames[0]));
    }

    [Fact]
    public void PngKeepsTexts()
    {
        var metadata = new BitmapMetadata("png");
        Assert.Equal("png", metadata.Format);
        metadata.SetQuery("/tEXt/{str=Title}", "Caf\u00e9");
        metadata.SetQuery("/tEXt/{str=Comment}", "Second");
        BitmapFrame frame = BitmapFrame.Create(Bitmap(2, 2, Distinct), null, metadata, null);
        var read = (BitmapMetadata)SaveAndDecode(new PngBitmapEncoder(), frame).Frames[0].Metadata;
        Assert.Equal("Caf\u00e9", read.GetQuery("/tEXt/{str=Title}"));
        Assert.Equal("Second", read.GetQuery("/tEXt/{str=Comment}"));
    }

    [Fact]
    public void CodecInfo_NamesTheMimeTypeFirst()
    {
        BitmapSource source = Bitmap(2, 2, Distinct);
        foreach ((BitmapEncoder encoder, string mimeType, string extension) in new (BitmapEncoder, string, string)[]
        {
            (new BmpBitmapEncoder(), "image/bmp", ".bmp"), (new PngBitmapEncoder(), "image/png", ".png"),
            (new JpegBitmapEncoder(), "image/jpeg", ".jpg"), (new GifBitmapEncoder(), "image/gif", ".gif"),
            (new TiffBitmapEncoder(), "image/tiff", ".tif"),
        })
        {
            BitmapDecoder decoder = SaveAndDecode(encoder, source);
            foreach (BitmapCodecInfo info in new[] { encoder.CodecInfo, decoder.CodecInfo })
            {
                Assert.Equal(mimeType, info.MimeTypes.Split(',')[0]);
                Assert.Contains(extension, info.FileExtensions);
                Assert.False(string.IsNullOrEmpty(info.FriendlyName));
            }

            Assert.NotNull(decoder.Frames[0].Decoder ?? decoder);
        }
    }
}
