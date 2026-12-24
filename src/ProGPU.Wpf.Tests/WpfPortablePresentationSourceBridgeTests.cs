using System.Windows;
using System.Windows.Media.ProGPU;
using System.Windows.Media.ProGPU.Platform;
using ProGPU.Vector;
using ProGPU.Wpf.Interop;
using Xunit;

namespace ProGPU.Wpf.Tests;

public sealed class WpfPortablePresentationSourceBridgeTests
{
    [Theory]
    [InlineData(ProGpuWpfRendererMode.ManagedPortable, false, true)]
    [InlineData(ProGpuWpfRendererMode.ManagedPortable, true, false)]
    [InlineData(ProGpuWpfRendererMode.NativeMilWgpu, true, true)]
    public void IncrementalScenePagesLeaveHitTestingToWpfOnlyForTheManagedRenderer(
        ProGpuWpfRendererMode rendererMode, bool incrementalScenePages, bool expectOverrides)
    {
        bool? saved = ProGpuWpfIncrementalScenePages.TestOverride;
        try
        {
            ProGpuWpfIncrementalScenePages.TestOverride = incrementalScenePages;
            using var host = new ProGpuWpfWindowHost(new ProGpuWpfWindowOptions { RendererMode = rendererMode });
            var source = new FakePortablePresentationSource();

            Assert.Equal(expectOverrides, ProGpuWpfDiagnostics.UsesGpuHitTesting(host));
            Assert.True(WpfPortablePresentationSourceBridge.TryBind(host, source, out var bridge));
            using (bridge)
            {
                Assert.Equal(expectOverrides, source.HitTestOverride != null);
                Assert.Equal(expectOverrides, source.HitTestAllOverride != null);
            }
        }
        finally
        {
            ProGpuWpfIncrementalScenePages.TestOverride = saved;
        }
    }

    [Fact]
    public void NativeCaretAttachmentNeverTreatsPortableSourceHandleAsAnHwnd()
    {
        using var host = new ProGpuWpfWindowHost();
        var source = new FakePortablePresentationSource { Handle = new IntPtr(0x50575046) };
        Assert.True(WpfPortablePresentationSourceBridge.TryBind(host, source, out var bridge));
        using (bridge)
        {
            Assert.Same(bridge, source.NativeCaretService);
            Assert.False(source.NativeCaretService!.TryUpdate(new object(), new PortableRect(1, 2, 1, 14)));
            // No native window was created just to obtain an accessibility mirror.
            Assert.Equal(ProGPU.Backend.NativeWindowHandle.Empty, host.NativeCaretWindow);
        }
        Assert.Null(source.NativeCaretService);
    }

    [Fact]
    public void NativeCaretRebindPreservesNewRegistrationAndExplicitProviderPriority()
    {
        using var host = new ProGpuWpfWindowHost();
        var source = new FakePortablePresentationSource();
        Assert.True(WpfPortablePresentationSourceBridge.TryBind(host, source, out var first));
        Assert.True(WpfPortablePresentationSourceBridge.TryBind(host, source, out var second));
        first!.Dispose();
        Assert.Same(second, source.NativeCaretService);
        second!.Dispose();
        Assert.Null(source.NativeCaretService);
        var explicitProvider = new CaretService();
        source.NativeCaretService = explicitProvider;
        Assert.True(WpfPortablePresentationSourceBridge.TryBind(host, source, out var third));
        third!.Dispose();
        Assert.Same(explicitProvider, source.NativeCaretService);
    }

    [Fact]
    public void NativeViewProviderFollowsTheBridgeAndKeepsAnExplicitOne()
    {
        using var host = new ProGpuWpfWindowHost();
        var source = new FakePortablePresentationSource();
        Assert.True(WpfPortablePresentationSourceBridge.TryBind(host, source, out var first));
        Assert.Equal(0, source.NativeViewProvider!()); // there is no native window yet
        Assert.True(WpfPortablePresentationSourceBridge.TryBind(host, source, out var second));
        first!.Dispose();
        Assert.Same(second, source.NativeViewProvider!.Target);
        second!.Dispose();
        Assert.Null(source.NativeViewProvider);
        Func<nint> provider = () => 1;
        source.NativeViewProvider = provider;
        Assert.True(WpfPortablePresentationSourceBridge.TryBind(host, source, out var third));
        third!.Dispose();
        Assert.Same(provider, source.NativeViewProvider);
    }

    private sealed class CaretService : IPortableNativeCaretService
    {
        public bool TryUpdate(object owner, in PortableRect clientBounds) => false;
        public void Release(object owner) { }
    }

    [Fact]
    public void TryBindMirrorsBridgeRootVisualIntoHost()
    {
        var scheduler = new TestRenderScheduler();
        using var host = new ProGpuWpfWindowHost
        {
            WpfRenderScheduler = scheduler
        };
        var source = new FakePortablePresentationSource();
        var root = new object();

        var bound = WpfPortablePresentationSourceBridge.TryBind(host, source, out var bridge);

        Assert.True(bound);
        Assert.NotNull(bridge);
        bridge.RootVisual = root;

        Assert.Same(root, source.RootVisual);
        Assert.Same(root, host.WpfRootVisual);
        Assert.Equal(1, scheduler.RequestCount);
    }

    [Fact]
    public void SourceRenderRequestSynchronizesHostRootVisual()
    {
        var scheduler = new TestRenderScheduler();
        using var host = new ProGpuWpfWindowHost
        {
            WpfRenderScheduler = scheduler
        };
        var source = new FakePortablePresentationSource();
        var root = new object();

        var bound = WpfPortablePresentationSourceBridge.TryBind(host, source, out var bridge);
        Assert.True(bound);

        source.RootVisual = root;

        Assert.Same(root, bridge!.RootVisual);
        Assert.Same(root, host.WpfRootVisual);
        Assert.Equal(1, scheduler.RequestCount);
    }

