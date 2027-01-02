// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using System;
using System.Collections.Generic;
using System.Collections.Specialized;
using System.Diagnostics;
using System.Threading;
using System.Windows.Input;
using System.Windows.Automation.ProGPU;
using System.Windows.Controls.Primitives;
using System.Windows.Threading;
using MS.Internal;
using ProGPU.Wpf.Interop;

namespace System.Windows
{
    internal static class PortableWindowActivationService
    {
        private static readonly WindowActivationServiceRegistrar s_registrar = new WindowActivationServiceRegistrar();
        private static IDisposable s_registrarRegistration;
        private static bool s_nativeInputPumpBridged;
        private static Func<object, object> _activate;
        private static Func<object, object> _createHidden;
        private static Action<object> _show;
        private static Action<object> _hide;
        private static Action<object, object> _setWindowState;
        private static Action<object, string> _setTitle;
        private static Action<object, object> _setIcon;
        private static Action<object, double, double> _setClientSize;
        private static Action<object, double, double> _setPosition;
        private static Action<object, bool> _setTopmost;
        private static Action<object, bool> _setWin32TaskbarVisibility;
        private static Func<object, bool, bool> _setX11TaskbarVisibility;
        private static Action<object, object, object> _setWindowBorder;
        private static Action<object> _close;
        private static Action<object> _run;
        private static Action<object, Func<bool>> _runDialog;
        private static Action<object, Action> _releaseDialog;
        private static Action<object, object> _setOwner;
        private static Action<object> _dispose;
        private static Func<object, bool> _dragMove;
        private static Func<object, IntPtr> _getHandle;
        private static Func<IntPtr, PortableWindowRegion, bool> _setWindowRegion;
        private static Func<object, bool> _requestActivation;
        private static Func<object, double, double, bool> _showSystemMenu;
        private static Func<object, PortableWindowFrameInsets?> _getFrameInsets;
        private static Func<object, bool> _requiresSourceFixedCaption;
        private static Func<object, bool, bool> _setCloseButtonEnabled;
        private static Func<object, PortableMacWindowRequest, PortableMacWindowResult?> _applyMacWindow;
        private static Action<object, PortableTitleBarColors> _setTitleBarColors;
        private static Func<object, int> _getPointerClickCount;
        private static Func<PortableApplicationMenu, PortableMenuItem[], PortableMenuCallbacks, bool> _installMenuBar;
        private static Func<Func<Action<bool>, bool>, Action<Action>, bool> _setQuitHandler;
        private static Action<Func<Action<bool?>, bool>> _setSessionEndHandler;
        private static Func<object, IPortableAccessibilitySource, IDisposable> _attachAccessibility;
        private static Action<object, double, double, double, double> _setSizeLimits;

        internal static bool IsEnabled
        {
            get
            {
                // Registering a host is the explicit selection of portable windowing.
                // Ordinary Windows WPF has no registration and retains its native path.
                return Volatile.Read(ref _activate) != null;
            }
        }

        internal static void RegisterPortableInteropService()
        {
            s_registrarRegistration ??= PortableWpfServiceRegistry.RegisterWindowActivationService(s_registrar);
            EnsureNativeInputPumpBridged();
        }

        /// <summary>
        /// Bridges the windowing layer's native event pump (published through
        /// PortableWpfServiceRegistry, since ProGPU.Wpf only compiles against a WPF-shaped stub and
        /// cannot assign the real Dispatcher.NativeInputPump directly) into
        /// System.Windows.Threading.Dispatcher.NativeInputPump.
        ///
        /// Without this a nested Dispatcher.PushFrame has nothing to pump and returns as soon as
        /// the managed queue drains, so anything that blocks on one - Window.ShowDialog, and
        /// PortableDragDropOperation's whole drag-source loop - never observes the input it is
        /// waiting for. Subscribing (rather than only reading once) covers both orderings: this
        /// runs during PresentationFramework init, which can be before or after ProGPU.Wpf
        /// registers its pump.
        /// </summary>
        private static void EnsureNativeInputPumpBridged()
        {
            if (s_nativeInputPumpBridged)
            {
                return;
            }

            s_nativeInputPumpBridged = true;
            PortableWpfServiceRegistry.NativePoll = Dispatcher.OnNativePoll;
            PortableWpfServiceRegistry.NativeInputPumpChanged += static (_, _) => ApplyNativeInputPump();
            ApplyNativeInputPump();
        }

        private static void ApplyNativeInputPump()
        {
            Dispatcher.NativeInputWait = PortableWpfServiceRegistry.NativeInputWait;
            Dispatcher.NativeInputPump = PortableWpfServiceRegistry.NativeInputPump;
        }

        internal static void Register(
            Func<object, object> activate,
            Action<object> show = null,
            Action<object> hide = null,
            Action<object, object> setWindowState = null,
            Action<object, string> setTitle = null,
            Action<object, double, double> setClientSize = null,
            Action<object, double, double> setPosition = null,
            Action<object, bool> setTopmost = null,
            Action<object, object, object> setWindowBorder = null,
            Action<object> close = null,
            Action<object> run = null,
            Action<object> dispose = null,
            Func<object, bool> dragMove = null,
            Func<object, IntPtr> getHandle = null,
            Func<IntPtr, PortableWindowRegion, bool> setWindowRegion = null,
            Func<object, bool> requestActivation = null,
            Action<object, object> setIcon = null,
            Func<object, object> createHidden = null,
            Func<object, double, double, bool> showSystemMenu = null,
            Action<object, Func<bool>> runDialog = null,
            Action<object, object> setOwner = null,
            Action<object, Action> releaseDialog = null,
            Func<object, PortableWindowFrameInsets?> getFrameInsets = null,
            Action<object, bool> setWin32TaskbarVisibility = null,
            Func<object, bool> requiresSourceFixedCaption = null,
            Func<object, PortableMacWindowRequest, PortableMacWindowResult?> applyMacWindow = null,
            Func<object, int> getPointerClickCount = null,
            Func<PortableApplicationMenu, PortableMenuItem[], PortableMenuCallbacks, bool> installMenuBar = null,
            Func<object, IPortableAccessibilitySource, IDisposable> attachAccessibility = null,
            Action<object, double, double, double, double> setSizeLimits = null,
            Func<Func<Action<bool>, bool>, Action<Action>, bool> setQuitHandler = null,
            Action<object, PortableTitleBarColors> setTitleBarColors = null)
        {
            RegisterCallbacks(new PortableWindowActivationCallbacks(activate, show, hide,
                setWindowState, setTitle, setClientSize, setPosition, setTopmost,
                setWindowBorder, close, run, dispose, dragMove, getHandle,
                setWindowRegion, requestActivation, setIcon)
            {
                CreateHidden = createHidden, ShowSystemMenu = showSystemMenu,
                RunDialog = runDialog, SetOwner = setOwner, ReleaseDialog = releaseDialog,
                GetFrameInsets = getFrameInsets, SetWin32TaskbarVisibility = setWin32TaskbarVisibility,
                RequiresSourceFixedCaption = requiresSourceFixedCaption, ApplyMacWindow = applyMacWindow,
                GetPointerClickCount = getPointerClickCount,
                InstallMenuBar = installMenuBar,
                AttachAccessibility = attachAccessibility,
                SetSizeLimits = setSizeLimits,
                SetQuitHandler = setQuitHandler,
                SetTitleBarColors = setTitleBarColors
            });
        }

        internal static void RegisterCallbacks(PortableWindowActivationCallbacks callbacks)
        {
            ArgumentNullException.ThrowIfNull(callbacks);

            Volatile.Write(ref _show, callbacks.Show);
            Volatile.Write(ref _hide, callbacks.Hide);
            Volatile.Write(ref _setWindowState, callbacks.SetWindowState);
            Volatile.Write(ref _setTitle, callbacks.SetTitle);
            Volatile.Write(ref _setClientSize, callbacks.SetClientSize);
            Volatile.Write(ref _setPosition, callbacks.SetPosition);
            Volatile.Write(ref _setTopmost, callbacks.SetTopmost);
            Volatile.Write(ref _setWin32TaskbarVisibility, callbacks.SetWin32TaskbarVisibility);
            Volatile.Write(ref _setX11TaskbarVisibility, callbacks.SetX11TaskbarVisibility);
            Volatile.Write(ref _setWindowBorder, callbacks.SetWindowBorder);
            Volatile.Write(ref _close, callbacks.Close);
            Volatile.Write(ref _run, callbacks.Run);
            Volatile.Write(ref _runDialog, callbacks.RunDialog);
            Volatile.Write(ref _releaseDialog, callbacks.ReleaseDialog);
            Volatile.Write(ref _setOwner, callbacks.SetOwner);
            Volatile.Write(ref _setDialogOwner, callbacks.SetDialogOwner);
            Volatile.Write(ref _dispose, callbacks.Dispose);
            Volatile.Write(ref _dragMove, callbacks.DragMove);
            Volatile.Write(ref _getHandle, callbacks.GetHandle);
            Volatile.Write(ref _setWindowRegion, callbacks.SetWindowRegion);
            Volatile.Write(ref _requestActivation, callbacks.RequestActivation);
            Volatile.Write(ref _setIcon, callbacks.SetIcon);
            Volatile.Write(ref _createHidden, callbacks.CreateHidden);
            Volatile.Write(ref _showSystemMenu, callbacks.ShowSystemMenu);
            Volatile.Write(ref _getFrameInsets, callbacks.GetFrameInsets);
            Volatile.Write(ref _requiresSourceFixedCaption, callbacks.RequiresSourceFixedCaption);
            Volatile.Write(ref _setCloseButtonEnabled, callbacks.SetCloseButtonEnabled);
            Volatile.Write(ref _applyMacWindow, callbacks.ApplyMacWindow);
            Volatile.Write(ref _setTitleBarColors, callbacks.SetTitleBarColors);
            Volatile.Write(ref _getPointerClickCount, callbacks.GetPointerClickCount);
            Volatile.Write(ref _installMenuBar, callbacks.InstallMenuBar);
            Volatile.Write(ref _attachAccessibility, callbacks.AttachAccessibility);
            Volatile.Write(ref _setSizeLimits, callbacks.SetSizeLimits);
            Volatile.Write(ref _setQuitHandler, callbacks.SetQuitHandler);
            Volatile.Write(ref _setSessionEndHandler, callbacks.SetSessionEndHandler);
            Volatile.Write(ref _activate, callbacks.Activate);
        }

