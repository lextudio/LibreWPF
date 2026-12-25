using System;

namespace System.Windows.Media.ProGPU;

/// <summary>
/// Process-wide choice whether a window draws only the part of a frame that changed, fixed when the first window is created.
/// </summary>
/// <remarks>
/// <para>
/// On (the default): a window keeps its last frame in a texture. The compositor compares the shapes, glyphs and images of
/// the new frame with those of the last one, draws the rectangle around the differences and copies the result to the
/// window. A blinking caret or a hovered button then costs a few pixels instead of the whole window, which matters most
/// without a GPU. What the compositor cannot compare (3D content, effects, charts) counts as changed. The price is
/// one texture of the window's size.
/// </para>
/// <para>
/// Off: every frame draws the whole window. The same happens where a window's surface takes no copies (OpenGL, the Dawn
/// device, phones and browsers), with four samples per pixel (<see cref="ProGpuWpfMultisampling"/>), and with the native
/// MIL renderer.
/// </para>
/// <para>
/// Turn it off with the AppContext switch <see cref="SwitchName"/> (for example
/// <c>&lt;RuntimeHostConfigurationOption Include="ProGPU.Wpf.UsePartialRedraw" Value="false" /&gt;</c>)
/// or the environment variable <see cref="EnvironmentVariableName"/> set to <c>0</c> or <c>false</c>.
/// The environment variable, when set to one of <c>0</c>, <c>1</c>, <c>false</c> or <c>true</c>, wins
/// over the switch. The value is read once.
/// </para>
/// </remarks>
public static class ProGpuWpfPartialRedraw
{
    /// <summary>AppContext switch that turns drawing only what changed on or off (on when absent).</summary>
    public const string SwitchName = "ProGPU.Wpf.UsePartialRedraw";

    /// <summary>Environment variable that turns drawing only what changed on (<c>1</c>/<c>true</c>) or off (<c>0</c>/<c>false</c>).</summary>
    public const string EnvironmentVariableName = "PROGPU_WPF_PARTIAL_REDRAW";

    private static readonly Lazy<bool> Configured = new(() => ProGpuWpfFeatureSwitch.Read(
        Environment.GetEnvironmentVariable(EnvironmentVariableName),
        AppContext.TryGetSwitch(SwitchName, out bool enabled) ? enabled : null,
        defaultValue: true));

    /// <summary>True when the windows of this process draw only what changed, where they can.</summary>
    public static bool IsEnabled => Configured.Value;
}
