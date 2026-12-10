// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using System.IO;
using MS.Internal;

namespace System.Windows.Media.Imaging
{
    /// <summary>
    /// Writes bitmaps as the pages of a TIFF where no WIC encoder exists. The data is not compressed, whatever
    /// <see cref="TiffBitmapEncoder.Compression"/> asks for. Indexed formats keep their depth and palette, others are saved with 8 bits per sample.
    /// </summary>
    internal static class PortableTiffWriter
    {
        private const ushort Short = 3, Long = 4, Rational = 5;
        private const uint BlackIsZero = 1, Rgb = 2, PaletteColor = 3;

        internal static void Write(Stream stream, IList<BitmapFrame> frames)
        {
            // Offsets count from the start of the file. Building it in memory also leaves the target untouched if a frame cannot be written.
            using var file = new MemoryStream();
            using var writer = new BinaryWriter(file); // little-endian
            writer.Write("II*\0"u8);
            long pointer = file.Position;
            writer.Write(0u);
            foreach (BitmapFrame frame in frames)
            {
                pointer = WritePage(file, writer, frame, pointer);
            }

            file.WriteTo(stream);
        }

        /// <summary>Appends a page and stores its place at <paramref name="pointer"/>. Returns where the place of the next page belongs.</summary>
        private static long WritePage(MemoryStream file, BinaryWriter writer, BitmapSource source, long pointer)
        {
            byte[] rows = GetRows(source, out uint photometric, out int channels, out int bits);
            uint data = checked((uint)file.Position);
            writer.Write(rows);
            var tags = new List<(ushort Tag, ushort Type, uint[] Values)>
            {
                (256, Long, [(uint)source.PixelWidth]),
                (257, Long, [(uint)source.PixelHeight]),
                (258, Short, channels switch { 1 => [(uint)bits], 3 => [8, 8, 8], _ => [8, 8, 8, 8] }),
                (259, Short, [1]), // not compressed
                (262, Short, [photometric]),
                (273, Long, [data]),
                (277, Short, [(uint)channels]),
                (278, Long, [(uint)source.PixelHeight]),
                (279, Long, [(uint)rows.Length]),
                (282, Rational, GetResolution(source.DpiX)),
                (283, Rational, GetResolution(source.DpiY)),
                (296, Short, [2]), // per inch
            };
            if (photometric == PaletteColor)
            {
                tags.Add((320, Short, GetColorMap(source.Palette, bits)));
            }

            if (channels == 4)
            {
                tags.Add((338, Short, [2])); // the fourth sample is straight alpha
            }

            // Values of more than four bytes stand outside the directory.
            var offsets = new uint[tags.Count];
            for (int i = 0; i < offsets.Length; i++)
            {
                if (GetSize(tags[i].Type, tags[i].Values) > 4)
                {
                    offsets[i] = Align(file, writer);
                    WriteValues(writer, tags[i].Type, tags[i].Values);
                }
            }

            uint directory = Align(file, writer);
            writer.Write((ushort)tags.Count);
            for (int i = 0; i < offsets.Length; i++)
            {
                (ushort tag, ushort type, uint[] values) = tags[i];
                writer.Write(tag);
                writer.Write(type);
                writer.Write((uint)(type == Rational ? values.Length / 2 : values.Length));
                if (offsets[i] != 0)
                {
                    writer.Write(offsets[i]);
                }
                else
                {
                    WriteValues(writer, type, values);
                    writer.Write(new byte[4 - GetSize(type, values)]);
                }
            }

            long next = file.Position;
            writer.Write(0u);
            file.Position = pointer;
            writer.Write(directory);
            file.Position = file.Length;
            return next;
        }

        private static byte[] GetRows(BitmapSource source, out uint photometric, out int channels, out int bits)
        {
            PixelFormat format = source.Format;
            bits = 8;
            if (format.Palettized && IsOpaque(source.Palette))
            {
                (photometric, channels, bits) = (PaletteColor, 1, format.BitsPerPixel);
                return PortablePixelRow.CopyPixels(source, out _);
            }

            bool isGray = format.Format is PixelFormatEnum.BlackWhite or PixelFormatEnum.Gray2 or PixelFormatEnum.Gray4 or PixelFormatEnum.Gray8
                or PixelFormatEnum.Gray16 or PixelFormatEnum.Gray32Float;
            channels = isGray ? 1 : format.Palettized || PortablePixelRow.HasAlpha(format) ? 4 : 3;
            photometric = isGray ? BlackIsZero : Rgb;

            byte[] pixels = PortablePixelRow.CopyPixels(source, out int stride);
            byte[] rows = new byte[checked(source.PixelWidth * channels * source.PixelHeight)];
            ushort[] samples = new ushort[checked(source.PixelWidth * 4)];
            int target = 0;
            for (int y = 0; y < source.PixelHeight; y++)
            {
                PortablePixelRow.Read(pixels.AsSpan(y * stride, stride), format, source.Palette, samples);
                for (int x = 0; x < samples.Length; x += 4)
                {
                    for (int channel = 0; channel < channels; channel++)
                    {
                        rows[target++] = PortablePixelRow.ToByte(samples[x + channel]);
                    }
                }
            }

            return rows;
        }

        private static bool IsOpaque(BitmapPalette palette)
        {
            if (palette == null || palette.Colors.Count == 0)
            {
                throw new InvalidOperationException(SR.Image_IndexedPixelFormatRequiresPalette);
            }

            foreach (Color color in palette.Colors)
            {
                if (color.A != byte.MaxValue)
                {
                    return false;
                }
            }

            return true;
        }

        // All red values, then all green, then all blue, of 16 bits each.
        private static uint[] GetColorMap(BitmapPalette palette, int bits)
        {
            int size = 1 << bits;
            var map = new uint[size * 3];
            for (int i = 0; i < Math.Min(size, palette.Colors.Count); i++)
            {
                Color color = palette.Colors[i];
                map[i] = color.R * 257u;
                map[size + i] = color.G * 257u;
                map[(size * 2) + i] = color.B * 257u;
            }

            return map;
        }

        private static uint[] GetResolution(double dpi) => [(uint)Math.Clamp(Math.Round(dpi * 1000), 1, uint.MaxValue), 1000];

        private static int GetSize(ushort type, uint[] values) => values.Length * (type == Short ? 2 : 4);

        private static uint Align(MemoryStream file, BinaryWriter writer)
        {
            if ((file.Position & 1) != 0)
            {
                writer.Write((byte)0);
            }

            return checked((uint)file.Position);
        }

        private static void WriteValues(BinaryWriter writer, ushort type, uint[] values)
        {
            foreach (uint value in values)
            {
                if (type == Short)
                {
                    writer.Write((ushort)value);
                }
                else
                {
                    writer.Write(value);
                }
            }
        }
    }
}
