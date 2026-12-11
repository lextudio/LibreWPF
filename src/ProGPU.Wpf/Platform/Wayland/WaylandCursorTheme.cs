using System;
using System.Collections.Generic;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;
using NWayland.Protocols.Wayland;
using Shape = NWayland.Protocols.CursorShapeV1.WpCursorShapeDeviceV1.ShapeEnum;

namespace System.Windows.Media.ProGPU.Platform.Wayland;

/// <summary>
/// Pointer shapes from the user's cursor theme, for a compositor without <c>wp_cursor_shape_manager_v1</c> (GNOME
/// before 48), where a client draws the pointer itself.
/// </summary>
internal sealed unsafe class WaylandCursorTheme
{
    private readonly WaylandConnection _connection;
    private readonly WlSurface _surface;
    private readonly string? _name = Environment.GetEnvironmentVariable("XCURSOR_THEME");
    private readonly int _size =
        int.TryParse(Environment.GetEnvironmentVariable("XCURSOR_SIZE"), NumberStyles.None, CultureInfo.InvariantCulture, out int size) &&
        size is > 0 and <= 256 ? size : 24;
    // A theme belongs to one pixel size. They stay: the compositor may still show a picture of any of them.
    private readonly Dictionary<int, nint> _themes = new();
    private readonly Dictionary<nint, WlBuffer> _buffers = new();

    private WaylandCursorTheme(WaylandConnection connection)
    {
        _connection = connection;
        _surface = connection.Compositor!.CreateSurface(null!);
    }

    internal static WaylandCursorTheme? TryCreate(WaylandConnection connection) =>
        connection.Shm != null && NativeLibrary.TryLoad(Library, out _) ? new WaylandCursorTheme(connection) : null;

    internal void Show(WlPointer pointer, uint serial, Shape shape, double windowScale)
    {
        int scale = Math.Clamp((int)Math.Ceiling(windowScale), 1, 8);
        CursorImage* image = FindImage(shape, scale);
        if (image == null)
        {
            return;
        }

        nint handle = wl_cursor_image_get_buffer(image);
        if (handle == 0)
        {
            return;
        }

        if (!_buffers.TryGetValue(handle, out WlBuffer? buffer))
        {
            // The theme owns the buffer.
            buffer = WlBuffer.Import(_connection.Display, _connection.Display, handle, false, null!);
            _buffers[handle] = buffer;
        }

        // A theme without this size gives its nearest one, whose sides need not be multiples of the scale.
        if (image->Width % scale != 0 || image->Height % scale != 0)
        {
            scale = 1;
        }

        pointer.SetCursor(serial, _surface, (int)image->HotspotX / scale, (int)image->HotspotY / scale);
        _surface.SetBufferScale(scale);
        _surface.Attach(buffer, 0, 0);
        _surface.Damage(0, 0, int.MaxValue, int.MaxValue);
        _surface.Commit();
    }

    private CursorImage* FindImage(Shape shape, int scale)
    {
        if (!_themes.TryGetValue(scale, out nint theme))
        {
            theme = wl_cursor_theme_load(_name, _size * scale, _connection.Shm!.Handle);
            _themes[scale] = theme;
        }

        if (theme == 0)
        {
            return null;
        }

        foreach (string name in GetNames(shape))
        {
            Cursor* cursor = wl_cursor_theme_get_cursor(theme, name);
            if (cursor != null && cursor->ImageCount > 0)
            {
                return cursor->Images[0];
            }
        }

        return null;
    }

    /// <summary>The name in today's themes, then the one X11 themes use, then the arrow.</summary>
    internal static IEnumerable<string> GetNames(Shape shape)
    {
        var name = new StringBuilder();
        foreach (char character in shape.ToString())
        {
            if (char.IsUpper(character) && name.Length > 0)
            {
                name.Append('-');
            }

            name.Append(char.ToLowerInvariant(character));
        }

        yield return name.ToString();
        string? legacy = shape switch
        {
            Shape.Text => "xterm",
            Shape.Pointer => "hand2",
            Shape.Crosshair => "cross",
            Shape.Wait => "watch",
            Shape.Progress => "left_ptr_watch",
            Shape.AllScroll => "fleur",
            Shape.NotAllowed => "crossed_circle",
            Shape.EwResize => "sb_h_double_arrow",
            Shape.NsResize => "sb_v_double_arrow",
            Shape.NwseResize => "bottom_right_corner",
            Shape.NeswResize => "bottom_left_corner",
            Shape.NResize => "top_side",
            Shape.SResize => "bottom_side",
            Shape.WResize => "left_side",
            Shape.EResize => "right_side",
            Shape.NwResize => "top_left_corner",
            Shape.NeResize => "top_right_corner",
            Shape.SwResize => "bottom_left_corner",
            Shape.SeResize => "bottom_right_corner",
            _ => null,
        };
        if (legacy != null)
        {
            yield return legacy;
        }

        yield return "left_ptr";
    }

    private const string Library = "libwayland-cursor.so.0";

    [StructLayout(LayoutKind.Sequential)]
    private struct CursorImage
    {
        public uint Width;
        public uint Height;
        public uint HotspotX;
        public uint HotspotY;
        public uint Delay;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Cursor
    {
        public uint ImageCount;
        public CursorImage** Images;
        public byte* Name;
    }

    [DllImport(Library, CharSet = CharSet.Ansi)]
    private static extern nint wl_cursor_theme_load(string? name, int size, nint shm);

    [DllImport(Library, CharSet = CharSet.Ansi)]
    private static extern Cursor* wl_cursor_theme_get_cursor(nint theme, string name);

    [DllImport(Library)]
    private static extern nint wl_cursor_image_get_buffer(CursorImage* image);
}
