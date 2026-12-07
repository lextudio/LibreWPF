// The iOS entry point LibreWPF.Sdk compiles into an iOS head (LibreWPF.Sdk.SingleProject.targets; turn off with
// LibreWpfGenerateEntryPoint=false and write your own): one UIWindowScene, one CAMetalLayer, one Dawn device and one
// LibreWpfSurfaceHost. It creates the project's Application (LibreWpfEntry.CreateApplication, generated from LibreWpfApplication)
// and calls Run, which raises Startup and shows the main window; a CADisplayLink then pumps the dispatcher and renders.
#nullable enable
using System;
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
        // ProGPU.Backend.Native maps only "progpu_native_dawn" to the main program on iOS; its text and geometry entry points
        // import "progpu_native", which must resolve there too.
        System.Runtime.InteropServices.NativeLibrary.SetDllImportResolver(
            typeof(ProGPU.Backend.Native.NativeDawnAdapter).Assembly,
            static (name, _, _) => name is "progpu_native" or "progpu_native_dawn"
                ? System.Runtime.InteropServices.NativeLibrary.GetMainProgramHandle()
                : 0);
        UIApplication.Main(args, null, typeof(LibreWpfAppDelegate));
    }
}

[Register("LibreWpfAppDelegate")]
internal sealed class LibreWpfAppDelegate : UIApplicationDelegate
{
    public override UISceneConfiguration GetConfiguration(UIApplication application, UISceneSession session, UISceneConnectionOptions options) =>
        new("Default", session.Role) { DelegateClass = new Class(typeof(LibreWpfSceneDelegate)) };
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
        // Cold start from a link: the app reads it in OnStartup (AppLifecycle.LaunchUri).
        foreach (UIOpenUrlContext context in options.UrlContexts ?? new NSSet<UIOpenUrlContext>())
            if (AppLifecycle.TryParseUri(context.Url.AbsoluteString, out Uri uri)) AppLifecycle.SetLaunchUri(uri);
        Window = new UIWindow(windowScene) { RootViewController = _controller = new LibreWpfViewController() };
        Window.MakeKeyAndVisible();
    }

    private LibreWpfViewController? _controller;

    // The system is releasing the scene (the app is quitting or the user swiped it away): WPF sees its windows close
    // (Closing, Closed) and the application end.
    [Export("sceneDidDisconnect:")]
    public void DidDisconnect(UIScene scene) => _controller?.CloseWpf();

    // iOS rejects GPU work from a backgrounded app: stop the frame clock while the scene is in the background.
    [Export("sceneDidEnterBackground:")]
    public void DidEnterBackground(UIScene scene)
    {
        _controller?.SetFramesPaused(true);
        AppLifecycle.RaiseEnteredBackground();
    }

    [Export("sceneWillEnterForeground:")]
    public void WillEnterForeground(UIScene scene)
    {
        AppLifecycle.RaiseLeavingBackground();
        _controller?.SetFramesPaused(false);
    }

    // A link opened the running app.
    [Export("scene:openURLContexts:")]
    public void OpenUrlContexts(UIScene scene, NSSet<UIOpenUrlContext> urlContexts)
    {
        foreach (UIOpenUrlContext context in urlContexts)
            if (AppLifecycle.TryParseUri(context.Url.AbsoluteString, out Uri uri)) AppLifecycle.RaiseUriActivated(uri);
    }

    // Active: the window on top is the active WPF window. Resigning (app switcher, control centre, a call, a system alert)
    // deactivates it; the scene may stay visible.
    [Export("sceneDidBecomeActive:")]
    public void DidBecomeActive(UIScene scene) => _controller?.SetActive(true);

    [Export("sceneWillResignActive:")]
    public void WillResignActive(UIScene scene) => _controller?.SetActive(false);
}

