using ProGPU.Backend;
using ProGPU.Wpf.Interop;

namespace System.Windows.Media.ProGPU.Platform;

/// <summary>
/// Adapts the neutral <see cref="IPortableAccessibilitySource"/> contract (source-built
/// WPF provider) to the backend's native Cocoa bridge contract. The two DTO families
/// stay separate because LibreWPF.Interop must not depend on ProGPU.Backend.
/// </summary>
internal sealed class CocoaAccessibilityBridge : ICocoaAccessibilitySource, IDisposable
{
    private readonly IPortableAccessibilitySource _source;
    private readonly NativeWindowHandle _window;
    private bool _disposed;

    internal CocoaAccessibilityBridge(NativeWindowHandle window, IPortableAccessibilitySource source)
    {
        ArgumentNullException.ThrowIfNull(source);
        _window = window;
        _source = source;
        _source.SetNotificationSink(OnNotification);
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        try
        {
            _source.SetNotificationSink(null);
        }
        finally
        {
            (_source as IDisposable)?.Dispose();
        }
    }

    private void OnNotification(string id, PortableAccessibilityNotification notification) =>
        CocoaAccessibility.Notify(_window, id, MapNotification(notification));

    private static CocoaAccessibilityNotification MapNotification(PortableAccessibilityNotification notification) =>
        notification switch
        {
            PortableAccessibilityNotification.FocusedElementChanged => CocoaAccessibilityNotification.FocusedElementChanged,
            PortableAccessibilityNotification.SelectedChildrenChanged => CocoaAccessibilityNotification.SelectedChildrenChanged,
            PortableAccessibilityNotification.LayoutChanged => CocoaAccessibilityNotification.LayoutChanged,
            PortableAccessibilityNotification.RowExpanded => CocoaAccessibilityNotification.RowExpanded,
            PortableAccessibilityNotification.RowCollapsed => CocoaAccessibilityNotification.RowCollapsed,
            PortableAccessibilityNotification.LiveRegionChanged =>
                CocoaAccessibilityNotification.LiveRegionChanged,
            _ => CocoaAccessibilityNotification.ValueChanged,
        };

    public IReadOnlyList<CocoaAccessibilityNode> CreateNodes()
    {
        IReadOnlyList<PortableAccessibilityNode> nodes = _source.CreateNodes();
        if (nodes.Count == 0) return [];
        var converted = new CocoaAccessibilityNode[nodes.Count];
        for (int i = 0; i < converted.Length; i++)
        {
            PortableAccessibilityNode node = nodes[i];
            converted[i] = new CocoaAccessibilityNode(
                node.Id,
                node.ParentId,
                MapRole(node.Role),
                node.Label,
                node.Value,
                new CocoaAccessibilityFrame(node.Frame.X, node.Frame.Y, node.Frame.Width, node.Frame.Height),
                node.Enabled,
                node.IsSecure,
                node.SelectionStart,
                node.SelectionLength,
                node.IsFocused,
                node.IsSelected,
                node.HelpText,
                node.HeadingLevel,
                node.LiveSetting,
                node.IsFocusable,
                node.IsExpanded);
        }
        return converted;
    }

    public bool PerformPress(string id) => _source.PerformPress(id);

    public bool TrySetValue(string id, string value) => _source.TrySetValue(id, value);

    public bool TryRequestFocus(string id) => _source.TryRequestFocus(id);

    public bool TryIncrement(string id) => _source.TryIncrement(id);

    public bool TryDecrement(string id) => _source.TryDecrement(id);

    public bool TryBringIntoView(string id) => _source.TryBringIntoView(id);

    public bool TrySetSelected(string id, bool selected) => _source.TrySetSelected(id, selected);

    public bool TrySetExpanded(string id, bool expanded) => _source.TrySetExpanded(id, expanded);

    public long Revision => _source.Revision;

