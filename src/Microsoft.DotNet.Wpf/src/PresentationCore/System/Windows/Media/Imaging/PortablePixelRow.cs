// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using System.Buffers.Binary;
using MS.Internal;

namespace System.Windows.Media.Imaging
{
    /// <summary>
    /// Reads rows of any WPF pixel format except <see cref="PixelFormats.Cmyk32"/> as straight (not premultiplied) sRGB samples of 16 bits, where
    /// no WIC format converter exists. 8-bit samples survive the widening and <see cref="ToByte"/> unchanged.
    /// </summary>
    internal static class PortablePixelRow
    {
        /// <summary>The pixels of a bitmap with rows padded to whole bytes only.</summary>
        internal static byte[] CopyPixels(BitmapSource source, out int stride)
        {
            stride = checked(((source.PixelWidth * source.Format.BitsPerPixel) + 7) / 8);
            byte[] pixels = new byte[checked(stride * source.PixelHeight)];
            source.CopyPixels(pixels, stride, 0);
            return pixels;
        }

        internal static byte ToByte(ushort sample) => (byte)((sample + 128) / 257);

        /// <summary>Writes four samples (red, green, blue, alpha) to <paramref name="rgba"/> for each pixel.</summary>
        internal static void Read(ReadOnlySpan<byte> row, PixelFormat format, BitmapPalette palette, Span<ushort> rgba)
        {
            int width = rgba.Length / 4;
            PixelFormatEnum kind = format.Format;
            for (int x = 0; x < width; x++)
            {
                Span<ushort> pixel = rgba.Slice(x * 4, 4);
                switch (kind)
                {
                    case PixelFormatEnum.Indexed1:
                    case PixelFormatEnum.Indexed2:
                    case PixelFormatEnum.Indexed4:
                    case PixelFormatEnum.Indexed8:
                        int index = PackedSample(row, x, format.BitsPerPixel);
                        Color color = palette != null && index < palette.Colors.Count ? palette.Colors[index] : Colors.Black;
                        Set(pixel, Widen(color.R), Widen(color.G), Widen(color.B), Widen(color.A));
                        break;

                    case PixelFormatEnum.BlackWhite:
                    case PixelFormatEnum.Gray2:
                    case PixelFormatEnum.Gray4:
                    case PixelFormatEnum.Gray8:
                        int maximum = (1 << format.BitsPerPixel) - 1;
                        SetGray(pixel, (ushort)(PackedSample(row, x, format.BitsPerPixel) * ushort.MaxValue / maximum));
                        break;

                    case PixelFormatEnum.Gray16:
                        SetGray(pixel, UInt16(row, x));
                        break;

                    case PixelFormatEnum.Gray32Float:
                        SetGray(pixel, FromLinear(Single(row, x)));
                        break;

                    case PixelFormatEnum.Bgr555:
                        int bgr555 = UInt16(row, x);
                        Set(pixel, Scale((bgr555 >> 10) & 31, 31), Scale((bgr555 >> 5) & 31, 31), Scale(bgr555 & 31, 31), ushort.MaxValue);
                        break;

                    case PixelFormatEnum.Bgr565:
                        int bgr565 = UInt16(row, x);
                        Set(pixel, Scale((bgr565 >> 11) & 31, 31), Scale((bgr565 >> 5) & 63, 63), Scale(bgr565 & 31, 31), ushort.MaxValue);
                        break;

                    case PixelFormatEnum.Bgr101010:
                        uint bgr101010 = BinaryPrimitives.ReadUInt32LittleEndian(row.Slice(x * 4));
                        Set(pixel, Scale((int)(bgr101010 >> 20) & 1023, 1023), Scale((int)(bgr101010 >> 10) & 1023, 1023), Scale((int)bgr101010 & 1023, 1023), ushort.MaxValue);
                        break;

                    case PixelFormatEnum.Bgr24:
                        Set(pixel, Widen(row[(x * 3) + 2]), Widen(row[(x * 3) + 1]), Widen(row[x * 3]), ushort.MaxValue);
                        break;

                    case PixelFormatEnum.Rgb24:
                        Set(pixel, Widen(row[x * 3]), Widen(row[(x * 3) + 1]), Widen(row[(x * 3) + 2]), ushort.MaxValue);
                        break;

                    case PixelFormatEnum.Bgr32:
                        Set(pixel, Widen(row[(x * 4) + 2]), Widen(row[(x * 4) + 1]), Widen(row[x * 4]), ushort.MaxValue);
                        break;

                    case PixelFormatEnum.Bgra32:
                        Set(pixel, Widen(row[(x * 4) + 2]), Widen(row[(x * 4) + 1]), Widen(row[x * 4]), Widen(row[(x * 4) + 3]));
                        break;

                    case PixelFormatEnum.Pbgra32:
                        ushort alpha = Widen(row[(x * 4) + 3]);
                        Set(pixel, Unpremultiply(Widen(row[(x * 4) + 2]), alpha), Unpremultiply(Widen(row[(x * 4) + 1]), alpha),
                            Unpremultiply(Widen(row[x * 4]), alpha), alpha);
                        break;

                    case PixelFormatEnum.Rgb48:
                        Set(pixel, UInt16(row, x * 3), UInt16(row, (x * 3) + 1), UInt16(row, (x * 3) + 2), ushort.MaxValue);
                        break;

                    case PixelFormatEnum.Rgba64:
                        Set(pixel, UInt16(row, x * 4), UInt16(row, (x * 4) + 1), UInt16(row, (x * 4) + 2), UInt16(row, (x * 4) + 3));
                        break;

                    case PixelFormatEnum.Prgba64:
                        ushort alpha64 = UInt16(row, (x * 4) + 3);
                        Set(pixel, Unpremultiply(UInt16(row, x * 4), alpha64), Unpremultiply(UInt16(row, (x * 4) + 1), alpha64),
                            Unpremultiply(UInt16(row, (x * 4) + 2), alpha64), alpha64);
                        break;

                    case PixelFormatEnum.Rgb128Float:
                        Set(pixel, FromLinear(Single(row, x * 4)), FromLinear(Single(row, (x * 4) + 1)), FromLinear(Single(row, (x * 4) + 2)), ushort.MaxValue);
                        break;

                    case PixelFormatEnum.Rgba128Float:
                    case PixelFormatEnum.Prgba128Float:
                        float opacity = Single(row, (x * 4) + 3);
                        float divisor = kind == PixelFormatEnum.Rgba128Float || !(opacity > 0) ? 1 : opacity;
                        Set(pixel, FromLinear(Single(row, x * 4) / divisor), FromLinear(Single(row, (x * 4) + 1) / divisor),
                            FromLinear(Single(row, (x * 4) + 2) / divisor), FromUnit(opacity));
                        break;

                    default:
                        throw new NotSupportedException($"Portable imaging does not support pixel format '{format}'.");
                }
            }
        }

