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
            // Only macOS has a native provider; elsewhere the switch is a no-op.
            Assert.Equal(
                OperatingSystem.IsMacOS(),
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

    [Fact]
    public void SwitchNameIsTheDocumentedAppContextSwitch()
    {
        Assert.Equal(
            "ProGPU.Wpf.UseNativeGlyphRasterization",
            ProGpuWpfTextRendering.NativeGlyphRasterizationSwitchName);
    }
}
