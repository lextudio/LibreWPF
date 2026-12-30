using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using LeXtudio.UI.Hosting;
using ProGPU.Wpf.Interop;

namespace System.Windows.Media.ProGPU.Platform;

/// <summary>The clipboard of the system, which Windows Forms uses too.</summary>
internal sealed class DesktopWpfClipboard : IWpfClipboard, IPortableClipboard
{
    internal static DesktopWpfClipboard Instance { get; } = new();

    private DesktopWpfClipboard()
    {
        if (OperatingSystem.IsLinux())
        {
            if (string.Equals(
                Environment.GetEnvironmentVariable(SilkNetGlfwPlatformSelector.LinuxWindowingEnvironmentVariable), "x11",
                StringComparison.OrdinalIgnoreCase))
            {
                ClipboardHost.UseX11Windows();
            }

            ClipboardHost.UseWayland(new global::ProGPU.Wayland.WaylandClipboard());
        }
    }

    public IPortableClipboardData? GetData() => ClipboardHost.Get() switch
    {
        null => null,
        { } data => ToPortable(data),
    };

    /// <returns>The very object when it comes from this process.</returns>
    internal static IPortableClipboardData ToPortable(ClipboardData data) => data.Source as IPortableClipboardData ?? new Contents(data);

    internal static IEnumerable<KeyValuePair<string, object>> ReadAll(IPortableClipboardData data) =>
        data.Formats
            .Select(format => (Format: format, Value: data.GetData(format)))
            .Where(entry => entry.Value != null)
            .Select(entry => new KeyValuePair<string, object>(entry.Format, entry.Value!));

    public void SetData(IPortableClipboardData? data)
    {
        if (data == null)
        {
            ClipboardHost.Clear();
            return;
        }

        ClipboardHost.Set(data, ReadAll(data));
    }

    public ValueTask<string?> GetTextAsync(CancellationToken cancellationToken = default) =>
        ValueTask.FromResult(ClipboardHost.Get()?.Read("UnicodeText") as string);

    public ValueTask SetTextAsync(string? text, CancellationToken cancellationToken = default)
    {
        var data = new Dictionary<string, object>();
        if (!string.IsNullOrEmpty(text))
        {
            data["UnicodeText"] = text;
        }

        ClipboardHost.Set(source: null, data);
        return ValueTask.CompletedTask;
    }

    private sealed class Contents(ClipboardData data) : IPortableClipboardData
    {
        public IReadOnlyList<string> Formats => data.Formats;

        public object? GetData(string format) => data.Read(format);
    }
}
