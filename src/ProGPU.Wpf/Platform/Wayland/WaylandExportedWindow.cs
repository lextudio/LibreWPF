using NWayland.Protocols.XdgForeignUnstableV2;

namespace System.Windows.Media.ProGPU.Platform.Wayland;

/// <summary>
/// A window whose handle another program may use as the parent of its own window (xdg-foreign), as the file dialog of the
/// desktop portal does. Only for Wayland; X11 windows have a number that every program can use. The handle is valid until
/// <see cref="Dispose"/>.
/// </summary>
internal sealed class WaylandExportedWindow : IDisposable
{
    private readonly WaylandConnection _connection;
    private ZxdgExportedV2? _exported;

    private WaylandExportedWindow(WaylandConnection connection, WaylandWindow window)
    {
        _connection = connection;
        _exported = connection.Exporter!.ExportToplevel(window.Surface!, new HandleListener(this));
        // The compositor answers at once, and the handle is needed before the dialog is asked for.
        connection.Display.Roundtrip();
    }

    internal string? Handle { get; private set; }

    /// <returns>Null for a popup, a window that is not shown, or a compositor without the protocol.</returns>
    internal static WaylandExportedWindow? TryCreate(WaylandWindow window)
    {
        if (window.Connection.Exporter == null || window.Surface == null || window.Toplevel == null)
        {
            return null;
        }

        var exported = new WaylandExportedWindow(window.Connection, window);
        if (!string.IsNullOrEmpty(exported.Handle))
        {
            return exported;
        }

        exported.Dispose();
        return null;
    }

    public void Dispose()
    {
        if (_exported is { } exported)
        {
            _exported = null;
            exported.Destroy();
            _connection.Flush();
        }
    }

    private sealed class HandleListener(WaylandExportedWindow owner) : ZxdgExportedV2.Listener
    {
        protected override void Handle(ZxdgExportedV2 eventSender, string handle) => owner.Handle = handle;
    }
}
