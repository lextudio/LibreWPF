using System.Collections.Generic;
using System.Globalization;
using System.Runtime.ExceptionServices;
using System.Runtime.CompilerServices;
using LeXtudio.UI.Text.Core;
using ProGPU.Backend;
using ProGPU.Wpf.Interop;
using System.Windows.Media.ProGPU.Platform;

namespace System.Windows.Media.ProGPU;

public sealed partial class WpfPortableWindowActivation : IDisposable, INativeWindowOwner
{
    private const int WM_ACTIVATE = 0x0006;
    private const int WM_ACTIVATEAPP = 0x001C;
    private const int WM_SHOWWINDOW = 0x0018;
    private const int WM_MOVE = 0x0003;
    private const int WM_SIZE = 0x0005;
    private const int WM_MOUSEACTIVATE = 0x0021;
    private const int WM_NCMOUSEMOVE = 0x00A0;
    private const int WM_NCLBUTTONDOWN = 0x00A1;
    private const int WM_NCLBUTTONUP = 0x00A2;
    private const int WM_NCLBUTTONDBLCLK = 0x00A3;
    private const int WM_NCRBUTTONDOWN = 0x00A4;
    private const int WM_NCRBUTTONUP = 0x00A5;
    private const int WM_NCRBUTTONDBLCLK = 0x00A6;
    private const int WM_NCMBUTTONDOWN = 0x00A7;
    private const int WM_NCMBUTTONUP = 0x00A8;
    private const int WM_NCMBUTTONDBLCLK = 0x00A9;
    private const int WM_LBUTTONDOWN = 0x0201;
    private const int WM_RBUTTONDOWN = 0x0204;
    private const int WM_MBUTTONDOWN = 0x0207;
    private const int WM_XBUTTONDOWN = 0x020B;
    private const int HTCLIENT = 1;
    private const int HTCAPTION = 2;
    private const int WA_INACTIVE = 0;
    private const int WA_ACTIVE = 1;
    private const int MA_ACTIVATEANDEAT = 2;
    private const int MA_NOACTIVATE = 3;
    private const int MA_NOACTIVATEANDEAT = 4;

    private static readonly ConditionalWeakTable<object, WpfPortableWindowActivation> s_activeActivations = new();
    private static readonly object s_activeActivationsByHandleLock = new();
    private static readonly Dictionary<IntPtr, WeakReference<WpfPortableWindowActivation>> s_activeActivationsByHandle = new();
    private static readonly object s_nonActivatingOwnedActivationsLock = new();
    private static readonly List<WeakReference<WpfPortableWindowActivation>> s_nonActivatingOwnedActivations = new();
    private static readonly TimeSpan ApplicationIdleFlushTimeout = TimeSpan.FromMilliseconds(250);
    private static readonly TimeSpan UpdateTickFlushTimeout = TimeSpan.FromMilliseconds(8);
    private static readonly WpfPortableDisplayMetricsSource s_displayMetricsSource =
        new(() => CrossPlatformWpfPlatformServices.Instance.Monitors);
    private static IDisposable? s_displayMetricsRegistration;
    private bool _isDisposed;
    private bool _isClosingFromNative;
    private bool _isNativeActive;
    private bool _wasActiveBeforeClosing;
    private long _activationOrder;
    private static long s_activationOrder;
    private bool _isClosingFromWpf;
    private volatile bool _isFlushingWpfDispatcher;
    private int _dispatcherIdleWorkPosted;
    private bool _isNativeRunStarted;
    private bool _showDeferredUntilRun;
    private readonly int _threadId = Environment.CurrentManagedThreadId;
    private bool _startupLocationApplied;
    private IDisposable? _mediaContextRenderRegistration;
    private IDisposable? _animationStepRegistration;
    private IDisposable? _dispatcherIdleWorkRegistration;
    private IDisposable? _dispatcherWorkRegistration;
    private CocoaAccessibilityAttachment? _accessibilityAttachment;
    private IDisposable? _nativeWindowOwnerRegistration;
    private bool _showActivated = true;
    private bool _attachRootOnShow;
    private bool _isRegisteredNonActivatingOwnedWindow;
    private object? _ownerWindow;
    private object? _nativeOwnerWindow;
    private bool _isShownAsDialog;
    // What the window's ResizeMode allows, whether or not the window has an owner.
    private bool _resizeModeCanMinimize;
    private bool _isSettingNativeOwner;
    private readonly Dictionary<WpfMouseButton, ulong> _pressedMouseButtons = new();
    private ulong _pointerPressGeneration;

    static WpfPortableWindowActivation()
    {
        Composition.WpfPortableGeometryOperations.EnsureRegistered();
        Composition.WpfPortableDocumentFlow.EnsureRegistered();
        Composition.WpfPortableTextFormatting.EnsureRegistered();
        Composition.WpfPortableVisualRasterizer.EnsureRegistered();
        WpfPortableDialogService.EnsureRegistered();
        Platform.AppleAudioPlaybackService.EnsureRegistered();
        Platform.AlsaAudioPlaybackService.EnsureRegistered();
        Platform.AppleWebViewService.EnsureRegistered();
        Platform.LinuxPrimarySelection.EnsureRegistered();
        PortableWpfServiceRegistry.ClipboardServiceRegistered += OnClipboardServiceRegistered;
        PortableWpfServiceRegistry.MessageBoxServiceRegistered += OnMessageBoxServiceRegistered;
        PortableWpfServiceRegistry.FileDialogServiceRegistered += OnFileDialogServiceRegistered;
        PortableWpfServiceRegistry.ColorDialogServiceRegistered += OnColorDialogServiceRegistered;
        PortableWpfServiceRegistry.FontDialogServiceRegistered += OnFontDialogServiceRegistered;
    }

    private WpfPortableWindowActivation(
        ProGpuWpfWindowHost host,
        object window,
        object rootVisual,
        object portablePresentationSource)
    {
        Host = host;
        Window = window;
        RootVisual = rootVisual;
        PortablePresentationSource = portablePresentationSource;
        _resizeModeCanMinimize = host.CanMinimize;
        Host.Closing += OnHostClosing;
        Host.InputReceived += OnHostInputReceived;
        Host.WindowEventReceived += OnHostWindowEventReceived;
        Host.TextInputSource = window as IPortableTextInputSource;
        Host.DragDropReceived += OnHostDragDropReceived;
        Host.RenderWakeupRequested += OnHostRenderWakeupRequested;
        Host.UpdateTick += OnHostUpdateTick;
        Host.NativeShowCompleted += OnHostNativeShowCompleted;
        TryRegisterDispatcherIdleWorkNotification(
            Window,
            OnDispatcherIdleWorkPosted,
            out _dispatcherIdleWorkRegistration);
        if (TryGetWindowActivationService(out var activationService) &&
            activationService.TryRegisterDispatcherWorkNotification(
                Window, Host.OnDispatcherWorkPosted, out _dispatcherWorkRegistration))
        {
            // Only a dispatcher that tells of its work lets the loop wait longer than a frame.
            Host.DispatcherWaitTime = longest => activationService.GetDispatcherWaitTime(window, longest);
        }
        RegisterActiveActivation(window, this);
        SynchronizeInitialWindowState(updatePortablePresentationSource: false);
    }

    public ProGpuWpfWindowHost Host { get; }

    public object Window { get; }

    public object RootVisual { get; }

    public object PortablePresentationSource { get; }

    NativeWindowHandle INativeWindowOwner.NativeHandle => Host.NativeWindowHandle;

    bool INativeWindowOwner.IsAlive => !_isDisposed;

    bool INativeWindowOwner.IsVisible => Host.IsVisible;

    bool INativeWindowOwner.IsEnabled => Host.IsEnabled;

    bool INativeWindowOwner.TrySetEnabled(bool enabled) => Host.TrySetEnabled(enabled);

    bool INativeWindowOwner.TryActivate() => TryActivate();

    public static bool TryRegisterPresentationFrameworkActivation(
        Func<object, ProGpuWpfWindowHost>? hostFactory = null)
    {
        if (PortableWpfServiceRegistry.TryGetWindowActivationService(
                PortableWpfServiceKey.PresentationFramework,
                out var activationService))
        {
            s_displayMetricsRegistration ??=
                PortableWpfServiceRegistry.RegisterDisplayMetricsSource(s_displayMetricsSource);
            PortableWpfServiceRegistry.NativeInputWait ??= ProGpuWpfWindowHost.WaitInNestedFrame;
            PortableWpfServiceRegistry.NativeInputPump ??= PumpActiveHostNativeEvents;
            activationService.Register(CreateWindowActivationCallbacks(hostFactory));
            LinuxSystemTheme.EnsureRegistered();
            TryRegisterPresentationFrameworkLauncherService();
            TryRegisterPresentationFrameworkMessageBoxService();
            TryRegisterPresentationFrameworkFileDialogService();
            TryRegisterWinFormsCompatClipboardService();
            TryRegisterWinFormsCompatMessageBoxService();
            TryRegisterWinFormsCompatFileDialogService();
            TryRegisterWinFormsCompatColorDialogService();
            TryRegisterWinFormsCompatFontDialogService();
            WpfWin32CompatMessages.Install();
            return true;
        }

        return false;
    }

    private static PortableWindowActivationCallbacks CreateWindowActivationCallbacks(
        Func<object, ProGpuWpfWindowHost>? hostFactory)
    {
        return new PortableWindowActivationCallbacks(
            activate: window =>
            {
                return TryCreateActivation(window, hostFactory, out var activation)
                    ? activation
                    : null;
            },
            show: activation => ((WpfPortableWindowActivation)activation).Show(),
            hide: activation => ((WpfPortableWindowActivation)activation).Hide(),
            setWindowState: (activation, windowState) =>
                ((WpfPortableWindowActivation)activation).SetWindowState(windowState),
            setTitle: (activation, title) =>
                ((WpfPortableWindowActivation)activation).SetTitle(title),
            setClientSize: (activation, width, height) =>
                ((WpfPortableWindowActivation)activation).SetClientSize(width, height),
            setPosition: (activation, left, top) =>
                ((WpfPortableWindowActivation)activation).SetPosition(left, top),
            setTopmost: (activation, topmost) =>
                ((WpfPortableWindowActivation)activation).SetTopmost(topmost),
            setWindowBorder: (activation, resizeMode, windowStyle) =>
                ((WpfPortableWindowActivation)activation).SetWindowBorder(resizeMode, windowStyle),
            close: activation => ((WpfPortableWindowActivation)activation).Close(),
            run: activation => ((WpfPortableWindowActivation)activation).Run(),
            dispose: activation => ((WpfPortableWindowActivation)activation).Dispose(),
            dragMove: activation => ((WpfPortableWindowActivation)activation).TryDragMove(),
            getHandle: activation =>
                ((WpfPortableWindowActivation)activation).Host.PortablePresentationSourceBridge?.Handle ?? IntPtr.Zero,
            setWindowRegion: TrySetWindowRegion,
            requestActivation: activation =>
                ((WpfPortableWindowActivation)activation).TryActivate(),
            setIcon: (activation, icon) =>
                ((WpfPortableWindowActivation)activation).SetIcon(icon))
        {
            CreateHidden = window => TryCreateActivation(window, hostFactory, out var activation, hidden: true)
                ? activation
                : null,
            ShowSystemMenu = (activation, x, y) => ((WpfPortableWindowActivation)activation).TryShowSystemMenu(x, y),
            RunDialog = (activation, continueRunning) => ((WpfPortableWindowActivation)activation).RunCore(continueRunning),
            ReleaseDialog = (activation, completed) => ((WpfPortableWindowActivation)activation).Host.ReleaseNativeDialog(completed),
            SetOwner = (activation, owner) => ((WpfPortableWindowActivation)activation).SetOwner(owner),
            GetFrameInsets = activation => ((WpfPortableWindowActivation)activation).Host.GetLogicalNativeFrameInsets(),
            RequiresSourceFixedCaption = activation =>
                ((WpfPortableWindowActivation)activation).Host.NativeWindowHandle.Kind == NativeWindowKind.X11,
            SetCloseButtonEnabled = (activation, enabled) =>
                ((WpfPortableWindowActivation)activation).SetCloseButtonEnabled(enabled),
            SetWin32TaskbarVisibility = OperatingSystem.IsWindows()
                ? (activation, visible) => ((WpfPortableWindowActivation)activation).Host.SetWin32TaskbarVisibility(visible)
                : null,
            SetX11TaskbarVisibility = OperatingSystem.IsLinux()
                ? (activation, visible) => ((WpfPortableWindowActivation)activation).Host.SetX11TaskbarVisibility(visible)
                : null,
            ApplyMacWindow = (activation, request) => ((WpfPortableWindowActivation)activation).Host.ApplyMacWindow(request),
            SetTitleBarColors = OperatingSystem.IsLinux()
                ? (activation, colors) => ((WpfPortableWindowActivation)activation).Host.SetTitleBarColors(colors)
                : null,
            GetPointerClickCount = activation => WpfMacWindowIntegration.GetCurrentClickCount(),
            InstallMenuBar = WpfMacMenuHost.Install,
            SetSessionEndHandler = handler => OpenAvalon.Desktop.DesktopSessionEnd.Handler = handler,
            SetQuitHandler = (handler, post) =>
            {
                OpenAvalon.Desktop.DesktopSessionEnd.Start();
                return global::ProGPU.Backend.NativeApplicationQuit.TrySetHandler(handler, post);
            },
            AttachAccessibility = (activation, source) =>
                TryAttachAccessibility((WpfPortableWindowActivation)activation, source),
            SetSizeLimits = (activation, minWidth, minHeight, maxWidth, maxHeight) =>
                ((WpfPortableWindowActivation)activation).Host.SetSizeLimits(minWidth, minHeight, maxWidth, maxHeight)
        };
    }

