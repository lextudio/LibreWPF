using System.Windows.Media.ProGPU;
using Xunit;
using ProGpuCompositorOptions = ProGPU.Scene.CompositorOptions;

namespace ProGPU.Wpf.Tests;

public sealed class ProGpuWpfMultisamplingTests
{
    [Theory]
    [InlineData(null, null, null)]
    [InlineData(null, true, true)]
    [InlineData(null, false, false)]
    [InlineData("1", null, true)]
    [InlineData(" TRUE ", false, true)]
    [InlineData("0", true, false)]
    [InlineData("false", true, false)]
    [InlineData("yes", true, true)]
    [InlineData("", null, null)]
    public void ReadPrefersAnExplicitEnvironmentValueOverTheSwitch(string? environment, bool? appContextSwitch, bool? expected)
    {
        // Null: the default decides.
        Assert.Equal(expected ?? true, ProGpuWpfFeatureSwitch.Read(environment, appContextSwitch, defaultValue: true));
        Assert.Equal(expected ?? false, ProGpuWpfFeatureSwitch.Read(environment, appContextSwitch, defaultValue: false));
    }

    [Fact]
    public void TheDefaultOptionsDifferFromProGpusOnlyInTheSampleCount()
    {
        ProGpuCompositorOptions options = ProGpuWpfMultisampling.DefaultOptions;

        Assert.Equal(ProGpuWpfMultisampling.IsEnabled ? 4u : 1u, options.PrimarySampleCount);
        Assert.Equal(ProGpuCompositorOptions.Default, options with
        {
            PrimarySampleCount = ProGpuCompositorOptions.Default.PrimarySampleCount
        });
    }
}
