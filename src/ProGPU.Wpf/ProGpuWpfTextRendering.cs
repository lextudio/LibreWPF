using System;
using System.Threading;
using global::ProGPU.Text;
using ProGpuCompositor = global::ProGPU.Scene.Compositor;

namespace System.Windows.Media.ProGPU;

/// <summary>
/// Process-wide text rasterization policy for LibreWPF windows.
/// </summary>
/// <remarks>
/// <para>
/// <see cref="UseNativeGlyphRasterization"/> selects the operating system's
/// glyph rasterizer for small, axis-aligned grayscale text. On macOS that is
/// CoreText with font smoothing, which matches AppKit's text weight. On every
/// other OS the setting has no effect: Windows renders through Microsoft's WPF,
/// and Linux has no native provider yet. Layout (glyph ids, advances,
/// positions) is unchanged either way; only glyph pixels differ.
/// </para>
/// <para>
/// The default is off. Set the property, or the AppContext switch
/// <see cref="NativeGlyphRasterizationSwitchName"/> (for example
/// <c>&lt;RuntimeHostConfigurationOption Include="ProGPU.Wpf.UseNativeGlyphRasterization" Value="true" /&gt;</c>
/// in the application project), before the first window is shown.
/// <c>PROGPU_FORCE_BUILTIN_GLYPH_RASTERIZER=1</c> overrides both and keeps
/// ProGPU's own rasterizer, for deterministic screenshots and pixel tests.
/// </para>
/// <para>
/// Changing the property at run time is supported: each window clears its
/// glyph cache and rebuilds its text on its next rendered frame. A window that
/// is not repainting keeps its old glyphs until something invalidates it.
/// </para>
/// </remarks>
public static class ProGpuWpfTextRendering
{
    /// <summary>AppContext switch that supplies the initial value of <see cref="UseNativeGlyphRasterization"/>.</summary>
    public const string NativeGlyphRasterizationSwitchName = "ProGPU.Wpf.UseNativeGlyphRasterization";

    private static readonly object Gate = new();
    private static bool? _useNativeGlyphRasterization;
    private static int _version;
    private static IGlyphMaskProvider? _nativeProvider;

    /// <summary>
    /// True to rasterize small grayscale text with the operating system's glyph
    /// rasterizer where LibreWPF has one (CoreText on macOS). Defaults to the
    /// <see cref="NativeGlyphRasterizationSwitchName"/> AppContext switch, else false.
    /// </summary>
    public static bool UseNativeGlyphRasterization
    {
        get
        {
            lock (Gate)
            {
                return _useNativeGlyphRasterization ??= ReadSwitch();
            }
        }
        set
        {
            lock (Gate)
            {
                if (_useNativeGlyphRasterization == value) return;
                _useNativeGlyphRasterization = value;
                _version++;
            }
        }
    }

    /// <summary>
    /// True when native glyph rasterization is requested, available on this OS
    /// and not overridden by <c>PROGPU_FORCE_BUILTIN_GLYPH_RASTERIZER=1</c>.
    /// </summary>
    public static bool IsNativeGlyphRasterizationActive =>
        UseNativeGlyphRasterization &&
        CoreTextGlyphMaskProvider.IsSupported &&
        !GlyphAtlas.ForceBuiltInRasterizer;

    internal static int Version => Volatile.Read(ref _version);

    /// <summary>
    /// Brings a compositor's glyph atlas in line with the policy. Returns the
    /// policy version applied, so callers can skip work until it changes.
    /// </summary>
    internal static int Apply(ProGpuCompositor compositor)
    {
        int version = Version;
        IGlyphMaskProvider? provider = IsNativeGlyphRasterizationActive ? GetNativeProvider() : null;
        compositor.Atlas.MaskProvider = provider;
        return version;
    }

    private static IGlyphMaskProvider GetNativeProvider()
    {
        lock (Gate)
        {
            // One provider serves every window; it serializes its own work.
            return _nativeProvider ??= new CoreTextGlyphMaskProvider();
        }
    }

    private static bool ReadSwitch() =>
        AppContext.TryGetSwitch(NativeGlyphRasterizationSwitchName, out bool enabled) && enabled;
}
