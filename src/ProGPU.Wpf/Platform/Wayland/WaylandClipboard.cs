using System.Threading;
using System.Threading.Tasks;
using LeXtudio.UI;
using LeXtudio.UI.Hosting;

namespace System.Windows.Media.ProGPU.Platform.Wayland;

/// <summary>The clipboard of the calling thread's own Wayland windows.</summary>
internal sealed class WaylandClipboard : IClipboardBackend
{
    // The copy that other programs still get from this process.
    internal static volatile ClipboardCopy? s_offered;

    // The compositor tells the program the user works with, and no other.
    public ClipboardFeatures Features =>
        ClipboardFeatures.ReadAnytime | ClipboardFeatures.ReportsChanges | ClipboardFeatures.MarksSensitive;

    public bool TrySet(ClipboardCopy copy) => WaylandConnection.Current?.Data?.TrySet(copy) == true;

    /// <summary>On the calling thread: another one has no window, and the compositor answers at once.</summary>
    public ValueTask<bool> TrySetAsync(ClipboardCopy copy, CancellationToken cancellationToken) => new(TrySet(copy));

    public bool TryGet(out IClipboardContents? contents)
    {
        contents = null;
        return WaylandConnection.Current?.Data?.TryGet(out contents) == true;
    }

    public void Flush()
    {
        if (s_offered is { } copy)
        {
            ClipboardHost.KeepText(copy);
        }
    }
}
