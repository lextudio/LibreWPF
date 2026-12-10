// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using System.Numerics;
using MS.Internal;

namespace System.Windows.Media.Imaging
{
    /// <summary>
    /// Crops, scales, rotates and converts bitmaps where there is no WIC clipper, scaler, flip rotator or format converter.
    /// </summary>
    /// <remarks>The result is a copy: unlike a WIC chain, it does not follow later changes of a writeable source.</remarks>
    internal static class PortableBitmapTransform
    {
        /// <summary>Pixels with rows of <see cref="Stride"/> bytes, padded to whole bytes only.</summary>
        internal readonly struct Buffer
        {
            internal Buffer(int width, int height, PixelFormat format, BitmapPalette palette)
            {
                Width = width;
                Height = height;
                Format = format;
                Palette = format.Palettized ? palette : null;
                Stride = checked(((width * format.BitsPerPixel) + 7) / 8);
                Pixels = new byte[checked(Stride * height)];
            }

            internal int Width { get; }
            internal int Height { get; }
            internal PixelFormat Format { get; }
            internal BitmapPalette Palette { get; }
            internal int Stride { get; }
            internal byte[] Pixels { get; }

            internal Span<byte> Row(int y) => Pixels.AsSpan(y * Stride, Stride);

            internal void SetAsPixelsOf(BitmapSource target, double dpiX, double dpiY) =>
                target.InitializeManagedPixelBuffer(Width, Height, dpiX, dpiY, Format, Palette, Pixels, Stride);
        }

        internal static Buffer Crop(BitmapSource source, Int32Rect rect)
        {
            if (rect.X < 0 || rect.Y < 0 || rect.Width <= 0 || rect.Height <= 0 ||
                rect.X > source.PixelWidth - rect.Width || rect.Y > source.PixelHeight - rect.Height)
            {
                HRESULT.Check(MS.Win32.NativeMethods.E_INVALIDARG); // as the WIC clipper
            }

            var result = new Buffer(rect.Width, rect.Height, source.Format, source.Palette);
            source.CopyPixels(rect, result.Pixels, result.Stride, 0);
            return result;
        }

        private static Buffer Copy(BitmapSource source) => Crop(source, new Int32Rect(0, 0, source.PixelWidth, source.PixelHeight));

        // ---- Scale, flip and rotate ----------------------------------------------------------------------------------------------------------

        internal static Buffer Transform(BitmapSource source, double scaleX, double scaleY, WICBitmapTransformOptions options)
        {
            Buffer pixels = Copy(source);
            if (!DoubleUtil.IsOne(scaleX) || !DoubleUtil.IsOne(scaleY))
            {
                pixels = Scale(pixels, ScaledLength(scaleX, pixels.Width), ScaledLength(scaleY, pixels.Height));
            }

            return options == WICBitmapTransformOptions.WICBitmapTransformRotate0 ? pixels : FlipAndRotate(pixels, options);
        }

        private static int ScaledLength(double scale, int length)
        {
            double scaled = (scale * length) + 0.5;
            if (!(scaled < int.MaxValue))
            {
                HRESULT.Check((int)WinCodecErrors.WINCODEC_ERR_VALUEOVERFLOW);
            }

            return Math.Max(1, (int)scaled);
        }