        internal static void Clear()
        {
            Volatile.Write(ref _activate, null);
            Volatile.Write(ref _createHidden, null);
            Volatile.Write(ref _showSystemMenu, null);
            Volatile.Write(ref _getFrameInsets, null);
            Volatile.Write(ref _requiresSourceFixedCaption, null);
            Volatile.Write(ref _setCloseButtonEnabled, null);
            Volatile.Write(ref _applyMacWindow, null);
            Volatile.Write(ref _setTitleBarColors, null);
            Volatile.Write(ref _getPointerClickCount, null);
            Volatile.Write(ref _installMenuBar, null);
            Volatile.Write(ref _attachAccessibility, null);
            Volatile.Write(ref _setSizeLimits, null);
            Volatile.Write(ref _setQuitHandler, null);
            Volatile.Write(ref _setSessionEndHandler, null);
            Volatile.Write(ref _show, null);
            Volatile.Write(ref _hide, null);
            Volatile.Write(ref _setWindowState, null);
            Volatile.Write(ref _setTitle, null);
            Volatile.Write(ref _setClientSize, null);
            Volatile.Write(ref _setPosition, null);
            Volatile.Write(ref _setTopmost, null);
            Volatile.Write(ref _setWin32TaskbarVisibility, null);
            Volatile.Write(ref _setX11TaskbarVisibility, null);
            Volatile.Write(ref _setWindowBorder, null);
            Volatile.Write(ref _close, null);
            Volatile.Write(ref _run, null);
            Volatile.Write(ref _runDialog, null);
            Volatile.Write(ref _releaseDialog, null);
            Volatile.Write(ref _setOwner, null);
            Volatile.Write(ref _dispose, null);
            Volatile.Write(ref _dragMove, null);
            Volatile.Write(ref _getHandle, null);
            Volatile.Write(ref _setWindowRegion, null);
            Volatile.Write(ref _requestActivation, null);
            Volatile.Write(ref _setIcon, null);
        }

        static PortableWindowActivationService()
    {
        // Native popups are separate windows; the Cocoa host asks this factory for a provider
        // rooted at the popup's WPF visual instead of the main window.
        PortableWpfServiceRegistry.PopupAccessibilitySourceFactory ??= root =>
            root is FrameworkElement element
                ? new Automation.ProGPU.PortableAccessibilityPeerSource(element)
                : null;
    }

    internal static bool TryActivate(Window window, out object activation, bool duringShow = true)
        {
            activation = null;

            Func<object, object> activate = Volatile.Read(ref _activate);
            if (activate == null)
            {
                return false;
            }

            if (!duringShow)
            {
                activate = Volatile.Read(ref _createHidden) ?? throw new PlatformNotSupportedException(
                    "The registered portable host does not support hidden window sources. Falling back to Windows MIL is not permitted.");
            }

            activation = activate(window) ?? throw new InvalidOperationException(
                "The registered portable window host could not activate this Window. Falling back to Windows MIL is not permitted.");

            // The host needs a window before it can listen, and needs to be told only once.
            Threading.Dispatcher dispatcher = window.Dispatcher;
            Interlocked.Exchange(ref _setSessionEndHandler, null)?.Invoke(Platform.MacOS.MacMenu.OnSessionEndQuery);
            Interlocked.Exchange(ref _setQuitHandler, null)?.Invoke(
                Platform.MacOS.MacMenu.OnQuitRequested, action => dispatcher.BeginInvoke(action));
            return true;
        }

        internal static IDisposable AttachAccessibility(object activation, Window window)
        {
            Func<object, IPortableAccessibilitySource, IDisposable> attach =
                Volatile.Read(ref _attachAccessibility);
            if (attach == null || activation == null || window == null)
            {
                return null;
            }

            PortableAccessibilityPeerSource source = new(window);
            // The host callback takes ownership of the provider and must dispose it
            // when it rejects the attachment.
            return attach(activation, source);
        }

        internal static void Show(object activation)
        {
            Volatile.Read(ref _show)?.Invoke(activation);
        }

        internal static bool TryRequestActivation(object activation)
        {
            if (activation == null)
            {
                return false;
            }

            Func<object, bool> requestActivation = Volatile.Read(ref _requestActivation);
            return requestActivation != null && requestActivation(activation);
        }

        internal static void Hide(object activation)
        {
            Volatile.Read(ref _hide)?.Invoke(activation);
        }

        internal static void SetWindowState(object activation, WindowState windowState)
        {
            Volatile.Read(ref _setWindowState)?.Invoke(activation, windowState);
        }

        internal static void SetTitle(object activation, string title)
        {
            Volatile.Read(ref _setTitle)?.Invoke(activation, title);
        }

        internal static void SetIcon(object activation, object icon)
        {
            Volatile.Read(ref _setIcon)?.Invoke(activation, icon);
        }

        private static Action<object, object> _setDialogOwner;

        internal static void SetDialogOwner(object activation, object owner)
        {
            Volatile.Read(ref _setDialogOwner)?.Invoke(activation, owner);
        }

        internal static void SetOwner(object activation, Window owner)
        {
            Action<object, object> callback = Volatile.Read(ref _setOwner) ?? throw new PlatformNotSupportedException(
                "The registered portable host does not support window ownership.");
            callback(activation, owner);
        }

        internal static void SetClientSize(object activation, double width, double height)
        {
            Volatile.Read(ref _setClientSize)?.Invoke(activation, width, height);
        }

        /// <summary>Installs the application menu bar through the host; false when it has none.</summary>
        internal static bool TryInstallMenuBar(PortableApplicationMenu application, PortableMenuItem[] items, PortableMenuCallbacks callbacks)
        {
            return Volatile.Read(ref _installMenuBar)?.Invoke(application, items, callbacks) ?? false;
        }

        /// <summary>The native click count of the press being dispatched; 0 when the host cannot say.</summary>
        internal static int GetPointerClickCount(object activation)
        {
            return activation == null ? 0 : Math.Max(0, Volatile.Read(ref _getPointerClickCount)?.Invoke(activation) ?? 0);
        }

        internal static void SetTitleBarColors(object activation, PortableTitleBarColors colors)
        {
            Volatile.Read(ref _setTitleBarColors)?.Invoke(activation, colors);
        }

        internal static bool TryApplyMacWindow(object activation, PortableMacWindowRequest request, out PortableMacWindowResult result)
        {
            result = default;
            if (activation == null ||
                Volatile.Read(ref _applyMacWindow)?.Invoke(activation, request) is not { } applied)
            {
                return false;
            }

            result = applied;
            return true;
        }

        internal static bool TryGetFrameInsets(object activation, out PortableWindowFrameInsets frame)
        {
            frame = default;
            if (activation == null ||
                Volatile.Read(ref _getFrameInsets)?.Invoke(activation) is not { } reported ||
                !reported.IsValid)
            {
                return false;
            }

            frame = reported;
            return true;
        }

        internal static bool RequiresSourceFixedCaption(object activation)
            => activation != null && Volatile.Read(ref _requiresSourceFixedCaption)?.Invoke(activation) == true;

        internal static bool SetCloseButtonEnabled(object activation, bool enabled)
            => activation != null && Volatile.Read(ref _setCloseButtonEnabled)?.Invoke(activation, enabled) == true;

        internal static void SetPosition(object activation, double left, double top)
        {
            Volatile.Read(ref _setPosition)?.Invoke(activation, left, top);
        }

        internal static bool SetTaskbarVisibility(object activation, bool visible)
        {
            if (activation == null) return false;
            if (Volatile.Read(ref _setX11TaskbarVisibility) is { } x11)
                return x11(activation, visible) && ReferenceEquals(x11, Volatile.Read(ref _setX11TaskbarVisibility));
            var win32 = Volatile.Read(ref _setWin32TaskbarVisibility);
            win32?.Invoke(activation, visible);
            return win32 != null;
        }

        /// <summary>The window's MinWidth, MinHeight, MaxWidth and MaxHeight, in device-independent units of the client area.</summary>
        internal static void SetSizeLimits(object activation, double minWidth, double minHeight, double maxWidth, double maxHeight)
        {
            Volatile.Read(ref _setSizeLimits)?.Invoke(activation, minWidth, minHeight, maxWidth, maxHeight);
        }

        internal static void SetTopmost(object activation, bool topmost)
        {
            Volatile.Read(ref _setTopmost)?.Invoke(activation, topmost);
        }

        internal static void SetWindowBorder(object activation, ResizeMode resizeMode, WindowStyle windowStyle)
        {
            Volatile.Read(ref _setWindowBorder)?.Invoke(activation, resizeMode, windowStyle);
        }

