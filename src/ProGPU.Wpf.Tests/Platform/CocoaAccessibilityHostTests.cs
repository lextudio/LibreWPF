using System.Windows.Media.ProGPU.Platform;
using ProGPU.Backend;
using ProGPU.Wpf.Interop;
using Xunit;

namespace ProGPU.Wpf.Tests.Platform;

public sealed class CocoaAccessibilityHostTests
{
    [Fact]
    public void AttachmentDisposeIsIdempotentAndStaleTokensAreIgnored()
    {
        var handle = new NativeWindowHandle(NativeWindowKind.Cocoa, 1, 0, "NSWindow");
        var attachment = new CocoaAccessibilityAttachment(handle, 42);

        attachment.Dispose();
        attachment.Dispose();

        // No bridge was ever registered for this handle, so no detach occurs; the point is
        // that disposal is safe and token-checked rather than keyed on the raw handle.
        Assert.False(CocoaAccessibilityHost.Detach(handle, 42));
        Assert.False(CocoaAccessibilityHost.IsAttached(handle));
    }

    [Fact]
    public void ContextMenuRoleIsMapped()
    {
        using var bridge = new CocoaAccessibilityBridge(
            NativeWindowHandle.Empty, new MenuSource(), attachmentToken: 5);
        Assert.Equal(CocoaAccessibilityRole.Menu, bridge.CreateNodes()[0].Role);
    }

    [Fact]
    public void TitleChangeAndLabelledByAreMapped()
    {
        Assert.Equal(CocoaAccessibilityNotification.TitleChanged,
            CocoaAccessibilityBridge.MapNotification(PortableAccessibilityNotification.TitleChanged));

        var source = new ComboBoxSource(isEditable: false) { LabelledBy = "ax9" };
        using var bridge = new CocoaAccessibilityBridge(
            NativeWindowHandle.Empty, source, attachmentToken: 3);
        Assert.Equal("ax9", bridge.CreateNodes()[0].LabelledBy);
    }

    [Fact]
    public void ComboBoxRoleHonoursEditability()
    {
        using var readOnly = new CocoaAccessibilityBridge(
            NativeWindowHandle.Empty, new ComboBoxSource(isEditable: false), attachmentToken: 1);
        using var editable = new CocoaAccessibilityBridge(
            NativeWindowHandle.Empty, new ComboBoxSource(isEditable: true), attachmentToken: 2);

        Assert.Equal(CocoaAccessibilityRole.PopUpButton, readOnly.CreateNodes()[0].Role);
        Assert.Equal(CocoaAccessibilityRole.ComboBox, editable.CreateNodes()[0].Role);
    }

    [Fact]
    public void StaleAttachmentCannotDetachAReusedHandle()
    {
        var handle = new NativeWindowHandle(NativeWindowKind.Cocoa, 1, 0, "NSWindow");
        var first = new DisposableSource();
        var second = new DisposableSource();
        var oldBridge = new CocoaAccessibilityBridge(handle, first, attachmentToken: 1);
        var newBridge = new CocoaAccessibilityBridge(handle, second, attachmentToken: 2);
        var staleAttachment = new CocoaAccessibilityAttachment(handle, 1);

        // Window A detaches; the handle is then reused by window B.
        CocoaAccessibilityHost.SwapBridgeForTest(handle, oldBridge);
        Assert.True(CocoaAccessibilityHost.IsAttached(handle));
        Assert.True(CocoaAccessibilityHost.Detach(handle));
        Assert.True(first.Disposed);
        CocoaAccessibilityHost.SwapBridgeForTest(handle, newBridge);
        Assert.True(CocoaAccessibilityHost.IsAttached(handle));

        // Window A's stale registration must not touch window B's bridge.
        staleAttachment.Dispose();
        Assert.True(CocoaAccessibilityHost.IsAttached(handle));
        Assert.False(second.Disposed);

        Assert.Same(newBridge, CocoaAccessibilityHost.SwapBridgeForTest(handle, null));
        newBridge.Dispose();
        Assert.False(CocoaAccessibilityHost.IsAttached(handle));
        Assert.True(second.Disposed);
    }

    [Fact]
    public void ThrowingProviderIsDisposedBeforeAttachCompletes()
    {
        var source = new ThrowingSource();

        Assert.Throws<InvalidOperationException>(() =>
            CocoaAccessibilityHost.TryAttach(NativeWindowHandle.Empty, source));
        Assert.True(source.Disposed);
    }

    [Fact]
    public void OffMainThreadRejectionDisposesTheProvider()
    {
        if (!OperatingSystem.IsMacOS()) return;
        var source = new DisposableSource();
        var handle = new NativeWindowHandle(NativeWindowKind.Cocoa, 1, 0, "NSWindow");
        bool attached = true;
        var thread = new Thread(() => attached = CocoaAccessibilityHost.TryAttach(handle, source));
        thread.Start();
        thread.Join();

        Assert.False(attached);
        Assert.True(source.Disposed);
    }

    [Fact]
    public void RejectedAttachDisposesTheProvider()
    {
        var source = new DisposableSource();

        Assert.False(CocoaAccessibilityHost.IsAttached(NativeWindowHandle.Empty));
        Assert.False(CocoaAccessibilityHost.TryAttach(NativeWindowHandle.Empty, source));
        Assert.True(source.Disposed);
        Assert.False(CocoaAccessibilityHost.Detach(NativeWindowHandle.Empty));
        Assert.False(CocoaAccessibilityHost.IsAttached(NativeWindowHandle.Empty));
    }

    private sealed class MenuSource : IPortableAccessibilitySource
    {
        public long Revision => 0;
        public IReadOnlyList<PortableAccessibilityNode> CreateNodes() =>
        [
            new PortableAccessibilityNode(
                "ax1", null, PortableAccessibilityRole.Menu, "menu", null, default),
        ];
        public bool PerformPress(string id) => false;
    }

    private sealed class ComboBoxSource(bool isEditable) : IPortableAccessibilitySource
    {
        internal string? LabelledBy { get; init; }

        public long Revision => 0;

        public IReadOnlyList<PortableAccessibilityNode> CreateNodes() =>
        [
            new PortableAccessibilityNode(
                "ax1", null, PortableAccessibilityRole.ComboBox, "category", null, default,
                IsEditable: isEditable, LabelledBy: LabelledBy),
        ];

        public bool PerformPress(string id) => false;
    }

    private sealed class ThrowingSource : IPortableAccessibilitySource, IDisposable
    {
        internal bool Disposed { get; private set; }

        public long Revision => 0;

        public IReadOnlyList<PortableAccessibilityNode> CreateNodes() => [];

        public bool PerformPress(string id) => false;

        public void SetNotificationSink(Action<string, PortableAccessibilityNotification>? sink) =>
            throw new InvalidOperationException("sink rejected");

        public void Dispose() => Disposed = true;
    }

    private sealed class DisposableSource : IPortableAccessibilitySource, IDisposable
    {
        internal bool Disposed { get; private set; }

        public long Revision => 0;

        public IReadOnlyList<PortableAccessibilityNode> CreateNodes() => [];

        public bool PerformPress(string id) => false;

        public void Dispose() => Disposed = true;
    }
}