        // The flips come first, then the clockwise rotation.
        private static Buffer FlipAndRotate(Buffer source, WICBitmapTransformOptions options)
        {
            int turns = (int)options & 3;
            bool flipX = (options & WICBitmapTransformOptions.WICBitmapTransformFlipHorizontal) != 0;
            bool flipY = (options & WICBitmapTransformOptions.WICBitmapTransformFlipVertical) != 0;
            bool swap = (turns & 1) != 0;
            var result = new Buffer(swap ? source.Height : source.Width, swap ? source.Width : source.Height, source.Format, source.Palette);

            int bits = source.Format.BitsPerPixel;
            int bytes = bits / 8;
            for (int y = 0; y < result.Height; y++)
            {
                Span<byte> target = result.Row(y);
                for (int x = 0; x < result.Width; x++)
                {
                    (int sourceX, int sourceY) = turns switch
                    {
                        0 => (x, y),
                        1 => (y, source.Height - 1 - x),
                        2 => (source.Width - 1 - x, source.Height - 1 - y),
                        _ => (source.Width - 1 - y, x),
                    };
                    sourceX = flipX ? source.Width - 1 - sourceX : sourceX;
                    sourceY = flipY ? source.Height - 1 - sourceY : sourceY;

                    ReadOnlySpan<byte> row = source.Row(sourceY);
                    if (bits >= 8)
                    {
                        row.Slice(sourceX * bytes, bytes).CopyTo(target.Slice(x * bytes));
                    }
                    else
                    {
                        PortablePixelRow.SetPackedSample(target, x, bits, PortablePixelRow.PackedSample(row, sourceX, bits));
                    }
                }
            }

            return result;
        }

        /// <summary>
        /// Averages the covered area when an axis shrinks and interpolates when it grows. WIC's Fant scaler is of this kind; its exact pixels
        /// are not reproduced. Formats that cannot hold the new colors (a palette, or fewer than 8 bits of gray) become Bgra32 or Gray8.
        /// </summary>
        private static Buffer Scale(Buffer source, int width, int height)
        {
            PixelFormat format = source.Format.Palettized ? PixelFormats.Bgra32 : source.Format.BitsPerPixel < 8 ? PixelFormats.Gray8 : source.Format;
            var result = new Buffer(width, height, format, null);
            bool linear = PortablePixelRow.IsFloat(format);
            (int Start, float[] Weights)[] columns = Axis(source.Width, width);
            (int Start, float[] Weights)[] rows = Axis(source.Height, height);

            var sourceRow = new Vector4[source.Width];
            var sum = new Vector4[width];
            ushort[] samples = new ushort[Math.Max(source.Width, width) * 4];

            // Successive rows of the result share at most two rows of the source, which are neighbors.
            Vector4[][] resampled = [new Vector4[width], new Vector4[width]];
            int[] resampledRows = [-1, -1];

            for (int y = 0; y < height; y++)
            {
                Array.Clear(sum);
                for (int i = 0; i < rows[y].Weights.Length; i++)
                {
                    int sourceY = rows[y].Start + i;
                    Vector4[] line = resampled[sourceY & 1];
                    if (resampledRows[sourceY & 1] != sourceY)
                    {
                        resampledRows[sourceY & 1] = sourceY;
                        ReadPremultiplied(source.Row(sourceY), source, linear, samples, sourceRow);
                        for (int x = 0; x < width; x++)
                        {
                            Vector4 pixel = Vector4.Zero;
                            (int start, float[] weights) = columns[x];
                            for (int j = 0; j < weights.Length; j++)
                            {
                                pixel += sourceRow[start + j] * weights[j];
                            }

                            line[x] = pixel;
                        }
                    }

                    float weight = rows[y].Weights[i];
                    for (int x = 0; x < width; x++)
                    {
                        sum[x] += line[x] * weight;
                    }
                }

                for (int x = 0; x < width; x++)
                {
                    float alpha = sum[x].W;
                    sum[x] = alpha > 0 ? new Vector4(sum[x].X / alpha, sum[x].Y / alpha, sum[x].Z / alpha, alpha) : Vector4.Zero;
                }

                if (linear)
                {
                    PortablePixelRow.WriteLinear(sum, format, result.Row(y));
                }
                else
                {
                    for (int x = 0; x < width; x++)
                    {
                        for (int channel = 0; channel < 4; channel++)
                        {
                            samples[(x * 4) + channel] = PortablePixelRow.FromUnit(sum[x][channel]);
                        }
                    }

                    PortablePixelRow.Write(samples.AsSpan(0, width * 4), format, result.Row(y));
                }
            }

            return result;
        }