        internal static bool TryDragMove(object activation)
        {
            if (activation == null)
            {
                return false;
            }

            Func<object, bool> dragMove = Volatile.Read(ref _dragMove);
            return dragMove != null && dragMove(activation);
        }

        internal static bool TryShowSystemMenu(object activation, double desktopX, double desktopY)
        {
            return activation != null && double.IsFinite(desktopX) && double.IsFinite(desktopY) &&
                Volatile.Read(ref _showSystemMenu)?.Invoke(activation, desktopX, desktopY) == true;
        }

        internal static IntPtr GetHandle(object activation)
        {
            if (activation == null)
            {
                return IntPtr.Zero;
            }

            Func<object, IntPtr> getHandle = Volatile.Read(ref _getHandle);
            return getHandle != null ? getHandle(activation) : IntPtr.Zero;
        }

        internal static bool TrySetWindowRegion(IntPtr handle, PortableWindowRegion region)
        {
            if (handle == IntPtr.Zero || region == null)
            {
                return false;
            }

            Func<IntPtr, PortableWindowRegion, bool> setWindowRegion = Volatile.Read(ref _setWindowRegion);
            return setWindowRegion != null && setWindowRegion(handle, region);
        }

        internal static void SetActivationState(Window window, bool isActive)
        {
            if (window == null)
            {
                return;
            }

            if (isActive && !PortableModalInputScope.AllowsInput(window))
                return;

            if (!isActive)
            {
                NotifyPortableInputProvidersDeactivated(window);
            }

            bool wasActive = window.IsActive;
            window.HandleActivate(isActive);
            if (isActive)
            {
                ReportKeyboardActivation(window);
            }

            if (isActive && !wasActive)
            {
                FocusActivatedWindow(window);
            }
        }

        // The first thing WM_SETFOCUS does: the keyboard device learns which window is active. It gives the focus of an
        // element that goes away to that window. Without this report it would know the window only after the first key.
        private static void ReportKeyboardActivation(Window window)
        {
            // An Activated handler may have closed the window.
            PresentationSource source = window.IsDisposed || !window.IsActive ? null : PresentationSource.CriticalFromVisual(window);
            if (source != null)
            {
                ReportKeyboardActivation(source, RawKeyboardActions.Activate);
            }
        }

        private static void ReportKeyboardActivation(PresentationSource source, RawKeyboardActions action) =>
            ProcessInputReport(InputManager.UnsecureCurrent, new RawKeyboardInputReport(
                source,
                InputMode.Foreground,
                Environment.TickCount,
                action,
                scanCode: 0,
                isExtendedKey: false,
                isSystemKey: false,
                virtualKey: 0,
                IntPtr.Zero));

        /// <summary>
        /// WM_SETFOCUS and WM_KILLFOCUS for content in a window of another framework. Without the keyboard no element has the
        /// keyboard focus; the focus scope remembers which one had it.
        /// </summary>
        internal static void SetKeyboardActive(PresentationSource source, bool isActive)
        {
            if (isActive)
            {
                ReportKeyboardActivation(source, RawKeyboardActions.Activate);
            }
            else if (ReferenceEquals(InputManager.UnsecureCurrent.PrimaryKeyboardDevice.ActiveSource, source))
            {
                // The KeyUp goes elsewhere.
                s_keyEvents++;
                s_keyDownWasHandled = false;
                ReportKeyboardActivation(source, RawKeyboardActions.Deactivate);
            }
        }

        // What WM_SETFOCUS does after WM_ACTIVATE (HwndKeyboardInputProvider.OnSetFocus): the focus goes back to the element of
        // this window that had it, else to the window. Keys would go nowhere, or to the window that was active before.
        private static void FocusActivatedWindow(Window window)
        {
            // An Activated handler may have closed the window or moved the focus.
            if (window.IsDisposed || !window.IsActive || PresentationSource.CriticalFromVisual(window) == null ||
                HasKeyboardFocus(window))
            {
                return;
            }

            IInputElement focused = FocusManager.GetFocusedElement(window);
            if (focused != null)
            {
                Keyboard.Focus(focused);
            }

            if (!window.IsDisposed && window.IsActive && !HasKeyboardFocus(window))
            {
                Keyboard.Focus(window);
            }
        }

        private static bool HasKeyboardFocus(Window window) =>
            Keyboard.FocusedElement is DependencyObject focused && ReferenceEquals(Window.GetWindow(focused), window);

        private static void NotifyPortableInputProvidersDeactivated(Window window)
        {
            PresentationSource source = PresentationSource.CriticalFromVisual(window);
            if (source == null)
            {
                return;
            }

            source.GetInputProvider(typeof(KeyboardDevice))?.NotifyDeactivate();
            source.GetInputProvider(typeof(MouseDevice))?.NotifyDeactivate();
        }

        internal static void ProcessInput(Window window, PortableInputEventArgs input)
        {
            if (window == null || input == null)
            {
                return;
            }

            PresentationSource source = PresentationSource.CriticalFromVisual(window);
            if (source == null)
            {
                return;
            }

            input.Handled = ProcessInput(source, window, input);
        }

        // The mouse that PortableTouchScreen makes of a touch screen's first finger.
        internal static void ProcessPromotedTouchInput(PresentationSource source, PortableInputEventArgs input)
        {
            if (source != null && source.RootVisual is UIElement root)
                input.Handled = ProcessInput(source, root, input);
        }

        internal static void ProcessInput(PresentationSource source, PortableInputEventArgs input)
        {
            if (source == null || input == null)
            {
                return;
            }

            input.Handled = ProcessInput(source, source.RootVisual as UIElement, input);
        }

        // Native input retains its packet through source reports and the typed
        // point/line scroll route. It never falls back to legacy wheel units.
        internal static bool TryProcessNativePointerInput(PresentationSource source, PortablePointerInput input,
            PortableInputModifiers modifiers, out bool handled)
        {
            handled = false;
            if (source is not PortablePresentationSource portableSource || input == null ||
                (modifiers & ~(PortableInputModifiers.Shift | PortableInputModifiers.Control |
                    PortableInputModifiers.Alt | PortableInputModifiers.Super)) != 0 ||
                !double.IsFinite(input.Timestamp * 1000d) || input.Button > 4)
                return false;
            source.VerifyAccess();
            if (source.IsDisposed || (input.Kind != PortablePointerEventKind.Leave &&
                InputManager.UnsecureCurrent.PrimaryMouseDevice is not PortableMouseDevice))
                return false;

            if (input.Kind is PortablePointerEventKind.Cancel or PortablePointerEventKind.Leave)
            {
                // Hidden/modal-blocked sources still need ownership cleanup.
                // No hit-test, activation, capture redirection or synthetic up.
                using PortableKeyboardDevice.EventModifierScope scope =
                    InputManager.UnsecureCurrent.PrimaryKeyboardDevice is PortableKeyboardDevice keyboard
                        ? keyboard.PushEventModifiers(ToEventModifierKeys(modifiers)) : default;
                if (input.Kind == PortablePointerEventKind.Cancel)
                    portableSource.CancelNativePointerInput(NativePointerTimestamp(input.Timestamp), input);
                else
                    InputManager.UnsecureCurrent.PrimaryMouseDevice.LeavePortableSource(
                        portableSource, NativePointerTimestamp(input.Timestamp), input);
                handled = true;
                return true;
            }
            if (source.RootVisual is not UIElement root)
                return false;

            if (input.Kind == PortablePointerEventKind.Scroll)
            {
                using PortableKeyboardDevice.EventModifierScope scope =
                    InputManager.UnsecureCurrent.PrimaryKeyboardDevice is PortableKeyboardDevice keyboard
                        ? keyboard.PushEventModifiers(ToEventModifierKeys(modifiers)) : default;
                return PortableScroll.TryProcess(portableSource, input, out handled);
            }

            PortableInputEventKind kind;
            switch (input.Kind)
            {
                case PortablePointerEventKind.Move:
                case PortablePointerEventKind.Drag:
                case PortablePointerEventKind.Enter:
                    kind = PortableInputEventKind.MouseMove;
                    break;
                case PortablePointerEventKind.Down:
                    kind = PortableInputEventKind.MouseDown;
                    break;
                case PortablePointerEventKind.Up:
                    kind = PortableInputEventKind.MouseUp;
                    break;
                default:
                    return false;
            }

            PortableMouseButton button = input.Button switch
            {
                0 => PortableMouseButton.Left, 1 => PortableMouseButton.Right,
                2 => PortableMouseButton.Middle, 3 => PortableMouseButton.XButton1,
                4 => PortableMouseButton.XButton2, _ => PortableMouseButton.None
            };
            handled = ProcessInput(source, root, new PortableInputEventArgs(kind,
                x: input.X, y: input.Y, button: button, modifiers: modifiers, nativePointer: input));
            return true;
        }

        internal static PortablePointerInput GetNativePointerInput(MouseEventArgs input) =>
            PortableMouseEvents.GetNativePointer(input);

        internal static int NativePointerTimestamp(double seconds)
        {
            double milliseconds = Math.Truncate(seconds * 1000d);
            if (!double.IsFinite(milliseconds) || seconds < 0)
                throw new ArgumentOutOfRangeException(nameof(seconds));
            // WPF timestamps use the wrapping signed 32-bit millisecond domain.
            // Retain the full original native double beside the routed event.
            return unchecked((int)(uint)(milliseconds % 4294967296d));
        }

