// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using System.Linq;
using MS.Win32;

namespace System.Windows.Media
{
    internal sealed partial class PortableColorProfile
    {
        /// <summary>
        /// A conversion between the colors of a device and the connection space with curves, matrices and a table with a dimension for each channel:
        /// the tag types mft1, mft2, mAB and mBA. All values are from 0 to 1 between the steps.
        /// </summary>
        private sealed class Table
        {
            private const int MaximumChannels = 8;

            // Of the encoding of XYZ, where 1 stands for this value, and of Lab in mft2, where 0xFF00 and not 0xFFFF stands for an L of 100.
            private const double XyzScale = 65535 / 32768.0;
            private const double OldLabScale = 65535 / 65280.0;

            private readonly List<Step> _steps = [];
            private readonly bool _usesLab;
            private readonly double _labScale = 1;

            private delegate void Step(Span<double> values);

            private Table(PortableColorProfile profile, ReadOnlySpan<byte> data, bool toConnection)
            {
                _usesLab = profile.Header.phConnectionSpace == (uint)NativeMethods.ColorSpace.SPACE_Lab;
                if (data.Length < 32)
                {
                    throw Corrupt();
                }

                int inputs = data[8], outputs = data[9];
                if (inputs != (toConnection ? profile.Channels : 3) || outputs != (toConnection ? 3 : profile.Channels))
                {
                    throw Corrupt();
                }

                uint type = Read(data, 0);
                if (type == Tag("mft1") || type == Tag("mft2"))
                {
                    int size = type == Tag("mft1") ? 1 : 2;
                    _labScale = size == 2 ? OldLabScale : 1;
                    ReadOldTable(data, size, inputs, outputs, hasMatrix: !toConnection && !_usesLab);
                }
                else if (type == Tag(toConnection ? "mAB " : "mBA "))
                {
                    int curvesB = Offset(data, 12), matrix = Offset(data, 16), curvesM = Offset(data, 20), table = Offset(data, 24), curvesA = Offset(data, 28);
                    if (toConnection)
                    {
                        AddCurves(data, curvesA, inputs);
                        AddTable(data, table, inputs, outputs);
                        AddCurves(data, curvesM, 3);
                        AddMatrix(data, matrix);
                        AddCurves(data, curvesB, 3);
                    }
                    else
                    {
                        AddCurves(data, curvesB, 3);
                        AddMatrix(data, matrix);
                        AddCurves(data, curvesM, 3);
                        AddTable(data, table, inputs, outputs);
                        AddCurves(data, curvesA, outputs);
                    }
                }
                else
                {
                    throw Corrupt();
                }
            }

            /// <summary>Null if the profile does not have the tag.</summary>
            internal static Table TryRead(PortableColorProfile profile, string name)
            {
                if (!profile._tags.ContainsKey(Tag(name)))
                {
                    return null;
                }

                // Colors of a device only: an abstract profile or one for Lab itself has other values than those from 0 to 1.
                if (profile.Header.phConnectionSpace is not ((uint)NativeMethods.ColorSpace.SPACE_XYZ or (uint)NativeMethods.ColorSpace.SPACE_Lab) ||
                    profile.Header.phDataColorSpace is not (NativeMethods.ColorSpace.SPACE_RGB or NativeMethods.ColorSpace.SPACE_GRAY or
                        NativeMethods.ColorSpace.SPACE_CMYK or NativeMethods.ColorSpace.SPACE_CMY or NativeMethods.ColorSpace.SPACE_2_CHANNEL or
                        NativeMethods.ColorSpace.SPACE_3_CHANNEL or NativeMethods.ColorSpace.SPACE_4_CHANNEL or NativeMethods.ColorSpace.SPACE_5_CHANNEL or
                        NativeMethods.ColorSpace.SPACE_6_CHANNEL or NativeMethods.ColorSpace.SPACE_7_CHANNEL or NativeMethods.ColorSpace.SPACE_8_CHANNEL))
                {
                    throw new NotSupportedException("Portable color conversion does not support the color space of the color profile.");
                }

                return new Table(profile, profile.GetTag(name, 32), toConnection: name == "A2B0");
            }

