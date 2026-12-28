using ProGPU.Wpf.Interop;
using System.Windows.Media.ProGPU.Platform;
using Xunit;

namespace ProGPU.Wpf.Tests.Platform;

public sealed class LinuxSystemThemeTests
{
    [Theory]
    [InlineData(0u, PortableSystemTheme.Light)]
    [InlineData(1u, PortableSystemTheme.Dark)]
    [InlineData(2u, PortableSystemTheme.Light)]
    [InlineData(7u, PortableSystemTheme.Light)]
    public void TheColorSchemeOfThePortalIsTheTheme(uint colorScheme, PortableSystemTheme theme) =>
        Assert.Equal(theme, LinuxSystemTheme.GetTheme(colorScheme));
}
