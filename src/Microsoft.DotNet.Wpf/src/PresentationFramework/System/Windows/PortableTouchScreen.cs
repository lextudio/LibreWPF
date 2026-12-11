// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using System.Collections.Generic;
using System.Runtime.CompilerServices;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using ProGPU.Wpf.Interop;

namespace System.Windows
{
    // ---- Touch screens of portable hosts --------------------------------------------------------------------------
    // Every finger is a WPF TouchDevice, so TouchDown/TouchMove/TouchUp and the manipulation events are raised as on a
    // Windows touch screen, and a ScrollViewer whose PanningMode is not None pans, coasts and reports boundary feedback
    // through its own manipulation handling. The first finger is also the left mouse button, as Windows promotes a touch
    // to the mouse, and WPF keeps the mouse away from a touch that a manipulation takes:
    // - A touch taken by the manipulation of any element but a ScrollViewer (a pinch-zoomed picture) presses nothing; if
    //   the manipulation is cancelled, the press is replayed from where the touch began and the rest of it is the mouse.
    // - A touch in a ScrollViewer presses at once, so Buttons respond under the finger. When the ScrollViewer starts
    //   scrolling with it, the press is withdrawn without a click and the rest of the touch only scrolls. A touch that
    //   stops a coasting ScrollViewer presses nothing, as WPF completes that manipulation instead of cancelling it.
    // - A press a Thumb takes (a Slider's, a ScrollBar's) keeps the drag: the touch leaves its manipulation.
    // A desktop window lets Process run every step. The iOS and Android heads (LibreWPF.Sdk.SurfaceHost.cs) drive the steps
    // through IPortableTouchScreen themselves, as their touch text selection and popups come between a touch and its press.
    internal sealed class PortableTouchScreen : IPortableTouchScreen
    {
        private enum MousePromotion { None, Pressed, Withheld, Withdrawn }

        private static readonly List<WeakReference<PortableTouchScreen>> s_live = new();
        private static readonly ConditionalWeakTable<PresentationSource, DesktopTouch> s_desktop = new();

        private readonly IPortableTouchMouse _mouse;
        private readonly Dictionary<long, PortableTouchDevice> _devices = new();
        private readonly WeakReference<UIElement> _lastManipulated = new(null);
        private int _nextDeviceId = 1;
        private PortableTouchDevice _mouseTouch;
        private MousePromotion _promotion;
        private bool _withheldUp;
        // Where the first finger touched down, in the host's units.
        private Point _start;

        static PortableTouchScreen()
        {
            EventManager.RegisterClassHandler(typeof(ScrollViewer), ScrollViewer.ScrollChangedEvent,
                new ScrollChangedEventHandler(OnScrollViewerScrolled), handledEventsToo: true);
        }

        internal PortableTouchScreen(IPortableTouchMouse mouse)
        {
            _mouse = mouse ?? throw new ArgumentNullException(nameof(mouse));
            lock (s_live)
            {
                s_live.RemoveAll(r => !r.TryGetTarget(out _));
                s_live.Add(new WeakReference<PortableTouchScreen>(this));
            }
        }

        public bool IsTouching => _devices.Count > 0;

        public bool IsPressed => _promotion == MousePromotion.Pressed;

        public bool IsMouseHeldBack => _promotion is MousePromotion.Withheld or MousePromotion.Withdrawn;

        public void Down(long id, object presentationSource, double x, double y, double hostX, double hostY)
        {
            if (presentationSource is not PresentationSource source || source.RootVisual == null)
                throw new ArgumentException("A touch needs a presentation source with a root.", nameof(presentationSource));
            Point point = new(x, y);
            if (_devices.Remove(id, out PortableTouchDevice stale) && stale.IsActive)
                stale.Up(point);
            var device = new PortableTouchDevice(_nextDeviceId++, source);
            bool first = _devices.Count == 0;
            _devices[id] = device;
            _lastManipulated.TryGetTarget(out UIElement last);
            bool coasting = first && last != null && Manipulation.IsManipulationActive(last);
            device.Down(point);
            if (!first)
                return;
            _mouseTouch = device;
            _start = new Point(hostX, hostY);
            device.ManipulationEnded += OnMouseTouchManipulationEnded;
            UIElement manipulated = device.Manipulated;
            _promotion = manipulated == null || (manipulated is ScrollViewer && !(coasting && ReferenceEquals(manipulated, last)))
                ? MousePromotion.None
                : MousePromotion.Withheld;
            _withheldUp = false;
            if (manipulated != null)
                _lastManipulated.SetTarget(manipulated);
        }

