// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using System.Buffers.Binary;
using System.IO;
using System.IO.Compression;
using System.Text;
using MS.Internal;

namespace System.Windows.Media.Imaging
{
    /// <summary>
    /// Writes a bitmap as PNG where no WIC encoder exists. Gray and indexed formats keep their depth and palette, formats with more than 8 bits per
    /// sample are saved with 16, and an alpha channel is written straight, as PNG requires.
    /// </summary>
    internal static class PortablePngWriter
    {
        private const byte Gray = 0, TrueColor = 2, Indexed = 3, TrueColorAlpha = 6;

        private static readonly uint[] s_crcTable = CreateCrcTable();

        internal static void Write(Stream stream, BitmapSource source, BitmapMetadata metadata, bool interlace)
        {
            int width = source.PixelWidth;
            int height = source.PixelHeight;
            (byte colorType, int depth) = GetLayout(source.Format);
            int channels = colorType switch { TrueColor => 3, TrueColorAlpha => 4, _ => 1 };
            BitmapPalette palette = source.Palette;
            if (colorType == Indexed && (palette == null || palette.Colors.Count == 0))
            {
                throw new InvalidOperationException(SR.Image_IndexedPixelFormatRequiresPalette);
            }

            // Everything that can fail does so before the first byte is written.
            int bitsPerPixel = channels * depth;
            byte[] rows = GetRows(source, colorType, depth, channels, out int stride);
            using var compressed = new MemoryStream();
            using (var zlib = new ZLibStream(compressed, CompressionLevel.Optimal, leaveOpen: true))
            {
                bool filter = colorType != Indexed && depth >= 8;
                if (interlace)
                {
                    WriteInterlaced(zlib, rows, stride, width, height, bitsPerPixel, filter);
                }
                else
                {
                    WriteRows(zlib, rows, stride, height, Math.Max(1, bitsPerPixel / 8), filter);
                }
            }

            List<byte[]> texts = GetTexts(metadata);

            stream.Write([0x89, (byte)'P', (byte)'N', (byte)'G', 0x0D, 0x0A, 0x1A, 0x0A]);

            byte[] header = new byte[13];
            BinaryPrimitives.WriteInt32BigEndian(header, width);
            BinaryPrimitives.WriteInt32BigEndian(header.AsSpan(4), height);
            header[8] = (byte)depth;
            header[9] = colorType;
            header[12] = interlace ? (byte)1 : (byte)0;
            WriteChunk(stream, "IHDR", header);

            byte[] density = new byte[9];
            BinaryPrimitives.WriteInt32BigEndian(density, BitmapEncoder.DpiToPixelsPerMeter(source.DpiX));
            BinaryPrimitives.WriteInt32BigEndian(density.AsSpan(4), BitmapEncoder.DpiToPixelsPerMeter(source.DpiY));
            density[8] = 1;
            WriteChunk(stream, "pHYs", density);

            if (colorType == Indexed)
            {
                WritePalette(stream, palette, 1 << depth);
            }

            foreach (byte[] text in texts)
            {
                WriteChunk(stream, "tEXt", text);
            }

            WriteChunk(stream, "IDAT", compressed.GetBuffer().AsSpan(0, checked((int)compressed.Length)));
            WriteChunk(stream, "IEND", default);
        }

        /// <summary>The query for the text with a keyword, such as "Title". It is the one part of the metadata that is stored.</summary>
        internal static string GetTextQuery(string keyword) => "/tEXt/{str=" + keyword + "}";

        // A keyword and its text, both Latin-1, with a zero byte between them.
        private static List<byte[]> GetTexts(BitmapMetadata metadata)
        {
            var texts = new List<byte[]>();
            if (metadata?.PortableQueries is { } queries)
            {
                foreach ((string query, object value) in queries)
                {
                    const string Start = "/tEXt/{str=";
                    if (value is string text && query.StartsWith(Start, StringComparison.OrdinalIgnoreCase) && query.EndsWith('}'))
                    {
                        string keyword = query[Start.Length..^1];
                        if (keyword.Length is 0 or > 79 || keyword.Contains('\0') || text.Contains('\0'))
                        {
                            throw new ArgumentException("A PNG text needs a keyword of 1 to 79 characters, and neither may contain a zero character.");
                        }

                        texts.Add(Encoding.Latin1.GetBytes(keyword + '\0' + text));
                    }
                }
            }

            return texts;
        }

