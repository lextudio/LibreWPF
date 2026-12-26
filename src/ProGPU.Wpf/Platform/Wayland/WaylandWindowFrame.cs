using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Numerics;
using NWayland.Protocols.Viewporter;
using NWayland.Protocols.Wayland;
using NWayland.Protocols.XdgShell;
using ProGPU.Text;
using ProGPU.Wpf.Interop;
using Silk.NET.Maths;
using Shape = NWayland.Protocols.CursorShapeV1.WpCursorShapeDeviceV1.ShapeEnum;

namespace System.Windows.Media.ProGPU.Platform.Wayland;

/// <summary>What a frame shows and allows.</summary>
internal readonly record struct WaylandFrameStyle(
    bool HasTitle, bool CanResize, bool CanMinimize, bool CanMaximize, bool IsMaximized, bool IsActive,
    PortableTitleBarColors Colors = default);

/// <summary>The colors of a drawn title bar: its ground, what is written on it, and the discs of the buttons.</summary>
internal readonly record struct WaylandFrameColors(uint Ground, uint Ink, uint Button, uint HoveredButton, uint PressedButton)
{
    private const uint LightInk = 0xfffafafa;
    private const uint DarkInk = 0xff2e3436;

    internal static WaylandFrameColors Get(WaylandFrameStyle style)
    {
        if (style.Colors == default)
        {
            return new(
                style.IsActive ? 0xffebebeb : 0xfffafafa, style.IsActive ? DarkInk : 0xff9a9996, 0xffdcdcdc, 0xffcdcdcd, 0xffb5b5b5);
        }

        uint ground = 0xff000000 | (style.Colors.Background ?? 0xffebebeb);
        uint ink = 0xff000000 | (style.Colors.Foreground ?? (PortableTitleBarColors.IsLight(ground) ? DarkInk : LightInk));
        if (!style.IsActive)
        {
            // Away from the writing, which fades.
            ground = Mix(ground, PortableTitleBarColors.IsLight(ink) ? 0xff000000 : 0xffffffff, 0.25);
        }

        return new(
            ground, style.IsActive ? ink : Mix(ink, ground, 0.5), Mix(ground, ink, 0.08), Mix(ground, ink, 0.16), Mix(ground, ink, 0.28));
    }

    private static uint Mix(uint from, uint to, double part)
    {
        return 0xff000000 | Channel(16) | Channel(8) | Channel(0);

        uint Channel(int shift)
        {
            double a = (from >> shift) & 0xff, b = (to >> shift) & 0xff;
            return (uint)Math.Round(a + (b - a) * part) << shift;
        }
    }
}

/// <summary>What is under the pointer.</summary>
internal enum WaylandFramePart
{
    None, Title, Minimize, Maximize, Close, North, South, West, East, NorthWest, NorthEast, SouthWest, SouthEast,
}

/// <summary>
/// The title bar and borders of a window whose compositor does not draw them (GNOME). They stand around the
/// window's content on surfaces of their own, so that the content does not know about them.
/// </summary>
/// <remarks>
/// The surfaces are synchronized with the window's: what is drawn here appears with the window's next commit, so
/// that the frame and the content change their size together.
/// </remarks>
internal sealed class WaylandWindowFrame : IDisposable
{
    internal const int TitleHeight = 36;
    /// <summary>Around the window, for its shadow and for the pointer to resize it.</summary>
    private const int Margin = 12;
    private const int Corner = 20;
    private const int ButtonWidth = 34;
    private const int Radius = 9;
    private const float DragDistance = 4;

    private static TtfFont? s_font;
    private static bool s_fontSearched;

    private readonly WaylandWindow _window;
    private readonly WaylandConnection _connection;
    private readonly Side[] _sides = new Side[4];
    private WaylandFrameStyle _style;
    private Vector2D<int> _size;
    private double _scale;
    private string _title = string.Empty;
    private WaylandFramePart _hovered;
    private WaylandFramePart _pressed;
    private Vector2 _pointer;
    private uint _pressSerial;
    private long _titleClick;
    private Vector2 _titleClickPosition;

