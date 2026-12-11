// The iOS entry point LibreWPF.Sdk compiles into an iOS head (LibreWPF.Sdk.SingleProject.targets; turn off with
// LibreWpfGenerateEntryPoint=false and write your own): per UIWindowScene one CAMetalLayer, one Dawn device and one
// LibreWpfSurfaceHost. The first scene creates the project's Application (LibreWpfEntry.CreateApplication, generated from
// LibreWpfApplication) and calls Run, which raises Startup and shows the main window; a CADisplayLink then pumps the
// dispatcher and renders. On an iPad whose app supports multiple scenes, a window marked PlatformWindows.OpensNewScene opens
// in a scene of its own (LibreWpfScenes).
#nullable enable
using System;
using System.Collections.Generic;
using CoreAnimation;
using CoreGraphics;
using Foundation;
using ObjCRuntime;
using ProGPU.Backend;
using ProGPU.Backend.Dawn;
using Silk.NET.WebGPU;
using UIKit;

namespace LibreWPF.Hosting;

internal static class LibreWpfIOSProgram
{
    private static void Main(string[] args)
    {
        // ProGPU's native renderer and text engine are linked statically into the app (progpu_native_dawn.xcframework).
        // ProGPU.Backend.Native resolves both of its import names ("progpu_native_dawn" and "progpu_native") to the main
        // program itself, from its module initializer. Do not set a resolver for that assembly here: only one is allowed, and
        // a second one makes the module initializer throw on the first native call.
        UIApplication.Main(args, null, typeof(LibreWpfAppDelegate));
    }
}

[Register("LibreWpfAppDelegate")]
internal sealed class LibreWpfAppDelegate : UIApplicationDelegate
{
    public override UISceneConfiguration GetConfiguration(UIApplication application, UISceneSession session, UISceneConnectionOptions options) =>
        new("Default", session.Role) { DelegateClass = new Class(typeof(LibreWpfSceneDelegate)) };
}

// Scenes of their own for WPF windows (iPadOS). Show on a window marked PlatformWindows.OpensNewScene asks UIKit for a new scene,
// tagged with a user activity naming the window; the scene that connects with it shows that window alone (its own windows
// float over it as usual), and closing the scene closes the window. A scene the app did not ask for (App Exposé's new window,
// one restored from an earlier run) shows the window the app gives it (PlatformWindows.NewWindowRequested), or is destroyed again.
internal static class LibreWpfScenes
{
    private const string ActivityType = "org.librewpf.window";
    private const string WindowKey = "window";
    private static int s_next;
    private static readonly Dictionary<string, System.Windows.Window> s_requested = new();
    private static int s_foreground;

    // The first scene to start runs the application; every later one shows a window it was opened for.
    internal static bool ApplicationStarted;

    internal static void Install()
    {
        if (LibreWpfWindowRouter.OpenSurface != null) return;
        LibreWpfWindowRouter.OpenSurface = Open;
    }

    private static bool Open(System.Windows.Window window)
    {
        if (!UIApplication.SharedApplication.SupportsMultipleScenes) return false;
        string id = (++s_next).ToString(System.Globalization.CultureInfo.InvariantCulture);
        s_requested[id] = window;
        int handOver = HoldActivation();
        var activity = new NSUserActivity(ActivityType);
        activity.AddUserInfoEntries(NSDictionary.FromObjectAndKey(new NSString(id), new NSString(WindowKey)));
#pragma warning disable CA1422 // Replaced by activateSceneSessionForRequest in iOS 17; this one covers iOS 15/16 too.
        UIApplication.SharedApplication.RequestSceneSessionActivation(null, activity, null, error =>
            CoreFoundation.DispatchQueue.MainQueue.DispatchAsync(() =>
            {
                // Refused (no room, or not supported here): show the window where it would have gone without a scene.
                Console.Error.WriteLine("[LibreWPF] new scene refused: " + error?.LocalizedDescription);
                if (s_requested.Remove(id) && LibreWpfWindowRouter.TakePending(window))
                    LibreWpfWindowRouter.ShowInPlace(window);
                LibreWpfWindowRouter.EndHandOver(handOver);
                LibreWpfSurfaceHost.PumpDispatcher();
            }));
#pragma warning restore CA1422
        return true;
    }

    // The window a connecting scene was opened for; null for the first scene and for scenes nobody asked for.
    internal static System.Windows.Window? Claim(UISceneConnectionOptions options)
    {
        foreach (NSUserActivity activity in options.UserActivities?.ToArray() ?? Array.Empty<NSUserActivity>())
        {
            if (activity.ActivityType != ActivityType || activity.UserInfo?[WindowKey] is not NSString id) continue;
            if (s_requested.Remove(id.ToString(), out System.Windows.Window? window) && LibreWpfWindowRouter.TakePending(window))
                return window;
        }
        return null;
    }

    internal static void Destroy(UISceneSession session)
    {
        UIApplication.SharedApplication.RequestSceneSessionDestruction(session, null, null);
    }

    // The app's scenes, the one active most recently last.
    private static readonly List<LibreWpfViewController> s_recent = new();

    internal static void BecameActive(LibreWpfViewController controller)
    {
        s_recent.Remove(controller);
        s_recent.Add(controller);
    }

    internal static void Forget(LibreWpfViewController controller) => s_recent.Remove(controller);

    // Higher for a scene that was active later.
    internal static int GetOrder(LibreWpfViewController controller) => s_recent.IndexOf(controller);

    // A scene in front is going away: bring the app's previous scene forward, as closing a window shows the one below it
    // (destroying the scene alone would leave the home screen).
    internal static void ReturnFrom(LibreWpfViewController closing)
    {
        for (int i = s_recent.Count - 1; i >= 0; i--)
        {
            if (ReferenceEquals(s_recent[i], closing)) continue;
            HoldActivation();
#pragma warning disable CA1422
            UIApplication.SharedApplication.RequestSceneSessionActivation(s_recent[i].Session, null, null, null);
#pragma warning restore CA1422
            return;
        }
    }

