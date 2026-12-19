using System;
using System.Collections.Generic;
using System.Windows.Media.ProGPU.Composition.Mil;
using ProGPU.Wpf.Interop;
using Xunit;

namespace ProGPU.Wpf.Tests.Composition.Mil;

/// <summary>
/// Reading only the subtrees stamped as changed: what is found, and what is not read at all.
/// </summary>
public sealed class WpfVisualInvalidationTrackerStampTests
{
    [Fact]
    public void AnUnstampedTreeIsNotRead()
    {
        var (root, _, leaf) = Tree();
        using var tracker = Attached(root);
        int reads = TotalReads(root);

        Assert.False(tracker.DetectVersionChanges(changedSubtreesOnly: true));

        Assert.Equal(reads, TotalReads(root));
        Assert.False(tracker.IsDirty);
        GC.KeepAlive(leaf);
    }

    [Fact]
    public void AStampedChangeIsFoundAndOnlyThePathToItIsRead()
    {
        var (root, branch, leaf) = Tree();
        var sibling = new StampedVisual();
        root.Add(sibling);
        using var tracker = Attached(root);
        int siblingReads = sibling.StateReads;
        int rootReads = root.StateReads;

        leaf.SetOffset(5);

        Assert.True(tracker.DetectVersionChanges(changedSubtreesOnly: true));
        Assert.True(tracker.IsDirty);
        Assert.Contains(leaf, tracker.DirtySourceSet);
        Assert.Equal(1, tracker.DirtySourceCount);
        // The root and the branch are on the path but did not change themselves: their state is not read.
        Assert.Equal(rootReads, root.StateReads);
        Assert.Equal(siblingReads, sibling.StateReads);
        GC.KeepAlive(branch);
    }

    [Fact]
    public void AChangeIsFoundOnceAndTheNextReadSkipsIt()
    {
        var (root, _, leaf) = Tree();
        using var tracker = Attached(root);
        leaf.SetOffset(5);
        Assert.True(tracker.DetectVersionChanges(changedSubtreesOnly: true));
        tracker.ConsumeDirty();
        int reads = TotalReads(root);

        Assert.False(tracker.DetectVersionChanges(changedSubtreesOnly: true));
        Assert.Equal(reads, TotalReads(root));
    }