    [Fact]
    public void SourceDeviceScaleRequestSchedulesRenderWhenRootIsUnchanged()
    {
        var scheduler = new TestRenderScheduler();
        using var host = new ProGpuWpfWindowHost
        {
            WpfRenderScheduler = scheduler
        };
        var source = new FakePortablePresentationSource();

        var bound = WpfPortablePresentationSourceBridge.TryBind(host, source, out var bridge);
        Assert.True(bound);

        Assert.True(bridge!.TrySetDeviceScale(2.0, 1.5));

        Assert.Equal(2.0, source.DpiScaleX);
        Assert.Equal(1.5, source.DpiScaleY);
        Assert.Null(host.WpfRootVisual);
        Assert.Equal(1, scheduler.RequestCount);
    }

    [Fact]
    public void SourceClientSizeRequestSchedulesRenderWhenRootIsUnchanged()
    {
        var scheduler = new TestRenderScheduler();
        using var host = new ProGpuWpfWindowHost
        {
            WpfRenderScheduler = scheduler
        };
        var source = new FakePortablePresentationSource();

        var bound = WpfPortablePresentationSourceBridge.TryBind(host, source, out var bridge);
        Assert.True(bound);

        Assert.True(bridge!.TrySetClientSize(420, 840));

        Assert.Equal(420, source.ClientWidth);
        Assert.Equal(840, source.ClientHeight);
        Assert.Null(host.WpfRootVisual);
        Assert.Equal(1, scheduler.RequestCount);
    }

    [Fact]
    public void TryBindExposesPortableSourceHandle()
    {
        using var host = new ProGpuWpfWindowHost();
        var source = new FakePortablePresentationSource
        {
            Handle = new IntPtr(0x50575046)
        };

        var bound = WpfPortablePresentationSourceBridge.TryBind(host, source, out var bridge);

        Assert.True(bound);
        Assert.NotNull(bridge);
        Assert.Equal(source.Handle, bridge.Handle);
    }

    [Fact]
    public void DisposeUnsubscribesFromSourceRenderRequests()
    {
        var scheduler = new TestRenderScheduler();
        using var host = new ProGpuWpfWindowHost
        {
            WpfRenderScheduler = scheduler
        };
        var source = new FakePortablePresentationSource();
        var root = new object();

        var bound = WpfPortablePresentationSourceBridge.TryBind(host, source, out var bridge);
        Assert.True(bound);
        source.RootVisual = root;
        Assert.Same(root, host.WpfRootVisual);

        bridge!.Dispose();
        source.RootVisual = new object();

        Assert.Null(host.WpfRootVisual);
        Assert.Equal(2, scheduler.RequestCount);
        Assert.False(source.IsDisposed);
    }

    [Fact]
    public void SourceCursorRequestForwardsWpfCursorToHost()
    {
        using var host = new ProGpuWpfWindowHost();
        var source = new FakePortablePresentationSource();

        var bound = WpfPortablePresentationSourceBridge.TryBind(host, source, out var bridge);
        Assert.True(bound);
        Assert.NotNull(bridge);

        source.RequestCursor(new FakeCursor("Hand"));

        Assert.Equal(WpfCursor.Hand, host.LastPortableCursor);
    }

    [Fact]
    public void DisposeUnsubscribesFromSourceCursorRequests()
    {
        using var host = new ProGpuWpfWindowHost();
        var source = new FakePortablePresentationSource();

        var bound = WpfPortablePresentationSourceBridge.TryBind(host, source, out var bridge);
        Assert.True(bound);
        source.RequestCursor(new FakeCursor("IBeam"));
        Assert.Equal(WpfCursor.IBeam, host.LastPortableCursor);

        bridge!.Dispose();
        source.RequestCursor(new FakeCursor("Hand"));

        Assert.Equal(WpfCursor.IBeam, host.LastPortableCursor);
    }

    [Fact]
    public void TryBindInstallsGpuHitTestOverrideWhenSourceExposesHook()
    {
        // The GPU hit-test overrides exist only with incremental scene pages off.
        using var sceneMode = new IncrementalScenePagesTestScope(false);
        using var host = new ProGpuWpfWindowHost();
        var source = new FakePortablePresentationSource();

        var bound = WpfPortablePresentationSourceBridge.TryBind(host, source, out var bridge);

        Assert.True(bound);
        Assert.NotNull(bridge);
        Assert.NotNull(source.HitTestOverride);
        Assert.NotNull(source.HitTestAllOverride);
        Assert.NotNull(source.HitTestAllBufferOverride);
        Assert.NotNull(source.HitTestBoundsOverride);
        Assert.NotNull(source.HitTestBoundsBufferOverride);
        Assert.NotNull(source.HitTestEllipseBoundsOverride);
        Assert.NotNull(source.HitTestEllipseBoundsBufferOverride);
        Assert.Null(source.HitTestOverride(12, 24));
        Assert.Null(source.HitTestAllOverride(12, 24));
        Assert.False(source.HitTestAllBufferOverride!(12, 24, new object?[4], out var bufferCount));
        Assert.Equal(0, bufferCount);
        Assert.Null(source.HitTestBoundsOverride(0, 0, 12, 24));
        Assert.False(source.HitTestBoundsBufferOverride!(0, 0, 12, 24, new object?[4], out var boundsBufferCount));
        Assert.Equal(0, boundsBufferCount);
        Assert.Null(source.HitTestEllipseBoundsOverride(0, 0, 12, 24));
        Assert.False(source.HitTestEllipseBoundsBufferOverride!(0, 0, 12, 24, new object?[4], out var ellipseBufferCount));
        Assert.Equal(0, ellipseBufferCount);

        bridge!.Dispose();

        Assert.Null(source.HitTestOverride);
        Assert.Null(source.HitTestAllOverride);
        Assert.Null(source.HitTestAllBufferOverride);
        Assert.Null(source.HitTestBoundsOverride);
        Assert.Null(source.HitTestBoundsBufferOverride);
        Assert.Null(source.HitTestEllipseBoundsOverride);
        Assert.Null(source.HitTestEllipseBoundsBufferOverride);
    }