    // Switching scenes at the app's request leaves no scene active for about a second: WPF keeps its activation meanwhile
    // (no Application.Deactivated/Activated pair in between). The hold ends when a scene becomes active, the request
    // fails, the app goes to the background, or after a few seconds.
    private static int HoldActivation()
    {
        int token = LibreWpfWindowRouter.BeginHandOver();
        CoreFoundation.DispatchQueue.MainQueue.DispatchAfter(
            new CoreFoundation.DispatchTime(CoreFoundation.DispatchTime.Now, TimeSpan.FromSeconds(3)),
            () =>
            {
                LibreWpfWindowRouter.EndHandOver(token);
                LibreWpfSurfaceHost.PumpDispatcher();
            });
        return token;
    }

    // The app is in the background once none of its scenes is in the foreground.
    internal static void SetForeground(bool foreground)
    {
        if (foreground)
        {
            if (s_foreground++ == 0) AppLifecycle.RaiseLeavingBackground();
        }
        else if (s_foreground > 0 && --s_foreground == 0)
        {
            LibreWpfWindowRouter.EndHandOver();
            AppLifecycle.RaiseEnteredBackground();
        }
    }
}

[Register("LibreWpfSceneDelegate")]
internal sealed class LibreWpfSceneDelegate : UIResponder, IUIWindowSceneDelegate
{
    [Export("window")]
    public UIWindow? Window { get; set; }

    [Export("scene:willConnectToSession:options:")]
    public void WillConnect(UIScene scene, UISceneSession session, UISceneConnectionOptions options)
    {
        if (scene is not UIWindowScene windowScene) return;
        AppLifecycle.PlatformOpenRead ??= OpenSecurityScoped;
        AppLifecycle.BeginPlatformBackgroundWork ??= BeginBackgroundTask;
        AppLifecycle.PostToMainThread ??= static action => CoreFoundation.DispatchQueue.MainQueue.DispatchAsync(action);
        // Cold start from a link or a document: the app reads it in OnStartup (AppLifecycle.LaunchUri).
        foreach (UIOpenUrlContext context in options.UrlContexts ?? new NSSet<UIOpenUrlContext>())
            if (AppLifecycle.TryParseUri(context.Url.AbsoluteString, out Uri uri)) AppLifecycle.SetLaunchUri(uri);
        // A universal link (an https link to a domain the app's associated-domains entitlement names) arrives as a web
        // browsing activity instead.
        foreach (NSUserActivity activity in options.UserActivities?.ToArray() ?? Array.Empty<NSUserActivity>())
            if (TryGetUniversalLink(activity, out Uri link)) AppLifecycle.SetLaunchUri(link);
        LibreWpfScenes.Install();
        _controller = new LibreWpfViewController(session, LibreWpfScenes.Claim(options));
        Window = new UIWindow(windowScene) { RootViewController = _controller };
        Window.MakeKeyAndVisible();
    }

    private LibreWpfViewController? _controller;
    private bool _foreground;

    // A document opened in place (LSSupportsOpeningDocumentsInPlace) lives in another app's container and is readable only
    // while security-scoped access is held: copy it then. Other file URLs (an Inbox copy) open as plain files.
    // AppLifecycle deferrals: background time from UIKit, ended when the work completes or when UIKit's expiration handler
    // has let the work see its cancellation.
    private static (Func<DateTimeOffset?> Deadline, Action End) BeginBackgroundTask(Action expiring)
    {
        UIApplication application = UIApplication.SharedApplication;
        nint task = application.BeginBackgroundTask("LibreWPF.EnteredBackground", expiring);
        if (task == UIApplication.BackgroundTaskInvalid) return (static () => null, static () => { });
        int ended = 0;
        return (() =>
        {
            // DBL_MAX until the app is fully in the background (still so in sceneDidEnterBackground): no deadline yet.
            double remaining = application.BackgroundTimeRemaining;
            return remaining < TimeSpan.FromDays(1).TotalSeconds ? DateTimeOffset.UtcNow.AddSeconds(remaining) : null;
        }, () =>
        {
            if (System.Threading.Interlocked.Exchange(ref ended, 1) == 0) application.EndBackgroundTask(task);
        });
    }

    private static System.IO.Stream? OpenSecurityScoped(Uri uri)
    {
        if (!uri.IsFile) return null;
        using var url = new NSUrl(uri.AbsoluteUri);
        if (!url.StartAccessingSecurityScopedResource()) return null;
        try
        {
            var copy = new System.IO.MemoryStream();
            using (System.IO.FileStream file = System.IO.File.OpenRead(uri.LocalPath))
                file.CopyTo(copy);
            copy.Position = 0;
            return copy;
        }
        finally
        {
            url.StopAccessingSecurityScopedResource();
        }
    }

    // The system is releasing the scene (the app is quitting or the user swiped it away): WPF sees its windows close
    // (Closing, Closed); for the application's own scene the application ends too.
    [Export("sceneDidDisconnect:")]
    public void DidDisconnect(UIScene scene)
    {
        if (_foreground)
        {
            _foreground = false;
            LibreWpfScenes.SetForeground(false);
        }
        _controller?.CloseWpf();
    }

    // iOS rejects GPU work from a backgrounded app: stop the frame clock while the scene is in the background.
    [Export("sceneDidEnterBackground:")]
    public void DidEnterBackground(UIScene scene)
    {
        _controller?.SetFramesPaused(true);
        if (!_foreground) return;
        _foreground = false;
        LibreWpfScenes.SetForeground(false);
    }

    [Export("sceneWillEnterForeground:")]
    public void WillEnterForeground(UIScene scene)
    {
        if (!_foreground)
        {
            _foreground = true;
            LibreWpfScenes.SetForeground(true);
        }
        _controller?.SetFramesPaused(false);
    }

    // A link opened the running app.
    [Export("scene:openURLContexts:")]
    public void OpenUrlContexts(UIScene scene, NSSet<UIOpenUrlContext> urlContexts)
    {
        foreach (UIOpenUrlContext context in urlContexts)
            if (AppLifecycle.TryParseUri(context.Url.AbsoluteString, out Uri uri)) AppLifecycle.RaiseUriActivated(uri);
    }

    // A universal link opened the running app.
    [Export("scene:continueUserActivity:")]
    public void ContinueUserActivity(UIScene scene, NSUserActivity userActivity)
    {
        if (TryGetUniversalLink(userActivity, out Uri uri)) AppLifecycle.RaiseUriActivated(uri);
    }

    internal static bool TryGetUniversalLink(NSUserActivity activity, out Uri uri)
    {
        uri = null!;
        return activity.ActivityType == NSUserActivityType.BrowsingWeb &&
            AppLifecycle.TryParseUri(activity.WebPageUrl?.AbsoluteString, out uri);
    }

