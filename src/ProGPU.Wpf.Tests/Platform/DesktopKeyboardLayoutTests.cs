using OpenAvalon.Desktop;
using Silk.NET.Input;
using Xunit;

namespace ProGPU.Wpf.Tests.Platform;

public sealed class DesktopKeyboardLayoutTests
{
    [Theory]
    // German: Y and Z change places, and the key right of P types a letter without a key of its own.
    [InlineData(Key.Y, "z", Key.Z)]
    [InlineData(Key.Z, "y", Key.Y)]
    [InlineData(Key.LeftBracket, "\u00fc", Key.LeftBracket)]
    [InlineData(Key.Slash, "-", Key.Minus)]
    // French: Q and W are where US keyboards have A and Z, M is right of L, and the digits need Shift.
    [InlineData(Key.Q, "a", Key.A)]
    [InlineData(Key.W, "z", Key.Z)]
    [InlineData(Key.Semicolon, "m", Key.M)]
    [InlineData(Key.M, ",", Key.Comma)]
    [InlineData(Key.Number6, "-", Key.Number6)]
    // Cyrillic letters have no key of their own.
    [InlineData(Key.Z, "\u044f", Key.Z)]
    // US, the keypad, and keys that type nothing.
    [InlineData(Key.A, "a", Key.A)]
    [InlineData(Key.Keypad1, "1", Key.Keypad1)]
    [InlineData(Key.Enter, null, Key.Enter)]
    public void KeysFollowTheLayoutWhereWindowsDoes(Key place, string? name, Key expected) =>
        Assert.Equal(expected, DesktopKeyboardLayout.Translate(place, name));
}