    [Fact]
    public void GpuHitTestOverridesReturnHandledMissWhenCacheExists()
    {
        // The GPU hit-test overrides exist only with incremental scene pages off.
        using var sceneMode = new IncrementalScenePagesTestScope(false);
        using var host = new ProGpuWpfWindowHost();
        using var target = ProGpuWpfCompositionTarget.CreateHeadless();
        var source = new FakePortablePresentationSource();
        InstallCompositionTarget(host, target);
        InstallEmptyGpuHitTestCache(target);

        var bound = WpfPortablePresentationSourceBridge.TryBind(host, source, out var bridge);

        Assert.True(bound);
        Assert.NotNull(bridge);
        Assert.NotNull(source.HitTestOverride);
        Assert.NotNull(source.HitTestAllOverride);
        Assert.NotNull(source.HitTestAllBufferOverride);
        Assert.NotNull(source.HitTestBoundsOverride);
        Assert.NotNull(source.HitTestBoundsBufferOverride);
        Assert.NotNull(source.HitTestEllipseBoundsOverride);
        Assert.NotNull(source.HitTestEllipseBoundsBufferOverride);
        Assert.Same(source, source.HitTestOverride(12, 24));
        Assert.Empty(source.HitTestAllOverride(12, 24)!);
        Assert.True(source.HitTestAllBufferOverride!(12, 24, new object?[4], out var bufferCount));
        Assert.Equal(0, bufferCount);
        Assert.Empty(source.HitTestBoundsOverride(0, 0, 12, 24)!);
        Assert.True(source.HitTestBoundsBufferOverride!(0, 0, 12, 24, new object?[4], out var boundsBufferCount));
        Assert.Equal(0, boundsBufferCount);
        Assert.Empty(source.HitTestEllipseBoundsOverride(0, 0, 12, 24)!);
        Assert.True(source.HitTestEllipseBoundsBufferOverride!(0, 0, 12, 24, new object?[4], out var ellipseBufferCount));
        Assert.Equal(0, ellipseBufferCount);
    }

    [Fact]
    public void GpuHitTestPointOverrideTreatsTransparentGpuOwnerAsHandledMissWithoutSingleOwnerRetry()
    {
        // The GPU hit-test overrides exist only with incremental scene pages off.
        using var sceneMode = new IncrementalScenePagesTestScope(false);
        using var host = new ProGpuWpfWindowHost();
        using var target = ProGpuWpfCompositionTarget.CreateHeadless();
        var source = new FakePortablePresentationSource();
        var transparentOwner = new FakeVisualOwner(
            PortableVisualOwnerKind.TransparentPointerOverlay);
        int transparentOwnerId = target.GpuHitTestOwnerMap.GetOrCreateId(transparentOwner);
        var index = GpuHitTestIndex.Build(
            [
                GpuHitTestPrimitive.RectangleFill(
                    transparentOwnerId,
                    new System.Numerics.Vector2(0f, 0f),
                    new System.Numerics.Vector2(20f, 20f),
                    System.Numerics.Vector2.Zero,
                    zIndex: 0f)
            ]);
        InstallCompositionTarget(host, target);
        InstallGpuHitTestCache(target, index);

        var bound = WpfPortablePresentationSourceBridge.TryBind(host, source, out var bridge);

        Assert.True(bound);
        Assert.NotNull(bridge);
        Assert.NotNull(source.HitTestOverride);
        Assert.Same(source, source.HitTestOverride(10, 10));
        Assert.Empty(source.HitTestAllOverride!(10, 10)!);
        Assert.True(source.HitTestAllBufferOverride!(10, 10, new object?[4], out var bufferCount));
        Assert.Equal(0, bufferCount);
    }

    [Fact]
    public void GpuHitTestPointOverridePreservesTopmostSiblingOrderOverVisualDepth()
    {
        // The GPU hit-test overrides exist only with incremental scene pages off.
        using var sceneMode = new IncrementalScenePagesTestScope(false);
        using var host = new ProGpuWpfWindowHost();
        using var target = ProGpuWpfCompositionTarget.CreateHeadless();
        var source = new FakePortablePresentationSource();
        var window = new FakeVisualOwner(PortableVisualOwnerKind.Window);
        var comboBox = new FakeVisualOwner(PortableVisualOwnerKind.Content, window);
        var layout = new FakeVisualOwner(PortableVisualOwnerKind.PointerInfrastructure, comboBox);
        var toggleButton = new FakeVisualOwner(PortableVisualOwnerKind.Content, layout);
        var editableTextBox = new FakeVisualOwner(PortableVisualOwnerKind.Content, layout);
        var textView = new FakeVisualOwner(PortableVisualOwnerKind.Content, editableTextBox);
        int toggleButtonId = target.GpuHitTestOwnerMap.GetOrCreateId(toggleButton);
        int textViewId = target.GpuHitTestOwnerMap.GetOrCreateId(textView);
        var index = GpuHitTestIndex.Build(
            [
                GpuHitTestPrimitive.RectangleFill(
                    toggleButtonId,
                    new System.Numerics.Vector2(0f, 0f),
                    new System.Numerics.Vector2(20f, 20f),
                    System.Numerics.Vector2.Zero,
                    zIndex: 2f),
                GpuHitTestPrimitive.RectangleFill(
                    textViewId,
                    new System.Numerics.Vector2(0f, 0f),
                    new System.Numerics.Vector2(20f, 20f),
                    System.Numerics.Vector2.Zero,
                    zIndex: 1f)
            ]);
        InstallCompositionTarget(host, target);
        InstallGpuHitTestCache(target, index);

        Assert.True(WpfPortablePresentationSourceBridge.TryBind(host, source, out var bridge));
        Assert.NotNull(bridge);

        Assert.Same(toggleButton, source.HitTestOverride!(10, 10));
        Assert.Equal([toggleButton, textView], source.HitTestAllOverride!(10, 10));
    }

