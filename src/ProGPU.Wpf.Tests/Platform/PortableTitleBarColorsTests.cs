using ProGPU.Wpf.Interop;
using Xunit;

namespace ProGPU.Wpf.Tests.Platform;

public sealed class PortableTitleBarColorsTests
{
    [Theory]
    [InlineData(null, null, null)]
    [InlineData(0xff202020, null, true)]
    [InlineData(0xffebebeb, 0xffffffff, false)]
    [InlineData(null, 0xffffffff, true)]
    public void TheVariantFollowsTheColors(uint? background, uint? foreground, bool? isDark) =>
        Assert.Equal(isDark, new PortableTitleBarColors(background, foreground).IsDark);
}
