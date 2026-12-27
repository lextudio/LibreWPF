using ProGPU.Wpf.Interop;
using System.Windows.Media.ProGPU.Composition;

namespace System.Windows.Media.ProGPU;

/// <summary>
/// Installs the portable glyph-outline provider without the renderer, for the Windows MIL renderer: it draws a portable font's
/// glyph runs as outline geometry, since MIL has no DirectWrite face for them. Also installs the dialogs of
/// OpenAvalon.Dialogs, which MIL can draw; message boxes stay those of Windows. Selects no media backend and installs no
/// other service. Idempotent; preserves an explicit provider override.
/// </summary>
public static class ProGpuWpfGlyphOutlines
{
    public static void Register()
    {
        WpfPortableTextFormatting.EnsureGlyphOutlineProviderRegistered();
        WpfPortableDialogService.EnsureRegistered();
    }
}
