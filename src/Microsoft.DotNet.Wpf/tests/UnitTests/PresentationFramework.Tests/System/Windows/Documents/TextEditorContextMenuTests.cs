// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using System.Windows.Controls;

namespace System.Windows.Documents;

public class TextEditorContextMenuTests
{
    [WpfFact]
    public void TheMenuOfATextBoxOpensAtThePoint_AndKeepsTheOffsetOfItsStyle()
    {
        // Fluent moves its context menu by the room the template keeps for the shadow.
        ContextMenu menu = new TextEditorContextMenu.EditorContextMenu
        {
            Style = new Style(typeof(ContextMenu)) { Setters = { new Setter(ContextMenu.HorizontalOffsetProperty, -12.0) } }
        };

        TextEditorContextMenu.SetPosition(menu, 40, 15);

        Assert.Equal(new Rect(40, 15, 0, 0), menu.PlacementRectangle);
        Assert.Equal(-12, menu.HorizontalOffset);
        Assert.Equal(0, menu.VerticalOffset);
    }

    [WpfFact]
    public void AMenuOfTheApplicationStillGetsThePointAsItsOffset()
    {
        ContextMenu menu = new();

        TextEditorContextMenu.SetPosition(menu, 40, 15);

        Assert.Equal(new Point(40, 15), new Point(menu.HorizontalOffset, menu.VerticalOffset));
        Assert.True(menu.PlacementRectangle.IsEmpty);
    }
}
