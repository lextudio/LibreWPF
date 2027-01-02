using System;
using System.Windows.Media.ProGPU;
using System.Windows.Media.ProGPU.Composition;
using ProGPU.Backend;
using ProGPU.Wpf.Interop;
using Xunit;

namespace ProGPU.Wpf.Tests.Composition;

[Collection(PortableRenderDataSinkProviderCollection.Name)]
public sealed class WpfPortableVisualRasterizerTests
{
    [Fact]
    public void RasterizeRestoresCallerContextOnSuccessAndFailure()
    {
        using var callerTarget = ProGpuWpfCompositionTarget.CreateHeadless();
        var callerContext = callerTarget.Context;
        using var callerScope = WgpuContext.PushCurrent(callerContext);
        using var rasterizer = new WpfPortableVisualRasterizer();

        var success = new CapturingVisual();
        byte[] pixels = rasterizer.Rasterize(success, 4, 4, 96, 96);
        Assert.Equal(4 * 4 * 4, pixels.Length);
        Assert.NotNull(success.ObservedContext);
        Assert.NotSame(callerContext, success.ObservedContext);
        Assert.Same(callerContext, WgpuContext.Current);

        var failure = new ThrowingVisual();
        Assert.Throws<InvalidOperationException>(() => rasterizer.Rasterize(failure, 4, 4, 96, 96));
        Assert.NotNull(failure.ObservedContext);
        Assert.Same(success.ObservedContext, failure.ObservedContext);
        Assert.Same(callerContext, WgpuContext.Current);
    }

    // RenderTargetBitmap uses one shared rasterizer, and an application may have several UI threads.
    [Fact]
    public void RasterizeServesOneThreadAfterAnotherOnTheSameDevice()
    {
        using var rasterizer = new WpfPortableVisualRasterizer();
        var first = new CapturingVisual();
        rasterizer.Rasterize(first, 4, 4, 96, 96);

        var second = new CapturingVisual();
        Exception? failure = null;
        var thread = new System.Threading.Thread(() => failure = Record.Exception(() => rasterizer.Rasterize(second, 4, 4, 96, 96)));
        thread.Start();
        thread.Join();
        Assert.Null(failure);
        Assert.Same(first.ObservedContext, second.ObservedContext);

        var third = new CapturingVisual();
        rasterizer.Rasterize(third, 4, 4, 96, 96);
        Assert.Same(first.ObservedContext, third.ObservedContext);
    }

    // A picture recorded in the context of the window opened last would vanish when that window closes.
    [Fact]
    public void AWindowRecordsInItsOwnContextWhateverWindowOpenedLast()
    {
        using var window = ProGpuWpfCompositionTarget.CreateHeadless();
        using var openedLater = ProGpuWpfCompositionTarget.CreateHeadless();
        using var scope = WgpuContext.PushCurrent(openedLater.Context);
        var visual = new CapturingVisual();

        window.ReplayVisualSubtree(visual, 4, 4);

        Assert.Same(window.Context, visual.ObservedContext);
        Assert.Same(openedLater.Context, WgpuContext.Current);
    }

    // ElementHost makes a picture of the root of a drop-down or menu.
    [Fact]
    public void TheRootOfAPopupIsRendered()
    {
        using var rasterizer = new WpfPortableVisualRasterizer();
        var popup = new PopupRootVisual();

        rasterizer.Rasterize(popup, 4, 4, 96, 96);

        Assert.NotNull(popup.ObservedContext);
    }

    private sealed class PopupRootVisual : CapturingVisual, IPortablePopupRootSource
    {
        public bool IsPortablePopupRoot => true;
    }

    private class CapturingVisual : IPortableVisualStateSource
    {
        public WgpuContext? ObservedContext { get; private set; }

        public bool TryGetPortableVisualState(out PortableVisualState state)
        {
            ObservedContext = WgpuContext.Current;
            state = new PortableVisualState();
            return true;
        }
    }

    private sealed class ThrowingVisual : IPortableVisualStateSource
    {
        public WgpuContext? ObservedContext { get; private set; }

        public bool TryGetPortableVisualState(out PortableVisualState state)
        {
            ObservedContext = WgpuContext.Current;
            throw new InvalidOperationException("Expected rasterization failure.");
        }
    }
}