    // An element hit only through its HitTestCore region (an editor's icon bar that draws nothing
    // on an empty line and overrides HitTestCore to accept the whole margin) is the pointer target
    // when its HitTestCore accepts the point, and lets the point through to what is behind it when
    // its HitTestCore rejects it - WPF's own rule. Before the region existed, the click went to the
    // Grid behind the icon bar, so OpenDevelop could not add a breakpoint on an empty line.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void GpuHitTestPointOverrideAsksTheOwnersHitTestCore(bool hitTestCoreAccepts)
    {
        // The GPU hit-test overrides exist only with incremental scene pages off.
        using var sceneMode = new IncrementalScenePagesTestScope(false);
        using var host = new ProGpuWpfWindowHost();
        using var target = ProGpuWpfCompositionTarget.CreateHeadless();
        var source = new FakePortablePresentationSource();
        var window = new FakeVisualOwner(PortableVisualOwnerKind.Window);
        var grid = new FakeVisualOwner(PortableVisualOwnerKind.Content, window);
        var iconBar = new FakeHitTestCoreOwner(grid, hitTestCoreAccepts);
        int gridId = target.GpuHitTestOwnerMap.GetOrCreateId(grid);
        int iconBarId = target.GpuHitTestOwnerMap.GetOrCreateId(iconBar);
        var index = GpuHitTestIndex.Build(
            [
                GpuHitTestPrimitive.RectangleFill(
                    iconBarId,
                    new System.Numerics.Vector2(0f, 0f),
                    new System.Numerics.Vector2(20f, 20f),
                    System.Numerics.Vector2.Zero,
                    zIndex: 2f),
                GpuHitTestPrimitive.RectangleFill(
                    gridId,
                    new System.Numerics.Vector2(0f, 0f),
                    new System.Numerics.Vector2(20f, 20f),
                    System.Numerics.Vector2.Zero,
                    zIndex: 1f)
            ]);
        InstallCompositionTarget(host, target);
        InstallGpuHitTestCache(target, index);
        source.RootVisual = window;

        Assert.True(WpfPortablePresentationSourceBridge.TryBind(host, source, out var bridge));
        Assert.NotNull(bridge);

        Assert.Same(hitTestCoreAccepts ? iconBar : grid, source.HitTestOverride!(10, 12));
        Assert.Same(window, iconBar.LastRoot);
        Assert.Equal((10d, 12d), iconBar.LastPoint);
        // The all-owners query (InputHitTest / VisualTreeHelper) follows the same rule.
        object?[] expectedAll = hitTestCoreAccepts ? new object?[] { iconBar, grid } : new object?[] { grid };
        Assert.Equal(expectedAll, source.HitTestAllOverride!(10, 12));
    }

    [Fact]
    public void HitTestCoreRejectionsKeepOrderAndIgnoreOwnersWithoutAnOverride()
    {
        var root = new object();
        var plain = new FakeVisualOwner(PortableVisualOwnerKind.Content);
        var accepting = new FakeHitTestCoreOwner(plain, accepts: true);
        var rejecting = new FakeHitTestCoreOwner(plain, accepts: false);
        var noOverride = new FakeHitTestCoreOwner(plain, accepts: false, hasRegion: false);
        object?[] owners = [rejecting, accepting, noOverride, plain];

        int count = WpfPortablePresentationSourceBridge.RemoveHitTestCoreRejections(owners, root, 1, 2);

        // Only an owner that has a HitTestCore region AND rejects is dropped; the rest keep their
        // descending Z order and the freed tail is cleared.
        Assert.Equal(3, count);
        Assert.Equal([accepting, noOverride, plain, null], owners);
        Assert.Null(noOverride.LastRoot);
        // Without a root nothing can be mapped, so the GPU result is kept as it is.
        object?[] unrooted = [rejecting];
        Assert.Equal(1, WpfPortablePresentationSourceBridge.RemoveHitTestCoreRejections(unrooted, null, 1, 2));
    }

    // An IPortablePointHitRegionSource region (TextBlock, ScrollViewer) is authoritative: the filter
    // neither asks its HitTestCore nor drops it, even when that HitTestCore would reject the point.
    [Fact]
    public void GpuHitTestPointOverrideKeepsAnAuthoritativePointRegionOwner()
    {
        // The GPU hit-test overrides exist only with incremental scene pages off.
        using var sceneMode = new IncrementalScenePagesTestScope(false);
        using var host = new ProGpuWpfWindowHost();
        using var target = ProGpuWpfCompositionTarget.CreateHeadless();
        var source = new FakePortablePresentationSource();
        var window = new FakeVisualOwner(PortableVisualOwnerKind.Window);
        var grid = new FakeVisualOwner(PortableVisualOwnerKind.Content, window);
        var textBlock = new FakePointRegionHitTestCoreOwner(grid);
        int gridId = target.GpuHitTestOwnerMap.GetOrCreateId(grid);
        int textBlockId = target.GpuHitTestOwnerMap.GetOrCreateId(textBlock);
        var index = GpuHitTestIndex.Build(
            [
                GpuHitTestPrimitive.RectangleFill(
                    textBlockId,
                    new System.Numerics.Vector2(0f, 0f),
                    new System.Numerics.Vector2(20f, 20f),
                    System.Numerics.Vector2.Zero,
                    zIndex: 2f),
                GpuHitTestPrimitive.RectangleFill(
                    gridId,
                    new System.Numerics.Vector2(0f, 0f),
                    new System.Numerics.Vector2(20f, 20f),
                    System.Numerics.Vector2.Zero,
                    zIndex: 1f)
            ]);
        InstallCompositionTarget(host, target);
        InstallGpuHitTestCache(target, index);
        source.RootVisual = window;

        Assert.True(WpfPortablePresentationSourceBridge.TryBind(host, source, out var bridge));
        Assert.NotNull(bridge);

        Assert.Same(textBlock, source.HitTestOverride!(10, 12));
        Assert.Equal(new object?[] { textBlock, grid }, source.HitTestAllOverride!(10, 12));
        Assert.Null(textBlock.LastRoot); // its HitTestCore was never consulted
    }

