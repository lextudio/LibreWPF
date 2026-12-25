using System.Collections.Generic;

namespace ProGPU.Wpf.Interop;

/// <summary>What is on the clipboard, under the format names of Windows.</summary>
public interface IPortableClipboardData
{
    IReadOnlyList<string> Formats { get; }

    /// <returns>
    /// A string, a string array (files) or a byte array (a PNG file for the format Bitmap, else the data as it is); null
    /// for a format that is not there or has no such form.
    /// </returns>
    object? GetData(string format);
}

/// <summary>The clipboard of the system. It is asked every time, so nobody has to remember what is on it.</summary>
public interface IPortableClipboard
{
    /// <returns>
    /// The very object given to <see cref="SetData"/> while that is still on the clipboard, what another program copied,
    /// or null when there is nothing.
    /// </returns>
    IPortableClipboardData? GetData();

    /// <summary>Takes a snapshot of the data; null clears the clipboard.</summary>
    void SetData(IPortableClipboardData? data);
}