    private static IDisposable? TryAttachAccessibility(
        WpfPortableWindowActivation activation, IPortableAccessibilitySource source)
    {
        bool hostCalled = false;
        try
        {
            NativeWindowHandle handle = activation.Host.NativeWindowHandle;
            if (!OperatingSystem.IsMacOS() || handle.Kind != NativeWindowKind.Cocoa || !handle.IsValid)
            {
                (source as IDisposable)?.Dispose();
                return null;
            }

            // CocoaAccessibilityHost owns the provider once called; it disposes
            // the bridge (and provider) on rejection or failure. The attachment is
            // also retained here so host disposal can release a bridge even when the
            // Window registration never ran.
            hostCalled = true;
            if (!CocoaAccessibilityHost.TryAttach(handle, source, out CocoaAccessibilityAttachment? attachment))
            {
                return null;
            }

            activation._accessibilityAttachment = attachment;
            return attachment;
        }
        catch
        {
            // Failure before the host took ownership (e.g. the native handle query)
            // must not leave the provider and its subscriptions alive.
            if (!hostCalled) (source as IDisposable)?.Dispose();
            throw;
        }
    }

    public static bool TryRegisterPresentationCoreClipboardService()
    {
        if (PortableWpfServiceRegistry.TryGetClipboardService(
                PortableWpfServiceKey.PresentationCore,
                out var clipboardService))
        {
            RegisterClipboard(clipboardService);
            return true;
        }

        return false;
    }

    public static bool TryRegisterWinFormsCompatClipboardService()
    {
        if (PortableWpfServiceRegistry.TryGetClipboardService(
                PortableWpfServiceKey.WinForms,
                out var clipboardService))
        {
            clipboardService.Register(GetPortableClipboardText, SetPortableClipboardText);
            return true;
        }

        return false;
    }

    /// <summary>
    /// Every currently-tracked window's host, for a caller that needs to pump native events
    /// across all of them (e.g. wiring up System.Windows.Threading.Dispatcher.NativeInputPump -
    /// see that property's doc comment in WindowsBase for why a nested Dispatcher.PushFrame needs
    /// this). Deliberately takes no dependency on System.Windows.Threading itself: this project
    /// only sees a minimal WPF-shaped compile-time stub (src/ProGPU.Compatibility/WindowsBase), not the
    /// real Microsoft.DotNet.Wpf-based WindowsBase this actually runs against - the caller wiring
    /// Dispatcher.NativeInputPump has to be a project that references the real one instead.
    /// </summary>
    public static ProGpuWpfWindowHost[] GetActiveHosts()
    {
        WeakReference<WpfPortableWindowActivation>[] activations;
        lock (s_activeActivationsByHandleLock)
        {
            activations = new WeakReference<WpfPortableWindowActivation>[s_activeActivationsByHandle.Count];
            s_activeActivationsByHandle.Values.CopyTo(activations, 0);
        }

        var hosts = new List<ProGpuWpfWindowHost>(activations.Length);
        foreach (var weakActivation in activations)
        {
            if (weakActivation.TryGetTarget(out var activation) && !activation._isDisposed)
            {
                hosts.Add(activation.Host);
            }
        }
        return hosts.ToArray();
    }

    /// <summary>
    /// Pumps every active window's native event queue once - see
    /// <see cref="PortableWpfServiceRegistry.NativeInputPump"/> for why the Dispatcher needs this.
    ///
    /// A single host's DoEvents() already dispatches native callbacks for every native window, and
    /// the host's own reentrancy guards make the extra calls cheap no-ops, so iterating is about
    /// not depending on which host happens to own the native loop right now. Per-host failures are
    /// swallowed deliberately: a host racing into disposal on another thread must not turn a pump
    /// tick into an exception escaping through the dispatcher frame that called it.
    /// </summary>
    private static void PumpActiveHostNativeEvents()
    {
        ProGpuWpfWindowHost.BeginNestedTurn();
        foreach (var host in GetActiveHosts())
        {
            try
            {
                host.DoEvents();
            }
            catch (ObjectDisposedException)
            {
            }
            catch (InvalidOperationException)
            {
            }
        }
    }

    internal static bool TryGetActiveHost(object? window, out ProGpuWpfWindowHost? host)
    {
        if (window != null &&
            s_activeActivations.TryGetValue(window, out var activation) &&
            !activation._isDisposed)
        {
            host = activation.Host;
            return true;
        }

        host = null;
        return false;
    }

    /// <summary>
    /// Resolves the native OS window handle backing a WPF <see cref="Window"/> on this ProGPU/
    /// Silk.NET-hosted platform. Thin wrapper over the resolution that already lives on the
    /// window's <see cref="WpfPortablePresentationSourceBridge.TryGetNativeHandle"/> - see that
    /// member for what the handle actually is and why it exists alongside the portable
    /// <c>Handle</c> WPF's <c>HwndSource</c> compat shim already exposes.
    /// </summary>
    public static bool TryGetNativeWindowHandle(object? window, out IntPtr handle)
    {
        handle = IntPtr.Zero;
        if (!TryGetActiveHost(window, out var host) ||
            host?.PortablePresentationSourceBridge is not { } bridge)
        {
            return false;
        }

        return bridge.TryGetNativeHandle(out handle);
    }

    /// <summary>
    /// Lends the text edit context of a window to an editor that edits its own document through it, such as a code editor.
    /// It is for native Wayland, where a window can have only one: the compositor has one state for the whole program. And
    /// it is for X11, where the window passes its keys to the input method through this context only.
    /// </summary>
    /// <remarks>
    /// Call it on the thread of the window when the editor has got the keyboard focus. The context is attached already; the
    /// editor must neither attach nor dispose it. It adds its handlers, reports its selection, then calls
    /// <see cref="CoreTextEditContext.NotifyFocusEnter"/>. Positions of the caret are relative to the window, in logical
    /// units. Meanwhile WPF leaves the context alone.
    /// </remarks>
    /// <param name="window">The WPF <see cref="Window"/>.</param>
    /// <param name="borrower">The editor. When another one borrows, the loan of the first ends.</param>
    /// <param name="loanEnded">
    /// Called once when the loan ends: by <see cref="ReturnTextEditContext"/>, by the loan of another editor or because the
    /// window closes. The editor takes its handlers off the context here and uses it no more.
    /// </param>
    /// <returns>
    /// Null on macOS and Windows, where an editor attaches a context of its own to the window's handle, and where the
    /// desktop offers no input method.
    /// </returns>
    public static CoreTextEditContext? BorrowTextEditContext(object? window, object borrower, Action loanEnded)
    {
        ArgumentNullException.ThrowIfNull(borrower);
        ArgumentNullException.ThrowIfNull(loanEnded);
        return TryGetActiveHost(window, out var host) ? host!.EnsureTextCoreInput()?.Lend(borrower, loanEnded) : null;
    }

    /// <summary>
    /// Ends the loan of <see cref="BorrowTextEditContext"/>: call it when the editor loses the keyboard focus or leaves the
    /// window. Does nothing when the context is not lent to this editor any more.
    /// </summary>
    public static void ReturnTextEditContext(object? window, object borrower)
    {
        ArgumentNullException.ThrowIfNull(borrower);
        if (TryGetActiveHost(window, out var host))
        {
            host!.TextCoreInput?.TakeBack(borrower);
        }
    }

    public static bool TryRegisterPresentationFrameworkLauncherService()
    {
        if (PortableWpfServiceRegistry.TryGetLauncherService(
                PortableWpfServiceKey.PresentationFramework,
                out var launcherService))
        {
            launcherService.Register(LaunchPortableUri);
            return true;
        }

        return false;
    }

    public static bool TryRegisterPresentationFrameworkMessageBoxService()
    {
        if (PortableWpfServiceRegistry.TryGetMessageBoxService(
                PortableWpfServiceKey.PresentationFramework,
                out var messageBoxService))
        {
            messageBoxService.RegisterFallback(ShowPortableMessageBox);
            return true;
        }

        return false;
    }

    public static bool TryRegisterWinFormsCompatMessageBoxService()
    {
        if (PortableWpfServiceRegistry.TryGetMessageBoxService(
                PortableWpfServiceKey.WinForms,
                out var messageBoxService))
        {
            messageBoxService.RegisterFallback(ShowPortableMessageBox);
            return true;
        }

        return false;
    }

    public static bool TryRegisterPresentationFrameworkFileDialogService()
    {
        if (PortableWpfServiceRegistry.TryGetFileDialogService(
                PortableWpfServiceKey.PresentationFramework,
                out var fileDialogService))
        {
            fileDialogService.RegisterResult(ShowPortableFileDialog);
            return true;
        }

        return false;
    }

    public static bool TryRegisterWinFormsCompatFileDialogService()
    {
        if (PortableWpfServiceRegistry.TryGetFileDialogService(
                PortableWpfServiceKey.WinForms,
                out var fileDialogService))
        {
            fileDialogService.RegisterResult(ShowPortableFileDialog);
            return true;
        }

        return false;
    }

    public static bool TryRegisterWinFormsCompatColorDialogService()
    {
        if (PortableWpfServiceRegistry.TryGetColorDialogService(
                PortableWpfServiceKey.WinForms,
                out var colorDialogService))
        {
            colorDialogService.Register(ShowPortableColorDialog);
            return true;
        }

        return false;
    }

    public static bool TryRegisterWinFormsCompatFontDialogService()
    {
        if (PortableWpfServiceRegistry.TryGetFontDialogService(
                PortableWpfServiceKey.WinForms,
                out var fontDialogService))
        {
            fontDialogService.Register(ShowPortableFontDialog);
            return true;
        }

        return false;
    }

    private static void OnClipboardServiceRegistered(IPortableClipboardServiceRegistrar service)
    {
        if (service.ServiceKey == PortableWpfServiceKey.PresentationCore ||
            service.ServiceKey == PortableWpfServiceKey.WinForms)
        {
            RegisterClipboard(service);
        }
    }

    private static void RegisterClipboard(IPortableClipboardServiceRegistrar service)
    {
        if (!(OperatingSystem.IsMacOS() || OperatingSystem.IsLinux()) ||
            !service.TryRegister(Platform.DesktopWpfClipboard.Instance))
        {
            service.Register(GetPortableClipboardText, SetPortableClipboardText);
        }
    }

    private static void OnMessageBoxServiceRegistered(IPortableMessageBoxServiceRegistrar service)
    {
        if (service.ServiceKey == PortableWpfServiceKey.PresentationFramework ||
            service.ServiceKey == PortableWpfServiceKey.WinForms)
        {
            service.RegisterFallback(ShowPortableMessageBox);
        }
    }

    private static void OnFileDialogServiceRegistered(IPortableFileDialogServiceRegistrar service)
    {
        if (service.ServiceKey == PortableWpfServiceKey.PresentationFramework ||
            service.ServiceKey == PortableWpfServiceKey.WinForms)
        {
            service.RegisterResult(ShowPortableFileDialog);
        }
    }

    private static void OnColorDialogServiceRegistered(IPortableColorDialogServiceRegistrar service)
    {
        if (service.ServiceKey == PortableWpfServiceKey.WinForms)
        {
            service.Register(ShowPortableColorDialog);
        }
    }

    private static void OnFontDialogServiceRegistered(IPortableFontDialogServiceRegistrar service)
    {
        if (service.ServiceKey == PortableWpfServiceKey.WinForms)
        {
            service.Register(ShowPortableFontDialog);
        }
    }

    public void Show()
    {
        ThrowIfDisposed();
        SynchronizeInitialWindowState(updatePortablePresentationSource: true);
        if (_isShownAsDialog)
        {
            ShowWindowsDeferredUntilRun();
        }

        AttachRootForShow();
        SetOwner(_ownerWindow);
        ApplyStartupLocationBeforeFirstShow();
        if (ShouldDeferNativeShowUntilRun())
        {
            _showDeferredUntilRun = true;
            Host.DeferShowUntilRun();
            DispatchPortableShowWindowHook(isShown: true);
            return;
        }

        _showDeferredUntilRun = false;

        if (_showActivated)
        {
            Host.Show();
        }
        else
        {
            Host.ShowWithoutActivation();
        }

        _startupLocationApplied = true;

        DispatchPortableShowWindowHook(isShown: true);
        if (!_showActivated)
        {
            TrySetWindowActivationState(Window, isActive: false);
        }

        FlushWpfDispatcherOperations("Loaded", "Render");
    }

    /// <summary>
    /// A shown main window comes on the screen when its loop starts. The loop of a dialog runs before that when the dialog
    /// opens ahead of Application.Run, or in the loop of a start screen: the main window would be missing below the dialog.
    /// </summary>
    private static void ShowWindowsDeferredUntilRun()
    {
        WeakReference<WpfPortableWindowActivation>[] activations;
        lock (s_activeActivationsByHandleLock)
        {
            activations = [.. s_activeActivationsByHandle.Values];
        }

        foreach (var reference in activations)
        {
            if (reference.TryGetTarget(out var activation) && activation is { _showDeferredUntilRun: true, _isDisposed: false } &&
                activation._threadId == Environment.CurrentManagedThreadId)
            {
                activation.ShowDeferredUntilRun();
            }
        }
    }

