using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Diagnostics;
using System.Numerics;
using NWayland;
using NWayland.Interop;
using OpenAvalon.Desktop;
using ProGPU.Wpf.Interop;
using NWayland.Protocols.CursorShapeV1;
using NWayland.Protocols.Wayland;
using Silk.NET.Core;
using Silk.NET.Input;

namespace System.Windows.Media.ProGPU.Platform.Wayland;

/// <summary>The pointer and keyboard of a connection, handed to the window the compositor aims them at.</summary>
internal sealed class WaylandSeatInput
{
    private readonly WaylandConnection _connection;
    private readonly Dictionary<WaylandWindow, WaylandInputContext> _contexts = new();
    private WaylandInputState _state = WaylandInputState.Empty;
    private WaylandInputState _delivered = WaylandInputState.Empty;
    private WlPointer? _pointer;
    private WlKeyboard? _keyboard;
    private WlTouch? _touch;
    // A finger on a title bar drawn by this backend acts as the mouse there, to move or resize the window.
    private int? _touchId;
    // The fingers on windows, and where each one last was: the window raises them as touches.
    private readonly Dictionary<int, (WaylandWindow Window, Vector2 Point)> _fingers = new();
    // Where the real pointer was when the finger came down: its motion is relative to that surface.
    private (WaylandWindow? Window, WaylandWindowFrame? Frame, WlSurface? FrameSurface) _pointerBeforeTouch;
    private WpCursorShapeDeviceV1? _cursorDevice;
    private XkbKeyboard? _xkb;
    private WaylandWindow? _pointerWindow;
    private WaylandWindowFrame? _pointerFrame;
    private WlSurface? _pointerFrameSurface;
    private WaylandCursorTheme? _cursorTheme;
    private bool _cursorThemeSearched;
    private WpCursorShapeDeviceV1.ShapeEnum? _frameShape;
    private uint _enterSerial;
    private uint _pressSerial;
    private uint _lastSerial;
    // Where the window with the pointer was taken to be when the left button went down. It stays there as long as
    // the button is held, whatever place the program gives it meanwhile.
    private Vector2? _pressOrigin;
    private WaylandWindow? _pressedWindow;
    private bool _isWindowDragged;
    // The window dragged by its caption: Win32's move loop keeps the end of that drag from the window pressed in.
    private WaylandWindow? _captionDraggedWindow;
    private (WaylandWindow Window, Vector2 Grip, Vector2 Pointer, Vector2 Origin)? _follower;
    private bool _isFollowerChecked;
    private Vector2 _scroll;
    private Vector2 _wheelSteps;
    private bool _hasWheelSteps;

    private int _repeatRate = 25;
    private int _repeatDelay = 600;
    private (uint Code, long Due)? _repeat;

    internal WaylandSeatInput(WaylandConnection connection) => _connection = connection;

    internal WaylandWindow? KeyboardWindow { get; private set; }

    /// <summary>The window that the left button was pressed in, while it is down.</summary>
    internal WaylandWindow? PressedWindow => _pressedWindow;

    internal IWlEventsListener CreateSeatListener() => new SeatListener(this);

    internal WaylandInputContext CreateContext(WaylandWindow window)
    {
        var context = new WaylandInputContext(this, window);
        _contexts[window] = context;
        return context;
    }

    internal void ReleaseContext(WaylandInputContext context)
    {
        if (_contexts.TryGetValue(context.Window, out var current) && ReferenceEquals(current, context))
        {
            _contexts.Remove(context.Window);
        }
    }

    /// <summary>The window lost its surface role: no leave event follows for it.</summary>
    internal void ForgetWindow(WaylandWindow window)
    {
        if (ReferenceEquals(_pointerWindow, window))
        {
            PointerLeft();
        }

        if (ReferenceEquals(KeyboardWindow, window))
        {
            KeyboardLeft();
        }

        // The window's source goes with it, and its touch devices with that: nothing is left to cancel.
        foreach (var id in _fingers.Where(f => ReferenceEquals(f.Value.Window, window)).Select(f => f.Key).ToArray())
        {
            _fingers.Remove(id);
        }
    }

    internal void ForgetFrame(WaylandWindowFrame frame)
    {
        if (ReferenceEquals(_pointerFrame, frame))
        {
            _pointerFrame = null;
            _pointerFrameSurface = null;
        }
    }

    /// <summary>The press that justifies a move by the pointer, while the button is still down.</summary>
    internal bool TryGetPressSerial(out uint serial)
    {
        serial = _pressSerial;
        return serial != 0 && _state.Buttons.Contains(MouseButton.Left);
    }

