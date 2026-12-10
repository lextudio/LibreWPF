// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using System.Buffers.Binary;
using System.IO;
using System.Numerics;
using MS.Internal;

namespace System.Windows.Media.Imaging
{
    /// <summary>
    /// Writes a bitmap as a baseline JPEG where no WIC encoder exists: the example tables of the JPEG specification (Annex K) scaled by the quality
    /// level as libjpeg does, no chroma subsampling, one component for gray formats. JPEG has no alpha channel: straight alpha is dropped, and
    /// premultiplied colors are saved as they are, which is the bitmap drawn on black.
    /// </summary>
    internal static class PortableJpegWriter
    {
        private const int MaximumExifLength = ushort.MaxValue - 8; // the segment counts its own length and a name of six bytes

        private static ReadOnlySpan<byte> ZigZag =>
        [
            0, 1, 8, 16, 9, 2, 3, 10, 17, 24, 32, 25, 18, 11, 4, 5, 12, 19, 26, 33, 40, 48, 41, 34, 27, 20, 13, 6, 7, 14, 21, 28,
            35, 42, 49, 56, 57, 50, 43, 36, 29, 22, 15, 23, 30, 37, 44, 51, 58, 59, 52, 45, 38, 31, 39, 46, 53, 60, 61, 54, 47, 55, 62, 63,
        ];

        private static ReadOnlySpan<byte> LuminanceQuantization =>
        [
            16, 11, 10, 16, 24, 40, 51, 61, 12, 12, 14, 19, 26, 58, 60, 55, 14, 13, 16, 24, 40, 57, 69, 56, 14, 17, 22, 29, 51, 87, 80, 62,
            18, 22, 37, 56, 68, 109, 103, 77, 24, 35, 55, 64, 81, 104, 113, 92, 49, 64, 78, 87, 103, 121, 120, 101, 72, 92, 95, 98, 112, 100, 103, 99,
        ];

        private static ReadOnlySpan<byte> ChrominanceQuantization =>
        [
            17, 18, 24, 47, 99, 99, 99, 99, 18, 21, 26, 66, 99, 99, 99, 99, 24, 26, 56, 99, 99, 99, 99, 99, 47, 66, 99, 99, 99, 99, 99, 99,
            99, 99, 99, 99, 99, 99, 99, 99, 99, 99, 99, 99, 99, 99, 99, 99, 99, 99, 99, 99, 99, 99, 99, 99, 99, 99, 99, 99, 99, 99, 99, 99,
        ];