/// <summary>One CAMetalLayer, one Dawn device, one WPF PresentationSource; a CADisplayLink drives dispatcher, layout and frames.</summary>
internal sealed unsafe class LibreWpfViewController : UIViewController
{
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
        if (_host != null) AppLifecycle.RaiseMemoryPressure();
    }

    public override void ViewDidAppear(bool animated)
    {
        base.ViewDidAppear(animated);
        if (_host != null) return;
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
        _host = new LibreWpfSurfaceHost(context, context.SwapChainFormat);
        // Before Run, so an app that starts with ThemeMode.System gets the right colours on its first frame.
        UpdateTheme();
        _host.Resize(pw, ph, scale);
        UpdateSafeArea();
        // The soft keyboard's frame, as UIKit reports it (shown, moved, resized, hidden).
        _keyboardObservers = new[]
        {
            UIKeyboard.Notifications.ObserveWillChangeFrame((_, e) => UpdateInputPane(e.FrameEnd)),
            UIKeyboard.Notifications.ObserveWillHide((_, _) => _host?.SetInputPane(0)),
        };
        // The platform owns the loop: Run raises Startup, shows the main window and returns; the display link keeps it going.
        LibreWpfEntry.CreateApplication().Run();
        // The scene usually became active before the view appeared and the host existed.
        _host.SetActive(UIApplication.SharedApplication.ApplicationState == UIApplicationState.Active);
        SetNeedsStatusBarAppearanceUpdate();

        _displayLink = CADisplayLink.Create(RenderFrame);
        _displayLink.AddToRunLoop(NSRunLoop.Main, NSRunLoopMode.Common);
    }

    private void RenderFrame()
    {
        if (_host == null || _dawn == null) return;
        WgpuContext context = _dawn.Context;
        var (pw, ph, scale) = _view!.DrawableMetrics();
        _host.Resize(pw, ph, scale);
        LibreWpfSurfaceHost.PumpDispatcher();
        // A TextBox or PasswordBox gained or lost keyboard focus: show, reconfigure or hide the keyboard.
        if (_host.UpdateTextInput()) _view.SetTextInput(_host.TextInput);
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
        if (!paused) _host?.InvalidateRender();
    }

#pragma warning disable CA1422 // TraitCollectionDidChange is deprecated in iOS 17 but still raised, and covers iOS 15/16.
    public override void TraitCollectionDidChange(UITraitCollection? previousTraitCollection)
    {
        base.TraitCollectionDidChange(previousTraitCollection);
        if (previousTraitCollection?.UserInterfaceStyle != TraitCollection.UserInterfaceStyle
            || previousTraitCollection?.PreferredContentSizeCategory != TraitCollection.PreferredContentSizeCategory)
            UpdateTheme();
    }