            internal (double X, double Y, double Z) ToXyz(ReadOnlySpan<float> color)
            {
                Span<double> values = stackalloc double[MaximumChannels];
                for (int i = 0; i < color.Length; i++)
                {
                    values[i] = color[i];
                }

                Run(values);
                if (!_usesLab)
                {
                    return (values[0] * XyzScale, values[1] * XyzScale, values[2] * XyzScale);
                }

                double y = ((values[0] * _labScale * 100) + 16) / 116;
                double x = y + (((values[1] * _labScale * 255) - 128) / 500), z = y - (((values[2] * _labScale * 255) - 128) / 200);
                return (FromLab(x) * 0.9642, FromLab(y), FromLab(z) * 0.8249);
            }

            internal void FromXyz(double x, double y, double z, Span<float> color)
            {
                Span<double> values = stackalloc double[MaximumChannels];
                if (_usesLab)
                {
                    (x, y, z) = (ToLab(x / 0.9642), ToLab(y), ToLab(z / 0.8249));
                    values[0] = ((116 * y) - 16) / 100 / _labScale;
                    values[1] = ((500 * (x - y)) + 128) / 255 / _labScale;
                    values[2] = ((200 * (y - z)) + 128) / 255 / _labScale;
                }
                else
                {
                    (values[0], values[1], values[2]) = (x / XyzScale, y / XyzScale, z / XyzScale);
                }

                Run(values);
                for (int i = 0; i < color.Length; i++)
                {
                    color[i] = (float)values[i];
                }
            }

            private static double FromLab(double value) => value > 6 / 29.0 ? value * value * value : (value - (16 / 116.0)) * 108 / 841;

            private static double ToLab(double value) => value > 216 / 24389.0 ? Math.Cbrt(value) : (value * 841 / 108) + (16 / 116.0);

            private void Run(Span<double> values)
            {
                Limit(values);
                foreach (Step step in _steps)
                {
                    step(values);
                    Limit(values);
                }
            }

            private static void Limit(Span<double> values)
            {
                foreach (ref double value in values)
                {
                    value = value > 0 ? Math.Min(value, 1) : 0; // also for NaN
                }
            }

            // ---- mft1 and mft2 ---------------------------------------------------------------------------------------------------------------

            private void ReadOldTable(ReadOnlySpan<byte> data, int size, int inputs, int outputs, bool hasMatrix)
            {
                int start = size == 1 ? 48 : 52;
                if (data.Length < start)
                {
                    throw Corrupt();
                }

                if (hasMatrix)
                {
                    AddMatrix(ReadNumbers(data, 12, 9), new double[3]);
                }

                int inputLength = size == 1 ? 256 : UInt16(data, 48), outputLength = size == 1 ? 256 : UInt16(data, 50);
                AddSampledCurves(data.Slice(start), inputLength, inputs, size);
                start += inputLength * inputs * size;

                Span<int> grid = stackalloc int[inputs];
                grid.Fill(data[10]);
                start += AddTable(Rest(data, start), grid, outputs, size);
                AddSampledCurves(Rest(data, start), outputLength, outputs, size);
            }

            private void AddSampledCurves(ReadOnlySpan<byte> data, int length, int channels, int size)
            {
                if (length < 2)
                {
                    throw Corrupt();
                }

                float[] samples = ReadSamples(data, length * channels, size);
                AddCurves(Enumerable.Range(0, channels).Select(channel => samples.AsSpan(channel * length, length).ToArray()).ToArray());
            }

            // ---- mAB and mBA -----------------------------------------------------------------------------------------------------------------

            // An offset of 0 means that there is no such step.
            private static int Offset(ReadOnlySpan<byte> data, int position)
            {
                uint offset = Read(data, position);
                return offset <= data.Length ? (int)offset : throw Corrupt();
            }

            private void AddCurves(ReadOnlySpan<byte> data, int offset, int channels)
            {
                if (offset == 0)
                {
                    return;
                }

                float[][] curves = new float[channels][];
                for (int i = 0; i < channels; i++)
                {
                    Func<double, double> function = ReadFunction(Rest(data, offset), out int length);
                    curves[i] = new float[4096];
                    for (int j = 0; j < curves[i].Length; j++)
                    {
                        curves[i][j] = (float)function(j / 4095.0);
                    }

                    offset += (length + 3) & ~3;
                }

                AddCurves(curves);
            }