    private void ShowDeferredUntilRun()
    {
        ApplyStartupLocationBeforeFirstShow();
        _startupLocationApplied = true;
        _showDeferredUntilRun = false;
        if (_showActivated)
        {
            Host.Show();
        }
        else
        {
            Host.ShowWithoutActivation();
        }
    }

    private void AttachRootForShow()
    {
        if (!_attachRootOnShow)
        {
            return;
        }

        var bridge = Host.PortablePresentationSourceBridge ?? throw new InvalidOperationException(
            "The hidden portable window has lost its presentation source.");
        bridge.RootVisual = RootVisual;
        _attachRootOnShow = false;
    }

    internal void SetOwner(object? owner)
    {
        ThrowIfDisposed();
        ProGpuWpfWindowHost? ownerHost = null;
        if (owner != null && (ReferenceEquals(owner, Window) || !TryGetActiveHost(owner, out ownerHost)))
            throw new InvalidOperationException("A portable window owner must have a live ProGPU host.");
        if (_isSettingNativeOwner)
            throw new InvalidOperationException("Native window ownership cannot be changed recursively.");
        if (owner == null && _nativeOwnerWindow == null) return;
        _isSettingNativeOwner = true;
        try
        {
            if (!Host.TrySetNativeOwner(ownerHost))
            {
                // The native host can legitimately refuse an owner. The common case is a dialog
                // raised from a Window.Closing handler: WPF gives it the active window as owner,
                // which is the window whose close has already started, and TrySetNativeOwner
                // rejects exactly that. That is ordinary WPF (a "save changes?" prompt), so a
                // refused native owner must not be fatal - keep the managed owner for WPF's own
                // semantics and leave the window unowned natively.
                _ownerWindow = owner;
                UpdateNonActivatingOwnedWindowRegistration();
                UpdateMinimize();
                return;
            }
            _nativeOwnerWindow = owner;
            _ownerWindow = owner;
            UpdateNonActivatingOwnedWindowRegistration();
            UpdateMinimize();
        }
        finally
        {
            _isSettingNativeOwner = false;
        }
    }

    /// <summary>
    /// Whether the title bar offers Minimize. macOS and the Linux desktops do not offer it on a dialog or another window with an
    /// owner: such a window would be gone while its owner still waits for it. Windows leaves it to the window's ResizeMode.
    /// </summary>
    private bool OffersMinimize => _resizeModeCanMinimize &&
        (OperatingSystem.IsWindows() || _ownerWindow == null && !_isShownAsDialog);

    private void UpdateMinimize()
    {
        if (Host.CanMinimize != OffersMinimize)
        {
            Host.SetWindowBorder(Host.WindowBorder, OffersMinimize, Host.CanMaximize);
        }
    }

    internal bool TryActivate()
    {
        ThrowIfDisposed();
        if (!PortableModalInputScope.AllowsInput(Window)) return false;
        return Host.TryActivate();
    }

    public void Hide()
    {
        ThrowIfDisposed();
        _showDeferredUntilRun = false;
        bool wasActive = _isNativeActive;
        Host.Hide();
        DispatchPortableShowWindowHook(isShown: false);
        if (wasActive) ActivateNextWindow(_ownerWindow);
    }

    // Windows activates the owner of a window that goes away while it is active, or else the window that was active before
    // it, and so do the Linux window managers. AppKit leaves the application without a key window.
    private void ActivateNextWindow(object? ownerWindow)
    {
        if (!OperatingSystem.IsMacOS()) return;
        WpfPortableWindowActivation? next = null;
        if (ownerWindow != null && s_activeActivations.TryGetValue(ownerWindow, out var owner) && owner.CanBecomeActive())
        {
            next = owner;
        }
        else
        {
            lock (s_activeActivationsByHandleLock)
            {
                foreach (var reference in s_activeActivationsByHandle.Values)
                {
                    if (reference.TryGetTarget(out var candidate) && !ReferenceEquals(candidate, this) &&
                        candidate._activationOrder > (next?._activationOrder ?? 0) && candidate.CanBecomeActive())
                        next = candidate;
                }
            }
        }

        if (next is { _isNativeActive: false }) next.TryActivate();
    }

    // Windows does not activate a disabled window: after a click on the owner of a dialog, the dialog still has the keyboard.
    // On Linux the window manager gives it to the owner, or to any other window of the program: Wayland is not told which window
    // is modal (GNOME would then fix the dialog to its owner, so that it cannot be moved away), and on X11 not every window
    // manager looks at the hint. Cocoa keeps the other windows from being the key window itself.
    private void ReturnActivationToDialog()
    {
        if (OperatingSystem.IsLinux() && PortableModalInputScope.CurrentWindow is { } dialog &&
            s_activeActivations.TryGetValue(dialog, out var activation) && activation.CanBecomeActive())
            activation.TryActivate();
    }

    // Another window may already have taken over while this one went away.
    private bool CanBecomeActive() =>
        !_isDisposed && !_isClosingFromWpf && !_isClosingFromNative && _activationOrder > 0 &&
        Host.IsVisible && Host.IsEnabled && Host.WindowState != ProGpuWpfWindowState.Minimized;

    public void SetWindowState(object? windowState)
    {
        ThrowIfDisposed();

        if (TryMapWindowState(windowState, out ProGpuWpfWindowState mappedWindowState))
        {
            Host.SetWindowState(mappedWindowState);
        }
    }

    public void SetTitle(string title)
    {
        ThrowIfDisposed();
        ArgumentNullException.ThrowIfNull(title);

        Host.SetTitle(title);
    }

    public void SetIcon(object? icon)
    {
        ThrowIfDisposed();
        Host.SetIcon(icon);
    }

    public void SetClientSize(object? width, object? height)
    {
        ThrowIfDisposed();

        var clientWidth = TryMapPositiveDimension(width, out double mappedWidth)
            ? ToHostClientDimension(mappedWidth, horizontal: true)
            : Host.Width;
        var clientHeight = TryMapPositiveDimension(height, out double mappedHeight)
            ? ToHostClientDimension(mappedHeight, horizontal: false)
            : Host.Height;

        Host.SetClientSize(clientWidth, clientHeight);
    }

    public void SetPosition(object? left, object? top)
    {
        ThrowIfDisposed();

        var windowLeft = TryMapFiniteDimension(left, out double mappedLeft)
            ? ToLogicalPositionDimension(mappedLeft)
            : Host.Left;
        var windowTop = TryMapFiniteDimension(top, out double mappedTop)
            ? ToLogicalPositionDimension(mappedTop)
            : Host.Top;

        if (windowLeft.HasValue && windowTop.HasValue)
        {
            Host.SetPosition(windowLeft.Value, windowTop.Value);
        }
    }

    public void SetTopmost(bool topmost)
    {
        ThrowIfDisposed();

        Host.SetTopmost(topmost);
    }

    public void SetWindowBorder(object? resizeMode, object? windowStyle)
    {
        ThrowIfDisposed();

        bool canMaximize = Host.CanMaximize;
        if (TryReadResizeMode(resizeMode, out int value) &&
            TryMapResizeCapabilities(value, out WindowResizeCapabilities capabilities))
        {
            _resizeModeCanMinimize = capabilities.CanMinimize;
            canMaximize = capabilities.CanMaximize;
        }

        // The platforms keep the client area when the frame changes; WPF keeps the outer size.
        // A maximized or minimized window has no size of its own to keep.
        bool isNormal = Host.WindowState == ProGpuWpfWindowState.Normal;
        PortableWindowFrameInsets? oldFrame = Host.GetLogicalNativeFrameInsets();
        Host.SetWindowBorder(ResolveWindowBorder(resizeMode, windowStyle, Host.WindowBorder), OffersMinimize, canMaximize);
        if (isNormal &&
            TryKeepOuterSize(
                Host.Width, Host.Height, oldFrame, Host.GetLogicalNativeFrameInsets(), out int width, out int height))
        {
            Host.SetClientSize(width, height);
        }
    }

    /// <summary>The client size that keeps a window's outer size when its frame changes. False when it stays.</summary>
    internal static bool TryKeepOuterSize(
        int clientWidth,
        int clientHeight,
        PortableWindowFrameInsets? oldFrame,
        PortableWindowFrameInsets? newFrame,
        out int width,
        out int height)
    {
        width = clientWidth;
        height = clientHeight;
        if (oldFrame is not { } before || newFrame is not { } after)
        {
            return false;
        }

        width = Math.Max(1, (int)Math.Round(clientWidth + before.Horizontal - after.Horizontal));
        height = Math.Max(1, (int)Math.Round(clientHeight + before.Vertical - after.Vertical));
        return width != clientWidth || height != clientHeight;
    }

    public bool SetCloseButtonEnabled(bool enabled)
    {
        ThrowIfDisposed();
        return Host.SetCloseButtonEnabled(enabled);
    }

    public bool SetWindowRegion(PortableWindowRegion region)
    {
        ThrowIfDisposed();
        ArgumentNullException.ThrowIfNull(region);

        Host.SetWindowRegion(region);
        return true;
    }

    public void Close()
    {
        if (_isDisposed || _isClosingFromNative)
        {
            return;
        }

        _isClosingFromWpf = true;
        _wasActiveBeforeClosing |= _isNativeActive;
        try
        {
            Host.Close();
        }
        finally
        {
            _isClosingFromWpf = false;
        }
    }

    public void Run()
    {
        RunCore(continueRunning: null);
    }

    private void RunCore(Func<bool>? continueRunning)
    {
        ThrowIfDisposed();
        _isNativeRunStarted = true;
        SynchronizeInitialWindowState(updatePortablePresentationSource: true);
        if (_isDisposed)
        {
            return;
        }

        if (_showDeferredUntilRun)
        {
            ApplyStartupLocationBeforeFirstShow();
            _startupLocationApplied = true;
        }

        if (continueRunning != null)
        {
            Host.RunDialog(continueRunning);
        }
        else if (_showDeferredUntilRun)
        {
            _showDeferredUntilRun = false;
            Host.Run(_showActivated);
        }
        else
        {
            Host.RunExisting();
        }
    }

    private bool ShouldDeferNativeShowUntilRun()
    {
        return !_isNativeRunStarted && IsCurrentApplicationMainWindow(Window);
    }

    public bool TryDragMove()
    {
        ThrowIfDisposed();
        return Host.TryBeginDragMove();
    }

    public bool TryShowSystemMenu(double desktopX, double desktopY)
    {
        ThrowIfDisposed();
        return Host.TryShowSystemMenu(desktopX, desktopY);
    }

    public void Dispose()
    {
        if (_isDisposed)
        {
            return;
        }

        Host.Closing -= OnHostClosing;
        Host.InputReceived -= OnHostInputReceived;
        Host.WindowEventReceived -= OnHostWindowEventReceived;
        Host.TextInputSource = null;
        Host.DragDropReceived -= OnHostDragDropReceived;
        Host.RenderWakeupRequested -= OnHostRenderWakeupRequested;
        Host.UpdateTick -= OnHostUpdateTick;
        Host.NativeShowCompleted -= OnHostNativeShowCompleted;
        Host.DispatcherWaitTime = null;
        _dispatcherWorkRegistration?.Dispose();
        _dispatcherWorkRegistration = null;
        _dispatcherIdleWorkRegistration?.Dispose();
        _dispatcherIdleWorkRegistration = null;
        _mediaContextRenderRegistration?.Dispose();
        _mediaContextRenderRegistration = null;
        _animationStepRegistration?.Dispose();
        _animationStepRegistration = null;
        RetireDeferredHostInput();
        _pressedMouseButtons.Clear();
        RemoveNonActivatingOwnedWindowRegistration();
        s_activeActivations.Remove(Window);
        UnregisterActiveActivationHandle(this);
        bool wasActive = _wasActiveBeforeClosing || _isNativeActive;
        object? owner = _ownerWindow;
        _nativeOwnerWindow = null;
        _ownerWindow = null;
        // Release only this activation's attachment; a recycled native handle must
        // not detach a newer window's bridge.
        Interlocked.Exchange(ref _accessibilityAttachment, null)?.Dispose();
        Host.Dispose();
        _isDisposed = true;
        if (wasActive) ActivateNextWindow(owner);
    }

    private static void RegisterActiveActivation(object window, WpfPortableWindowActivation activation)
    {
        s_activeActivations.Remove(window);
        s_activeActivations.Add(window, activation);
        RegisterActiveActivationHandle(activation);
    }

    private static void RegisterActiveActivationHandle(WpfPortableWindowActivation activation)
    {
        IntPtr handle = activation.Host.PortablePresentationSourceBridge?.Handle ?? IntPtr.Zero;
        if (handle == IntPtr.Zero)
        {
            return;
        }

        activation._nativeWindowOwnerRegistration?.Dispose();
        activation._nativeWindowOwnerRegistration =
            NativeWindowOwnerRegistry.Register(handle, activation);

        lock (s_activeActivationsByHandleLock)
        {
            s_activeActivationsByHandle[handle] = new WeakReference<WpfPortableWindowActivation>(activation);
        }
    }

    private static void UnregisterActiveActivationHandle(WpfPortableWindowActivation activation)
    {
        activation._nativeWindowOwnerRegistration?.Dispose();
        activation._nativeWindowOwnerRegistration = null;

        lock (s_activeActivationsByHandleLock)
        {
            foreach (var entry in s_activeActivationsByHandle.ToArray())
            {
                if (!entry.Value.TryGetTarget(out var registeredActivation) ||
                    ReferenceEquals(registeredActivation, activation))
                {
                    s_activeActivationsByHandle.Remove(entry.Key);
                }
            }
        }
    }

