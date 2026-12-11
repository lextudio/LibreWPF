using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace System.Windows.Media.ProGPU;

/// <summary>Messages that programs send to their windows through user32, for the shim that stands in for it.</summary>
/// <remarks>
/// The shim answers SendMessage without effect, except for what is handled here. Programs move a window by its caption
/// with <c>SendMessage(hwnd, WM_NCLBUTTONDOWN, HTCAPTION, 0)</c> while the left button is down; docking libraries do it
/// to a window they have just torn off another one.
/// </remarks>
internal static unsafe class WpfWin32CompatMessages
{
    private const int WM_NCLBUTTONDOWN = 0x00A1;
    private const int HTCAPTION = 2;
    private static bool s_installed;

    /// <summary>Only Linux for now: elsewhere the caption move is not checked yet with what programs expect of it.</summary>
    internal static void Install()
    {
        if (s_installed || !OperatingSystem.IsLinux())
        {
            return;
        }

        s_installed = true;
        try
        {
            SetMessageHandler(&OnSendMessage);
        }
        catch (DllNotFoundException)
        {
            // The program has no shim, so it has no use for one.
        }
        catch (EntryPointNotFoundException)
        {
            // A shim from before it took messages.
        }
    }

    [UnmanagedCallersOnly]
    private static int OnSendMessage(nint window, int message, nint wParam, nint lParam, nint* result)
    {
        *result = 0;
        if (message != WM_NCLBUTTONDOWN || wParam != HTCAPTION)
        {
            return 0;
        }

        try
        {
            return WpfPortableWindowActivation.TryDragMove(window) ? 1 : 0;
        }
        catch (Exception exception)
        {
            // Nothing may cross back into native code.
            Diagnostics.Trace.WriteLine($"SendMessage(WM_NCLBUTTONDOWN) failed: {exception}");
            return 0;
        }
    }

    [DllImport("user32.dll", EntryPoint = "ProGpuWin32CompatSetMessageHandler", ExactSpelling = true)]
    private static extern void SetMessageHandler(delegate* unmanaged<nint, int, nint, nint, nint*, int> handler);
}
