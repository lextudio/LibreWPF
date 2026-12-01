namespace WindowsAccessibilityAudit;

internal enum BoundsStatus
{
    Ok,
    Empty,
    Negative,
    Unsupported,
}

internal static class BoundsAudit
{
    internal static bool ShouldFail(BoundsStatus status, bool interactive) =>
        interactive && status is BoundsStatus.Empty or BoundsStatus.Negative or BoundsStatus.Unsupported;

    internal static BoundsStatus Classify(
        double width, double height, bool isEmpty, bool isOffscreen, bool supported)
    {
        if (isOffscreen) return BoundsStatus.Ok;
        if (!supported) return BoundsStatus.Unsupported;
        if (isEmpty) return BoundsStatus.Empty;
        if (double.IsNaN(width) || double.IsNaN(height) || width < 0 || height < 0)
            return BoundsStatus.Negative;
        if (width == 0 || height == 0 ||
            double.IsInfinity(width) || double.IsInfinity(height))
            return BoundsStatus.Empty;
        return BoundsStatus.Ok;
    }
}
