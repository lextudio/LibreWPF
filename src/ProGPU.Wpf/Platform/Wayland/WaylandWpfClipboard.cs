using System;
using System.Threading;
using System.Threading.Tasks;

namespace System.Windows.Media.ProGPU.Platform.Wayland;

/// <summary>The clipboard of the calling thread's own Wayland windows, and the tools' where there are none.</summary>
internal sealed class WaylandWpfClipboard(IWpfClipboard fallback) : IWpfClipboard
{
    public ValueTask<string?> GetTextAsync(CancellationToken cancellationToken = default) =>
        WaylandConnection.Current?.Data?.TryGetText(out string? text) == true
            ? ValueTask.FromResult(text)
            : fallback.GetTextAsync(cancellationToken);

    public ValueTask SetTextAsync(string? text, CancellationToken cancellationToken = default) =>
        WaylandConnection.Current?.Data?.TrySetText(text) == true
            ? ValueTask.CompletedTask
            : fallback.SetTextAsync(text, cancellationToken);
}