        // Huffman tables: the number of codes of each length from 1 to 16, then the symbols in code order.
        private static readonly HuffmanTable s_luminanceDc = new([0, 1, 5, 1, 1, 1, 1, 1, 1, 0, 0, 0, 0, 0, 0, 0], [0, 1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11]);
        private static readonly HuffmanTable s_chrominanceDc = new([0, 3, 1, 1, 1, 1, 1, 1, 1, 1, 1, 0, 0, 0, 0, 0], [0, 1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11]);
        private static readonly HuffmanTable s_luminanceAc = new([0, 2, 1, 3, 3, 2, 4, 3, 5, 5, 4, 4, 0, 0, 1, 0x7D],
        [
            0x01, 0x02, 0x03, 0x00, 0x04, 0x11, 0x05, 0x12, 0x21, 0x31, 0x41, 0x06, 0x13, 0x51, 0x61, 0x07, 0x22, 0x71, 0x14, 0x32, 0x81, 0x91, 0xA1, 0x08,
            0x23, 0x42, 0xB1, 0xC1, 0x15, 0x52, 0xD1, 0xF0, 0x24, 0x33, 0x62, 0x72, 0x82, 0x09, 0x0A, 0x16, 0x17, 0x18, 0x19, 0x1A, 0x25, 0x26, 0x27, 0x28,
            0x29, 0x2A, 0x34, 0x35, 0x36, 0x37, 0x38, 0x39, 0x3A, 0x43, 0x44, 0x45, 0x46, 0x47, 0x48, 0x49, 0x4A, 0x53, 0x54, 0x55, 0x56, 0x57, 0x58, 0x59,
            0x5A, 0x63, 0x64, 0x65, 0x66, 0x67, 0x68, 0x69, 0x6A, 0x73, 0x74, 0x75, 0x76, 0x77, 0x78, 0x79, 0x7A, 0x83, 0x84, 0x85, 0x86, 0x87, 0x88, 0x89,
            0x8A, 0x92, 0x93, 0x94, 0x95, 0x96, 0x97, 0x98, 0x99, 0x9A, 0xA2, 0xA3, 0xA4, 0xA5, 0xA6, 0xA7, 0xA8, 0xA9, 0xAA, 0xB2, 0xB3, 0xB4, 0xB5, 0xB6,
            0xB7, 0xB8, 0xB9, 0xBA, 0xC2, 0xC3, 0xC4, 0xC5, 0xC6, 0xC7, 0xC8, 0xC9, 0xCA, 0xD2, 0xD3, 0xD4, 0xD5, 0xD6, 0xD7, 0xD8, 0xD9, 0xDA, 0xE1, 0xE2,
            0xE3, 0xE4, 0xE5, 0xE6, 0xE7, 0xE8, 0xE9, 0xEA, 0xF1, 0xF2, 0xF3, 0xF4, 0xF5, 0xF6, 0xF7, 0xF8, 0xF9, 0xFA,
        ]);
        private static readonly HuffmanTable s_chrominanceAc = new([0, 2, 1, 2, 4, 4, 3, 4, 7, 5, 4, 4, 0, 1, 2, 0x77],
        [
            0x00, 0x01, 0x02, 0x03, 0x11, 0x04, 0x05, 0x21, 0x31, 0x06, 0x12, 0x41, 0x51, 0x07, 0x61, 0x71, 0x13, 0x22, 0x32, 0x81, 0x08, 0x14, 0x42, 0x91,
            0xA1, 0xB1, 0xC1, 0x09, 0x23, 0x33, 0x52, 0xF0, 0x15, 0x62, 0x72, 0xD1, 0x0A, 0x16, 0x24, 0x34, 0xE1, 0x25, 0xF1, 0x17, 0x18, 0x19, 0x1A, 0x26,
            0x27, 0x28, 0x29, 0x2A, 0x35, 0x36, 0x37, 0x38, 0x39, 0x3A, 0x43, 0x44, 0x45, 0x46, 0x47, 0x48, 0x49, 0x4A, 0x53, 0x54, 0x55, 0x56, 0x57, 0x58,
            0x59, 0x5A, 0x63, 0x64, 0x65, 0x66, 0x67, 0x68, 0x69, 0x6A, 0x73, 0x74, 0x75, 0x76, 0x77, 0x78, 0x79, 0x7A, 0x82, 0x83, 0x84, 0x85, 0x86, 0x87,
            0x88, 0x89, 0x8A, 0x92, 0x93, 0x94, 0x95, 0x96, 0x97, 0x98, 0x99, 0x9A, 0xA2, 0xA3, 0xA4, 0xA5, 0xA6, 0xA7, 0xA8, 0xA9, 0xAA, 0xB2, 0xB3, 0xB4,
            0xB5, 0xB6, 0xB7, 0xB8, 0xB9, 0xBA, 0xC2, 0xC3, 0xC4, 0xC5, 0xC6, 0xC7, 0xC8, 0xC9, 0xCA, 0xD2, 0xD3, 0xD4, 0xD5, 0xD6, 0xD7, 0xD8, 0xD9, 0xDA,
            0xE2, 0xE3, 0xE4, 0xE5, 0xE6, 0xE7, 0xE8, 0xE9, 0xEA, 0xF2, 0xF3, 0xF4, 0xF5, 0xF6, 0xF7, 0xF8, 0xF9, 0xFA,
        ]);

        private static readonly float[] s_cosines = CreateCosines();

