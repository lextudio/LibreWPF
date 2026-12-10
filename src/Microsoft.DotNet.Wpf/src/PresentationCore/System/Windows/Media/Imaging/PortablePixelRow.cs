// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using System.Buffers.Binary;
using System.Numerics;
using MS.Internal;

namespace System.Windows.Media.Imaging
{
    /// <summary>
    /// Reads and writes rows of any WPF pixel format except <see cref="PixelFormats.Cmyk32"/> as straight (not premultiplied) sRGB samples of 16
    /// bits, where no WIC format converter exists. 8-bit samples survive the widening and <see cref="ToByte"/> unchanged.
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

        /// <summary>
        /// The reverse of <see cref="Read"/>, for every format except the indexed ones and those with fewer than 8 bits of gray, which need dithering.
        /// </summary>
        internal static void Write(ReadOnlySpan<ushort> rgba, PixelFormat format, Span<byte> row)
        {
            PixelFormatEnum kind = format.Format;
            for (int x = 0; x < rgba.Length / 4; x++)
            {
                ushort red = rgba[x * 4], green = rgba[(x * 4) + 1], blue = rgba[(x * 4) + 2], alpha = rgba[(x * 4) + 3];
                switch (kind)
                {
                    case PixelFormatEnum.Gray8:
                        row[x] = ToByte(Gray(red, green, blue));
                        break;

                    case PixelFormatEnum.Gray16:
                        SetUInt16(row, x, Gray(red, green, blue));
                        break;

                    case PixelFormatEnum.Gray32Float:
                        SetSingle(row, x, Luminance(ToLinear(red), ToLinear(green), ToLinear(blue)));
                        break;

                    case PixelFormatEnum.Bgr555:
                        SetUInt16(row, x, (ushort)((Narrow(red, 31) << 10) | (Narrow(green, 31) << 5) | Narrow(blue, 31)));
                        break;

                    case PixelFormatEnum.Bgr565:
                        SetUInt16(row, x, (ushort)((Narrow(red, 31) << 11) | (Narrow(green, 63) << 5) | Narrow(blue, 31)));
                        break;

                    case PixelFormatEnum.Bgr101010:
                        BinaryPrimitives.WriteUInt32LittleEndian(row.Slice(x * 4), (uint)((Narrow(red, 1023) << 20) | (Narrow(green, 1023) << 10) | Narrow(blue, 1023)));
                        break;

                    case PixelFormatEnum.Bgr24:
                        row[x * 3] = ToByte(blue);
                        row[(x * 3) + 1] = ToByte(green);
                        row[(x * 3) + 2] = ToByte(red);
                        break;

                    case PixelFormatEnum.Rgb24:
                        row[x * 3] = ToByte(red);
                        row[(x * 3) + 1] = ToByte(green);
                        row[(x * 3) + 2] = ToByte(blue);
                        break;

                    case PixelFormatEnum.Bgr32:
                    case PixelFormatEnum.Bgra32:
                        row[x * 4] = ToByte(blue);
                        row[(x * 4) + 1] = ToByte(green);
                        row[(x * 4) + 2] = ToByte(red);
                        row[(x * 4) + 3] = kind == PixelFormatEnum.Bgr32 ? byte.MaxValue : ToByte(alpha);
                        break;

                    case PixelFormatEnum.Pbgra32:
                        // Multiply by the alpha that is stored, so that no color exceeds it.
                        byte alpha8 = ToByte(alpha);
                        row[x * 4] = Premultiply(ToByte(blue), alpha8);
                        row[(x * 4) + 1] = Premultiply(ToByte(green), alpha8);
                        row[(x * 4) + 2] = Premultiply(ToByte(red), alpha8);
                        row[(x * 4) + 3] = alpha8;
                        break;

                    case PixelFormatEnum.Rgb48:
                        SetUInt16(row, x * 3, red);
                        SetUInt16(row, (x * 3) + 1, green);
                        SetUInt16(row, (x * 3) + 2, blue);
                        break;

                    case PixelFormatEnum.Rgba64:
                        SetUInt16(row, x * 4, red);
                        SetUInt16(row, (x * 4) + 1, green);
                        SetUInt16(row, (x * 4) + 2, blue);
                        SetUInt16(row, (x * 4) + 3, alpha);
                        break;

                    case PixelFormatEnum.Prgba64:
                        SetUInt16(row, x * 4, Premultiply(red, alpha));
                        SetUInt16(row, (x * 4) + 1, Premultiply(green, alpha));
                        SetUInt16(row, (x * 4) + 2, Premultiply(blue, alpha));
                        SetUInt16(row, (x * 4) + 3, alpha);
                        break;

                    case PixelFormatEnum.Rgb128Float:
                    case PixelFormatEnum.Rgba128Float:
                    case PixelFormatEnum.Prgba128Float:
                        WriteLinear(new Vector4(ToLinear(red), ToLinear(green), ToLinear(blue), alpha / (float)ushort.MaxValue), kind, row, x);
                        break;

                    default:
                        throw new NotSupportedException($"Portable imaging does not support pixel format '{format}'.");
                }
            }
        }

        internal static bool IsFloat(PixelFormat format) =>
            format.Format is PixelFormatEnum.Gray32Float or PixelFormatEnum.Rgb128Float or PixelFormatEnum.Rgba128Float or PixelFormatEnum.Prgba128Float;