    /// <summary>Lets the user move the window with the handle by the pointer, as its caption would.</summary>
    internal static bool TryDragMove(IntPtr handle)
    {
        WpfPortableWindowActivation? activation;
        lock (s_activeActivationsByHandleLock)
        {
            if (handle == IntPtr.Zero || !s_activeActivationsByHandle.TryGetValue(handle, out var weakActivation) ||
                !weakActivation.TryGetTarget(out activation) || activation._isDisposed)
            {
                return false;
            }
        }

        return activation.TryDragMove();
    }

    private static bool TrySetWindowRegion(IntPtr handle, PortableWindowRegion region)
    {
        ArgumentNullException.ThrowIfNull(region);
        if (handle == IntPtr.Zero)
        {
            return false;
        }

        lock (s_activeActivationsByHandleLock)
        {
            if (!s_activeActivationsByHandle.TryGetValue(handle, out var weakActivation))
            {
                return false;
            }

            if (!weakActivation.TryGetTarget(out var activation) || activation._isDisposed)
            {
                s_activeActivationsByHandle.Remove(handle);
                return false;
            }

            return activation.SetWindowRegion(region);
        }
    }

    private void UpdateNonActivatingOwnedWindowRegistration()
    {
        if (!_showActivated && _ownerWindow != null)
        {
            RegisterNonActivatingOwnedWindow();
            return;
        }

        RemoveNonActivatingOwnedWindowRegistration();
    }

    private void RegisterNonActivatingOwnedWindow()
    {
        if (_isRegisteredNonActivatingOwnedWindow)
        {
            return;
        }

        lock (s_nonActivatingOwnedActivationsLock)
        {
            CleanupNonActivatingOwnedWindowRegistrations();
            s_nonActivatingOwnedActivations.Add(new WeakReference<WpfPortableWindowActivation>(this));
            _isRegisteredNonActivatingOwnedWindow = true;
        }
    }

    private void RemoveNonActivatingOwnedWindowRegistration()
    {
        if (!_isRegisteredNonActivatingOwnedWindow)
        {
            return;
        }

        lock (s_nonActivatingOwnedActivationsLock)
        {
            for (int i = s_nonActivatingOwnedActivations.Count - 1; i >= 0; i--)
            {
                if (!s_nonActivatingOwnedActivations[i].TryGetTarget(out var activation) ||
                    ReferenceEquals(activation, this))
                {
                    s_nonActivatingOwnedActivations.RemoveAt(i);
                }
            }
        }

        _isRegisteredNonActivatingOwnedWindow = false;
    }

    private static bool HasVisibleNonActivatingOwnedWindow(object ownerWindow)
    {
        lock (s_nonActivatingOwnedActivationsLock)
        {
            var hasVisibleOwnedWindow = false;
            for (int i = s_nonActivatingOwnedActivations.Count - 1; i >= 0; i--)
            {
                if (!s_nonActivatingOwnedActivations[i].TryGetTarget(out var activation) ||
                    activation._isDisposed)
                {
                    s_nonActivatingOwnedActivations.RemoveAt(i);
                    continue;
                }

                if (!activation._showActivated &&
                    ReferenceEquals(activation._ownerWindow, ownerWindow) &&
                    activation.Host.IsVisible)
                {
                    hasVisibleOwnedWindow = true;
                }
            }

            return hasVisibleOwnedWindow;
        }
    }

    private static void CleanupNonActivatingOwnedWindowRegistrations()
    {
        for (int i = s_nonActivatingOwnedActivations.Count - 1; i >= 0; i--)
        {
            if (!s_nonActivatingOwnedActivations[i].TryGetTarget(out var activation) ||
                activation._isDisposed)
            {
                s_nonActivatingOwnedActivations.RemoveAt(i);
            }
        }
    }

    public static bool TryAttach(
        ProGpuWpfWindowHost host,
        object window,
        out WpfPortableWindowActivation? activation,
        double dpiScaleX = 1.0,
        double dpiScaleY = 1.0)
    {
        ArgumentNullException.ThrowIfNull(host);
        ArgumentNullException.ThrowIfNull(window);

        activation = null;
        var rootVisual = ResolveRootVisual(window);
        if (!host.TryCreatePortablePresentationSource(
                rootVisual: null,
                dpiScaleX,
                dpiScaleY) ||
            host.PortablePresentationSource is not { } portablePresentationSource ||
            host.PortablePresentationSourceBridge is not { } bridge)
        {
            return false;
        }

        activation = new WpfPortableWindowActivation(host, window, rootVisual, portablePresentationSource);
        try
        {
            activation.RegisterNativeInputPolicy();
            bridge.RootVisual = rootVisual;
            activation.TryRegisterMediaContextRenderService();
        }
        catch
        {
            activation.Dispose();
            activation = null;
            throw;
        }
        return true;
    }

    public static bool TryAttach(
        ProGpuWpfWindowHost host,
        object window,
        object portablePresentationSource,
        out WpfPortableWindowActivation? activation)
    {
        ArgumentNullException.ThrowIfNull(host);
        ArgumentNullException.ThrowIfNull(window);
        ArgumentNullException.ThrowIfNull(portablePresentationSource);

        activation = null;
        if (!host.TryBindPortablePresentationSource(portablePresentationSource) ||
            host.PortablePresentationSourceBridge is not { } bridge)
        {
            return false;
        }

        var rootVisual = ResolveRootVisual(window);
        activation = new WpfPortableWindowActivation(host, window, rootVisual, portablePresentationSource);
        try
        {
            activation.RegisterNativeInputPolicy();
            bridge.RootVisual = rootVisual;
            activation.TryRegisterMediaContextRenderService();
        }
        catch
        {
            activation.Dispose();
            activation = null;
            throw;
        }
        return true;
    }

    private void RegisterNativeInputPolicy()
    {
        try { Host.BindModalInputOwner(Window); }
        catch { Dispose(); throw; }
    }

    public static ProGpuWpfWindowOptions CreateHostOptions(
        object window,
        ProGpuWpfWindowOptions? fallback = null)
    {
        ArgumentNullException.ThrowIfNull(window);

        fallback ??= new ProGpuWpfWindowOptions();
        var options = new ProGpuWpfWindowOptions
        {
            Title = fallback.Title,
            Width = fallback.Width,
            Height = fallback.Height,
            Left = fallback.Left,
            Top = fallback.Top,
            VSync = fallback.VSync,
            IsVisible = fallback.IsVisible,
            Topmost = fallback.Topmost,
            ShowActivated = fallback.ShowActivated,
            Win32ShowInTaskbar = fallback.Win32ShowInTaskbar,
            X11ShowInTaskbar = fallback.X11ShowInTaskbar,
            TransparentFramebuffer = fallback.TransparentFramebuffer,
            RendererMode = fallback.RendererMode,
            NativeBackendOptions = fallback.NativeBackendOptions,
            Dx12CompilerOptions = fallback.Dx12CompilerOptions,
            DeviceProvider = fallback.DeviceProvider,
            EnableNativeMilHitTesting = fallback.EnableNativeMilHitTesting,
            EnableNativeModalSessions = fallback.EnableNativeModalSessions,
            WindowBorder = fallback.WindowBorder,
            CanMinimize = fallback.CanMinimize,
            CanMaximize = fallback.CanMaximize,
            WindowState = fallback.WindowState
        };

        if (TryGetPortableWindowState(window, out var windowState))
        {
            ApplyPortableWindowState(windowState, options);
        }

        return options;
    }

    private void SynchronizeInitialWindowState(bool updatePortablePresentationSource)
    {
        if (TryGetPortableWindowState(Window, out var windowState))
        {
            SynchronizeInitialWindowState(windowState, updatePortablePresentationSource);
            return;
        }

        SetHostClientSize(Host.Width, Host.Height, updatePortablePresentationSource);
    }

    private void ApplyStartupLocationBeforeFirstShow()
    {
        if (_startupLocationApplied ||
            !TryGetPortableWindowState(Window, out var state) ||
            !state.HasStartupLocation ||
            state.StartupLocation is not (1 or 2) ||
            (state.HasWindowState && state.WindowState != 0))
            return;

        PortableRect? ownerBounds = null;
        if (state.HasOwner && state.Owner != null &&
            TryGetActiveHost(state.Owner, out var ownerHost) &&
            ownerHost?.Left is int ownerLeft && ownerHost.Top is int ownerTop)
        {
            // The position is in units of the desktop, the size in device-independent ones.
            PortableDesktopTransform desktop = ownerHost.PortablePresentationSourceBridge?.DesktopTransform ?? default;
            ownerBounds = new PortableRect(ownerLeft, ownerTop,
                ownerHost.Width * (desktop.IsValid ? desktop.ScaleX : 1),
                ownerHost.Height * (desktop.IsValid ? desktop.ScaleY : 1));
        }

        if (state.StartupLocation == 2 && ownerBounds == null)
            return;

        bool centerOverOwner = state.StartupLocation == 2 &&
            (!TryGetPortableWindowState(state.Owner!, out var ownerState) ||
             !ownerState.HasWindowState || ownerState.WindowState == 0);

        IWpfMonitorService monitorService = Host.PlatformServices.Monitors;
        IReadOnlyList<WpfMonitorInfo> monitors = monitorService.GetMonitors();
        PortablePoint? pointerPosition = ownerBounds == null ? SelectStartupAnchor(monitorService) : null;

        PortableRect? workArea = SelectStartupWorkArea(monitors, ownerBounds, pointerPosition);
        if (workArea == null)
            return;

        double scale = ResolveStartupDesktopScale(
            monitors, workArea.Value, OperatingSystem.IsWindows() || OperatingSystem.IsLinux());
        double width = Host.Width * scale;
        double height = Host.Height * scale;
        double left;
        double top;
        bool positioned = centerOverOwner
            ? PortableWindowStartupPlacement.TryCenterOwner(
                ownerBounds!.Value, workArea.Value, width, height, out left, out top)
            : PortableWindowStartupPlacement.TryCenterScreen(
                workArea.Value, width, height, out left, out top);
        if (positioned)
        {
            int nativeLeft = ToLogicalPositionDimension(left);
            int nativeTop = ToLogicalPositionDimension(top);
            Host.SetPosition(nativeLeft, nativeTop);
            if (Window is IPortableWindowLocationSink locationSink)
                locationSink.OnPortableWindowLocationChanged(nativeLeft, nativeTop);
        }
    }

    /// <summary>
    /// The point whose screen an owner-less window opens on: the platform's focused screen when it
    /// has one (macOS), else the pointer position (WPF's own rule), else none.
    /// </summary>
    internal static PortablePoint? SelectStartupAnchor(IWpfMonitorService monitorService)
    {
        if (monitorService.TryGetFocusedScreenPosition(out double focusedX, out double focusedY) &&
            double.IsFinite(focusedX) && double.IsFinite(focusedY))
        {
            return new PortablePoint(focusedX, focusedY);
        }

        if (monitorService.TryGetPointerScreenPosition(out double pointerX, out double pointerY) &&
            double.IsFinite(pointerX) && double.IsFinite(pointerY))
        {
            return new PortablePoint(pointerX, pointerY);
        }

        return null;
    }

    /// <summary>
    /// The desktop units in a device-independent one, for a window that does not exist yet. Windows and X11 measure
    /// the desktop in pixels, macOS in points; a Wayland compositor ignores the position, whatever its units.
    /// </summary>
    internal static double ResolveStartupDesktopScale(
        IReadOnlyList<WpfMonitorInfo> monitors, PortableRect workArea, bool desktopIsInPixels)
    {
        if (!desktopIsInPixels) return 1;
        foreach (WpfMonitorInfo monitor in monitors)
        {
            if (monitor.WorkAreaX == workArea.X && monitor.WorkAreaY == workArea.Y &&
                monitor.WorkAreaWidth == workArea.Width && monitor.WorkAreaHeight == workArea.Height)
            {
                return double.IsFinite(monitor.DpiScale) && monitor.DpiScale > 0 ? monitor.DpiScale : 1;
            }
        }

        return 1;
    }

    internal static PortableRect? SelectStartupWorkArea(
        IReadOnlyList<WpfMonitorInfo> monitors,
        PortableRect? ownerBounds,
        PortablePoint? pointerPosition = null)
    {
        PortableRect? target = ownerBounds;
        if (target == null && pointerPosition is PortablePoint pointer &&
            double.IsFinite(pointer.X) && double.IsFinite(pointer.Y))
        {
            target = new PortableRect(pointer.X, pointer.Y, 0, 0);
        }

        var selection = new PortablePopupMonitorSelection(target ?? new PortableRect(0, 0, 0, 0));
        PortableRect? primaryWorkArea = null;
        PortableRect? firstWorkArea = null;
        for (int i = 0; i < monitors.Count; i++)
        {
            WpfMonitorInfo monitor = monitors[i];
            var screen = new PortableRect(monitor.X, monitor.Y, monitor.Width, monitor.Height);
            var workArea = new PortableRect(
                monitor.WorkAreaX, monitor.WorkAreaY, monitor.WorkAreaWidth, monitor.WorkAreaHeight);
            if (!PortablePopupMonitorSelection.IsValidMonitorBounds(screen, workArea))
                continue;

            firstWorkArea ??= workArea;
            if (monitor.IsPrimary)
                primaryWorkArea = workArea;
            if (target.HasValue)
                selection.Consider(screen, workArea, monitor.IsPrimary);
        }

        if (target.HasValue && selection.TryGetBounds(out var selected))
            return selected.WorkArea;
        return primaryWorkArea ?? firstWorkArea;
    }