        private static void ReadPremultiplied(ReadOnlySpan<byte> row, Buffer source, bool linear, ushort[] samples, Vector4[] pixels)
        {
            if (linear)
            {
                PortablePixelRow.ReadLinear(row, source.Format, pixels);
            }
            else
            {
                PortablePixelRow.Read(row, source.Format, source.Palette, samples.AsSpan(0, pixels.Length * 4));
            }

            for (int x = 0; x < pixels.Length; x++)
            {
                Vector4 pixel = linear
                    ? pixels[x]
                    : new Vector4(samples[x * 4], samples[(x * 4) + 1], samples[(x * 4) + 2], samples[(x * 4) + 3]) / ushort.MaxValue;
                pixels[x] = new Vector4(pixel.X * pixel.W, pixel.Y * pixel.W, pixel.Z * pixel.W, pixel.W);
            }
        }

        // For each position of the result: the first source position, and the weights from there, which add up to 1.
        private static (int Start, float[] Weights)[] Axis(int source, int target)
        {
            var axis = new (int, float[])[target];
            double step = (double)source / target;
            for (int i = 0; i < target; i++)
            {
                if (target >= source)
                {
                    double position = Math.Clamp(((i + 0.5) * step) - 0.5, 0, source - 1);
                    int start = (int)position;
                    float second = (float)(position - start);
                    axis[i] = (start, second > 0 && start + 1 < source ? [1 - second, second] : [1]);
                }
                else
                {
                    double from = i * step;
                    double to = Math.Min(source, (i + 1) * step);
                    int start = (int)from;
                    float[] weights = new float[Math.Min(source, (int)Math.Ceiling(to)) - start];
                    float total = 0;
                    for (int j = 0; j < weights.Length; j++)
                    {
                        weights[j] = (float)(Math.Min(to, start + j + 1) - Math.Max(from, start + j));
                        total += weights[j];
                    }

                    for (int j = 0; j < weights.Length; j++)
                    {
                        weights[j] /= total;
                    }

                    axis[i] = (start, weights);
                }
            }

            return axis;
        }

        // ---- Convert -------------------------------------------------------------------------------------------------------------------------

        /// <param name="alphaThreshold">
        /// In percent: a pixel of lower opacity becomes the transparent color of <paramref name="palette"/>, if it has one.
        /// </param>
        internal static Buffer Convert(BitmapSource source, PixelFormat format, BitmapPalette palette, double alphaThreshold)
        {
            if (format.Palettized && (palette == null || palette.Colors.Count > 1 << format.BitsPerPixel))
            {
                HRESULT.Check(MS.Win32.NativeMethods.E_INVALIDARG);
            }

            Buffer from = Copy(source);
            if (from.Format == format && (!format.Palettized || HaveSameColors(from.Palette, palette)))
            {
                return from;
            }

            var result = new Buffer(from.Width, from.Height, format, palette);

            // A format without alpha takes premultiplied colors as they are, which is the picture on black.
            PixelFormat readFormat = PortablePixelRow.HasAlpha(format) ? from.Format : PortablePixelRow.WithoutPremultiplication(from.Format);
            if (PortablePixelRow.IsFloat(readFormat) && PortablePixelRow.IsFloat(format))
            {
                var pixels = new Vector4[from.Width];
                for (int y = 0; y < from.Height; y++)
                {
                    PortablePixelRow.ReadLinear(from.Row(y), readFormat, pixels);
                    PortablePixelRow.WriteLinear(pixels, format, result.Row(y));
                }

                return result;
            }

            ushort[] samples = new ushort[from.Width * 4];
            Ditherer ditherer = format.Palettized
                ? new Ditherer(palette.Colors, from.Width, alphaThreshold)
                : format.BitsPerPixel < 8 ? new Ditherer(GrayLevels(format.BitsPerPixel), from.Width, 0) : null;
            for (int y = 0; y < from.Height; y++)
            {
                PortablePixelRow.Read(from.Row(y), readFormat, from.Palette, samples);
                if (ditherer == null)
                {
                    PortablePixelRow.Write(samples, format, result.Row(y));
                    continue;
                }

                if (!format.Palettized)
                {
                    PortablePixelRow.MakeGray(samples);
                }

                ditherer.Write(samples, result.Row(y), format.BitsPerPixel);
            }

            return result;
        }

