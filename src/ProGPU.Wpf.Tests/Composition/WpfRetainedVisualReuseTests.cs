using System;
using System.Collections.Generic;
using System.Numerics;
using System.Windows.Media.ProGPU;
using System.Windows.Media.ProGPU.Composition;
using Xunit;
using Brushes = System.Windows.Media.Brushes;
using WpfRect = System.Windows.Rect;

namespace ProGPU.Wpf.Tests.Composition;

/// <summary>What did not change keeps its retained visual while the branch around it is recorded again.</summary>
public sealed class WpfRetainedVisualReuseTests
{
    private readonly WpfRetainedVisualBranchMap _map = new();
    private readonly ProGpuRetainedDrawingVisual _branch = new();
    private readonly object _list = new();
    private readonly object _root = new();

    public WpfRetainedVisualReuseTests() => _map.Register(_list, _branch);

    [Fact]
    public void AnUnchangedChildIsTakenOnceAndStaysRegistered()
    {
        object row = new(), cell = new();
        ProGpuRetainedDrawingVisual rowVisual = Add(_branch, row), cellVisual = Add(rowVisual, cell);
        var reuse = Detach(_list);

        Assert.Null(rowVisual.Parent);
        Assert.True(reuse.TryTake(row, out var taken));
        Assert.Same(rowVisual, taken);
        _branch.AddChild(taken);
        Assert.False(reuse.TryTake(row, out _));
        reuse.End();

        Assert.Equal(1, reuse.ReusedCount);
        Assert.Same(cellVisual, Assert.Single(rowVisual.Children));
        Assert.True(_map.TryGetVisuals(row, out _));
        Assert.True(_map.TryGetVisuals(cell, out _));
    }

    [Fact]
    public void AChangedVisualAndThoseAroundItAreRecordedAgainAndTheOthersAreTaken()
    {
        object row = new(), changed = new(), other = new();
        ProGpuRetainedDrawingVisual rowVisual = Add(_branch, row), changedVisual = Add(rowVisual, changed), otherVisual = Add(rowVisual, other);
        var reuse = Detach(_list, changed);

        Assert.False(reuse.TryTake(row, out _));
        Assert.False(reuse.TryTake(changed, out _));
        Assert.True(reuse.TryTake(other, out var taken));
        Assert.Same(otherVisual, taken);
        _branch.AddChild(taken);
        reuse.End();

        Assert.Same(changedVisual, Assert.Single(rowVisual.Children));
        Assert.False(_map.TryGetVisuals(row, out _));
        Assert.False(_map.TryGetVisuals(changed, out _));
        Assert.True(_map.TryGetVisuals(other, out _));
    }

    [Fact]
    public void AChangedResourceMakesItsUserChanged()
    {
        object row = new(), brush = new();
        _map.RegisterDependency(brush, Add(_branch, row));
        var reuse = Detach(_list, brush);

        Assert.False(reuse.TryTake(row, out _));
        // The brush is mapped to the visual but is not what the visual was made for.
        Assert.False(reuse.TryTake(brush, out _));
    }

    /// <summary>A popup reports its root for every change, also for the highlight of a menu item.</summary>
    [Fact]
    public void NothingIsTakenWhenTheRootIsReported()
    {
        object row = new();
        ProGpuRetainedDrawingVisual rowVisual = Add(_branch, row);
        _map.Register(_root, new ProGpuRetainedDrawingVisual());
        var reuse = Detach(_root);

        Assert.False(reuse.TryTake(row, out _));
        reuse.End();
        Assert.Null(rowVisual.Parent);
        Assert.False(_map.TryGetVisuals(row, out _));
    }

    [Fact]
    public void WhatIsStillDrawnElsewhereIsNotTaken()
    {
        object row = new();
        Add(new ProGpuRetainedDrawingVisual(), row);
        var reuse = Detach(_list);

        Assert.False(reuse.TryTake(row, out _));
        reuse.End();
        Assert.True(_map.TryGetVisuals(row, out _));
    }

    [Theory]
    [InlineData(0.5f, false, true)]
    [InlineData(1f, true, true)]
    [InlineData(1f, false, false)]
    public void ALayerFittedToThePixelsOfTheScreenIsNotMoved(float opacity, bool pushesOpacity, bool isPlaced)
    {
        using ProGpuWpfCompositionTarget target = ProGpuWpfCompositionTarget.CreateHeadless();
        object row = new(), cell = new();
        ProGpuWpfDrawingFrame frame = target.BeginDrawingFrame(128, 128);
        using (var sink = new ProGpuRetainedCompositionCommandSink(frame, target.Context, viewport3DTextureCache: null))
        {
            var owners = (IWpfRetainedVisualBranchSink)sink;
            owners.PushVisualOwner(row);
            owners.PushVisualOwner(cell);
            ((IWpfRetainedVisualStateSink)sink).ApplyVisualState(new WpfRetainedVisualState(
                Vector2.Zero, Matrix4x4.Identity, opacity, clipBounds: null, size: new Vector2(80)));
            if (pushesOpacity)
            {
                sink.PushOpacity(0.5);
            }

            sink.DrawRectangle(Brushes.Blue, null, new WpfRect(10, 10, 40, 40));
            sink.DrawRectangle(Brushes.Red, null, new WpfRect(30, 30, 40, 40));
            if (pushesOpacity)
            {
                sink.Pop();
            }

            owners.PopVisualOwner();
            owners.PopVisualOwner();
        }

        WpfRetainedVisualBranchMap map = target.RetainedVisualBranchMap;
        Assert.True(map.TryGetVisuals(row, out var visuals));
        var rowVisual = Assert.IsAssignableFrom<ProGpuRetainedDrawingVisual>(Assert.Single(visuals));
        Assert.Equal(isPlaced, rowVisual.HasPlacedLayer);

        var reuse = new WpfRetainedVisualReuse(map);
        reuse.Begin(new HashSet<object>(ReferenceEqualityComparer.Instance), root: null);
        reuse.Detach(Assert.IsAssignableFrom<ProGpuRetainedDrawingVisual>(rowVisual.Parent));
        Assert.Equal(!isPlaced, reuse.TryTake(row, out _));
        reuse.End();
    }

    private ProGpuRetainedDrawingVisual Add(ProGpuRetainedDrawingVisual parent, object source)
    {
        var visual = new ProGpuRetainedDrawingVisual { SourceOwner = source };
        parent.AddChild(visual);
        _map.Register(source, visual);
        return visual;
    }

    private WpfRetainedVisualReuse Detach(params object[] changed)
    {
        var reuse = new WpfRetainedVisualReuse(_map);
        reuse.Begin(new HashSet<object>(changed, ReferenceEqualityComparer.Instance), _root);
        reuse.Detach(_branch);
        return reuse;
    }
}