    internal WaylandWindowFrame(WaylandWindow window, WlSurface parent)
    {
        _window = window;
        _connection = window.Connection;
        for (int i = 0; i < _sides.Length; i++)
        {
            WlSurface surface = _connection.Compositor!.CreateSurface(null!);
            _sides[i] = new Side(
                surface,
                _connection.Subcompositor!.GetSubsurface(surface, parent),
                _connection.Viewporter?.GetViewport(surface));
            _connection.RegisterFrame(surface, this);
        }
    }

    /// <summary>How far the frame's visible part extends above the content.</summary>
    internal static int GetTitleHeight(WaylandFrameStyle style) => style.HasTitle ? TitleHeight : 0;

    internal WaylandWindow Window => _window;

    /// <summary>Where the four surfaces stand, counted from the content's corner.</summary>
    internal static Rectangle<int>[] GetSides(Vector2D<int> size, WaylandFrameStyle style)
    {
        int title = GetTitleHeight(style);
        // A maximized window has nothing beside it: no shadow, and no edge to drag.
        int margin = style.IsMaximized ? 0 : Margin;
        return
        [
            new(-margin, -title - margin, size.X + 2 * margin, title + margin),
            new(-margin, 0, margin, size.Y),
            new(size.X, 0, margin, size.Y),
            new(-margin, size.Y, size.X + 2 * margin, margin),
        ];
    }

    internal void Update(Vector2D<int> size, double scale, string title, WaylandFrameStyle style)
    {
        if (size == _size && scale == _scale && title == _title && style == _style)
        {
            return;
        }

        (_size, _scale, _title, _style) = (size, scale, title, style);
        Rectangle<int>[] places = GetSides(size, style);
        for (int i = 0; i < _sides.Length; i++)
        {
            Draw(_sides[i], places[i], isTop: i == 0);
        }
    }

    private void Draw(Side side, Rectangle<int> place, bool isTop)
    {
        side.Place = place;
        if (place.Size.X <= 0 || place.Size.Y <= 0)
        {
            side.Surface.Attach(null!, 0, 0);
            side.Surface.Commit();
            return;
        }

        // Without a viewport the scale is the whole number of a compositor that knows no other.
        double scale = side.Viewport != null ? _scale : Math.Max(1, (int)_scale);
        var picture = new WaylandPicture(
            WaylandWindow.ToPixels(place.Size.X, scale), WaylandWindow.ToPixels(place.Size.Y, scale));
        Paint(picture, place, _size, _style, scale);
        if (isTop && _style.HasTitle)
        {
            DrawTitle(picture, place, (float)scale);
        }

        side.Subsurface.SetPosition(place.Origin.X, place.Origin.Y);
        if (side.Viewport != null)
        {
            side.Viewport.SetDestination(place.Size.X, place.Size.Y);
        }
        else
        {
            side.Surface.SetBufferScale((int)scale);
        }

        side.Surface.Attach(WaylandSharedMemory.CreateBuffer(_connection.Shm!, picture), 0, 0);
        side.Surface.Damage(0, 0, int.MaxValue, int.MaxValue);
        side.Surface.Commit();
    }

    /// <summary>The title bar's ground with its round corners, a line around the window, and the shadow.</summary>
    internal static void Paint(
        WaylandPicture picture, Rectangle<int> place, Vector2D<int> size, WaylandFrameStyle style, double scale)
    {
        uint ground = WaylandFrameColors.Get(style).Ground;
        float title = GetTitleHeight(style);
        float radius = style.HasTitle && !style.IsMaximized ? Radius : 0;
        float shadow = style.IsActive ? 0.28f : 0.16f;
        float unit = 1 / (float)scale;
        for (int y = 0; y < picture.Height; y++)
        {
            float py = place.Origin.Y + (y + 0.5f) * unit;
            for (int x = 0; x < picture.Width; x++)
            {
                float px = place.Origin.X + (x + 0.5f) * unit;
                // How far the point is outside the window, whose upper corners are round.
                float dx = Math.Max(Math.Max(-px, px - size.X) + radius, 0);
                float dy = py < -title + radius ? -title + radius - py : Math.Max(py - size.Y, 0);
                float sideDistance = Math.Max(Math.Max(-px, px - size.X), 0);
                bool besideCorners = py < -title + radius;
                float distance = besideCorners
                    ? MathF.Sqrt(dx * dx + dy * dy) - radius
                    : MathF.Sqrt(sideDistance * sideDistance + dy * dy);
                if (distance > 0)
                {
                    float fade = Math.Max(0, 1 - distance / Margin);
                    // The line is one unit wide and replaces the shadow there.
                    picture.Blend(x, y, 0xff000000, distance < 1 ? shadow + 0.08f : shadow * fade * fade);
                }

                if (style.HasTitle && py < 0)
                {
                    picture.Blend(x, y, ground, besideCorners ? 0.5f - distance * (float)scale : distance > 0 ? 0 : 1);
                }
            }
        }
    }

