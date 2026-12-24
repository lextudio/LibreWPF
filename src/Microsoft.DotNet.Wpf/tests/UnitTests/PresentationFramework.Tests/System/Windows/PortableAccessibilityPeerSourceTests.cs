// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using System.Windows.Automation;
using System.Windows.Automation.ProGPU;
using System.Windows.Controls;
using ProGPU.Wpf.Interop;

namespace System.Windows;

/// <summary>What the source tells the screen readers of phones and macOS, and the actions they send back.</summary>
[Collection("Sequential")]
public sealed class PortableAccessibilityPeerSourceTests
{
    private sealed class Row
    {
        public string Name { get; init; } = "";
    }

    // No theme here: these are the templates.
    private static ControlTemplate Template<TControl, TPresenter>(string? part = null) =>
        new(typeof(TControl)) { VisualTree = new FrameworkElementFactory(typeof(TPresenter), part) };

    private static ListBox CreateList(Array items) => new()
    {
        Template = Template<ListBox, ItemsPresenter>(),
        ItemContainerStyle = new Style(typeof(ListBoxItem))
        {
            Setters = { new Setter(Control.TemplateProperty, Template<ListBoxItem, ContentPresenter>()) },
        },
        ItemsSource = items,
    };

    private static PortableAccessibilityPeerSource Show(FrameworkElement content, out IReadOnlyList<PortableAccessibilityNode> nodes)
    {
        var root = new Grid { Width = 200, Height = 200, Children = { content } };
        root.Measure(new Size(200, 200));
        root.Arrange(new Rect(0, 0, 200, 200));
        root.UpdateLayout();
        var source = new PortableAccessibilityPeerSource(root);
        nodes = source.CreateNodes();
        return source;
    }

    private static PortableAccessibilityNode Single(IReadOnlyList<PortableAccessibilityNode> nodes, PortableAccessibilityRole role) =>
        Assert.Single(nodes, node => node.Role == role);

    [Fact]
    public void RangeIsPublishedAndSetWithinItsLimits() => OwnDispatcherThread.Run(() =>
    {
        var slider = new Slider { Minimum = 10, Maximum = 200, Value = 50 };
        using PortableAccessibilityPeerSource source = Show(slider, out var nodes);

        PortableAccessibilityNode node = Single(nodes, PortableAccessibilityRole.Slider);
        Assert.Equal(10, node.Minimum);
        Assert.Equal(200, node.Maximum);
        Assert.True(source.TrySetRangeValue(node.Id, 70));
        Assert.Equal(70, slider.Value);
        Assert.True(source.TrySetRangeValue(node.Id, 1000));
        Assert.Equal(200, slider.Value);
        Assert.False(source.TrySetRangeValue(node.Id, double.NaN));
        slider.IsEnabled = false;
        Assert.False(source.TrySetRangeValue(node.Id, 20));
        Assert.Equal(200, slider.Value);
    });

    [Fact]
    public void ScrollGoesOnlyWhereThereIsMore() => OwnDispatcherThread.Run(() =>
    {
        var viewer = new ScrollViewer
        {
            Template = Template<ScrollViewer, ScrollContentPresenter>("PART_ScrollContentPresenter"), Content = new Border { Height = 300 },
        };
        using PortableAccessibilityPeerSource source = Show(viewer, out var nodes);

        PortableAccessibilityNode node = Assert.Single(nodes, node => node.Scroll != PortableAccessibilityScroll.None);
        Assert.Equal(PortableAccessibilityScroll.Down, node.Scroll);
        Assert.False(source.TryScroll(node.Id, PortableAccessibilityScroll.Up));
        Assert.False(source.TryScroll(node.Id, PortableAccessibilityScroll.Right));
        Assert.True(source.TryScroll(node.Id, PortableAccessibilityScroll.Down));
        viewer.UpdateLayout();
        Assert.Equal(100, viewer.VerticalOffset);
        Assert.Equal(PortableAccessibilityScroll.Up, Assert.Single(source.CreateNodes(), x => x.Id == node.Id).Scroll);
    });

    [Fact]
    public void ItemWithoutItsOwnNameHasNone() => OwnDispatcherThread.Run(() =>
    {
        var text = new FrameworkElementFactory(typeof(TextBlock));
        text.SetBinding(TextBlock.TextProperty, new Data.Binding(nameof(Row.Name)));
        ListBox list = CreateList(new[] { new Row { Name = "Alpha" } });
        list.ItemTemplate = new DataTemplate { VisualTree = text };
        using PortableAccessibilityPeerSource source = Show(list, out var nodes);

        Assert.Null(Single(nodes, PortableAccessibilityRole.ListItem).Label);
        Assert.Contains(nodes, node => node.Label == "Alpha");
    });

    [Fact]
    public void ButtonIsNamedByTheTextsInIt() => OwnDispatcherThread.Run(() =>
    {
        var button = new Button
        {
            Template = Template<Button, ContentPresenter>(),
            Content = new StackPanel
            {
                Children =
                {
                    new TextBlock { Text = "" }, new TextBlock { Text = "Delete" },
                    new TextBlock { Text = "Hidden", Visibility = Visibility.Collapsed }, new TextBlock { Text = "3 files" },
                },
            },
        };
        using PortableAccessibilityPeerSource source = Show(button, out var nodes);

        Assert.Equal("Delete, 3 files", Single(nodes, PortableAccessibilityRole.Button).Label);
    });

