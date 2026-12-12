using System.Linq;
using System.Numerics;
using System.Windows.Media.ProGPU.Platform.Wayland;
using NWayland.Protocols.CursorShapeV1;
using Silk.NET.Maths;
using Xunit;

namespace ProGPU.Wpf.Tests.Platform.Wayland;

/// <summary>The title bar and borders for a compositor that draws none.</summary>
public sealed class WaylandWindowFrameTests
{
    private static readonly Vector2D<int> s_size = new(400, 300);
    private static readonly WaylandFrameStyle s_style = new(
        HasTitle: true, CanResize: true, CanMinimize: true, CanMaximize: true, IsMaximized: false, IsActive: true);

    [Theory]
    [InlineData(100, -18, WaylandFramePart.Title)]
    [InlineData(380, -18, WaylandFramePart.Close)]
    // The corner of the screen closes a maximized window, so the button reaches to the edge.
    [InlineData(399, -18, WaylandFramePart.Close)]
    [InlineData(345, -18, WaylandFramePart.Maximize)]
    [InlineData(311, -18, WaylandFramePart.Minimize)]
    [InlineData(200, -40, WaylandFramePart.North)]
    [InlineData(200, -35, WaylandFramePart.North)]
    [InlineData(5, -40, WaylandFramePart.NorthWest)]
    [InlineData(-5, -30, WaylandFramePart.NorthWest)]
    [InlineData(405, -30, WaylandFramePart.NorthEast)]
    [InlineData(-5, 150, WaylandFramePart.West)]
    [InlineData(405, 150, WaylandFramePart.East)]
    [InlineData(200, 305, WaylandFramePart.South)]
    [InlineData(5, 305, WaylandFramePart.SouthWest)]
    [InlineData(405, 290, WaylandFramePart.SouthEast)]
    internal void ThePointerFindsTheParts(float x, float y, WaylandFramePart expected) =>
        Assert.Equal(expected, WaylandWindowFrame.HitTest(new Vector2(x, y), s_size, s_style));

    [Fact]
    public void AWindowOffersOnlyWhatItAllows()
    {
        WaylandFrameStyle dialog = s_style with { CanResize = false, CanMinimize = false, CanMaximize = false };
        Assert.Equal(WaylandFramePart.None, WaylandWindowFrame.HitTest(new(405, 290), s_size, dialog));
        Assert.Equal(WaylandFramePart.Title, WaylandWindowFrame.HitTest(new(345, -18), s_size, dialog));
        Assert.Equal(WaylandFramePart.Title, WaylandWindowFrame.HitTest(new(200, -35), s_size, dialog));

        WaylandFrameStyle maximized = s_style with { IsMaximized = true };
        Assert.Equal(WaylandFramePart.Title, WaylandWindowFrame.HitTest(new(200, -36), s_size, maximized));

        // A window without a title that can be resized has edges and nothing else.
        WaylandFrameStyle borderless = s_style with { HasTitle = false };
        Assert.Equal(WaylandFramePart.North, WaylandWindowFrame.HitTest(new(200, -5), s_size, borderless));
    }

    [Fact]
    public void TheSurfacesSurroundTheContentWithoutCoveringIt()
    {
        Rectangle<int>[] sides = WaylandWindowFrame.GetSides(s_size, s_style);
        Assert.Equal(new Rectangle<int>(-12, -48, 424, 48), sides[0]);
        Assert.Equal(new Rectangle<int>(-12, 300, 424, 12), sides[3]);

        sides = WaylandWindowFrame.GetSides(s_size, s_style with { IsMaximized = true });
        Assert.Equal(new Rectangle<int>(0, -36, 400, 36), sides[0]);
        Assert.All(sides.Skip(1), side => Assert.True(side.Size.X == 0 || side.Size.Y == 0));
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    public void TheTitleIsSolidAndItsCornersAreRound(int scale)
    {
        Rectangle<int> place = WaylandWindowFrame.GetSides(s_size, s_style)[0];
        var picture = new WaylandPicture(place.Size.X * scale, place.Size.Y * scale);
        WaylandWindowFrame.Paint(picture, place, s_size, s_style, scale);
        Assert.Equal(0xffebebebu, At(200, -18));
        Assert.Equal(0xffebebebu, At(0, -1));
        Assert.NotEqual(0xffu, At(0, -36) >> 24);
        Assert.Equal(0u, At(-12, -48));

        uint At(int x, int y) => picture.Pixels[(y - place.Origin.Y) * scale * picture.Width + (x - place.Origin.X) * scale];
    }

    [Fact]
    public void PolygonsCoverPixelsByTheirArea()
    {
        var picture = new WaylandPicture(4, 3);
        // From 0.5 to 2.25 in the first row, half of its height; a part left of the picture does not count.
        picture.Fill([WaylandPicture.Rectangle(0.5f, 0, 1.75f, 0.5f)], 0xff000000);
        picture.Fill([WaylandPicture.Rectangle(-5, 1, 6, 1)], 0xff000000);
        picture.Fill([WaylandPicture.Rectangle(0, 2, 4, 1), WaylandPicture.Rectangle(1, 2, 2, 1, hole: true)], 0xff000000);
        Assert.Equal([64, 128, 32, 0, 255, 0, 0, 0, 255, 0, 0, 255], picture.Pixels.Select(pixel => (int)(pixel >> 24)));
    }

    [Fact]
    public void SlantedEdgesKeepTheWholeArea()
    {
        var picture = new WaylandPicture(20, 20);
        picture.Fill([[new(1, 2), new(18, 7), new(6, 19)]], 0xff000000);
        // Half of the cross product of two sides.
        Assert.Equal((17 * 17 - 5 * 5) / 2f, picture.Pixels.Sum(pixel => (pixel >> 24) / 255f), 0.5);
    }

    [Theory]
    [InlineData(WpCursorShapeDeviceV1.ShapeEnum.NwseResize, "nwse-resize")]
    [InlineData(WpCursorShapeDeviceV1.ShapeEnum.Text, "text")]
    public void CursorsHaveTheNamesOfTheirShapes(WpCursorShapeDeviceV1.ShapeEnum shape, string expected)
    {
        string[] names = WaylandCursorTheme.GetNames(shape).ToArray();
        Assert.Equal(expected, names[0]);
        Assert.Equal("left_ptr", names[^1]);
    }
}
