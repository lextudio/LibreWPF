// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using System.IO;

namespace System.Windows.Media.Imaging
{
    /// <summary>
    /// Writes bitmaps as the frames of a GIF where no WIC encoder exists. A frame with at most 256 colors keeps them, others get a palette of their
    /// own and are dithered. A pixel is either opaque or transparent, with the limit at half opacity.
    /// </summary>
    internal static class PortableGifWriter
    {
        private const int MaximumCode = 4095;

        internal static void Write(Stream stream, IList<BitmapFrame> frames)
        {
            int screenWidth = 0, screenHeight = 0;
            foreach (BitmapFrame frame in frames)
            {
                if (frame.PixelWidth > ushort.MaxValue || frame.PixelHeight > ushort.MaxValue)
                {
                    throw new NotSupportedException("A GIF holds at most 65535 pixels in each direction.");
                }

                screenWidth = Math.Max(screenWidth, frame.PixelWidth);
                screenHeight = Math.Max(screenHeight, frame.PixelHeight);
            }

            // Everything that can fail does so before the first byte is written.
            using var output = new MemoryStream();
            output.Write("GIF89a"u8);
            WriteUInt16(output, screenWidth);
            WriteUInt16(output, screenHeight);
            output.Write([0x70, 0, 0]); // no global color table, 8 bits of color resolution
            foreach (BitmapFrame frame in frames)
            {
                WriteFrame(output, frame, frames.Count > 1);
            }

            output.WriteByte(0x3B);
            output.WriteTo(stream);
        }

        private static void WriteFrame(Stream output, BitmapSource source, bool isOneOfMany)
        {
            List<Color> colors = ChooseColors(source, out int transparent);
            PortableBitmapTransform.Buffer pixels = PortableBitmapTransform.Convert(source, PixelFormats.Indexed8, new BitmapPalette(colors), 50);

            int bits = 1;
            while (1 << bits < colors.Count)
            {
                bits++;
            }

            // Each frame stands for itself: what it shows is cleared before the next one is drawn (disposal method 2).
            if (transparent >= 0 || isOneOfMany)
            {
                output.Write([0x21, 0xF9, 4, (byte)((isOneOfMany ? 2 << 2 : 0) | (transparent >= 0 ? 1 : 0)), 0, 0, (byte)Math.Max(transparent, 0), 0]);
            }

            output.WriteByte(0x2C);
            WriteUInt16(output, 0);
            WriteUInt16(output, 0);
            WriteUInt16(output, pixels.Width);
            WriteUInt16(output, pixels.Height);
            output.WriteByte((byte)(0x80 | (bits - 1)));
            for (int i = 0; i < 1 << bits; i++)
            {
                Color color = i < colors.Count ? colors[i] : default;
                output.Write([color.R, color.G, color.B]);
            }

            WriteCompressed(output, pixels.Pixels, Math.Max(bits, 2));
        }

        private static List<Color> ChooseColors(BitmapSource source, out int transparent)
        {
            var distinct = new Dictionary<int, Color>();
            var quantizer = new PortableColorQuantizer();
            bool hasTransparent = false;
            byte[] pixels = PortablePixelRow.CopyPixels(source, out int stride);
            ushort[] samples = new ushort[checked(source.PixelWidth * 4)];
            for (int y = 0; y < source.PixelHeight; y++)
            {
                PortablePixelRow.Read(pixels.AsSpan(y * stride, stride), source.Format, source.Palette, samples);
                for (int x = 0; x < samples.Length; x += 4)
                {
                    if (samples[x + 3] < (ushort.MaxValue + 1) / 2)
                    {
                        hasTransparent = true;
                        continue;
                    }

                    Color color = Color.FromRgb(PortablePixelRow.ToByte(samples[x]), PortablePixelRow.ToByte(samples[x + 1]), PortablePixelRow.ToByte(samples[x + 2]));
                    quantizer.Add(color);
                    if (distinct.Count <= 256)
                    {
                        distinct.TryAdd((color.R << 16) | (color.G << 8) | color.B, color);
                    }
                }
            }

            int limit = hasTransparent ? 255 : 256;
            List<Color> colors = distinct.Count == 0 ? [] : distinct.Count <= limit ? [.. distinct.Values] : quantizer.Choose(limit);
            transparent = hasTransparent ? colors.Count : -1;
            if (hasTransparent)
            {
                colors.Add(Color.FromArgb(0, 0, 0, 0));
            }

            return colors;
        }

        private static void WriteCompressed(Stream output, byte[] indices, int minimumBits)
        {
            output.WriteByte((byte)minimumBits);
            int clear = 1 << minimumBits;
            var codes = new CodeWriter(output);
            var children = new Dictionary<int, int>();
            int width = minimumBits + 1;
            int next = clear + 2;
            codes.Write(clear, width);
            int prefix = indices[0];
            for (int i = 1; i < indices.Length; i++)
            {
                int key = (prefix << 8) | indices[i];
                if (children.TryGetValue(key, out int code))
                {
                    prefix = code;
                    continue;
                }

                codes.Write(prefix, width);
                if (next <= MaximumCode)
                {
                    children.Add(key, next);
                    width += next == 1 << width ? 1 : 0;
                    next++;
                }
                else
                {
                    codes.Write(clear, width);
                    children.Clear();
                    width = minimumBits + 1;
                    next = clear + 2;
                }

                prefix = indices[i];
            }

            // A decoder learns one more code from the last one, which can widen the end code.
            codes.Write(prefix, width);
            width += next <= MaximumCode && next == 1 << width ? 1 : 0;
            codes.Write(clear + 1, width);
            codes.Finish();
        }

        private static void WriteUInt16(Stream output, int value)
        {
            output.WriteByte((byte)value);
            output.WriteByte((byte)(value >> 8));
        }

        // Codes of varying width, low bits first, in blocks of at most 255 bytes.
        private struct CodeWriter(Stream output)
        {
            private readonly byte[] _block = new byte[255];
            private int _length;
            private int _pending;
            private int _pendingBits;

            internal void Write(int code, int width)
            {
                _pending |= code << _pendingBits;
                _pendingBits += width;
                while (_pendingBits >= 8)
                {
                    AddByte();
                }
            }

            internal void Finish()
            {
                if (_pendingBits > 0)
                {
                    AddByte();
                }

                WriteBlock();
                output.WriteByte(0);
            }

            private void AddByte()
            {
                _block[_length++] = (byte)_pending;
                _pending >>= 8;
                _pendingBits -= 8;
                if (_length == _block.Length)
                {
                    WriteBlock();
                }
            }

            private void WriteBlock()
            {
                if (_length != 0)
                {
                    output.WriteByte((byte)_length);
                    output.Write(_block, 0, _length);
                    _length = 0;
                }
            }
        }
    }
}
