using System;
using System.Collections.Generic;
using LeXtudio.UI.Hosting;
using ProGPU.Wpf.Interop;

namespace System.Windows.Media.ProGPU.Platform;

/// <summary>
/// A clipboard that a head knows, such as that of a page. The data is bytes under MIME types: UTF-8 for
/// text/plain;charset=utf-8, text/html, text/rtf and text/csv, and a PNG file for image/png.
/// </summary>
public interface IWpfHostClipboard
{
    /// <summary>Changes with each copy, also with one of this program.</summary>
    long Version { get; }

    IReadOnlyCollection<string> GetTypes();

    byte[]? Read(string type);

    /// <summary>Replaces what is there with the types it can take; without data it clears the clipboard.</summary>
    void Write(IReadOnlyDictionary<string, byte[]> data);
}

public static class WpfHostClipboard
{
    /// <summary>Puts the clipboard behind <c>System.Windows.Clipboard</c>, in place of the one of the desktop.</summary>
    public static void Use(IWpfHostClipboard clipboard)
    {
        ArgumentNullException.ThrowIfNull(clipboard);
        ClipboardHost.UseHost(new Backend(clipboard));
        UseSystem();
    }

    /// <summary>Puts the clipboard that LeXtudio.UI.Clipboard has for this system behind <c>System.Windows.Clipboard</c>.</summary>
    public static void UseSystem()
    {
        if (PortableWpfServiceRegistry.TryGetClipboardService(PortableWpfServiceKey.PresentationCore, out var service))
        {
            service.TryRegister(DesktopWpfClipboard.Instance);
        }
    }

    private sealed class Backend(IWpfHostClipboard host) : IClipboardBackend
    {
        private ClipboardCopy? _copy;
        private long _copyVersion;
        private Contents? _contents;

        public bool TrySet(ClipboardCopy copy)
        {
            host.Write(copy.Data);
            (_copy, _copyVersion) = (copy, host.Version);
            return true;
        }

        public bool TryGet(out IClipboardContents? contents)
        {
            long version = host.Version;
            if (_copy != null && version == _copyVersion)
            {
                contents = _copy;
                return true;
            }

            if (_contents?.Version != version)
            {
                _contents = new Contents(host, version);
            }

            contents = _contents.Types.Count > 0 ? _contents : null;
            return true;
        }
    }

    private sealed class Contents(IWpfHostClipboard host, long version) : IClipboardContents
    {
        internal long Version => version;

        public IReadOnlyCollection<string> Types { get; } = host.GetTypes();

        public byte[]? Read(string type) => host.Version == version ? host.Read(type) : null;
    }
}
