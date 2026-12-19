// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using ProGPU.Wpf.Interop;

namespace System.Windows.Media;

/// <summary>
/// The change stamps a portable renderer reads instead of the whole visual tree: every change of what it reads
/// from a visual has to stamp that visual and the path from the root to it.
/// </summary>
[Collection("Sequential")]
public class PortableVisualTreeVersionTests
{
    private static long Self(Visual visual) => ((IPortableVisualChangeStampSource)visual).PortableSelfChangeStamp;

    private static long Subtree(Visual visual) => ((IPortableVisualChangeStampSource)visual).PortableSubtreeChangeStamp;

    /// <summary>Starts an epoch, makes the change, and says whether the visual was stamped with that epoch.</summary>
    private static bool Stamps(Visual visual, Action change)
    {
        long epoch = PortableVisualTreeVersion.AdvanceEpoch();
        long version = PortableVisualTreeVersion.Current;
        change();
        return Self(visual) == epoch && Subtree(visual) == epoch && PortableVisualTreeVersion.Current != version;
    }

    [WpfFact]
    public void VisualStateChangesStampTheVisual()
    {
        var visual = new ContainerVisual();

        Stamps(visual, () => visual.Offset = new Vector(3, 4)).Should().BeTrue();
        Stamps(visual, () => visual.Opacity = 0.5).Should().BeTrue();
        Stamps(visual, () => visual.Clip = new RectangleGeometry(new Rect(0, 0, 5, 5))).Should().BeTrue();
        Stamps(visual, () => visual.Transform = new TranslateTransform(1, 2)).Should().BeTrue();
        Stamps(visual, () => visual.OpacityMask = Brushes.Red).Should().BeTrue();
        Stamps(visual, () => visual.CacheMode = new BitmapCache()).Should().BeTrue();
        Stamps(visual, () => visual.XSnappingGuidelines = new DoubleCollection { 1 }).Should().BeTrue();
    }

    [WpfFact]
    public void ChildrenChangesStampTheParent()
    {
        var parent = new ContainerVisual();
        var child = new ContainerVisual();
        var other = new ContainerVisual();

        Stamps(parent, () => parent.Children.Add(child)).Should().BeTrue();
        Stamps(parent, () => parent.Children.Insert(0, other)).Should().BeTrue();
        Stamps(parent, () => parent.Children.Remove(child)).Should().BeTrue();
        Stamps(parent, () => parent.Children.Clear()).Should().BeTrue();
    }

    [WpfFact]
    public void AChangeStampsThePathToTheRootAndNothingElse()
    {
        var root = new ContainerVisual();
        var branch = new ContainerVisual();
        var leaf = new ContainerVisual();
        var sibling = new ContainerVisual();
        root.Children.Add(branch);
        root.Children.Add(sibling);
        branch.Children.Add(leaf);

        long epoch = PortableVisualTreeVersion.AdvanceEpoch();
        leaf.Offset = new Vector(1, 1);

        Self(leaf).Should().Be(epoch);
        Subtree(branch).Should().Be(epoch);
        Subtree(root).Should().Be(epoch);
        Self(branch).Should().BeLessThan(epoch);
        Self(root).Should().BeLessThan(epoch);
        Subtree(sibling).Should().BeLessThan(epoch);
    }

    [WpfFact]
    public void AVisualMovedToAnotherParentIsOnAStampedPathAgain()
    {
        var root = new ContainerVisual();
        var first = new ContainerVisual();
        var second = new ContainerVisual();
        var moved = new ContainerVisual();
        var below = new ContainerVisual();
        root.Children.Add(first);
        root.Children.Add(second);
        first.Children.Add(moved);
        moved.Children.Add(below);

        // All in one epoch: the stamp walk stops at a visual already stamped in it, so the move has to stamp
        // the new parent for the later change below the moved visual to be on a stamped path.
        long epoch = PortableVisualTreeVersion.AdvanceEpoch();
        below.Offset = new Vector(1, 1);
        first.Children.Remove(moved);
        second.Children.Add(moved);
        below.Offset = new Vector(2, 2);

        Subtree(second).Should().Be(epoch);
        Subtree(root).Should().Be(epoch);
        Self(second).Should().Be(epoch);
    }

    [WpfFact]
    public void LayoutStampsTheElement()
    {
        var element = new UIElement();

        Stamps(element, () => element.Measure(new Size(10, 10))).Should().BeTrue();
        Stamps(element, () => element.Arrange(new Rect(0, 0, 10, 10))).Should().BeTrue();
        Stamps(element, element.InvalidateMeasure).Should().BeTrue();
        Stamps(element, element.InvalidateArrange).Should().BeTrue();
        Stamps(element, element.InvalidateVisual).Should().BeTrue();
    }

    [WpfFact]
    public void ElementPropertiesARendererReadsStampTheElement()
    {
        var element = new UIElement();
        element.Measure(new Size(10, 10));
        element.Arrange(new Rect(0, 0, 10, 10));

        Stamps(element, () => element.Visibility = Visibility.Hidden).Should().BeTrue();
        Stamps(element, () => element.Visibility = Visibility.Collapsed).Should().BeTrue();
        Stamps(element, () => element.Visibility = Visibility.Visible).Should().BeTrue();
        Stamps(element, () => element.Opacity = 0.25).Should().BeTrue();
        Stamps(element, () => element.ClipToBounds = true).Should().BeTrue();
        Stamps(element, () => element.Clip = new RectangleGeometry(new Rect(0, 0, 5, 5))).Should().BeTrue();
        Stamps(element, () => element.RenderTransform = new TranslateTransform(1, 2)).Should().BeTrue();
        Stamps(element, () => element.Effect = new Effects.BlurEffect()).Should().BeTrue();
        Stamps(element, () => element.OpacityMask = Brushes.Red).Should().BeTrue();
        Stamps(element, () => element.CacheMode = new BitmapCache()).Should().BeTrue();
        Stamps(element, () => RenderOptions.SetBitmapScalingMode(element, BitmapScalingMode.NearestNeighbor)).Should().BeTrue();
        Stamps(element, () => RenderOptions.SetEdgeMode(element, EdgeMode.Aliased)).Should().BeTrue();
        Stamps(element, () => RenderOptions.SetClearTypeHint(element, ClearTypeHint.Enabled)).Should().BeTrue();
    }

    [WpfFact]
    public void ReadingDoesNotStamp()
    {
        var visual = new ContainerVisual { Offset = new Vector(1, 1) };

        Stamps(visual, () => _ = visual.Offset).Should().BeFalse();
        Stamps(visual, () => _ = VisualTreeHelper.GetChildrenCount(visual)).Should().BeFalse();
    }
}