    // Active: the window on top is the active WPF window. Resigning (app switcher, control centre, a call, a system alert)
    // deactivates it; the scene may stay visible.
    [Export("sceneDidBecomeActive:")]
    public void DidBecomeActive(UIScene scene)
    {
        if (_controller == null) return;
        LibreWpfScenes.BecameActive(_controller);
        _controller.SetActive(true);
    }

    [Export("sceneWillResignActive:")]
    public void WillResignActive(UIScene scene) => _controller?.SetActive(false);
}

/// <summary>One CAMetalLayer, one Dawn device, one WPF PresentationSource; a CADisplayLink drives dispatcher, layout and frames.</summary>
internal sealed unsafe class LibreWpfViewController : UIViewController
{
    private readonly UISceneSession _session;
    // The window this scene was opened for (PlatformWindows.OpensNewScene); null for the application's scene.
    private System.Windows.Window? _sceneWindow;
    private bool _rejected, _ownsApplication, _windowGiven;
    private NSObject? _keyObserver;

    internal UISceneSession Session => _session;

    public LibreWpfViewController(UISceneSession session, System.Windows.Window? sceneWindow)
    {
        _session = session;
        _sceneWindow = sceneWindow;
    }

    private LibreWpfMetalView? _view;
    private DawnGpuContext? _dawn;
    private LibreWpfSurfaceHost? _host;
    private CADisplayLink? _displayLink;
    private NSObject[]? _keyboardObservers;

    public override void LoadView() => View = _view = new LibreWpfMetalView(this);

    // The page runs under the status bar: dark text over a light page, light over a dark one (the host decides from the background).
    public override UIStatusBarStyle PreferredStatusBarStyle() =>
        _host?.PrefersDarkSystemBarIcons == false ? UIStatusBarStyle.LightContent : UIStatusBarStyle.DarkContent;

    public override void DidReceiveMemoryWarning()
    {
        base.DidReceiveMemoryWarning();
        if (_host == null) return;
        _host.TrimCaches();
        AppLifecycle.RaiseMemoryPressure();
    }

    public override void ViewDidAppear(bool animated)
    {
        base.ViewDidAppear(animated);
        if (_host != null || _rejected) return;
        // A scene the app did not ask for: App Exposé's new window, or one restored from an earlier run. The app may give it a
        // window (PlatformWindows.NewWindowRequested); otherwise it goes again.
        if (_sceneWindow == null && LibreWpfScenes.ApplicationStarted)
        {
            _sceneWindow = PlatformWindows.RequestNewWindow();
            if (_sceneWindow == null)
            {
                _rejected = true;
                LibreWpfScenes.Destroy(_session);
                return;
            }
            _windowGiven = true;
        }
        try
        {
            Start();
        }
        catch (Exception e)
        {
            Console.Error.WriteLine("[LibreWPF] start failed: " + e);
            throw;
        }
    }

    private void Start()
    {
        var (pw, ph, scale) = _view!.DrawableMetrics();
        using var source = DawnNativeWindowSource.CreateMetalLayer(_view.MetalLayerHandle);
        _dawn = DawnGpuContext.CreateNativePresentation(source);
        _dawn.AttachNativePresentation(source, pw, ph);
        WgpuContext context = _dawn.Context;

        System.Windows.Media.ProGPU.ProGpuWpfNativeMediaServices.Initialize();
        _host = new LibreWpfSurfaceHost(context, context.SwapChainFormat) { NativeView = () => (nint)_view.Handle };
        LibreWpfFileDialogs.EnsureRegistered();
        _ownsApplication = _sceneWindow == null;
        if (_ownsApplication)
        {
            LibreWpfScenes.ApplicationStarted = true;
            UsePasteboard();
            LibreWpfSurfaceHost.UsePlatformLauncher(OpenExternally);
        }
        else
        {
            // Its window closed (by the app, or as its owner went): the scene goes too.
            _host.Emptied += (_, _) =>
            {
                // Closing the scene's windows (CloseWpf) empties it too: the scene is already going.
                if (_closed) return;
                if (_view?.Window?.WindowScene?.ActivationState == UISceneActivationState.ForegroundActive)
                    LibreWpfScenes.ReturnFrom(this);
                LibreWpfScenes.Destroy(_session);
                // UIKit does not report the disconnect of a scene the app destroyed itself: release it now, after this WPF
                // close has returned (sceneDidDisconnect, should it come, finds nothing left).
                CoreFoundation.DispatchQueue.MainQueue.DispatchAsync(CloseWpf);
            };
        }
        // The scene the user works in decides which window is active (two scenes can be in the foreground side by side): the
        // one whose window became key (iOS 15 and later keep a key window per scene, so this is a scene coming forward) or,
        // in OnTouch, the one touched last.
        _keyObserver = UIWindow.Notifications.ObserveDidBecomeKey((_, e) =>
        {
            if (_host != null && ReferenceEquals(e.Notification.Object, _view?.Window)) LibreWpfWindowRouter.SetKeyHost(_host);
        });
        // Before Run, so an app that starts with ThemeMode.System gets the right colours on its first frame.
        UpdateTheme();
        _host.Resize(pw, ph, scale);
        UpdateSafeArea();
        // The soft keyboard's frame, as UIKit reports it (shown, moved, resized, hidden).
        _keyboardObservers = new[]
        {
            // Every scene hears about the keyboard; it covers only the one whose view it types into (its first responder).
            UIKeyboard.Notifications.ObserveWillChangeFrame((_, e) =>
            {
                if (_view?.IsFirstResponder == true) UpdateInputPane(e.FrameEnd);
            }),
            UIKeyboard.Notifications.ObserveWillHide((_, _) => _host?.SetInputPane(0)),
        };
        // Not from here, inside of UIKit's transition: it would not show a dialog that OnStartup opens. By the run loop, not by the
        // main queue, which runs nothing else before its block ends.
        if (_ownsApplication)
        {
            BeginInvokeOnMainThread(Run);
            return;
        }
        // A window the app gave a scene it did not ask for has not been shown by WPF yet.
        if (_windowGiven) LibreWpfWindowRouter.ShowOn(_host, _sceneWindow!);
        else _host.ShowWindow(_sceneWindow!);
        StartFrames();
        FinishStart();
    }

