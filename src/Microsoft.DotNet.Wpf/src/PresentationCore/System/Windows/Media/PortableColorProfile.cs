// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using System.Buffers.Binary;
using System.IO;
using System.Resources;
using MS.Win32;

namespace System.Windows.Media
{
    /// <summary>
    /// An ICC profile where there is no Windows Color System. Any profile can be opened and described. Colors are converted for RGB profiles with a
    /// matrix and tone curves, for gray profiles, and with the tables of other profiles, such as those of printers (CMYK).
    /// </summary>
    internal sealed partial class PortableColorProfile
    {
        private const int HeaderSize = 128;

        private static PortableColorProfile s_srgb;

        private readonly Dictionary<uint, (int Offset, int Length)> _tags = [];
        private ToneCurve[] _curves;
        private double[] _toConnection;   // the matrix from linear red, green and blue to XYZ, in rows
        private double[] _fromConnection;
        private Table _toConnectionTable;  // in place of the curves and the matrix
        private Table _fromConnectionTable;

        private PortableColorProfile(byte[] data)
        {
            Data = data;
        }

        internal byte[] Data { get; }

        internal UnsafeNativeMethods.PROFILEHEADER Header { get; private set; }

        private bool IsGray => Header.phDataColorSpace == NativeMethods.ColorSpace.SPACE_GRAY;

        internal int Channels => Header.phDataColorSpace switch
        {
            NativeMethods.ColorSpace.SPACE_GRAY => 1,
            NativeMethods.ColorSpace.SPACE_2_CHANNEL => 2,
            NativeMethods.ColorSpace.SPACE_CMYK or NativeMethods.ColorSpace.SPACE_4_CHANNEL => 4,
            NativeMethods.ColorSpace.SPACE_5_CHANNEL => 5,
            NativeMethods.ColorSpace.SPACE_6_CHANNEL => 6,
            NativeMethods.ColorSpace.SPACE_7_CHANNEL => 7,
            NativeMethods.ColorSpace.SPACE_8_CHANNEL => 8,
            _ => 3,
        };

        /// <summary>The sRGB profile that WPF carries.</summary>
        internal static PortableColorProfile Srgb => s_srgb ??= TryOpen((byte[])new ResourceManager("ColorProfiles", typeof(PortableColorProfile).Assembly).GetObject("sRGB_icm"));

        /// <summary>Null if <paramref name="data"/> is not an ICC profile.</summary>
        internal static PortableColorProfile TryOpen(ReadOnlySpan<byte> data)
        {
            if (data.Length < HeaderSize + 4 || Read(data, 36) != 0x61637370) // 'acsp'
            {
                return null;
            }

            uint size = Read(data, 0);
            uint count = Read(data, HeaderSize);
            if (size > data.Length || size < HeaderSize + 4 || count > (size - HeaderSize - 4) / 12)
            {
                return null;
            }

            var profile = new PortableColorProfile(data.Slice(0, (int)size).ToArray());
            for (int i = 0; i < count; i++)
            {
                int entry = HeaderSize + 4 + (i * 12);
                uint offset = Read(data, entry + 4), length = Read(data, entry + 8);
                if (offset > size || length > size - offset)
                {
                    return null;
                }

                profile._tags.TryAdd(Read(data, entry), ((int)offset, (int)length));
            }

            profile.Header = new UnsafeNativeMethods.PROFILEHEADER
            {
                phSize = size,
                phCMMType = Read(data, 4),
                phVersion = Read(data, 8),
                phClass = Read(data, 12),
                phDataColorSpace = (NativeMethods.ColorSpace)Read(data, 16),
                phConnectionSpace = Read(data, 20),
                phDateTime_0 = Read(data, 24),
                phDateTime_1 = Read(data, 28),
                phDateTime_2 = Read(data, 32),
                phSignature = Read(data, 36),
                phPlatform = Read(data, 40),
                phProfileFlags = Read(data, 44),
                phManufacturer = Read(data, 48),
                phModel = Read(data, 52),
                phAttributes_0 = Read(data, 56),
                phAttributes_1 = Read(data, 60),
                phRenderingIntent = Read(data, 64),
                phIlluminant_0 = Read(data, 68),
                phIlluminant_1 = Read(data, 72),
                phIlluminant_2 = Read(data, 76),
                phCreator = Read(data, 80),
            };
            return profile;
        }

