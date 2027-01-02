// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using System.Collections.Generic;
using LibreWinForms.Platform;
using ProGPU.Wpf.Interop;

using SD = System.Drawing;
using SW = System.Windows;
using SWI = System.Windows.Input;
using SWM = System.Windows.Media;

namespace System.Windows.Forms.Integration
{
    // The drop-downs, menus and tool tips of the content. Each has a window of Windows Forms that belongs to the form, as the
    // form's own menus have, so that one loop serves all. They are opaque: WPF leaves out its shadows and fades for them.
    public partial class ElementHost
    {
        private static IDisposable s_popupService;

        private readonly List<HostedPopup> _popups = new();
        private Form _popupForm;

        private static void RegisterPopupService() =>
            s_popupService ??= PortableWpfServiceRegistry.RegisterPopupService(new HostedPopups());

        private void AddPopup(HostedPopup popup)
        {
            _popups.Add(popup);
            if (_popupForm is null && FindForm() is { } form)
            {
                _popupForm = form;
                form.Deactivate += OnPopupFormLeft;
                form.LocationChanged += OnPopupFormLeft;
            }
        }

        private void RemovePopup(HostedPopup popup)
        {
            _popups.Remove(popup);
            if (_popups.Count == 0 && _popupForm is not null)
            {
                _popupForm.Deactivate -= OnPopupFormLeft;
                _popupForm.LocationChanged -= OnPopupFormLeft;
                _popupForm = null;
            }
        }

        private void DisposePopups()
        {
            foreach (HostedPopup popup in _popups.ToArray())
            {
                popup.Dispose();
            }
        }

        // Another window was clicked, or the title bar: on Windows both take the mouse capture away.
        private void OnPopupFormLeft(object sender, EventArgs e) => LeavePopups();

        private void LeavePopups()
        {
            ReleaseContentCapture();
            _source?.NotifyPopupOwnerDeactivated();
        }

        #region Capture

        private bool _isCaptureChanging;

        // Whether an element of the content or of one of its popups has the mouse.
        private bool HasContentCapture
        {
            get
            {
                if (_source is { HasMouseCapture: true })
                {
                    return true;
                }

                foreach (HostedPopup popup in _popups)
                {
                    if (popup.Source.HasMouseCapture)
                    {
                        return true;
                    }
                }

                return false;
            }
        }

        // An open menu or drop-down captures the mouse without a button held: a press elsewhere in the form has to come here.
        private void UpdateCapture()
        {
            if (_isCaptureChanging || !IsHandleCreated || Capture == HasContentCapture)
            {
                return;
            }

            _isCaptureChanging = true;
            try
            {
                Capture = !Capture;
            }
            finally
            {
                _isCaptureChanging = false;
            }
        }

        private void ReleaseContentCapture()
        {
            if (HasContentCapture)
            {
                SWI.Mouse.Capture(null);
            }
        }

        /// <internalonly/>
        protected override void OnMouseCaptureChanged(EventArgs e)
        {
            base.OnMouseCaptureChanged(e);
            if (!Capture && !_isCaptureChanging)
            {
                ReleaseContentCapture();
            }
        }

        // Windows Forms ends its capture with the button, WPF not always: only one taken since the button went up stays.
        private void KeepCapture()
        {
            if (HasContentCapture)
            {
                _isCaptureChanging = true;
                try
                {
                    Capture = false;
                    Capture = true;
                }
                finally
                {
                    _isCaptureChanging = false;
                }
            }
        }
        #endregion Capture

        /// <summary>Gives the popups of the content of every host their windows.</summary>
        private sealed class HostedPopups : IPortablePopupServiceRegistrar
        {
            public PortableWpfServiceKey ServiceKey => PortableWpfServiceKey.PresentationFramework;

            public bool TryCreatePopup(PortablePopupCreateRequest request, out object presentationSource)
            {
                presentationSource = null;
                if (request.OwnerPresentationSource is null)
                {
                    return false;
                }

                ElementHost host = s_shownHosts?.Find(shown => ReferenceEquals(shown._source, request.OwnerPresentationSource)
                    || ReferenceEquals(shown._source.HwndSource, request.OwnerPresentationSource));
                if (host?.FindFormWindow() is not { } owner)
                {
                    return false;
                }

                HostedPopup popup = new(host, owner, request);
                host.AddPopup(popup);
                presentationSource = popup.Source;
                return true;
            }

            public bool TrySetPopupPosition(object presentationSource, int x, int y)
            {
                HostedPopup popup = Find(presentationSource);
                popup?.SetPosition(x, y);
                return popup is not null;
            }

            public bool TrySetPopupSize(object presentationSource, int width, int height)
            {
                HostedPopup popup = Find(presentationSource);
                popup?.SetSize(width, height);
                return popup is not null;
            }

            public bool TryShowPopup(object presentationSource)
            {
                HostedPopup popup = Find(presentationSource);
                popup?.Show();
                return popup is not null;
            }

            public bool TryHidePopup(object presentationSource)
            {
                HostedPopup popup = Find(presentationSource);
                popup?.Hide();
                return popup is not null;
            }