    // The platform owns the loop: Run raises Startup, shows the main window and returns; the display link keeps it going.
    private void Run()
    {
        if (_closed) return;
        StartFrames();
        try
        {
            LibreWpfEntry.CreateApplication().Run();
        }
        catch (Exception e)
        {
            Console.Error.WriteLine("[LibreWPF] start failed: " + e);
            throw;
        }
        FinishStart();
    }

    private void StartFrames()
    {
        _displayLink = CADisplayLink.Create(RenderFrame);
        _displayLink.AddToRunLoop(NSRunLoop.Main, NSRunLoopMode.Common);
    }

    private bool _started;

    // After Run, or in the first frame of a dialog that OnStartup opens.
    private void FinishStart()
    {
        if (_started || _host == null) return;
        _started = true;
        if (_view!.Window?.IsKeyWindow == true) LibreWpfWindowRouter.SetKeyHost(_host);
        // The scene usually became active before the view appeared and the host existed.
        _host.SetActive(_view.Window?.WindowScene?.ActivationState == UISceneActivationState.ForegroundActive);
        SetNeedsStatusBarAppearanceUpdate();
    }

    private void RenderFrame()
    {
        if (_host == null || _dawn == null) return;
        FinishStart();
        WgpuContext context = _dawn.Context;
        var (pw, ph, scale) = _view!.DrawableMetrics();
        _host.Resize(pw, ph, scale);
        LibreWpfSurfaceHost.PumpDispatcher();
        // A TextBox or PasswordBox gained or lost keyboard focus: show, reconfigure or hide the keyboard.
        if (_host.UpdateTextInput()) _view.SetTextInput(_host.TextInput);
        else _view.SyncTextDocument();
        // A long press, a handle drag or Select All opened, moved or closed the edit menu.
        if (_host.UpdateTextSelection()) _view.SetEditMenu(_host.EditMenu, ToPoints(_host.EditMenu?.Target));
        CheckPasteboard();
        // Every vsync pumps the dispatcher (timers, bindings, input); the GPU frame runs only when WPF changed something.
        if (!_host.NeedsRender) return;
        if (!context.TryReconfigureIfNeeded(pw, ph)) return;

        var surfaceTexture = new SurfaceTexture();
        context.Api.SurfaceGetCurrentTexture(context.Surface, &surfaceTexture);
        if (surfaceTexture.Status != SurfaceGetCurrentTextureStatus.Success)
        {
            if (surfaceTexture.Texture != null) context.Api.TextureRelease(surfaceTexture.Texture);
            _host.InvalidateRender();
            if (surfaceTexture.Status is SurfaceGetCurrentTextureStatus.Outdated or SurfaceGetCurrentTextureStatus.Lost)
                context.TryConfigureSwapChain(pw, ph, refreshCapabilities: true);
            return;
        }
        var viewDescriptor = new TextureViewDescriptor
        {
            Format = context.SwapChainFormat,
            Dimension = TextureViewDimension.Dimension2D,
            MipLevelCount = 1,
            ArrayLayerCount = 1,
            Aspect = TextureAspect.All
        };
        TextureView* view = context.Api.TextureCreateView(surfaceTexture.Texture, &viewDescriptor);
        try
        {
            _host.Render(view);
            context.Api.SurfacePresent(context.Surface);
        }
        finally
        {
            if (view != null) context.Api.TextureViewRelease(view);
            context.Api.TextureRelease(surfaceTexture.Texture);
        }
    }

    // Paused, the display link neither pumps the dispatcher nor renders; on resume the next frame redraws everything,
    // since the drawable may have been discarded in the background.
    internal void SetActive(bool active) => _host?.SetActive(active);

    internal void SetFramesPaused(bool paused)
    {
        if (_displayLink == null) return;
        _displayLink.Paused = paused;
        if (paused) return;
        if (_themeStale) UpdateTheme(returning: true);
        _host?.InvalidateRender();
    }

    private bool _themeStale;

#pragma warning disable CA1422 // TraitCollectionDidChange is deprecated in iOS 17 but still raised, and covers iOS 15/16.
    public override void TraitCollectionDidChange(UITraitCollection? previousTraitCollection)
    {
        base.TraitCollectionDidChange(previousTraitCollection);
        if (previousTraitCollection?.UserInterfaceStyle != TraitCollection.UserInterfaceStyle
            || previousTraitCollection?.PreferredContentSizeCategory != TraitCollection.PreferredContentSizeCategory
            || previousTraitCollection?.AccessibilityContrast != TraitCollection.AccessibilityContrast)
            UpdateTheme();
    }
#pragma warning restore CA1422

    // Light or dark, the text size and the contrast: WPF's system theme and PlatformTheme follow the traits; the status bar follows the new page background.
    private void UpdateTheme(bool returning = false)
    {
        if (_host == null) return;
        // A scene in the background has its traits flipped while iOS takes its app-switcher snapshots (light and dark):
        // that is not the system's appearance. It reads them again when it comes back (SetFramesPaused).
        if (!returning && _view?.Window?.WindowScene?.ActivationState == UISceneActivationState.Background)
        {
            _themeStale = true;
            return;
        }
        _themeStale = false;
        UIUserInterfaceStyle style = TraitCollection.UserInterfaceStyle;
        PlatformTheme.Set(style == UIUserInterfaceStyle.Dark, known: style != UIUserInterfaceStyle.Unspecified);
        // Dynamic Type: how much the body text style (17 pt at the default size) is scaled.
        PlatformTheme.SetFontScale(UIFontMetrics.DefaultMetrics.GetScaledValue(17, TraitCollection) / 17);
        // Settings > Accessibility > Display & Text Size > Increase Contrast.
        PlatformTheme.SetHighContrast(TraitCollection.AccessibilityContrast == UIAccessibilityContrast.High);
        LibreWpfSurfaceHost.PumpDispatcher();
        // Every brush may have changed: redraw the whole frame.
        _host.InvalidateRender();
        SetNeedsStatusBarAppearanceUpdate();
    }

    // Rotation, a status bar that grows (a call) or hides: UIKit re-lays out the view with new insets.
    internal void UpdateSafeArea()
    {
        if (_host == null || _view == null) return;
        var insets = _view.SafeAreaInsets;
        _host.SetSafeArea(insets.Left, insets.Top, insets.Right, insets.Bottom);
    }

