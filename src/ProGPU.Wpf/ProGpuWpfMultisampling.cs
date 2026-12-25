using System;
using ProGpuCompositorOptions = global::ProGPU.Scene.CompositorOptions;

namespace System.Windows.Media.ProGPU;

/// <summary>
/// Process-wide choice of the sample count a window is drawn with, fixed when the first window is created.
/// </summary>
/// <remarks>
/// <para>
/// Off (the default): one sample per pixel. ProGPU's shaders already compute the coverage of the edges of
/// shapes, paths and text, so four samples change hardly a pixel of a WPF window, while they cost a second
/// render target of four times the window's size and, without a GPU, most of the time of a frame.
/// </para>
/// <para>
/// On: four samples per pixel. 3D content does not depend on this choice: it has a sample count of its own.
/// </para>
/// <para>
/// Turn it on with the AppContext switch <see cref="SwitchName"/> (for example
/// <c>&lt;RuntimeHostConfigurationOption Include="ProGPU.Wpf.UseMultisampling" Value="true" /&gt;</c>)
/// or the environment variable <see cref="EnvironmentVariableName"/> set to <c>1</c> or <c>true</c>.
/// The environment variable, when set to one of <c>0</c>, <c>1</c>, <c>false</c> or <c>true</c>, wins
/// over the switch. The value is read once.
/// </para>
/// </remarks>
public static class ProGpuWpfMultisampling
{
    /// <summary>AppContext switch that draws windows with four samples per pixel (one when absent).</summary>
    public const string SwitchName = "ProGPU.Wpf.UseMultisampling";

    /// <summary>Environment variable that turns multisampling on (<c>1</c>/<c>true</c>) or off (<c>0</c>/<c>false</c>).</summary>
    public const string EnvironmentVariableName = "PROGPU_WPF_MULTISAMPLING";

    private static readonly Lazy<bool> Configured = new(() => Read(
        Environment.GetEnvironmentVariable(EnvironmentVariableName),
        AppContext.TryGetSwitch(SwitchName, out bool enabled) ? enabled : null));

    /// <summary>True when this process draws its windows with four samples per pixel.</summary>
    public static bool IsEnabled => Configured.Value;

    /// <summary>The samples per pixel of a window: 1 or 4.</summary>
    public static uint SampleCount => IsEnabled ? 4u : 1u;

    /// <summary>
    /// ProGPU's default options with the sample count of this process.
    /// Public for a host that creates its compositor itself, like the one of a phone or a page in OpenAvalon.Sdk.
    /// </summary>
    public static ProGpuCompositorOptions DefaultOptions =>
        ProGpuCompositorOptions.Default with { PrimarySampleCount = SampleCount };

    internal static bool Read(string? environmentValue, bool? appContextSwitch) =>
        environmentValue?.Trim() switch
        {
            "1" => true,
            "0" => false,
            { } value when value.Equals("true", StringComparison.OrdinalIgnoreCase) => true,
            { } value when value.Equals("false", StringComparison.OrdinalIgnoreCase) => false,
            _ => appContextSwitch ?? false
        };
}
