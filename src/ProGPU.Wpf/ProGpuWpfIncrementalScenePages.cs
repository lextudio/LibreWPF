using System;
using ProGpuCompositorOptions = global::ProGPU.Scene.CompositorOptions;

namespace System.Windows.Media.ProGPU;

/// <summary>
/// Process-wide choice between LibreWPF's two scene modes, fixed when the first window is created.
/// </summary>
/// <remarks>
/// <para>
/// Off: every frame compiles every visible retained visual again, and the compositor
/// builds a GPU hit-test index from that compile, which mouse input and
/// <c>VisualTreeHelper.HitTest</c> query.
/// </para>
/// <para>
/// On (the default): retained visuals hand their recorded commands to the compositor as incremental scene pages,
/// so an unchanged visual replays its compiled vertices and draw calls instead of being compiled
/// again. ProGPU keeps no hit-test primitives in a page, so this mode switches the compositor's GPU
/// hit testing off and input uses WPF's own CPU hit test, as ProGPU's WinUI and Avalonia hosts do.
/// Diagnostics that read the GPU hit-test index (<c>ProGpuWpfDiagnostics.TryHitTestOwners</c>, the
/// hit-test cache snapshot) find no index in this mode. Only the managed portable renderer uses it; a
/// native MIL host keeps its native hit testing.
/// </para>
/// <para>
/// Turn it off with the AppContext switch <see cref="SwitchName"/> (for example
/// <c>&lt;RuntimeHostConfigurationOption Include="ProGPU.Wpf.UseIncrementalScenePages" Value="false" /&gt;</c>)
/// or the environment variable <see cref="EnvironmentVariableName"/> set to <c>0</c> or <c>false</c>.
/// The environment variable, when set to one of <c>0</c>, <c>1</c>, <c>false</c> or <c>true</c>, wins
/// over the switch. The value is read once.
/// </para>
/// </remarks>
public static class ProGpuWpfIncrementalScenePages
{
    /// <summary>AppContext switch that turns incremental scene pages on or off (on when absent).</summary>
    public const string SwitchName = "ProGPU.Wpf.UseIncrementalScenePages";

    /// <summary>Environment variable that turns incremental scene pages on (<c>1</c>/<c>true</c>) or off (<c>0</c>/<c>false</c>).</summary>
    public const string EnvironmentVariableName = "PROGPU_WPF_INCREMENTAL_SCENE_PAGES";

    private static readonly Lazy<bool> Configured = new(() => Read(
        Environment.GetEnvironmentVariable(EnvironmentVariableName),
        AppContext.TryGetSwitch(SwitchName, out bool enabled) ? enabled : null));

    /// <summary>The least page bound a window's compositor gets in this mode.</summary>
    internal const int MaximumPages = 16384;

    [ThreadStatic]
    private static bool? _testOverride;

    /// <summary>True when this process renders with incremental scene pages and CPU hit testing.</summary>
    public static bool IsEnabled => _testOverride ?? Configured.Value;

    /// <summary>
    /// True when a window host of <paramref name="rendererMode"/> uses this mode. Only the managed portable
    /// renderer has scene pages; a native MIL host keeps its own hit testing through the native owner snapshot.
    /// </summary>
    internal static bool IsEnabledFor(ProGpuWpfRendererMode rendererMode) =>
        rendererMode == ProGpuWpfRendererMode.ManagedPortable && IsEnabled;

    /// <summary>Test hook: forces the mode on the calling thread; null restores the configured value.</summary>
    internal static bool? TestOverride
    {
        get => _testOverride;
        set => _testOverride = value;
    }

    internal static bool Read(string? environmentValue, bool? appContextSwitch)
    {
        if (environmentValue is not null)
        {
            string value = environmentValue.Trim();
            if (value == "1" || value.Equals("true", StringComparison.OrdinalIgnoreCase))
                return true;
            if (value == "0" || value.Equals("false", StringComparison.OrdinalIgnoreCase))
                return false;
        }

        return appContextSwitch ?? true;
    }

    /// <summary>
    /// Returns the options a window's compositor is created with: unchanged when the mode is off,
    /// and with GPU hit testing switched off when it is on (pages are refused while it is active).
    /// Public for a host that creates its compositor itself, like the one of a phone or a page in OpenAvalon.Sdk.
    /// </summary>
    public static ProGpuCompositorOptions? ApplyTo(ProGpuCompositorOptions? options)
    {
        if (!IsEnabled)
            return options;

        ProGpuCompositorOptions effective = options ?? ProGpuWpfMultisampling.DefaultOptions;
        return effective with
        {
            EnableGpuHitTesting = false,
            EnableIncrementalScenePages = true,
            // Every WPF visual that draws owns a retained visual, so a window holds far more pages
            // than ProGPU's default bound; reaching the bound clears every page and cools down.
            MaximumIncrementalScenePages = Math.Max(effective.MaximumIncrementalScenePages, MaximumPages)
        };
    }
}