    // The keyboard frame is in screen coordinates: the occluded height is the part below its top edge within our view.
    private void UpdateInputPane(CGRect keyboardScreenFrame)
    {
        if (_host == null || _view?.Window is not { } window) return;
        CGRect inWindow = window.ConvertRectFromCoordinateSpace(keyboardScreenFrame, window.WindowScene.Screen.CoordinateSpace);
        CGRect inView = _view.ConvertRectFromView(inWindow, null);
        CGRect overlap = CGRect.Intersect(_view.Bounds, inView);
        _host.SetInputPane(overlap.IsEmpty ? 0 : _view.Bounds.Bottom - overlap.Top);
    }

    private bool _closed;

    internal void CloseWpf()
    {
        if (_closed) return;
        _closed = true;
        if (_keyboardObservers != null)
            foreach (NSObject observer in _keyboardObservers) observer.Dispose();
        _keyboardObservers = null;
        LibreWpfScenes.Forget(this);
        _keyObserver?.Dispose();
        _keyObserver = null;
        _displayLink?.Invalidate();
        _displayLink = null;
        try
        {
            if (_ownsApplication) _host?.CloseAll();
            else
            {
                _host?.CloseWindows();
                LibreWpfSurfaceHost.PumpDispatcher();
                _host?.Dispose();
                _host = null;
                _dawn?.Dispose();
                _dawn = null;
            }
        }
        catch (Exception e) { Console.Error.WriteLine("[LibreWPF] close failed: " + e); }
    }

    internal void InsertText(string text) => _host?.InsertText(text);

    internal void ExecuteEdit(EditAction action)
    {
        _host?.ExecuteEdit(action);
        LibreWpfSurfaceHost.PumpDispatcher();
    }

    internal void DismissEditMenu(EditMenuRequest menu) => _host?.DismissEditMenu(menu);

    // The system pasteboard behind WPF's Clipboard. Its change count tells when another app copied (the app reads it every
    // frame; reading the count, unlike the contents, shows no paste prompt). Reading the text happens only when WPF pastes.
    private nint _pasteboardChangeCount;

    private void UsePasteboard()
    {
        _pasteboardChangeCount = UIPasteboard.General.ChangeCount;
        LibreWpfSurfaceHost.UsePlatformClipboard(
            static () => UIPasteboard.General.HasStrings ? UIPasteboard.General.String : null,
            text =>
            {
                if (text == null) UIPasteboard.General.Items = Array.Empty<NSDictionary>();
                else UIPasteboard.General.String = text;
                // The app's own copy is not a change from outside: WPF keeps its richer copy of it.
                _pasteboardChangeCount = UIPasteboard.General.ChangeCount;
            });
    }

    private static bool OpenExternally(Uri uri)
    {
        if (!uri.IsAbsoluteUri || uri.IsFile) return false;
        using var url = new NSUrl(uri.AbsoluteUri);
        // iOS tells later whether an app has taken it.
        UIApplication.SharedApplication.OpenUrl(url, new UIApplicationOpenUrlOptions(), opened =>
        {
            if (!opened) Console.Error.WriteLine($"[LibreWPF] no app opens {uri.Scheme}: links");
        });
        return true;
    }

    private void CheckPasteboard()
    {
        if (!_ownsApplication) return;
        nint count = UIPasteboard.General.ChangeCount;
        if (count == _pasteboardChangeCount) return;
        _pasteboardChangeCount = count;
        LibreWpfSurfaceHost.PlatformClipboardChanged();
    }

    private CGRect ToPoints(System.Windows.Rect? pixels)
    {
        if (pixels is not { IsEmpty: false } r || _view == null) return CGRect.Empty;
        double scale = _view.ContentScaleFactor;
        return new CGRect(r.X / scale, r.Y / scale, r.Width / scale, r.Height / scale);
    }

    internal void DeleteBackward() => _host?.DeleteBackward();

    internal void ReplaceBeforeCaret(int count, string text) => _host?.ReplaceBeforeCaret(count, text);

    internal void ReplaceComposition(string oldText, string newText) => _host?.ReplaceComposition(oldText, newText);

    internal TextDocumentState? TextDocument() => _host?.TextDocument();

    internal void SetComposition(int start, int length) => _host?.SetComposition(start, length);

    internal void ReplaceTextRange(int start, int length, string text) => _host?.ReplaceTextRange(start, length, text);

    internal void SelectTextRange(int start, int length) => _host?.SelectTextRange(start, length);

    // The focused element's caret in view points (the host works in pixels).
    internal CGRect CaretRect()
    {
        if (_host?.TextInputCaretRect() is not { } r || _view == null) return CGRect.Empty;
        double scale = _view.ContentScaleFactor;
        return new CGRect(r.X / scale, r.Y / scale, Math.Max(1, r.Width / scale), r.Height / scale);
    }

    // The touch that drives the mouse: the first finger down while no other is.
    private nint _primaryTouch;

    // Touches arrive in points; the WPF source is sized in pixels. Every finger is a WPF touch device; the first one is also
    // the mouse.
    internal void OnTouch(UITouch touch, UITouchPhase phase)
    {
        if (_host == null) return;
        if (phase == UITouchPhase.Began) LibreWpfWindowRouter.SetKeyHost(_host);
        CGPoint p = touch.LocationInView(_view);
        double scale = _view!.ContentScaleFactor;
        double x = p.X * scale, y = p.Y * scale;
        switch (phase)
        {
            case UITouchPhase.Began: _host.TouchDown(touch.Handle, x, y); break;
            case UITouchPhase.Moved: _host.TouchMove(touch.Handle, x, y); break;
            case UITouchPhase.Ended or UITouchPhase.Cancelled: _host.TouchUp(touch.Handle, x, y); break;
        }
        if (phase == UITouchPhase.Began && _primaryTouch == 0) _primaryTouch = touch.Handle;
        if (touch.Handle != _primaryTouch) return;
        if (phase is UITouchPhase.Ended or UITouchPhase.Cancelled) _primaryTouch = 0;
        switch (phase)
        {
            case UITouchPhase.Began: _host.PointerDown(x, y); break;
            case UITouchPhase.Moved: _host.PointerMove(x, y); break;
            case UITouchPhase.Ended: _host.PointerUp(x, y); _host.PointerLeave(); break;
            case UITouchPhase.Cancelled: _host.PointerLeave(); break;
        }
    }
}

