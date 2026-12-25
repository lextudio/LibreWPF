using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Silk.NET.GLFW;

namespace System.Windows.Media.ProGPU.Platform;

/// <summary>
/// The clipboard through xclip or xsel, and through GLFW's own X11 clipboard where neither is installed. The tools come
/// first because their copy survives this process; GLFW serves what was copied while this application runs.
/// </summary>
internal sealed class X11WpfClipboard : IWpfClipboard
{
    private static readonly string[] s_tools = ["xclip", "xsel"];

    private readonly IWpfClipboard _tools;
    private readonly Func<bool> _usesGlfw;
    private readonly Func<string?> _read;
    private readonly Action<string> _write;

    internal X11WpfClipboard(IWpfClipboard tools)
        : this(tools, UsesGlfw, ReadGlfw, WriteGlfw)
    {
    }

    internal X11WpfClipboard(IWpfClipboard tools, Func<bool> usesGlfw, Func<string?> read, Action<string> write)
    {
        _tools = tools;
        _usesGlfw = usesGlfw;
        _read = read;
        _write = write;
    }

    public ValueTask<string?> GetTextAsync(CancellationToken cancellationToken = default)
    {
        if (!_usesGlfw())
        {
            return _tools.GetTextAsync(cancellationToken);
        }

        try
        {
            return ValueTask.FromResult(_read());
        }
        catch (GlfwException)
        {
            // GLFW reports an empty clipboard, and one without text, as an error.
            return ValueTask.FromResult<string?>(null);
        }
    }

    public ValueTask SetTextAsync(string? text, CancellationToken cancellationToken = default)
    {
        if (!_usesGlfw())
        {
            return _tools.SetTextAsync(text, cancellationToken);
        }

        try
        {
            _write(text ?? string.Empty);
            return ValueTask.CompletedTask;
        }
        catch (GlfwException exception)
        {
            return ValueTask.FromException(new InvalidOperationException("GLFW could not set the clipboard.", exception));
        }
    }

    /// <summary>Whether one of the X11 clipboard tools is in a folder of the search path.</summary>
    internal static bool HasTool(string? searchPath, Func<string, bool> fileExists) =>
        (searchPath ?? string.Empty)
            .Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries)
            .Any(folder => s_tools.Any(tool => fileExists(Path.Combine(folder, tool))));

    // LibreWPF's own Wayland windows do not run GLFW's event loop, which serves the copied text.
    private static bool UsesGlfw() =>
        !string.IsNullOrEmpty(Environment.GetEnvironmentVariable("DISPLAY")) &&
        !HasTool(Environment.GetEnvironmentVariable("PATH"), File.Exists) &&
        !SilkNetGlfwPlatformSelector.UsesOwnWaylandWindows();

    private static Glfw GetGlfw()
    {
        // The clipboard can be used before the first window.
        SilkNetGlfwPlatformSelector.ConfigureBeforeFirstGlfwUse();
        return GlfwProvider.GLFW.Value;
    }

    private static unsafe string? ReadGlfw() => GetGlfw().GetClipboardString(null);

    private static unsafe void WriteGlfw(string text) => GetGlfw().SetClipboardString(null, text);
}