            // The window gets its input as long as it is shown; WPF asks for no other for an opaque popup.
            public bool TrySetPopupHitTestable(object presentationSource, bool hitTestable) => Find(presentationSource) is not null;

            public bool TryGetPopupPlacementBounds(object presentationSource, PortableRect targetBounds, out PortablePopupPlacementBounds bounds)
            {
                bounds = default;
                if (Find(presentationSource) is not { } popup)
                {
                    return false;
                }

                bounds = popup.GetPlacementBounds(targetBounds);
                return true;
            }

            public bool TryDestroyPopup(object presentationSource)
            {
                HostedPopup popup = Find(presentationSource);
                popup?.Dispose();
                return popup is not null;
            }

            public void Clear()
            {
                if (s_shownHosts is not null)
                {
                    foreach (ElementHost host in s_shownHosts.ToArray())
                    {
                        host.DisposePopups();
                    }
                }
            }

            private static HostedPopup Find(object presentationSource)
            {
                if (s_shownHosts is not null)
                {
                    foreach (ElementHost host in s_shownHosts)
                    {
                        if (host._popups.Find(popup => ReferenceEquals(popup.Source, presentationSource)) is { } found)
                        {
                            return found;
                        }
                    }
                }

                return null;
            }
        }

        /// <summary>One popup: its presentation source and its window. Places and sizes of the window are in pixels of the form.</summary>
        private sealed class HostedPopup : ILibreWindowEvents, IDisposable
        {
            private readonly ElementHost _host;
            private readonly ILibreWindow _window;
            private readonly double _scale;
            private ContentPainter _painter;
            private LibreRectangle _bounds;
            private bool _isDisposed;

            internal HostedPopup(ElementHost host, ILibreWindow owner, PortablePopupCreateRequest request)
            {
                _host = host;
                _scale = host.DpiScale;
                _bounds = new LibreRectangle(ToPixels(request.PopupScreenDeviceX), ToPixels(request.PopupScreenDeviceY), 1, 1);
                Source = new SW.PortablePresentationSource(_scale, _scale) { HasOpaquePopups = true };
                try
                {
                    _window = LibrePlatform.Current.Windows.Create(
                        new LibreWindowCreateOptions(
                            string.Empty,
                            _bounds,
                            LibreWindowOptions.Popup | LibreWindowOptions.ToolWindow | (owner.TopMost ? LibreWindowOptions.TopMost : LibreWindowOptions.None),
                            owner.Handle,
                            owner.CoordinateMode,
                            owner.DpiScale,
                            ShowInTaskbar: false,
                            CanMinimize: false,
                            CanMaximize: false,
                            CanClose: false),
                        this);
                }
                catch
                {
                    Source.Dispose();
                    throw;
                }

                Source.RenderRequested += OnRenderRequested;
                Source.CursorRequested += OnCursorRequested;
                Source.KeyboardFocusRequested = host.RequestKeyboard;
                Source.MouseCaptureChanged = host.UpdateCapture;
                Place();
            }

            internal SW.PortablePresentationSource Source { get; }

            /// <summary>Asks for a painting when something in the popup has changed since the last one.</summary>
            internal void RequestChanged()
            {
                if (Source.RootVisual is { } root && _painter.TakeChanges(root))
                {
                    OnRenderRequested(this, EventArgs.Empty);
                }
            }

            internal void OnRenderRequested(object sender, EventArgs e)
            {
                if (!_isDisposed && !_painter.IsPainting && _window.Visible)
                {
                    LibrePlatform.Current.Painting.InvalidateAll(_window.Handle);
                }
            }

            private void OnCursorRequested(object sender, EventArgs e) =>
                _window.SetCursor(Enum.TryParse(Source.RequestedCursor?.ToString(), out LibreCursorShape shape) ? shape : LibreCursorShape.Arrow);

            // WPF scales a place on the screen once more for its hosts.
            private int ToPixels(int screenDevice) => (int)Math.Round(screenDevice / _scale);

            internal void SetPosition(int x, int y)
            {
                _bounds = _bounds with { X = ToPixels(x), Y = ToPixels(y) };
                Place();
            }

            internal void SetSize(int width, int height)
            {
                _bounds = _bounds with { Width = Math.Max(1, (int)Math.Ceiling(width * _scale)), Height = Math.Max(1, (int)Math.Ceiling(height * _scale)) };
                Place();
                OnRenderRequested(this, EventArgs.Empty);
            }

            private void Place()
            {
                ((IPortableDesktopGeometryHost)Source).SetDesktopTransform(new PortableDesktopTransform(_bounds.X, _bounds.Y, _scale, _scale));
                if (!_isDisposed && _window.Bounds != _bounds)
                {
                    _window.Bounds = _bounds;
                }
            }

