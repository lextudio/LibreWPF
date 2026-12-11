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

public enum PortableTouchMouseKind { Move, Down, Up, Leave }

/// <summary>Where a touch screen sends the mouse it makes of its first finger. Coordinates are the host's own.</summary>
public interface IPortableTouchMouse
{
    bool Send(PortableTouchMouseKind kind, double x, double y);

    /// <summary>A pan took the press back: the mouse went up, without a click, where the touch began.</summary>
    void PressWithdrawn();
}

/// <summary>
/// The touch screen of one host, driven a step at a time: every finger is a WPF TouchDevice, and the first one is also
/// the left mouse button under WPF's touch-to-mouse rules. A host with nothing between the touch and the press (a
/// desktop window) lets <see cref="IPortableTouchInputService.TryProcessTouchEvent"/> drive all of it instead.
/// </summary>
public interface IPortableTouchScreen
{
    /// <summary>Whether a finger is down.</summary>
    bool IsTouching { get; }

    /// <summary>Whether the mouse is pressed by the first finger and follows it.</summary>
    bool IsPressed { get; }

    /// <summary>Whether the mouse does not follow the first finger (withheld for a manipulation, or withdrawn by a pan).</summary>
    bool IsMouseHeldBack { get; }

    /// <summary>
    /// A finger touched down on <paramref name="presentationSource"/> at (<paramref name="x"/>, <paramref name="y"/>) in
    /// that source's units; (<paramref name="hostX"/>, <paramref name="hostY"/>) is the same place in the host's own units,
    /// those of <see cref="IPortableTouchMouse"/>. The first finger's press is decided here and made by
    /// <see cref="PromotePress"/>.
    /// </summary>
    void Down(long id, object presentationSource, double x, double y, double hostX, double hostY);

    void Move(long id, double x, double y);

    /// <summary>The finger lifted, or the platform cancelled it (then at its last position).</summary>
    void Up(long id, double x, double y);

    /// <summary>Presses the mouse for the first finger, unless a manipulation withholds it: false then.</summary>
    bool PromotePress(double hostX, double hostY, out bool handled);

    /// <summary>Something else took the first finger (a text selection): it leaves any manipulation, and is not pressed.</summary>
    void TakenByHost();

    /// <summary>Withdraws the press of a lift that went past <paramref name="slop"/> along an axis its ScrollViewer pans.</summary>
    void WithdrawFlick(double hostX, double hostY, double slop);

    /// <summary>The first finger lifted (<paramref name="up"/>) or was cancelled: the promotion ends.</summary>
    void EndPromotion(bool up);
}

/// <summary>
/// Optional source capability: every finger becomes a WPF TouchDevice, and the first one is also the mouse, as WPF
/// promotes touch to the mouse on Windows. A false return means the provider does not take touch input.
/// </summary>
public interface IPortableTouchInputService
{
    bool TryProcessTouchEvent(object windowOrPresentationSource, PortableTouchInput input);

    IPortableTouchScreen CreateTouchScreen(IPortableTouchMouse mouse);
}