        /// <summary>Takes the pixels of <paramref name="source"/> as colors of one profile and gives the same colors in another.</summary>
        internal static Buffer ConvertColors(BitmapSource source, ColorContext from, ColorContext to, PixelFormat format)
        {
            PortableColorProfile sourceProfile = from.PortableProfile, targetProfile = to.PortableProfile;
            if (format.Palettized || format.BitsPerPixel < 8 || sourceProfile == null || targetProfile == null)
            {
                throw new NotSupportedException("Portable color conversion needs two valid color profiles and a pixel format without a palette.");
            }

            // Four samples hold red, green, blue and alpha, or the four inks.
            int sourceChannels = CountColors(source.Format, sourceProfile), targetChannels = CountColors(format, targetProfile);

            Buffer pixels = Copy(source);
            var result = new Buffer(pixels.Width, pixels.Height, format, null);
            ushort[] samples = new ushort[checked(pixels.Width * 4)];
            Span<float> color = stackalloc float[4];
            Span<float> converted = stackalloc float[4];
            for (int y = 0; y < pixels.Height; y++)
            {
                if (sourceChannels == 4)
                {
                    ReadInks(pixels.Row(y), samples);
                }
                else
                {
                    PortablePixelRow.Read(pixels.Row(y), pixels.Format, pixels.Palette, samples);
                }

                bool isFirst = true;
                long previous = 0;
                for (int x = 0; x < samples.Length; x += 4)
                {
                    // Neighbors often have the same color.
                    long key = ((long)samples[x] << 32) | ((long)samples[x + 1] << 16) | samples[x + 2] | (sourceChannels == 4 ? (long)samples[x + 3] << 48 : 0);
                    if (key != previous || isFirst)
                    {
                        isFirst = false;
                        previous = key;
                        for (int i = 0; i < sourceChannels; i++)
                        {
                            color[i] = samples[x + i] / (float)ushort.MaxValue;
                        }

                        sourceProfile.Convert(color, targetProfile, converted);
                        if (targetProfile.Channels == 1)
                        {
                            converted.Slice(1).Fill(converted[0]);
                        }
                    }

                    for (int i = 0; i < targetChannels; i++)
                    {
                        samples[x + i] = PortablePixelRow.FromUnit(converted[i]);
                    }

                    if (sourceChannels == 4 && targetChannels == 3)
                    {
                        samples[x + 3] = ushort.MaxValue;
                    }
                }

                if (targetChannels == 4)
                {
                    WriteInks(samples, result.Row(y));
                }
                else
                {
                    PortablePixelRow.Write(samples, format, result.Row(y));
                }
            }

            return result;
        }

        private static int CountColors(PixelFormat format, PortableColorProfile profile)
        {
            bool hasInks = format.Format == PixelFormatEnum.Cmyk32;
            if (profile.Channels is not (1 or 3 or 4) || hasInks != (profile.Channels == 4))
            {
                throw new NotSupportedException($"The color profile does not fit the pixel format '{format}'.");
            }

            return hasInks ? 4 : 3;
        }

        private static void ReadInks(ReadOnlySpan<byte> row, Span<ushort> samples)
        {
            for (int i = 0; i < samples.Length; i++)
            {
                samples[i] = (ushort)(row[i] * 257);
            }
        }

        private static void WriteInks(ReadOnlySpan<ushort> samples, Span<byte> row)
        {
            for (int i = 0; i < samples.Length; i++)
            {
                row[i] = PortablePixelRow.ToByte(samples[i]);
            }
        }

