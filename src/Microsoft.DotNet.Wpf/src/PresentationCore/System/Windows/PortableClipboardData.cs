// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

#nullable enable

using System.Collections.Generic;
using System.Collections.Specialized;
using System.Diagnostics.CodeAnalysis;
using System.IO;
using System.Reflection.Metadata;
using System.Windows.Media.Imaging;
using MS.Internal;
using ProGPU.Wpf.Interop;

namespace System.Windows;

/// <summary>What WPF puts on the clipboard of the system: the data object, and the forms others understand.</summary>
internal sealed class PortableClipboardData(IDataObject source) : IPortableClipboardData
{
    internal IDataObject Source => source;

    public IReadOnlyList<string> Formats => source.GetFormats(autoConvert: false);

    public object? GetData(string format)
    {
        try
        {
            return source.GetData(format, autoConvert: false) switch
            {
                StringCollection files => ToArray(files),
                BitmapSource image => EncodePng(image),
                Stream stream => ReadAll(stream),
                var other => other,
            };
        }
        catch (Exception e) when (!CriticalExceptions.IsCriticalException(e))
        {
            // A form the data says it has but cannot give is not offered to others. The object itself still is.
            return null;
        }
    }

    private static string[] ToArray(StringCollection files)
    {
        string[] result = new string[files.Count];
        files.CopyTo(result, 0);
        return result;
    }

    private static byte[] EncodePng(BitmapSource image)
    {
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(image));
        using var stream = new MemoryStream();
        encoder.Save(stream);
        return stream.ToArray();
    }

    private static byte[]? ReadAll(Stream stream)
    {
        if (!stream.CanSeek)
        {
            return null;
        }

        long position = stream.Position;
        try
        {
            stream.Position = 0;
            using var result = new MemoryStream();
            stream.CopyTo(result);
            return result.ToArray();
        }
        finally
        {
            stream.Position = position;
        }
    }
}

/// <summary>What another program copied. Each format is fetched when it is asked for.</summary>
internal sealed class PortableSystemDataObject(IPortableClipboardData data) : ITypedDataObject
{
    public string[] GetFormats() => [.. data.Formats];

    public string[] GetFormats(bool autoConvert) => GetFormats();

    public bool GetDataPresent(string format)
    {
        ArgumentException.ThrowIfNullOrEmpty(format);
        foreach (string present in data.Formats)
        {
            if (present == ToWindows(format))
            {
                return true;
            }
        }

        return false;
    }

    public bool GetDataPresent(string format, bool autoConvert) => GetDataPresent(format);

    public bool GetDataPresent(Type format)
    {
        ArgumentNullException.ThrowIfNull(format);
        return GetDataPresent(format.FullName ?? format.Name);
    }

    public object? GetData(string format)
    {
        if (!GetDataPresent(format))
        {
            return null;
        }

        format = ToWindows(format);
        return data.GetData(format) switch
        {
            byte[] image when format == DataFormats.Bitmap => DecodePng(image),
            byte[] bytes => new MemoryStream(bytes),
            var other => other,
        };
    }

    public object? GetData(string format, bool autoConvert) => GetData(format);

    public object? GetData(Type format)
    {
        ArgumentNullException.ThrowIfNull(format);
        return GetData(format.FullName ?? format.Name);
    }

    public bool TryGetData<T>([NotNullWhen(true), MaybeNullWhen(false)] out T data) =>
        TryGetData(typeof(T).FullName ?? typeof(T).Name, out data);

    public bool TryGetData<T>(string format, [NotNullWhen(true), MaybeNullWhen(false)] out T data)
    {
        if (GetData(format) is T typed)
        {
            data = typed;
            return true;
        }

        data = default;
        return false;
    }

    public bool TryGetData<T>(string format, bool autoConvert, [NotNullWhen(true), MaybeNullWhen(false)] out T data) =>
        TryGetData(format, out data);

    public bool TryGetData<T>(
        string format, Func<TypeName, Type?> resolver, bool autoConvert, [NotNullWhen(true), MaybeNullWhen(false)] out T data)
    {
        ArgumentNullException.ThrowIfNull(resolver);
        return TryGetData(format, out data);
    }

    public void SetData(object? data) => throw IsReadOnly();

    public void SetData(string format, object? data) => throw IsReadOnly();

    public void SetData(Type format, object? data) => throw IsReadOnly();

    public void SetData(string format, object? data, bool autoConvert) => throw IsReadOnly();

    private static InvalidOperationException IsReadOnly() =>
        new("What another program copied cannot be changed. Put a new data object on the clipboard.");

    private static string ToWindows(string format) =>
        format == typeof(BitmapSource).FullName ? DataFormats.Bitmap : format;

    private static BitmapSource? DecodePng(byte[] image)
    {
        try
        {
            using var stream = new MemoryStream(image);
            BitmapFrame frame = BitmapFrame.Create(stream, BitmapCreateOptions.None, BitmapCacheOption.OnLoad);
            frame.Freeze();
            return frame;
        }
        catch (Exception e) when (e is NotSupportedException or FileFormatException or IOException)
        {
            return null;
        }
    }
}