        internal static void Write(Stream stream, BitmapSource source, IReadOnlyDictionary<string, object> metadata, int qualityLevel, Rotation rotation, bool flipHorizontal, bool flipVertical)
        {
            bool gray = source.Format.Format is PixelFormatEnum.BlackWhite or PixelFormatEnum.Gray2 or PixelFormatEnum.Gray4 or PixelFormatEnum.Gray8
                or PixelFormatEnum.Gray16 or PixelFormatEnum.Gray32Float;
            int width = source.PixelWidth;
            int height = source.PixelHeight;
            if (width > ushort.MaxValue || height > ushort.MaxValue)
            {
                throw new NotSupportedException($"A JPEG image cannot be larger than {ushort.MaxValue} pixels in either direction.");
            }

            byte[] exif = metadata == null ? null : PortableExif.Write(metadata);
            if (exif?.Length > MaximumExifLength)
            {
                throw new NotSupportedException($"The metadata of a JPEG image cannot be larger than {MaximumExifLength} bytes.");
            }

            byte[][] planes = GetPlanes(source, gray ? 1 : 3);
            double dpiX = source.DpiX, dpiY = source.DpiY;
            planes = Transform(planes, ref width, ref height, rotation, flipHorizontal, flipVertical);
            if (rotation is Rotation.Rotate90 or Rotation.Rotate270)
            {
                (dpiX, dpiY) = (dpiY, dpiX);
            }

            byte[] luminance = ScaleQuantization(LuminanceQuantization, qualityLevel);
            byte[] chrominance = ScaleQuantization(ChrominanceQuantization, qualityLevel);
            WriteHeaders(stream, width, height, dpiX, dpiY, luminance, chrominance, planes.Length, exif);

            // Not disposed: that would close the caller's stream.
            var output = new BufferedStream(stream, 1 << 16);
            var bits = new BitWriter(output);
            int[] previousDc = new int[planes.Length];
            float[] block = new float[64];
            int[] coefficients = new int[64];
            for (int top = 0; top < height; top += 8)
            {
                for (int left = 0; left < width; left += 8)
                {
                    for (int component = 0; component < planes.Length; component++)
                    {
                        // The pixels outside the image repeat its last column and row.
                        byte[] plane = planes[component];
                        for (int y = 0; y < 8; y++)
                        {
                            int row = Math.Min(top + y, height - 1) * width;
                            for (int x = 0; x < 8; x++)
                            {
                                block[(y * 8) + x] = plane[row + Math.Min(left + x, width - 1)] - 128;
                            }
                        }

                        bool luma = component == 0;
                        TransformAndQuantize(block, luma ? luminance : chrominance, coefficients);
                        WriteBlock(bits, coefficients, ref previousDc[component], luma ? s_luminanceDc : s_chrominanceDc, luma ? s_luminanceAc : s_chrominanceAc);
                    }
                }
            }

            bits.Flush();
            output.Write([0xFF, 0xD9]);
            output.Flush();
        }

        private static byte[][] GetPlanes(BitmapSource source, int count)
        {
            int width = source.PixelWidth, height = source.PixelHeight;
            byte[] pixels = PortablePixelRow.CopyPixels(source, out int stride);
            bool premultiplied = source.Format.Format is PixelFormatEnum.Pbgra32 or PixelFormatEnum.Prgba64 or PixelFormatEnum.Prgba128Float;
            byte[][] planes = new byte[count][];
            for (int i = 0; i < count; i++)
            {
                planes[i] = new byte[checked(width * height)];
            }

            ushort[] samples = new ushort[checked(width * 4)];
            for (int y = 0; y < height; y++)
            {
                PortablePixelRow.Read(pixels.AsSpan(y * stride, stride), source.Format, source.Palette, samples);
                for (int x = 0; x < width; x++)
                {
                    float opacity = premultiplied ? samples[(x * 4) + 3] / 65535f : 1;
                    float red = samples[x * 4] * opacity / 257, green = samples[(x * 4) + 1] * opacity / 257, blue = samples[(x * 4) + 2] * opacity / 257;
                    int offset = (y * width) + x;
                    planes[0][offset] = Clamp((0.299f * red) + (0.587f * green) + (0.114f * blue));
                    if (count == 3)
                    {
                        planes[1][offset] = Clamp((-0.168736f * red) - (0.331264f * green) + (0.5f * blue) + 128);
                        planes[2][offset] = Clamp((0.5f * red) - (0.418688f * green) - (0.081312f * blue) + 128);
                    }
                }
            }

            return planes;

            static byte Clamp(float value) => (byte)Math.Clamp(value + 0.5f, 0, 255);
        }