            internal PortablePopupPlacementBounds GetPlacementBounds(PortableRect target)
            {
                SD.Rectangle place = SD.Rectangle.FromLTRB((int)Math.Floor(target.X), (int)Math.Floor(target.Y),
                    (int)Math.Ceiling(target.X + target.Width), (int)Math.Ceiling(target.Y + target.Height));
                Screen screen = Screen.FromRectangle(place);
                // Wayland does not tell where the form is on the screen, and keeps the popup on it.
                bool isPlacedBySystem = _window is ILibrePopupPlacementWindow placement
                    && placement.TrySetPlacementTarget(new LibreRectangle(place.X, place.Y, place.Width, place.Height));
                return new PortablePopupPlacementBounds(
                    isPlacedBySystem ? PortablePopupPlacementBoundsKind.CompositorPlaced : PortablePopupPlacementBoundsKind.NativeScreen,
                    ToRect(screen.Bounds), ToRect(screen.WorkingArea));

                static PortableRect ToRect(SD.Rectangle area) => new(area.X, area.Y, area.Width, area.Height);
            }

            internal void Show()
            {
                if (_isDisposed || _window.Visible)
                {
                    return;
                }

                Place();
                _window.Show();
                OnRenderRequested(this, EventArgs.Empty);
            }

            internal void Hide()
            {
                if (!_isDisposed && _window.Visible)
                {
                    _window.Hide();
                }
            }

            public void Dispose()
            {
                if (_isDisposed)
                {
                    return;
                }

                _isDisposed = true;
                _host.RemovePopup(this);
                Source.MouseCaptureChanged = null;
                Source.KeyboardFocusRequested = null;
                _window.Dispose();
                Source.Dispose();
                _painter.Dispose();
                _host.UpdateCapture();
            }

            void ILibreWindowEvents.PaintRequested(ILibrePaintFrame frame)
            {
                if (_isDisposed || Source.RootVisual is not SW.UIElement root)
                {
                    return;
                }

                // A layer tells a window that keeps its drawing that this has changed.
                using ILibrePaintLayer layer = (frame as ILibreRetainedPaintFrame)?.OpenLayer(_window.Handle, frame.SurfaceBounds, frame.SurfaceBounds);
                SD.Graphics graphics = layer is null ? frame.Graphics : layer.Graphics;
                if (graphics is not null)
                {
                    graphics.Clear(SD.SystemColors.Window);
                    _painter.Paint(graphics, root, new SD.Size(frame.SurfaceBounds.Width, frame.SurfaceBounds.Height), _scale, GetPixelDensity(_window));
                }
            }

            void ILibreWindowEvents.Input(in LibreInputEvent input)
            {
                SW.PortableInputEventKind kind;
                switch (input.Kind)
                {
                    case LibreInputEventKind.PointerMove:
                        kind = SW.PortableInputEventKind.MouseMove;
                        break;
                    case LibreInputEventKind.PointerDown:
                        kind = SW.PortableInputEventKind.MouseDown;
                        break;
                    case LibreInputEventKind.PointerUp:
                        kind = SW.PortableInputEventKind.MouseUp;
                        break;
                    case LibreInputEventKind.PointerWheel:
                        kind = SW.PortableInputEventKind.MouseWheel;
                        break;
                    case LibreInputEventKind.PointerLeave:
                        LeavePointer(Source);
                        return;
                    default:
                        return; // the form has the keyboard
                }

                SW.PortableMouseButton button = input.Button switch
                {
                    LibrePointerButton.Primary => SW.PortableMouseButton.Left,
                    LibrePointerButton.Secondary => SW.PortableMouseButton.Right,
                    LibrePointerButton.Middle => SW.PortableMouseButton.Middle,
                    LibrePointerButton.XButton1 => SW.PortableMouseButton.XButton1,
                    LibrePointerButton.XButton2 => SW.PortableMouseButton.XButton2,
                    _ => SW.PortableMouseButton.None,
                };
                _host.SendMouse(Source, new SW.PortableInputEventArgs(kind, x: input.Position.X / _scale, y: input.Position.Y / _scale,
                    deltaY: input.Delta.Y / (double)SWI.Mouse.MouseWheelDeltaForOneLine, button: button, modifiers: CurrentModifiers));
            }

            void ILibreWindowEvents.BoundsChanged(LibreRectangle bounds)
            {
                // The system can have put it elsewhere. Its submenus are placed by where it is.
                if (!_isDisposed && _window is { Visible: true } && (bounds.X != _bounds.X || bounds.Y != _bounds.Y))
                {
                    _bounds = _bounds with { X = bounds.X, Y = bounds.Y };
                    ((IPortableDesktopGeometryHost)Source).SetDesktopTransform(new PortableDesktopTransform(_bounds.X, _bounds.Y, _scale, _scale));
                }
            }

            bool ILibreWindowEvents.Closing() => true;

            void ILibreWindowEvents.Closed()
            {
                // By the system or with the form: WPF has to close what it still takes for open.
                if (!_isDisposed)
                {
                    _host.LeavePopups();
                }
            }

            void ILibreWindowEvents.StateChanged(LibreWindowState state)
            {
            }

            void ILibreWindowEvents.PresentationScaleChanged(double scale)
            {
            }
        }
    }
}