// The view is the keyboard's responder (UITextInput): typed text, the delete key and input method composition (marked text)
// go to the focused WPF element.
internal sealed class LibreWpfMetalView : UIView, IUITextInput
{
    private TextInputOptions? _textInput;
    // UITextInput's document is the focused TextBox's text and selection (TextDocument), so the keyboard sees the words
    // around the caret: autocorrection and suggestions replace them, and composition (pinyin, kana, ...) marks a range
    // in it. A password or a rich text box has no such document: UITextInput then sees only the text being composed
    // (_virtual), with the WPF caret at its end, and autocorrection stays off.
    private string _virtual = "";
    private int _markStart, _markLength;
    private NSRange _markSelection;
    // The document as UIKit last saw it: a change made elsewhere (a tap moving the caret, a button clearing the box) is
    // reported to the input delegate, so the keyboard re-reads the text around the caret.
    private TextDocumentState? _known;
    // True while SyncTextDocument announces a change WPF already made (see there).
    private bool _announcing;

    internal void SetTextInput(TextInputOptions? options)
    {
        _textInput = options;
        _virtual = "";
        _markLength = 0;
        _known = _owner.TextDocument();
        if (options == null)
        {
            ResignFirstResponder();
            return;
        }
        // The traits are read when the keyboard attaches: reload them when the responder is already up.
        if (IsFirstResponder) ReloadInputViews();
        else BecomeFirstResponder();
    }

    // The view is the responder of the edit menu too, also for a read-only box: then it shows no keyboard.
    public override bool CanBecomeFirstResponder => _textInput != null || _editMenu != null;

    private static readonly UIView s_noKeyboard = new(CGRect.Empty);

    public override UIView? InputView => _textInput == null ? s_noKeyboard : null;

    // ---- Edit menu: UIKit shows the standard Cut, Copy, Paste and Select All this responder accepts (iOS 16
    // UIEditMenuInteraction, iOS 15 UIMenuController); the chosen one runs as the WPF command.
    private EditMenuRequest? _editMenu;
    private CGRect _editMenuTarget;
    private UIEditMenuInteraction? _editMenuInteraction;
    // Presenting a new menu dismisses the one shown: that dismissal is not the user's.
    private bool _presenting;

    internal void SetEditMenu(EditMenuRequest? menu, CGRect target)
    {
        _editMenu = menu;
        _editMenuTarget = target;
        if (menu == null)
        {
            if (OperatingSystem.IsIOSVersionAtLeast(16)) _editMenuInteraction?.DismissMenu();
#pragma warning disable CA1422 // UIMenuController is deprecated in iOS 16 and still the menu on iOS 15.
            else UIMenuController.SharedMenuController.HideMenu();
#pragma warning restore CA1422
            return;
        }
        if (!IsFirstResponder) BecomeFirstResponder();
        _presenting = true;
        try { Present(target); }
        finally { _presenting = false; }
    }

    private void Present(CGRect target)
    {
        if (OperatingSystem.IsIOSVersionAtLeast(16))
        {
            if (_editMenuInteraction == null)
            {
                _editMenuInteraction = new UIEditMenuInteraction(new EditMenuDelegate(this));
                AddInteraction(_editMenuInteraction);
            }
            _editMenuInteraction.PresentEditMenu(
                UIEditMenuConfiguration.Create(null, new CGPoint(target.GetMidX(), target.GetMinY())));
        }
#pragma warning disable CA1422
        else UIMenuController.SharedMenuController.ShowMenu(this, target);
#pragma warning restore CA1422
    }

    public override bool CanPerform(Selector action, NSObject? withSender)
    {
        if (_editMenu is not { } menu) return base.CanPerform(action, withSender);
        return action.Name switch
        {
            "cut:" => menu.CanCut,
            "copy:" => menu.CanCopy,
            "paste:" => menu.CanPaste && UIPasteboard.General.HasStrings,
            "selectAll:" => menu.CanSelectAll,
            _ => false,
        };
    }

    public override void Cut(NSObject? sender) => _owner.ExecuteEdit(EditAction.Cut);
    public override void Copy(NSObject? sender) => _owner.ExecuteEdit(EditAction.Copy);
    public override void Paste(NSObject? sender) => _owner.ExecuteEdit(EditAction.Paste);
    public override void SelectAll(NSObject? sender) => _owner.ExecuteEdit(EditAction.SelectAll);

    private sealed class EditMenuDelegate(LibreWpfMetalView view) : UIEditMenuInteractionDelegate
    {
        public override CGRect GetTargetRect(UIEditMenuInteraction interaction, UIEditMenuConfiguration configuration) =>
            view._editMenuTarget;

        public override void WillDismissMenu(UIEditMenuInteraction interaction, UIEditMenuConfiguration configuration,
            IUIEditMenuInteractionAnimating animator)
        {
            // Dismissed by UIKit (a tap elsewhere), not because the host closed it.
            if (view._editMenu is not { } menu || view._presenting) return;
            view._owner.DismissEditMenu(menu);
        }
    }

    internal void SyncTextDocument()
    {
        // The marked text is underlined in the document (without a document it is not drawn).
        _owner.SetComposition(_markStart, _textInput == null ? 0 : _markLength);
        if (_textInput == null) return;
        TextDocumentState? document = _owner.TextDocument();
        if (document == null || document == _known) return;
        // Changed outside the keyboard: any composition is over. WPF has already changed, but the will-change calls must
        // see the state before it: selectionWillChange makes UIKit accept a pending autocorrection, which reads the
        // selection and collapses it (a long-press word select would end as a caret). Until _known moves on, the
        // selection reads as UIKit last saw it and UIKit's own selection changes are dropped.
        _markLength = 0;
        _announcing = true;
        try
        {
            InputDelegate?.SelectionWillChange(this);
            InputDelegate?.TextWillChange(this);
        }
        finally
        {
            _announcing = false;
        }
        _known = document;
        InputDelegate?.TextDidChange(this);
        InputDelegate?.SelectionDidChange(this);
    }

    private TextDocumentState Document() =>
        _owner.TextDocument() ?? new TextDocumentState(_virtual, (int)_markSelection.Location, (int)_markSelection.Length);

    private bool HasMarked => _owner.TextDocument() == null ? _virtual.Length > 0 : _markLength > 0;

