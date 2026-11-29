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