        public void Move(long id, double x, double y)
        {
            if (_devices.TryGetValue(id, out PortableTouchDevice device))
                device.Move(new Point(x, y));
        }

        public void Up(long id, double x, double y)
        {
            if (_devices.Remove(id, out PortableTouchDevice device) && device.IsActive)
                device.Up(new Point(x, y));
        }

        internal bool IsMouseTouch(long id) =>
            _mouseTouch != null && _devices.TryGetValue(id, out PortableTouchDevice device) && ReferenceEquals(device, _mouseTouch);

        public bool PromotePress(double hostX, double hostY, out bool handled)
        {
            handled = false;
            if (_promotion == MousePromotion.Withheld)
                return false;
            handled = _mouse.Send(PortableTouchMouseKind.Move, hostX, hostY) |
                _mouse.Send(PortableTouchMouseKind.Down, hostX, hostY);
            _promotion = MousePromotion.Pressed;
            // After the press, so a Thumb that took the mouse keeps the drag.
            if (Mouse.Captured is Thumb)
                _mouseTouch?.LeaveManipulation();
            return true;
        }

        public void TakenByHost()
        {
            if (_promotion == MousePromotion.Withheld)
                _promotion = MousePromotion.None;
            _mouseTouch?.LeaveManipulation();
        }

        private void OnMouseTouchManipulationEnded(PortableTouchDevice device, bool cancel)
        {
            if (!ReferenceEquals(device, _mouseTouch) || _promotion != MousePromotion.Withheld)
                return;
            if (!cancel)
            {
                // The manipulation used the touch: it never presses.
                if (_withheldUp)
                    _promotion = MousePromotion.None;
                return;
            }
            // The manipulation gave the touch up: the press happens now, where the touch began, and follows the finger.
            // The device's position is in its source's units, which are the host's but in a popup a host draws itself.
            Point position = device.Position;
            Point offset = new(_start.X - device.StartPosition.X, _start.Y - device.StartPosition.Y);
            Point now = new(position.X + offset.X, position.Y + offset.Y);
            _mouse.Send(PortableTouchMouseKind.Move, _start.X, _start.Y);
            _mouse.Send(PortableTouchMouseKind.Down, _start.X, _start.Y);
            _mouse.Send(PortableTouchMouseKind.Move, now.X, now.Y);
            _promotion = MousePromotion.Pressed;
            if (_withheldUp)
            {
                _mouse.Send(PortableTouchMouseKind.Up, now.X, now.Y);
                _mouse.Send(PortableTouchMouseKind.Leave, 0, 0);
                _promotion = MousePromotion.None;
            }
        }

        private static void OnScrollViewerScrolled(object sender, ScrollChangedEventArgs e)
        {
            if (!ReferenceEquals(sender, e.OriginalSource) || (e.HorizontalChange == 0 && e.VerticalChange == 0))
                return;
            List<PortableTouchScreen> screens = new();
            lock (s_live)
            {
                foreach (WeakReference<PortableTouchScreen> r in s_live)
                    if (r.TryGetTarget(out PortableTouchScreen screen))
                        screens.Add(screen);
            }
            foreach (PortableTouchScreen screen in screens)
                screen.OnScrolled((ScrollViewer)sender);
        }

        // The ScrollViewer the pressed touch manipulates moved: the touch is a pan, the press goes without a click.
        private void OnScrolled(ScrollViewer viewer)
        {
            if (_promotion == MousePromotion.Pressed && _mouseTouch is { } touch && ReferenceEquals(touch.Manipulated, viewer))
                WithdrawPress();
        }

