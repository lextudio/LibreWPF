using System.Windows.Media.ProGPU;
using System.Windows.Media.ProGPU.Composition;
using System.Windows.Media.ProGPU.Composition.Mil;
using Xunit;

namespace ProGPU.Wpf.Tests.Composition.Mil;

// A clean branch is not replayed, but its commands still draw to the textures of its viewport. Releasing them ended
// the program in the next frame ("invalid texture view for depth stencil attachment").
public sealed class WpfViewport3DTextureCacheTests
{
    [Fact]
    public void PartialReplayKeepsTheViewportOfACleanBranch()
    {
        using var target = ProGpuWpfCompositionTarget.CreateHeadless();
        WpfViewport3DTextureCache cache = target.Viewport3DTextureCache;
        var map = new WpfRetainedVisualBranchMap();
        object viewport = new(), inBrush = new();
        var visual = new global::ProGPU.Scene.ContainerVisual();
        map.Register(viewport, visual);

        cache.BeginFrame();
        var textures = cache.GetOrCreate(viewport, 8, 8);
        var brushTextures = cache.GetOrCreate(inBrush, 8, 8);
        cache.EndFrame(map);
        cache.BeginFrame();
        cache.EndFrame(map, isPartial: true);
        Assert.False(textures.DepthTexture.IsDisposed);
        Assert.False(brushTextures.DepthTexture.IsDisposed);

        // The branch was replayed and does not contain the viewport any more.
        map.Clear();
        cache.BeginFrame();
        cache.EndFrame(map, isPartial: true);
        Assert.True(textures.DepthTexture.IsDisposed);
        Assert.False(brushTextures.DepthTexture.IsDisposed);

        cache.BeginFrame();
        cache.EndFrame(map);
        Assert.True(brushTextures.DepthTexture.IsDisposed);
    }

    [Fact]
    public void PopupsAndTheMainTreeDoNotReleaseEachOthersViewports()
    {
        using var target = ProGpuWpfCompositionTarget.CreateHeadless();
        WpfViewport3DTextureCache cache = target.Viewport3DTextureCache;
        var map = new WpfRetainedVisualBranchMap();
        object viewport = new(), inPopup = new();

        cache.BeginDrawingFrame();
        cache.BeginFrame();
        var textures = cache.GetOrCreate(viewport, 8, 8);
        cache.EndFrame(map);
        cache.BeginFrame(isOverlay: true);
        var popupTextures = cache.GetOrCreate(inPopup, 8, 8);
        cache.EndFrame(map);
        Assert.False(textures.DepthTexture.IsDisposed);

        cache.BeginDrawingFrame();
        cache.BeginFrame();
        cache.GetOrCreate(viewport, 8, 8);
        cache.EndFrame(map);
        Assert.False(popupTextures.DepthTexture.IsDisposed);

        // The popup was closed: the frame above did not draw it.
        cache.BeginDrawingFrame();
        Assert.True(popupTextures.DepthTexture.IsDisposed);
        Assert.False(textures.DepthTexture.IsDisposed);
    }
}