    [Fact]
    public void AStampWithoutAChangeIsReadButNotReported()
    {
        var (root, _, leaf) = Tree();
        using var tracker = Attached(root);
        int reads = leaf.StateReads;

        leaf.Stamp();

        Assert.False(tracker.DetectVersionChanges(changedSubtreesOnly: true));
        Assert.True(leaf.StateReads > reads);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void AnAddedSubtreeIsReportedAsItsParentOnly(bool changedSubtreesOnly)
    {
        // The parent is what the retained scene has drawn before and can replay; the new visuals are not.
        var (root, branch, _) = Tree();
        using var tracker = Attached(root);
        var added = new StampedVisual();
        var below = new StampedVisual();
        added.Add(below);

        branch.Add(added);

        Assert.True(tracker.DetectVersionChanges(changedSubtreesOnly));
        Assert.Contains(branch, tracker.DirtySourceSet);
        Assert.Equal(1, tracker.DirtySourceCount);
        // They are tracked from the refresh on: a later change of one is reported as its own.
        tracker.ConsumeDirty();
        below.SetOffset(4);
        Assert.True(tracker.DetectVersionChanges(changedSubtreesOnly));
        Assert.Contains(below, tracker.DirtySourceSet);
        Assert.Equal(1, tracker.DirtySourceCount);
    }

    [Fact]
    public void AKnownVisualMovedToAnotherParentIsStillReportedForItsOwnChange()
    {
        var (root, branch, leaf) = Tree();
        var other = new StampedVisual();
        root.Add(other);
        using var tracker = Attached(root);

        branch.Remove(leaf);
        other.Add(leaf);
        leaf.SetOffset(7);

        Assert.True(tracker.DetectVersionChanges(changedSubtreesOnly: true));
        Assert.Contains(branch, tracker.DirtySourceSet);
        Assert.Contains(other, tracker.DirtySourceSet);
        Assert.Contains(leaf, tracker.DirtySourceSet);
    }

    [Fact]
    public void ARemovedChildIsReportedOnItsParent()
    {
        var (root, branch, leaf) = Tree();
        using var tracker = Attached(root);

        branch.Remove(leaf);

        Assert.True(tracker.DetectVersionChanges(changedSubtreesOnly: true));
        Assert.Contains(branch, tracker.DirtySourceSet);
        // After the refresh that follows the change, the removed visual is no longer tracked: a later change
        // of it is not a change of this tree.
        tracker.ConsumeDirty();
        leaf.SetOffset(9);
        Assert.False(tracker.DetectVersionChanges(changedSubtreesOnly: true));
        Assert.False(tracker.DetectVersionChanges(changedSubtreesOnly: false));
    }

    [Fact]
    public void AnUnstampedChangeIsMissedByTheLimitedReadAndFoundByTheWholeRead()
    {
        var (root, _, leaf) = Tree();
        using var tracker = Attached(root);

        leaf.SetOffsetWithoutStamp(5);

        Assert.False(tracker.DetectVersionChanges(changedSubtreesOnly: true));
        Assert.True(tracker.DetectVersionChanges(changedSubtreesOnly: false));
        Assert.Contains(leaf, tracker.DirtySourceSet);
    }

    [Fact]
    public void AChangeMadeBeforeAWholeReadIsNotReportedAgainByTheNextLimitedRead()
    {
        var (root, _, leaf) = Tree();
        using var tracker = Attached(root);
        leaf.SetOffset(5);
        Assert.True(tracker.DetectVersionChanges(changedSubtreesOnly: false));
        tracker.ConsumeDirty();

        Assert.False(tracker.DetectVersionChanges(changedSubtreesOnly: true));
    }

    [Fact]
    public void TwoTrackersOfOneTreeBothFindAChange()
    {
        var (root, _, leaf) = Tree();
        using var first = Attached(root);
        using var second = Attached(root);

        leaf.SetOffset(5);

        Assert.True(first.DetectVersionChanges(changedSubtreesOnly: true));
        Assert.True(second.DetectVersionChanges(changedSubtreesOnly: true));
        Assert.Contains(leaf, second.DirtySourceSet);
    }

    [Fact]
    public void AVisualReachedThroughABrushIsReadFromItsOwnRoot()
    {
        // The visual of a VisualBrush has no parent in the tree that uses the brush: its stamps stop at it.
        var root = new StampedVisual();
        var owner = new StampedVisual();
        root.Add(owner);
        var brushVisual = new StampedVisual();
        var inside = new StampedVisual();
        brushVisual.Add(inside);
        owner.OpacityMask = new VisualBrushLike(brushVisual);
        using var tracker = Attached(root);

        inside.SetOffset(3);

        Assert.True(tracker.DetectVersionChanges(changedSubtreesOnly: true));
        Assert.Contains(inside, tracker.DirtySourceSet);
    }

    [Fact]
    public void AVisualThatGivesItsReferencesAloneIsFollowedThroughThem()
    {
        var root = new ReferenceGivingVisual();
        var brushVisual = new StampedVisual();
        var inside = new StampedVisual();
        brushVisual.Add(inside);
        root.OpacityMask = new VisualBrushLike(brushVisual);
        using var tracker = Attached(root);

        inside.SetOffset(3);

        Assert.True(tracker.DetectVersionChanges(changedSubtreesOnly: true));
        Assert.Contains(inside, tracker.DirtySourceSet);
    }

    [Fact]
    public void TheRefreshAsksSuchAVisualForItsReferencesAndNotForItsState()
    {
        var root = new ReferenceGivingVisual();
        var brushVisual = new StampedVisual();
        root.OpacityMask = new VisualBrushLike(brushVisual);
        using var tracker = Attached(root);
        brushVisual.SetOffset(3);
        Assert.True(tracker.DetectVersionChanges(changedSubtreesOnly: true));
        int stateReads = root.StateReads;
        int referenceReads = root.ReferenceReads;

        tracker.ConsumeDirty();

        Assert.Equal(stateReads, root.StateReads);
        Assert.True(root.ReferenceReads > referenceReads);
    }

    [Fact]
    public void ARootWithoutStampsIsAlwaysReadInFull()
    {
        var root = new UnstampedParent();
        var leaf = new StampedVisual();
        root.Children.Add(leaf);
        using var tracker = Attached(root);

        leaf.SetOffsetWithoutStamp(5);

        // The leaf carries stamps, but nothing above it does: there is no stamped path to it.
        Assert.True(tracker.DetectVersionChanges(changedSubtreesOnly: true));
    }

    [Fact]
    public void TheRefreshAfterAChangeTakesNoSnapshotOfVisualsItKnows()
    {
        var (root, _, leaf) = Tree();
        using var tracker = Attached(root);
        leaf.SetOffset(5);
        Assert.True(tracker.DetectVersionChanges(changedSubtreesOnly: true));
        int reads = TotalReads(root);

        tracker.ConsumeDirty();

        // One read per visual, for the resources its state refers to; a second one for a snapshot only of a
        // visual that has none.
        Assert.Equal(reads + 3, TotalReads(root));
    }

    [Fact]
    public void AChangeBackIsFoundWhenTheTreeWasReadTwiceBeforeTheRefresh()
    {
        // A hit test reads the tree between the read that found a change and the frame that consumes it.
        var (root, _, leaf) = Tree();
        using var tracker = Attached(root);
        leaf.SetOffset(5);
        Assert.True(tracker.DetectVersionChanges(changedSubtreesOnly: true));
        tracker.DetectVersionChanges(changedSubtreesOnly: true);
        tracker.ConsumeDirty();

        leaf.SetOffset(0);

        Assert.True(tracker.DetectVersionChanges(changedSubtreesOnly: true));
        Assert.Contains(leaf, tracker.DirtySourceSet);
    }

    [Fact]
    public void TheRefreshDropsTheStateOfAVisualThatLeftTheTreeAndReadsOneThatEntered()
    {
        var (root, branch, leaf) = Tree();
        using var tracker = Attached(root);
        Assert.Equal(3, tracker.VisualStateSnapshotCount);

        branch.Remove(leaf);
        Assert.True(tracker.DetectVersionChanges(changedSubtreesOnly: true));
        tracker.ConsumeDirty();
        Assert.Equal(2, tracker.VisualStateSnapshotCount);

        var entered = new StampedVisual();
        branch.Add(entered);
        Assert.True(tracker.DetectVersionChanges(changedSubtreesOnly: true));
        tracker.ConsumeDirty();
        Assert.Equal(3, tracker.VisualStateSnapshotCount);
    }

    [Fact]
    public void AReportedVisualThatIsNotInTheTreeDoesNotMakeTheTrackerDirty()
    {
        var (root, branch, leaf) = Tree();
        using var tracker = Attached(root);
        var raised = 0;
        tracker.Invalidated += (_, _) => raised++;
        var drawnBeforeItHasAParent = new StampedVisual();

        tracker.MarkDirty(drawnBeforeItHasAParent);

        Assert.False(tracker.IsDirty);
        Assert.Equal(0, raised);

        // Entering the tree reports the parent, and only the parent.
        branch.Add(drawnBeforeItHasAParent);
        tracker.MarkDirty(drawnBeforeItHasAParent);
        Assert.False(tracker.IsDirty);
        Assert.True(tracker.DetectVersionChanges(changedSubtreesOnly: true));
        Assert.Contains(branch, tracker.DirtySourceSet);
        Assert.Equal(1, tracker.DirtySourceCount);
        Assert.Equal(1, raised);
        GC.KeepAlive(leaf);
    }

    [Fact]
    public void AReportedVisualOfTheTreeAndTheRootMakeTheTrackerDirty()
    {
        var (root, _, leaf) = Tree();
        using var tracker = Attached(root);

        tracker.MarkDirty(leaf);
        Assert.Contains(leaf, tracker.DirtySourceSet);
        tracker.ConsumeDirty();

        tracker.MarkDirty(root);
        Assert.Contains(root, tracker.DirtySourceSet);
        tracker.ConsumeDirty();

        tracker.MarkDirty();
        Assert.True(tracker.IsDirty);
    }

    private static (StampedVisual Root, StampedVisual Branch, StampedVisual Leaf) Tree()
    {
        var root = new StampedVisual();
        var branch = new StampedVisual();
        var leaf = new StampedVisual();
        root.Add(branch);
        branch.Add(leaf);
        return (root, branch, leaf);
    }

    private static WpfVisualInvalidationTracker Attached(object root)
    {
        var tracker = new WpfVisualInvalidationTracker();
        tracker.Attach(root);
        // Attach reports the root; the first read takes the tree as it is.
        tracker.DetectVersionChanges(changedSubtreesOnly: false);
        tracker.ConsumeDirty();
        return tracker;
    }

    private static int TotalReads(StampedVisual visual)
    {
        int reads = visual.StateReads;
        foreach (StampedVisual child in visual.Children)
        {
            reads += TotalReads(child);
        }

        return reads;
    }

    /// <summary>Stamps itself and its ancestors as WPF's Visual does.</summary>
    private sealed class StampedVisual :
        IPortableVisualChangeStampSource, IPortableVisualStateSource, IPortableVisualChildrenSource
    {
        private StampedVisual? _parent;
        private double _offset;
        private long _self;
        private long _subtree;

        public List<StampedVisual> Children { get; } = new();

        public object? OpacityMask { get; set; }

        public int StateReads { get; private set; }

        public long PortableSelfChangeStamp => _self;

        public long PortableSubtreeChangeStamp => _subtree;

        public void Stamp()
        {
            long epoch = PortableVisualTreeVersion.NoteChange();
            _self = epoch;
            for (StampedVisual? visual = this; visual != null && visual._subtree != epoch; visual = visual._parent)
            {
                visual._subtree = epoch;
            }
        }

        public void SetOffset(double offset)
        {
            _offset = offset;
            Stamp();
        }

        public void SetOffsetWithoutStamp(double offset) => _offset = offset;

        public void Add(StampedVisual child)
        {
            Children.Add(child);
            child._parent = this;
            Stamp();
            child.Stamp();
        }

        public void Remove(StampedVisual child)
        {
            Children.Remove(child);
            child._parent = null;
            Stamp();
        }

        public bool TryGetPortableVisualState(out PortableVisualState state)
        {
            StateReads++;
            state = new PortableVisualState
            {
                HasOffset = true,
                Offset = new PortablePoint(_offset, 0),
                HasOpacityMask = OpacityMask != null,
                OpacityMask = OpacityMask
            };
            return true;
        }

        public bool TryGetPortableVisualChildCount(out int count)
        {
            count = Children.Count;
            return true;
        }

        public bool TryGetPortableVisualChild(int index, out object? child)
        {
            child = Children[index];
            return true;
        }
    }

    /// <summary>A visual that, like WPF's Visual, can hand over the references of its state without the state.</summary>
    private sealed class ReferenceGivingVisual :
        IPortableVisualChangeStampSource, IPortableVisualStateSource, IPortableVisualDependencySource
    {
        public object? OpacityMask { get; set; }

        public int StateReads { get; private set; }

        public int ReferenceReads { get; private set; }

        public long PortableSelfChangeStamp => 0;

        public long PortableSubtreeChangeStamp => 0;

        public bool TryGetPortableVisualState(out PortableVisualState state)
        {
            StateReads++;
            state = new PortableVisualState
            {
                HasOffset = true,
                HasOpacityMask = OpacityMask != null,
                OpacityMask = OpacityMask
            };
            return true;
        }

        public void GetPortableVisualDependencies(out PortableVisualDependencies dependencies)
        {
            ReferenceReads++;
            dependencies = new PortableVisualDependencies(null, null, OpacityMask, null, null, null, null);
        }
    }

    private sealed class UnstampedParent : IPortableVisualChildrenSource
    {
        public List<object> Children { get; } = new();

        public bool TryGetPortableVisualChildCount(out int count)
        {
            count = Children.Count;
            return true;
        }

        public bool TryGetPortableVisualChild(int index, out object? child)
        {
            child = Children[index];
            return true;
        }
    }

    private sealed class VisualBrushLike(object visual) : IPortableTileBrushSource
    {
        public bool TryGetPortableTileBrush(out PortableTileBrush brush)
        {
            brush = new PortableTileBrush(
                PortableTileBrushKind.Visual,
                visual,
                opacity: 1.0,
                viewport: new PortableRect(0, 0, 1, 1),
                viewbox: new PortableRect(0, 0, 1, 1),
                viewportUnits: PortableBrushMappingMode.RelativeToBoundingBox,
                viewboxUnits: PortableBrushMappingMode.RelativeToBoundingBox,
                tileMode: PortableTileMode.None,
                stretch: PortableStretch.Fill,
                alignmentX: PortableAlignmentX.Center,
                alignmentY: PortableAlignmentY.Center,
                hasTransform: false,
                PortableMatrix3x2.Identity,
                hasRelativeTransform: false,
                PortableMatrix3x2.Identity);
            return true;
        }
    }
}
