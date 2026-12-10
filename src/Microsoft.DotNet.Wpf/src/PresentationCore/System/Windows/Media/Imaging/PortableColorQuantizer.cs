// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using System.Linq;

namespace System.Windows.Media.Imaging
{
    /// <summary>
    /// Chooses a palette for a bitmap with too many colors by median cut, where there is no WIC. WIC's own choice is not documented and differs.
    /// </summary>
    internal sealed class PortableColorQuantizer
    {
        // A cell for each combination of the five high bits of red, green and blue.
        private const int Levels = 32;

        private struct Cell
        {
            internal long Count, Red, Green, Blue;
        }

        private readonly Cell[] _cells = new Cell[Levels * Levels * Levels];
        private readonly Cell[] _transparentCells = new Cell[Levels * Levels * Levels];
        private bool _hasVisible;

        internal void Add(Color color)
        {
            // Pixels that cannot be seen count only if there are no others.
            _hasVisible |= color.A != 0;
            ref Cell cell = ref (color.A != 0 ? _cells : _transparentCells)[((color.R >> 3) * Levels * Levels) + ((color.G >> 3) * Levels) + (color.B >> 3)];
            cell.Count++;
            cell.Red += color.R;
            cell.Green += color.G;
            cell.Blue += color.B;
        }

        /// <summary>At most <paramref name="count"/> opaque colors.</summary>
        internal List<Color> Choose(int count)
        {
            Cell[] cells = _hasVisible ? _cells : _transparentCells;
            int[] used = [.. Enumerable.Range(0, cells.Length).Where(i => cells[i].Count != 0)];
            var boxes = new List<Box> { new(cells, used, 0, used.Length) };
            while (boxes.Count < count)
            {
                int widest = 0;
                for (int i = 1; i < boxes.Count; i++)
                {
                    widest = boxes[i].Spread > boxes[widest].Spread ? i : widest;
                }

                if (boxes[widest].Spread <= 0)
                {
                    break;
                }

                (Box first, Box second) = boxes[widest].Split();
                boxes[widest] = first;
                boxes.Add(second);
            }

            return boxes.ConvertAll(box => box.Average());
        }

        private static int Level(int cell, int axis) => axis switch { 0 => cell / (Levels * Levels), 1 => cell / Levels % Levels, _ => cell % Levels };

        // A range of the used cells.
        private sealed class Box
        {
            private readonly Cell[] _cells;
            private readonly int[] _used;
            private readonly int _start;
            private readonly int _end;
            private readonly int _axis;

            internal Box(Cell[] cells, int[] used, int start, int end)
            {
                _cells = cells;
                _used = used;
                _start = start;
                _end = end;

                // Split where the colors differ most, with weight for the pixels but not so much that a small area of another color disappears.
                int longest = 0;
                for (int axis = 0; axis < 3; axis++)
                {
                    int minimum = Levels, maximum = 0;
                    for (int i = start; i < end; i++)
                    {
                        int level = Level(used[i], axis);
                        minimum = Math.Min(minimum, level);
                        maximum = Math.Max(maximum, level);
                    }

                    if (maximum - minimum > longest)
                    {
                        longest = maximum - minimum;
                        _axis = axis;
                    }
                }

                Spread = longest * longest * Math.Sqrt(Count());
            }

            internal double Spread { get; }

            private long Count()
            {
                long count = 0;
                for (int i = _start; i < _end; i++)
                {
                    count += _cells[_used[i]].Count;
                }

                return count;
            }

            internal (Box First, Box Second) Split()
            {
                int axis = _axis;
                Array.Sort(_used, _start, _end - _start, Comparer<int>.Create((a, b) =>
                {
                    int order = Level(a, axis).CompareTo(Level(b, axis));
                    return order != 0 ? order : a.CompareTo(b);
                }));

                // Half of the pixels on each side, and at least one cell.
                long half = Count() / 2;
                long passed = 0;
                int middle = _start;
                while (middle < _end - 1 && (middle == _start || passed + _cells[_used[middle]].Count <= half))
                {
                    passed += _cells[_used[middle]].Count;
                    middle++;
                }

                return (new Box(_cells, _used, _start, middle), new Box(_cells, _used, middle, _end));
            }

            internal Color Average()
            {
                long count = Count(), red = 0, green = 0, blue = 0;
                for (int i = _start; i < _end; i++)
                {
                    Cell cell = _cells[_used[i]];
                    red += cell.Red;
                    green += cell.Green;
                    blue += cell.Blue;
                }

                return Color.FromRgb((byte)((red + (count / 2)) / count), (byte)((green + (count / 2)) / count), (byte)((blue + (count / 2)) / count));
            }
        }
    }
}