    internal bool TryGetLastSerial(out uint serial)
    {
        serial = _lastSerial;
        return serial != 0;
    }

    // What WPF reads while it handles an event is the state of that event: several can arrive at once after a slow
    // frame, and Ctrl may be up again by the time the C of Ctrl+C is delivered.
    internal bool IsKeyPressed(Key key) => _delivered.IsPressed(key);
    internal bool IsScanCodePressed(int scanCode) => _delivered.ScanCodes.Contains(scanCode);
    internal bool IsButtonPressed(MouseButton button) => _delivered.Buttons.Contains(button);

    internal void ApplyCursor(WaylandWindow window)
    {
        if (_pointer == null || !ReferenceEquals(_pointerWindow, window))
        {
            return;
        }

        if (_contexts.TryGetValue(window, out var context) && context.Cursor.IsHidden)
        {
            _pointer.SetCursor(_enterSerial, null!, 0, 0);
        }
        else
        {
            ShowShape(context?.Cursor.Shape ?? WpCursorShapeDeviceV1.ShapeEnum.Default, window.Scale);
        }

        _connection.Flush();
    }

    private void ShowShape(WpCursorShapeDeviceV1.ShapeEnum shape, double scale)
    {
        if (_cursorDevice != null)
        {
            _cursorDevice.SetShape(_enterSerial, shape);
            return;
        }

        if (!_cursorThemeSearched)
        {
            _cursorThemeSearched = true;
            _cursorTheme = WaylandCursorTheme.TryCreate(_connection);
        }

        _cursorTheme?.Show(_pointer!, _enterSerial, shape, scale);
    }

    private void FrameMoved(WlFixed x, WlFixed y)
    {
        WpCursorShapeDeviceV1.ShapeEnum shape = _pointerFrame!.PointerMoved(
            _pointerFrameSurface!, new Vector2((float)(double)x, (float)(double)y));
        if (shape != _frameShape)
        {
            _frameShape = shape;
            ShowShape(shape, _pointerFrame.Window.Scale);
        }
    }

    // ---- Delivery: protocol callbacks record the state, the connection's queue tells WPF ----

    private void Deliver(WaylandWindow? window, Action<WaylandInputContext> action)
    {
        if (window == null)
        {
            return;
        }

        WaylandInputState state = _state;
        _connection.Post(() =>
        {
            _delivered = state;
            if (_contexts.TryGetValue(window, out var context))
            {
                action(context);
            }
        });
    }

    /// <summary>The place of the pointer by the positions WPF gave its windows, the only ones there are.</summary>
    internal Vector2 PointerOnScreen { get; private set; }

    private static Vector2 PositionOf(WaylandWindow window) => new(window.Position.X, window.Position.Y);

    private void MovePointer(WlFixed x, WlFixed y)
    {
        if (_pointerWindow is { } window)
        {
            PointerOnScreen = (_pressOrigin ?? PositionOf(window)) + new Vector2((float)(double)x, (float)(double)y);
            DeliverMove(window);
        }
    }

    private void DeliverMove(WaylandWindow window)
    {
        Vector2 pointer = PointerOnScreen;
        // By its position when WPF hears of it: the program may have moved the window since.
        Deliver(window, context => context.RaiseMove(pointer - PositionOf(window)));
    }

    /// <summary>The program gave a window a place, which Wayland has no use for, perhaps to follow the pointer.</summary>
    internal void OnPositionSet(WaylandWindow window, Vector2 before)
    {
        if (_pressedWindow is not { } pressed || !_state.Buttons.Contains(MouseButton.Left))
        {
            return;
        }

        if (ReferenceEquals(window, pressed))
        {
            // To WPF the window has moved away below the pointer.
            DeliverMove(pressed);
        }

        if (_isWindowDragged || _isFollowerChecked)
        {
            return;
        }

        // Later, because Left and Top are set one after the other.
        _isFollowerChecked = true;
        _connection.Post(() =>
        {
            _isFollowerChecked = false;
            CheckFollower(window, before);
        });
    }

    private void CheckFollower(WaylandWindow window, Vector2 before)
    {
        if (_isWindowDragged || _pressedWindow is not { } pressed || window.Toplevel == null ||
            !TryGetPressSerial(out uint serial))
        {
            return;
        }

        Vector2 grip = PointerOnScreen - PositionOf(window);
        if (_follower is not { } follower || !ReferenceEquals(follower.Window, window) ||
            Vector2.DistanceSquared(follower.Grip, grip) > 8)
        {
            _follower = (window, grip, PointerOnScreen, before);
            return;
        }

        // It kept its distance while the pointer moved.
        if (Vector2.DistanceSquared(follower.Pointer, PointerOnScreen) < 9)
        {
            return;
        }

        // Without the compositor's help a window that is torn off another one is no better off.
        if (_connection.ToplevelDrags != null || ReferenceEquals(window, pressed))
        {
            StartWindowDrag(window, pressed, serial, follower.Origin, grip);
        }
    }

