using System;
using System.Collections.Generic;
using System.Windows.Media.ProGPU.Platform.Wayland;
using Silk.NET.Windowing;

namespace System.Windows.Media.ProGPU.Platform;

public sealed class SilkNetWpfDragDropService : IWpfDragDropService
{
    public event EventHandler<WpfDragDropEventArgs>? DragDropReceived;

    public IDisposable Attach(object window)
    {
        if (window is not IWindow silkWindow)
        {
            throw new ArgumentException("Silk.NET drag/drop services require a Silk.NET window instance.", nameof(window));
        }

        return Attach(silkWindow);
    }

    public IDisposable Attach(IWindow window)
    {
        ArgumentNullException.ThrowIfNull(window);

        if (window is WaylandWindow waylandWindow)
        {
            return new WaylandSubscription(this, waylandWindow);
        }

        // On macOS the window's view takes every step of a drag, and text as well as files.
        if (OperatingSystem.IsMacOS() && window.Native?.Cocoa is { } cocoa && cocoa != 0 &&
            MacDragDestination.TryAttach(cocoa, args => OnDragDropReceived(window, args)) is { } macSubscription)
        {
            return macSubscription;
        }

        Action<string[]> fileDrop = files => OnDragDropReceived(window, CreateFileDropEvent(files));
        window.FileDrop += fileDrop;

        return new DragDropSubscription(window, fileDrop);
    }

    public static WpfDragDropEventArgs CreateFileDropEvent(IReadOnlyList<string>? files)
    {
        return new WpfDragDropEventArgs(
            WpfDragDropEventKind.Drop,
            new WpfDragDropData(files ?? Array.Empty<string>()),
            WpfDragDropEffects.Copy,
            WpfDragDropEffects.Copy,
            // GLFW does not say where, but it moves the pointer there first.
            double.NaN,
            double.NaN);
    }

    private void OnDragDropReceived(IWindow window, WpfDragDropEventArgs args)
    {
        DragDropReceived?.Invoke(window, args);
    }

    private sealed class WaylandSubscription : IDisposable
    {
        private readonly SilkNetWpfDragDropService _service;
        private readonly WaylandWindow _window;

        public WaylandSubscription(SilkNetWpfDragDropService service, WaylandWindow window)
        {
            _service = service;
            _window = window;
            _window.DragDropReceived += OnDragDropReceived;
        }

        public void Dispose() => _window.DragDropReceived -= OnDragDropReceived;

        private void OnDragDropReceived(WpfDragDropEventArgs args) => _service.OnDragDropReceived(_window, args);
    }

    private sealed class DragDropSubscription : IDisposable
    {
        private readonly IWindow _window;
        private readonly Action<string[]> _fileDrop;
        private bool _isDisposed;

        public DragDropSubscription(IWindow window, Action<string[]> fileDrop)
        {
            _window = window;
            _fileDrop = fileDrop;
        }

        public void Dispose()
        {
            if (_isDisposed)
            {
                return;
            }

            _window.FileDrop -= _fileDrop;
            _isDisposed = true;
        }
    }
}
