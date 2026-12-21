using System.Buffers.Binary;
using System.IO;
using System.IO.Compression;

namespace System.Windows.Media.ProGPU;

/// <summary>Writes 8-bit RGBA pixels as a PNG without WIC, which exists only on Windows.</summary>
internal static class PngImage
{
    private static readonly uint[] s_crcTable = CreateCrcTable();

    public static byte[] Encode(ReadOnlySpan<byte> rgba, int width, int height)
    {
        int stride = checked(width * 4);
        if (rgba.Length != checked(stride * height))
        {
            throw new ArgumentException("The pixel count does not match the size.", nameof(rgba));
        }

        using var data = new MemoryStream();
        using (var zlib = new ZLibStream(data, CompressionLevel.Fastest, leaveOpen: true))
        {
            for (int y = 0; y < height; y++)
            {
                zlib.WriteByte(0); // No row filter.
                zlib.Write(rgba.Slice(y * stride, stride));
            }
        }

        Span<byte> header = stackalloc byte[13];
        BinaryPrimitives.WriteInt32BigEndian(header, width);
        BinaryPrimitives.WriteInt32BigEndian(header[4..], height);
        header[8] = 8; // Bits per channel.
        header[9] = 6; // RGBA.
        header[10..].Clear();

        using var png = new MemoryStream();
        png.Write([0x89, (byte)'P', (byte)'N', (byte)'G', 0x0D, 0x0A, 0x1A, 0x0A]);
        WriteChunk(png, "IHDR"u8, header);
        WriteChunk(png, "IDAT"u8, data.GetBuffer().AsSpan(0, (int)data.Length));
        WriteChunk(png, "IEND"u8, []);
        return png.ToArray();
    }

    /// <summary>Converts premultiplied pixels in place to the straight alpha that PNG uses.</summary>
    public static void ConvertPremultipliedToRgba(Span<byte> pixels, bool swapRedAndBlue)
    {
        for (int i = 0; i + 3 < pixels.Length; i += 4)
        {
            if (swapRedAndBlue)
            {
                (pixels[i], pixels[i + 2]) = (pixels[i + 2], pixels[i]);
            }

            int alpha = pixels[i + 3];
            if (alpha is 0 or 255)
            {
                continue;
            }

            for (int channel = i; channel < i + 3; channel++)
            {
                pixels[channel] = (byte)Math.Min(255, (pixels[channel] * 255 + alpha / 2) / alpha);
            }
        }
    }

    private static void WriteChunk(Stream stream, ReadOnlySpan<byte> type, ReadOnlySpan<byte> data)
    {
        Span<byte> number = stackalloc byte[4];
        BinaryPrimitives.WriteInt32BigEndian(number, data.Length);
        stream.Write(number);
        stream.Write(type);
        stream.Write(data);
        BinaryPrimitives.WriteUInt32BigEndian(number, ~Crc(data, Crc(type, uint.MaxValue)));
        stream.Write(number);
    }

    private static uint Crc(ReadOnlySpan<byte> data, uint crc)
    {
        foreach (byte value in data)
        {
            crc = s_crcTable[(crc ^ value) & 0xFF] ^ (crc >> 8);
        }

        return crc;
    }

    private static uint[] CreateCrcTable()
    {
        var table = new uint[256];
        for (uint i = 0; i < table.Length; i++)
        {
            uint value = i;
            for (int bit = 0; bit < 8; bit++)
            {
                value = (value & 1) != 0 ? 0xEDB88320u ^ (value >> 1) : value >> 1;
            }

            table[i] = value;
        }

        return table;
    }
}