    /// <summary>Win32's move by the caption, in a window that the button did not go down in.</summary>
    /// <remarks>A window torn off another one is moved so, while the button is still held in the first.</remarks>
    internal bool TryMoveOtherWindow(WaylandWindow window)
    {
        if (_isWindowDragged || _pressedWindow is not { } pressed || ReferenceEquals(window, pressed) ||
            window.Toplevel == null || !TryGetPressSerial(out uint serial))
        {
            return false;
        }

        // Without the compositor's help the window stays where it is, but the program still hears where the pointer
        // goes, over all of its windows, and can show where the window would go.
        Vector2 origin = PositionOf(window);
        if (!StartWindowDrag(window, pressed, serial, origin, PointerOnScreen - origin))
        {
            return false;
        }

        _captionDraggedWindow = window;
        return true;
    }

    private bool StartWindowDrag(WaylandWindow window, WaylandWindow pressed, uint serial, Vector2 origin, Vector2 grip)
    {
        _isWindowDragged = _connection.Data?.TryStartWindowDrag(window, pressed, serial, origin, grip) == true;
        return _isWindowDragged;
    }

    internal void MoveDuringWindowDrag(Vector2 pointer)
    {
        PointerOnScreen = pointer;
        if (_pressedWindow != null)
        {
            DeliverMove(_pressedWindow);
        }
    }

    internal void EndWindowDrag()
    {
        _isWindowDragged = false;
        WaylandWindow? window = _pressedWindow;
        if (_captionDraggedWindow is { } dragged && _contexts.ContainsKey(dragged))
        {
            // Only on Wayland, where the drag is the compositor's: in the window pressed in, the release would click what
            // lies there, which then takes the keyboard back.
            window = dragged;
            DeliverMove(dragged);
        }

        ForgetPress();
        ReleaseButtons(window);
    }

    private void ForgetPress()
    {
        _captionDraggedWindow = null;
        _pressedWindow = null;
        _pressOrigin = null;
        _follower = null;
        _pressSerial = 0;
    }

    private void ReleaseButtons(WaylandWindow? window)
    {
        foreach (MouseButton button in _state.Buttons)
        {
            _state = _state with { Buttons = _state.Buttons.Remove(button) };
            Deliver(window, context => context.RaiseButton(button, pressed: false, time: null));
        }
    }

    private void PointerLeft()
    {
        _pointerFrame?.PointerLeft();
        _pointerFrame = null;
        _pointerFrameSurface = null;
        if (_isWindowDragged)
        {
            // The button is still down, and the drag reports its release.
            _pointerWindow = null;
            return;
        }

        // During a move or resize by the compositor the button comes up outside the window, and the window is
        // never told. WPF must not believe that it is still down.
        ReleaseButtons(_pointerWindow);
        _pointerWindow = null;
        ForgetPress();
    }

    private void PointerEntered(WlSurface surface, WlFixed x, WlFixed y, bool showCursor)
    {
        _pointerFrameSurface = null;
        _pointerWindow = _connection.FindWindow(surface);
        if (_pointerWindow != null)
        {
            if (showCursor)
            {
                ApplyCursor(_pointerWindow);
            }

            MovePointer(x, y);
        }
        else if (_connection.FindFrame(surface) is { } frame)
        {
            _pointerFrame = frame;
            _pointerFrameSurface = surface;
            _frameShape = null;
            FrameMoved(x, y);
        }
    }

    private void PointerMoved(WlFixed x, WlFixed y)
    {
        if (_pointerFrame != null)
        {
            FrameMoved(x, y);
        }
        else
        {
            MovePointer(x, y);
        }
    }

    // ---- Touch: the compositor does not make a finger act as the pointer, as an X server does ----

    private const uint LeftButtonCode = 0x110;

    private void TouchDown(uint serial, uint time, WlSurface surface, int id, WlFixed x, WlFixed y)
    {
        if (_connection.FindWindow(surface) is { } window)
        {
            var point = new Vector2((float)(double)x, (float)(double)y);
            _fingers[id] = (window, point);
            RaiseTouch(window, PortableTouchEventKind.Down, id, point);
            return;
        }

        if (_connection.FindFrame(surface) == null)
        {
            return;
        }

        // A second finger, or a finger while a mouse button is down, is not the mouse.
        if (_touchId != null || !_state.Buttons.IsEmpty || _isWindowDragged)
        {
            return;
        }

        _touchId = id;
        _pointerBeforeTouch = (_pointerWindow, _pointerFrame, _pointerFrameSurface);
        _pointerFrame = null;
        PointerEntered(surface, x, y, showCursor: false);
        PointerButton(serial, time, LeftButtonCode, pressed: true);
    }