    // Replaces [start, start + length) of the document with text.
    private void Replace(int start, int length, string text)
    {
        if (_owner.TextDocument() != null)
        {
            _owner.ReplaceTextRange(start, length, text);
            _known = _owner.TextDocument();
            return;
        }
        // Only the composed text is visible; the WPF caret is at its end.
        start = Math.Clamp(start, 0, _virtual.Length);
        int end = Math.Clamp(start + length, start, _virtual.Length);
        string tail = _virtual[end..];
        _owner.ReplaceBeforeCaret(_virtual.Length - start, text + tail);
        _virtual = _virtual[..start] + text + tail;
    }

    [Export("hasText")]
    public bool HasText => true;

    // Final text: replaces the composition, else the selection.
    [Export("insertText:")]
    public void InsertText(string text)
    {
        if (HasMarked)
        {
            if (_owner.TextDocument() == null) Replace(0, _virtual.Length, text);
            else Replace(_markStart, _markLength, text);
            UnmarkText();
        }
        else if (_owner.TextDocument() is { } document)
        {
            Replace(document.SelectionStart, document.SelectionLength, text);
        }
        else
        {
            _owner.InsertText(text);
        }
    }

    [Export("deleteBackward")]
    public void DeleteBackward()
    {
        if (HasMarked)
        {
            string marked = TextInRange(MarkedTextRange!);
            SetMarkedText(marked[..^1], new NSRange(marked.Length - 1, 0));
            return;
        }
        _owner.DeleteBackward();
        _known = _owner.TextDocument();
    }

    [Export("setMarkedText:selectedRange:")]
    public void SetMarkedText(string? markedText, NSRange selectedRange)
    {
        markedText ??= "";
        _markSelection = selectedRange;
        if (_owner.TextDocument() is not { } document)
        {
            _owner.ReplaceComposition(_virtual, markedText);
            _virtual = markedText;
            return;
        }
        (int start, int length) = _markLength > 0
            ? (_markStart, _markLength)
            : (document.SelectionStart, document.SelectionLength);
        Replace(start, length, markedText);
        _markStart = start;
        _markLength = markedText.Length;
    }

    [Export("unmarkText")]
    public void UnmarkText()
    {
        _virtual = "";
        _markLength = 0;
    }

    [Export("markedTextRange")]
    public UITextRange? MarkedTextRange => _owner.TextDocument() == null
        ? (_virtual.Length == 0 ? null : TextRange.Create(0, _virtual.Length))
        : (_markLength == 0 ? null : TextRange.Create(_markStart, _markStart + _markLength));

    [Export("markedTextStyle")]
    public NSDictionary? MarkedTextStyle { get; set; }

    [Export("selectedTextRange")]
    public UITextRange? SelectedTextRange
    {
        get
        {
            if (HasMarked)
            {
                int start = (_owner.TextDocument() == null ? 0 : _markStart) + (int)_markSelection.Location;
                return TextRange.Create(start, start + (int)_markSelection.Length);
            }
            return (_announcing ? _known : _owner.TextDocument()) is { } document
                ? TextRange.Create(document.SelectionStart, document.SelectionEnd)
                : TextRange.Create(0, 0);
        }
        set
        {
            if (_announcing || HasMarked || value is not TextRange range || _owner.TextDocument() == null) return;
            _owner.SelectTextRange(range.StartOffset, range.EndOffset - range.StartOffset);
            _known = _owner.TextDocument();
        }
    }

    [Export("textInRange:")]
    public string TextInRange(UITextRange range)
    {
        string text = Document().Text;
        var (start, end) = TextRange.Bounds(range, text.Length);
        return text[start..end];
    }

    [Export("replaceRange:withText:")]
    public void ReplaceText(UITextRange range, string text)
    {
        var (start, end) = TextRange.Bounds(range, Document().Text.Length);
        if (_owner.TextDocument() == null && _virtual.Length == 0) { _owner.InsertText(text); return; }
        Replace(start, end - start, text);
        if (_owner.TextDocument() != null) _markLength = 0;
    }

    private int DocumentLength => Document().Text.Length;

    [Export("beginningOfDocument")]
    public UITextPosition BeginningOfDocument => new TextPosition(0);

    [Export("endOfDocument")]
    public UITextPosition EndOfDocument => new TextPosition(DocumentLength);

    [Export("textRangeFromPosition:toPosition:")]
    public UITextRange? GetTextRange(UITextPosition fromPosition, UITextPosition toPosition) =>
        TextRange.Create(TextPosition.Of(fromPosition), TextPosition.Of(toPosition));

    [Export("positionFromPosition:offset:")]
    public UITextPosition? GetPosition(UITextPosition fromPosition, nint offset)
    {
        long p = TextPosition.Of(fromPosition) + offset;
        return p < 0 || p > DocumentLength ? null : new TextPosition((int)p);
    }

    [Export("positionFromPosition:inDirection:offset:")]
    public UITextPosition? GetPosition(UITextPosition fromPosition, UITextLayoutDirection direction, nint offset) =>
        GetPosition(fromPosition, direction is UITextLayoutDirection.Left or UITextLayoutDirection.Up ? -offset : offset);

    [Export("comparePosition:toPosition:")]
    public NSComparisonResult ComparePosition(UITextPosition first, UITextPosition second) =>
        TextPosition.Of(first).CompareTo(TextPosition.Of(second)) switch
        {
            < 0 => NSComparisonResult.Ascending,
            > 0 => NSComparisonResult.Descending,
            _ => NSComparisonResult.Same,
        };

    [Export("offsetFromPosition:toPosition:")]
    public nint GetOffsetFromPosition(UITextPosition fromPosition, UITextPosition toPosition) =>
        TextPosition.Of(toPosition) - TextPosition.Of(fromPosition);

    [Export("positionWithinRange:farthestInDirection:")]
    public UITextPosition? GetPositionWithinRange(UITextRange range, UITextLayoutDirection direction)
    {
        var (start, end) = TextRange.Bounds(range, DocumentLength);
        return new TextPosition(direction is UITextLayoutDirection.Left or UITextLayoutDirection.Up ? start : end);
    }

    [Export("characterRangeByExtendingPosition:inDirection:")]
    public UITextRange? GetCharacterRange(UITextPosition byExtendingPosition, UITextLayoutDirection direction)
    {
        int p = TextPosition.Of(byExtendingPosition);
        return direction is UITextLayoutDirection.Left or UITextLayoutDirection.Up
            ? TextRange.Create(0, p)
            : TextRange.Create(p, DocumentLength);
    }