        internal static int ProcessDragDropEvent(
            Window window,
            int dragDropEventKind,
            IPortableClipboardData data,
            double x,
            double y,
            int allowedEffects,
            int acceptedEffect)
        {
            if (window == null || data == null || !PortableModalInputScope.AllowsInput(window))
            {
                return (int)DragDropEffects.None;
            }

            // A drag that this application handed to the system comes back as one from outside: its windows get
            // the data itself, all of its formats, as they do on Windows.
            IDataObject source = data is PortableClipboardData own ? own.Source : new PortableSystemDataObject(data);
            DataObject dataObject = source as DataObject ?? new DataObject(source);

            DragDropEffects mappedAllowedEffects = ToDragDropEffects(allowedEffects, DragDropEffects.Copy);
            DragDropEffects mappedAcceptedEffect = ToDragDropEffects(acceptedEffect, DragDropEffects.None);
            // A host that learns only of the drop has moved the pointer there first.
            Point point = double.IsNaN(x) || double.IsNaN(y)
                ? Mouse.GetPosition(window)
                : new Point(ToInputCoordinate(x), ToInputCoordinate(y));
            DragDropEffects result = DragDrop.ProcessPortableWindowDragDrop(
                window,
                ToDragDropRoutedEvent(dragDropEventKind),
                dataObject,
                DragDropKeyStates.None,
                mappedAllowedEffects,
                mappedAcceptedEffect,
                point);
            return (int)result;
        }

        // A key whose KeyDown was handled types nothing: Windows makes no WM_CHAR of it. Hosts send the text of a key
        // right after its KeyDown either way. Text without a key, as from an on-screen keyboard, is not affected.
        [ThreadStatic]
        private static bool s_keyDownWasHandled;

        // Counts KeyDown and KeyUp.
        [ThreadStatic]
        private static uint s_keyEvents;

        private static bool ProcessKeyDown(InputManager inputManager, PresentationSource source, PortableInputEventArgs input, int timestamp)
        {
            uint keyEvent = ++s_keyEvents;
            bool handled = ProcessKeyboardInput(inputManager, source, input, timestamp, isDown: true);
            // Set only now: a handler may run a nested loop (a dialog) with keys of its own.
            s_keyDownWasHandled = handled;
            if (handled && s_keyEvents != keyEvent)
            {
                // That loop had the KeyUp that ends the state. The host may still send this key's text when the call returns; what
                // comes after that, for example from an input method, has no key and must not be lost.
                uint lastKeyEvent = s_keyEvents;
                Dispatcher.CurrentDispatcher.BeginInvoke(DispatcherPriority.Send, () =>
                {
                    if (s_keyEvents == lastKeyEvent)
                        s_keyDownWasHandled = false;
                });
            }
            return handled;
        }

        private static bool ProcessInput(PresentationSource source, UIElement rootHitTestElement, PortableInputEventArgs input)
        {
            if (source.IsDisposed || !IsModalInputAllowed(rootHitTestElement))
                return true;

            InputManager inputManager = InputManager.UnsecureCurrent;
            // Keep each event's modifier snapshot through source callbacks. A
            // nested keyboard/text event gets its own snapshot; unwinding only
            // restores the outer aggregate, never the physical key-state cache.
            using PortableKeyboardDevice.EventModifierScope modifiers =
                inputManager.PrimaryKeyboardDevice is PortableKeyboardDevice keyboard
                    ? keyboard.PushEventModifiers(ToEventModifierKeys(input.Modifiers))
                    : default;
            if (IsMouseInputKind(input.Kind) && Mouse.Captured != null &&
                !IsModalInputElementAllowed(Mouse.Captured))
                return true;
            if (!IsMouseInputKind(input.Kind) && Keyboard.FocusedElement != null &&
                !IsModalInputElementAllowed(Keyboard.FocusedElement))
                return true;
            int timestamp = input.NativePointer is { } nativePointer
                ? NativePointerTimestamp(nativePointer.Timestamp) : input.Timestamp ?? Environment.TickCount;
            PresentationSource mouseInputSource = source;
            UIElement mouseRootHitTestElement = rootHitTestElement;
            Point mouseRootPoint = new Point(input.X, input.Y);
            if (IsMouseInputKind(input.Kind))
            {
                ResolveCapturedMouseInputRoute(
                    inputManager,
                    source,
                    rootHitTestElement,
                    mouseRootPoint,
                    out mouseInputSource,
                    out mouseRootHitTestElement,
                    out mouseRootPoint);
            }
            RawMouseActions mouseActivation = GetMouseActivationAction(inputManager, mouseInputSource);

            // Capture can redirect an otherwise admitted event to another source.
            if (!IsModalInputAllowed(mouseRootHitTestElement))
                return true;

            switch (input.Kind)
            {
                case PortableInputEventKind.KeyDown:
                    return ProcessKeyDown(inputManager, source, input, timestamp);
                case PortableInputEventKind.KeyUp:
                    s_keyEvents++;
                    s_keyDownWasHandled = false;
                    return ProcessKeyboardInput(inputManager, source, input, timestamp, isDown: false);
                case PortableInputEventKind.TextInput:
                    return s_keyDownWasHandled || ProcessTextInput(inputManager, source, input, timestamp);
                case PortableInputEventKind.MouseMove:
                    return ProcessMouseInput(inputManager, mouseInputSource, source, mouseRootHitTestElement, mouseRootPoint, input, timestamp, mouseActivation | RawMouseActions.AbsoluteMove);
                case PortableInputEventKind.MouseDown:
                    if (input.Button == PortableMouseButton.Left &&
                        rootHitTestElement is Window window &&
                        window.TryBeginPortableChromeDrag(mouseRootPoint, input.NativePointer?.ClickCount ?? 1, timestamp))
                    {
                        return true;
                    }

                    return TryGetMouseButtonAction(input.Button, isDown: true, out RawMouseActions mouseDownAction)
                        && ProcessMouseInput(inputManager, mouseInputSource, source, mouseRootHitTestElement, mouseRootPoint, input, timestamp, mouseActivation | RawMouseActions.AbsoluteMove | mouseDownAction);
                case PortableInputEventKind.MouseUp:
                    return TryGetMouseButtonAction(input.Button, isDown: false, out RawMouseActions mouseUpAction)
                        && ProcessMouseInput(inputManager, mouseInputSource, source, mouseRootHitTestElement, mouseRootPoint, input, timestamp,
                            mouseActivation | mouseUpAction | (input.NativePointer != null ? RawMouseActions.AbsoluteMove : RawMouseActions.None));
                case PortableInputEventKind.MouseWheel:
                    int wheel = ToMouseWheelDelta(input.DeltaY);
                    return wheel != 0
                        && ProcessMouseInput(inputManager, mouseInputSource, source, mouseRootHitTestElement, mouseRootPoint, input, timestamp, mouseActivation | RawMouseActions.AbsoluteMove | RawMouseActions.VerticalWheelRotate, wheel);
                default:
                    return false;
            }
        }

        internal static bool IsModalInputAllowed(UIElement root)
        {
            if (!PortableModalInputScope.IsActive) return true;
            UIElement fast = root;
            while (root != null)
            {
                if (root is Window window) return !window.IsDisposed && PortableModalInputScope.AllowsInput(window);
                root = GetPopupInputOwnerRoot(root);
                fast = GetPopupInputOwnerRoot(GetPopupInputOwnerRoot(fast));
                // Reject malformed owner cycles without per-pointer scratch allocations.
                if (root != null && ReferenceEquals(root, fast)) return false;
            }
            return PortableModalInputScope.AllowsInput(null);
        }

        private static UIElement GetPopupInputOwnerRoot(UIElement root)
        {
            PresentationSource owner = root is PopupRoot popupRoot && popupRoot.Parent is Popup popup
                ? popup.PortableInputOwnerSource : null;
            return owner != null && !owner.IsDisposed ? owner.RootVisual as UIElement : null;
        }

        private static bool IsModalInputElementAllowed(IInputElement element)
        {
            if (!PortableModalInputScope.IsActive) return true;
            DependencyObject visual = element is DependencyObject dependencyObject
                ? InputElement.GetContainingVisual(dependencyObject) : null;
            return visual != null && IsModalInputAllowed(
                PresentationSource.CriticalFromVisual(visual)?.RootVisual as UIElement);
        }

        internal static void PrepareForModalInput()
        {
            InputManager manager = InputManager.UnsecureCurrent;
            PresentationSource keyboardSource = manager.PrimaryKeyboardDevice.ActiveSource;
            if (keyboardSource != null && !IsModalInputAllowed(keyboardSource.RootVisual as UIElement))
                keyboardSource.GetInputProvider(typeof(KeyboardDevice))?.NotifyDeactivate();
            PresentationSource mouseSource = manager.PrimaryMouseDevice.ActiveSource;
            if (mouseSource != null && !IsModalInputAllowed(mouseSource.RootVisual as UIElement))
                mouseSource.GetInputProvider(typeof(MouseDevice))?.NotifyDeactivate();
            if (Mouse.Captured != null && !IsModalInputElementAllowed(Mouse.Captured))
                Mouse.Capture(null);
            if (Keyboard.FocusedElement != null && !IsModalInputElementAllowed(Keyboard.FocusedElement))
                Keyboard.ClearFocus();
        }