    private static bool TryGetPortableWindowState(object window, out PortableWindowState state)
    {
        if (window is IPortableWindowStateSource stateSource &&
            stateSource.TryGetPortableWindowState(out state))
        {
            return true;
        }

        state = null!;
        return false;
    }

    private static void ApplyPortableWindowState(
        PortableWindowState state,
        ProGpuWpfWindowOptions options)
    {
        if (state.HasTitle)
        {
            options.Title = state.Title ?? string.Empty;
        }

        if (TryGetPositiveDimension(state.HasWidth, state.Width, out var width) ||
            TryGetPositiveDimension(state.HasActualWidth, state.ActualWidth, out width))
        {
            options.Width = ToLogicalClientDimension(width);
        }

        if (TryGetPositiveDimension(state.HasHeight, state.Height, out var height) ||
            TryGetPositiveDimension(state.HasActualHeight, state.ActualHeight, out height))
        {
            options.Height = ToLogicalClientDimension(height);
        }

        if (TryGetFiniteDimension(state.HasLeft, state.Left, out var left))
        {
            options.Left = ToLogicalPositionDimension(left);
        }

        if (TryGetFiniteDimension(state.HasTop, state.Top, out var top))
        {
            options.Top = ToLogicalPositionDimension(top);
        }

        if (TryMapPortableWindowState(state, out var mappedWindowState))
        {
            options.WindowState = mappedWindowState;
        }

        if (state.HasTopmost)
        {
            options.Topmost = state.Topmost;
        }

        if (state.HasShowInTaskbar)
        {
            options.Win32ShowInTaskbar = state.ShowInTaskbar;
            options.X11ShowInTaskbar = state.ShowInTaskbar;
        }

        if (state.HasShowActivated)
        {
            options.ShowActivated = state.ShowActivated;
        }

        if (state.HasAllowsTransparency)
        {
            options.TransparentFramebuffer = state.AllowsTransparency;
        }

        // A macOS backdrop material needs the framebuffer to be transparent from creation; it does not
        // require WindowStyle.None, so the native title bar and traffic lights stay available.
        if (state.HasMacWindow && WpfMacWindowIntegration.RequiresTransparentFramebuffer(state.MacBackdrop))
        {
            options.TransparentFramebuffer = true;
        }

        options.WindowBorder = ResolveWindowBorder(state, options.WindowBorder);
        if (state.HasResizeMode && TryMapResizeCapabilities(state.ResizeMode, out WindowResizeCapabilities capabilities))
        {
            options.CanMinimize = capabilities.CanMinimize;
            options.CanMaximize = capabilities.CanMaximize;
        }
    }

    private void SynchronizeInitialWindowState(
        PortableWindowState state,
        bool updatePortablePresentationSource)
    {
        UpdatePortableActivationHints(state);
        if (state.HasShowInTaskbar && OperatingSystem.IsWindows())
            Host.SetWin32TaskbarVisibility(state.ShowInTaskbar);
        else if (state.HasShowInTaskbar && OperatingSystem.IsLinux())
            Host.SetX11TaskbarVisibility(state.ShowInTaskbar);

        if (state.HasTitle)
        {
            Host.SetTitle(state.Title ?? string.Empty);
        }

        if (state.HasIcon)
        {
            Host.SetIcon(state.Icon);
        }

        if (TryMapPortableWindowState(state, out var mappedWindowState))
        {
            Host.SetWindowState(mappedWindowState);
        }

        if (state.HasTopmost)
        {
            Host.SetTopmost(state.Topmost);
        }

        bool canMaximize = Host.CanMaximize;
        if (state.HasResizeMode && TryMapResizeCapabilities(state.ResizeMode, out WindowResizeCapabilities capabilities))
        {
            _resizeModeCanMinimize = capabilities.CanMinimize;
            canMaximize = capabilities.CanMaximize;
        }
        Host.SetWindowBorder(ResolveWindowBorder(state, Host.WindowBorder), OffersMinimize, canMaximize);

        var hasWidth =
            TryGetPositiveDimension(state.HasWidth, state.Width, out var width) ||
            TryGetPositiveDimension(state.HasActualWidth, state.ActualWidth, out width);
        var hasHeight =
            TryGetPositiveDimension(state.HasHeight, state.Height, out var height) ||
            TryGetPositiveDimension(state.HasActualHeight, state.ActualHeight, out height);

        if (hasWidth || hasHeight)
        {
            SetHostClientSize(
                hasWidth ? ToHostClientDimension(width, horizontal: true) : Host.Width,
                hasHeight ? ToHostClientDimension(height, horizontal: false) : Host.Height,
                updatePortablePresentationSource);
        }
        else
        {
            SetHostClientSize(Host.Width, Host.Height, updatePortablePresentationSource);
        }

        var hasLeft = TryGetFiniteDimension(state.HasLeft, state.Left, out var left);
        var hasTop = TryGetFiniteDimension(state.HasTop, state.Top, out var top);
        var windowLeft = hasLeft ? ToLogicalPositionDimension(left) : Host.Left;
        var windowTop = hasTop ? ToLogicalPositionDimension(top) : Host.Top;
        if (windowLeft.HasValue && windowTop.HasValue)
        {
            Host.SetPosition(windowLeft.Value, windowTop.Value);
        }
    }

    private void UpdatePortableActivationHints(PortableWindowState state)
    {
        _showActivated = !state.HasShowActivated || state.ShowActivated;
        _ownerWindow = state.HasOwner ? state.Owner : null;
        // ShowDialog enters the modal scope of its window before it shows it.
        _isShownAsDialog = PortableModalInputScope.IsActive && PortableModalInputScope.AllowsInput(Window);
        UpdateNonActivatingOwnedWindowRegistration();
    }

    private void SetHostClientSize(int width, int height, bool updatePortablePresentationSource)
    {
        if (updatePortablePresentationSource)
        {
            Host.SetClientSize(width, height);
        }
        else
        {
            Host.SetInitialClientSize(width, height);
        }
    }

    private int ToHostClientDimension(double outerDimension, bool horizontal)
    {
        PortableWindowFrameInsets? frame = Host.GetLogicalNativeFrameInsets();
        if (frame is not { } knownFrame)
        {
            // Initial host options are an unqualified placeholder until the
            // hidden native window has published its actual non-client frame.
            return ToLogicalClientDimension(outerDimension);
        }

        double frameDimension = horizontal ? knownFrame.Horizontal : knownFrame.Vertical;
        return ToLogicalClientDimension(Math.Max(1, outerDimension - frameDimension));
    }

    private void OnHostNativeShowCompleted(object? sender, EventArgs e)
    {
        if (Host.NativeWindowHandle.Kind == NativeWindowKind.X11)
            SynchronizeShownWindowClientSize(Host.GetLogicalNativeFrameInsets());
    }

    internal void SynchronizeShownWindowClientSize(PortableWindowFrameInsets? frame)
    {
        if (_isDisposed || Host.WindowState != ProGpuWpfWindowState.Normal ||
            frame is not { IsValid: true } actualFrame ||
            !TryGetPortableWindowState(Window, out var state))
            return;

        // Use one post-map frame for both axes. Preserve explicit source outer
        // dimensions (or their actual SizeToContent result), not the temporary
        // client extent used while native decorations were unavailable.
        bool hasWidth = TryGetPositiveDimension(state.HasWidth, state.Width, out var width) ||
            TryGetPositiveDimension(state.HasActualWidth, state.ActualWidth, out width);
        bool hasHeight = TryGetPositiveDimension(state.HasHeight, state.Height, out var height) ||
            TryGetPositiveDimension(state.HasActualHeight, state.ActualHeight, out height);
        int clientWidth = hasWidth
            ? ToLogicalClientDimension(Math.Max(1, width - actualFrame.Horizontal)) : Host.Width;
        int clientHeight = hasHeight
            ? ToLogicalClientDimension(Math.Max(1, height - actualFrame.Vertical)) : Host.Height;
        if (clientWidth != Host.Width || clientHeight != Host.Height)
            Host.SetClientSize(clientWidth, clientHeight);
    }

    private static object ResolveRootVisual(object window)
    {
        return window;
    }

    private void OnHostClosing(object? sender, ProGpuWpfWindowClosingEventArgs e)
    {
        if (_isDisposed || _isClosingFromWpf)
        {
            return;
        }

        if (!PortableModalInputScope.AllowsInput(Window))
        {
            e.Cancel = true;
            return;
        }

        _isClosingFromNative = true;
        _wasActiveBeforeClosing = _isNativeActive;
        try
        {
            if (TryInvokeWindowClose(Window) == WpfWindowCloseResult.Canceled)
            {
                _wasActiveBeforeClosing = false;
                e.Cancel = true;
            }
        }
        finally
        {
            _isClosingFromNative = false;
        }
    }

    private void OnHostWindowEventReceived(object? sender, WpfWindowEventArgs e)
    {
        if (_isDisposed)
        {
            return;
        }

        Host.TraceNativeActivation(
            $"event={e.Kind}, showActivated={_showActivated}, visible={Host.IsVisible}");

        switch (e.Kind)
        {
            case WpfWindowEventKind.Activated:
                _isNativeActive = true;
                _activationOrder = ++s_activationOrder;
                if (!PortableModalInputScope.AllowsInput(Window))
                {
                    ReturnActivationToDialog();
                    break;
                }
                DispatchPortableActivationHooks(isActive: true);
                TrySetWindowActivationStateForHostEvent(isActive: true);
                break;
            case WpfWindowEventKind.Deactivated:
                _isNativeActive = false;
                RetireDeferredHostInput();
                _pressedMouseButtons.Clear();
                DispatchPortableActivationHooks(isActive: false);
                TrySetWindowActivationStateForHostEvent(isActive: false);
                break;
            case WpfWindowEventKind.Shown:
                DispatchPortableShowWindowHook(isShown: true);
                break;
            case WpfWindowEventKind.Hidden:
                RetireDeferredHostInput();
                _pressedMouseButtons.Clear();
                DispatchPortableShowWindowHook(isShown: false);
                break;
            case WpfWindowEventKind.WindowPositionChanged:
                DispatchPortableWindowPositionChangedHooks(e.Left, e.Top);
                break;
            case WpfWindowEventKind.WindowSizeChanged:
                DispatchPortableWindowSizeChangedHooks(e.Width, e.Height);
                break;
            case WpfWindowEventKind.WindowStateChanged:
                if (e.WindowState is { } state && Window is IPortableWindowStateSink stateSink)
                    stateSink.OnPortableWindowStateChanged((int)state);
                break;
            case WpfWindowEventKind.NonClientMouseMove:
            case WpfWindowEventKind.NonClientMouseDown:
            case WpfWindowEventKind.NonClientMouseUp:
            case WpfWindowEventKind.NonClientMouseDoubleClick:
                if (!PortableModalInputScope.AllowsInput(Window)) break;
                DispatchPortableNonClientMouseHook(e);
                break;
        }
    }

    private void DispatchPortableActivationHooks(bool isActive)
    {
        WpfPortablePresentationSourceBridge? bridge = Host.PortablePresentationSourceBridge;
        if (bridge == null)
        {
            return;
        }

        IntPtr activeWParam = new(isActive ? WA_ACTIVE : WA_INACTIVE);
        bridge.TryDispatchHwndSourceHook(WM_ACTIVATE, activeWParam, IntPtr.Zero, out _, out _);
        bridge.TryDispatchHwndSourceHook(WM_ACTIVATEAPP, isActive ? new IntPtr(1) : IntPtr.Zero, IntPtr.Zero, out _, out _);
    }

    private void DispatchPortableShowWindowHook(bool isShown)
    {
        WpfPortablePresentationSourceBridge? bridge = Host.PortablePresentationSourceBridge;
        if (bridge == null)
        {
            return;
        }

        bridge.TryDispatchHwndSourceHook(WM_SHOWWINDOW, isShown ? new IntPtr(1) : IntPtr.Zero, IntPtr.Zero, out _, out _);
    }

    private void DispatchPortableWindowPositionChangedHooks(int? left, int? top)
    {
        WpfPortablePresentationSourceBridge? bridge = Host.PortablePresentationSourceBridge;
        if (bridge == null)
        {
            return;
        }

        if (left.HasValue && top.HasValue)
        {
            Host.UpdatePortablePresentationSourceClientOrigin(left.Value, top.Value);
            if (Window is IPortableWindowLocationSink locationSink)
                locationSink.OnPortableWindowLocationChanged(left.Value, top.Value);
        }

        // WINDOWPOS messages require a real Win32 WINDOWPOS pointer. A
        // portable source has none: its typed origin is updated above and
        // the pointer-free MOVE notification follows for facade listeners.
        if (left.HasValue && top.HasValue)
        {
            bridge.TryDispatchHwndSourceHook(WM_MOVE, IntPtr.Zero, PackSignedLowHigh(left.Value, top.Value), out _, out _);
        }
    }