        /// <summary>Converts a color with a value from 0 to 1 for each channel. Colors that <paramref name="target"/> cannot show are clipped.</summary>
        internal void Convert(ReadOnlySpan<float> color, PortableColorProfile target, Span<float> result)
        {
            EnsureToConnection();
            target.EnsureFromConnection();
            if (color.Length < Channels || result.Length < target.Channels)
            {
                throw new NotSupportedException("The color does not have the channels of its color profile.");
            }

            result.Clear();
            if (ReferenceEquals(this, target) || Data.AsSpan().SequenceEqual(target.Data))
            {
                for (int i = 0; i < Channels; i++)
                {
                    result[i] = Math.Clamp(color[i], 0, 1);
                }

                return;
            }

            // The connection space is XYZ relative to the white point of the medium: white has Y = 1 and a gray has the tint of white (D50).
            double x, y, z;
            if (_toConnectionTable != null)
            {
                (x, y, z) = _toConnectionTable.ToXyz(color.Slice(0, Channels));
            }
            else if (IsGray)
            {
                y = _curves[0].ToLinear(color[0]);
                (x, z) = (y * 0.9642, y * 0.8249);
            }
            else
            {
                (x, y, z) = Multiply(_toConnection, _curves[0].ToLinear(color[0]), _curves[1].ToLinear(color[1]), _curves[2].ToLinear(color[2]));
            }

            if (target._fromConnectionTable != null)
            {
                target._fromConnectionTable.FromXyz(x, y, z, result.Slice(0, target.Channels));
            }
            else if (target.IsGray)
            {
                result[0] = target._curves[0].FromLinear(y);
            }
            else
            {
                (double red, double green, double blue) = Multiply(target._fromConnection, x, y, z);
                result[0] = target._curves[0].FromLinear(red);
                result[1] = target._curves[1].FromLinear(green);
                result[2] = target._curves[2].FromLinear(blue);
            }
        }

        // A profile that has tables is made to be used with them, even if it also has curves and a matrix.
        private void EnsureToConnection()
        {
            if (_toConnectionTable == null && (_toConnectionTable = Table.TryRead(this, "A2B0")) == null)
            {
                EnsureCurves();
            }
        }

        private void EnsureFromConnection()
        {
            if (_fromConnectionTable == null && (_fromConnectionTable = Table.TryRead(this, "B2A0")) == null)
            {
                EnsureCurves();
            }
        }

        private void EnsureCurves()
        {
            if (_curves != null)
            {
                return;
            }

            const uint Xyz = (uint)NativeMethods.ColorSpace.SPACE_XYZ;
            if (Header.phConnectionSpace == Xyz && IsGray && _tags.ContainsKey(Tag("kTRC")))
            {
                _curves = [ReadCurve("kTRC")];
                return;
            }

            if (Header.phConnectionSpace != Xyz || Header.phDataColorSpace != NativeMethods.ColorSpace.SPACE_RGB || !_tags.ContainsKey(Tag("rXYZ")))
            {
                throw new NotSupportedException("The color profile has neither the tables nor the curves that portable color conversion needs.");
            }

            (double X, double Y, double Z) red = ReadXyz("rXYZ"), green = ReadXyz("gXYZ"), blue = ReadXyz("bXYZ");
            double[] matrix = [red.X, green.X, blue.X, red.Y, green.Y, blue.Y, red.Z, green.Z, blue.Z];
            _fromConnection = Invert(matrix);
            _toConnection = matrix;
            ToneCurve[] curves = [ReadCurve("rTRC"), ReadCurve("gTRC"), ReadCurve("bTRC")];
            _curves = curves;
        }

        private static (double X, double Y, double Z) Multiply(double[] m, double a, double b, double c) =>
            ((m[0] * a) + (m[1] * b) + (m[2] * c), (m[3] * a) + (m[4] * b) + (m[5] * c), (m[6] * a) + (m[7] * b) + (m[8] * c));

        private static double[] Invert(double[] m)
        {
            double a = (m[4] * m[8]) - (m[5] * m[7]), b = (m[5] * m[6]) - (m[3] * m[8]), c = (m[3] * m[7]) - (m[4] * m[6]);
            double determinant = (m[0] * a) + (m[1] * b) + (m[2] * c);
            if (Math.Abs(determinant) < 1e-9)
            {
                throw Corrupt();
            }

            double[] inverse =
            [
                a, (m[2] * m[7]) - (m[1] * m[8]), (m[1] * m[5]) - (m[2] * m[4]),
                b, (m[0] * m[8]) - (m[2] * m[6]), (m[2] * m[3]) - (m[0] * m[5]),
                c, (m[1] * m[6]) - (m[0] * m[7]), (m[0] * m[4]) - (m[1] * m[3]),
            ];
            return Array.ConvertAll(inverse, value => value / determinant);
        }

        // ---- Tags ----------------------------------------------------------------------------------------------------------------------------

        private static uint Read(ReadOnlySpan<byte> data, int offset) => BinaryPrimitives.ReadUInt32BigEndian(data.Slice(offset));

        private static uint Tag(string name) => ((uint)name[0] << 24) | ((uint)name[1] << 16) | ((uint)name[2] << 8) | name[3];

        private static double Fixed(ReadOnlySpan<byte> data, int offset) => BinaryPrimitives.ReadInt32BigEndian(data.Slice(offset)) / 65536.0;

        private static FileFormatException Corrupt() => new("The color profile is not valid.");

