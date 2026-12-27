using System;
using System.Windows.Media.ProGPU;
using ProGPU.Text;
using Xunit;

namespace ProGPU.Wpf.Tests;

public sealed class ProGpuWpfTextRenderingTests
{
    [Fact]
    public void NativeGlyphRasterizationFollowsPropertyAndBuiltInOverride()
    {
        bool original = ProGpuWpfTextRendering.UseNativeGlyphRasterization;
        bool originalForce = GlyphAtlas.ForceBuiltInRasterizer;
        try
        {
            GlyphAtlas.ForceBuiltInRasterizer = false;
            ProGpuWpfTextRendering.UseNativeGlyphRasterization = false;
            Assert.False(ProGpuWpfTextRendering.IsNativeGlyphRasterizationActive);

            ProGpuWpfTextRendering.UseNativeGlyphRasterization = true;
            Assert.True(ProGpuWpfTextRendering.UseNativeGlyphRasterization);
            using var linux = FreeTypeGlyphMaskProvider.TryCreate();
            Assert.Equal(
                OperatingSystem.IsMacOS() || DirectWriteGlyphMaskProvider.IsSupported || linux != null,
                ProGpuWpfTextRendering.IsNativeGlyphRasterizationActive);

            GlyphAtlas.ForceBuiltInRasterizer = true;
            Assert.False(ProGpuWpfTextRendering.IsNativeGlyphRasterizationActive);
        }
        finally
        {
            GlyphAtlas.ForceBuiltInRasterizer = originalForce;
            ProGpuWpfTextRendering.UseNativeGlyphRasterization = original;
        }
    }

    [Theory]
    [InlineData(15)]
    [InlineData(30)]
    public void FreeTypeUsesAtlasCoordinatesAndRejectsClipping(int size)
    {
        using var provider = FreeTypeGlyphMaskProvider.TryCreate();
        if (!OperatingSystem.IsLinux() || OperatingSystem.IsAndroid() || IntPtr.Size != 8)
        {
            Assert.Null(provider);
            return;
        }
        if (!System.Runtime.InteropServices.NativeLibrary.TryLoad("libfreetype.so.6", out var module))
        {
            Assert.Null(provider);
            return;
        }
        System.Runtime.InteropServices.NativeLibrary.Free(module);
        Assert.NotNull(provider);
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        string path;
        do
        {
            path = Path.Combine(directory!.FullName, "src", "Microsoft.DotNet.Wpf", "src",
                "PresentationCore", "Fonts", "trado.ttf");
            directory = directory.Parent;
        } while (!File.Exists(path) && directory != null);
        var font = new TtfFont(File.ReadAllBytes(path));
        ushort glyph = (ushort)font.GetGlyphIndex('A');
        Assert.NotEqual(0, (int)glyph);
        var request = new GlyphMaskRequest(font, glyph, size, 0, -8, -40, 64, 64);
        var pixels = new byte[64 * 64];
        Assert.True(provider.TryRasterize(request, pixels));
        Assert.Contains(pixels, x => x > 0);
        var phased = new byte[pixels.Length];
        Assert.True(provider.TryRasterize(request with { SubpixelX = 0.5f }, phased));
        Assert.False(pixels.SequenceEqual(phased));
        Assert.False(provider.TryRasterize(request with { OriginX = 40 }, pixels));
        Assert.False(provider.TryRasterize(request, new byte[10]));
        Assert.False(provider.CanRasterize(font, glyph, 49));
        provider.Dispose();
        Assert.False(provider.TryRasterize(request, pixels));
    }

    [Fact]
    public void SwitchNameIsTheDocumentedAppContextSwitch()
    {
        Assert.Equal(
            "ProGPU.Wpf.UseNativeGlyphRasterization",
            ProGpuWpfTextRendering.NativeGlyphRasterizationSwitchName);
    }
}
