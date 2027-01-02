// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using System.Collections.Generic;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using LibreWinForms.Platform;

namespace System.Windows.Forms.Integration
{
    // Menus of the hosted controls. They have no form that could own a window of theirs, so each is shown in a WPF Popup,
    // which knows on every system how to belong to the WPF window, where to go and how to stay above it.
    public partial class WindowsFormsHost
    {
        private int _openMenus;
        private Window _menuWindow;
        private UIElement _menuRoot;
        private TitleBarClicks _titleBarClicks;

        private bool HasOpenMenu => _openMenus > 0;

        private void OnMenuShown()
        {
            if (_openMenus++ > 0)
            {
                return;
            }

            _menuWindow = Window.GetWindow(this);
            if (_menuWindow != null)
            {
                _menuWindow.Deactivated += OnMenuWindowChanged;
                _menuWindow.LocationChanged += OnMenuWindowChanged;
            }

            _menuRoot = PresentationSource.FromVisual(this)?.RootVisual as UIElement;
            _menuRoot?.AddHandler(PreviewMouseDownEvent, new MouseButtonEventHandler(OnMenuRootMouseDown), handledEventsToo: true);
            if (OperatingSystem.IsWindows())
            {
                _titleBarClicks = new TitleBarClicks(this);
            }
        }

        private void OnMenuHidden()
        {
            if (--_openMenus > 0)
            {
                return;
            }

            if (_menuWindow != null)
            {
                _menuWindow.Deactivated -= OnMenuWindowChanged;
                _menuWindow.LocationChanged -= OnMenuWindowChanged;
                _menuWindow = null;
            }

            _menuRoot?.RemoveHandler(PreviewMouseDownEvent, new MouseButtonEventHandler(OnMenuRootMouseDown));
            _menuRoot = null;
            _titleBarClicks?.Dispose();
            _titleBarClicks = null;
        }

        private void OnMenuWindowChanged(object sender, EventArgs e) => LibreControlHosting.CloseMenus(_hostContainerInternal);

        // A press on a hosted control goes to Windows Forms, which closes its menus itself.
        private void OnMenuRootMouseDown(object sender, MouseButtonEventArgs e)
        {
            if (!IsMouseOver)
            {
                LibreControlHosting.CloseMenus(_hostContainerInternal);
            }
        }

        private sealed class HostedMenus : ILibreControlHost
        {
            private readonly WindowsFormsHost _host;

            internal HostedMenus(WindowsFormsHost host)
            {
                _host = host;
            }

            public LibrePoint ScreenOrigin => _host.ToTreePixels(_host);

            public LibreRectangle GetWorkArea(LibreRectangle bounds)
            {
                DpiScale dpi = _host.GetDpi();
                double scaleX = _host.VisualPixelsPerUnitX / dpi.DpiScaleX;
                double scaleY = _host.VisualPixelsPerUnitY / dpi.DpiScaleY;
                foreach (LibreMonitor monitor in LibrePlatform.Current.Monitors.GetMonitors())
                {
                    if (monitor.NativeCoordinateScale is null)
                    {
                        continue;
                    }

                    LibreMonitor pixels = LibreMonitorCoordinates.ToManaged(monitor, LibreWindowCoordinateMode.DevicePixels);
                    if (Scale(pixels.Bounds).Contains(new Point(bounds.X, bounds.Y)))
                    {
                        Rect area = Scale(pixels.WorkArea);
                        return new LibreRectangle((int)area.X, (int)area.Y, (int)area.Width, (int)area.Height);
                    }
                }

                // Not known, as on Wayland: the popup finds its place itself.
                return default;

                Rect Scale(LibreRectangle area) => new Rect(area.X * scaleX, area.Y * scaleY, area.Width * scaleX, area.Height * scaleY);
            }

            public ILibreWindow CreatePopup(Control popup, in LibreWindowCreateOptions options, ILibreWindowEvents events) =>
                new HostedMenuWindow(_host, popup, options, events);

            public void RequestFocus() => _host.Focus();
        }