        private static bool HaveSameColors(BitmapPalette first, BitmapPalette second)
        {
            if (first == null || second == null || first.Colors.Count != second.Colors.Count)
            {
                return false;
            }

            for (int i = 0; i < first.Colors.Count; i++)
            {
                if (first.Colors[i] != second.Colors[i])
                {
                    return false;
                }
            }

            return true;
        }

        private static Color[] GrayLevels(int bits)
        {
            var levels = new Color[1 << bits];
            for (int i = 0; i < levels.Length; i++)
            {
                byte level = (byte)(i * 255 / (levels.Length - 1));
                levels[i] = Color.FromRgb(level, level, level);
            }

            return levels;
        }

        /// <summary>Picks the nearest color and spreads the error over the neighbors (Floyd and Steinberg), as WPF asks of WIC.</summary>
        private sealed class Ditherer
        {
            private readonly Color[] _colors;
            private readonly int _transparent = -1;
            private readonly double _threshold;
            private readonly (int Key, int Index)[] _cache = new (int, int)[4096];

            // One more element at each end, so that the errors of the first and last pixel need no checks.
            private Vector3[] _errors;
            private Vector3[] _nextErrors;

            internal Ditherer(IList<Color> colors, int width, double alphaThreshold)
            {
                _colors = [.. colors];
                for (int i = 0; i < _colors.Length && _transparent < 0; i++)
                {
                    _transparent = _colors[i].A == 0 ? i : -1;
                }

                _threshold = alphaThreshold / 100 * ushort.MaxValue;
                _errors = new Vector3[width + 2];
                _nextErrors = new Vector3[width + 2];
                Array.Fill(_cache, (-1, 0));
            }

            internal void Write(ReadOnlySpan<ushort> rgba, Span<byte> row, int bits)
            {
                Array.Clear(_nextErrors);
                for (int x = 0; x < rgba.Length / 4; x++)
                {
                    ReadOnlySpan<ushort> pixel = rgba.Slice(x * 4, 4);
                    if (_transparent >= 0 && pixel[3] < _threshold)
                    {
                        PortablePixelRow.SetPackedSample(row, x, bits, _transparent);
                        continue;
                    }

                    Vector3 wanted = Vector3.Clamp((new Vector3(pixel[0], pixel[1], pixel[2]) / 257) + _errors[x + 1], Vector3.Zero, new Vector3(255));
                    int index = Nearest((int)(wanted.X + 0.5f), (int)(wanted.Y + 0.5f), (int)(wanted.Z + 0.5f));
                    PortablePixelRow.SetPackedSample(row, x, bits, index);

                    Vector3 error = (wanted - new Vector3(_colors[index].R, _colors[index].G, _colors[index].B)) / 16;
                    _errors[x + 2] += error * 7;
                    _nextErrors[x] += error * 3;
                    _nextErrors[x + 1] += error * 5;
                    _nextErrors[x + 2] += error;
                }

                (_errors, _nextErrors) = (_nextErrors, _errors);
            }

            private int Nearest(int red, int green, int blue)
            {
                int key = (red << 16) | (green << 8) | blue;
                ref (int Key, int Index) cached = ref _cache[(key ^ (key >> 7) ^ (key >> 14)) & 4095];
                if (cached.Key != key)
                {
                    int nearest = 0;
                    int smallest = int.MaxValue;
                    for (int i = 0; i < _colors.Length; i++)
                    {
                        int r = _colors[i].R - red, g = _colors[i].G - green, b = _colors[i].B - blue;
                        int distance = (r * r) + (g * g) + (b * b);

                        // The transparent color is only for pixels below the threshold, unless there is no other.
                        if (distance < smallest && (_colors[i].A != 0 || _colors.Length == 1))
                        {
                            smallest = distance;
                            nearest = i;
                        }
                    }

                    cached = (key, nearest);
                }

                return cached.Index;
            }
        }
    }
}