        internal static IDisposable CaptureModalInputRestoreState()
        {
            IInputElement focus = Keyboard.FocusedElement;
            DependencyObject visual = focus is DependencyObject element
                ? InputElement.GetContainingVisual(element) : null;
            PresentationSource source = visual != null ? PresentationSource.CriticalFromVisual(visual) : null;
            Window window = GetModalInputOwnerWindow(source?.RootVisual as UIElement);
            if (window != null && (window.IsDisposed || !window.IsActive)) window = null;
            if (window == null && Application.Current is Application application && application.Dispatcher.CheckAccess())
            {
                WindowCollection windows = application.Windows;
                for (int i = 0; i < windows.Count; i++)
                {
                    Window candidate = windows[i];
                    if (candidate.Dispatcher.CheckAccess() && !candidate.IsDisposed && candidate.IsActive)
                    {
                        window = candidate;
                        break;
                    }
                }
            }
            return new ModalInputRestoreState(window, source, focus);
        }

        // Drop targets in separately surfaced popups activate their real owner, not a
        // placement target or an HWND inferred from the portable presentation identity.
        internal static bool TryActivateInputOwner(PresentationSource source)
        {
            if (source == null || !source.CheckAccess() || source.IsDisposed ||
                !PointUtil.IsPortablePresentationSource(source)) return false;
            Window window = GetModalInputOwnerWindow(source.RootVisual as UIElement);
            return window != null && window.Dispatcher.CheckAccess() && !window.IsDisposed &&
                window.PortableWindowActivation != null && window.IsVisible && window.IsEnabled &&
                PortableModalInputScope.AllowsInput(window) && window.Activate();
        }

        private static Window GetModalInputOwnerWindow(UIElement root)
        {
            UIElement fast = root;
            while (root != null && root is not Window)
            {
                root = GetPopupInputOwnerRoot(root);
                fast = GetPopupInputOwnerRoot(GetPopupInputOwnerRoot(fast));
                if (root != null && ReferenceEquals(root, fast)) { root = null; break; }
            }
            return root as Window;
        }

        private sealed class ModalInputRestoreState : IDisposable
        {
            private readonly int _threadId = Environment.CurrentManagedThreadId;
            private Window _window;
            private PresentationSource _source;
            private IInputElement _focus;

            internal ModalInputRestoreState(Window window, PresentationSource source, IInputElement focus)
            {
                _window = window;
                _source = source;
                _focus = focus;
            }

            public void Dispose()
            {
                if (_threadId != Environment.CurrentManagedThreadId)
                    throw new InvalidOperationException("Dialog focus restoration requires its source thread.");
                Window window = _window;
                PresentationSource source = _source;
                IInputElement focus = _focus;
                _window = null;
                _source = null;
                _focus = null;
                if (window == null || window.IsDisposed || !window.IsVisible || !window.IsEnabled ||
                    window.PortableWindowActivation == null || !PortableModalInputScope.AllowsInput(window) ||
                    !PortableModalInputScope.IsNativeInputPolicySynchronized) return;
                // Native admission is required; never manufacture IsActive or
                // restore a detached/moved element into another source.
                if (!TryRequestActivation(window.PortableWindowActivation) || window.IsDisposed ||
                    !window.IsVisible || !PortableModalInputScope.AllowsInput(window)) return;
                if (source == null || source.IsDisposed || focus is not DependencyObject element ||
                    !ReferenceEquals(GetModalInputOwnerWindow(source.RootVisual as UIElement), window) ||
                    !IsModalInputElementAllowed(focus)) return;
                DependencyObject visual = InputElement.GetContainingVisual(element);
                if (visual != null && ReferenceEquals(PresentationSource.CriticalFromVisual(visual), source))
                    Keyboard.Focus(focus);
            }
        }

        private static bool IsMouseInputKind(PortableInputEventKind kind)
        {
            return kind == PortableInputEventKind.MouseMove ||
                kind == PortableInputEventKind.MouseDown ||
                kind == PortableInputEventKind.MouseUp ||
                kind == PortableInputEventKind.MouseWheel;
        }

        private static void ResolveCapturedMouseInputRoute(
            InputManager inputManager,
            PresentationSource reportedSource,
            UIElement reportedRootHitTestElement,
            Point reportedRootPoint,
            out PresentationSource inputSource,
            out UIElement rootHitTestElement,
            out Point rootPoint)
        {
            inputSource = reportedSource;
            rootHitTestElement = reportedRootHitTestElement;
            rootPoint = reportedRootPoint;

            MouseDevice mouseDevice = inputManager.PrimaryMouseDevice;
            if (mouseDevice?.CapturedMode != CaptureMode.Element ||
                mouseDevice.Captured is not DependencyObject capturedElement)
            {
                return;
            }

            DependencyObject capturedVisual = InputElement.GetContainingVisual(capturedElement);
            PresentationSource capturedSource = capturedVisual != null
                ? PresentationSource.CriticalFromVisual(capturedVisual)
                : null;
            if (capturedSource == null ||
                capturedSource.RootVisual is not UIElement capturedRootHitTestElement ||
                ReferenceEquals(capturedSource, reportedSource))
            {
                return;
            }

            Point reportedClientPoint = PointUtil.RootToClient(reportedRootPoint, reportedSource);
            Point screenPoint = PointUtil.ClientToScreen(reportedClientPoint, reportedSource);
            Point capturedClientPoint = PointUtil.ScreenToClient(screenPoint, capturedSource);
            Point capturedRootPoint = PointUtil.TryClientToRoot(
                capturedClientPoint,
                capturedSource,
                throwOnError: false,
                out bool success);
            if (!success)
            {
                return;
            }

            inputSource = capturedSource;
            rootHitTestElement = capturedRootHitTestElement;
            rootPoint = capturedRootPoint;
        }

        private static RawMouseActions GetMouseActivationAction(InputManager inputManager, PresentationSource source)
        {
            return ReferenceEquals(inputManager.PrimaryMouseDevice?.ActiveSource, source)
                ? RawMouseActions.None
                : RawMouseActions.Activate;
        }

        private static bool ProcessKeyboardInput(
            InputManager inputManager,
            PresentationSource source,
            PortableInputEventArgs input,
            int timestamp,
            bool isDown)
        {
            if (!TryGetKey(input.Key, out Key key) || key == Key.None)
            {
                return false;
            }

            if (inputManager.PrimaryKeyboardDevice is PortableKeyboardDevice keyboardDevice)
            {
                UpdateModifierKeyStates(keyboardDevice, input.Modifiers);
                keyboardDevice.SetKeyStates(key, isDown ? KeyStates.Down : KeyStates.None);
            }

            RawKeyboardInputReport report = new RawKeyboardInputReport(
                source,
                InputMode.Foreground,
                timestamp,
                RawKeyboardActions.Activate | (isDown ? RawKeyboardActions.KeyDown : RawKeyboardActions.KeyUp),
                input.ScanCode,
                IsExtendedKey(key),
                IsSystemKey(key, input.Modifiers),
                KeyInterop.VirtualKeyFromKey(key),
                IntPtr.Zero);

            return ProcessInputReport(inputManager, report);
        }

        private static bool ProcessTextInput(
            InputManager inputManager,
            PresentationSource source,
            PortableInputEventArgs input,
            int timestamp)
        {
            if (input.Character is not char character)
            {
                return false;
            }

            RawTextInputReport report = new RawTextInputReport(
                source,
                InputMode.Foreground,
                timestamp,
                isDeadCharacter: false,
                isSystemCharacter: (input.Modifiers & PortableInputModifiers.Alt) == PortableInputModifiers.Alt,
                isControlCharacter: char.IsControl(character),
                character);

            return ProcessInputReport(inputManager, report);
        }

        private static bool ProcessMouseInput(
            InputManager inputManager,
            PresentationSource source,
            PresentationSource originSource,
            UIElement rootHitTestElement,
            Point rootPoint,
            PortableInputEventArgs input,
            int timestamp,
            RawMouseActions actions,
            int wheel = 0)
        {
            Point? nativeClientPoint = input.NativePointer == null ? null : PointUtil.RootToClient(rootPoint, source);
            if (nativeClientPoint is Point nativePoint && (!double.IsFinite(nativePoint.X) || !double.IsFinite(nativePoint.Y)))
                throw new ArgumentOutOfRangeException(nameof(rootPoint));
            if (inputManager.PrimaryMouseDevice is PortableMouseDevice mouseDevice &&
                TryGetMouseButton(input.Button, out MouseButton mouseButton))
            {
                if ((actions & GetMouseButtonPressAction(mouseButton)) != 0)
                {
                    mouseDevice.SetButtonState(mouseButton, MouseButtonState.Pressed, originSource, source);
                }
                else if ((actions & GetMouseButtonReleaseAction(mouseButton)) != 0)
                {
                    mouseDevice.SetButtonState(mouseButton, MouseButtonState.Released, originSource, source);
                }
            }

            if (input.NativePointer == null && originSource is PortablePresentationSource portableOrigin)
                (inputManager.PrimaryMouseDevice as PortableMouseDevice)?.SetPointerOrigin(portableOrigin);

            Point clientPoint = nativeClientPoint ?? ToMouseClientPoint(source, rootHitTestElement, rootPoint);
            RawMouseInputReport report = input.NativePointer != null
                ? new PortableMouseInputReport(InputMode.Foreground, timestamp, source, actions,
                    ToInputCoordinate(clientPoint.X), ToInputCoordinate(clientPoint.Y), wheel, IntPtr.Zero,
                    clientPoint, input.NativePointer, originSource as PortablePresentationSource)
                : new RawMouseInputReport(
                InputMode.Foreground,
                timestamp,
                source,
                actions,
                ToInputCoordinate(clientPoint.X),
                ToInputCoordinate(clientPoint.Y),
                wheel,
                IntPtr.Zero);

            return ProcessInputReport(inputManager, report);
        }

