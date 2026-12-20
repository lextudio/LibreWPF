using System.Runtime.CompilerServices;
using ProGPU.Backend;
using System.Windows.Media.ProGPU.Platform;

namespace System.Windows.Media.ProGPU;

/// <summary>
/// Lets the platform message box service find the native window of a WPF window host owner, or of the active host,
/// without the platform layer depending on the host type.
/// </summary>
internal static class WpfMessageBoxHostOwner
{
    [ModuleInitializer]
    internal static void Register()
    {
        ProcessWpfMessageBoxService.HostOwnerResolver = Resolve;
    }

    internal static NativeWindowHandle Resolve(object? owner)
    {
        if (owner is ProGpuWpfWindowHost host)
        {
            return ProcessWpfMessageBoxService.ResolveWindowNativeHandle(host.SilkWindow);
        }

        return WpfPortableWindowActivation.TryGetActiveHost(owner, out ProGpuWpfWindowHost? activeHost)
            ? ProcessWpfMessageBoxService.ResolveWindowNativeHandle(activeHost!.SilkWindow)
            : NativeWindowHandle.Empty;
    }
}