    private static CocoaAccessibilityRole MapRole(PortableAccessibilityRole role) => role switch
    {
        PortableAccessibilityRole.Button => CocoaAccessibilityRole.Button,
        PortableAccessibilityRole.StaticText => CocoaAccessibilityRole.StaticText,
        PortableAccessibilityRole.TextField => CocoaAccessibilityRole.TextField,
        PortableAccessibilityRole.CheckBox => CocoaAccessibilityRole.CheckBox,
        PortableAccessibilityRole.RadioButton => CocoaAccessibilityRole.RadioButton,
        PortableAccessibilityRole.ComboBox => CocoaAccessibilityRole.ComboBox,
        PortableAccessibilityRole.List => CocoaAccessibilityRole.List,
        PortableAccessibilityRole.ListItem => CocoaAccessibilityRole.ListItem,
        PortableAccessibilityRole.Slider => CocoaAccessibilityRole.Slider,
        PortableAccessibilityRole.ScrollBar => CocoaAccessibilityRole.ScrollBar,
        PortableAccessibilityRole.MenuItem => CocoaAccessibilityRole.MenuItem,
        PortableAccessibilityRole.Link => CocoaAccessibilityRole.Link,
        PortableAccessibilityRole.Image => CocoaAccessibilityRole.Image,
        PortableAccessibilityRole.ProgressBar => CocoaAccessibilityRole.ProgressBar,
        PortableAccessibilityRole.TabGroup => CocoaAccessibilityRole.TabGroup,
        PortableAccessibilityRole.TabItem => CocoaAccessibilityRole.TabItem,
        PortableAccessibilityRole.Tree => CocoaAccessibilityRole.Tree,
        PortableAccessibilityRole.TreeItem => CocoaAccessibilityRole.TreeItem,
        PortableAccessibilityRole.Table => CocoaAccessibilityRole.Table,
        PortableAccessibilityRole.Cell => CocoaAccessibilityRole.Cell,
        PortableAccessibilityRole.ScrollArea => CocoaAccessibilityRole.ScrollArea,
        PortableAccessibilityRole.DisclosureTriangle => CocoaAccessibilityRole.DisclosureTriangle,
        PortableAccessibilityRole.Header => CocoaAccessibilityRole.Header,
        PortableAccessibilityRole.Popover => CocoaAccessibilityRole.Popover,
        PortableAccessibilityRole.Handle => CocoaAccessibilityRole.Handle,
        PortableAccessibilityRole.Incrementor => CocoaAccessibilityRole.Incrementor,
        PortableAccessibilityRole.PopUpButton => CocoaAccessibilityRole.PopUpButton,
        PortableAccessibilityRole.Grid => CocoaAccessibilityRole.Grid,
        PortableAccessibilityRole.Toolbar => CocoaAccessibilityRole.Toolbar,
        PortableAccessibilityRole.StatusBar => CocoaAccessibilityRole.StatusBar,
        PortableAccessibilityRole.TitleBar => CocoaAccessibilityRole.TitleBar,
        PortableAccessibilityRole.MenuBar => CocoaAccessibilityRole.MenuBar,
        _ => CocoaAccessibilityRole.Group,
    };
}

/// <summary>
/// Host entry point for macOS accessibility: attaches a portable root's provider to
/// a live Cocoa window. Native window ownership stays with the caller; the bridge
/// and retained AppKit elements are released by <see cref="Detach"/>. Calls must run
/// on the AppKit main thread, which is also the WPF dispatcher thread of the root.
/// <para>
/// <see cref="TryAttach"/> takes ownership of <paramref name="source"/> unconditionally:
/// the provider is disposed when attachment is rejected, throws, or when the later
/// registration is detached. A provider cannot be reused for a second attach.
/// </para>
/// </summary>
public static class CocoaAccessibilityHost
{
    private static readonly Dictionary<nint, CocoaAccessibilityBridge> s_bridges = new();
    private static readonly object s_bridgeLock = new();

    public static bool TryAttach(NativeWindowHandle window, IPortableAccessibilitySource source)
    {
        ArgumentNullException.ThrowIfNull(source);
        CocoaAccessibilityBridge? bridge = null;
        try
        {
            Detach(window);
            bridge = new CocoaAccessibilityBridge(window, source);
            if (!CocoaAccessibility.TryAttach(window, bridge))
            {
                bridge.Dispose();
                return false;
            }

            lock (s_bridgeLock)
            {
                s_bridges[window.Handle] = bridge;
            }
            return true;
        }
        catch
        {
            // A later failure (e.g. registry bookkeeping) leaves a native registration
            // behind; detach it before releasing the bridge/provider.
            try { CocoaAccessibility.Detach(window); } catch { }
            if (bridge != null)
            {
                bridge.Dispose();
            }
            else
            {
                // Ownership transferred to this call; dispose a source that never
                // reached a bridge (including a throwing pre-attach detach).
                (source as IDisposable)?.Dispose();
            }
            throw;
        }
    }

    public static bool Detach(NativeWindowHandle window)
    {
        CocoaAccessibility.Detach(window);
        CocoaAccessibilityBridge? bridge = null;
        lock (s_bridgeLock)
        {
            s_bridges.Remove(window.Handle, out bridge);
        }

        if (bridge != null)
        {
            bridge.Dispose();
            return true;
        }

        return false;
    }
}