        private static Point ToMouseClientPoint(PresentationSource source, UIElement rootHitTestElement, Point rootPoint)
        {
            if (source?.CompositionTarget == null)
            {
                return rootPoint;
            }

            Point clientPoint = PointUtil.RootToClient(rootPoint, source);
            bool rootHit = (clientPoint.X < 0.0 || clientPoint.Y < 0.0) &&
                IsHitTestableRootPoint(rootHitTestElement, source, rootPoint);
            if ((clientPoint.X < 0.0 || clientPoint.Y < 0.0) &&
                rootHit)
            {
                clientPoint = new Point(
                    Math.Max(0.0, clientPoint.X),
                    Math.Max(0.0, clientPoint.Y));
            }

            return clientPoint;
        }

        private static bool IsHitTestableRootPoint(UIElement rootHitTestElement, PresentationSource source, Point rootPoint)
        {
            if (rootHitTestElement?.InputHitTest(rootPoint) != null)
            {
                return true;
            }

            return source?.RootVisual is UIElement root &&
                !ReferenceEquals(root, rootHitTestElement) &&
                root.InputHitTest(rootPoint) != null;
        }

        private static bool ProcessInputReport(InputManager inputManager, InputReport report)
        {
            InputReportEventArgs input = new InputReportEventArgs(null, report)
            {
                RoutedEvent = InputManager.PreviewInputReportEvent
            };

            return inputManager.ProcessInput(input);
        }

        private static DragDropEffects ToDragDropEffects(int value, DragDropEffects fallback)
        {
            var effects = (DragDropEffects)value;
            return DragDrop.IsValidDragDropEffects(effects) ? effects : fallback;
        }

        private static RoutedEvent ToDragDropRoutedEvent(int dragDropEventKind)
        {
            return dragDropEventKind switch
            {
                1 => DragDrop.DragEnterEvent,
                2 => DragDrop.DragOverEvent,
                3 => DragDrop.DragLeaveEvent,
                _ => DragDrop.DropEvent
            };
        }

        private static void UpdateModifierKeyStates(PortableKeyboardDevice keyboardDevice, PortableInputModifiers modifiers)
        {
            SetModifierKeyState(keyboardDevice, Key.LeftShift, modifiers, PortableInputModifiers.Shift);
            SetModifierKeyState(keyboardDevice, Key.RightShift, modifiers, PortableInputModifiers.Shift);
            SetModifierKeyState(keyboardDevice, Key.LeftCtrl, modifiers, PortableInputModifiers.Control);
            SetModifierKeyState(keyboardDevice, Key.RightCtrl, modifiers, PortableInputModifiers.Control);
            SetModifierKeyState(keyboardDevice, Key.LeftAlt, modifiers, PortableInputModifiers.Alt);
            SetModifierKeyState(keyboardDevice, Key.RightAlt, modifiers, PortableInputModifiers.Alt);
            SetModifierKeyState(keyboardDevice, Key.LWin, modifiers, PortableInputModifiers.Super);
            SetModifierKeyState(keyboardDevice, Key.RWin, modifiers, PortableInputModifiers.Super);
        }

        private static ModifierKeys ToEventModifierKeys(PortableInputModifiers modifiers)
        {
            ModifierKeys result = ModifierKeys.None;
            if ((modifiers & PortableInputModifiers.Alt) != 0) result |= ModifierKeys.Alt;
            if ((modifiers & PortableInputModifiers.Control) != 0) result |= ModifierKeys.Control;
            if ((modifiers & PortableInputModifiers.Shift) != 0) result |= ModifierKeys.Shift;
            // Keyboard.Modifiers excludes the Windows/Super key on the native
            // source path too. Host Command-to-Control normalization is separate.
            return result;
        }

        private static void SetModifierKeyState(
            PortableKeyboardDevice keyboardDevice,
            Key key,
            PortableInputModifiers modifiers,
            PortableInputModifiers modifier)
        {
            keyboardDevice.SetKeyStates(
                key,
                (modifiers & modifier) == modifier ? KeyStates.Down : KeyStates.None);
        }

        private static bool TryGetKey(string keyName, out Key key)
        {
            key = Key.None;
            if (string.IsNullOrWhiteSpace(keyName))
            {
                return false;
            }

            if (Enum.TryParse(keyName, ignoreCase: false, out key))
            {
                return true;
            }

            switch (keyName)
            {
                case "Backspace":
                    key = Key.Back;
                    return true;
                case "ShiftLeft":
                    key = Key.LeftShift;
                    return true;
                case "ShiftRight":
                    key = Key.RightShift;
                    return true;
                case "ControlLeft":
                    key = Key.LeftCtrl;
                    return true;
                case "ControlRight":
                    key = Key.RightCtrl;
                    return true;
                case "AltLeft":
                    key = Key.LeftAlt;
                    return true;
                case "AltRight":
                    key = Key.RightAlt;
                    return true;
                case "SuperLeft":
                    key = Key.LWin;
                    return true;
                case "SuperRight":
                    key = Key.RWin;
                    return true;
            }

            if (keyName.Length == 7 &&
                keyName.StartsWith("Number", StringComparison.Ordinal) &&
                char.IsDigit(keyName[6]))
            {
                return Enum.TryParse("D" + keyName[6], ignoreCase: false, out key);
            }

            if (keyName.Length == 7 &&
                keyName.StartsWith("Keypad", StringComparison.Ordinal) &&
                char.IsDigit(keyName[6]))
            {
                return Enum.TryParse("NumPad" + keyName[6], ignoreCase: false, out key);
            }

            return false;
        }

        private static bool TryGetMouseButtonAction(
            PortableMouseButton portableButton,
            bool isDown,
            out RawMouseActions action)
        {
            action = RawMouseActions.None;
            if (!TryGetMouseButton(portableButton, out MouseButton button))
            {
                return false;
            }

            action = isDown ? GetMouseButtonPressAction(button) : GetMouseButtonReleaseAction(button);
            return action != RawMouseActions.None;
        }

        private static bool TryGetMouseButton(PortableMouseButton portableButton, out MouseButton button)
        {
            switch (portableButton)
            {
                case PortableMouseButton.Left:
                    button = MouseButton.Left;
                    return true;
                case PortableMouseButton.Right:
                    button = MouseButton.Right;
                    return true;
                case PortableMouseButton.Middle:
                    button = MouseButton.Middle;
                    return true;
                case PortableMouseButton.XButton1:
                    button = MouseButton.XButton1;
                    return true;
                case PortableMouseButton.XButton2:
                    button = MouseButton.XButton2;
                    return true;
                default:
                    button = MouseButton.Left;
                    return false;
            }
        }

        private static RawMouseActions GetMouseButtonPressAction(MouseButton button)
        {
            return button switch
            {
                MouseButton.Left => RawMouseActions.Button1Press,
                MouseButton.Right => RawMouseActions.Button2Press,
                MouseButton.Middle => RawMouseActions.Button3Press,
                MouseButton.XButton1 => RawMouseActions.Button4Press,
                MouseButton.XButton2 => RawMouseActions.Button5Press,
                _ => RawMouseActions.None
            };
        }

        private static RawMouseActions GetMouseButtonReleaseAction(MouseButton button)
        {
            return button switch
            {
                MouseButton.Left => RawMouseActions.Button1Release,
                MouseButton.Right => RawMouseActions.Button2Release,
                MouseButton.Middle => RawMouseActions.Button3Release,
                MouseButton.XButton1 => RawMouseActions.Button4Release,
                MouseButton.XButton2 => RawMouseActions.Button5Release,
                _ => RawMouseActions.None
            };
        }

        private static bool IsExtendedKey(Key key)
        {
            return key == Key.RightAlt ||
                key == Key.RightCtrl ||
                key == Key.Insert ||
                key == Key.Delete ||
                key == Key.Home ||
                key == Key.End ||
                key == Key.Prior ||
                key == Key.Next ||
                key == Key.Left ||
                key == Key.Right ||
                key == Key.Up ||
                key == Key.Down;
        }

        private static bool IsSystemKey(Key key, PortableInputModifiers modifiers)
        {
            // Windows sends F10 as a system key with any modifiers; the context menu, tool tip and menu bar keys look for that.
            return key == Key.LeftAlt ||
                key == Key.RightAlt ||
                key == Key.F10 ||
                (modifiers & PortableInputModifiers.Alt) == PortableInputModifiers.Alt;
        }

        private static int ToMouseWheelDelta(double delta)
        {
            return ToInputCoordinate(delta * Mouse.MouseWheelDeltaForOneLine);
        }

        private static int ToInputCoordinate(double value)
        {
            if (double.IsNaN(value))
            {
                return 0;
            }

            if (value >= int.MaxValue)
            {
                return int.MaxValue;
            }

            if (value <= int.MinValue)
            {
                return int.MinValue;
            }

            return (int)Math.Round(value);
        }

        internal static void Close(object activation)
        {
            Volatile.Read(ref _close)?.Invoke(activation);
        }

        internal static bool TryRun(Window window)
        {
            if (window == null)
            {
                return false;
            }

            object activation = window.PortableWindowActivation;
            if (activation == null)
            {
                return false;
            }

            Action<object> run = Volatile.Read(ref _run);
            if (run == null)
            {
                throw new InvalidOperationException(
                    "The active portable window host has no run-loop callback. Falling back to the Windows application loop is not permitted.");
            }

            run(activation);
            return true;
        }

        internal static Action<object, Func<bool>> GetDialogRunCallback()
        {
            return Volatile.Read(ref _runDialog) ?? throw new PlatformNotSupportedException(
                "The portable window host does not support a source-controlled dialog run loop.");
        }

