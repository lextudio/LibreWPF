using System;
using System.Numerics;
using System.Windows.Media.ProGPU;
using ProGPU.Backend;
using ProGPU.Scene;
using ProGPU.Vector;
using Silk.NET.WebGPU;
using Xunit;

namespace ProGPU.Wpf.Tests;

public sealed unsafe class ProGpuWpfPartialRedrawTests
{
    private const uint Size = 256;

    [Fact]
    public void AKeptFrameIsDrawnInPartAndCopiedToTheSurface()
    {
        using ProGpuWpfCompositionTarget target = ProGpuWpfCompositionTarget.CreateHeadless();
        using GpuTexture surface = NewSurface(target);
        target.Compositor.ClearColor = new Vector4(0, 0, 0, 1);

        Draw(target, 10, new Vector4(1, 0, 0, 1));
        Present(target, surface, keepFrame: true);
        Assert.Null(target.Compositor.LastChangedArea);
        AssertPixel(surface, 20, 20, 255, 0, 0);

        // What was on the surface does not matter: a swap chain hands out its textures in turn.
        surface.WritePixels<byte>(new byte[Size * Size * 4]);
        Draw(target, 100, new Vector4(0, 1, 0, 1));
        Present(target, surface, keepFrame: true);
        Assert.Equal(new ChangedPixelArea(0, 0, 128, 128), target.Compositor.LastChangedArea);
        AssertPixel(surface, 20, 20, 0, 0, 0);
        AssertPixel(surface, 110, 110, 0, 255, 0);
        AssertPixel(surface, 220, 220, 0, 0, 255);
    }

    [Fact]
    public void AFrameDrawnElsewhereDoesNotCountAsTheLastOne()
    {
        using ProGpuWpfCompositionTarget target = ProGpuWpfCompositionTarget.CreateHeadless();
        using GpuTexture surface = NewSurface(target);
        using GpuTexture capture = NewSurface(target);
        Draw(target, 10, new Vector4(1, 0, 0, 1));
        Present(target, surface, keepFrame: true);
        Draw(target, 100, new Vector4(1, 0, 0, 1));
        target.Render(Size, Size, Size, Size, RenderTargetViewport.Full(Size, Size), 1, capture.ViewPtr);
        Present(target, surface, keepFrame: true);
        Assert.NotNull(target.Compositor.LastChangedArea);
        Assert.Equal(capture.ReadPixels(), surface.ReadPixels());
    }

    [Fact]
    public void ChangingEverythingStopsTheComparisonForAWhile()
    {
        using ProGpuWpfCompositionTarget target = ProGpuWpfCompositionTarget.CreateHeadless();
        using GpuTexture surface = NewSurface(target);
        int resting = 0;
        for (int frame = 0; frame < 60; frame++)
        {
            resting += target.Compositor.IsRestingFromChangedArea ? 1 : 0;
            target.RootVisual.Context.Clear();
            target.RootVisual.Context.DrawRectangle(
                new SolidColorBrush(new Vector4(frame / 60f, 0, 0, 1)), null, new Rect(0, 0, Size, Size));
            target.RootVisual.Invalidate();
            Present(target, surface, keepFrame: true);
            AssertPixel(surface, 200, 200, (byte)MathF.Round(frame / 60f * 255), 0, 0);
        }
        Assert.InRange(resting, 20, 50);

        // Still again: at the latest when the rest is over.
        for (int frame = 0; frame < 20; frame++)
        {
            Present(target, surface, keepFrame: true);
        }
        Assert.True(target.Compositor.LastChangedArea is { IsEmpty: true });
        AssertPixel(surface, 200, 200, (byte)MathF.Round(59 / 60f * 255), 0, 0);
    }

    [Fact]
    public void WithoutKeepingTheWholeFrameGoesToTheSurface()
    {
        using ProGpuWpfCompositionTarget target = ProGpuWpfCompositionTarget.CreateHeadless();
        using GpuTexture surface = NewSurface(target);
        Draw(target, 10, new Vector4(1, 0, 0, 1));
        Present(target, surface, keepFrame: false);
        AssertPixel(surface, 20, 20, 255, 0, 0);
        Assert.Null(target.Compositor.LastChangedArea);
    }

    private static GpuTexture NewSurface(ProGpuWpfCompositionTarget target) => new(
        target.Context, Size, Size, TextureFormat.Rgba8Unorm,
        TextureUsage.RenderAttachment | TextureUsage.CopyDst | TextureUsage.CopySrc, "Test surface");

    private static void Draw(ProGpuWpfCompositionTarget target, float position, Vector4 color)
    {
        target.RootVisual.Context.Clear();
        target.RootVisual.Context.DrawRectangle(new SolidColorBrush(new Vector4(0, 0, 1, 1)), null, new Rect(200, 200, 40, 40));
        target.RootVisual.Context.DrawRectangle(new SolidColorBrush(color), null, new Rect(position, position, 20, 20));
        target.RootVisual.Invalidate();
    }

    private static void Present(ProGpuWpfCompositionTarget target, GpuTexture surface, bool keepFrame) =>
        target.RenderForPresentation(Size, Size, Size, Size, RenderTargetViewport.Full(Size, Size), 1,
            surface.TexturePtr, surface.ViewPtr, keepFrame);

    private static void AssertPixel(GpuTexture surface, int x, int y, byte red, byte green, byte blue)
    {
        byte[] pixels = surface.ReadPixels();
        int index = (y * (int)Size + x) * 4;
        Assert.True(Math.Abs(pixels[index] - red) <= 1 && pixels[index + 1] == green && pixels[index + 2] == blue,
            $"At {x},{y}: {pixels[index]},{pixels[index + 1]},{pixels[index + 2]} instead of {red},{green},{blue}.");
    }
}
