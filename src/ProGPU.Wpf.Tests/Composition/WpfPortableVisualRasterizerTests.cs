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

    private sealed class CapturingVisual : IPortableVisualStateSource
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