        private static int PackedSample(ReadOnlySpan<byte> row, int x, int bits)
        {
            int bit = x * bits;
            return (row[bit >> 3] >> (8 - bits - (bit & 7))) & ((1 << bits) - 1);
        }

        private static ushort UInt16(ReadOnlySpan<byte> row, int sample) => BinaryPrimitives.ReadUInt16LittleEndian(row.Slice(sample * 2));

        private static float Single(ReadOnlySpan<byte> row, int sample) => BinaryPrimitives.ReadSingleLittleEndian(row.Slice(sample * 4));

        private static ushort Widen(byte sample) => (ushort)(sample * 257);

        private static ushort Scale(int sample, int maximum) => (ushort)(((sample * ushort.MaxValue) + (maximum / 2)) / maximum);

        private static ushort Unpremultiply(ushort sample, ushort alpha) =>
            alpha == 0 ? (ushort)0 : (ushort)Math.Min(ushort.MaxValue, (((long)sample * ushort.MaxValue) + (alpha / 2)) / alpha);

        // WPF's floating-point formats hold scRGB, which is linear.
        private static ushort FromLinear(float sample) =>
            FromUnit(sample <= 0.0031308f ? sample * 12.92f : (1.055f * MathF.Pow(sample, 1 / 2.4f)) - 0.055f);

        private static ushort FromUnit(float sample) => sample > 0 ? (ushort)((Math.Min(sample, 1) * ushort.MaxValue) + 0.5f) : (ushort)0;

        private static void SetGray(Span<ushort> pixel, ushort gray) => Set(pixel, gray, gray, gray, ushort.MaxValue);

        private static void Set(Span<ushort> pixel, ushort red, ushort green, ushort blue, ushort alpha)
        {
            pixel[0] = red;
            pixel[1] = green;
            pixel[2] = blue;
            pixel[3] = alpha;
        }
    }
}