    [Fact]
    public void GpuHitTestPointOverridePrefersDescendantOverEarlierAncestorHits()
    {
        // The GPU hit-test overrides exist only with incremental scene pages off.
        using var sceneMode = new IncrementalScenePagesTestScope(false);
        using var host = new ProGpuWpfWindowHost();
        using var target = ProGpuWpfCompositionTarget.CreateHeadless();
        var source = new FakePortablePresentationSource();
        var window = new FakeVisualOwner(PortableVisualOwnerKind.Window);
        var dockManager = new FakeVisualOwner(PortableVisualOwnerKind.Content, window);
        var autoHideArea = new FakeVisualOwner(PortableVisualOwnerKind.PointerInfrastructure, dockManager);
        var filterTextBox = new FakeVisualOwner(PortableVisualOwnerKind.Content, dockManager);
        var textView = new FakeVisualOwner(PortableVisualOwnerKind.Content, filterTextBox);
        int dockManagerId = target.GpuHitTestOwnerMap.GetOrCreateId(dockManager);
        int autoHideAreaId = target.GpuHitTestOwnerMap.GetOrCreateId(autoHideArea);
        int textViewId = target.GpuHitTestOwnerMap.GetOrCreateId(textView);
        var index = GpuHitTestIndex.Build(
            [
                GpuHitTestPrimitive.RectangleFill(
                    dockManagerId,
                    new System.Numerics.Vector2(0f, 0f),
                    new System.Numerics.Vector2(20f, 20f),
                    System.Numerics.Vector2.Zero,
                    zIndex: 3f),
                GpuHitTestPrimitive.RectangleFill(
                    autoHideAreaId,
                    new System.Numerics.Vector2(0f, 0f),
                    new System.Numerics.Vector2(20f, 20f),
                    System.Numerics.Vector2.Zero,
                    zIndex: 2f),
                GpuHitTestPrimitive.RectangleFill(
                    textViewId,
                    new System.Numerics.Vector2(0f, 0f),
                    new System.Numerics.Vector2(20f, 20f),
                    System.Numerics.Vector2.Zero,
                    zIndex: 1f)
            ]);
        InstallCompositionTarget(host, target);
        InstallGpuHitTestCache(target, index);

        Assert.True(WpfPortablePresentationSourceBridge.TryBind(host, source, out var bridge));
        Assert.NotNull(bridge);

        Assert.Same(textView, source.HitTestOverride!(10, 10));
        Assert.Equal(
            [dockManager, autoHideArea, textView],
            source.HitTestAllOverride!(10, 10));
    }

    [Fact]
    public void GpuHitTestPointOverrideSkipsInputDisabledOverlayBeforeTopmostEnabledSibling()
    {
        // The GPU hit-test overrides exist only with incremental scene pages off.
        using var sceneMode = new IncrementalScenePagesTestScope(false);
        using var host = new ProGpuWpfWindowHost();
        using var target = ProGpuWpfCompositionTarget.CreateHeadless();
        var source = new FakePortablePresentationSource();
        var window = new FakeVisualOwner(PortableVisualOwnerKind.Window);
        var comboBox = new FakeVisualOwner(PortableVisualOwnerKind.Content, window);
        var layout = new FakeVisualOwner(PortableVisualOwnerKind.PointerInfrastructure, comboBox);
        var disabledChevron = new FakeVisualOwner(
            PortableVisualOwnerKind.Content,
            layout,
            isInputEnabled: false);
        var toggleButton = new FakeVisualOwner(PortableVisualOwnerKind.Content, layout);
        var editableTextBox = new FakeVisualOwner(PortableVisualOwnerKind.Content, layout);
        var textView = new FakeVisualOwner(PortableVisualOwnerKind.Content, editableTextBox);
        int disabledChevronId = target.GpuHitTestOwnerMap.GetOrCreateId(disabledChevron);
        int toggleButtonId = target.GpuHitTestOwnerMap.GetOrCreateId(toggleButton);
        int textViewId = target.GpuHitTestOwnerMap.GetOrCreateId(textView);
        var index = GpuHitTestIndex.Build(
            [
                GpuHitTestPrimitive.RectangleFill(
                    disabledChevronId,
                    new System.Numerics.Vector2(0f, 0f),
                    new System.Numerics.Vector2(20f, 20f),
                    System.Numerics.Vector2.Zero,
                    zIndex: 3f),
                GpuHitTestPrimitive.RectangleFill(
                    toggleButtonId,
                    new System.Numerics.Vector2(0f, 0f),
                    new System.Numerics.Vector2(20f, 20f),
                    System.Numerics.Vector2.Zero,
                    zIndex: 2f),
                GpuHitTestPrimitive.RectangleFill(
                    textViewId,
                    new System.Numerics.Vector2(0f, 0f),
                    new System.Numerics.Vector2(20f, 20f),
                    System.Numerics.Vector2.Zero,
                    zIndex: 1f)
            ]);
        InstallCompositionTarget(host, target);
        InstallGpuHitTestCache(target, index);

        Assert.True(WpfPortablePresentationSourceBridge.TryBind(host, source, out var bridge));
        Assert.NotNull(bridge);

        Assert.Same(toggleButton, source.HitTestOverride!(10, 10));
        Assert.Equal(
            [disabledChevron, toggleButton, textView],
            source.HitTestAllOverride!(10, 10));
    }

    [Fact]
    public void PopupScopeFilterKeepsOnlyVisualOwnersFromItsPresentationSourceRoot()
    {
        var root = new FakeVisualOwner(PortableVisualOwnerKind.PointerInfrastructure);
        var child = new FakeVisualOwner(PortableVisualOwnerKind.Content, root);
        var grandchild = new FakeVisualOwner(PortableVisualOwnerKind.Content, child);
        var unrelatedRoot = new FakeVisualOwner(PortableVisualOwnerKind.PointerInfrastructure);
        var unrelatedChild = new FakeVisualOwner(PortableVisualOwnerKind.Content, unrelatedRoot);
        object?[] candidates =
        [
            unrelatedChild,
            child,
            new PortableGeometryHitTestCandidate(grandchild, intersectionDetail: 2),
            null
        ];

        int count = WpfPortablePresentationSourceBridge.FilterVisualOwnerSubtree(candidates, root);

        Assert.Equal(2, count);
        Assert.Same(child, candidates[0]);
        var geometryCandidate = Assert.IsType<PortableGeometryHitTestCandidate>(candidates[1]);
        Assert.Same(grandchild, geometryCandidate.VisualHit);
        Assert.Null(candidates[2]);
        Assert.Null(candidates[3]);
    }

