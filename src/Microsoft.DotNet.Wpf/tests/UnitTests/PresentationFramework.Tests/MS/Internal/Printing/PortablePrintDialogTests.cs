// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using System.Windows.Controls;

namespace MS.Internal.Printing;

public class PortablePrintDialogTests
{
    [Theory]
    [InlineData("3", 3, 3)]
    [InlineData("3-7", 3, 7)]
    [InlineData(" 3 - 7 ", 3, 7)]
    [InlineData("3–7", 3, 7)]
    [InlineData("2-9", 2, 9)]
    public void TryReadRange_ReadsPagesWithinTheDocument(string text, int from, int to)
    {
        Assert.True(PortablePrintDialog.TryReadRange(text, 2, 9, out PageRange range));
        Assert.Equal(from, range.PageFrom);
        Assert.Equal(to, range.PageTo);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("a")]
    [InlineData("0")]
    [InlineData("-3")]
    [InlineData("7-3")]
    [InlineData("1-5")]
    [InlineData("5-10")]
    [InlineData("3-4-5")]
    public void TryReadRange_RefusesAnythingElse(string? text) =>
        Assert.False(PortablePrintDialog.TryReadRange(text, 2, 9, out _));
}