    private void RaiseTouch(WaylandWindow window, PortableTouchEventKind kind, int id, Vector2 point)
    {
        var input = new PortableTouchInput(kind, id, point.X, point.Y);
        _connection.Post(() => window.RaiseTouch(input));
    }

    private void TouchMoved(int id, WlFixed x, WlFixed y)
    {
        if (_fingers.TryGetValue(id, out var finger))
        {
            var point = new Vector2((float)(double)x, (float)(double)y);
            _fingers[id] = (finger.Window, point);
            RaiseTouch(finger.Window, PortableTouchEventKind.Move, id, point);
            return;
        }

        if (id == _touchId)
        {
            PointerMoved(x, y);
        }
    }

    private void TouchUp(uint serial, uint time, int id)
    {
        if (_fingers.Remove(id, out var finger))
        {
            RaiseTouch(finger.Window, PortableTouchEventKind.Up, id, finger.Point);
            return;
        }

        if (id == _touchId)
        {
            _touchId = null;
            PointerButton(serial, time, LeftButtonCode, pressed: false);
            RestorePointerAfterTouch();
        }
    }

    private void RestorePointerAfterTouch()
    {
        // Unless a drag of the window by the finger is still under way, which reports its own end.
        if (!_isWindowDragged)
        {
            _pointerFrame?.PointerLeft();
            (_pointerWindow, _pointerFrame, _pointerFrameSurface) = _pointerBeforeTouch;
        }

        _pointerBeforeTouch = default;
    }

    private void TouchCancelled()
    {
        foreach (var (id, finger) in _fingers)
        {
            RaiseTouch(finger.Window, PortableTouchEventKind.Cancel, id, finger.Point);
        }

        _fingers.Clear();
        if (_touchId != null)
        {
            // The compositor took the touch, as for a gesture of its own: no click.
            _touchId = null;
            ReleaseButtons(_pointerWindow);
            ForgetPress();
            RestorePointerAfterTouch();
        }
    }

    private void PointerButton(uint serial, uint eventTime, uint code, bool pressed)
    {
        int time = InputEventClock.DisplayServer.ToTickCount(eventTime, Environment.TickCount);
        MouseButton button = TranslateButton(code);
        if (pressed)
        {
            _lastSerial = serial;
        }

        if (_pointerFrame != null)
        {
            _pointerFrame.PointerButton(serial, time, button, pressed);
            return;
        }

        if (pressed)
        {
            _state = _state with { Buttons = _state.Buttons.Add(button) };
            if (button == MouseButton.Left)
            {
                _pressSerial = serial;
                _pressedWindow = _pointerWindow;
                _pressOrigin = _pointerWindow != null ? PositionOf(_pointerWindow) : null;
            }
        }
        else if (_state.Buttons.Contains(button))
        {
            _state = _state with { Buttons = _state.Buttons.Remove(button) };
            if (button == MouseButton.Left)
            {
                ForgetPress();
            }
        }
        else
        {
            return;
        }

        Deliver(_pointerWindow, context => context.RaiseButton(button, pressed, time));
    }

    // linux/input-event-codes.h
    internal static MouseButton TranslateButton(uint code) => code switch
    {
        0x110 => MouseButton.Left,
        0x111 => MouseButton.Right,
        0x112 => MouseButton.Middle,
        0x113 or 0x116 => MouseButton.Button4,
        0x114 or 0x115 => MouseButton.Button5,
        _ => MouseButton.Button6,
    };

    private void ScrollFrame()
    {
        // A wheel reports its steps, also parts of one; a touchpad only a distance, of which GLFW counts ten
        // units as a step. Wayland's axes point down and right, Silk's the other way.
        Vector2 steps = _hasWheelSteps ? _wheelSteps : _scroll / 10f;
        _scroll = _wheelSteps = default;
        _hasWheelSteps = false;
        if (steps != default)
        {
            Deliver(_pointerWindow, context => context.RaiseScroll(-steps));
        }
    }

    private void AddScroll(ref Vector2 target, WlPointer.AxisEnum axis, float value)
    {
        if (axis == WlPointer.AxisEnum.VerticalScroll)
        {
            target.Y += value;
        }
        else
        {
            target.X += value;
        }
    }

    private void KeyboardEntered(WaylandWindow? window, uint serial)
    {
        _lastSerial = serial;
        KeyboardWindow = window;
        if (window != null)
        {
            _connection.Post(() => window.RaiseFocusChanged(true));
        }
    }

