using System;
using System.Collections.Generic;
using System.Threading;
using global::ProGPU.Wayland;
using LeXtudio.UI.Hosting;
using Silk.NET.Windowing;

namespace System.Windows.Media.ProGPU.Platform;

public sealed class SilkNetWpfDragDropService : IWpfDragDropService
{
    private readonly IWpfDispatcherService? _dispatcher;

    /// <param name="dispatcher">Brings what X11 tells to the windows' thread. Without it they learn there of dropped files only.</param>
    public SilkNetWpfDragDropService(IWpfDispatcherService? dispatcher = null) => _dispatcher = dispatcher;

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

        IDisposable? steps = AttachToSystem(window);
        if (steps != null)
        {
            return steps;
        }

        // What is left tells of dropped files only.
        Action<string[]> fileDrop = files => OnDragDropReceived(window, CreateFileDropEvent(files));
        window.FileDrop += fileDrop;

        return new DragDropSubscription(window, fileDrop, steps);
    }

    private IDisposable? AttachToSystem(IWindow window)
    {
        nint native = 0;
        nint display = 0;
        if (window.Native?.Cocoa is { } cocoa)
        {
            native = cocoa;
        }
        else if (window.Native?.Win32 is { } win32)
        {
            native = win32.Hwnd;
        }
        else if (window.Native?.X11 is { } x11 && _dispatcher != null)
        {
            ClipboardHost.UseX11Windows();
            (native, display) = ((nint)x11.Window, x11.Display);
        }

        return DragDropHost.Attach(native, Post, step => OnSystemDrop(window, step), display);
    }

    private void Post(Action action) => _dispatcher!.Post(() =>
    {
        // A drop may open a dialog, during which this queue stands still, and WPF's does not.
        if (SynchronizationContext.Current is { } context)
        {
            context.Post(static state => ((Action)state!)(), action);
        }
        else
        {
            action();
        }
    });

    private void OnSystemDrop(IWindow window, DropEventArgs step) =>
        step.Effect = OnSystemDrop(window, step.Step, step.Data, step.Allowed, step.X, step.Y);

    private DropEffects OnSystemDrop(IWindow window, DropStep step, ClipboardData data, DropEffects allowed, double x, double y)
    {
        var args = new WpfDragDropEventArgs(
            step switch
            {
                DropStep.Enter => WpfDragDropEventKind.DragEnter,
                DropStep.Over => WpfDragDropEventKind.DragOver,
                DropStep.Leave => WpfDragDropEventKind.DragLeave,
                _ => WpfDragDropEventKind.Drop,
            },
            DesktopWpfClipboard.ToPortable(data),
            (WpfDragDropEffects)allowed,
            WpfDragDropEffects.None,
            x,
            y);
        OnDragDropReceived(window, args);
        return (DropEffects)args.AcceptedEffect;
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

        private void OnDragDropReceived(WaylandDropEventArgs step) =>
            step.Effect = _service.OnSystemDrop(_window, step.Step, step.Data, step.Allowed, step.X, step.Y);
    }

    private sealed class DragDropSubscription : IDisposable
    {
        private readonly IWindow _window;
        private readonly Action<string[]> _fileDrop;
        private readonly IDisposable? _steps;
        private bool _isDisposed;

        public DragDropSubscription(IWindow window, Action<string[]> fileDrop, IDisposable? steps)
        {
            _steps = steps;
            _window = window;
            _fileDrop = fileDrop;
        }

        public void Dispose()
        {
            if (_isDisposed)
            {
                return;
            }

            _steps?.Dispose();
            _window.FileDrop -= _fileDrop;
            _isDisposed = true;
        }
    }
}