    private void DispatchPortableWindowSizeChangedHooks(int? width, int? height)
    {
        WpfPortablePresentationSourceBridge? bridge = Host.PortablePresentationSourceBridge;
        if (bridge == null)
        {
            return;
        }

        // Keep the same source policy on resize. Native Windows WPF receives
        // real WINDOWPOS messages from its HWND; portable sources publish
        // typed client geometry and the pointer-free SIZE notification.
        if (width.HasValue && height.HasValue)
        {
            bridge.TryDispatchHwndSourceHook(WM_SIZE, IntPtr.Zero, PackUnsignedLowHigh(width.Value, height.Value), out _, out _);
        }
    }

    private void DispatchPortableNonClientMouseHook(WpfWindowEventArgs e)
    {
        WpfPortablePresentationSourceBridge? bridge = Host.PortablePresentationSourceBridge;
        if (bridge == null || !TryMapNonClientMouseMessage(e.Kind, e.Button, out int message))
        {
            return;
        }

        int hitTestCode = e.HitTestCode == 0 ? HTCAPTION : e.HitTestCode;
        IntPtr lParam = PackSignedLowHigh(e.ScreenX ?? 0, e.ScreenY ?? 0);
        bridge.TryDispatchHwndSourceHook(message, new IntPtr(hitTestCode), lParam, out _, out _);
    }

    private static bool TryMapNonClientMouseMessage(
        WpfWindowEventKind kind,
        WpfMouseButton button,
        out int message)
    {
        switch (kind)
        {
            case WpfWindowEventKind.NonClientMouseMove:
                message = WM_NCMOUSEMOVE;
                return true;
            case WpfWindowEventKind.NonClientMouseDown:
                return TryMapNonClientMouseButtonMessage(
                    button,
                    WM_NCLBUTTONDOWN,
                    WM_NCRBUTTONDOWN,
                    WM_NCMBUTTONDOWN,
                    out message);
            case WpfWindowEventKind.NonClientMouseUp:
                return TryMapNonClientMouseButtonMessage(
                    button,
                    WM_NCLBUTTONUP,
                    WM_NCRBUTTONUP,
                    WM_NCMBUTTONUP,
                    out message);
            case WpfWindowEventKind.NonClientMouseDoubleClick:
                return TryMapNonClientMouseButtonMessage(
                    button,
                    WM_NCLBUTTONDBLCLK,
                    WM_NCRBUTTONDBLCLK,
                    WM_NCMBUTTONDBLCLK,
                    out message);
            default:
                message = 0;
                return false;
        }
    }

    private static bool TryMapNonClientMouseButtonMessage(
        WpfMouseButton button,
        int leftMessage,
        int rightMessage,
        int middleMessage,
        out int message)
    {
        switch (button)
        {
            case WpfMouseButton.Left:
                message = leftMessage;
                return true;
            case WpfMouseButton.Right:
                message = rightMessage;
                return true;
            case WpfMouseButton.Middle:
                message = middleMessage;
                return true;
            default:
                message = 0;
                return false;
        }
    }

    private static IntPtr PackSignedLowHigh(int low, int high)
    {
        uint packed = (ushort)low | ((uint)(ushort)high << 16);
        return new IntPtr(unchecked((int)packed));
    }

    private static IntPtr PackUnsignedLowHigh(int low, int high)
    {
        uint packed = (uint)(ushort)Math.Max(0, low) | ((uint)(ushort)Math.Max(0, high) << 16);
        return new IntPtr(unchecked((int)packed));
    }

    private void TrySetWindowActivationStateForHostEvent(bool isActive)
    {
        if (ShouldSuppressHostActivationEvent(isActive))
        {
            return;
        }

        try
        {
            TrySetWindowActivationState(Window, isActive);
        }
        catch (Exception ex) when (!isActive && IsRecoverablePortableDeactivationException(ex))
        {
            // A native focus-loss callback can arrive while a third-party control still owns mouse capture.
            // Keep the portable host alive if that capture-cancel path rejects an intermediate layout state.
        }
    }

    private bool ShouldSuppressHostActivationEvent(bool isActive)
    {
        if (!_showActivated)
        {
            return true;
        }

        return !isActive &&
            !Host.HasRequestedNativeActivationForAnotherHost() &&
            (Host.HasVisibleNativePortablePopup || HasVisibleNonActivatingOwnedWindow(Window));
    }

    private static bool IsRecoverablePortableDeactivationException(Exception exception)
    {
        var baseException = exception.GetBaseException();
        return baseException is ArgumentException or InvalidOperationException;
    }

    private static bool IsRecoverableDispatcherFlushException(Exception exception)
    {
        var baseException = exception.GetBaseException();
        return baseException is InvalidOperationException invalidOperation &&
            invalidOperation.Message.IndexOf(
                "dispatcher processing is suspended",
                StringComparison.OrdinalIgnoreCase) >= 0;
    }

    private void OnHostRenderWakeupRequested(object? sender, EventArgs e)
    {
        if (_isDisposed || _isFlushingWpfDispatcher)
        {
            return;
        }

        TryPromoteDispatcherTimers(Window);
        if (TryCloseHostWhenWindowDisposed())
        {
            return;
        }

        FlushWpfDispatcherOperations("Input", "Render", "ApplicationIdle");
        TryCloseHostWhenWindowDisposed();
    }

    private void OnHostUpdateTick(object? sender, EventArgs e)
    {
        if (_isDisposed || _isFlushingWpfDispatcher)
        {
            return;
        }

        ScheduleDeferredHostInput();
        if (_isDisposed) return;
        TryPromoteDispatcherTimers(Window);
        if (TryCloseHostWhenWindowDisposed())
        {
            return;
        }

        bool flushIdleWork = Interlocked.Exchange(ref _dispatcherIdleWorkPosted, 0) != 0;
        if (!TryFlushDispatcherOperations(Window, "Background", UpdateTickFlushTimeout))
        {
            // The budget ends the flush as soon as one operation outlasts it, which leaves the
            // layout pass that operation requested (Render priority) in the queue. The host
            // presents right after this tick, so without a second, equally bounded flush it
            // draws the stale layout first and anything posted meanwhile at a higher priority
            // overtakes the layout pass.
            FlushWpfDispatcherOperation("Render", UpdateTickFlushTimeout);
        }

        if (flushIdleWork)
        {
            FlushWpfDispatcherOperation("ApplicationIdle", ApplicationIdleFlushTimeout);
        }

        TryCloseHostWhenWindowDisposed();
    }

    private void OnDispatcherIdleWorkPosted()
    {
        if (_isDisposed)
        {
            return;
        }

        Interlocked.Exchange(ref _dispatcherIdleWorkPosted, 1);
        try
        {
            Host.TryRequestNativeLoopWakeup();
        }
        catch (ObjectDisposedException)
        {
            // A dispatcher post can race host teardown after a WPF close request.
        }
    }

    private void FlushWpfDispatcherOperations(params string[] markerPriorityNames)
    {
        lock (_deferredHostInputGate)
        {
            if (_isFlushingWpfDispatcher)
            {
                return;
            }

            _isFlushingWpfDispatcher = true;
        }

        try
        {
            foreach (string markerPriorityName in markerPriorityNames)
            {
                TimeSpan? timeout = string.Equals(markerPriorityName, "ApplicationIdle", StringComparison.Ordinal)
                    ? ApplicationIdleFlushTimeout
                    : null;
                FlushWpfDispatcherOperation(markerPriorityName, timeout);
            }
        }
        finally
        {
            lock (_deferredHostInputGate)
            {
                _isFlushingWpfDispatcher = false;
            }
        }

        // Deferred input is already posted to the source dispatcher. Do not
        // replay it here: that would let a Background barrier inside this frame
        // overtake accepted packets or race their scheduled operation.
    }

    private void FlushWpfDispatcherOperation(string markerPriorityName, TimeSpan? timeout)
    {
        TryFlushDispatcherOperations(Window, markerPriorityName, timeout);
    }

    private void OnHostInputReceived(object? sender, WpfInputEventArgs e)
    {
        if (_isDisposed)
        {
            ProGpuWpfWindowHost.TraceInputEvent("activation dropped (disposed)", e);
            return;
        }

        if (e.Kind != WpfInputEventKind.MouseCancel && !PortableModalInputScope.AllowsInput(Window))
        {
            ProGpuWpfWindowHost.TraceInputEvent("activation dropped (another window is modal)", e);
            RetireDeferredHostInput();
            _pressedMouseButtons.Clear();
            e.Handled = true;
            return;
        }

        if (e.Kind == WpfInputEventKind.MouseCancel)
        {
            // Cancellation invalidates older queued motion immediately, not
            // after replaying it against a capture which is being retired.
            RetireDeferredHostInput();
            // Preserve the original synchronous source capture-cancel path.
            // A new press from its callbacks belongs to the new generation.
            DispatchHostInput(e);
            return;
        }

        if (TryDeferHostInput(e))
        {
            ProGpuWpfWindowHost.TraceInputEvent("activation deferred", e);
            ScheduleDeferredHostInput();
            return;
        }

        DispatchHostInput(e);
    }

    private void DispatchHostInput(WpfInputEventArgs e, DeferredHostInput? deferred = null)
    {
        if (_isDisposed || (deferred != null && !IsDeferredHostInputCurrent(deferred)))
        {
            ProGpuWpfWindowHost.TraceInputEvent(
                _isDisposed ? "dispatch dropped (disposed)" : "dispatch dropped (stale deferred input)", e);
            return;
        }

        ulong releasedPress = 0;
        bool releaseButtonAfterDispatch = e.Kind == WpfInputEventKind.MouseUp &&
            e.Button != WpfMouseButton.None &&
            _pressedMouseButtons.TryGetValue(e.Button, out releasedPress);
        if (e.Kind == WpfInputEventKind.MouseCancel) _pressedMouseButtons.Clear();
        if (e.Kind == WpfInputEventKind.MouseDown && e.Button != WpfMouseButton.None)
        {
            _pressedMouseButtons[e.Button] = unchecked(++_pointerPressGeneration);
        }

        try
        {
            if (TryDispatchHostInputToWindowDispatcher(e, deferred))
            {
                return;
            }

            ProcessHostInputAndRequestRender(e, deferred);
            if (_pressedMouseButtons.Count != 0)
            {
                // Native callbacks can also run on the WPF dispatcher itself.
                // A coalesced render request does not arrange Thumb before the
                // next move in that native poll; drain its layout work here too.
                FlushWpfDispatcherOperations("Render");
            }
        }
        catch (Exception exception)
        {
            if (!TryReportInputExceptionToWindowDispatcher(exception))
            {
                throw;
            }
        }
        finally
        {
            if (releaseButtonAfterDispatch &&
                _pressedMouseButtons.TryGetValue(e.Button, out ulong currentPress) &&
                currentPress == releasedPress)
            {
                // Source callbacks may cancel or reopen a popup and start a new
                // press. Only retire the press this up event actually observed;
                // the new one still needs per-event drag layout.
                _pressedMouseButtons.Remove(e.Button);
            }
        }
    }

    private bool TryReportInputExceptionToWindowDispatcher(Exception exception)
    {
        if (!TryGetWindowActivationService(out var activationService))
        {
            return false;
        }

        return activationService.TryBeginInvokeInput(
            Window,
            () => ExceptionDispatchInfo.Capture(exception).Throw());
    }

    private void ProcessHostInputAndRequestRender(WpfInputEventArgs e, DeferredHostInput? deferred = null)
    {
        if (_isDisposed || (deferred != null && !IsDeferredHostInputCurrent(deferred))) return;
        // Recheck after queueing and do not schedule a frame for rejected input.
        if (e.Kind != WpfInputEventKind.MouseCancel && !PortableModalInputScope.AllowsInput(Window))
        {
            _pressedMouseButtons.Clear();
            e.Handled = true;
            return;
        }
        ProcessHostInput(e);
        RequestRenderFromMediaContext(RootVisual, TimeSpan.Zero);
    }

    private void ProcessHostInput(WpfInputEventArgs e)
    {
        if (_isDisposed)
        {
            return;
        }

        Host.TraceNativeActivation(
            $"input={e.Kind}, showActivated={_showActivated}, visible={Host.IsVisible}");

        bool suppressActivation = TryDispatchPortableMouseActivateHook(e, out bool eatInput);
        bool isActivationInput = e.Kind == WpfInputEventKind.MouseDown;
        if (isActivationInput && !suppressActivation && _showActivated)
        {
            TrySetWindowActivationState(Window, isActive: true);
        }
        else if (isActivationInput && !suppressActivation && _ownerWindow != null)
        {
            TrySetWindowActivationState(_ownerWindow, isActive: true);
        }

        if (eatInput)
        {
            ProGpuWpfWindowHost.TraceInputEvent("process eaten (WM_MOUSEACTIVATE hook)", e);
            e.Handled = true;
            return;
        }

        if (Host.TryProcessPortablePopupInput(e))
        {
            ProGpuWpfWindowHost.TraceInputEvent("process consumed by a portable popup", e);
            return;
        }

        bool forwarded = TryForwardInputToWindow(Window, e);
        ProGpuWpfWindowHost.TraceInputEvent(forwarded ? "process forwarded" : "process not forwarded (no route)", e);
    }