    [Fact]
    public void CapturedGpuHitTestCallbacksFailClosedAfterHostDisposal()
    {
        // The GPU hit-test overrides exist only with incremental scene pages off.
        using var sceneMode = new IncrementalScenePagesTestScope(false);
        var host = new ProGpuWpfWindowHost();
        var source = new FakePortablePresentationSource();
        var bound = WpfPortablePresentationSourceBridge.TryBind(host, source, out var bridge);
        Assert.True(bound);
        Assert.NotNull(bridge);

        Func<double, double, object?> hitTest = source.HitTestOverride!;
        Func<double, double, object?[]?> hitTestAll = source.HitTestAllOverride!;
        PortableHitTestAllBufferOverride hitTestAllBuffer = source.HitTestAllBufferOverride!;
        Func<double, double, double, double, object?[]?> hitTestBounds = source.HitTestBoundsOverride!;
        PortableGeometryHitTestBufferOverride hitTestBoundsBuffer = source.HitTestBoundsBufferOverride!;
        Func<double, double, double, double, object?[]?> hitTestEllipse = source.HitTestEllipseBoundsOverride!;
        PortableGeometryHitTestBufferOverride hitTestEllipseBuffer = source.HitTestEllipseBoundsBufferOverride!;

        host.Dispose();

        Assert.Null(hitTest(12, 24));
        Assert.Null(hitTestAll(12, 24));
        Assert.False(hitTestAllBuffer(12, 24, new object?[4], out var allBufferCount));
        Assert.Equal(0, allBufferCount);
        Assert.Null(hitTestBounds(0, 0, 12, 24));
        Assert.False(hitTestBoundsBuffer(0, 0, 12, 24, new object?[4], out var boundsBufferCount));
        Assert.Equal(0, boundsBufferCount);
        Assert.Null(hitTestEllipse(0, 0, 12, 24));
        Assert.False(hitTestEllipseBuffer(0, 0, 12, 24, new object?[4], out var ellipseBufferCount));
        Assert.Equal(0, ellipseBufferCount);
    }

    [Fact]
    public void TryBindReturnsFalseWhenSourceShapeIsMissing()
    {
        using var host = new ProGpuWpfWindowHost();

        var bound = WpfPortablePresentationSourceBridge.TryBind(host, new object(), out var bridge);

        Assert.False(bound);
        Assert.Null(bridge);
    }

    [Fact]
    public void TryBindUsesTypedPortableSourceContractWithoutReflectiveShape()
    {
        // The GPU hit-test overrides exist only with incremental scene pages off.
        using var sceneMode = new IncrementalScenePagesTestScope(false);
        var scheduler = new TestRenderScheduler();
        using var host = new ProGpuWpfWindowHost
        {
            WpfRenderScheduler = scheduler
        };
        var source = new FakeTypedPortablePresentationSource();
        var root = new object();

        var bound = WpfPortablePresentationSourceBridge.TryBind(host, source, out var bridge);

        Assert.True(bound);
        Assert.NotNull(bridge);
        Assert.Same(source.CompositionTargetValue, bridge!.CompositionTarget);
        Assert.Equal(source.HandleValue, bridge.Handle);
        Assert.NotNull(source.HitTestOverrideValue);
        Assert.NotNull(source.HitTestAllOverrideValue);
        Assert.NotNull(source.HitTestAllBufferOverrideValue);
        Assert.NotNull(source.HitTestBoundsOverrideValue);
        Assert.NotNull(source.HitTestBoundsBufferOverrideValue);
        Assert.NotNull(source.HitTestEllipseBoundsOverrideValue);
        Assert.NotNull(source.HitTestEllipseBoundsBufferOverrideValue);
        Assert.Null(source.HitTestOverrideValue!(12, 24));
        Assert.Null(source.HitTestAllOverrideValue!(12, 24));
        Assert.False(source.HitTestAllBufferOverrideValue!(12, 24, new object?[4], out var bufferCount));
        Assert.Equal(0, bufferCount);
        Assert.Null(source.HitTestBoundsOverrideValue!(0, 0, 12, 24));
        Assert.False(source.HitTestBoundsBufferOverrideValue!(0, 0, 12, 24, new object?[4], out var boundsBufferCount));
        Assert.Equal(0, boundsBufferCount);
        Assert.Null(source.HitTestEllipseBoundsOverrideValue!(0, 0, 12, 24));
        Assert.False(source.HitTestEllipseBoundsBufferOverrideValue!(0, 0, 12, 24, new object?[4], out var ellipseBufferCount));
        Assert.Equal(0, ellipseBufferCount);

        bridge.RootVisual = root;
        Assert.Same(root, source.RootVisualValue);
        Assert.Same(root, host.WpfRootVisual);
        Assert.True(bridge.TrySetDeviceScale(2.0, 1.5));
        Assert.True(bridge.TrySetClientSize(420, 840));
        Assert.Equal((2.0, 1.5), source.DeviceScale);
        Assert.Equal((420d, 840d), source.ClientSize);

        source.RequestCursor(new FakeCursor("Wait"));
        Assert.Equal(WpfCursor.Wait, host.LastPortableCursor);

        bridge.Dispose();

        Assert.Null(source.HitTestOverrideValue);
        Assert.Null(source.HitTestAllOverrideValue);
        Assert.Null(source.HitTestAllBufferOverrideValue);
        Assert.Null(source.HitTestBoundsOverrideValue);
        Assert.Null(source.HitTestBoundsBufferOverrideValue);
        Assert.Null(source.HitTestEllipseBoundsOverrideValue);
        Assert.Null(source.HitTestEllipseBoundsBufferOverrideValue);
        Assert.False(source.IsDisposed);
    }

