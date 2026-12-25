using OpenAvalon.Desktop;

namespace System.Windows.Media.ProGPU.Platform.Wayland;

/// <summary>The clipboard of the calling thread's own Wayland windows.</summary>
internal sealed class WaylandClipboard : ISystemClipboard
{
    // The copy that other programs still get from this process.
    internal static volatile ClipboardCopy? s_offered;

    public bool TrySet(ClipboardCopy copy) => WaylandConnection.Current?.Data?.TrySet(copy) == true;

    public bool TryGet(out IClipboardContents? contents)
    {
        contents = null;
        return WaylandConnection.Current?.Data?.TryGet(out contents) == true;
    }

    public void Flush()
    {
        if (ClipboardFormats.DecodeText(s_offered?.Read(ClipboardFormats.Text)) is { Length: > 0 } text)
        {
            X11Clipboard.Keep("wl-copy", string.Empty, text);
        }
    }
}
