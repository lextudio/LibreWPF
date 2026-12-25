using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using OpenAvalon.Desktop;
using ProGPU.Wpf.Interop;

namespace System.Windows.Media.ProGPU.Platform;

/// <summary>The clipboard of macOS and Linux, which Windows Forms uses too.</summary>
internal sealed class DesktopWpfClipboard : IWpfClipboard, IPortableClipboard
{
    internal static DesktopWpfClipboard Instance { get; } = new();

    private DesktopWpfClipboard()
    {
        if (OperatingSystem.IsLinux())
        {
            DesktopClipboard.UseWayland(new Wayland.WaylandClipboard());
            var tools = new ProcessWpfClipboard();
            DesktopClipboard.UseTools(
                new TextClipboard(
                    () => tools.GetTextAsync().AsTask().GetAwaiter().GetResult(),
                    text => tools.SetTextAsync(text).AsTask().GetAwaiter().GetResult(),
                    static exception => exception is InvalidOperationException or PlatformNotSupportedException or
                        System.ComponentModel.Win32Exception));
        }
    }

    public IPortableClipboardData? GetData() => DesktopClipboard.Get() switch
    {
        null => null,
        { Source: IPortableClipboardData own } => own,
        { } data => new Contents(data),
    };

    public void SetData(IPortableClipboardData? data)
    {
        if (data == null)
        {
            DesktopClipboard.Clear();
            return;
        }

        DesktopClipboard.Set(
            data,
            data.Formats
                .Select(format => (Format: format, Value: data.GetData(format)))
                .Where(entry => entry.Value != null)
                .Select(entry => new KeyValuePair<string, object>(entry.Format, entry.Value!)));
    }

    public ValueTask<string?> GetTextAsync(CancellationToken cancellationToken = default) =>
        ValueTask.FromResult(DesktopClipboard.Get()?.Read("UnicodeText") as string);

    public ValueTask SetTextAsync(string? text, CancellationToken cancellationToken = default)
    {
        var data = new Dictionary<string, object>();
        if (!string.IsNullOrEmpty(text))
        {
            data["UnicodeText"] = text;
        }

        DesktopClipboard.Set(source: null, data);
        return ValueTask.CompletedTask;
    }

    private sealed class Contents(DesktopClipboardData data) : IPortableClipboardData
    {
        public IReadOnlyList<string> Formats => data.Formats;

        public object? GetData(string format) => data.Read(format);
    }
}