        // A flick can lift before the ScrollViewer it manipulates has scrolled (WPF samples a manipulation once a frame): a
        // touch that went past the slop along an axis that ScrollViewer pans is a pan all the same, and does not click.
        public void WithdrawFlick(double hostX, double hostY, double slop)
        {
            if (_promotion != MousePromotion.Pressed || _mouseTouch?.Manipulated is not ScrollViewer viewer ||
                !PortableTouchDevice.CanPan(viewer))
                return;
            bool across = Math.Abs(hostX - _start.X) > slop, along = Math.Abs(hostY - _start.Y) > slop;
            if (viewer.PanningMode switch
            {
                PanningMode.HorizontalOnly => across,
                PanningMode.VerticalOnly => along,
                _ => across || along,
            })
                WithdrawPress();
        }

        private void WithdrawPress()
        {
            Mouse.Capture(null);
            _mouse.Send(PortableTouchMouseKind.Up, _start.X, _start.Y);
            _promotion = MousePromotion.Withdrawn;
            _mouse.PressWithdrawn();
        }

        // A withheld press waits past the lift for its manipulation to end, which may still replay it as a tap; a
        // cancelled touch never presses.
        public void EndPromotion(bool up)
        {
            if (_promotion == MousePromotion.Withheld && (up || _withheldUp))
                _withheldUp = true;
            else
                _promotion = MousePromotion.None;
        }

        // ---- A desktop window: nothing comes between a touch and its press, so the steps run here. ----
        internal static bool Process(PresentationSource source, PortableTouchEventKind kind, long id, Point point)
        {
            if (source == null || source.IsDisposed || source.RootVisual is not UIElement)
                return false;
            source.VerifyAccess();
            s_desktop.GetValue(source, s => new DesktopTouch(s)).Process(kind, id, point);
            return true;
        }

        private sealed class DesktopTouch : IPortableTouchMouse
        {
            private const double TouchSlop = 8;

            private readonly PresentationSource _source;
            private readonly PortableTouchScreen _screen;
            private long? _mouseId;

            public DesktopTouch(PresentationSource source)
            {
                _source = source;
                _screen = new PortableTouchScreen(this);
            }

            public void Process(PortableTouchEventKind kind, long id, Point point)
            {
                switch (kind)
                {
                    case PortableTouchEventKind.Down:
                        bool first = !_screen.IsTouching;
                        _screen.Down(id, _source, point.X, point.Y, point.X, point.Y);
                        if (first)
                        {
                            _mouseId = id;
                            _screen.PromotePress(point.X, point.Y, out _);
                        }
                        break;
                    case PortableTouchEventKind.Move:
                        _screen.Move(id, point.X, point.Y);
                        if (id == _mouseId && _screen.IsPressed)
                            Send(PortableTouchMouseKind.Move, point.X, point.Y);
                        break;
                    default:
                        bool cancelled = kind == PortableTouchEventKind.Cancel;
                        bool mouse = id == _mouseId;
                        if (mouse && !cancelled)
                        {
                            _screen.Move(id, point.X, point.Y);
                            _screen.WithdrawFlick(point.X, point.Y, TouchSlop);
                        }
                        _screen.Up(id, point.X, point.Y);
                        if (!mouse)
                            break;
                        _mouseId = null;
                        if (_screen.IsPressed)
                        {
                            if (cancelled)
                                Mouse.Capture(null);
                            Point at = cancelled ? _screen._start : point;
                            Send(PortableTouchMouseKind.Up, at.X, at.Y);
                        }
                        _screen.EndPromotion(up: !cancelled);
                        break;
                }
            }