    // ---- Title and buttons ----

    private static IEnumerable<(WaylandFramePart Part, float Left)> GetButtons(int width, WaylandFrameStyle style)
    {
        float left = width - ButtonWidth - 4;
        yield return (WaylandFramePart.Close, left);
        if (style.CanMaximize)
        {
            left -= ButtonWidth;
            yield return (WaylandFramePart.Maximize, left);
        }

        if (style.CanMinimize)
        {
            left -= ButtonWidth;
            yield return (WaylandFramePart.Minimize, left);
        }
    }

    private void DrawTitle(WaylandPicture picture, Rectangle<int> place, float scale)
    {
        WaylandFrameColors colors = WaylandFrameColors.Get(_style);
        uint ink = colors.Ink;
        float buttonsStart = _size.X;
        foreach (var (part, left) in GetButtons(_size.X, _style))
        {
            buttonsStart = left;
            var center = new Vector2(left + ButtonWidth / 2f - place.Origin.X, -TitleHeight / 2f - place.Origin.Y) * scale;
            uint disc = part == _pressed && part == _hovered ? colors.PressedButton
                : part == _hovered ? colors.HoveredButton : colors.Button;
            picture.Fill([WaylandPicture.Circle(center, 12 * scale)], disc);
            DrawIcon(picture, part, center, scale, ink);
        }

        // Centred in the window while there is room, as the other applications on such a desktop do it.
        float side = Math.Min(_size.X - buttonsStart + 8, _size.X / 2f - 60);
        float from = Math.Max(12, side);
        if (GetFont() is { } font)
        {
            picture.DrawText(
                _title, font, 14.5f * scale,
                (from - place.Origin.X) * scale, (buttonsStart - 8 - place.Origin.X) * scale,
                (-TitleHeight / 2f - place.Origin.Y) * scale, ink);
        }
    }

    private void DrawIcon(WaylandPicture picture, WaylandFramePart part, Vector2 center, float scale, uint ink)
    {
        float line = Math.Max(1, MathF.Round(1.4f * scale));
        float half = MathF.Round(4 * scale);
        // Straight lines on whole pixels stay sharp.
        center = new(MathF.Round(center.X), MathF.Round(center.Y));
        switch (part)
        {
            case WaylandFramePart.Close:
                var arm = new Vector2(half, half);
                var other = new Vector2(half, -half);
                picture.Fill([WaylandPicture.Line(center - arm, center + arm, line * 1.1f)], ink);
                picture.Fill([WaylandPicture.Line(center - other, center + other, line * 1.1f)], ink);
                break;
            case WaylandFramePart.Minimize:
                picture.Fill([WaylandPicture.Rectangle(center.X - half, center.Y + half - line, 2 * half, line)], ink);
                break;
            case WaylandFramePart.Maximize when _style.IsMaximized:
                float small = 2 * half - 2 * line;
                DrawBox(picture, center.X - half, center.Y - half + 2 * line, small, line, ink);
                picture.Fill([WaylandPicture.Rectangle(center.X - half + 2 * line, center.Y - half, small, line)], ink);
                picture.Fill([WaylandPicture.Rectangle(center.X + half - line, center.Y - half + line, line, small - line)], ink);
                break;
            case WaylandFramePart.Maximize:
                DrawBox(picture, center.X - half, center.Y - half, 2 * half, line, ink);
                break;
        }
    }

