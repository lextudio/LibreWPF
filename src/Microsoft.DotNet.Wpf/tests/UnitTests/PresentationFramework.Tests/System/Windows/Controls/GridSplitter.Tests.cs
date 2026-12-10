// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using System.Windows.Controls.Primitives;

namespace System.Windows.Controls;

[Collection("Sequential")]
public sealed class GridSplitterTests
{
    // The star column gives up or takes the space, so a drag must stop where one of its limits is reached (dotnet/wpf#11900).
    [Theory]
    [InlineData(false, 500, 245)]
    [InlineData(false, -500, 95)]
    [InlineData(true, -500, 245)]
    [InlineData(true, 500, 95)]
    public void Drag_StopsWhereTheStarColumnReachesItsLimit(bool starFirst, double change, double expected) =>
        OwnDispatcherThread.Run(() => CheckDrag(starFirst, change, expected));

    private static void CheckDrag(bool starFirst, double change, double expected)
    {
        ColumnDefinition pixels = new() { Width = new GridLength(150) };
        ColumnDefinition star = new() { Width = new GridLength(1, GridUnitType.Star), MinWidth = 50, MaxWidth = 200 };
        GridSplitter splitter = new() { Width = 5, HorizontalAlignment = HorizontalAlignment.Stretch, ResizeBehavior = GridResizeBehavior.PreviousAndNext };
        Grid grid = new() { Width = 300, Height = 100 };
        grid.ColumnDefinitions.Add(starFirst ? star : pixels);
        grid.ColumnDefinitions.Add(new ColumnDefinition() { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(starFirst ? pixels : star);
        Grid.SetColumn(splitter, 1);
        grid.Children.Add(splitter);
        Layout(grid);

        splitter.RaiseEvent(new DragStartedEventArgs(0, 0));
        splitter.RaiseEvent(new DragDeltaEventArgs(change, 0));
        splitter.RaiseEvent(new DragCompletedEventArgs(change, 0, canceled: false));
        Layout(grid);

        Assert.Equal(expected, pixels.Width.Value, 3);
        Assert.Equal(295 - expected, star.ActualWidth, 3);
    }

    private static void Layout(Grid grid)
    {
        grid.Measure(new Size(300, 100));
        grid.Arrange(new Rect(0, 0, 300, 100));
        grid.UpdateLayout();
    }
}
