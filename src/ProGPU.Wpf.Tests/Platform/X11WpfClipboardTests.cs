using System;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Media.ProGPU.Platform;
using Silk.NET.GLFW;
using Xunit;

namespace ProGPU.Wpf.Tests.Platform;

public sealed class X11WpfClipboardTests
{
    [Theory]
    [InlineData("/usr/bin:/bin", "/bin/xsel", true)]
    [InlineData("/usr/bin::/opt/x", "/opt/x/xclip", true)]
    [InlineData("/usr/bin", "/usr/bin/wl-copy", false)]
    [InlineData(null, "/usr/bin/xclip", false)]
    public void FindsTheToolsInTheSearchPath(string? searchPath, string existing, bool expected)
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        Assert.Equal(expected, X11WpfClipboard.HasTool(searchPath, path => path == existing));
    }

    [Fact]
    public async Task UsesGlfwOnlyWithoutTools()
    {
        var tools = new RecordingClipboard();
        string? glfw = null;
        bool usesGlfw = false;
        var clipboard = new X11WpfClipboard(tools, () => usesGlfw, () => glfw, text => glfw = text);

        await clipboard.SetTextAsync("tools");
        Assert.Equal("tools", await clipboard.GetTextAsync());
        Assert.Null(glfw);

        usesGlfw = true;
        await clipboard.SetTextAsync("glfw");
        Assert.Equal("glfw", await clipboard.GetTextAsync());
        Assert.Equal("tools", tools.Text);
        await clipboard.SetTextAsync(null);
        Assert.Equal(string.Empty, glfw);
    }

    [Fact]
    public async Task AnEmptyClipboardIsNoError()
    {
        var clipboard = new X11WpfClipboard(
            new RecordingClipboard(),
            () => true,
            () => throw new GlfwException("no text"),
            _ => throw new GlfwException("no display"));

        Assert.Null(await clipboard.GetTextAsync());
        await Assert.ThrowsAsync<InvalidOperationException>(async () => await clipboard.SetTextAsync("text"));
    }

    private sealed class RecordingClipboard : IWpfClipboard
    {
        internal string? Text { get; private set; }

        public ValueTask<string?> GetTextAsync(CancellationToken cancellationToken = default) => ValueTask.FromResult(Text);

        public ValueTask SetTextAsync(string? text, CancellationToken cancellationToken = default)
        {
            Text = text;
            return ValueTask.CompletedTask;
        }
    }
}
