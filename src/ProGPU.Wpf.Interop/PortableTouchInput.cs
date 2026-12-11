namespace ProGPU.Wpf.Interop;

public enum PortableTouchEventKind { Down, Move, Up, Cancel }

/// <summary>
/// One finger of a touch screen. <see cref="Id"/> is the platform's identity of the finger for as long as it touches.
/// Coordinates are in the receiving window's or source's client frame, as the pointer's are.
/// </summary>
public sealed class PortableTouchInput
{
    public PortableTouchInput(PortableTouchEventKind kind, long id, double x, double y)
    {
        if (kind is < PortableTouchEventKind.Down or > PortableTouchEventKind.Cancel)
            throw new ArgumentOutOfRangeException(nameof(kind));
        if (!double.IsFinite(x) || !double.IsFinite(y))
            throw new ArgumentException("Touch coordinates must be finite.");
        Kind = kind;
        Id = id;
        X = x;
        Y = y;
    }

    public PortableTouchEventKind Kind { get; }
    public long Id { get; }
    public double X { get; }
    public double Y { get; }
}

/// <summary>
/// Optional source capability: every finger becomes a WPF TouchDevice, and the first one is also the mouse, as WPF
/// promotes touch to the mouse on Windows. A false return means the provider does not take touch input.
/// </summary>
public interface IPortableTouchInputService
{
    bool TryProcessTouchEvent(object windowOrPresentationSource, PortableTouchInput input);
}