    private bool TryDispatchPortableMouseActivateHook(WpfInputEventArgs e, out bool eatInput)
    {
        eatInput = false;
        if (e.Kind != WpfInputEventKind.MouseDown)
        {
            return false;
        }

        WpfPortablePresentationSourceBridge? bridge = Host.PortablePresentationSourceBridge;
        if (bridge == null || !TryMapMouseDownMessage(e.Button, out int mouseMessage))
        {
            return false;
        }

        if (!bridge.TryDispatchHwndSourceHook(
                WM_MOUSEACTIVATE,
                bridge.Handle,
                PackUnsignedLowHigh(HTCLIENT, mouseMessage),
                out IntPtr result,
                out bool handled) ||
            !handled)
        {
            return false;
        }

        int mouseActivateResult = result.ToInt32();
        eatInput = mouseActivateResult is MA_ACTIVATEANDEAT or MA_NOACTIVATEANDEAT;
        return mouseActivateResult is MA_NOACTIVATE or MA_NOACTIVATEANDEAT;
    }

    private static bool TryMapMouseDownMessage(WpfMouseButton button, out int message)
    {
        switch (button)
        {
            case WpfMouseButton.Left:
                message = WM_LBUTTONDOWN;
                return true;
            case WpfMouseButton.Right:
                message = WM_RBUTTONDOWN;
                return true;
            case WpfMouseButton.Middle:
                message = WM_MBUTTONDOWN;
                return true;
            case WpfMouseButton.XButton1:
            case WpfMouseButton.XButton2:
                message = WM_XBUTTONDOWN;
                return true;
            default:
                message = 0;
                return false;
        }
    }

    private bool TryDispatchHostInputToWindowDispatcher(WpfInputEventArgs e, DeferredHostInput? deferred)
    {
        var callback = new Action(() => ProcessHostInputAndRequestRender(e, deferred));
        if (TryGetWindowActivationService(out var activationService) &&
            activationService.TryBeginInvokeInput(Window, callback))
        {
            // Passive pointer movement only needs input dispatch here; the owner loop
            // consumes its render request once after the native event batch. During a
            // pressed-button interaction, preserve per-event layout because controls
            // such as Thumb calculate each delta from the preceding move's layout.
            if (e.Kind == WpfInputEventKind.MouseMove && _pressedMouseButtons.Count == 0)
            {
                FlushWpfDispatcherOperations("Input");
            }
            else
            {
                FlushWpfDispatcherOperations("Input", "Render");
            }

            Host.TryRequestNativeLoopWakeup();
            return true;
        }

        return false;
    }

    private static bool TryForwardInputToWindow(object window, WpfInputEventArgs e)
    {
        bool available = TryGetWindowActivationService(out var activationService);
        if (WpfNativePointerInput.RequiresNativeDispatch(e))
            return WpfNativePointerInput.Forward(activationService, window, e, presentationSource: false);
        if (available)
        {
            var input = CreatePortableWindowInputEvent(e);
            if (activationService.TryProcessInputEvent(window, input))
            {
                e.Handled = input.Handled;
                return true;
            }
        }

        return false;
    }

    private static PortableWindowInputEvent CreatePortableWindowInputEvent(WpfInputEventArgs e)
    {
        return new PortableWindowInputEvent(
            (int)e.Kind,
            e.Key,
            e.ScanCode,
            e.Character,
            e.X,
            e.Y,
            e.DeltaX,
            e.DeltaY,
            (int)e.Button,
            (int)e.Modifiers)
        {
            Timestamp = e.Timestamp
        };
    }

    private void OnHostDragDropReceived(object? sender, WpfDragDropEventArgs e)
    {
        if (_isDisposed)
        {
            return;
        }

        if (!PortableModalInputScope.AllowsInput(Window))
        {
            e.AcceptedEffect = WpfDragDropEffects.None;
            return;
        }

        TryForwardDropToWindow(Window, e);
    }

    private static bool TryForwardDropToWindow(object window, WpfDragDropEventArgs e)
    {
        return TryProcessPortableDragDrop(window, e);
    }

    private static bool TryProcessPortableDragDrop(object window, WpfDragDropEventArgs e)
    {
        if (TryGetWindowActivationService(out var activationService) &&
            activationService.TryProcessDragDropEvent(
                window,
                (int)e.Kind,
                e.Data,
                e.X,
                e.Y,
                (int)e.AllowedEffects,
                (int)e.AcceptedEffect,
                out int typedAcceptedEffect))
        {
            e.AcceptedEffect = (WpfDragDropEffects)typedAcceptedEffect;
            return true;
        }

        return false;
    }

    private static WpfWindowCloseResult TryInvokeWindowClose(object window)
    {
        if (TryGetWindowActivationService(out var activationService) &&
            activationService.TryCloseWindow(window, out var typedCloseResult))
        {
            return MapCloseResult(typedCloseResult);
        }

        return WpfWindowCloseResult.NotInvoked;
    }

    private bool TryCloseHostWhenWindowDisposed()
    {
        if (_isDisposed || _isClosingFromWpf)
        {
            return false;
        }

        if (!TryGetWindowActivationService(out var activationService) ||
            !activationService.TryIsWindowDisposed(Window, out bool isDisposed) ||
            !isDisposed)
        {
            return false;
        }

        Close();
        return true;
    }

    private static WpfWindowCloseResult MapCloseResult(PortableWindowCloseResult result)
    {
        return result switch
        {
            PortableWindowCloseResult.Closed => WpfWindowCloseResult.Closed,
            PortableWindowCloseResult.Canceled => WpfWindowCloseResult.Canceled,
            _ => WpfWindowCloseResult.NotInvoked
        };
    }

    private enum WpfWindowCloseResult
    {
        NotInvoked,
        Closed,
        Canceled
    }

    private static bool TrySetWindowActivationState(object window, bool isActive)
    {
        if (TryGetWindowActivationService(out var activationService) &&
            activationService.TrySetActivationState(window, isActive))
        {
            return true;
        }

        return false;
    }

    private bool TryRegisterMediaContextRenderService()
    {
        if (TryGetWindowActivationService(out var activationService) &&
            activationService.TryRegisterMediaContextRenderService(
                Window,
                RequestRenderFromMediaContext,
                out var registration) &&
            registration != null)
        {
            _mediaContextRenderRegistration?.Dispose();
            _mediaContextRenderRegistration = registration;
            _animationStepRegistration?.Dispose();
            activationService.TryRegisterAnimationStepSource(Window, Host.GetNextAnimationStep, out _animationStepRegistration);
            return _mediaContextRenderRegistration != null;
        }

        return false;
    }

    private void RequestRenderFromMediaContext()
    {
        RequestRenderFromMediaContext(null, TimeSpan.Zero);
    }

    private void RequestRenderFromMediaContext(TimeSpan delay)
    {
        RequestRenderFromMediaContext(null, delay);
    }

    private void RequestRenderFromMediaContext(object? invalidatedSource, TimeSpan delay)
    {
        if (_isDisposed)
        {
            return;
        }

        try
        {
            Host.RequestMediaContextRenderAndWakeNativeLoop(invalidatedSource, delay);
        }
        catch (ObjectDisposedException)
        {
            // Host-first disposal can leave one stale MediaContext callback until activation cleanup.
        }
    }

    private static bool TryFlushDispatcherOperations(object window, string markerPriorityName, TimeSpan? timeout = null)
    {
        if (TryGetWindowActivationService(out var activationService))
        {
            try
            {
                if (activationService.TryFlushDispatcherOperations(window, markerPriorityName, timeout))
                {
                    return true;
                }
            }
            catch (Exception ex) when (IsRecoverableDispatcherFlushException(ex))
            {
                return false;
            }
        }

        return false;
    }

    private static bool TryRegisterDispatcherIdleWorkNotification(
        object window,
        Action workPosted,
        out IDisposable? registration)
    {
        registration = null;
        return TryGetWindowActivationService(out var activationService) &&
            activationService.TryRegisterDispatcherIdleWorkNotification(
                window,
                workPosted,
                out registration);
    }

    private static bool TryPromoteDispatcherTimers(object window)
    {
        if (TryGetWindowActivationService(out var activationService))
        {
            return activationService.TryPromoteDispatcherTimers(window, Environment.TickCount);
        }

        return false;
    }

    private static bool TryGetWindowActivationService(
        out IPortableWindowActivationServiceRegistrar activationService)
    {
        if (PortableWpfServiceRegistry.TryGetWindowActivationService(
                PortableWpfServiceKey.PresentationFramework,
                out activationService))
        {
            return true;
        }

        activationService = null!;
        return false;
    }

    private static bool IsCurrentApplicationMainWindow(object window)
    {
        if (TryGetWindowActivationService(out var activationService) &&
            activationService.TryIsCurrentApplicationMainWindow(window, out bool isMainWindow))
        {
            return isMainWindow;
        }

        return false;
    }

    private static string? ShowPortableMessageBox(PortableMessageBoxRequest request)
    {
        var options = new WpfMessageBoxOptions
        {
            Owner = request.Owner,
            MessageBoxText = request.MessageBoxText,
            Caption = request.Caption,
            Button = request.Button,
            Icon = request.Icon,
            DefaultResult = request.DefaultResult,
            Options = request.Options,
            FallbackResult = request.FallbackResult
        };

        try
        {
            return CrossPlatformWpfPlatformServices.Instance.MessageBoxes.Show(options);
        }
        catch (PlatformNotSupportedException)
        {
            return options.FallbackResult;
        }
        catch (InvalidOperationException)
        {
            return options.FallbackResult;
        }
        catch (System.ComponentModel.Win32Exception)
        {
            return options.FallbackResult;
        }
    }

    private static bool LaunchPortableUri(PortableLaunchRequest request)
    {
        try
        {
            CrossPlatformWpfPlatformServices.Instance.Launcher
                .OpenUriAsync(request.Uri)
                .AsTask()
                .GetAwaiter()
                .GetResult();
            return true;
        }
        catch (PlatformNotSupportedException)
        {
            return false;
        }
        catch (InvalidOperationException)
        {
            return false;
        }
        catch (System.ComponentModel.Win32Exception)
        {
            return false;
        }
    }

    private static string? GetPortableClipboardText()
    {
        try
        {
            string? text = CrossPlatformWpfPlatformServices.Instance.Clipboard
                .GetTextAsync()
                .AsTask()
                .GetAwaiter()
                .GetResult();
            return string.IsNullOrEmpty(text) ? null : text;
        }
        catch (PlatformNotSupportedException)
        {
            return null;
        }
        catch (InvalidOperationException)
        {
            return null;
        }
        catch (System.ComponentModel.Win32Exception)
        {
            return null;
        }
    }

    private static void SetPortableClipboardText(string? text)
    {
        try
        {
            CrossPlatformWpfPlatformServices.Instance.Clipboard
                .SetTextAsync(text)
                .AsTask()
                .GetAwaiter()
                .GetResult();
        }
        catch (PlatformNotSupportedException)
        {
        }
        catch (InvalidOperationException)
        {
        }
        catch (System.ComponentModel.Win32Exception)
        {
        }
    }

    private static PortableFileDialogResult? ShowPortableFileDialog(PortableFileDialogRequest request)
    {
        string kind = request.Kind;
        var options = new WpfFileDialogOptions
        {
            Title = request.Title,
            InitialDirectory = request.InitialDirectory,
            DefaultDirectory = request.DefaultDirectory,
            SuggestedFileName = request.SuggestedItemName,
            FileTypePatterns = ReadFileDialogPatterns(request.Filter),
            Filter = request.Filter,
            FilterIndex = request.FilterIndex,
            DefaultExtension = request.DefaultExtension,
            AllowMultipleSelection = request.AllowMultipleSelection
        };

        using var cancellation = new CancellationTokenSource();
        IDisposable? namedOwner = null;
        try
        {
            if (OperatingSystem.IsLinux())
            {
                // Before the wait: the compositor's answer is read here.
                string parent = string.Empty;
                namedOwner = FindDialogOwner()?.NameForPortal(out parent);
                options.ParentWindow = parent;
            }

            var fileDialogs = CrossPlatformWpfPlatformServices.Instance.FileDialogs;
            if (kind == "OpenFile" && request.AllowMultipleSelection)
            {
                string[]? selectedPaths = WaitForFileDialog(request, fileDialogs.OpenFilesAsync(options, cancellation.Token), cancellation);
                return selectedPaths is { Length: > 0 }
                    ? new PortableFileDialogResult(selectedPaths)
                    : null;
            }


            if (kind == "PickFolder")
            {
                string[]? selectedPaths = WaitForFileDialog(request, fileDialogs.PickFoldersAsync(options, cancellation.Token), cancellation);
                return selectedPaths is { Length: > 0 }
                    ? new PortableFileDialogResult(selectedPaths)
                    : null;
            }

            string? selectedPath = kind switch
            {
                "SaveFile" => WaitForFileDialog(request, fileDialogs.SaveFileAsync(options, cancellation.Token), cancellation),
                _ => WaitForFileDialog(request, fileDialogs.OpenFileAsync(options, cancellation.Token), cancellation)
            };
            return selectedPath == null ? null : new PortableFileDialogResult(selectedPath);
        }
        catch (PlatformNotSupportedException)
        {
            return null;
        }
        catch (System.ComponentModel.Win32Exception)
        {
            return null;
        }
        catch (InvalidOperationException)
        {
            return null;
        }
        finally
        {
            namedOwner?.Dispose();
        }
    }

    /// <summary>The active window of this thread, or else the last one that was. Popups are none of these.</summary>
    private static ProGpuWpfWindowHost? FindDialogOwner()
    {
        WpfPortableWindowActivation? owner = null;
        lock (s_activeActivationsByHandleLock)
        {
            foreach (var reference in s_activeActivationsByHandle.Values)
            {
                if (reference.TryGetTarget(out var candidate) && candidate._activationOrder > (owner?._activationOrder ?? 0) &&
                    candidate.CanBecomeActive() && candidate.Host.PlatformServices.Dispatcher.CheckAccess())
                {
                    owner = candidate;
                }
            }
        }

        return owner?.Host;
    }