        // WIC flips first and rotates (clockwise) then; TransformedBitmap maps a matrix to the same options.
        private static byte[][] Transform(byte[][] planes, ref int width, ref int height, Rotation rotation, bool flipHorizontal, bool flipVertical)
        {
            if (rotation == Rotation.Rotate0 && !flipHorizontal && !flipVertical)
            {
                return planes;
            }

            int sourceWidth = width, sourceHeight = height;
            bool swap = rotation is Rotation.Rotate90 or Rotation.Rotate270;
            width = swap ? sourceHeight : sourceWidth;
            height = swap ? sourceWidth : sourceHeight;
            byte[][] result = new byte[planes.Length][];
            for (int i = 0; i < planes.Length; i++)
            {
                result[i] = new byte[planes[i].Length];
                for (int y = 0; y < height; y++)
                {
                    for (int x = 0; x < width; x++)
                    {
                        (int sourceX, int sourceY) = rotation switch
                        {
                            Rotation.Rotate90 => (y, sourceHeight - 1 - x),
                            Rotation.Rotate180 => (sourceWidth - 1 - x, sourceHeight - 1 - y),
                            Rotation.Rotate270 => (sourceWidth - 1 - y, x),
                            _ => (x, y),
                        };
                        sourceX = flipHorizontal ? sourceWidth - 1 - sourceX : sourceX;
                        sourceY = flipVertical ? sourceHeight - 1 - sourceY : sourceY;
                        result[i][(y * width) + x] = planes[i][(sourceY * sourceWidth) + sourceX];
                    }
                }
            }

            return result;
        }

        private static byte[] ScaleQuantization(ReadOnlySpan<byte> table, int qualityLevel)
        {
            int quality = Math.Clamp(qualityLevel, 1, 100);
            int scale = quality < 50 ? 5000 / quality : 200 - (quality * 2);
            byte[] result = new byte[64];
            for (int i = 0; i < 64; i++)
            {
                result[i] = (byte)Math.Clamp(((table[i] * scale) + 50) / 100, 1, 255);
            }

            return result;
        }

        private static void WriteHeaders(Stream stream, int width, int height, double dpiX, double dpiY, byte[] luminance, byte[] chrominance, int components, byte[] exif)
        {
            using var header = new MemoryStream();
            header.Write([0xFF, 0xD8, 0xFF, 0xE0, 0, 16, (byte)'J', (byte)'F', (byte)'I', (byte)'F', 0, 1, 1, 1]);
            WriteUInt16(header, ToDensity(dpiX));
            WriteUInt16(header, ToDensity(dpiY));
            header.Write([0, 0]);

            if (exif != null)
            {
                header.Write([0xFF, 0xE1]);
                WriteUInt16(header, (ushort)(exif.Length + 8));
                header.Write("Exif\0\0"u8);
                header.Write(exif);
            }

            bool color = components > 1;
            header.Write([0xFF, 0xDB, 0, color ? (byte)132 : (byte)67]);
            WriteQuantization(header, 0, luminance);
            if (color)
            {
                WriteQuantization(header, 1, chrominance);
            }

            header.Write([0xFF, 0xC0, 0, (byte)(8 + (components * 3)), 8]);
            WriteUInt16(header, (ushort)height);
            WriteUInt16(header, (ushort)width);
            header.WriteByte((byte)components);
            for (int i = 0; i < components; i++)
            {
                header.Write([(byte)(i + 1), 0x11, i == 0 ? (byte)0 : (byte)1]);
            }

            s_luminanceDc.Write(header, 0x00);
            s_luminanceAc.Write(header, 0x10);
            if (color)
            {
                s_chrominanceDc.Write(header, 0x01);
                s_chrominanceAc.Write(header, 0x11);
            }

            header.Write([0xFF, 0xDA, 0, (byte)(6 + (components * 2)), (byte)components]);
            for (int i = 0; i < components; i++)
            {
                header.Write([(byte)(i + 1), i == 0 ? (byte)0x00 : (byte)0x11]);
            }

            header.Write([0, 63, 0]);
            header.WriteTo(stream);

            static ushort ToDensity(double dpi) => double.IsFinite(dpi) && dpi >= 1 ? (ushort)Math.Min(Math.Round(dpi), ushort.MaxValue) : (ushort)96;
        }

        private static void WriteQuantization(Stream stream, byte id, byte[] table)
        {
            stream.WriteByte(id);
            foreach (byte position in ZigZag)
            {
                stream.WriteByte(table[position]);
            }
        }

        private static void WriteUInt16(Stream stream, ushort value)
        {
            Span<byte> buffer = stackalloc byte[2];
            BinaryPrimitives.WriteUInt16BigEndian(buffer, value);
            stream.Write(buffer);
        }

