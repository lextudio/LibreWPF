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

    internal CocoaAccessibilityBridge(
        NativeWindowHandle window, IPortableAccessibilitySource source, long attachmentToken)
    {
        ArgumentNullException.ThrowIfNull(source);
        _window = window;
        _source = source;
        AttachmentToken = attachmentToken;
        _source.SetNotificationSink(OnNotification);
    }

    /// <summary>Identity of this attachment; a recycled native handle gets a new token.</summary>
    internal long AttachmentToken { get; }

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

    internal static CocoaAccessibilityNotification MapNotification(
        PortableAccessibilityNotification notification) =>
        notification switch
        {
            PortableAccessibilityNotification.FocusedElementChanged => CocoaAccessibilityNotification.FocusedElementChanged,
            PortableAccessibilityNotification.SelectedChildrenChanged => CocoaAccessibilityNotification.SelectedChildrenChanged,
            PortableAccessibilityNotification.LayoutChanged => CocoaAccessibilityNotification.LayoutChanged,
            PortableAccessibilityNotification.RowExpanded => CocoaAccessibilityNotification.RowExpanded,
            PortableAccessibilityNotification.RowCollapsed => CocoaAccessibilityNotification.RowCollapsed,
            PortableAccessibilityNotification.LiveRegionChanged =>
                CocoaAccessibilityNotification.LiveRegionChanged,
            PortableAccessibilityNotification.TitleChanged =>
                CocoaAccessibilityNotification.TitleChanged,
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
                MapRole(node.Role, node.IsEditable),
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
                node.IsExpanded,
                node.LabelledBy);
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

    private static CocoaAccessibilityRole MapRole(PortableAccessibilityRole role, bool isEditable) => role switch
    {
        PortableAccessibilityRole.Button => CocoaAccessibilityRole.Button,
        PortableAccessibilityRole.StaticText => CocoaAccessibilityRole.StaticText,
        PortableAccessibilityRole.TextField => CocoaAccessibilityRole.TextField,
        PortableAccessibilityRole.CheckBox => CocoaAccessibilityRole.CheckBox,
        PortableAccessibilityRole.RadioButton => CocoaAccessibilityRole.RadioButton,
        // Non-editable WPF combo boxes behave like AppKit pop-up buttons (the reference
        // macOS implementation maps AutomationComboBox to NSAccessibilityPopUpButtonRole);
        // editable ones keep AXComboBox so their text value stays settable.
        PortableAccessibilityRole.ComboBox => isEditable
            ? CocoaAccessibilityRole.ComboBox
            : CocoaAccessibilityRole.PopUpButton,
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
        PortableAccessibilityRole.Menu => CocoaAccessibilityRole.Menu,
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
    private static long s_nextAttachmentToken;

    public static bool TryAttach(NativeWindowHandle window, IPortableAccessibilitySource source) =>
        TryAttach(window, source, out _);

    /// <summary>
    /// Attaches <paramref name="source"/> and returns an attachment that detaches only its own
    /// bridge. The token keeps a stale registration from detaching a newer window that reused
    /// the same native handle.
    /// </summary>
    internal static bool TryAttach(
        NativeWindowHandle window,
        IPortableAccessibilitySource source,
        out CocoaAccessibilityAttachment? attachment)
    {
        ArgumentNullException.ThrowIfNull(source);
        attachment = null;
        CocoaAccessibilityBridge? bridge = null;
        long token = Interlocked.Increment(ref s_nextAttachmentToken);
        try
        {
            Detach(window);
            bridge = new CocoaAccessibilityBridge(window, source, token);
            if (!CocoaAccessibility.TryAttach(window, bridge))
            {
                bridge.Dispose();
                return false;
            }

            lock (s_bridgeLock)
            {
                s_bridges[window.Handle] = bridge;
            }
            attachment = new CocoaAccessibilityAttachment(window, token);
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

    /// <summary>True while this window still owns an attached bridge.</summary>
    public static bool IsAttached(NativeWindowHandle window)
    {
        lock (s_bridgeLock)
        {
            return s_bridges.ContainsKey(window.Handle);
        }
    }

    public static bool Detach(NativeWindowHandle window)
    {
        CocoaAccessibilityBridge? bridge;
        lock (s_bridgeLock)
        {
            if (!s_bridges.Remove(window.Handle, out bridge))
            {
                return false;
            }
        }

        CocoaAccessibility.Detach(window);
        bridge.Dispose();
        return true;
    }

    /// <summary>
    /// Test seam: replaces the bridge registered for a handle without touching AppKit.
    /// Production registration only happens in <see cref="TryAttach"/>.
    /// </summary>
    internal static CocoaAccessibilityBridge? SwapBridgeForTest(
        NativeWindowHandle window, CocoaAccessibilityBridge? bridge)
    {
        lock (s_bridgeLock)
        {
            s_bridges.Remove(window.Handle, out CocoaAccessibilityBridge? previous);
            if (bridge != null)
            {
                s_bridges[window.Handle] = bridge;
            }
            return previous;
        }
    }

    /// <summary>Detaches only when <paramref name="token"/> still owns the window's bridge.</summary>
    internal static bool Detach(NativeWindowHandle window, long token)
    {
        CocoaAccessibilityBridge? bridge;
        lock (s_bridgeLock)
        {
            if (!s_bridges.TryGetValue(window.Handle, out bridge) ||
                bridge.AttachmentToken != token)
            {
                return false;
            }

            s_bridges.Remove(window.Handle);
        }

        CocoaAccessibility.Detach(window);
        bridge.Dispose();
        return true;
    }
}

/// <summary>
/// Disposable handle for one successful <see cref="CocoaAccessibilityHost.TryAttach"/> call.
/// Disposing it twice is harmless; disposing a superseded attachment is a no-op.
/// </summary>
internal sealed class CocoaAccessibilityAttachment(NativeWindowHandle window, long token) : IDisposable
{
    private readonly NativeWindowHandle _window = window;
    private readonly long _token = token;
    private int _disposed;

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        CocoaAccessibilityHost.Detach(_window, _token);
    }
}
