namespace ProGPU.Wpf.Interop;

/// <summary>
/// The colors a window asks for in its title bar (the WindowTitleBar attached properties), as 0xAARRGGBB. The alpha does not count: a
/// title bar is opaque. Null leaves the choice to the host.
/// </summary>
public readonly record struct PortableTitleBarColors(uint? Background, uint? Foreground)
{
    /// <summary>Whether this is a dark title bar; null when the window asks for nothing.</summary>
    public bool? IsDark => Background is { } background ? !IsLight(background) : Foreground is { } foreground ? IsLight(foreground) : null;

    /// <summary>Whether dark text is easier to read on this color than light text.</summary>
    public static bool IsLight(uint color) =>
        0.299 * ((color >> 16) & 0xff) + 0.587 * ((color >> 8) & 0xff) + 0.114 * (color & 0xff) >= 140;
}