        internal static bool HasAlpha(PixelFormat format) =>
            format.Format is PixelFormatEnum.Bgra32 or PixelFormatEnum.Pbgra32 or PixelFormatEnum.Rgba64 or PixelFormatEnum.Prgba64
                or PixelFormatEnum.Rgba128Float or PixelFormatEnum.Prgba128Float;

        /// <summary>The format that reads the stored colors of a premultiplied format as they are.</summary>
        internal static PixelFormat WithoutPremultiplication(PixelFormat format) => format.Format switch
        {
            PixelFormatEnum.Pbgra32 => PixelFormats.Bgra32,
            PixelFormatEnum.Prgba64 => PixelFormats.Rgba64,
            PixelFormatEnum.Prgba128Float => PixelFormats.Rgba128Float,
            _ => format,
        };

        /// <summary>Reads a floating-point format without limiting its values to the range from 0 to 1.</summary>
        internal static void ReadLinear(ReadOnlySpan<byte> row, PixelFormat format, Span<Vector4> pixels)
        {
            PixelFormatEnum kind = format.Format;
            for (int x = 0; x < pixels.Length; x++)
            {
                if (kind == PixelFormatEnum.Gray32Float)
                {
                    float gray = Single(row, x);
                    pixels[x] = new Vector4(gray, gray, gray, 1);
                    continue;
                }

                float alpha = kind == PixelFormatEnum.Rgb128Float ? 1 : Single(row, (x * 4) + 3);
                float divisor = kind == PixelFormatEnum.Prgba128Float && alpha > 0 ? alpha : 1;
                pixels[x] = new Vector4(Single(row, x * 4) / divisor, Single(row, (x * 4) + 1) / divisor, Single(row, (x * 4) + 2) / divisor, alpha);
            }
        }

        internal static void WriteLinear(ReadOnlySpan<Vector4> pixels, PixelFormat format, Span<byte> row)
        {
            for (int x = 0; x < pixels.Length; x++)
            {
                if (format.Format == PixelFormatEnum.Gray32Float)
                {
                    SetSingle(row, x, Luminance(pixels[x].X, pixels[x].Y, pixels[x].Z));
                }
                else
                {
                    WriteLinear(pixels[x], format.Format, row, x);
                }
            }
        }

        private static void WriteLinear(Vector4 pixel, PixelFormatEnum kind, Span<byte> row, int x)
        {
            float factor = kind == PixelFormatEnum.Prgba128Float ? pixel.W : 1;
            SetSingle(row, x * 4, pixel.X * factor);
            SetSingle(row, (x * 4) + 1, pixel.Y * factor);
            SetSingle(row, (x * 4) + 2, pixel.Z * factor);
            SetSingle(row, (x * 4) + 3, kind == PixelFormatEnum.Rgb128Float ? 1 : pixel.W);
        }

        internal static void MakeGray(Span<ushort> rgba)
        {
            for (int i = 0; i < rgba.Length; i += 4)
            {
                rgba[i] = rgba[i + 1] = rgba[i + 2] = Gray(rgba[i], rgba[i + 1], rgba[i + 2]);
            }
        }

        // WIC computes the luminance of linear light: pure blue becomes 76, red 127 and green 220.
        private static ushort Gray(ushort red, ushort green, ushort blue) =>
            red == green && green == blue ? red : FromLinear(Luminance(ToLinear(red), ToLinear(green), ToLinear(blue)));

        // Equal values give exactly that value.
        private static float Luminance(float red, float green, float blue) => green + (0.2126f * (red - green)) + (0.0722f * (blue - green));

        private static float[] s_linear;

        private static float ToLinear(ushort sample)
        {
            float[] linear = s_linear;
            if (linear == null)
            {
                linear = new float[ushort.MaxValue + 1];
                for (int i = 0; i < linear.Length; i++)
                {
                    float value = i / (float)ushort.MaxValue;
                    linear[i] = value <= 0.04045f ? value / 12.92f : MathF.Pow((value + 0.055f) / 1.055f, 2.4f);
                }

                s_linear = linear;
            }

            return linear[sample];
        }

        private static int Narrow(ushort sample, int maximum) => ((sample * maximum) + (ushort.MaxValue / 2)) / ushort.MaxValue;

        private static byte Premultiply(byte sample, byte alpha) => (byte)(((sample * alpha) + 127) / 255);

        private static ushort Premultiply(ushort sample, ushort alpha) => (ushort)((((long)sample * alpha) + (ushort.MaxValue / 2)) / ushort.MaxValue);

        private static void SetUInt16(Span<byte> row, int sample, ushort value) => BinaryPrimitives.WriteUInt16LittleEndian(row.Slice(sample * 2), value);

        private static void SetSingle(Span<byte> row, int sample, float value) => BinaryPrimitives.WriteSingleLittleEndian(row.Slice(sample * 4), value);

        internal static void SetPackedSample(Span<byte> row, int x, int bits, int sample)
        {
            int bit = x * bits;
            int shift = 8 - bits - (bit & 7);
            int mask = ((1 << bits) - 1) << shift;
            row[bit >> 3] = (byte)((row[bit >> 3] & ~mask) | (sample << shift));
        }

        internal static int PackedSample(ReadOnlySpan<byte> row, int x, int bits)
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

        internal static ushort FromUnit(float sample) => sample > 0 ? (ushort)((Math.Min(sample, 1) * ushort.MaxValue) + 0.5f) : (ushort)0;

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