#pragma warning restore CA1422

    // Light or dark and the text size: WPF's system theme and PlatformTheme follow the traits; the status bar follows the new page background.
    private void UpdateTheme()
    {
        if (_host == null) return;
        UIUserInterfaceStyle style = TraitCollection.UserInterfaceStyle;
        PlatformTheme.Set(style == UIUserInterfaceStyle.Dark, known: style != UIUserInterfaceStyle.Unspecified);
        // Dynamic Type: how much the body text style (17 pt at the default size) is scaled.
        PlatformTheme.SetFontScale(UIFontMetrics.DefaultMetrics.GetScaledValue(17, TraitCollection) / 17);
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

    internal void CloseWpf()
    {
        if (_keyboardObservers != null)
            foreach (NSObject observer in _keyboardObservers) observer.Dispose();
        _keyboardObservers = null;
        _displayLink?.Invalidate();
        _displayLink = null;
        try { _host?.CloseAll(); }
        catch (Exception e) { Console.Error.WriteLine("[LibreWPF] close failed: " + e); }
    }

    internal void InsertText(string text) => _host?.InsertText(text);

    internal void DeleteBackward() => _host?.DeleteBackward();

    internal void ReplaceBeforeCaret(int count, string text) => _host?.ReplaceBeforeCaret(count, text);

    internal void ReplaceComposition(string oldText, string newText) => _host?.ReplaceComposition(oldText, newText);

    // The focused element's caret in view points (the host works in pixels).
    internal CGRect CaretRect()
    {
        if (_host?.TextInputCaretRect() is not { } r || _view == null) return CGRect.Empty;
        double scale = _view.ContentScaleFactor;
        return new CGRect(r.X / scale, r.Y / scale, Math.Max(1, r.Width / scale), r.Height / scale);
    }

    // Touches arrive in points; the WPF source is sized in pixels.
    internal void OnTouch(UITouch touch, UITouchPhase phase)
    {
        if (_host == null) return;
        CGPoint p = touch.LocationInView(_view);
        double scale = _view!.ContentScaleFactor;
        double x = p.X * scale, y = p.Y * scale;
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
    // UITextInput sees a document that holds only the text being composed (marked), with the WPF caret at its end: the
    // keyboard replaces it while composing (pinyin, kana, ...) and commits it, and the host retypes the difference.
    // Text the user typed earlier is not visible to the keyboard, so autocorrection and suggestions stay off.
    private string _marked = "";
    private NSRange _markedSelection;

    internal void SetTextInput(TextInputOptions? options)
    {
        _textInput = options;
        _marked = "";
        if (options == null)
        {
            ResignFirstResponder();
            return;
        }
        // The traits are read when the keyboard attaches: reload them when the responder is already up.
        if (IsFirstResponder) ReloadInputViews();
        else BecomeFirstResponder();
    }

    public override bool CanBecomeFirstResponder => _textInput != null;

    [Export("hasText")]
    public bool HasText => true;

    // Final text: replaces any composition.
    [Export("insertText:")]
    public void InsertText(string text)
    {
        if (_marked.Length > 0)
        {
            Replace(0, _marked.Length, text);
            _marked = "";
        }
        else
        {
            _owner.InsertText(text);
        }
    }

    [Export("deleteBackward")]
    public void DeleteBackward()
    {
        if (_marked.Length > 0)
        {
            SetMarkedText(_marked[..^1], new NSRange(_marked.Length - 1, 0));
            return;
        }
        _owner.DeleteBackward();
    }

    // Replaces [start, end) of the marked text; the WPF caret is at the end of the marked text.
    private void Replace(int start, int end, string text)
    {
        start = Math.Clamp(start, 0, _marked.Length);
        end = Math.Clamp(end, start, _marked.Length);
        string tail = _marked[end..];
        _owner.ReplaceBeforeCaret(_marked.Length - start, text + tail);
        _marked = _marked[..start] + text + tail;
    }

    [Export("setMarkedText:selectedRange:")]
    public void SetMarkedText(string? markedText, NSRange selectedRange)
    {
        markedText ??= "";
        _owner.ReplaceComposition(_marked, markedText);
        _marked = markedText;
        _markedSelection = selectedRange;
    }

    [Export("unmarkText")]
    public void UnmarkText() => _marked = "";

    [Export("markedTextRange")]
    public UITextRange? MarkedTextRange => _marked.Length == 0 ? null : TextRange.Create(0, _marked.Length);

    [Export("markedTextStyle")]
    public NSDictionary? MarkedTextStyle { get; set; }

    [Export("selectedTextRange")]
    public UITextRange? SelectedTextRange
    {
        get => _marked.Length == 0
            ? TextRange.Create(0, 0)
            : TextRange.Create((int)_markedSelection.Location, (int)(_markedSelection.Location + _markedSelection.Length));
        set { }
    }

    [Export("textInRange:")]
    public string TextInRange(UITextRange range)
    {
        var (start, end) = TextRange.Bounds(range, _marked.Length);
        return _marked[start..end];
    }

    [Export("replaceRange:withText:")]
    public void ReplaceText(UITextRange range, string text)
    {
        var (start, end) = TextRange.Bounds(range, _marked.Length);
        if (_marked.Length == 0) { _owner.InsertText(text); return; }
        Replace(start, end, text);
    }

    [Export("beginningOfDocument")]
    public UITextPosition BeginningOfDocument => new TextPosition(0);

    [Export("endOfDocument")]
    public UITextPosition EndOfDocument => new TextPosition(_marked.Length);

    [Export("textRangeFromPosition:toPosition:")]
    public UITextRange? GetTextRange(UITextPosition fromPosition, UITextPosition toPosition) =>
        TextRange.Create(TextPosition.Of(fromPosition), TextPosition.Of(toPosition));

    [Export("positionFromPosition:offset:")]
    public UITextPosition? GetPosition(UITextPosition fromPosition, nint offset)
    {
        long p = TextPosition.Of(fromPosition) + offset;
        return p < 0 || p > _marked.Length ? null : new TextPosition((int)p);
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
        var (start, end) = TextRange.Bounds(range, _marked.Length);
        return new TextPosition(direction is UITextLayoutDirection.Left or UITextLayoutDirection.Up ? start : end);
    }

    [Export("characterRangeByExtendingPosition:inDirection:")]
    public UITextRange? GetCharacterRange(UITextPosition byExtendingPosition, UITextLayoutDirection direction)
    {
        int p = TextPosition.Of(byExtendingPosition);
        return direction is UITextLayoutDirection.Left or UITextLayoutDirection.Up
            ? TextRange.Create(0, p)
            : TextRange.Create(p, _marked.Length);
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
    public UITextPosition? GetClosestPositionToPoint(CGPoint point) => new TextPosition(_marked.Length);

    [Export("closestPositionToPoint:withinRange:")]
    public UITextPosition? GetClosestPositionToPoint(CGPoint point, UITextRange withinRange) => new TextPosition(_marked.Length);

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
    public UITextAutocorrectionType AutocorrectionType => UITextAutocorrectionType.No;

    [Export("spellCheckingType")]
    public UITextSpellCheckingType SpellCheckingType => UITextSpellCheckingType.No;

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