    [Theory]
    [InlineData(SelectionMode.Single, 1)]
    [InlineData(SelectionMode.Extended, 1)]
    [InlineData(SelectionMode.Multiple, 2)]
    public void PressSelectsAListItemAsAClickDoes(SelectionMode mode, int selected) => OwnDispatcherThread.Run(() =>
    {
        ListBox list = CreateList(new[] { "One", "Two" });
        list.SelectionMode = mode;
        list.SelectedIndex = 0;
        using PortableAccessibilityPeerSource source = Show(list, out var nodes);
        int changes = 0;
        list.SelectionChanged += (_, _) => changes++;

        string two = Assert.Single(nodes, node => node.Role == PortableAccessibilityRole.ListItem && node.Label == "Two").Id;
        Assert.True(source.PerformPress(two));

        Assert.True(list.SelectedItems.Contains("Two"));
        Assert.Equal(selected, list.SelectedItems.Count);
        Assert.Equal(1, changes);
        Assert.True(source.PerformPress(two));
        Assert.Equal(1, list.SelectedItems.Count);
    });

    [Fact]
    public void ChangedTextOfALiveRegionIsAnnounced() => OwnDispatcherThread.Run(() =>
    {
        var live = new TextBlock { Text = "1" };
        AutomationProperties.SetLiveSetting(live, AutomationLiveSetting.Polite);
        var plain = new TextBlock { Text = "a" };
        using PortableAccessibilityPeerSource source = Show(new StackPanel { Children = { live, plain } }, out var nodes);
        var announced = new List<string>();
        source.SetNotificationSink((id, notification) =>
        {
            if (notification == PortableAccessibilityNotification.LiveRegionChanged) announced.Add(id);
        });

        live.Text = "2";
        plain.Text = "b";

        Assert.Equal(Assert.Single(nodes, node => node.Label == "1").Id, Assert.Single(announced));
    });

    [Fact]
    public void TreeIsNotWalkedBeforeSomebodyReadsIt() => OwnDispatcherThread.Run(() =>
    {
        ListBox list = CreateList(new[] { "one", "two" });
        list.Width = list.Height = 100;
        var root = new Grid { Width = 200, Height = 200, Children = { list } };
        root.Measure(new Size(200, 200));
        root.Arrange(new Rect(0, 0, 200, 200));
        root.UpdateLayout();
        using var source = new PortableAccessibilityPeerSource(root);
        int notified = 0;
        source.SetNotificationSink((_, _) => notified++);

        list.SelectedIndex = 0;
        Assert.Equal((0, 0), (source.TrackedElementCount, notified));

        source.CreateNodes();
        list.SelectedIndex = 1;
        Assert.True(source.TrackedElementCount > 0);
        Assert.True(notified > 0);
    });

    [Fact]
    public void ElementsThatLeftTheTreeAreForgottenWithoutANewTree() => OwnDispatcherThread.Run(() =>
    {
        var kept = new Button { Content = "kept", Width = 50, Height = 20 };
        var closed = new Button { Content = "closed", Width = 50, Height = 20 };
        var panel = new StackPanel { Children = { kept, closed } };
        using PortableAccessibilityPeerSource source = Show(panel, out var nodes);
        string closedId = Assert.Single(nodes, node => node.Label == "closed").Id;
        int tracked = source.TrackedElementCount;
        var name = System.ComponentModel.DependencyPropertyDescriptor.FromProperty(AutomationProperties.NameProperty, typeof(Button));

        // A page is closed and nobody asks for the nodes again: the source must not keep the button, nor leave its
        // name subscription in the descriptor's static map, which would keep it alive for good.
        panel.Children.Remove(closed);
        source.ForgetDetachedElements();

        Assert.True(source.TrackedElementCount < tracked);
        Assert.False(source.PerformPress(closedId));
        long revision = source.Revision;
        AutomationProperties.SetName(closed, "renamed");
        Assert.Equal(revision, source.Revision); // no longer listened to
        AutomationProperties.SetName(kept, "still here");
        Assert.NotEqual(revision, source.Revision);
        Assert.NotNull(name);

        // Back in the tree, the next nodes publish and subscribe it again.
        panel.Children.Add(closed);
        panel.UpdateLayout();
        Assert.Contains(source.CreateNodes(), node => node.Label == "renamed");
        Assert.Equal(tracked, source.TrackedElementCount);
    });

    [Fact]
    public void TheContentOfAPopupBelongsToTheRootThatOwnsThePopup() => OwnDispatcherThread.Run(() =>
    {
        // An open drop-down's items are published under their ComboBox, but live in the popup's own visual tree.
        var option = new Button { Content = "option" };
        var popup = new System.Windows.Controls.Primitives.Popup { Child = new Border { Child = option } };
        var removed = new Button { Content = "removed" };
        var panel = new StackPanel { Children = { popup, removed } };
        using PortableAccessibilityPeerSource source = Show(panel, out _);
        panel.Children.Remove(removed);

        Assert.True(source.BelongsToRoot(option));
        Assert.True(source.BelongsToRoot(panel));
        Assert.False(source.BelongsToRoot(removed));
        Assert.False(source.BelongsToRoot(new Button()));
    });
}