    private void KeyboardLeft()
    {
        WaylandWindow? window = KeyboardWindow;
        _repeat = null;
        foreach (int scanCode in _state.ScanCodes)
        {
            Key key = XkbKeyboard.Translate((uint)(scanCode - 8), _xkb);
            _state = _state.Release(key, scanCode);
            Deliver(window, context => context.RaiseKey(key, scanCode, pressed: false));
        }

        _state = _state with { Modifiers = WaylandModifiers.None };
        KeyboardWindow = null;
        if (window != null)
        {
            _connection.Post(() => window.RaiseFocusChanged(false));
        }
    }

    private void KeyChanged(uint serial, uint code, bool pressed)
    {
        Key key = XkbKeyboard.Translate(code, _xkb);
        int scanCode = (int)code + 8;
        if (!pressed)
        {
            _state = _state.Release(key, scanCode);
            if (_repeat?.Code == code)
            {
                _repeat = null;
            }

            Deliver(KeyboardWindow, context => context.RaiseKey(key, scanCode, pressed: false));
            return;
        }

        _lastSerial = serial;
        _state = _state with { Keys = _state.Keys.Add(key), ScanCodes = _state.ScanCodes.Add(scanCode) };
        TypeKey(code, key, scanCode);
        if (_repeatRate > 0 && _xkb?.Repeats(code) == true)
        {
            _repeat = (code, Stopwatch.GetTimestamp() + Milliseconds(_repeatDelay));
        }
    }

    private void TypeKey(uint code, Key key, int scanCode)
    {
        // The text depends on the modifiers now, so it is read before the queue is delivered.
        bool shortcut = _state.IsPressed(Key.ControlLeft) || _state.IsPressed(Key.ControlRight) ||
            _state.IsPressed(Key.AltLeft) || _state.IsPressed(Key.SuperLeft) || _state.IsPressed(Key.SuperRight);
        string text = shortcut ? string.Empty : _xkb?.GetText(code) ?? string.Empty;
        Deliver(KeyboardWindow, context =>
        {
            context.RaiseKey(key, scanCode, pressed: true);
            foreach (char character in text)
            {
                context.RaiseCharacter(character);
            }
        });
    }

    /// <summary>The compositor reports a held key once; repeating it is the client's work.</summary>
    internal void QueueKeyRepeat()
    {
        if (_repeat is not { } repeat || Stopwatch.GetTimestamp() < repeat.Due)
        {
            return;
        }

        // One repetition for each turn of the event loop: a slow handler must not build up a queue.
        _repeat = (repeat.Code, Stopwatch.GetTimestamp() + Milliseconds(1000 / Math.Max(1, _repeatRate)));
        TypeKey(repeat.Code, XkbKeyboard.Translate(repeat.Code, _xkb), (int)repeat.Code + 8);
    }

    /// <summary>How long the event loop may wait; -1 when no key is held.</summary>
    internal int MillisecondsToKeyRepeat => _repeat is { } repeat
        ? (int)Math.Max(0, Math.Ceiling((repeat.Due - Stopwatch.GetTimestamp()) * 1000.0 / Stopwatch.Frequency))
        : -1;

    private static long Milliseconds(int count) => count * Stopwatch.Frequency / 1000;

    private sealed class SeatListener(WaylandSeatInput input) : WlSeat.Listener
    {
        protected override void Capabilities(WlSeat eventSender, WlSeat.CapabilityEnum capabilities)
        {
            bool hasPointer = (capabilities & WlSeat.CapabilityEnum.Pointer) != 0;
            if (hasPointer && input._pointer == null)
            {
                input._pointer = eventSender.GetPointer(new PointerListener(input));
                input._cursorDevice = input._connection.CursorShapes?.GetPointer(input._pointer);
            }
            else if (!hasPointer && input._pointer != null)
            {
                input.PointerLeft();
                input._cursorDevice?.Destroy();
                input._cursorDevice = null;
                input._pointer.Release();
                input._pointer = null;
            }

            bool hasTouch = (capabilities & WlSeat.CapabilityEnum.Touch) != 0;
            if (hasTouch && input._touch == null)
            {
                input._touch = eventSender.GetTouch(new TouchListener(input));
            }
            else if (!hasTouch && input._touch != null)
            {
                input.TouchCancelled();
                input._touch.Release();
                input._touch = null;
            }

            bool hasKeyboard = (capabilities & WlSeat.CapabilityEnum.Keyboard) != 0;
            if (hasKeyboard && input._keyboard == null)
            {
                input._keyboard = eventSender.GetKeyboard(new KeyboardListener(input));
            }
            else if (!hasKeyboard && input._keyboard != null)
            {
                input.KeyboardLeft();
                input._keyboard.Release();
                input._keyboard = null;
            }
        }
    }

