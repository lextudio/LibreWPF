using System;
using System.Collections.Generic;

namespace ProGPU.Wpf.Interop;

/// <summary>What a drag offers to other applications: the forms they understand.</summary>
public sealed class PortableDragPayload
{
    public PortableDragPayload(IReadOnlyList<string>? files, string? text)
    {
        Files = files ?? Array.Empty<string>();
        Text = text;
    }

    /// <summary>Local file paths, offered as a list of file URIs.</summary>
    public IReadOnlyList<string> Files { get; }

    /// <summary>Plain text, or null.</summary>
    public string? Text { get; }
}

/// <summary>
/// Carries a WPF drag beyond the window it started in, where only the operating system knows what lies under the
/// pointer: other applications, and the other windows of this one.
/// </summary>
/// <remarks>
/// Effects are the values of <c>System.Windows.DragDropEffects</c>. While such a drag runs, the windows of this
/// application learn of it as of any drag from outside, and the drag source keeps waiting in <c>DoDragDrop</c>.
/// </remarks>
public interface IPortableDragSourceService
{
    /// <summary>Hands the drag to the system while the left button is still down.</summary>
    /// <param name="completed">Called once on the window's thread with the effect the target chose, or none.</param>
    /// <returns>False when the system cannot take the drag now; nothing was started and nothing will be called.</returns>
    bool TryStart(PortableDragPayload payload, int allowedEffects, Action<int> completed);
}

/// <summary>Typed host attachment, independent of source assembly identities.</summary>
public interface IPortableDragSourceHost
{
    IPortableDragSourceService? DragSourceService { get; set; }
}