    private static void DrawBox(WaylandPicture picture, float x, float y, float size, float line, uint ink) =>
        picture.Fill(
        [
            WaylandPicture.Rectangle(x, y, size, size),
            WaylandPicture.Rectangle(x + line, y + line, size - 2 * line, size - 2 * line, hole: true),
        ], ink);

    private static TtfFont? GetFont()
    {
        if (s_fontSearched)
        {
            return s_font;
        }

        s_fontSearched = true;
        try
        {
            foreach (string family in (string[])["Adwaita Sans", "Cantarell", "Ubuntu", "Noto Sans", "DejaVu Sans"])
            {
                if (FontApi.FindSystemFont(family) != null &&
                    FontManager.Default.MatchFamily(family, new FontStyleRequest(weight: 700)) is { } font)
                {
                    return s_font = font;
                }
            }

            return s_font = FontManager.Default.MatchFamily(null, new FontStyleRequest(weight: 700));
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            // A window without its name is better than none.
            Trace.TraceWarning($"No font for window titles: {exception.Message}");
            return null;
        }
    }

    // ---- The pointer ----

    internal static WaylandFramePart HitTest(Vector2 point, Vector2D<int> size, WaylandFrameStyle style)
    {
        int title = GetTitleHeight(style);
        if (style.CanResize && !style.IsMaximized)
        {
            // Part of the title bar belongs to the upper edge, which is otherwise easy to miss.
            bool north = point.Y < -title + (title > 0 ? 3 : 0);
            bool south = point.Y >= size.Y;
            bool west = point.X < 0;
            bool east = point.X >= size.X;
            if (north || south || west || east)
            {
                bool nearTop = point.Y < -title + Corner;
                bool nearBottom = point.Y >= size.Y - Corner;
                bool nearLeft = point.X < Corner;
                bool nearRight = point.X >= size.X - Corner;
                return ((north || (west || east) && nearTop), (south || (west || east) && nearBottom),
                        (west || (north || south) && nearLeft), (east || (north || south) && nearRight)) switch
                {
                    (true, _, true, _) => WaylandFramePart.NorthWest,
                    (true, _, _, true) => WaylandFramePart.NorthEast,
                    (_, true, true, _) => WaylandFramePart.SouthWest,
                    (_, true, _, true) => WaylandFramePart.SouthEast,
                    (true, _, _, _) => WaylandFramePart.North,
                    (_, true, _, _) => WaylandFramePart.South,
                    (_, _, true, _) => WaylandFramePart.West,
                    _ => WaylandFramePart.East,
                };
            }
        }

        if (point.Y < -title || point.Y >= 0 || point.X < 0 || point.X >= size.X)
        {
            return WaylandFramePart.None;
        }

        foreach (var (part, left) in GetButtons(size.X, style))
        {
            if (point.X >= left && (point.X < left + ButtonWidth || part == WaylandFramePart.Close))
            {
                return part;
            }
        }

        return WaylandFramePart.Title;
    }

    internal static Shape GetShape(WaylandFramePart part) => part switch
    {
        WaylandFramePart.North => Shape.NResize,
        WaylandFramePart.South => Shape.SResize,
        WaylandFramePart.West => Shape.WResize,
        WaylandFramePart.East => Shape.EResize,
        WaylandFramePart.NorthWest => Shape.NwResize,
        WaylandFramePart.NorthEast => Shape.NeResize,
        WaylandFramePart.SouthWest => Shape.SwResize,
        WaylandFramePart.SouthEast => Shape.SeResize,
        _ => Shape.Default,
    };

