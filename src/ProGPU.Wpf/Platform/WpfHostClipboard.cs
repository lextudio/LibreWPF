using ProGPU.Wpf.Interop;

namespace System.Windows.Media.ProGPU.Platform;

/// <summary>For the heads of phones and pages, which have no desktop that would do it.</summary>
public static class WpfHostClipboard
{
    /// <summary>Puts the clipboard that LeXtudio.UI.DataTransfer has for this system behind <c>System.Windows.Clipboard</c>.</summary>
    public static void UseSystem()
    {
        if (PortableWpfServiceRegistry.TryGetClipboardService(PortableWpfServiceKey.PresentationCore, out var service))
        {
            service.TryRegister(DesktopWpfClipboard.Instance);
        }
    }
}