    /// <summary>
    /// A dialog of this process has its answer already. One that another program shows is waited for in a nested loop, so
    /// that the windows are drawn and answer the desktop. The program may end during that; the dialog is closed then.
    /// </summary>
    private static T? WaitForFileDialog<T>(PortableFileDialogRequest request, ValueTask<T?> dialog, CancellationTokenSource cancellation)
        where T : class
    {
        Task<T?> task = dialog.AsTask();
        if (task.IsCompleted || request.WaitForDialog is not { } wait)
        {
            return task.GetAwaiter().GetResult();
        }

        try
        {
            wait(task);
        }
        finally
        {
            if (!task.IsCompleted)
            {
                cancellation.Cancel();
                // Nobody asks for the answer any more, nor for its failure.
                task.ContinueWith(static ended => _ = ended.Exception, CancellationToken.None,
                    TaskContinuationOptions.OnlyOnFaulted, TaskScheduler.Default);
            }
        }

        return task.IsCompletedSuccessfully || task.IsFaulted ? task.GetAwaiter().GetResult() : null;
    }

    private static int? ShowPortableColorDialog(PortableColorDialogRequest request)
    {
        var options = new WpfColorDialogOptions
        {
            InitialArgb = request.InitialArgb,
            CustomColors = request.CustomColors
        };

        try
        {
            return CrossPlatformWpfPlatformServices.Instance.ColorDialogs.Show(options);
        }
        catch (PlatformNotSupportedException)
        {
            return null;
        }
        catch (System.ComponentModel.Win32Exception)
        {
            return null;
        }
        catch (InvalidOperationException)
        {
            return null;
        }
    }

    private static PortableFontDialogResult? ShowPortableFontDialog(PortableFontDialogRequest request)
    {
        var options = new WpfFontDialogOptions
        {
            FamilyName = request.FamilyName,
            Size = request.Size,
            Style = request.Style,
            Unit = request.Unit,
            ShowEffects = request.ShowEffects,
            ShowColor = request.ShowColor,
            MinSize = request.MinSize,
            MaxSize = request.MaxSize
        };

        try
        {
            WpfFontDialogResult? result = CrossPlatformWpfPlatformServices.Instance.FontDialogs.Show(options);
            return result == null
                ? null
                : new PortableFontDialogResult(result.FamilyName, result.Size, result.Style, result.Unit);
        }
        catch (PlatformNotSupportedException)
        {
            return null;
        }
        catch (System.ComponentModel.Win32Exception)
        {
            return null;
        }
        catch (InvalidOperationException)
        {
            return null;
        }
    }

    internal static IReadOnlyList<string> ReadFileDialogPatterns(string filter)
    {
        if (string.IsNullOrEmpty(filter))
        {
            return Array.Empty<string>();
        }

        List<string>? patterns = null;
        int segmentStart = 0;
        int segmentIndex = 0;
        for (int i = 0; i <= filter.Length; i++)
        {
            if (i == filter.Length || filter[i] == '|')
            {
                if ((segmentIndex & 1) != 0)
                {
                    AddFileDialogPatterns(filter.AsSpan(segmentStart, i - segmentStart), ref patterns);
                }

                segmentStart = i + 1;
                segmentIndex++;
            }
        }

        return patterns is null ? Array.Empty<string>() : patterns;
    }

    private static void AddFileDialogPatterns(ReadOnlySpan<char> patternSegment, ref List<string>? patterns)
    {
        int patternStart = 0;
        for (int i = 0; i <= patternSegment.Length; i++)
        {
            if (i == patternSegment.Length || patternSegment[i] == ';')
            {
                ReadOnlySpan<char> pattern = patternSegment.Slice(patternStart, i - patternStart).Trim();
                if (!pattern.IsEmpty)
                {
                    patterns ??= new List<string>(4);
                    patterns.Add(pattern.ToString());
                }

                patternStart = i + 1;
            }
        }
    }

    private static bool TryMapWindowState(object? windowState, out ProGpuWpfWindowState mappedWindowState)
    {
        if (TryConvertEnumNumber(windowState, out var value) &&
            TryMapWindowStateValue(value, out mappedWindowState))
        {
            return true;
        }

        return TryMapWindowStateName(windowState?.ToString(), out mappedWindowState);
    }

    private static bool TryMapPortableWindowState(
        PortableWindowState state,
        out ProGpuWpfWindowState mappedWindowState)
    {
        if (!state.HasWindowState)
        {
            mappedWindowState = ProGpuWpfWindowState.Normal;
            return false;
        }

        return TryMapWindowStateValue(state.WindowState, out mappedWindowState);
    }

    private static bool TryMapWindowStateValue(
        int windowState,
        out ProGpuWpfWindowState mappedWindowState)
    {
        switch (windowState)
        {
            case 0:
                mappedWindowState = ProGpuWpfWindowState.Normal;
                return true;
            case 1:
                mappedWindowState = ProGpuWpfWindowState.Minimized;
                return true;
            case 2:
                mappedWindowState = ProGpuWpfWindowState.Maximized;
                return true;
            default:
                mappedWindowState = ProGpuWpfWindowState.Normal;
                return false;
        }
    }

    private static bool TryMapWindowStateName(
        string? windowState,
        out ProGpuWpfWindowState mappedWindowState)
    {
        switch (windowState)
        {
            case "Minimized":
                mappedWindowState = ProGpuWpfWindowState.Minimized;
                return true;
            case "Maximized":
                mappedWindowState = ProGpuWpfWindowState.Maximized;
                return true;
            case "Normal":
                mappedWindowState = ProGpuWpfWindowState.Normal;
                return true;
            default:
                mappedWindowState = ProGpuWpfWindowState.Normal;
                return false;
        }
    }

    private static ProGpuWpfWindowBorder ResolveWindowBorder(
        PortableWindowState state,
        ProGpuWpfWindowBorder fallback)
    {
        if (state.HasWindowStyle && state.WindowStyle == 0)
        {
            return state.HasResizeMode &&
                TryMapResizeModeValue(state.ResizeMode, out ProGpuWpfWindowBorder customChromeBorder) &&
                customChromeBorder == ProGpuWpfWindowBorder.Resizable
                    ? ProGpuWpfWindowBorder.HiddenResizable
                    : ProGpuWpfWindowBorder.Hidden;
        }

        return state.HasResizeMode &&
            TryMapResizeModeValue(state.ResizeMode, out ProGpuWpfWindowBorder mappedBorder)
                ? mappedBorder
                : fallback;
    }

    private static ProGpuWpfWindowBorder ResolveWindowBorder(
        object? resizeMode,
        object? windowStyle,
        ProGpuWpfWindowBorder fallback)
    {
        if (IsHiddenWindowStyle(windowStyle))
        {
            return TryMapResizeModeToWindowBorder(resizeMode, out ProGpuWpfWindowBorder customChromeBorder) &&
                customChromeBorder == ProGpuWpfWindowBorder.Resizable
                    ? ProGpuWpfWindowBorder.HiddenResizable
                    : ProGpuWpfWindowBorder.Hidden;
        }

        return TryMapResizeModeToWindowBorder(resizeMode, out ProGpuWpfWindowBorder mappedBorder)
            ? mappedBorder
            : fallback;
    }

    private static bool TryMapResizeModeToWindowBorder(
        object? resizeMode,
        out ProGpuWpfWindowBorder windowBorder)
    {
        windowBorder = ProGpuWpfWindowBorder.Resizable;
        return TryReadResizeMode(resizeMode, out int value) && TryMapResizeModeValue(value, out windowBorder);
    }

    private static bool TryMapResizeModeValue(
        int resizeMode,
        out ProGpuWpfWindowBorder windowBorder)
    {
        bool mapped = TryMapResizeCapabilities(resizeMode, out WindowResizeCapabilities capabilities);
        windowBorder = mapped ? capabilities.Border : ProGpuWpfWindowBorder.Resizable;
        return mapped;
    }

    private readonly record struct WindowResizeCapabilities(
        ProGpuWpfWindowBorder Border, bool CanMinimize, bool CanMaximize);

    private static bool TryMapResizeCapabilities(int resizeMode, out WindowResizeCapabilities capabilities)
    {
        capabilities = resizeMode switch
        {
            0 => new(ProGpuWpfWindowBorder.Fixed, false, false),
            1 => new(ProGpuWpfWindowBorder.Fixed, true, false),
            2 or 3 => new(ProGpuWpfWindowBorder.Resizable, true, true),
            _ => default
        };
        return resizeMode is >= 0 and <= 3;
    }

    private static bool TryReadResizeMode(object? resizeMode, out int value)
    {
        if (resizeMode != null && TryConvertEnumNumber(resizeMode, out value)) return true;
        value = resizeMode?.ToString() switch
        {
            "NoResize" => 0,
            "CanMinimize" => 1,
            "CanResize" => 2,
            "CanResizeWithGrip" => 3,
            _ => -1
        };
        return value >= 0;
    }

    private static bool IsHiddenWindowStyle(object? windowStyle)
    {
        if (TryConvertEnumNumber(windowStyle, out var value))
        {
            return value == 0;
        }

        return string.Equals(windowStyle?.ToString(), "None", StringComparison.Ordinal);
    }

    private static bool TryConvertEnumNumber(object? value, out int number)
    {
        number = 0;
        if (value == null || value is string)
        {
            return false;
        }

        try
        {
            number = Convert.ToInt32(value, CultureInfo.InvariantCulture);
            return true;
        }
        catch (FormatException)
        {
            return false;
        }
        catch (InvalidCastException)
        {
            return false;
        }
        catch (OverflowException)
        {
            return false;
        }
    }

    private void ThrowIfDisposed()
    {
        ObjectDisposedException.ThrowIf(_isDisposed, this);
    }

    private static bool TryCreateActivation(
        object window,
        Func<object, ProGpuWpfWindowHost>? hostFactory,
        out WpfPortableWindowActivation? activation,
        bool hidden = false)
    {
        activation = null;
        ProGpuWpfWindowHost host = hostFactory == null
            ? new ProGpuWpfWindowHost(CreateHostOptions(window))
            : hostFactory(window) ?? throw new InvalidOperationException("The configured portable host factory returned no host.");
        bool transferred = false;
        try
        {
            if (hidden)
            {
                // EnsureHandle publishes a source, not a visible/renderable WPF
                // root. Use the existing hidden platform window initializer;
                // the first Show attaches the tree to this same source.
                if (!host.TryCreatePortablePresentationSource() ||
                    host.PortablePresentationSource is not { } source)
                {
                    return false;
                }
                activation = new WpfPortableWindowActivation(host, window, ResolveRootVisual(window), source)
                {
                    _attachRootOnShow = true
                };
                activation.RegisterNativeInputPolicy();
                host.InitializeHidden();
                activation.TryRegisterMediaContextRenderService();
            }
            else
            {
                // The source root must measure against the real native client,
                // so create its source first, publish the hidden native frame,
                // and only then attach the visual tree to that same source.
                if (!host.TryCreatePortablePresentationSource() ||
                    host.PortablePresentationSource is not { } source ||
                    host.PortablePresentationSourceBridge == null)
                {
                    return false;
                }
                activation = new WpfPortableWindowActivation(host, window, ResolveRootVisual(window), source)
                {
                    // Window has not received its portable activation until
                    // TryActivate returns. Root layout must wait for Show,
                    // when source ownership and the native frame both exist.
                    _attachRootOnShow = true
                };
                activation.RegisterNativeInputPolicy();
                host.InitializeHidden();
                activation.SynchronizeInitialWindowState(updatePortablePresentationSource: false);
                activation.TryRegisterMediaContextRenderService();
            }

            transferred = true;
            return true;
        }
        finally
        {
            if (!transferred)
            {
                if (activation != null)
                {
                    activation.Dispose();
                    activation = null;
                }
                else
                {
                    host.Dispose();
                }
            }
        }
    }

    private static bool TryMapPositiveDimension(object? value, out double mappedValue)
    {
        if (!TryMapFiniteDimension(value, out mappedValue))
        {
            return false;
        }

        return mappedValue > 0.0;
    }

    private static bool TryMapFiniteDimension(object? value, out double mappedValue)
    {
        mappedValue = 0.0;
        if (value == null)
        {
            return false;
        }

        try
        {
            mappedValue = Convert.ToDouble(value, CultureInfo.InvariantCulture);
        }
        catch (FormatException)
        {
            return false;
        }
        catch (InvalidCastException)
        {
            return false;
        }

        return double.IsFinite(mappedValue);
    }

    private static bool TryGetPositiveDimension(bool hasValue, double value, out double mappedValue)
    {
        mappedValue = value;
        return hasValue && double.IsFinite(value) && value > 0.0;
    }

    private static bool TryGetFiniteDimension(bool hasValue, double value, out double mappedValue)
    {
        mappedValue = value;
        return hasValue && double.IsFinite(value);
    }

    private static int ToLogicalClientDimension(double value)
    {
        return Math.Max(1, (int)Math.Ceiling(value));
    }

    private static int ToLogicalPositionDimension(double value)
    {
        if (value >= int.MaxValue)
        {
            return int.MaxValue;
        }

        if (value <= int.MinValue)
        {
            return int.MinValue;
        }

        return (int)Math.Round(value, MidpointRounding.AwayFromZero);
    }
}
