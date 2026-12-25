using System;
using System.Numerics;
using System.Windows.Media.ProGPU;
using System.Windows.Media.ProGPU.Composition;
using ProGPU.Backend;
using Xunit;
using ProGpuCompositor = ProGPU.Scene.Compositor;
using ProGpuCompositorOptions = ProGPU.Scene.CompositorOptions;
using ProGpuContainerVisual = ProGPU.Scene.ContainerVisual;
using ProGpuRect = ProGPU.Scene.Rect;
using ProGpuSolidColorBrush = ProGPU.Vector.SolidColorBrush;
using ProGpuWgpuContext = ProGPU.Backend.WgpuContext;
using WgpuTextureFormat = Silk.NET.WebGPU.TextureFormat;
using WgpuTextureUsage = Silk.NET.WebGPU.TextureUsage;

namespace ProGPU.Wpf.Tests;

[Collection(PortableRenderDataSinkProviderCollection.Name)]
public sealed class ProGpuWpfIncrementalScenePagesTests
{
    [Theory]
    [InlineData(null, null, true)]
    [InlineData(null, true, true)]
    [InlineData(null, false, false)]
    [InlineData("1", null, true)]
    [InlineData("TRUE", false, true)]
    [InlineData("0", true, false)]
    [InlineData("false", true, false)]
    [InlineData("yes", true, true)]
    [InlineData("", null, true)]
    public void ReadPrefersAnExplicitEnvironmentValueOverTheSwitch(string? environment, bool? appContextSwitch, bool expected)
    {
        Assert.Equal(expected, ProGpuWpfIncrementalScenePages.Read(environment, appContextSwitch));
    }

    [Fact]
    public void OffKeepsTheWindowOptionsAndTheRetainedVisualType()
    {
        bool? saved = ProGpuWpfIncrementalScenePages.TestOverride;
        try
        {
            ProGpuWpfIncrementalScenePages.TestOverride = false;
            var options = ProGpuCompositorOptions.Default with { PrimarySampleCount = 1 };

            Assert.Null(ProGpuWpfIncrementalScenePages.ApplyTo(null));
            Assert.Same(options, ProGpuWpfIncrementalScenePages.ApplyTo(options));
            Assert.Equal(typeof(ProGpuRetainedDrawingVisual), ProGpuRetainedDrawingVisual.Create().GetType());
        }
        finally
        {
            ProGpuWpfIncrementalScenePages.TestOverride = saved;
        }
    }

    [Fact]
    public void OnTurnsGpuHitTestingOffAndCreatesPageOwningVisuals()
    {
        bool? saved = ProGpuWpfIncrementalScenePages.TestOverride;
        try
        {
            ProGpuWpfIncrementalScenePages.TestOverride = true;
            var options = ProGpuCompositorOptions.Default with
            {
                PrimarySampleCount = 1,
                EnableIncrementalScenePages = false
            };

            ProGpuCompositorOptions? fromDefault = ProGpuWpfIncrementalScenePages.ApplyTo(null);
            ProGpuCompositorOptions? fromOptions = ProGpuWpfIncrementalScenePages.ApplyTo(options);

            Assert.NotNull(fromDefault);
            Assert.False(fromDefault!.EnableGpuHitTesting);
            Assert.True(fromDefault.EnableIncrementalScenePages);
            Assert.Equal(ProGpuWpfMultisampling.SampleCount, fromDefault.PrimarySampleCount);
            Assert.NotNull(fromOptions);
            Assert.False(fromOptions!.EnableGpuHitTesting);
            Assert.True(fromOptions.EnableIncrementalScenePages);
            Assert.Equal(1u, fromOptions.PrimarySampleCount);
            Assert.IsType<ProGpuIncrementalRetainedDrawingVisual>(ProGpuRetainedDrawingVisual.Create());
        }
        finally
        {
            ProGpuWpfIncrementalScenePages.TestOverride = saved;
        }
    }

    [Fact]
    public void AnUnchangedRetainedVisualReplaysItsPageAndARecordedBranchCompilesAgain()
    {
        var context = new ProGpuWgpuContext();
        context.Initialize(null);
        var compositor = new ProGpuCompositor(
            context,
            WgpuTextureFormat.Rgba8Unorm,
            ProGpuCompositorOptions.Default with { EnableGpuHitTesting = false, PrimarySampleCount = 1 });
        using var output = new GpuTexture(context, 64, 32, WgpuTextureFormat.Rgba8Unorm,
            WgpuTextureUsage.RenderAttachment | WgpuTextureUsage.CopySrc, "Incremental WPF page output");
        try
        {
            var stable = new ProGpuIncrementalRetainedDrawingVisual { Size = new Vector2(20f, 20f) };
            stable.Context.DrawRectangle(new ProGpuSolidColorBrush(new Vector4(1f, 0f, 0f, 1f)), null, new ProGpuRect(0f, 0f, 20f, 20f));
            var moving = new ProGpuIncrementalRetainedDrawingVisual
            {
                Size = new Vector2(20f, 20f),
                Offset = new Vector2(32f, 4f)
            };
            moving.Context.DrawRectangle(new ProGpuSolidColorBrush(new Vector4(0f, 1f, 0f, 1f)), null, new ProGpuRect(0f, 0f, 20f, 20f));
            var root = new ProGpuContainerVisual { Size = new Vector2(64f, 32f) };
            root.AddChild(stable);
            root.AddChild(moving);

            compositor.RenderOffscreen(root, 64, 32, output, padding: 0, dpiScale: 1, clearColor: Vector4.Zero);
            Assert.Equal(2, compositor.Metrics.IncrementalScenePageCount);

            moving.Offset = new Vector2(36f, 4f);
            compositor.RenderOffscreen(root, 64, 32, output, padding: 0, dpiScale: 1, clearColor: Vector4.Zero);
            Assert.Equal(1, compositor.Metrics.IncrementalScenePageHits);
            Assert.Equal(1, compositor.Metrics.IncrementalScenePageCompilations);

            // A dirty branch is recorded again into the same visual: the reset must make its old
            // page stale, so the new content is drawn rather than the cached red one.
            ProGpuWpfCompositionTarget.ResetRetainedDrawingVisualBranch(stable, 20, 20);
            stable.Context.DrawRectangle(new ProGpuSolidColorBrush(new Vector4(0f, 0f, 1f, 1f)), null, new ProGpuRect(0f, 0f, 20f, 20f));
            stable.Offset = Vector2.Zero;
            compositor.RenderOffscreen(root, 64, 32, output, padding: 0, dpiScale: 1, clearColor: Vector4.Zero);

            Assert.Equal(1, compositor.Metrics.IncrementalScenePageHits);
            Assert.Equal(1, compositor.Metrics.IncrementalScenePageCompilations);
            byte[] pixels = output.ReadPixels();
            int index = (10 * 64 + 10) * 4;
            Assert.True(pixels[index] < 16 && pixels[index + 2] > 240,
                $"Expected blue at (10,10), got {pixels[index]},{pixels[index + 1]},{pixels[index + 2]}.");
        }
        finally
        {
            compositor.Dispose();
            context.Dispose();
        }
    }
}
