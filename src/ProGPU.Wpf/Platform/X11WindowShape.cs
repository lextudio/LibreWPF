using System;
using System.Collections.Generic;
using System.Globalization;
using System.Runtime.InteropServices;

namespace System.Windows.Media.ProGPU.Platform;

/// <summary>
/// Without a compositing manager an X11 server shows the transparent part of a window as black: the shadow around a drop-down
/// became a black frame. This cuts the window to what it draws, with the SHAPE extension. Shadows are cut off with it.
/// </summary>
internal sealed unsafe class X11WindowShape
{
    private const string X11Library = "libX11.so.6";
    private const string XextLibrary = "libXext.so.6";
    private const int ShapeBounding = 0;
    private const int ShapeSet = 0;
    private const int Unsorted = 0;

    private XRectangle[]? _applied;
    private bool _isUnavailable;

    /// <summary>True if there is no compositing manager. Otherwise the window gets its full shape back, should it have been cut.</summary>
    internal bool IsNeeded(nint display, nint window)
    {
        if (_isUnavailable || display == 0 || window == 0)
        {
            return false;
        }

        try
        {
            string selection = "_NET_WM_CM_S" + XDefaultScreen(display).ToString(CultureInfo.InvariantCulture);
            if (XGetSelectionOwner(display, XInternAtom(display, selection, onlyIfExists: 0)) == 0)
            {
                return true;
            }

            if (_applied != null)
            {
                XShapeCombineMask(display, window, ShapeBounding, 0, 0, 0, ShapeSet);
                _applied = null;
            }
        }
        catch (Exception e) when (e is DllNotFoundException or EntryPointNotFoundException)
        {
            _isUnavailable = true;
        }

        return false;
    }

    /// <summary>Cuts the window to the visible pixels. The alpha is the last of the four bytes of a pixel.</summary>
    internal void Apply(nint display, nint window, ReadOnlySpan<byte> pixels, int width, int height)
    {
        XRectangle[] rectangles = GetVisibleRectangles(pixels, width, height);
        if (_applied != null && _applied.AsSpan().SequenceEqual(rectangles))
        {
            return;
        }

        try
        {
            if (XShapeQueryExtension(display, out _, out _) == 0)
            {
                _isUnavailable = true;
                return;
            }

            fixed (XRectangle* first = rectangles)
            {
                XShapeCombineRectangles(display, window, ShapeBounding, 0, 0, first, rectangles.Length, ShapeSet, Unsorted);
            }

            _applied = rectangles;
        }
        catch (Exception e) when (e is DllNotFoundException or EntryPointNotFoundException)
        {
            _isUnavailable = true;
        }
    }

    /// <summary>
    /// The pixels with at least half the alpha of the most opaque one: this leaves out a shadow, and keeps content that is
    /// translucent as a whole, such as a popup that fades in.
    /// </summary>
    internal static XRectangle[] GetVisibleRectangles(ReadOnlySpan<byte> pixels, int width, int height)
    {
        if (pixels.Length < checked(width * height * 4))
        {
            throw new ArgumentException("There are fewer pixels than the size says.", nameof(pixels));
        }

        byte highest = 0;
        for (int i = 3; i < width * height * 4; i += 4)
        {
            highest = Math.Max(highest, pixels[i]);
        }

        if (highest == 0)
        {
            return [];
        }

        int threshold = (highest + 1) / 2;
        var rectangles = new List<XRectangle>();
        int previousStart = 0;
        int previousCount = 0;
        for (int y = 0; y < height; y++)
        {
            int start = rectangles.Count;
            for (int x = 0; x < width; x++)
            {
                int from = x;
                while (x < width && pixels[(y * width + x) * 4 + 3] >= threshold)
                {
                    x++;
                }

                if (x > from)
                {
                    rectangles.Add(new XRectangle((short)from, (short)y, (ushort)(x - from), 1));
                }
            }

            // A row like the one above makes its rectangles one higher.
            int count = rectangles.Count - start;
            bool isSame = count == previousCount;
            for (int i = 0; isSame && i < count; i++)
            {
                XRectangle above = rectangles[previousStart + i];
                XRectangle current = rectangles[start + i];
                isSame = above.X == current.X && above.Width == current.Width;
            }

            if (isSame)
            {
                rectangles.RemoveRange(start, count);
                for (int i = previousStart; i < previousStart + count; i++)
                {
                    rectangles[i] = rectangles[i] with { Height = (ushort)(rectangles[i].Height + 1) };
                }
            }
            else
            {
                previousStart = start;
                previousCount = count;
            }
        }

        return rectangles.ToArray();
    }

    [StructLayout(LayoutKind.Sequential)]
    internal readonly record struct XRectangle(short X, short Y, ushort Width, ushort Height);

    [DllImport(X11Library)]
    private static extern int XDefaultScreen(nint display);

    [DllImport(X11Library, CharSet = CharSet.Ansi)]
    private static extern nint XInternAtom(nint display, string name, int onlyIfExists);

    [DllImport(X11Library)]
    private static extern nint XGetSelectionOwner(nint display, nint selection);

    [DllImport(XextLibrary)]
    private static extern int XShapeQueryExtension(nint display, out int eventBase, out int errorBase);

    [DllImport(XextLibrary)]
    private static extern void XShapeCombineRectangles(
        nint display, nint window, int kind, int x, int y, XRectangle* rectangles, int count, int operation, int ordering);

    [DllImport(XextLibrary)]
    private static extern void XShapeCombineMask(nint display, nint window, int kind, int x, int y, nint mask, int operation);
}
