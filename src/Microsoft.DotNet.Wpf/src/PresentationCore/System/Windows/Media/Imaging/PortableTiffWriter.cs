// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using System.Buffers.Binary;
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

        internal static void Write(Stream stream, IList<BitmapFrame> frames, Func<BitmapFrame, IReadOnlyDictionary<string, object>> getMetadata)
        {
            // Offsets count from the start of the file. Building it in memory also leaves the target untouched if a frame cannot be written.
            using var file = new MemoryStream();
            file.Write([(byte)'I', (byte)'I', 42, 0, 0, 0, 0, 0]); // little-endian
            long pointer = 4;
            foreach (BitmapFrame frame in frames)
            {
                pointer = WritePage(file, frame, getMetadata(frame), pointer);
            }

            file.WriteTo(stream);
        }

        /// <summary>Appends a page and stores its place at <paramref name="pointer"/>. Returns where the place of the next page belongs.</summary>
        private static long WritePage(MemoryStream file, BitmapSource source, IReadOnlyDictionary<string, object> metadata, long pointer)
        {
            byte[] rows = GetRows(source, out uint photometric, out int channels, out int bits);
            uint data = checked((uint)file.Position);
            file.Write(rows);
            List<(ushort Tag, ushort Type, uint[] Values)> tags =
            [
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
            ];
            if (photometric == PaletteColor)
            {
                tags.Add((320, Short, GetColorMap(source.Palette, bits)));
            }

            if (channels == 4)
            {
                tags.Add((338, Short, [2])); // the fourth sample is straight alpha
            }

            List<PortableExif.Entry> entries = tags.ConvertAll(tag => new PortableExif.Entry(tag.Tag, tag.Type, GetBytes(tag.Type, tag.Values)));
            if (metadata != null)
            {
                entries.AddRange(PortableExif.GetEntries(metadata, PortableExif.TiffRoot, file).FindAll(entry => !DescribesPixels(entry.Tag)));
            }

            PortableExif.WriteDirectory(file, entries, pointer);
            return file.Length - 4;
        }

        // Where and how the pixels are stored depends on this writer, not on the file that the metadata comes from.
        private static bool DescribesPixels(ushort tag) => tag is (>= 254 and <= 259) or 262 or 266 or 273 or (>= 277 and <= 284) or (>= 288 and <= 293)
            or 296 or 301 or 317 or (>= 320 and <= 325) or 330 or (>= 338 and <= 347) or (>= 512 and <= 532) or 34675;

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

        private static byte[] GetBytes(ushort type, uint[] values)
        {
            int size = type == Short ? 2 : 4;
            byte[] bytes = new byte[values.Length * size];
            for (int i = 0; i < values.Length; i++)
            {
                if (type == Short)
                {
                    BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(i * size), (ushort)values[i]);
                }
                else
                {
                    BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(i * size), values[i]);
                }
            }

            return bytes;
        }
    }
}
