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

    [Theory]
    [InlineData("jpg", "/app1/ifd")]
    [InlineData("tiff", "/ifd")]
    public void PhotoMetadata_IsKept(string format, string root)
    {
        var metadata = new BitmapMetadata(format)
        {
            Title = "Caf\u00e9 \u5317\u4eac",
            Author = new(["First", "Second"]),
            Keywords = new(["a", "b"]),
            Comment = "Comment",
            Subject = "Subject",
            Rating = 4,
            Copyright = "Copyright",
            ApplicationName = "Test",
            CameraManufacturer = "Maker",
            CameraModel = "Model",
            DateTaken = "2024-02-03 04:05:06",
        };
        var values = new (string Query, object Value)[]
        {
            (root + "/{ushort=274}", (ushort)6),
            (root + "/exif/{ushort=33434}", 1UL | (250UL << 32)), // 1/250 s
            (root + "/exif/{ushort=37380}", -1L),
            (root + "/exif/{ushort=34855}", new ushort[] { 100, 200, 300 }),
            (root + "/gps/{ushort=1}", "N"),
            (root + "/gps/{ushort=2}", new ulong[] { 1, 2, 3 }),
            (root + "/gps/{ushort=0}", new byte[] { 2, 3, 0, 0 }),
        };
        foreach ((string query, object value) in values)
        {
            metadata.SetQuery(query, value);
        }

        metadata.SetQuery(root + "/exif/{ushort=36864}", new BitmapMetadataBlob("0232"u8.ToArray()));
        BitmapFrame frame = BitmapFrame.Create(Bitmap(3, 2, Distinct), null, metadata, null);
        BitmapFrame loaded = SaveAndDecode(CreateEncoder(format), frame).Frames[0];

        // What was read is written again.
        foreach (BitmapFrame saved in new[] { loaded, SaveAndDecode(CreateEncoder(format), loaded).Frames[0] })
        {
            var read = (BitmapMetadata)saved.Metadata;
            Assert.Equal(format, read.Format);
            Assert.Equal((metadata.Title, metadata.Comment, metadata.Subject), (read.Title, read.Comment, read.Subject));
            Assert.Equal("Caf\u00e9 \u5317\u4eac", read.Title);
            Assert.Equal(["First", "Second"], read.Author);
            Assert.Equal(["a", "b"], read.Keywords);
            Assert.Equal(4, read.Rating);
            Assert.Equal(("Copyright", "Test", "Maker", "Model"), (read.Copyright, read.ApplicationName, read.CameraManufacturer, read.CameraModel));
            Assert.Equal(new DateTime(2024, 2, 3, 4, 5, 6).ToString(), read.DateTaken);
            Assert.Equal("2024:02:03 04:05:06", read.GetQuery(root + "/exif/{ushort=36867}"));
            foreach ((string query, object value) in values)
            {
                Assert.Equal(value, read.GetQuery(query));
            }

            Assert.Equal("0232"u8.ToArray(), ((BitmapMetadataBlob)read.GetQuery(root + "/exif/{ushort=36864}")).GetBlobValue());
            Assert.Equal((3, 2), (saved.PixelWidth, saved.PixelHeight));
            if (format == "tiff")
            {
                Assert.Equal(Pixels(frame), Pixels(saved));
            }
        }
    }

    [Fact]
    public void PhotoMetadata_AcceptsTheSpellingsOfWic()
    {
        var metadata = new BitmapMetadata("jpg");
        metadata.SetQuery("/app1/{ushort=0}/{ushort=34665}/{ushort=36867}", "date");
        foreach (string query in new[] { "/app1/ifd/exif/{ushort=36867}", "/app1/ifd/exif:{uint=36867}", "/app1/ifd/exif/subifd:{uint=36867}", "/APP1/IFD/{ushort=34665}/{ushort=36867}" })
        {
            Assert.Equal("date", metadata.GetQuery(query));
            Assert.True(metadata.ContainsQuery(query));
        }

        metadata.RemoveQuery("/app1/ifd/exif:{uint=36867}");
        Assert.Empty(metadata);
        Assert.Null(metadata.Title);
        metadata.Title = "Title";
        metadata.RemoveQuery("System.Title");
        Assert.Empty(metadata);
        Assert.Throws<ArgumentException>(() => metadata.SetQuery("/app1/ifd/{ushort=270}", DateTime.Now));
        Assert.Throws<ArgumentException>(() => metadata.SetQuery("System.Title", 1));
    }

    [Fact]
    public void MetadataOfAnotherFormat_IsIgnored()
    {
        BitmapFrame frame = BitmapFrame.Create(Bitmap(2, 2, Distinct), null, new BitmapMetadata("tiff") { Title = "Title" }, null);
        Assert.Empty((BitmapMetadata)SaveAndDecode(new JpegBitmapEncoder(), frame).Frames[0].Metadata);
    }

    [Fact]
    public void TiffMetadata_DoesNotReplaceTheLayoutOfThePixels()
    {
        var metadata = new BitmapMetadata("tiff");
        foreach (int tag in new[] { 256, 258, 259, 273, 279, 284, 317, 322 })
        {
            metadata.SetQuery($"/ifd/{{ushort={tag}}}", (ushort)7);
        }

        BitmapSource source = Bitmap(3, 2, Distinct);
        Assert.Equal(Pixels(source), Pixels(SaveAndDecode(new TiffBitmapEncoder(), BitmapFrame.Create(source, null, metadata, null)).Frames[0]));
    }

    [Fact]
    public void ExifOfACamera_IsReadInBigEndianOrderAndGivesTheResolution()
    {
        byte[] exif = [.. "MM\0*"u8, 0, 0, 0, 8, 0, 4,
            0x01, 0x0F, 0, 2, 0, 0, 0, 3, (byte)'A', (byte)'b', 0, 0,
            0x01, 0x12, 0, 3, 0, 0, 0, 1, 0, 8, 0, 0,
            0x01, 0x1A, 0, 5, 0, 0, 0, 1, 0, 0, 0, 62,
            0x01, 0x1B, 0, 5, 0, 0, 0, 1, 0, 0, 0, 62,
            0, 0, 0, 0, 0, 0, 0, 144, 0, 0, 0, 1];
        BitmapFrame frame = DecodeWithExif(exif);
        var metadata = (BitmapMetadata)frame.Metadata;
        Assert.Equal("Ab", metadata.CameraManufacturer);
        Assert.Equal((ushort)8, metadata.GetQuery("System.Photo.Orientation"));
        Assert.Equal((144.0, 144.0), (frame.DpiX, frame.DpiY));
    }

    [Fact]
    public void DamagedExif_DoesNotKeepTheImageFromBeingShown()
    {
        var metadata = new BitmapMetadata("jpg") { Title = "A title of some length", DateTaken = "2024-02-03" };
        using var stream = new MemoryStream();
        var encoder = new JpegBitmapEncoder { Frames = { BitmapFrame.Create(Bitmap(2, 2, Distinct), null, metadata, null) } };
        encoder.Save(stream);
        byte[] file = stream.ToArray();
        int length = ((file[22] << 8) | file[23]) - 8;
        byte[] exif = file[30..(30 + length)];
        Assert.Equal("II*\0"u8.ToArray(), exif[..4]);
        for (int i = 0; i <= length; i++)
        {
            Assert.Equal(2, DecodeWithExif(exif[..i]).PixelWidth);
            foreach (byte value in new byte[] { 0, 1, 0xFF })
            {
                byte[] damaged = [.. exif];
                damaged[Math.Min(i, length - 1)] = value;
                var read = (BitmapMetadata)DecodeWithExif(damaged).Metadata;
                _ = (read.Title, read.DateTaken, read.Author, read.Rating);
            }
        }
    }

    // A JPEG file without a JFIF header.
    private static BitmapFrame DecodeWithExif(byte[] exif)
    {
        using var stream = new MemoryStream();
        var encoder = new JpegBitmapEncoder { Frames = { BitmapFrame.Create(Bitmap(2, 2, Distinct)) } };
        encoder.Save(stream);
        int length = exif.Length + 8;
        byte[] file = [0xFF, 0xD8, 0xFF, 0xE1, (byte)(length >> 8), (byte)length, .. "Exif\0\0"u8, .. exif, .. stream.ToArray().AsSpan(20)];
        return BitmapDecoder.Create(new MemoryStream(file), BitmapCreateOptions.None, BitmapCacheOption.OnLoad).Frames[0];
    }

    private static BitmapEncoder CreateEncoder(string format) => format == "tiff" ? new TiffBitmapEncoder() : new JpegBitmapEncoder();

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
