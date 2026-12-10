using ProGPU.Backend.Native;

namespace System.Windows.Media.ProGPU.Composition;

/// <summary>The source positions where a caret may stand on one line, as a sorted array.</summary>
internal static class WpfLogicalCaretStops
{
    /// <param name="edges">Positions that are stops even when the engine reports no caret there.</param>
    internal static int[] Create(ReadOnlySpan<NativeTextCaretStop> carets, params ReadOnlySpan<int> edges)
    {
        var positions = new SortedSet<int>();
        foreach (int edge in edges) positions.Add(edge);
        foreach (var caret in carets) positions.Add(caret.InputPosition);
        return [.. positions];
    }

    internal static int GetNext(int[] stops, int position, bool previous)
    {
        int index = Array.BinarySearch(stops, position);
        index = index >= 0 ? index + (previous ? -1 : 1) : ~index - (previous ? 1 : 0);
        return stops[Math.Clamp(index, 0, stops.Length - 1)];
    }
}