        private ReadOnlySpan<byte> GetTag(string name, int minimumLength) =>
            _tags.TryGetValue(Tag(name), out (int Offset, int Length) tag) && tag.Length >= minimumLength ? Data.AsSpan(tag.Offset, tag.Length) : throw Corrupt();

        private (double X, double Y, double Z) ReadXyz(string name)
        {
            ReadOnlySpan<byte> data = GetTag(name, 20);
            return Read(data, 0) == Tag("XYZ ") ? (Fixed(data, 8), Fixed(data, 12), Fixed(data, 16)) : throw Corrupt();
        }

        private ToneCurve ReadCurve(string name) => new(ReadFunction(GetTag(name, 12), out _));

        /// <summary>Reads a curve over the values from 0 to 1. <paramref name="data"/> may go on after the curve.</summary>
        private static Func<double, double> ReadFunction(ReadOnlySpan<byte> data, out int length)
        {
            if (data.Length < 12)
            {
                throw Corrupt();
            }

            uint type = Read(data, 0);
            if (type == Tag("curv"))
            {
                uint count = Read(data, 8);
                if (count > (data.Length - 12) / 2)
                {
                    throw Corrupt();
                }

                length = 12 + ((int)count * 2);
                if (count == 0)
                {
                    return value => value;
                }

                if (count == 1)
                {
                    double gamma = BinaryPrimitives.ReadUInt16BigEndian(data.Slice(12)) / 256.0;
                    return value => Math.Pow(value, gamma);
                }

                float[] table = ReadSamples(data.Slice(12), (int)count, 2);
                return value => Interpolate(table, value);
            }

            if (type != Tag("para"))
            {
                throw Corrupt();
            }

            int function = BinaryPrimitives.ReadUInt16BigEndian(data.Slice(8));
            ReadOnlySpan<int> parameterCounts = [1, 3, 4, 5, 7];
            if (function >= parameterCounts.Length || data.Length < 12 + (parameterCounts[function] * 4))
            {
                throw Corrupt();
            }

            length = 12 + (parameterCounts[function] * 4);
            double[] p = new double[7];
            for (int i = 0; i < parameterCounts[function]; i++)
            {
                p[i] = Fixed(data, 12 + (i * 4));
            }

            // All of them are a power of a line from a limit on, and a line below it.
            (double g, double a, double b, double c, double d, double e, double f) = (p[0], p[1], p[2], p[3], p[4], p[5], p[6]);
            return function switch
            {
                0 => value => Math.Pow(value, g),
                1 => value => value * a >= -b ? Math.Pow((a * value) + b, g) : 0,
                2 => value => value * a >= -b ? Math.Pow((a * value) + b, g) + c : c,
                3 => value => value >= d ? Math.Pow((a * value) + b, g) : c * value,
                _ => value => value >= d ? Math.Pow((a * value) + b, g) + e : (c * value) + f,
            };
        }

        /// <summary>Reads unsigned numbers of one or two bytes as values from 0 to 1.</summary>
        private static float[] ReadSamples(ReadOnlySpan<byte> data, int count, int size)
        {
            if (data.Length / size < count)
            {
                throw Corrupt();
            }

            float[] samples = new float[count];
            for (int i = 0; i < samples.Length; i++)
            {
                samples[i] = size == 1 ? data[i] / 255f : BinaryPrimitives.ReadUInt16BigEndian(data.Slice(i * 2)) / 65535f;
            }

            return samples;
        }

        private static double Interpolate(float[] table, double value)
        {
            double position = value * (table.Length - 1);
            int index = Math.Min((int)position, table.Length - 2);
            return table[index] + ((table[index + 1] - table[index]) * (position - index));
        }

        // A rising curve, sampled at each 16-bit value.
        private sealed class ToneCurve
        {
            private readonly float[] _samples = new float[65536];

            internal ToneCurve(Func<double, double> curve)
            {
                float highest = 0;
                for (int i = 0; i < _samples.Length; i++)
                {
                    double value = curve(i / 65535.0);
                    highest = value > highest ? (float)Math.Min(value, 1) : highest;
                    _samples[i] = highest;
                }
            }

            internal float ToLinear(float value)
            {
                float position = value > 0 ? Math.Min(value, 1) * 65535 : 0;
                int index = Math.Min((int)position, 65534);
                return _samples[index] + ((_samples[index + 1] - _samples[index]) * (position - index));
            }

            internal float FromLinear(double value)
            {
                if (!(value > _samples[0]))
                {
                    return 0;
                }

                if (value >= _samples[^1])
                {
                    return 1;
                }

                int low = 0, high = _samples.Length - 1;
                while (high - low > 1)
                {
                    int middle = (low + high) / 2;
                    if (_samples[middle] < value)
                    {
                        low = middle;
                    }
                    else
                    {
                        high = middle;
                    }
                }

                return (float)((low + ((value - _samples[low]) / (_samples[high] - _samples[low]))) / 65535);
            }
        }
    }
}