        internal static Action<object, Action> GetDialogReleaseCallback()
        {
            return Volatile.Read(ref _releaseDialog) ?? throw new PlatformNotSupportedException(
                "The portable window host does not support native dialog release completion.");
        }

        internal static void FlushDispatcherOperations(object window, DispatcherPriority markerPriority)
        {
            FlushDispatcherOperations(window, markerPriority, Timeout.InfiniteTimeSpan);
        }

        internal static bool FlushDispatcherOperations(object window, DispatcherPriority markerPriority, TimeSpan timeout)
        {
            if (window is not Window typedWindow ||
                typedWindow.Dispatcher == null ||
                typedWindow.Dispatcher.HasShutdownStarted ||
                typedWindow.Dispatcher.HasShutdownFinished)
            {
                return false;
            }

            // Invalid timeout/priority and disabled-processing calls retain the
            // original marker path and its exception behavior. Keep that path
            // in a separate method so its captured callbacks are not allocated
            // before this allocation-free empty-queue check.
            // A zero/sub-millisecond timeout promotes its Send-priority timer
            // immediately; do not turn that original timeout into success.
            bool canShortcutTimeout = timeout == Timeout.InfiniteTimeSpan ||
                (timeout.TotalMilliseconds >= 1 && timeout.TotalMilliseconds <= Int32.MaxValue);
            if (canShortcutTimeout && typedWindow.Dispatcher.CanCompletePortableFlushWithoutFrame(markerPriority))
            {
                return true;
            }

            return FlushDispatcherOperationsWithFrame(typedWindow.Dispatcher, markerPriority, timeout);
        }

        internal static bool FlushDispatcherOperationsWithFrame(Dispatcher dispatcher, DispatcherPriority markerPriority, TimeSpan timeout)
        {
            bool markerReached = false;
            DispatcherFrame frame = new DispatcherFrame();
            DispatcherOperation markerOperation = dispatcher.BeginInvoke(
                markerPriority,
                (DispatcherOperationCallback)delegate(object state)
                {
                    markerReached = true;
                    ((DispatcherFrame)state).EndFromRunningOperation();
                    return null;
                },
                frame);
            DispatcherTimer timer = null;
            DispatcherHookEventHandler operationCompleted = null;
            FlushOvertakingLimit overtaking = null;
            if (timeout == Timeout.InfiniteTimeSpan)
            {
                overtaking = new FlushOvertakingLimit(dispatcher.Hooks, frame);
            }
            else
            {
                // The timer alone does not keep the limit on Windows. It is a WM_TIMER there, which the system delivers
                // only when no other message waits, and a busy dispatcher always has its own next message in the queue.
                long start = Stopwatch.GetTimestamp();
                operationCompleted = (_, _) =>
                {
                    if (Stopwatch.GetElapsedTime(start) >= timeout)
                    {
                        frame.EndFromRunningOperation();
                    }
                };
                dispatcher.Hooks.OperationCompleted += operationCompleted;

                timer = new DispatcherTimer(DispatcherPriority.Send, dispatcher)
                {
                    Interval = timeout
                };
                timer.Tick += delegate
                {
                    timer.Stop();
                    frame.EndFromRunningOperation();
                };
                timer.Start();
            }

            try
            {
                Dispatcher.PushFrame(frame);
            }
            finally
            {
                timer?.Stop();
                overtaking?.Dispose();
                if (operationCompleted != null)
                {
                    dispatcher.Hooks.OperationCompleted -= operationCompleted;
                }
            }

            if (!markerReached && markerOperation.Status == DispatcherOperationStatus.Pending)
            {
                markerOperation.Abort();
            }

            return markerReached;
        }

        /// <summary>
        /// Ends a flush without a time limit when the marker would never come.
        /// </summary>
        /// <remarks>
        /// What was queued before the marker, a first layout say, runs to its end however long it takes. Operations posted
        /// later with a higher priority overtake the marker. Work of that kind that always posts its successor never lets it
        /// run, so the flush ends once nothing else has run for a while. The host comes back to the rest in its next turn.
        /// </remarks>
        private sealed class FlushOvertakingLimit : IDisposable
        {
            private static readonly TimeSpan s_limit = TimeSpan.FromSeconds(1);

            private readonly DispatcherHooks _hooks;
            private readonly DispatcherFrame _frame;
            private readonly HashSet<DispatcherOperation> _later = new();
            private long _start = Stopwatch.GetTimestamp();

            internal FlushOvertakingLimit(DispatcherHooks hooks, DispatcherFrame frame)
            {
                _hooks = hooks;
                _frame = frame;
                hooks.OperationPosted += OnOperationPosted;
                hooks.OperationAborted += OnOperationAborted;
                hooks.OperationCompleted += OnOperationCompleted;
            }

            // Raised on the thread that posts or aborts.
            private void OnOperationPosted(object sender, DispatcherHookEventArgs e)
            {
                lock (_later) _later.Add(e.Operation);
            }

            private void OnOperationAborted(object sender, DispatcherHookEventArgs e)
            {
                lock (_later) _later.Remove(e.Operation);
            }

            private void OnOperationCompleted(object sender, DispatcherHookEventArgs e)
            {
                bool isLater;
                lock (_later) isLater = _later.Remove(e.Operation);
                if (!isLater)
                {
                    _start = Stopwatch.GetTimestamp();
                }
                else if (Stopwatch.GetElapsedTime(_start) >= s_limit)
                {
                    _frame.EndFromRunningOperation();
                }
            }

            public void Dispose()
            {
                _hooks.OperationPosted -= OnOperationPosted;
                _hooks.OperationAborted -= OnOperationAborted;
                _hooks.OperationCompleted -= OnOperationCompleted;
            }
        }

        internal static bool PromoteDispatcherTimers(object window, int currentTimeInTicks)
        {
            if (window is not Window typedWindow ||
                typedWindow.Dispatcher == null ||
                typedWindow.Dispatcher.HasShutdownStarted ||
                typedWindow.Dispatcher.HasShutdownFinished)
            {
                return false;
            }

            typedWindow.Dispatcher.PromoteTimers(currentTimeInTicks);
            return true;
        }

        internal static void Dispose(object activation)
        {
            Action<object> dispose = Volatile.Read(ref _dispose);
            if (dispose != null)
            {
                dispose(activation);
            }
            else if (activation is IDisposable disposable)
            {
                disposable.Dispose();
            }
        }