        private static (byte ColorType, int Depth) GetLayout(PixelFormat format) => format.Format switch
        {
            PixelFormatEnum.Indexed1 or PixelFormatEnum.Indexed2 or PixelFormatEnum.Indexed4 or PixelFormatEnum.Indexed8 => (Indexed, format.BitsPerPixel),
            PixelFormatEnum.BlackWhite or PixelFormatEnum.Gray2 or PixelFormatEnum.Gray4 or PixelFormatEnum.Gray8 => (Gray, format.BitsPerPixel),
            PixelFormatEnum.Gray16 or PixelFormatEnum.Gray32Float => (Gray, 16),
            PixelFormatEnum.Bgr101010 or PixelFormatEnum.Rgb48 or PixelFormatEnum.Rgb128Float => (TrueColor, 16),
            PixelFormatEnum.Rgba64 or PixelFormatEnum.Prgba64 or PixelFormatEnum.Rgba128Float or PixelFormatEnum.Prgba128Float => (TrueColorAlpha, 16),
            PixelFormatEnum.Bgra32 or PixelFormatEnum.Pbgra32 => (TrueColorAlpha, 8),
            _ => (TrueColor, 8),
        };

        private static byte[] GetRows(BitmapSource source, byte colorType, int depth, int channels, out int stride)
        {
            byte[] pixels = PortablePixelRow.CopyPixels(source, out int sourceStride);
            if (colorType == Indexed || (colorType == Gray && depth <= 8))
            {
                stride = sourceStride;
                return pixels;
            }

            stride = checked(source.PixelWidth * channels * (depth / 8));
            byte[] rows = new byte[checked(stride * source.PixelHeight)];
            ushort[] samples = new ushort[checked(source.PixelWidth * 4)];
            for (int y = 0; y < source.PixelHeight; y++)
            {
                PortablePixelRow.Read(pixels.AsSpan(y * sourceStride, sourceStride), source.Format, null, samples);
                Span<byte> row = rows.AsSpan(y * stride, stride);
                for (int x = 0, target = 0; x < samples.Length; x += 4)
                {
                    for (int channel = 0; channel < channels; channel++)
                    {
                        if (depth == 8)
                        {
                            row[target++] = PortablePixelRow.ToByte(samples[x + channel]);
                        }
                        else
                        {
                            BinaryPrimitives.WriteUInt16BigEndian(row.Slice(target), samples[x + channel]);
                            target += 2;
                        }
                    }
                }
            }

            return rows;
        }

        private static void WriteInterlaced(Stream output, byte[] rows, int stride, int width, int height, int bitsPerPixel, bool filter)
        {
            ReadOnlySpan<byte> xStart = [0, 4, 0, 2, 0, 1, 0], yStart = [0, 0, 4, 0, 2, 0, 1], xStep = [8, 8, 4, 4, 2, 2, 1], yStep = [8, 8, 8, 4, 4, 2, 2];
            for (int pass = 0; pass < 7; pass++)
            {
                int passWidth = (width - xStart[pass] + xStep[pass] - 1) / xStep[pass];
                int passHeight = (height - yStart[pass] + yStep[pass] - 1) / yStep[pass];
                if (passWidth <= 0 || passHeight <= 0)
                {
                    continue;
                }

                int passStride = ((passWidth * bitsPerPixel) + 7) / 8;
                byte[] passRows = new byte[passStride * passHeight];
                for (int y = 0; y < passHeight; y++)
                {
                    ReadOnlySpan<byte> source = rows.AsSpan((yStart[pass] + (y * yStep[pass])) * stride, stride);
                    Span<byte> target = passRows.AsSpan(y * passStride, passStride);
                    for (int x = 0; x < passWidth; x++)
                    {
                        int sourceBit = (xStart[pass] + (x * xStep[pass])) * bitsPerPixel;
                        int targetBit = x * bitsPerPixel;
                        if (bitsPerPixel >= 8)
                        {
                            source.Slice(sourceBit / 8, bitsPerPixel / 8).CopyTo(target.Slice(targetBit / 8));
                        }
                        else
                        {
                            int value = (source[sourceBit >> 3] >> (8 - bitsPerPixel - (sourceBit & 7))) & ((1 << bitsPerPixel) - 1);
                            target[targetBit >> 3] |= (byte)(value << (8 - bitsPerPixel - (targetBit & 7)));
                        }
                    }
                }

                WriteRows(output, passRows, passStride, passHeight, Math.Max(1, bitsPerPixel / 8), filter);
            }
        }

