using System;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace System.Windows.Media.ProGPU.Platform;

/// <summary>
/// The surfaces of Direct3D 12 have no transparency: the empty part of a popup, beside and below a drop-down, was black. This
/// cuts the window to what it draws, as <see cref="X11WindowShape"/> does without a compositing manager.
/// </summary>
[SupportedOSPlatform("windows")]
internal sealed unsafe class WindowsWindowShape
{
    private const uint RdhRectangles = 1;

    private X11WindowShape.XRectangle[]? _applied;

    /// <summary>Cuts the window to the visible pixels. The alpha is the last of the four bytes of a pixel.</summary>
    internal void Apply(nint window, ReadOnlySpan<byte> pixels, int width, int height)
    {
        X11WindowShape.XRectangle[] rectangles = X11WindowShape.GetVisibleRectangles(pixels, width, height);
        if (_applied != null && _applied.AsSpan().SequenceEqual(rectangles))
        {
            return;
        }

        byte[] data = CreateRegionData(rectangles, width, height);
        nint region;
        fixed (byte* first = data)
        {
            region = ExtCreateRegion(0, (uint)data.Length, first);
        }

        if (region == 0)
        {
            return;
        }

        // The window owns the region from here on, unless the call fails.
        if (SetWindowRgn(window, region, redraw: 1) == 0)
        {
            DeleteObject(region);
            return;
        }

        _applied = rectangles;
    }

    /// <summary>RGNDATA: a header of 32 bytes, then a RECT for each rectangle.</summary>
    internal static byte[] CreateRegionData(ReadOnlySpan<X11WindowShape.XRectangle> rectangles, int width, int height)
    {
        var data = new byte[32 + (rectangles.Length * 16)];
        Span<int> values = MemoryMarshal.Cast<byte, int>(data.AsSpan());
        values[0] = 32;
        values[1] = (int)RdhRectangles;
        values[2] = rectangles.Length;
        values[3] = rectangles.Length * 16;
        values[6] = width;
        values[7] = height;
        for (int i = 0; i < rectangles.Length; i++)
        {
            X11WindowShape.XRectangle rectangle = rectangles[i];
            Span<int> target = values.Slice(8 + (i * 4), 4);
            target[0] = rectangle.X;
            target[1] = rectangle.Y;
            target[2] = rectangle.X + rectangle.Width;
            target[3] = rectangle.Y + rectangle.Height;
        }

        return data;
    }

    [DllImport("gdi32.dll")]
    private static extern nint ExtCreateRegion(nint transform, uint size, byte* data);

    [DllImport("gdi32.dll")]
    private static extern int DeleteObject(nint handle);

    [DllImport("user32.dll")]
    private static extern int SetWindowRgn(nint window, nint region, int redraw);
}
