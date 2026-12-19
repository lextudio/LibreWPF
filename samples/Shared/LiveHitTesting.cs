using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.ProGPU;

namespace ProGPU.Wpf.Samples;

/// <summary>
/// Hit-test queries for live validation that work in both LibreWPF scene modes. With GPU hit testing
/// (incremental scene pages off) they read ProGPU's GPU hit-test index, the path input then uses; with
/// incremental scene pages on there is no index and input uses WPF's CPU hit test, so they ask WPF.
/// Checks of the index itself (residency, primitive counts) apply only when <see cref="UsesGpu"/> is true.
/// </summary>
internal static class LiveHitTesting
{
    /// <summary>True when <paramref name="window"/> (a window or its ProGPU window host) answers input from the GPU index.</summary>
    public static bool UsesGpu(object window) => ProGpuWpfDiagnostics.UsesGpuHitTesting(window);

    public static string ModeName(object window) =>
        UsesGpu(window) ? "GPU hit-test index" : "WPF CPU hit test (incremental scene pages)";

    /// <summary>Owners hit at <paramref name="point"/> in the window's root coordinates, topmost first.</summary>
    public static bool TryHitTestOwners(object window, Point point, Span<object?> owners, out int ownerCount)
    {
        if (UsesGpu(window))
            return ProGpuWpfDiagnostics.TryHitTestOwners(window, point.X, point.Y, owners, out ownerCount);

        ownerCount = 0;
        if (Root(window) is not { } root)
            return false;
        var hits = new List<object?>();
        VisualTreeHelper.HitTest(root, null, result =>
        {
            hits.Add(result.VisualHit);
            return HitTestResultBehavior.Continue;
        }, new PointHitTestParameters(point));
        ownerCount = CopyTo(hits, owners);
        return true;
    }

    public static bool TryHitTestOwners(object window, Point point, out object?[] owners)
    {
        if (UsesGpu(window))
            return ProGpuWpfDiagnostics.TryHitTestOwners(window, point.X, point.Y, out owners);

        var buffer = new object?[256];
        bool executed = TryHitTestOwners(window, point, buffer, out int count);
        owners = buffer.AsSpan(0, count).ToArray();
        return executed;
    }

    /// <summary>Owners whose hit area intersects <paramref name="bounds"/> in the window's root coordinates.</summary>
    public static bool TryQueryBoundsOwners(object window, Rect bounds, Span<object?> owners, out int ownerCount)
    {
        if (UsesGpu(window))
            return ProGpuWpfDiagnostics.TryQueryHitTestBoundsOwners(window,
                bounds.Left, bounds.Top, bounds.Right, bounds.Bottom, owners, out ownerCount);

        ownerCount = 0;
        if (Root(window) is not { } root)
            return false;
        var hits = new List<object?>();
        VisualTreeHelper.HitTest(root, null, result =>
        {
            if (result is GeometryHitTestResult { IntersectionDetail: not IntersectionDetail.Empty })
                hits.Add(result.VisualHit);
            return HitTestResultBehavior.Continue;
        }, new GeometryHitTestParameters(new RectangleGeometry(bounds)));
        ownerCount = CopyTo(hits, owners);
        return true;
    }

    public static bool TryQueryBoundsOwners(object window, Rect bounds, out object?[] owners)
    {
        var buffer = new object?[256];
        bool executed = TryQueryBoundsOwners(window, bounds, buffer, out int count);
        owners = buffer.AsSpan(0, count).ToArray();
        return executed;
    }

    /// <summary>The element mouse input at <paramref name="point"/> goes to.</summary>
    public static bool TryHitTestInputOwner(object window, Point point, out object? owner)
    {
        if (UsesGpu(window))
            return ProGpuWpfDiagnostics.TryHitTestInputOwner(window, point.X, point.Y, out owner);

        owner = null;
        if (Root(window) is not UIElement root)
            return false;
        owner = root.InputHitTest(point);
        return true;
    }

    /// <summary>The topmost owner hit at <paramref name="point"/>.</summary>
    public static bool TryHitTestOwner(object window, Point point, out object? owner)
    {
        if (UsesGpu(window))
            return ProGpuWpfDiagnostics.TryHitTestOwner(window, point.X, point.Y, out owner);

        owner = null;
        if (Root(window) is not { } root)
            return false;
        owner = VisualTreeHelper.HitTest(root, point)?.VisualHit;
        return true;
    }

    // The WPF root visual whose coordinates the queries use: the window itself or the host's root.
    private static Visual? Root(object window) => window switch
    {
        ProGpuWpfWindowHost host => host.WpfRootVisual as Visual,
        Visual visual => visual,
        _ => null,
    };

    private static int CopyTo(List<object?> hits, Span<object?> owners)
    {
        int count = Math.Min(hits.Count, owners.Length);
        for (int i = 0; i < count; i++)
            owners[i] = hits[i];
        return count;
    }
}