    private static void InstallCompositionTarget(ProGpuWpfWindowHost host, ProGpuWpfCompositionTarget target)
    {
        typeof(ProGpuWpfWindowHost)
            .GetField("_target", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!
            .SetValue(host, target);
    }

    private static void InstallEmptyGpuHitTestCache(ProGpuWpfCompositionTarget target)
    {
        var index = GpuHitTestIndex.Build(Array.Empty<GpuHitTestPrimitive>());
        InstallGpuHitTestCache(target, index);
    }

    private static void InstallGpuHitTestCache(ProGpuWpfCompositionTarget target, GpuHitTestIndex index)
    {
        typeof(global::ProGPU.Scene.Compositor)
            .GetMethod("SetLastHitTestIndex", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!
            .Invoke(target.Compositor, new object[] { index });
    }

    private sealed class FakePortablePresentationSource : IPortablePresentationSourceHost, IPortableNativeCaretHost, IPortableNativeViewHost
    {
        public Func<nint>? NativeViewProvider { get; set; }
        public bool TryGetClientSize(out double width, out double height)
        {
            width = height = 0;
            return false;
        }
        public IPortableNativeCaretService? NativeCaretService { get; set; }
        private object? _rootVisual;

        public event EventHandler? RenderRequested;

        public event EventHandler? CursorRequested;

        public object CompositionTarget { get; } = new();

        public IntPtr Handle { get; init; }

        public object? RequestedCursor { get; private set; }

        public string? RequestedCursorName => RequestedCursor?.ToString();

        public Func<double, double, object?>? HitTestOverride { get; set; }

        public Func<double, double, object?[]?>? HitTestAllOverride { get; set; }

        public PortableHitTestAllBufferOverride? HitTestAllBufferOverride { get; set; }

        public Func<double, double, double, double, object?[]?>? HitTestBoundsOverride { get; set; }

        public PortableGeometryHitTestBufferOverride? HitTestBoundsBufferOverride { get; set; }

        public Func<double, double, double, double, object?[]?>? HitTestEllipseBoundsOverride { get; set; }

        public PortableGeometryHitTestBufferOverride? HitTestEllipseBoundsBufferOverride { get; set; }

        public object? RootVisual
        {
            get => _rootVisual;
            set
            {
                _rootVisual = value;
                RenderRequested?.Invoke(this, EventArgs.Empty);
            }
        }

        public double DpiScaleX { get; private set; } = 1.0;

        public double DpiScaleY { get; private set; } = 1.0;

        public double ClientWidth { get; private set; }

        public double ClientHeight { get; private set; }

        public bool IsDisposed { get; private set; }

        public void SetDeviceScale(double dpiScaleX, double dpiScaleY)
        {
            DpiScaleX = dpiScaleX;
            DpiScaleY = dpiScaleY;
            RenderRequested?.Invoke(this, EventArgs.Empty);
        }

        public void SetClientSize(double width, double height)
        {
            ClientWidth = width;
            ClientHeight = height;
            RenderRequested?.Invoke(this, EventArgs.Empty);
        }

        public bool TryUpdateRootVisualClientSize(out double width, out double height)
        {
            width = ClientWidth;
            height = ClientHeight;
            return false;
        }

        public bool DispatchHwndSourceHook(int message, IntPtr wParam, IntPtr lParam, out IntPtr result, out bool handled)
        {
            result = IntPtr.Zero;
            handled = false;
            return false;
        }

        internal void RequestCursor(object cursor)
        {
            RequestedCursor = cursor;
            CursorRequested?.Invoke(this, EventArgs.Empty);
        }

        public void Dispose()
        {
            IsDisposed = true;
        }
    }

    private sealed class FakeVisualOwner(
        PortableVisualOwnerKind ownerKind,
        object? parent = null,
        bool isInputEnabled = true) : IPortableVisualOwnerHost
    {
        public object PortableVisualParent { get; } = parent ?? null!;

        public bool IsPortableInputEnabled { get; } = isInputEnabled;

        // As a UIElement: a disabled element is still hit and keeps the input from what is behind it.
        public bool IsPortableHitTestVisible => true;

        public PortableVisualOwnerKind PortableVisualOwnerKind { get; } = ownerKind;
    }

    private class FakeHitTestCoreOwner(object parent, bool accepts, bool hasRegion = true)
        : IPortableVisualOwnerHost, IPortableHitTestCoreSource
    {
        public object PortableVisualParent { get; } = parent;

        public bool IsPortableInputEnabled => true;

        public PortableVisualOwnerKind PortableVisualOwnerKind => PortableVisualOwnerKind.Content;

        public object? LastRoot { get; private set; }

        public (double X, double Y) LastPoint { get; private set; }

        public bool TryGetPortableHitTestCoreRegion(out PortableRect rectangle)
        {
            rectangle = hasRegion ? new PortableRect(0, 0, 20, 20) : default;
            return hasRegion;
        }

        public bool PortableHitTestCoreAccepts(object rootVisual, double rootX, double rootY)
        {
            // Like UIElement: without a HitTestCore override there is nothing to ask.
            if (!hasRegion)
                return true;
            LastRoot = rootVisual;
            LastPoint = (rootX, rootY);
            return accepts;
        }
    }

    // TextBlock/ScrollViewer shape: an authoritative point region AND a HitTestCore override.
    private sealed class FakePointRegionHitTestCoreOwner(object parent)
        : FakeHitTestCoreOwner(parent, accepts: false), IPortablePointHitRegionSource
    {
        public bool TryGetPortablePointHitRegion(out PortableRect rectangle)
        {
            rectangle = new PortableRect(0, 0, 20, 20);
            return true;
        }
    }

    private sealed class FakeCursor
    {
        public FakeCursor(string cursorType)
        {
            CursorType = cursorType;
        }

        public string CursorType { get; }

        public override string ToString()
        {
            return CursorType;
        }
    }

    private sealed class FakeTypedPortablePresentationSource : IPortablePresentationSourceHost
    {
        private object? _rootVisual;
        private object? _requestedCursor;
        private Func<double, double, object?>? _hitTestOverride;
        private Func<double, double, object?[]?>? _hitTestAllOverride;
        private PortableHitTestAllBufferOverride? _hitTestAllBufferOverride;
        private Func<double, double, double, double, object?[]?>? _hitTestBoundsOverride;
        private PortableGeometryHitTestBufferOverride? _hitTestBoundsBufferOverride;
        private Func<double, double, double, double, object?[]?>? _hitTestEllipseBoundsOverride;
        private PortableGeometryHitTestBufferOverride? _hitTestEllipseBoundsBufferOverride;

        public event EventHandler? RenderRequested;

        public event EventHandler? CursorRequested;

        public object CompositionTargetValue { get; } = new();

        public IntPtr HandleValue { get; } = new(0x50575047);

        public object? RootVisualValue => _rootVisual;

        public (double X, double Y) DeviceScale { get; private set; } = (1.0, 1.0);

        public (double Width, double Height) ClientSize { get; private set; }

        public Func<double, double, object?>? HitTestOverrideValue => _hitTestOverride;

        public Func<double, double, object?[]?>? HitTestAllOverrideValue => _hitTestAllOverride;

        public PortableHitTestAllBufferOverride? HitTestAllBufferOverrideValue => _hitTestAllBufferOverride;

        public Func<double, double, double, double, object?[]?>? HitTestBoundsOverrideValue => _hitTestBoundsOverride;

        public PortableGeometryHitTestBufferOverride? HitTestBoundsBufferOverrideValue => _hitTestBoundsBufferOverride;

        public Func<double, double, double, double, object?[]?>? HitTestEllipseBoundsOverrideValue => _hitTestEllipseBoundsOverride;

        public PortableGeometryHitTestBufferOverride? HitTestEllipseBoundsBufferOverrideValue => _hitTestEllipseBoundsBufferOverride;

        public bool IsDisposed { get; private set; }

        object? IPortablePresentationSourceHost.RootVisual
        {
            get => _rootVisual;
            set
            {
                _rootVisual = value;
                RenderRequested?.Invoke(this, EventArgs.Empty);
            }
        }

        object? IPortablePresentationSourceHost.CompositionTarget => CompositionTargetValue;

        IntPtr IPortablePresentationSourceHost.Handle => HandleValue;

        object? IPortablePresentationSourceHost.RequestedCursor => _requestedCursor;

        string? IPortablePresentationSourceHost.RequestedCursorName => _requestedCursor?.ToString();

        Func<double, double, object?>? IPortablePresentationSourceHost.HitTestOverride
        {
            get => _hitTestOverride;
            set => _hitTestOverride = value;
        }

        Func<double, double, object?[]?>? IPortablePresentationSourceHost.HitTestAllOverride
        {
            get => _hitTestAllOverride;
            set => _hitTestAllOverride = value;
        }

        PortableHitTestAllBufferOverride? IPortablePresentationSourceHost.HitTestAllBufferOverride
        {
            get => _hitTestAllBufferOverride;
            set => _hitTestAllBufferOverride = value;
        }

        Func<double, double, double, double, object?[]?>? IPortablePresentationSourceHost.HitTestBoundsOverride
        {
            get => _hitTestBoundsOverride;
            set => _hitTestBoundsOverride = value;
        }

        PortableGeometryHitTestBufferOverride? IPortablePresentationSourceHost.HitTestBoundsBufferOverride
        {
            get => _hitTestBoundsBufferOverride;
            set => _hitTestBoundsBufferOverride = value;
        }

        Func<double, double, double, double, object?[]?>? IPortablePresentationSourceHost.HitTestEllipseBoundsOverride
        {
            get => _hitTestEllipseBoundsOverride;
            set => _hitTestEllipseBoundsOverride = value;
        }

        PortableGeometryHitTestBufferOverride? IPortablePresentationSourceHost.HitTestEllipseBoundsBufferOverride
        {
            get => _hitTestEllipseBoundsBufferOverride;
            set => _hitTestEllipseBoundsBufferOverride = value;
        }

        public void SetDeviceScale(double dpiScaleX, double dpiScaleY)
        {
            DeviceScale = (dpiScaleX, dpiScaleY);
            RenderRequested?.Invoke(this, EventArgs.Empty);
        }

        public void SetClientSize(double width, double height)
        {
            ClientSize = (width, height);
            RenderRequested?.Invoke(this, EventArgs.Empty);
        }

        bool IPortablePresentationSourceHost.TryUpdateRootVisualClientSize(out double width, out double height)
        {
            width = ClientSize.Width;
            height = ClientSize.Height;
            return false;
        }

        bool IPortablePresentationSourceHost.DispatchHwndSourceHook(int message, IntPtr wParam, IntPtr lParam, out IntPtr result, out bool handled)
        {
            result = IntPtr.Zero;
            handled = false;
            return false;
        }

        public void RequestCursor(object cursor)
        {
            _requestedCursor = cursor;
            CursorRequested?.Invoke(this, EventArgs.Empty);
        }

        public void Dispose()
        {
            IsDisposed = true;
        }
    }

    private sealed class TestRenderScheduler : IWpfRenderScheduler
    {
        public event EventHandler? RenderRequested;

        public int RequestCount { get; private set; }

        public bool HasPendingRenderRequest { get; private set; }

        public void RequestRender()
        {
            RequestCount++;
            HasPendingRenderRequest = true;
            RenderRequested?.Invoke(this, EventArgs.Empty);
        }

        public bool ConsumeRenderRequest()
        {
            var hadPendingRequest = HasPendingRenderRequest;
            HasPendingRenderRequest = false;
            return hadPendingRequest;
        }

        public void Reset()
        {
            HasPendingRenderRequest = false;
        }
    }
}
