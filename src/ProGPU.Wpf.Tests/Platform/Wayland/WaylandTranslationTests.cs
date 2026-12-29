using System.Windows.Media.ProGPU.Platform;
using System.Windows.Media.ProGPU.Platform.Wayland;
using Silk.NET.Input;
using Xunit;

namespace ProGPU.Wpf.Tests.Platform.Wayland;

/// <summary>The parts of the Wayland backend that need no compositor.</summary>
public sealed class WaylandTranslationTests
{
    [Theory]
    // evdev code, the key's symbol without modifiers, expected key.
    [InlineData(30u, (uint)'a', Key.A)]
    // AZERTY: the key in the place of Q types "a", the one of M a comma, the one of 1 an ampersand.
    [InlineData(16u, (uint)'a', Key.A)]
    [InlineData(50u, (uint)',', Key.Comma)]
    [InlineData(2u, (uint)'&', Key.Number1)]
    // ... and the one of 6 a hyphen, but Windows calls it 6 all the same.
    [InlineData(7u, (uint)'-', Key.Number6)]
    // Dvorak: W types a comma.
    [InlineData(17u, (uint)',', Key.Comma)]
    // Cyrillic letters have no key of their own.
    [InlineData(16u, 0x6cau, Key.Q)]
    // Caps Lock as Escape, Caps Lock as Control, and a virtual keyboard that uses any code.
    [InlineData(58u, 0xff1bu, Key.Escape)]
    [InlineData(58u, 0xffe3u, Key.ControlLeft)]
    [InlineData(1u, 0xffc2u, Key.F5)]
    [InlineData(1u, (uint)'2', Key.Number2)]
    [InlineData(1u, 0xe9u, Key.Unknown)]
    [InlineData(28u, 0x1004e2du, Key.Unknown)]
    [InlineData(100u, 0xfe03u, Key.Unknown)] // AltGr
    // The keypad goes by place; without a layout everything does.
    [InlineData(71u, 0xff95u, Key.Keypad7)]
    [InlineData(1u, 0u, Key.Escape)]
    [InlineData(57u, 0u, Key.Space)]
    [InlineData(183u, 0u, Key.F13)]
    [InlineData(194u, 0u, Key.F24)]
    [InlineData(500u, 0u, Key.Unknown)]
    public void KeysFollowTheLayoutWhereWindowsDoes(uint code, uint symbol, Key expected) =>
        Assert.Equal(expected, XkbKeyboard.Translate(code, symbol));

    [Theory]
    [InlineData(0x110u, MouseButton.Left)]
    [InlineData(0x111u, MouseButton.Right)]
    [InlineData(0x112u, MouseButton.Middle)]
    [InlineData(0x113u, MouseButton.Button4)]
    [InlineData(0x114u, MouseButton.Button5)]
    public void PointerButtonsKeepTheirMeaning(uint code, MouseButton expected) =>
        Assert.Equal(expected, WaylandSeatInput.TranslateButton(code));

    [Theory]
    [InlineData(100, 1.0, 100)]
    [InlineData(101, 1.5, 152)]
    [InlineData(99, 1.25, 124)]
    [InlineData(0, 2.0, 1)]
    public void PixelsRoundHalfAwayFromZero(int logical, double scale, int expected) =>
        Assert.Equal(expected, WaylandWindow.ToPixels(logical, scale));

    [Fact]
    public void AModifierCountsWithoutItsKeyAndEndsWithIt()
    {
        WaylandInputState latched = WaylandInputState.Empty with { Modifiers = WaylandModifiers.Control };
        Assert.True(latched.IsPressed(Key.ControlLeft));
        Assert.False(latched.IsPressed(Key.ControlRight));
        Assert.False(latched.IsPressed(Key.ShiftLeft));

        // Only the side that is held counts, and its release does not wait for the compositor's modifiers.
        WaylandInputState held = latched with { Keys = [Key.ControlRight], ScanCodes = [105] };
        Assert.True(held.IsPressed(Key.ControlRight));
        Assert.False(held.IsPressed(Key.ControlLeft));
        WaylandInputState released = held.Release(Key.ControlRight, 105);
        Assert.False(released.IsPressed(Key.ControlLeft));
        Assert.Empty(released.ScanCodes);
        // An event that is still queued keeps the state it came with.
        Assert.True(held.IsPressed(Key.ControlRight));
    }

    [Theory]
    // position, length, target start, target end, parent length
    // A drop-down below its box, with ten units of room for its shadow.
    [InlineData(92, 200, 60, 100, 300, /* anchor */ 60, 40, true, true, -8, true)]
    // The same one above it.
    [InlineData(-130, 200, 60, 100, 300, 60, 40, false, false, 10, true)]
    // A list that covers its box does not stand beside it; what is outside the parent becomes an offset.
    [InlineData(-30, 200, 60, 100, 300, 0, 1, false, true, -30, false)]
    // A menu at the pointer.
    [InlineData(136, 160, 150, 150, 400, 150, 1, true, true, -15, true)]
    // A target that has scrolled out of the parent: the anchor stays inside.
    [InlineData(350, 200, 320, 360, 300, 299, 1, true, true, 50, true)]
    // No target.
    [InlineData(40, 200, 0, 0, 300, 40, 1, false, true, 0, false)]
    public void APopupKeepsItsPlaceAndNamesItsSide(
        int position, int length, int targetStart, int targetEnd, int parentLength,
        int anchorStart, int anchorLength, bool after, bool growsForward, int offset, bool canFlip)
    {
        WaylandPopupAxis axis = WaylandPopupAxis.Place(position, length, targetStart, targetEnd, parentLength);

        Assert.Equal(new WaylandPopupAxis(anchorStart, anchorLength, after, growsForward, offset, canFlip), axis);
        // Whatever it is anchored to, the compositor puts it where WPF wanted it when there is room.
        int anchor = axis.After ? axis.AnchorStart + axis.AnchorLength : axis.AnchorStart;
        Assert.Equal(position, anchor + axis.Offset - (axis.GrowsForward ? 0 : length));
        Assert.InRange(axis.AnchorStart, 0, parentLength - 1);
        Assert.InRange(axis.AnchorStart + axis.AnchorLength, 1, parentLength);
    }
}
