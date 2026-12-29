// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

namespace System.Windows.Controls;

[Collection("Sequential")]
public sealed class TextBoxWrappingTests
{
    // The incremental layout after a typed space must give the lines of a fresh layout. With the native text formatter it could leave stale
    // earlier lines and crash (dotnet/wpf#11481); the portable formatter breaks these lines differently and never did.
    [Fact]
    public void InsertingASpaceInAWrappedWord_LaysOutAsAFreshTextBox() => OwnDispatcherThread.Run(CheckInsertions);

    // Spaces that do not fit hang over the end of the line, as in Microsoft's WPF: neither they nor the line break after them start another line.
    [Fact]
    public void SpacesAtTheEndOfALineDoNotStartAnother() => OwnDispatcherThread.Run(CheckTrailingSpaces);

    private static void CheckTrailingSpaces()
    {
        string spaces = new(' ', 60);
        Assert.Equal(new[] { "oooo" + spaces + "\n", "ooo" + spaces, "o" }, Lines(Create("oooo" + spaces + "\nooo" + spaces + "o")));
    }

    private static void CheckInsertions()
    {
        const string text = " oooooooooooooooooooooooo";
        for (int offset = 0; offset <= text.Length; offset++)
        {
            TextBox edited = Create(text);
            Assert.True(edited.LineCount > 2);
            edited.Select(offset, 0);
            edited.SelectedText = " ";
            Layout(edited);

            TextBox fresh = Create(text.Insert(offset, " "));
            Assert.Equal(Lines(fresh), Lines(edited));
        }
    }

    private static TextBox Create(string text)
    {
        TextBox textBox = new()
        {
            TextWrapping = TextWrapping.Wrap,
            Width = 60,
            FontSize = 12,
            Text = text,
            Template = CreateTemplate(),
        };
        Layout(textBox);
        return textBox;
    }

    private static ControlTemplate CreateTemplate()
    {
        FrameworkElementFactory host = new(typeof(ScrollViewer), "PART_ContentHost");
        return new ControlTemplate(typeof(TextBox)) { VisualTree = host };
    }

    private static void Layout(TextBox textBox)
    {
        textBox.Measure(new Size(60, double.PositiveInfinity));
        textBox.Arrange(new Rect(textBox.DesiredSize));
        textBox.UpdateLayout();
    }

    private static string[] Lines(TextBox textBox)
    {
        var lines = new string[textBox.LineCount];
        for (int i = 0; i < lines.Length; i++)
        {
            lines[i] = textBox.GetLineText(i);
        }

        return lines;
    }
}
