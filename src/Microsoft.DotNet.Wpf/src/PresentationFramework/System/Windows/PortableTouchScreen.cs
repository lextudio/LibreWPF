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
    // The same rules drive the iOS and Android heads (LibreWPF.Sdk.SurfaceHost.cs), which add the phone's text selection.
    internal sealed class PortableTouchScreen
    {
        private const double TouchSlop = 8;

        private enum MousePromotion { None, Pressed, Withheld, Withdrawn }

        private static readonly ConditionalWeakTable<PresentationSource, PortableTouchScreen> s_inputs = new();
        private static readonly List<WeakReference<PortableTouchScreen>> s_live = new();

        private readonly PresentationSource _source;
        private readonly Dictionary<long, PortableTouchDevice> _devices = new();
        private readonly WeakReference<UIElement> _lastManipulated = new(null);
        private PortableTouchDevice _mouseTouch;
        private MousePromotion _promotion;
        private bool _withheldUp;
        private Point _start;

        static PortableTouchScreen()
        {
            EventManager.RegisterClassHandler(typeof(ScrollViewer), ScrollViewer.ScrollChangedEvent,
                new ScrollChangedEventHandler(OnScrollViewerScrolled), handledEventsToo: true);
        }

        private PortableTouchScreen(PresentationSource source) => _source = source;

        internal static bool Process(PresentationSource source, PortableTouchEventKind kind, long id, Point point)
        {
            if (source == null || source.IsDisposed || source.RootVisual is not UIElement)
                return false;
            source.VerifyAccess();
            PortableTouchScreen input = s_inputs.GetValue(source, s =>
            {
                var created = new PortableTouchScreen(s);
                lock (s_live)
                {
                    s_live.RemoveAll(r => !r.TryGetTarget(out _));
                    s_live.Add(new WeakReference<PortableTouchScreen>(created));
                }
                return created;
            });
            switch (kind)
            {
                case PortableTouchEventKind.Down: input.Down(id, point); break;
                case PortableTouchEventKind.Move: input.Move(id, point); break;
                case PortableTouchEventKind.Up: input.Up(id, point, cancelled: false); break;
                default: input.Up(id, point, cancelled: true); break;
            }
            return true;
        }

        private void Down(long id, Point point)
        {
            if (_devices.Remove(id, out PortableTouchDevice stale) && stale.IsActive)
                stale.Up(point);
            var device = new PortableTouchDevice(unchecked((int)id), _source);
            bool first = _devices.Count == 0;
            _devices[id] = device;
            _lastManipulated.TryGetTarget(out UIElement last);
            bool coasting = first && last != null && Manipulation.IsManipulationActive(last);
            device.Down(point);
            if (!first)
                return;
            _mouseTouch = device;
            _start = point;
            device.ManipulationEnded += OnMouseTouchManipulationEnded;
            UIElement manipulated = device.Manipulated;
            _promotion = manipulated == null || (manipulated is ScrollViewer && !(coasting && ReferenceEquals(manipulated, last)))
                ? MousePromotion.None
                : MousePromotion.Withheld;
            _withheldUp = false;
            if (manipulated != null)
                _lastManipulated.SetTarget(manipulated);
            if (_promotion == MousePromotion.None)
            {
                SendMouse(PortableInputEventKind.MouseMove, point, PortableMouseButton.None);
                SendMouse(PortableInputEventKind.MouseDown, point, PortableMouseButton.Left);
                _promotion = MousePromotion.Pressed;
                // After the press, so a Thumb that took the mouse keeps the drag.
                if (Mouse.Captured is Thumb)
                    device.LeaveManipulation();
            }
        }

        private void Move(long id, Point point)
        {
            if (!_devices.TryGetValue(id, out PortableTouchDevice device))
                return;
            device.Move(point);
            if (ReferenceEquals(device, _mouseTouch) && _promotion == MousePromotion.Pressed)
                SendMouse(PortableInputEventKind.MouseMove, point, PortableMouseButton.None);
        }

        private void Up(long id, Point point, bool cancelled)
        {
            if (!_devices.Remove(id, out PortableTouchDevice device))
                return;
            bool mouse = ReferenceEquals(device, _mouseTouch);
            if (mouse && !cancelled)
            {
                device.Move(point);
                WithdrawFlick(point);
            }
            if (device.IsActive)
                device.Up(point);
            if (!mouse)
                return;
            if (_promotion == MousePromotion.Pressed)
            {
                if (cancelled)
                    Mouse.Capture(null);
                SendMouse(PortableInputEventKind.MouseUp, cancelled ? _start : point, PortableMouseButton.Left);
            }
            // A withheld press waits past the lift for its manipulation to end, which may still replay it as a tap; a
            // cancelled touch never presses.
            if (_promotion == MousePromotion.Withheld && !cancelled)
                _withheldUp = true;
            else
                _promotion = MousePromotion.None;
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
            Point position = device.Position;
            SendMouse(PortableInputEventKind.MouseMove, _start, PortableMouseButton.None);
            SendMouse(PortableInputEventKind.MouseDown, _start, PortableMouseButton.Left);
            SendMouse(PortableInputEventKind.MouseMove, position, PortableMouseButton.None);
            _promotion = MousePromotion.Pressed;
            if (_withheldUp)
            {
                SendMouse(PortableInputEventKind.MouseUp, position, PortableMouseButton.Left);
                _promotion = MousePromotion.None;
            }
        }

        private static void OnScrollViewerScrolled(object sender, ScrollChangedEventArgs e)
        {
            if (!ReferenceEquals(sender, e.OriginalSource) || (e.HorizontalChange == 0 && e.VerticalChange == 0))
                return;
            PortableTouchScreen[] inputs;
            lock (s_live)
            {
                inputs = new PortableTouchScreen[s_live.Count];
                int n = 0;
                foreach (WeakReference<PortableTouchScreen> r in s_live)
                    if (r.TryGetTarget(out PortableTouchScreen input))
                        inputs[n++] = input;
                Array.Resize(ref inputs, n);
            }
            foreach (PortableTouchScreen input in inputs)
                input.OnScrolled((ScrollViewer)sender);
        }

        // The ScrollViewer the pressed touch manipulates moved: the touch is a pan, the press goes without a click.
        private void OnScrolled(ScrollViewer viewer)
        {
            if (_promotion == MousePromotion.Pressed && _mouseTouch is { } touch && ReferenceEquals(touch.Manipulated, viewer))
                WithdrawPress();
        }

        // A flick can lift before the ScrollViewer it manipulates has scrolled (WPF samples a manipulation once a frame): a
        // touch that went past the slop along an axis that ScrollViewer pans is a pan all the same, and does not click.
        private void WithdrawFlick(Point point)
        {
            if (_promotion != MousePromotion.Pressed || _mouseTouch?.Manipulated is not ScrollViewer viewer ||
                !PortableTouchDevice.CanPan(viewer))
                return;
            bool across = Math.Abs(point.X - _start.X) > TouchSlop, along = Math.Abs(point.Y - _start.Y) > TouchSlop;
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
            SendMouse(PortableInputEventKind.MouseUp, _start, PortableMouseButton.Left);
            _promotion = MousePromotion.Withdrawn;
        }

        private void SendMouse(PortableInputEventKind kind, Point point, PortableMouseButton button) =>
            PortableWindowActivationService.ProcessPromotedTouchInput(_source,
                new PortableInputEventArgs(kind, x: point.X, y: point.Y, button: button));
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

        public void Down(Point position)
        {
            _position = position;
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
