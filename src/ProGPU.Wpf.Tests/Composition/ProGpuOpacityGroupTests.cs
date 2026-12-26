using System;
using System.Numerics;
using System.Windows.Media.ProGPU;
using System.Windows.Media.ProGPU.Composition;
using ProGPU.Backend;
using Silk.NET.WebGPU;
using Xunit;
using Brush = System.Windows.Media.Brush;
using Brushes = System.Windows.Media.Brushes;
using Color = System.Windows.Media.Color;
using WpfRect = System.Windows.Rect;

namespace ProGPU.Wpf.Tests.Composition;

/// <summary>A half transparent group is drawn whole and then made transparent: red over blue stays red, as in WPF.</summary>
public sealed unsafe class ProGpuOpacityGroupTests
{
    private const uint Size = 128;
    private static readonly WpfRect Below = new(10, 10, 40, 40);
    private static readonly WpfRect Above = new(30, 30, 40, 40);

    public enum Form { Element, ElementSolidMask, ElementGradientMask, PushOpacity, PushSolidMask, PushGradientMask, PushOpacityInCache }

    [Theory]
    [InlineData(Form.Element)]
    [InlineData(Form.ElementSolidMask)]
    [InlineData(Form.ElementGradientMask)]
    [InlineData(Form.PushOpacity)]
    [InlineData(Form.PushSolidMask)]
    [InlineData(Form.PushGradientMask)]
    [InlineData(Form.PushOpacityInCache)]
    public void WhatIsCoveredInAHalfTransparentGroupDoesNotShowThrough(Form form)
    {
        using ProGpuWpfCompositionTarget target = ProGpuWpfCompositionTarget.CreateHeadless();
        target.Compositor.ClearColor = Vector4.One;
        bool isElement = form is Form.Element or Form.ElementSolidMask or Form.ElementGradientMask;
        object below = new(), above = new();
        ProGpuWpfDrawingFrame frame = target.BeginDrawingFrame(Size, Size);
        using (var sink = new ProGpuRetainedCompositionCommandSink(frame, target.Context, viewport3DTextureCache: null))
        {
            var branch = (IWpfRetainedVisualBranchSink)sink;
            branch.PushVisualOwner(below);
            Brush? mask = form switch
            {
                Form.ElementSolidMask or Form.PushSolidMask => new System.Windows.Media.SolidColorBrush(Color.FromArgb(128, 0, 0, 0)),
                Form.ElementGradientMask or Form.PushGradientMask => HalfGradient(),
                _ => null,
            };
            ((IWpfRetainedVisualStateSink)sink).ApplyVisualState(new WpfRetainedVisualState(
                Vector2.Zero, Matrix4x4.Identity, form == Form.Element ? 0.5f : 1f, clipBounds: null, size: new Vector2(80),
                cacheAsLayer: form == Form.PushOpacityInCache,
                opacityMask: isElement ? mask : null,
                opacityMaskBounds: isElement && mask != null ? new WpfReplayRect(10, 10, 60, 60) : null));
            if (form is Form.PushOpacity or Form.PushOpacityInCache)
            {
                sink.PushOpacity(0.5);
            }
            else if (!isElement)
            {
                sink.PushOpacityMask(mask, new WpfRect(10, 10, 60, 60));
            }

            sink.DrawRectangle(Brushes.Blue, null, Below);
            if (isElement)
            {
                // The one above is a child element.
                branch.PushVisualOwner(above);
                sink.DrawRectangle(Brushes.Red, null, Above);
                branch.PopVisualOwner();
            }
            else
            {
                sink.DrawRectangle(Brushes.Red, null, Above);
                sink.Pop();
            }

            branch.PopVisualOwner();
        }

        using var surface = new GpuTexture(target.Context, Size, Size, TextureFormat.Rgba8Unorm,
            TextureUsage.RenderAttachment | TextureUsage.CopySrc, "Test surface");
        target.Render(Size, Size, Size, Size, 1f, surface.ViewPtr);
        byte[] pixels = surface.ReadPixels();
        AssertPixel(pixels, 20, 20, 127, 127, 255);
        AssertPixel(pixels, 40, 40, 255, 127, 127);
        AssertPixel(pixels, 60, 60, 255, 127, 127);
        AssertPixel(pixels, 60, 20, 255, 255, 255);

        // Input meets what is drawn, not the bounds of the layer.
        var owners = new object?[4];
        Assert.True(target.TryHitTestOwners(new Vector2(40, 40), owners, out int count, out _));
        Assert.True(count > 0);
        Assert.Same(isElement ? above : below, owners[0]);
        Assert.False(target.TryHitTestOwners(new Vector2(60, 20), owners, out count, out _));
        Assert.Equal(0, count);
    }

    [Fact]
    public void ALayerIsUsedOnlyWhileSomethingOverlapsAndStaysWhileTheOpacityChanges()
    {
        var group = new ProGpuRetainedDrawingVisual { Opacity = 0.5f };
        var child = new ProGpuRetainedDrawingVisual { Offset = new Vector2(20, 0) };
        var brush = new global::ProGPU.Vector.SolidColorBrush(Vector4.One);
        group.Context.DrawRectangle(brush, null, new global::ProGPU.Scene.Rect(0, 0, 20, 20));
        child.Context.DrawRectangle(brush, null, new global::ProGPU.Scene.Rect(0, 0, 20, 20));
        group.AddChild(child);

        // Side by side.
        group.UpdateOpacityGroup(1);
        Assert.Null(group.Effect);

        child.Offset = new Vector2(10, 0);
        group.UpdateOpacityGroup(1);
        var layer = Assert.IsType<global::ProGPU.Scene.BlurEffect>(group.Effect);
        Assert.Equal(0f, layer.BlurRadius);
        var bounds = Assert.NotNull(group.EffectContentBounds);
        Assert.True(bounds.X <= 0 && bounds.Y <= 0 && bounds.Right >= 30 && bounds.Bottom >= 20);
        Assert.Equal(0f, bounds.Width % 8);
        Assert.Equal(0f, bounds.Height % 8);

        group.Opacity = 0.7f;
        group.UpdateOpacityGroup(1);
        Assert.Same(layer, group.Effect);

        group.Opacity = 1f;
        group.UpdateOpacityGroup(1);
        Assert.Null(group.Effect);
        Assert.Null(group.EffectContentBounds);
    }

    private static Brush HalfGradient() => new System.Windows.Media.LinearGradientBrush(
        Color.FromArgb(128, 0, 0, 0), Color.FromArgb(128, 0, 0, 0), 0);

    private static void AssertPixel(byte[] pixels, int x, int y, int red, int green, int blue)
    {
        int at = ((y * (int)Size) + x) * 4;
        Assert.True(Math.Abs(pixels[at] - red) <= 2 && Math.Abs(pixels[at + 1] - green) <= 2 && Math.Abs(pixels[at + 2] - blue) <= 2,
            $"At {x},{y}: {pixels[at]},{pixels[at + 1]},{pixels[at + 2]} instead of {red},{green},{blue}.");
    }
}