        // With filter: the filter type with the smallest sum of absolute differences for each row, as the PNG specification suggests.
        private static void WriteRows(Stream output, byte[] rows, int stride, int height, int pixelBytes, bool filter)
        {
            byte[] candidate = new byte[stride + 1];
            byte[] best = new byte[stride + 1];
            ReadOnlySpan<byte> previous = new byte[stride];
            for (int y = 0; y < height; y++)
            {
                ReadOnlySpan<byte> row = rows.AsSpan(y * stride, stride);
                long bestSum = long.MaxValue;
                for (int type = 0; type < (filter ? 5 : 1); type++)
                {
                    candidate[0] = (byte)type;
                    long sum = 0;
                    for (int i = 0; i < stride; i++)
                    {
                        int left = i >= pixelBytes ? row[i - pixelBytes] : 0;
                        int up = previous[i];
                        int prediction = type switch
                        {
                            0 => 0,
                            1 => left,
                            2 => up,
                            3 => (left + up) / 2,
                            _ => Paeth(left, up, i >= pixelBytes ? previous[i - pixelBytes] : 0),
                        };
                        byte value = (byte)(row[i] - prediction);
                        candidate[i + 1] = value;
                        sum += Math.Abs((int)(sbyte)value);
                    }

                    if (sum < bestSum)
                    {
                        bestSum = sum;
                        (candidate, best) = (best, candidate);
                    }
                }

                output.Write(best);
                previous = row;
            }
        }

        private static int Paeth(int left, int up, int upLeft)
        {
            int estimate = left + up - upLeft;
            int toLeft = Math.Abs(estimate - left), toUp = Math.Abs(estimate - up), toUpLeft = Math.Abs(estimate - upLeft);
            return toLeft <= toUp && toLeft <= toUpLeft ? left : toUp <= toUpLeft ? up : upLeft;
        }

        private static void WritePalette(Stream stream, BitmapPalette palette, int maximumColorCount)
        {
            int count = Math.Min(palette.Colors.Count, maximumColorCount);
            byte[] colors = new byte[count * 3];
            byte[] alpha = new byte[count];
            int alphaCount = 0;
            for (int i = 0; i < count; i++)
            {
                Color color = palette.Colors[i];
                colors[i * 3] = color.R;
                colors[(i * 3) + 1] = color.G;
                colors[(i * 3) + 2] = color.B;
                alpha[i] = color.A;
                if (color.A != byte.MaxValue)
                {
                    alphaCount = i + 1;
                }
            }

            WriteChunk(stream, "PLTE", colors);
            if (alphaCount > 0)
            {
                WriteChunk(stream, "tRNS", alpha.AsSpan(0, alphaCount));
            }
        }

        private static void WriteChunk(Stream stream, string type, ReadOnlySpan<byte> data)
        {
            Span<byte> number = stackalloc byte[4];
            BinaryPrimitives.WriteInt32BigEndian(number, data.Length);
            stream.Write(number);

            Span<byte> name = stackalloc byte[4];
            Encoding.ASCII.GetBytes(type, name);
            stream.Write(name);
            stream.Write(data);

            BinaryPrimitives.WriteUInt32BigEndian(number, ~UpdateCrc(UpdateCrc(uint.MaxValue, name), data));
            stream.Write(number);
        }

        private static uint UpdateCrc(uint crc, ReadOnlySpan<byte> data)
        {
            foreach (byte value in data)
            {
                crc = s_crcTable[(crc ^ value) & 0xFF] ^ (crc >> 8);
            }

            return crc;
        }

        private static uint[] CreateCrcTable()
        {
            uint[] table = new uint[256];
            for (uint n = 0; n < table.Length; n++)
            {
                uint value = n;
                for (int bit = 0; bit < 8; bit++)
                {
                    value = (value & 1) != 0 ? 0xEDB88320 ^ (value >> 1) : value >> 1;
                }

                table[n] = value;
            }

            return table;
        }
    }
}