        // The place of an element on the screen in the pixels of the hosted tree.
        private LibrePoint ToTreePixels(UIElement element)
        {
            if (PresentationSource.FromVisual(element) == null)
            {
                return default;
            }

            Point screen = element.PointToScreen(default);
            DpiScale dpi = GetDpi();
            return new LibrePoint(
                (int)Math.Round(screen.X / dpi.DpiScaleX * VisualPixelsPerUnitX),
                (int)Math.Round(screen.Y / dpi.DpiScaleY * VisualPixelsPerUnitY));
        }

        /// <summary>The WPF popup of one menu, as the window that Windows Forms asks for.</summary>
        private sealed class HostedMenuWindow : ILibreWindow
        {
            private readonly WindowsFormsHost _host;
            private readonly ILibreWindowEvents _events;
            private readonly Popup _popup;
            private readonly HostedMenuSurface _surface;
            private LibreRectangle _bounds;
            private bool _disposed;

            internal HostedMenuWindow(WindowsFormsHost host, Control menu, in LibreWindowCreateOptions options, ILibreWindowEvents events)
            {
                _host = host;
                _events = events;
                _bounds = options.Bounds;
                CoordinateMode = options.CoordinateMode;
                DpiScale = options.InitialDpiScale;
                Title = options.Title;
                _surface = new HostedMenuSurface(host, menu, events);
                _popup = new Popup
                {
                    PlacementTarget = host,
                    Placement = PlacementMode.Relative,
                    StaysOpen = true, // Windows Forms decides when a menu closes
                    Focusable = false,
                    Child = _surface,
                };
                Handle = LibrePlatform.Current.Handles.Allocate(this, LibreHandleKind.Window);
                Place();
            }

            public LibreHandle Handle { get; }

            public string Title { get; set; }

            public LibreHandle Owner { get; set; }

            public LibreRectangle Bounds
            {
                get => _bounds;
                set
                {
                    if (value != _bounds)
                    {
                        _bounds = value;
                        Place();
                        ReportPlace();
                    }
                }
            }

            public LibreWindowState State { get; set; }

            public bool Visible => _popup.IsOpen;

            public bool Enabled
            {
                get => _surface.IsEnabled;
                set => _surface.IsEnabled = value;
            }

            public bool TopMost { get; set; }

            public LibreWindowBorder Border { get; set; } = LibreWindowBorder.Hidden;

            public bool ShowInTaskbar { get; set; }

            public bool CanMinimize { get; set; }

            public bool CanMaximize { get; set; }

            public bool CanClose { get; set; }

            public double Opacity
            {
                get => _surface.Opacity;
                set => _surface.Opacity = value;
            }

            public LibreWindowCoordinateMode CoordinateMode { get; }

            public double FramebufferScale => DpiScale;

            public double DpiScale { get; }

            public void SetZOrder(LibreWindowZOrder value)
            {
            }

            public void SetCursor(LibreCursorShape shape)
            {
            }

            public void SetCursorVisible(bool visible)
            {
            }

            public void SetSizeConstraints(LibreSize minimum, LibreSize maximum)
            {
            }

            public void SetIcons(IReadOnlyList<LibreWindowIcon> icons)
            {
            }

            public void Show()
            {
                if (_disposed || _popup.IsOpen)
                {
                    return;
                }

                Place();
                _host.OnMenuShown();
                _popup.IsOpen = true;
                ReportPlace();
            }

            public void Hide()
            {
                if (_popup.IsOpen)
                {
                    _popup.IsOpen = false;
                    _surface.Release();
                    _host.OnMenuHidden();
                }
            }

            public void Activate()
            {
            }

            public void PresentPendingPaint()
            {
            }

            public void Close()
            {
                if (!_disposed && _events.Closing())
                {
                    Dispose();
                }
            }

            public void Dispose()
            {
                if (_disposed)
                {
                    return;
                }

                _disposed = true;
                Hide();
                _popup.Child = null;
                _surface.Detach();
                LibrePlatform.Current.Handles.Release(Handle);
                _events.Closed();
            }

            private void Place()
            {
                LibrePoint origin = _host.ToTreePixels(_host);
                _popup.HorizontalOffset = (_bounds.X - origin.X) / _host.VisualPixelsPerUnitX;
                _popup.VerticalOffset = (_bounds.Y - origin.Y) / _host.VisualPixelsPerUnitY;
                _surface.Width = _bounds.Width / _host.VisualPixelsPerUnitX;
                _surface.Height = _bounds.Height / _host.VisualPixelsPerUnitY;
            }