    [Export("baseWritingDirectionForPosition:inDirection:")]
    public NSWritingDirection GetBaseWritingDirection(UITextPosition position, UITextStorageDirection direction) =>
        NSWritingDirection.LeftToRight;

    [Export("setBaseWritingDirection:forRange:")]
    public void SetBaseWritingDirectionforRange(NSWritingDirection writingDirection, UITextRange range) { }

    // The candidate bar sits next to the WPF caret.
    [Export("firstRectForRange:")]
    public CGRect GetFirstRectForRange(UITextRange range) => _owner.CaretRect();

    [Export("caretRectForPosition:")]
    public CGRect GetCaretRectForPosition(UITextPosition? position) => _owner.CaretRect();

    [Export("selectionRectsForRange:")]
    public UITextSelectionRect[] GetSelectionRects(UITextRange range) => [];

    [Export("closestPositionToPoint:")]
    public UITextPosition? GetClosestPositionToPoint(CGPoint point) => new TextPosition(CaretOffset);

    [Export("closestPositionToPoint:withinRange:")]
    public UITextPosition? GetClosestPositionToPoint(CGPoint point, UITextRange withinRange) => new TextPosition(CaretOffset);

    private int CaretOffset => _owner.TextDocument()?.SelectionEnd ?? _virtual.Length;

    [Export("characterRangeAtPoint:")]
    public UITextRange? GetCharacterRangeAtPoint(CGPoint point) => null;

    [Export("inputDelegate")]
    public IUITextInputDelegate? InputDelegate { get; set; }

    private UITextInputStringTokenizer? _tokenizer;

    [Export("tokenizer")]
    public IUITextInputTokenizer Tokenizer => _tokenizer ??= new UITextInputStringTokenizer(this);

    private sealed class TextPosition(int offset) : UITextPosition
    {
        public int Offset { get; } = offset;

        public static int Of(UITextPosition? position) => (position as TextPosition)?.Offset ?? 0;
    }

    private sealed class TextRange(TextPosition start, TextPosition end) : UITextRange
    {
        public static TextRange Create(int a, int b) => new(new TextPosition(Math.Min(a, b)), new TextPosition(Math.Max(a, b)));

        public static (int Start, int End) Bounds(UITextRange? range, int length)
        {
            if (range is not TextRange r) return (0, length);
            int s = Math.Clamp(r.StartOffset, 0, length);
            return (s, Math.Clamp(r.EndOffset, s, length));
        }

        public int StartOffset => start.Offset;
        public int EndOffset => end.Offset;
        public override UITextPosition Start => start;
        public override UITextPosition End => end;
        public override bool IsEmpty => start.Offset == end.Offset;
    }

    [Export("keyboardType")]
    public UIKeyboardType KeyboardType => _textInput?.Scope switch
    {
        TextInputScope.Number => UIKeyboardType.DecimalPad,
        TextInputScope.Phone => UIKeyboardType.PhonePad,
        TextInputScope.Email => UIKeyboardType.EmailAddress,
        TextInputScope.Url => UIKeyboardType.Url,
        _ => UIKeyboardType.Default,
    };

    [Export("secureTextEntry")]
    public bool SecureTextEntry => _textInput?.Password == true;

    [Export("autocorrectionType")]
    public UITextAutocorrectionType AutocorrectionType => SeesText ? UITextAutocorrectionType.Default : UITextAutocorrectionType.No;

    // Autocorrection and spell checking need the text around the caret: plain text in a TextBox.
    private bool SeesText => _textInput is { Password: false, Scope: TextInputScope.Text } && _owner.TextDocument() != null;

    [Export("spellCheckingType")]
    public UITextSpellCheckingType SpellCheckingType => SeesText ? UITextSpellCheckingType.Default : UITextSpellCheckingType.No;

    [Export("autocapitalizationType")]
    public UITextAutocapitalizationType AutocapitalizationType =>
        _textInput is { Password: false, Scope: TextInputScope.Text } ? UITextAutocapitalizationType.Sentences : UITextAutocapitalizationType.None;

    [Export("returnKeyType")]
    public UIReturnKeyType ReturnKeyType => _textInput?.Multiline == true ? UIReturnKeyType.Default : UIReturnKeyType.Done;

    private readonly LibreWpfViewController _owner;
    private readonly CAMetalLayer _layer = new() { FramebufferOnly = true, Opaque = true, MaximumDrawableCount = 3 };

    public LibreWpfMetalView(LibreWpfViewController owner)
    {
        _owner = owner;
        // Shown until the first WPF frame: follow the system appearance, so a dark launch does not flash white.
        BackgroundColor = UIColor.SystemBackground;
        Layer.AddSublayer(_layer);
        MultipleTouchEnabled = true;
    }

    public nint MetalLayerHandle => _layer.Handle;

    public override void SafeAreaInsetsDidChange()
    {
        base.SafeAreaInsetsDidChange();
        _owner.UpdateSafeArea();
    }

    public override void LayoutSubviews()
    {
        base.LayoutSubviews();
        // A plain UIView renders at scale 1; draw at the screen's native scale instead.
        if (Window?.Screen is { } screen) ContentScaleFactor = screen.NativeScale;
        _layer.Frame = Bounds;
        _layer.ContentsScale = ContentScaleFactor;
        _layer.DrawableSize = new CGSize(Bounds.Width * ContentScaleFactor, Bounds.Height * ContentScaleFactor);
    }

    public (uint Width, uint Height, double Scale) DrawableMetrics()
    {
        double scale = ContentScaleFactor;
        return ((uint)Math.Max(1, Math.Ceiling(Bounds.Width * scale)), (uint)Math.Max(1, Math.Ceiling(Bounds.Height * scale)), scale);
    }

    public override void TouchesBegan(NSSet touches, UIEvent? evt) => Dispatch(touches, UITouchPhase.Began);
    public override void TouchesMoved(NSSet touches, UIEvent? evt) => Dispatch(touches, UITouchPhase.Moved);
    public override void TouchesEnded(NSSet touches, UIEvent? evt) => Dispatch(touches, UITouchPhase.Ended);
    public override void TouchesCancelled(NSSet touches, UIEvent? evt) => Dispatch(touches, UITouchPhase.Cancelled);

    private void Dispatch(NSSet touches, UITouchPhase phase)
    {
        foreach (UITouch touch in touches.ToArray<UITouch>()) _owner.OnTouch(touch, phase);
    }
}
