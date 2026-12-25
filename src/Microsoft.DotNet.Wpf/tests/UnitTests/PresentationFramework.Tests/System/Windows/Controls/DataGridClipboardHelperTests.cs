// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using System.Globalization;
using System.Text;

namespace System.Windows.Controls;

public sealed class DataGridClipboardHelperTests
{
    [Theory]
    [InlineData("<TR><TD>cell</TD></TR>")]
    [InlineData("<TR><TD>\u5355\u5143\u683C \U0001F600</TD></TR>")]
    public void HtmlHeader_OffsetsPointIntoTheContent(string rows)
    {
        StringBuilder content = new(rows);

        DataGridClipboardHelper.GetClipboardContentForHtml(content);

        byte[] bytes = Encoding.UTF8.GetBytes(content.ToString());
        Assert.Equal($"<TABLE>{rows}</TABLE>\r\n", Slice(bytes, "StartFragment", "EndFragment"));
        string html = Slice(bytes, "StartHTML", "EndHTML");
        Assert.StartsWith("<HTML>", html);
        Assert.EndsWith("</HTML>", html);
        Assert.Equal(bytes.Length, Offset(bytes, "EndHTML"));
    }

    private static string Slice(byte[] bytes, string start, string end) =>
        Encoding.UTF8.GetString(bytes[Offset(bytes, start)..Offset(bytes, end)]);

    private static int Offset(byte[] bytes, string name)
    {
        string text = Encoding.UTF8.GetString(bytes);
        int index = text.IndexOf(name + ":", StringComparison.Ordinal) + name.Length + 1;
        return int.Parse(text.AsSpan(index, 8), NumberStyles.None, CultureInfo.InvariantCulture);
    }
}