    private sealed class TouchListener(WaylandSeatInput input) : WlTouch.Listener
    {
        protected override void Down(WlTouch eventSender, uint serial, uint time, WlSurface surface, int id, WlFixed x, WlFixed y) =>
            input.TouchDown(serial, time, surface, id, x, y);

        protected override void Up(WlTouch eventSender, uint serial, uint time, int id) => input.TouchUp(serial, time, id);

        protected override void Motion(WlTouch eventSender, uint time, int id, WlFixed x, WlFixed y) => input.TouchMoved(id, x, y);

        protected override void Cancel(WlTouch eventSender) => input.TouchCancelled();
    }

    private sealed class PointerListener(WaylandSeatInput input) : WlPointer.Listener
    {
        protected override void Enter(WlPointer eventSender, uint serial, WlSurface surface, WlFixed surfaceX, WlFixed surfaceY)
        {
            input._enterSerial = serial;
            input.PointerEntered(surface, surfaceX, surfaceY, showCursor: true);
        }

        protected override void Leave(WlPointer eventSender, uint serial, WlSurface surface) => input.PointerLeft();

        protected override void Motion(WlPointer eventSender, uint time, WlFixed surfaceX, WlFixed surfaceY) =>
            input.PointerMoved(surfaceX, surfaceY);

        protected override void Button(WlPointer eventSender, uint serial, uint time, uint button, WlPointer.ButtonStateEnum state) =>
            input.PointerButton(serial, time, button, state == WlPointer.ButtonStateEnum.Pressed);

        protected override void Axis(WlPointer eventSender, uint time, WlPointer.AxisEnum axis, WlFixed value) =>
            input.AddScroll(ref input._scroll, axis, (float)(double)value);

        protected override void AxisDiscrete(WlPointer eventSender, WlPointer.AxisEnum axis, int discrete)
        {
            input._hasWheelSteps = true;
            input.AddScroll(ref input._wheelSteps, axis, discrete);
        }

        protected override void AxisValue120(WlPointer eventSender, WlPointer.AxisEnum axis, int value120)
        {
            input._hasWheelSteps = true;
            input.AddScroll(ref input._wheelSteps, axis, value120 / 120f);
        }

        protected override void Frame(WlPointer eventSender) => input.ScrollFrame();
    }

    private sealed class KeyboardListener(WaylandSeatInput input) : WlKeyboard.Listener
    {
        protected override void Keymap(WlKeyboard eventSender, WlKeyboard.KeymapFormatEnum format, WaylandFd fd, uint size)
        {
            XkbKeyboard? keyboard = XkbKeyboard.TryCreate(
                fd.Consume(), size, format == WlKeyboard.KeymapFormatEnum.XkbV1);
            if (keyboard != null)
            {
                input._xkb?.Dispose();
                input._xkb = keyboard;
            }
        }

        protected override void Enter(WlKeyboard eventSender, uint serial, WlSurface surface, ReadOnlySpan<byte> keys) =>
            input.KeyboardEntered(input._connection.FindWindow(surface), serial);

        protected override void Leave(WlKeyboard eventSender, uint serial, WlSurface surface) => input.KeyboardLeft();

        protected override void Key(WlKeyboard eventSender, uint serial, uint time, uint key, WlKeyboard.KeyStateEnum state)
        {
            if (state != WlKeyboard.KeyStateEnum.Repeated)
            {
                input.KeyChanged(serial, key, state == WlKeyboard.KeyStateEnum.Pressed);
            }
        }

        protected override void Modifiers(WlKeyboard eventSender, uint serial, uint modsDepressed, uint modsLatched, uint modsLocked, uint group)
        {
            if (input._xkb is { } keyboard)
            {
                keyboard.SetModifiers(modsDepressed, modsLatched, modsLocked, group);
                input._state = input._state with { Modifiers = keyboard.ActiveModifiers };
            }
        }

        protected override void RepeatInfo(WlKeyboard eventSender, int rate, int delay)
        {
            input._repeatRate = rate;
            input._repeatDelay = delay;
        }
    }
}

[Flags]
internal enum WaylandModifiers
{
    None = 0,
    Control = 1,
    Shift = 2,
    Alt = 4,
    Super = 8,
}

