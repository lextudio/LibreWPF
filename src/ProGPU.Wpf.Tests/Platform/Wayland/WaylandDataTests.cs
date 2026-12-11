using System;
using System.Windows.Media.ProGPU.Platform;
using System.Windows.Media.ProGPU.Platform.Wayland;
using Xunit;

namespace ProGPU.Wpf.Tests.Platform.Wayland;

/// <summary>What the compositor and other applications send: screens, lists of files, text, and positions in it.</summary>
public sealed class WaylandDataTests
{
    [Fact]
    public void AUriListBecomesLocalFiles()
    {
        WpfDragDropData data = WaylandDataDevice.ParseUriList(
            "# a comment\r\nfile:///tmp/a%20b%C3%A4.txt\r\nfile://host/home/u/%E4%BD%A0.png\r\nhttps://example.org/x\r\n");
        Assert.Equal(["/tmp/a b\u00e4.txt", "/home/u/\u4f60.png"], data.Files);
        Assert.Equal("https://example.org/x", data.Text);

        Assert.False(WaylandDataDevice.ParseUriList("").ContainsFiles);
    }

    [Fact]
    public void TheFirstWantedTypeThatIsOfferedCounts()
    {
        Assert.Equal("UTF8_STRING", WaylandDataDevice.ChooseType(["STRING", "UTF8_STRING"], "text/plain;charset=utf-8", "UTF8_STRING", "STRING"));
        Assert.Null(WaylandDataDevice.ChooseType(["image/png"], "text/plain"));
    }

    [Theory]
    [InlineData("nihao", 5, 5)]
    [InlineData("\u4f60\u597d", 3, 1)]
    [InlineData("a\U0001F600b", 5, 3)]
    [InlineData("ab", 0, 0)]
    [InlineData("ab", 99, 2)]
    [InlineData("ab", -1, -1)]
    public void TheCaretOfComposedTextIsCountedInCharacters(string text, int bytes, int expected) =>
        Assert.Equal(expected, WaylandTextInput.GetCaret(text, bytes));

    [Theory]
    [InlineData(1280, 900, 1, 0, 0, 1280, 900, 1280, 1.0)] // No xdg-output and no scale.
    [InlineData(2560, 1800, 2, 0, 0, 0, 0, 1280, 2.0)] // No xdg-output.
    [InlineData(2560, 1440, 2, 0, 0, 1707, 960, 1707, 1.4997)] // A fraction, which wl_output.scale rounds up.
    [InlineData(2560, 1800, 2, 2560, 0, 2560, 1800, 1280, 2.0)] // GNOME's layout in pixels.
    public void AScreenIsMeasuredLikeTheWindowsOnIt(
        int pixelWidth, int pixelHeight, int factor, int x, int y, int width, int height, int expectedWidth, double expectedScale)
    {
        WpfMonitorInfo info = WaylandConnection.CreateMonitorInfo(
            "S", true, (0, 0), (pixelWidth, pixelHeight), factor, (x, y, width, height));
        Assert.Equal(expectedWidth, info.Width);
        Assert.Equal(expectedScale, info.DpiScale);
        Assert.Equal(x == 0 ? 0 : 1280, info.X);
        Assert.Equal(info.Width, info.WorkAreaWidth);
        Assert.True(info.UsesLogicalCoordinates);
    }
}