            // WPF moves a popup that would leave the screen. A submenu needs the place the menu really has.
            private void ReportPlace()
            {
                if (!_popup.IsOpen || PresentationSource.FromVisual(_surface) == null)
                {
                    return;
                }

                LibrePoint place = _host.ToTreePixels(_surface);
                if (Math.Abs(place.X - _bounds.X) > 1 || Math.Abs(place.Y - _bounds.Y) > 1)
                {
                    _bounds = new LibreRectangle(place.X, place.Y, _bounds.Width, _bounds.Height);
                    _events.BoundsChanged(_bounds);
                }
            }
        }

        /// <summary>What a menu looks like, and its mouse. The keyboard stays with the host.</summary>
        private sealed class HostedMenuSurface : FrameworkElement
        {
            private readonly WindowsFormsHost _host;
            private readonly Control _menu;
            private readonly ILibreWindowEvents _events;
            private readonly HostedTreePainter _painter;
            private int _repaintPending;

            internal HostedMenuSurface(WindowsFormsHost host, Control menu, ILibreWindowEvents events)
            {
                _host = host;
                _menu = menu;
                _events = events;
                _painter = new HostedTreePainter(menu);
                Cursor = System.Windows.Input.Cursors.Arrow;
                LibreControlHosting.SetInvalidated(menu, OnInvalidated);
            }

            internal void Release() => _painter.Release();

            internal void Detach()
            {
                LibreControlHosting.SetInvalidated(_menu, null);
                _painter.Release();
            }

            private void OnInvalidated()
            {
                if (System.Threading.Interlocked.Exchange(ref _repaintPending, 1) == 0)
                {
                    Dispatcher.BeginInvoke(_painter.RepaintPriority, new Action(() =>
                    {
                        System.Threading.Volatile.Write(ref _repaintPending, 0);
                        InvalidateVisual();
                    }));
                }
            }

            protected override void OnRender(DrawingContext drawingContext)
            {
                // Also the region that gets the mouse.
                drawingContext.DrawRectangle(System.Windows.Media.Brushes.Transparent, null, new Rect(RenderSize));
                _painter.Paint(drawingContext, RenderSize, _host.VisualPixelsPerUnitX, _host.VisualPixelsPerUnitY);
            }

            protected override void OnMouseDown(MouseButtonEventArgs e)
            {
                base.OnMouseDown(e);
                Send(LibreInputEventKind.PointerDown, e, ToLibreButton(e.ChangedButton));
                e.Handled = true;
            }

            protected override void OnMouseUp(MouseButtonEventArgs e)
            {
                base.OnMouseUp(e);
                Send(LibreInputEventKind.PointerUp, e, ToLibreButton(e.ChangedButton));
                e.Handled = true;
            }

            protected override void OnMouseMove(System.Windows.Input.MouseEventArgs e)
            {
                base.OnMouseMove(e);
                Send(LibreInputEventKind.PointerMove, e, LibrePointerButton.None);
            }

            protected override void OnMouseLeave(System.Windows.Input.MouseEventArgs e)
            {
                base.OnMouseLeave(e);
                Send(LibreInputEventKind.PointerLeave, e, LibrePointerButton.None);
            }

            // A drop-down list scrolls with the wheel. The position is sent as for a button.
            protected override void OnMouseWheel(MouseWheelEventArgs e)
            {
                base.OnMouseWheel(e);
                if (e.Delta != 0)
                {
                    Send(LibreInputEventKind.PointerWheel, e, LibrePointerButton.None, e.Delta);
                }

                e.Handled = true;
            }

            private void Send(LibreInputEventKind kind, System.Windows.Input.MouseEventArgs e, LibrePointerButton button, int wheel = 0)
            {
                Point position = e.GetPosition(this);
                _events.Input(WithClickCount(new LibreInputEvent(
                    kind,
                    Environment.TickCount64,
                    CurrentModifiers(),
                    default,
                    null,
                    new LibrePoint(
                        Convert.ToBoundedInt(position.X * _host.VisualPixelsPerUnitX),
                        Convert.ToBoundedInt(position.Y * _host.VisualPixelsPerUnitY)),
                    new LibrePoint(0, wheel),
                    button), e));
            }
        }
    }
}