    internal Shape PointerMoved(WlSurface surface, Vector2 position)
    {
        foreach (Side side in _sides)
        {
            if (side.Surface.Handle == surface.Handle)
            {
                _pointer = position + new Vector2(side.Place.Origin.X, side.Place.Origin.Y);
            }
        }

        if (_pressed == WaylandFramePart.Title && Vector2.Distance(_titleClickPosition, _pointer) > DragDistance)
        {
            // Not with the press: a click and a double click do not move a window, and the compositor takes the
            // pointer away as soon as it is asked to.
            _pressed = WaylandFramePart.None;
            _titleClick = 0;
            _window.BeginMove(_pressSerial);
        }

        Hover(HitTest(_pointer, _size, _style));
        return GetShape(_hovered);
    }

    internal void PointerLeft()
    {
        _pressed = WaylandFramePart.None;
        Hover(WaylandFramePart.None);
    }

    internal void PointerButton(uint serial, Silk.NET.Input.MouseButton button, bool pressed)
    {
        if (button == Silk.NET.Input.MouseButton.Right && pressed && _hovered == WaylandFramePart.Title)
        {
            _window.ShowWindowMenu(serial, (int)_pointer.X, (int)_pointer.Y);
            return;
        }

        if (button != Silk.NET.Input.MouseButton.Left)
        {
            return;
        }

        if (!pressed)
        {
            WaylandFramePart released = _pressed == _hovered ? _pressed : WaylandFramePart.None;
            _pressed = WaylandFramePart.None;
            RedrawTitle();
            _window.OnFrameButton(released);
            return;
        }

        switch (_hovered)
        {
            case WaylandFramePart.None:
                break;
            case WaylandFramePart.Title:
                bool again = _titleClick != 0 && Stopwatch.GetElapsedTime(_titleClick).TotalMilliseconds < 400 &&
                    Vector2.Distance(_titleClickPosition, _pointer) <= DragDistance;
                _titleClick = again ? 0 : Stopwatch.GetTimestamp();
                _titleClickPosition = _pointer;
                if (again && _style.CanMaximize)
                {
                    _window.OnFrameButton(WaylandFramePart.Maximize);
                }
                else
                {
                    _pressed = WaylandFramePart.Title;
                    _pressSerial = serial;
                }

                break;
            case WaylandFramePart.Minimize or WaylandFramePart.Maximize or WaylandFramePart.Close:
                _pressed = _hovered;
                RedrawTitle();
                break;
            default:
                _window.BeginResize(serial, GetEdge(_hovered));
                break;
        }
    }

    private static XdgToplevel.ResizeEdgeEnum GetEdge(WaylandFramePart part) => part switch
    {
        WaylandFramePart.North => XdgToplevel.ResizeEdgeEnum.Top,
        WaylandFramePart.South => XdgToplevel.ResizeEdgeEnum.Bottom,
        WaylandFramePart.West => XdgToplevel.ResizeEdgeEnum.Left,
        WaylandFramePart.East => XdgToplevel.ResizeEdgeEnum.Right,
        WaylandFramePart.NorthWest => XdgToplevel.ResizeEdgeEnum.TopLeft,
        WaylandFramePart.NorthEast => XdgToplevel.ResizeEdgeEnum.TopRight,
        WaylandFramePart.SouthWest => XdgToplevel.ResizeEdgeEnum.BottomLeft,
        _ => XdgToplevel.ResizeEdgeEnum.BottomRight,
    };

    private void Hover(WaylandFramePart part)
    {
        if (_hovered != part)
        {
            _hovered = part;
            RedrawTitle();
        }
    }

    private void RedrawTitle()
    {
        if (_style.HasTitle && _size.X > 0)
        {
            Draw(_sides[0], _sides[0].Place, isTop: true);
            _window.CommitFrame();
        }
    }

    public void Dispose()
    {
        _connection.Input.ForgetFrame(this);
        foreach (Side side in _sides)
        {
            _connection.UnregisterFrame(side.Surface);
            side.Viewport?.Destroy();
            side.Subsurface.Destroy();
            side.Surface.Destroy();
        }
    }

    private sealed class Side(WlSurface surface, WlSubsurface subsurface, WpViewport? viewport)
    {
        internal WlSurface Surface { get; } = surface;
        internal WlSubsurface Subsurface { get; } = subsurface;
        internal WpViewport? Viewport { get; } = viewport;
        internal Rectangle<int> Place { get; set; }
    }
}