            private void AddMatrix(ReadOnlySpan<byte> data, int offset)
            {
                if (offset != 0)
                {
                    AddMatrix(ReadNumbers(data, offset, 9), ReadNumbers(data, offset + 36, 3));
                }
            }

            private void AddTable(ReadOnlySpan<byte> data, int offset, int inputs, int outputs)
            {
                if (offset == 0)
                {
                    if (inputs != outputs)
                    {
                        throw Corrupt();
                    }

                    return;
                }

                ReadOnlySpan<byte> table = Rest(data, offset);
                if (table.Length < 20 || table[16] is not (1 or 2))
                {
                    throw Corrupt();
                }

                Span<int> grid = stackalloc int[inputs];
                for (int i = 0; i < inputs; i++)
                {
                    grid[i] = table[i];
                }

                AddTable(table.Slice(20), grid, outputs, table[16]);
            }

            // ---- The steps -------------------------------------------------------------------------------------------------------------------

            private static int UInt16(ReadOnlySpan<byte> data, int offset) => (data[offset] << 8) | data[offset + 1];

            private static ReadOnlySpan<byte> Rest(ReadOnlySpan<byte> data, int offset) => offset <= data.Length ? data.Slice(offset) : throw Corrupt();

            private static double[] ReadNumbers(ReadOnlySpan<byte> data, int offset, int count)
            {
                if (Rest(data, offset).Length < count * 4)
                {
                    throw Corrupt();
                }

                double[] numbers = new double[count];
                for (int i = 0; i < count; i++)
                {
                    numbers[i] = Fixed(data, offset + (i * 4));
                }

                return numbers;
            }

            private void AddMatrix(double[] matrix, double[] offsets) => _steps.Add(values =>
            {
                (double a, double b, double c) = Multiply(matrix, values[0], values[1], values[2]);
                (values[0], values[1], values[2]) = (a + offsets[0], b + offsets[1], c + offsets[2]);
            });

            private void AddCurves(float[][] curves) => _steps.Add(values =>
            {
                for (int i = 0; i < curves.Length; i++)
                {
                    values[i] = PortableColorProfile.Interpolate(curves[i], values[i]);
                }
            });

            /// <summary>Returns the length of the table in bytes. The first channel changes slowest.</summary>
            private int AddTable(ReadOnlySpan<byte> data, ReadOnlySpan<int> grid, int outputs, int size)
            {
                long count = outputs;
                int[] points = grid.ToArray();
                int[] strides = new int[points.Length];
                for (int i = points.Length - 1; i >= 0; i--)
                {
                    strides[i] = (int)count;
                    count *= points[i];
                    if (points[i] < 2 || count * size > data.Length)
                    {
                        throw Corrupt();
                    }
                }

                float[] table = ReadSamples(data, (int)count, size);
                _steps.Add(values => Lookup(table, points, strides, outputs, values));
                return (int)count * size;
            }

            /// <summary>
            /// Interpolates within a simplex of the cell: from its first corner it goes along the channels, the largest remainder first. For three
            /// channels that is the usual interpolation with tetrahedrons, which keeps grays gray.
            /// </summary>
            private static void Lookup(float[] table, int[] points, int[] strides, int outputs, Span<double> values)
            {
                Span<double> remainders = stackalloc double[MaximumChannels];
                Span<int> order = stackalloc int[MaximumChannels];
                int corner = 0;
                for (int i = 0; i < points.Length; i++)
                {
                    double position = values[i] * (points[i] - 1);
                    int index = Math.Min((int)position, points[i] - 2);
                    corner += index * strides[i];
                    double remainder = position - index;
                    int place = i;
                    for (; place > 0 && remainders[place - 1] < remainder; place--)
                    {
                        (remainders[place], order[place]) = (remainders[place - 1], order[place - 1]);
                    }

                    (remainders[place], order[place]) = (remainder, i);
                }

                values.Clear();
                double before = 1;
                for (int i = 0; i <= points.Length; i++)
                {
                    double next = i < points.Length ? remainders[i] : 0;
                    for (int output = 0; output < outputs; output++)
                    {
                        values[output] += (before - next) * table[corner + output];
                    }

                    if (i < points.Length)
                    {
                        corner += strides[order[i]];
                        before = next;
                    }
                }
            }
        }
    }
}