            public bool Send(PortableTouchMouseKind kind, double x, double y)
            {
                // The window has a real pointer of its own: the touch's mouse does not leave it.
                if (kind == PortableTouchMouseKind.Leave)
                    return false;
                var input = new PortableInputEventArgs(kind switch
                    {
                        PortableTouchMouseKind.Down => PortableInputEventKind.MouseDown,
                        PortableTouchMouseKind.Up => PortableInputEventKind.MouseUp,
                        _ => PortableInputEventKind.MouseMove,
                    }, x: x, y: y,
                    button: kind is PortableTouchMouseKind.Down or PortableTouchMouseKind.Up ? PortableMouseButton.Left : PortableMouseButton.None);
                PortableWindowActivationService.ProcessPromotedTouchInput(_source, input);
                return input.Handled;
            }

            public void PressWithdrawn()
            {
            }
        }
    }

    internal sealed class PortableTouchDevice : TouchDevice
    {
        private readonly Visual _root;
        private readonly PresentationSource _source;
        private Point _position;
        private TouchAction _action;

        public PortableTouchDevice(int id, PresentationSource source) : base(id)
        {
            _source = source;
            _root = source.RootVisual;
        }

        /// <summary>Whether a manipulation takes this touch (an element with IsManipulationEnabled captured it).</summary>
        public bool Manipulating { get; private set; }

        public UIElement Manipulated => Manipulating ? Captured as UIElement : null;

        public event Action<PortableTouchDevice, bool> ManipulationEnded;

        public Point Position => _position;

        /// <summary>Where the touch began, in its source's units.</summary>
        public Point StartPosition { get; private set; }

        public void Down(Point position)
        {
            _position = position;
            StartPosition = position;
            _action = TouchAction.Down;
            SetActiveSource(_source);
            Activate();
            ReportDown();
            PassOverIdleScrollViewers();
        }

        public void Move(Point position)
        {
            _position = position;
            _action = TouchAction.Move;
            ReportMove();
        }

        public void Up(Point position)
        {
            _position = position;
            _action = TouchAction.Up;
            ReportUp();
            Deactivate();
        }

        public void LeaveManipulation()
        {
            if (Manipulating)
                Capture(null);
        }

        // WPF gives the touch to the innermost element with IsManipulationEnabled. A ScrollViewer with nothing to scroll
        // (the one inside a single-line TextBox) passes it to the next manipulated element out.
        private void PassOverIdleScrollViewers()
        {
            while (Manipulated is ScrollViewer viewer && !CanPan(viewer))
            {
                UIElement outer = null;
                for (DependencyObject node = VisualTreeHelper.GetParent(viewer); node != null && outer == null;
                    node = VisualTreeHelper.GetParent(node))
                {
                    if (node is UIElement { IsManipulationEnabled: true } element)
                        outer = element;
                }
                if (outer == null)
                    return;
                Capture(outer);
            }
        }

        internal static bool CanPan(ScrollViewer viewer) => viewer.PanningMode switch
        {
            PanningMode.None => false,
            PanningMode.HorizontalOnly => viewer.ScrollableWidth > 0,
            PanningMode.VerticalOnly => viewer.ScrollableHeight > 0,
            _ => viewer.ScrollableWidth > 0 || viewer.ScrollableHeight > 0,
        };

        protected override void OnManipulationStarted()
        {
            base.OnManipulationStarted();
            Manipulating = true;
        }

        protected override void OnManipulationEnded(bool cancel)
        {
            base.OnManipulationEnded(cancel);
            Manipulating = false;
            ManipulationEnded?.Invoke(this, cancel);
        }

        public override TouchPoint GetTouchPoint(IInputElement relativeTo)
        {
            Point point = _position;
            if (relativeTo is Visual visual && !ReferenceEquals(visual, _root))
            {
                try
                {
                    point = _root.TransformToDescendant(visual)?.Transform(point) ?? point;
                }
                catch (InvalidOperationException)
                {
                }
            }
            return new TouchPoint(this, point, new Rect(point, new Size(1, 1)), _action);
        }

        public override TouchPointCollection GetIntermediateTouchPoints(IInputElement relativeTo) =>
            new TouchPointCollection { GetTouchPoint(relativeTo) };
    }
}