        private sealed class WindowActivationServiceRegistrar : IPortableWindowActivationServiceRegistrar,
            IPortableWindowInputDispatcher, IPortableNativePointerInputService, IPortableTouchInputService,
            IPortablePrimaryDisplayRasterScaleSource
        {
            [ThreadStatic]
            private static SystemRasterScaleSnapshot t_systemRasterScale;

            public bool TryGetPrimaryDisplayRasterScale(out PortablePrimaryDisplayRasterScale scale)
            {
                scale = default;
                // Do not create a dispatcher or query from another source's
                // thread. The current awareness context owns this OS value.
                if (!OperatingSystem.IsWindows() || Dispatcher.FromThread(Thread.CurrentThread) == null ||
                    !DpiUtil.TryGetSystemRasterScale(out float x, out float y))
                    return false;
                var snapshot = t_systemRasterScale ??= new SystemRasterScaleSnapshot();
                if (snapshot.Revision == 0 || snapshot.X != x || snapshot.Y != y)
                {
                    snapshot.Revision = checked(snapshot.Revision + 1);
                    snapshot.X = x;
                    snapshot.Y = y;
                }
                scale = new PortablePrimaryDisplayRasterScale(x, y,
                    PortablePrimaryDisplayRasterPolicy.WindowsSystemDpi, snapshot, snapshot.Revision);
                return true;
            }

            private sealed class SystemRasterScaleSnapshot
            {
                internal float X;
                internal float Y;
                internal ulong Revision;
            }

            public PortableWpfServiceKey ServiceKey
            {
                get
                {
                    return PortableWpfServiceKey.PresentationFramework;
                }
            }

            public void Register(PortableWindowActivationCallbacks callbacks)
            {
                ArgumentNullException.ThrowIfNull(callbacks);

                PortableWindowActivationService.RegisterCallbacks(callbacks);
            }

            public bool TryRegisterMediaContextRenderService(
                object window,
                Action<object, TimeSpan> requestRender,
                out IDisposable registration)
            {
                registration = null;
                if (window is not Window)
                {
                    return false;
                }

                registration = Media.PortableMediaContextRenderService.Register(
                    (invalidatedSource, delay) => requestRender(invalidatedSource, delay));
                return true;
            }

            public bool TryRegisterAnimationStepSource(
                object window,
                Func<(TimeSpan Period, TimeSpan Delay)?> nextStep,
                out IDisposable registration)
            {
                registration = null;
                if (window is not Window)
                {
                    return false;
                }

                registration = Media.PortableMediaContextRenderService.RegisterStepSource(nextStep);
                return true;
            }

            public bool TryIsCurrentApplicationMainWindow(object window, out bool isMainWindow)
            {
                isMainWindow = false;
                if (window is not Window typedWindow)
                {
                    return false;
                }

                Application application = Application.Current;
                if (application == null
                    || !ReferenceEquals(application.Dispatcher, typedWindow.Dispatcher))
                {
                    return true;
                }

                if (!application.Dispatcher.CheckAccess())
                {
                    return false;
                }

                isMainWindow = ReferenceEquals(application.MainWindow, typedWindow);
                return true;
            }

            public bool TryCloseWindow(object window, out PortableWindowCloseResult result)
            {
                result = PortableWindowCloseResult.NotInvoked;
                if (window is not Window typedWindow)
                {
                    return false;
                }

                typedWindow.Close();
                result = typedWindow.IsDisposed
                    ? PortableWindowCloseResult.Closed
                    : PortableWindowCloseResult.Canceled;
                return true;
            }

            public bool TryIsWindowDisposed(object window, out bool isDisposed)
            {
                isDisposed = false;
                if (window is not Window typedWindow)
                {
                    return false;
                }

                isDisposed = typedWindow.IsDisposed;
                return true;
            }

            public bool TrySetActivationState(object window, bool isActive)
            {
                if (window is not Window typedWindow)
                {
                    return false;
                }

                PortableWindowActivationService.SetActivationState(typedWindow, isActive);
                return true;
            }

            public bool TrySetApplicationActivationState(bool isActive)
            {
                Application app = Application.Current;
                if (app == null || app.Dispatcher == null || !app.Dispatcher.CheckAccess())
                {
                    return false;
                }

                app.SetPortableActivationState(isActive);
                return true;
            }

            public bool TryBeginInvokeInput(object window, Action callback)
            {
                if (window is not Window typedWindow ||
                    callback == null ||
                    typedWindow.Dispatcher == null ||
                    typedWindow.Dispatcher.CheckAccess())
                {
                    return false;
                }

                typedWindow.Dispatcher.BeginInvoke(DispatcherPriority.Input, callback);
                return true;
            }

            public bool TryPostInput(object window, Action callback)
            {
                if (window is not Window typedWindow || callback == null ||
                    typedWindow.IsDisposed || typedWindow.Dispatcher == null ||
                    typedWindow.Dispatcher.HasShutdownStarted || typedWindow.Dispatcher.HasShutdownFinished)
                {
                    return false;
                }

                // Always enqueue, including owner-thread calls. Render/layout
                // precedes the next packet, while Input precedes Background
                // barriers within the same nested source dispatcher frame.
                DispatcherOperation operation = typedWindow.Dispatcher.BeginInvoke(DispatcherPriority.Input, callback);
                return operation.Status != DispatcherOperationStatus.Aborted;
            }

            public bool TryProcessInputEvent(object window, PortableWindowInputEvent input)
            {
                if (window is not Window typedWindow || input == null)
                {
                    return false;
                }

                var mappedInput = CreatePortableInputEvent(input);
                PortableWindowActivationService.ProcessInput(typedWindow, mappedInput);
                input.Handled = mappedInput.Handled;
                return true;
            }

            public bool TryProcessPresentationSourceInputEvent(object presentationSource, PortableWindowInputEvent input)
            {
                if (presentationSource is not PresentationSource typedSource || input == null)
                {
                    return false;
                }

                var mappedInput = CreatePortableInputEvent(input);
                PortableWindowActivationService.ProcessInput(typedSource, mappedInput);
                input.Handled = mappedInput.Handled;
                return true;
            }

            public bool TryProcessNativePointerInputEvent(object window, PortablePointerInput input,
                int shortcutModifiers, out bool handled)
            {
                handled = false;
                if (window is not Window typedWindow || input == null)
                    return false;
                typedWindow.VerifyAccess();
                if (typedWindow.IsDisposed)
                    return false;
                PresentationSource source = PresentationSource.CriticalFromVisual(typedWindow);
                // A Window may have been detached or replaced in an existing
                // source. Do not route its old host's packet into another root.
                if (source == null || !ReferenceEquals(source.RootVisual, typedWindow))
                    return false;
                return TryProcessNativePointerInput(source, input,
                    (PortableInputModifiers)shortcutModifiers, out handled);
            }

            public bool TryProcessPresentationSourceNativePointerInputEvent(object presentationSource,
                PortablePointerInput input, int shortcutModifiers, out bool handled)
            {
                handled = false;
                return presentationSource is PortablePresentationSource source &&
                    TryProcessNativePointerInput(source, input,
                        (PortableInputModifiers)shortcutModifiers, out handled);
            }

            public bool TryProcessTouchEvent(object windowOrPresentationSource, ProGPU.Wpf.Interop.PortableTouchInput input)
            {
                if (input == null)
                    return false;
                PresentationSource source = windowOrPresentationSource switch
                {
                    Window window when !window.IsDisposed => PresentationSource.CriticalFromVisual(window),
                    PortablePresentationSource portable => portable,
                    _ => null,
                };
                if (source == null || source.IsDisposed || source.RootVisual is not UIElement root)
                    return false;
                source.VerifyAccess();
                // A modal window elsewhere takes a new touch, as it takes the mouse. A touch that began before it still
                // moves and lifts here, so its device and its mouse press end.
                if (input.Kind == PortableTouchEventKind.Down && !IsModalInputAllowed(root))
                    return true;
                return PortableTouchScreen.Process(source, input.Kind, input.Id, new Point(input.X, input.Y));
            }

            public IPortableTouchScreen CreateTouchScreen(IPortableTouchMouse mouse) => new PortableTouchScreen(mouse);

            private static PortableInputEventArgs CreatePortableInputEvent(PortableWindowInputEvent input)
            {
                return new PortableInputEventArgs(
                    (PortableInputEventKind)input.Kind,
                    input.Key,
                    input.ScanCode,
                    input.Character,
                    input.X,
                    input.Y,
                    input.DeltaX,
                    input.DeltaY,
                    (PortableMouseButton)input.Button,
                    (PortableInputModifiers)input.Modifiers)
                {
                    Timestamp = input.Timestamp
                };
            }

            public bool TryFlushDispatcherOperations(object window, string markerPriorityName, TimeSpan? timeout)
            {
                if (!Enum.TryParse(markerPriorityName, ignoreCase: false, out DispatcherPriority markerPriority))
                {
                    return false;
                }

                if (timeout.HasValue)
                {
                    return PortableWindowActivationService.FlushDispatcherOperations(
                        window,
                        markerPriority,
                        timeout.Value);
                }

                PortableWindowActivationService.FlushDispatcherOperations(window, markerPriority);
                return true;
            }

            public bool TryRegisterDispatcherIdleWorkNotification(
                object window,
                Action workPosted,
                out IDisposable registration)
            {
                registration = null;
                if (window is not Window typedWindow || workPosted == null)
                {
                    return false;
                }

                registration = new DispatcherWorkNotificationRegistration(
                    typedWindow.Dispatcher.Hooks,
                    workPosted);
                return true;
            }

            public bool TryPromoteDispatcherTimers(object window, int currentTimeInTicks)
            {
                return PortableWindowActivationService.PromoteDispatcherTimers(window, currentTimeInTicks);
            }

            public int GetDispatcherWaitTime(object window, int longest)
            {
                return window is Window typedWindow ? typedWindow.Dispatcher.GetPortableWaitTime(longest) : longest;
            }

            public bool TryRegisterDispatcherWorkNotification(
                object window,
                Action workPosted,
                out IDisposable registration)
            {
                registration = null;
                if (window is not Window typedWindow || workPosted == null)
                {
                    return false;
                }

                registration = new DispatcherWorkNotificationRegistration(
                    typedWindow.Dispatcher.Hooks,
                    workPosted,
                    anyPriority: true);
                return true;
            }

            public bool TrySetWindowRegion(IntPtr handle, PortableWindowRegion region)
            {
                return PortableWindowActivationService.TrySetWindowRegion(handle, region);
            }

            public bool TryProcessDragDropEvent(
                object window,
                int dragDropEventKind,
                IPortableClipboardData data,
                double x,
                double y,
                int allowedEffects,
                int acceptedEffect,
                out int result)
            {
                if (window is not Window typedWindow)
                {
                    result = (int)DragDropEffects.None;
                    return false;
                }

                result = PortableWindowActivationService.ProcessDragDropEvent(
                    typedWindow,
                    dragDropEventKind,
                    data,
                    x,
                    y,
                    allowedEffects,
                    acceptedEffect);
                return true;
            }

            public void Clear()
            {
                PortableWindowActivationService.Clear();
            }

            private sealed class DispatcherWorkNotificationRegistration : IDisposable
            {
                private DispatcherHooks _hooks;
                private Action _workPosted;
                private readonly bool _anyPriority;

                internal DispatcherWorkNotificationRegistration(
                    DispatcherHooks hooks,
                    Action workPosted,
                    bool anyPriority = false)
                {
                    _anyPriority = anyPriority;
                    _hooks = hooks;
                    _workPosted = workPosted;
                    hooks.OperationPosted += OnOperationPosted;
                    if (anyPriority)
                    {
                        // An operation that is raised from Inactive is new work too.
                        hooks.OperationPriorityChanged += OnOperationPosted;
                    }
                }

                public void Dispose()
                {
                    DispatcherHooks hooks = Interlocked.Exchange(ref _hooks, null);
                    Interlocked.Exchange(ref _workPosted, null);
                    if (hooks != null)
                    {
                        hooks.OperationPosted -= OnOperationPosted;
                        if (_anyPriority)
                        {
                            hooks.OperationPriorityChanged -= OnOperationPosted;
                        }
                    }
                }

                private void OnOperationPosted(object sender, DispatcherHookEventArgs e)
                {
                    DispatcherPriority priority = e.Operation.Priority;
                    if (priority > DispatcherPriority.Inactive &&
                        (_anyPriority || priority < DispatcherPriority.Background))
                    {
                        Volatile.Read(ref _workPosted)?.Invoke();
                    }
                }
            }
        }
    }
}