/// <summary>What is held down at one moment. Never changed, so that a queued event can keep the one it belongs to.</summary>
internal sealed record WaylandInputState(
    ImmutableHashSet<Key> Keys,
    ImmutableHashSet<int> ScanCodes,
    ImmutableHashSet<MouseButton> Buttons,
    WaylandModifiers Modifiers)
{
    internal static readonly WaylandInputState Empty = new([], [], [], WaylandModifiers.None);

    internal bool IsPressed(Key key) => Keys.Contains(key) || key switch
    {
        // Sticky keys and on-screen keyboards set a modifier without pressing its key.
        Key.ControlLeft => IsSet(WaylandModifiers.Control, Key.ControlRight),
        Key.ShiftLeft => IsSet(WaylandModifiers.Shift, Key.ShiftRight),
        Key.AltLeft => IsSet(WaylandModifiers.Alt, Key.AltRight),
        Key.SuperLeft => IsSet(WaylandModifiers.Super, Key.SuperRight),
        _ => false,
    };

    /// <summary>The compositor reports the modifiers of a key after the key; the release must not wait for that.</summary>
    internal WaylandInputState Release(Key key, int scanCode) => this with
    {
        Keys = Keys.Remove(key),
        ScanCodes = ScanCodes.Remove(scanCode),
        Modifiers = Modifiers & ~(key switch
        {
            Key.ControlLeft or Key.ControlRight => WaylandModifiers.Control,
            Key.ShiftLeft or Key.ShiftRight => WaylandModifiers.Shift,
            Key.AltLeft or Key.AltRight => WaylandModifiers.Alt,
            Key.SuperLeft or Key.SuperRight => WaylandModifiers.Super,
            _ => WaylandModifiers.None,
        }),
    };

    private bool IsSet(WaylandModifiers modifier, Key otherSide) =>
        (Modifiers & modifier) != 0 && !Keys.Contains(otherSide);
}

/// <summary>The input of one window in the shape the rest of the host knows from Silk.NET.</summary>
internal sealed class WaylandInputContext : IInputContext
{
    private readonly WaylandSeatInput _seat;
    private readonly WaylandMouse _mouse;
    private readonly WaylandKeyboardDevice _keyboard;

    internal WaylandInputContext(WaylandSeatInput seat, WaylandWindow window)
    {
        _seat = seat;
        Window = window;
        Cursor = new WaylandCursor(seat, window);
        _mouse = new WaylandMouse(seat, Cursor);
        _keyboard = new WaylandKeyboardDevice(seat);
        Mice = [_mouse];
        Keyboards = [_keyboard];
    }

    internal WaylandWindow Window { get; }
    internal WaylandCursor Cursor { get; }

    public nint Handle => Window.SurfaceHandle;
    public IReadOnlyList<IMouse> Mice { get; }
    public IReadOnlyList<IKeyboard> Keyboards { get; }
    public IReadOnlyList<IGamepad> Gamepads => [];
    public IReadOnlyList<IJoystick> Joysticks => [];
    public IReadOnlyList<IInputDevice> OtherDevices => [];
    public event Action<IInputDevice, bool>? ConnectionChanged { add { } remove { } }

    internal void RaiseMove(Vector2 position) => _mouse.RaiseMove(position);
    internal void RaiseButton(MouseButton button, bool pressed, int? time) => _mouse.RaiseButton(button, pressed, time);
    internal void RaiseScroll(Vector2 steps) => _mouse.RaiseScroll(steps);
    internal void RaiseKey(Key key, int scanCode, bool pressed) => _keyboard.RaiseKey(key, scanCode, pressed);
    internal void RaiseCharacter(char character) => _keyboard.RaiseCharacter(character);

    public void Dispose() => _seat.ReleaseContext(this);

    private sealed class WaylandMouse(WaylandSeatInput seat, WaylandCursor cursor) : IMouse, ITimedMouse
    {
        private static readonly MouseButton[] s_buttons =
            [MouseButton.Left, MouseButton.Right, MouseButton.Middle, MouseButton.Button4, MouseButton.Button5];

        private Vector2 _position;

        public string Name => "Wayland pointer";
        public int Index => 0;
        public bool IsConnected => true;
        public IReadOnlyList<MouseButton> SupportedButtons => s_buttons;
        public IReadOnlyList<ScrollWheel> ScrollWheels { get; private set; } = [default];
        // A client cannot move the pointer.
        public Vector2 Position { get => _position; set { } }
        public ICursor Cursor => cursor;
        public int? ButtonTime { get; private set; }
        public int DoubleClickTime { get; set; }
        public int DoubleClickRange { get; set; }
        public bool IsButtonPressed(MouseButton btn) => seat.IsButtonPressed(btn);