        private static float[] CreateCosines()
        {
            float[] cosines = new float[64];
            for (int frequency = 0; frequency < 8; frequency++)
            {
                for (int position = 0; position < 8; position++)
                {
                    cosines[(frequency * 8) + position] = (float)((frequency == 0 ? Math.Sqrt(0.125) : 0.5) * Math.Cos(((2 * position) + 1) * frequency * Math.PI / 16));
                }
            }

            return cosines;
        }

        private static void TransformAndQuantize(float[] block, byte[] quantization, int[] coefficients)
        {
            Span<float> rows = stackalloc float[64];
            for (int y = 0; y < 8; y++)
            {
                for (int u = 0; u < 8; u++)
                {
                    float sum = 0;
                    for (int x = 0; x < 8; x++)
                    {
                        sum += s_cosines[(u * 8) + x] * block[(y * 8) + x];
                    }

                    rows[(y * 8) + u] = sum;
                }
            }

            for (int i = 0; i < 64; i++)
            {
                int position = ZigZag[i], u = position & 7, v = position >> 3;
                float sum = 0;
                for (int y = 0; y < 8; y++)
                {
                    sum += s_cosines[(v * 8) + y] * rows[(y * 8) + u];
                }

                coefficients[i] = (int)MathF.Round(sum / quantization[position]);
            }
        }

        private static void WriteBlock(BitWriter bits, int[] coefficients, ref int previousDc, HuffmanTable dc, HuffmanTable ac)
        {
            int difference = coefficients[0] - previousDc;
            previousDc = coefficients[0];
            int size = BitCount(difference);
            dc.WriteCode(bits, size);
            WriteValue(bits, difference, size);

            int zeros = 0;
            for (int i = 1; i < 64; i++)
            {
                if (coefficients[i] == 0)
                {
                    zeros++;
                    continue;
                }

                for (; zeros > 15; zeros -= 16)
                {
                    ac.WriteCode(bits, 0xF0);
                }

                size = BitCount(coefficients[i]);
                ac.WriteCode(bits, (zeros << 4) | size);
                WriteValue(bits, coefficients[i], size);
                zeros = 0;
            }

            if (zeros > 0)
            {
                ac.WriteCode(bits, 0);
            }
        }

        private static int BitCount(int value) => 32 - BitOperations.LeadingZeroCount((uint)Math.Abs(value));

        private static void WriteValue(BitWriter bits, int value, int size) => bits.Write(value < 0 ? value + (1 << size) - 1 : value, size);

        private sealed class HuffmanTable
        {
            private readonly byte[] _lengths;
            private readonly byte[] _symbols;
            private readonly ushort[] _codes = new ushort[256];
            private readonly byte[] _sizes = new byte[256];

            internal HuffmanTable(byte[] lengths, byte[] symbols)
            {
                _lengths = lengths;
                _symbols = symbols;
                int code = 0, index = 0;
                for (int length = 1; length <= 16; length++, code <<= 1)
                {
                    for (int i = 0; i < lengths[length - 1]; i++, code++, index++)
                    {
                        _codes[symbols[index]] = (ushort)code;
                        _sizes[symbols[index]] = (byte)length;
                    }
                }
            }

            internal void WriteCode(BitWriter bits, int symbol) => bits.Write(_codes[symbol], _sizes[symbol]);

            internal void Write(Stream stream, byte id)
            {
                stream.Write([0xFF, 0xC4]);
                WriteUInt16(stream, (ushort)(19 + _symbols.Length));
                stream.WriteByte(id);
                stream.Write(_lengths);
                stream.Write(_symbols);
            }
        }

        private sealed class BitWriter(Stream stream)
        {
            private uint _pending;
            private int _count;

            internal void Write(int value, int size)
            {
                _pending = (_pending << size) | (uint)value;
                _count += size;
                while (_count >= 8)
                {
                    _count -= 8;
                    byte next = (byte)(_pending >> _count);
                    stream.WriteByte(next);
                    if (next == 0xFF)
                    {
                        stream.WriteByte(0);
                    }
                }
            }

            /// <summary>Fills the last byte with ones, as the specification requires.</summary>
            internal void Flush()
            {
                if (_count > 0)
                {
                    Write((1 << (8 - _count)) - 1, 8 - _count);
                }
            }
        }
    }
}
