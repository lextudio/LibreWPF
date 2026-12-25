// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using System.Collections.Specialized;
using System.IO;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using ProGPU.Wpf.Interop;

namespace System.Windows;

[Collection("Sequential")]
public class PortableClipboardServiceTests
{
    [Fact]
    public void ClearKeepsManagedStateAuthoritativeOverStaleNativeText()
    {
        if (!PortableClipboardService.IsEnabled)
        {
            return;
        }

        string? nativeText = "native text";
        using var registration = PortableClipboardService.Register(
            () => nativeText,
            text => nativeText = text);

        Clipboard.Clear();
        nativeText = "stale native text";

        PortableClipboardService.TryGetDataObject(out IDataObject? dataObject).Should().BeTrue();
        dataObject.Should().BeNull();
        Clipboard.ContainsText().Should().BeFalse();
        Clipboard.GetText().Should().BeEmpty();
    }

    [Fact]
    public void SetFileDropListClearsNativeTextMirror()
    {
        if (!PortableClipboardService.IsEnabled)
        {
            return;
        }

        string? nativeText = "native text";
        var writes = new List<string?>();
        using var registration = PortableClipboardService.Register(
            () => nativeText,
            text =>
            {
                writes.Add(text);
                nativeText = text;
            });
        var fileDropList = new StringCollection
        {
            "/tmp/portable-alpha.txt",
            "/tmp/portable-beta.txt"
        };

        PortableClipboardService.TrySetFileDropList(fileDropList).Should().BeTrue();

        writes.Should().ContainSingle().Which.Should().BeNull();
        Clipboard.ContainsText().Should().BeFalse();
        Clipboard.GetText().Should().BeEmpty();
        Clipboard.ContainsFileDropList().Should().BeTrue();
        var roundTripFileDropList = Clipboard.GetFileDropList();
        roundTripFileDropList.Count.Should().Be(2);
        roundTripFileDropList[0].Should().Be("/tmp/portable-alpha.txt");
        roundTripFileDropList[1].Should().Be("/tmp/portable-beta.txt");
    }

    [Fact]
    public void DataObjectComesBackOnlyWhileItIsOnTheClipboard()
    {
        if (!PortableClipboardService.IsEnabled)
        {
            return;
        }

        var system = new FakeClipboard();
        using var registration = new Registration(system);
        var dataObject = new DataObject();
        object custom = new();
        dataObject.SetData("Custom", custom);
        dataObject.SetText("mine");

        Clipboard.SetDataObject(dataObject);

        Clipboard.IsCurrent(dataObject).Should().BeTrue();
        Clipboard.GetData("Custom").Should().BeSameAs(custom);

        // Another program copies the same text.
        system.Data = new FakeData(new() { [DataFormats.UnicodeText] = "mine" });

        Clipboard.IsCurrent(dataObject).Should().BeFalse();
        Clipboard.GetText().Should().Be("mine");
        Clipboard.ContainsData("Custom").Should().BeFalse();

        Clipboard.Clear();
        system.Data.Should().BeNull();
        Clipboard.ContainsText().Should().BeFalse();
    }

    [Fact]
    public void ImagesFilesAndStreamsHaveAFormForOtherPrograms()
    {
        if (!PortableClipboardService.IsEnabled)
        {
            return;
        }

        var system = new FakeClipboard();
        using var registration = new Registration(system);
        byte[] pixels = [10, 20, 250, 255, 30, 40, 50, 255];
        var dataObject = new DataObject();
        dataObject.SetImage(BitmapSource.Create(2, 1, 96, 96, PixelFormats.Bgra32, null, pixels, 8));
        dataObject.SetFileDropList(["/tmp/a", "/tmp/b"]);
        var stream = new MemoryStream([1, 2, 3]) { Position = 2 };
        dataObject.SetData("Bytes", stream);

        Clipboard.SetDataObject(dataObject);

        IPortableClipboardData copied = system.Data!;
        copied.GetData(DataFormats.FileDrop).Should().BeEquivalentTo(new[] { "/tmp/a", "/tmp/b" });
        copied.GetData("Bytes").Should().BeEquivalentTo(new byte[] { 1, 2, 3 });
        stream.Position.Should().Be(2);
        byte[] png = copied.GetData(DataFormats.Bitmap).Should().BeOfType<byte[]>().Subject;

        // The same comes back from another program.
        system.Data = new FakeData(new()
        {
            [DataFormats.Bitmap] = png, [DataFormats.FileDrop] = new[] { "/tmp/a" }, ["Bytes"] = new byte[] { 4 },
        });

        BitmapSource image = Clipboard.GetImage();
        byte[] read = new byte[8];
        new FormatConvertedBitmap(image, PixelFormats.Bgra32, null, 0).CopyPixels(read, 8, 0);
        read.Should().Equal(pixels);
        Clipboard.GetFileDropList().Count.Should().Be(1);
        ((MemoryStream)Clipboard.GetData("Bytes")).ToArray().Should().Equal(4);
        Clipboard.GetDataObject()!.Invoking(static data => data.SetData("x", "y")).Should().Throw<InvalidOperationException>();
    }

    private sealed class Registration : IDisposable
    {
        internal Registration(IPortableClipboard clipboard) => PortableClipboardService.TryRegister(clipboard);

        public void Dispose() => PortableClipboardService.TryRegister(null);
    }

    private sealed class FakeClipboard : IPortableClipboard
    {
        internal IPortableClipboardData? Data { get; set; }

        public IPortableClipboardData? GetData() => Data;

        public void SetData(IPortableClipboardData? data) => Data = data;
    }

    private sealed class FakeData(Dictionary<string, object> data) : IPortableClipboardData
    {
        public IReadOnlyList<string> Formats => [.. data.Keys];

        public object? GetData(string format) => data.GetValueOrDefault(format);
    }
}