        public event Action<IMouse, MouseButton>? MouseDown;
        public event Action<IMouse, MouseButton>? MouseUp;
        public event Action<IMouse, Vector2>? MouseMove;
        public event Action<IMouse, ScrollWheel>? Scroll;
        // WPF counts clicks itself.
        public event Action<IMouse, MouseButton, Vector2>? Click { add { } remove { } }
        public event Action<IMouse, MouseButton, Vector2>? DoubleClick { add { } remove { } }

        internal void RaiseMove(Vector2 position)
        {
            _position = position;
            MouseMove?.Invoke(this, position);
        }

        internal void RaiseButton(MouseButton button, bool pressed, int? time)
        {
            ButtonTime = time;
            (pressed ? MouseDown : MouseUp)?.Invoke(this, button);
        }

        internal void RaiseScroll(Vector2 steps)
        {
            var wheel = new ScrollWheel(steps.X, steps.Y);
            ScrollWheels = [wheel];
            Scroll?.Invoke(this, wheel);
        }
    }

    private sealed class WaylandKeyboardDevice(WaylandSeatInput seat) : IKeyboard
    {
        public string Name => "Wayland keyboard";
        public int Index => 0;
        public bool IsConnected => true;
        public IReadOnlyList<Key> SupportedKeys => Enum.GetValues<Key>();
        // WPF's clipboard goes through its own service.
        public string ClipboardText { get => string.Empty; set { } }
        public bool IsKeyPressed(Key key) => seat.IsKeyPressed(key);
        public bool IsScancodePressed(int scancode) => seat.IsScanCodePressed(scancode);
        public void BeginInput() { }
        public void EndInput() { }

        public event Action<IKeyboard, Key, int>? KeyDown;
        public event Action<IKeyboard, Key, int>? KeyUp;
        public event Action<IKeyboard, char>? KeyChar;

        internal void RaiseKey(Key key, int scanCode, bool pressed) =>
            (pressed ? KeyDown : KeyUp)?.Invoke(this, key, scanCode);

        internal void RaiseCharacter(char character) => KeyChar?.Invoke(this, character);
    }
}

/// <summary>The pointer's shape over one window; the compositor draws it.</summary>
internal sealed class WaylandCursor(WaylandSeatInput seat, WaylandWindow window) : ICursor
{
    private StandardCursor _standard = StandardCursor.Default;
    private CursorMode _mode = CursorMode.Normal;

    internal bool IsHidden => _mode != CursorMode.Normal;
    internal WpCursorShapeDeviceV1.ShapeEnum Shape => Translate(_standard);

    public CursorType Type { get => CursorType.Standard; set { } }

    public StandardCursor StandardCursor
    {
        get => _standard;
        set
        {
            if (_standard != value)
            {
                _standard = value;
                seat.ApplyCursor(window);
            }
        }
    }

    public CursorMode CursorMode
    {
        get => _mode;
        set
        {
            if (_mode != value)
            {
                _mode = value;
                seat.ApplyCursor(window);
            }
        }
    }

    public bool IsConfined { get => false; set { } }
    public int HotspotX { get; set; }
    public int HotspotY { get; set; }
    public RawImage Image { get; set; }
    public bool IsSupported(CursorMode mode) => mode is CursorMode.Normal or CursorMode.Hidden;
    public bool IsSupported(StandardCursor standardCursor) => true;

    internal static WpCursorShapeDeviceV1.ShapeEnum Translate(StandardCursor cursor) => cursor switch
    {
        StandardCursor.IBeam => WpCursorShapeDeviceV1.ShapeEnum.Text,
        StandardCursor.Crosshair => WpCursorShapeDeviceV1.ShapeEnum.Crosshair,
        StandardCursor.Hand => WpCursorShapeDeviceV1.ShapeEnum.Pointer,
        StandardCursor.HResize => WpCursorShapeDeviceV1.ShapeEnum.EwResize,
        StandardCursor.VResize => WpCursorShapeDeviceV1.ShapeEnum.NsResize,
        StandardCursor.NwseResize => WpCursorShapeDeviceV1.ShapeEnum.NwseResize,
        StandardCursor.NeswResize => WpCursorShapeDeviceV1.ShapeEnum.NeswResize,
        // all_scroll is in version 1 of the protocol, all_resize only in version 2.
        StandardCursor.ResizeAll => WpCursorShapeDeviceV1.ShapeEnum.AllScroll,
        StandardCursor.NotAllowed => WpCursorShapeDeviceV1.ShapeEnum.NotAllowed,
        StandardCursor.Wait => WpCursorShapeDeviceV1.ShapeEnum.Wait,
        StandardCursor.WaitArrow => WpCursorShapeDeviceV1.ShapeEnum.Progress,
        _ => WpCursorShapeDeviceV1.ShapeEnum.Default,
    };
}
