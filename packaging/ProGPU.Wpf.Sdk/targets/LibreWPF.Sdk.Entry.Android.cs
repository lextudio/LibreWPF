// The Android entry point LibreWPF.Sdk compiles into an Android head (LibreWPF.Sdk.SingleProject.targets; turn off with
// LibreWpfGenerateEntryPoint=false and write your own): one Activity with a SurfaceView, one Dawn device (Vulkan) and one
// LibreWpfSurfaceHost. Its [Activity] attribute (label, icon, Java name) is generated from the project's properties next to
// LibreWpfEntry.CreateApplication; Run raises Startup and shows the main window, and Choreographer then pumps the
// dispatcher and renders.
#nullable enable
using System;
using Android.App;
using Android.OS;
using Android.Runtime;
using Android.Views;
using ProGPU.Backend;
using ProGPU.Backend.Dawn;
using Silk.NET.WebGPU;
using TextureView = Silk.NET.WebGPU.TextureView;
using SurfaceTexture = Silk.NET.WebGPU.SurfaceTexture;

namespace LibreWPF.Hosting;

/// <summary>One SurfaceView, one Dawn device, one WPF PresentationSource; Choreographer drives dispatcher, layout and frames.</summary>
internal sealed unsafe partial class LibreWpfActivity : Activity, ISurfaceHolderCallback, Choreographer.IFrameCallback, View.IOnTouchListener
{
    private const string Tag = "LibreWPF";
    private LibreWpfSurfaceView? _view;
    private nint _nativeWindow;
    // One Dawn device and one WPF host per process: a recreated activity (a configuration change the activity does not
    // handle, such as a locale switch) attaches its new surface to them instead of starting WPF a second time.
    private static DawnGpuContext? s_dawn;
    private static LibreWpfSurfaceHost? s_host;
    private uint _width, _height;
    private bool _frameScheduled;
    private bool _stopped;
    private bool _resumed;
    // This activity has taken over the process's WPF host (Start, or Adopt after a recreation).
    private bool _attached;
    // A SurfaceView shows black until its first buffer: cover it with the window background until a frame is presented.
    private bool _covered;

    static LibreWpfActivity()
    {
        // ProGPU's text, geometry and document entry points import "progpu_native"; on Android the C++ engine ships as
        // libprogpu_native_dawn.so, so resolve that name to it.
        System.Runtime.InteropServices.NativeLibrary.SetDllImportResolver(
            typeof(ProGPU.Backend.Native.NativeDawnAdapter).Assembly,
            static (name, _, _) => name is "progpu_native"
                ? System.Runtime.InteropServices.NativeLibrary.Load("libprogpu_native_dawn.so")
                : 0);
    }

    protected override void OnCreate(Bundle? savedInstanceState)
    {
        base.OnCreate(savedInstanceState);
#if LIBREWPF_MAUI_ESSENTIALS
        // MAUI Essentials (permissions, share, launcher, ...) needs the current activity (LibreWpfUseMauiEssentials).
        Microsoft.Maui.ApplicationModel.Platform.Init(this, savedInstanceState);
#endif
        // Documents arrive as content:// URIs; the intent grants this activity read access to them.
        AppLifecycle.PlatformOpenRead ??= static uri => uri.Scheme == "content"
            ? Android.App.Application.Context.ContentResolver!.OpenInputStream(Android.Net.Uri.Parse(uri.OriginalString)!)
                ?? throw new System.IO.FileNotFoundException("The content provider returned no stream.", uri.OriginalString)
            : null;
        // Cold start from a link or a document (an [IntentFilter] the app adds to its partial LibreWpfActivity): read in OnStartup.
        if (AppLifecycle.TryParseUri(Intent?.DataString, out Uri launchUri)) AppLifecycle.SetLaunchUri(launchUri);
        _view = new LibreWpfSurfaceView(this);
        _view.Holder!.AddCallback(this);
        _view.SetOnTouchListener(this);
        SetContentView(_view);
        CoverSurface();
        // The host moves the WPF layout above the keyboard (PlatformInsets); the window should neither pan nor resize the surface.
        Window!.SetSoftInputMode(SoftInput.AdjustNothing);
        // The back gesture closes the WPF window first (Closing can cancel it); the activity ends when no window is left.
        if (OperatingSystem.IsAndroidVersionAtLeast(33))
            OnBackInvokedDispatcher.RegisterOnBackInvokedCallback(0, new BackCallback(this));
    }

    [Obsolete("Android 13 and later use the OnBackInvokedDispatcher callback registered in OnCreate.")]
    public override void OnBackPressed() => HandleBack();

    private void HandleBack()
    {
        if (s_host == null) { Finish(); return; }
        // A page that handles PlatformNavigation.BackRequested keeps its window.
        if (s_host.RequestBack()) { LibreWpfSurfaceHost.PumpDispatcher(); return; }
        if (s_host.RequestClose() && s_host.ActiveWindow == null)
            Finish();
    }

    // A link opened the running app; the activity is single-top, so it is delivered here instead of a second activity.
    protected override void OnNewIntent(Android.Content.Intent? intent)
    {
        base.OnNewIntent(intent);
#if LIBREWPF_MAUI_ESSENTIALS
        Microsoft.Maui.ApplicationModel.Platform.OnNewIntent(intent);
#endif
        if (s_host != null && AppLifecycle.TryParseUri(intent?.DataString, out Uri uri)) AppLifecycle.RaiseUriActivated(uri);
    }

    public override void OnTrimMemory(Android.Content.TrimMemory level)
    {
        base.OnTrimMemory(level);
        // Running low while in the foreground, or the process is on the kill list in the background.
        if (s_host != null && level is Android.Content.TrimMemory.RunningLow or Android.Content.TrimMemory.RunningCritical
                or Android.Content.TrimMemory.Complete)
        {
            s_host.TrimCaches();
            AppLifecycle.RaiseMemoryPressure();
        }
    }

    public override void OnLowMemory()
    {
        base.OnLowMemory();
        if (s_host == null) return;
        s_host.TrimCaches();
        AppLifecycle.RaiseMemoryPressure();
    }

#if LIBREWPF_MAUI_ESSENTIALS
    // MAUI Essentials completes permission requests, WebAuthenticator and app actions from these callbacks.
    public override void OnRequestPermissionsResult(int requestCode, string[] permissions, Android.Content.PM.Permission[] grantResults)
    {
        Microsoft.Maui.ApplicationModel.Platform.OnRequestPermissionsResult(requestCode, permissions, grantResults);
        base.OnRequestPermissionsResult(requestCode, permissions, grantResults);
    }
#endif

    protected override void OnDestroy()
    {
        // The activity is going away for good (back, Finish, swipe from recents): WPF sees its windows close and the app end.
        if (IsFinishing && s_host != null)
        {
            try { s_host.CloseAll(); }
            catch (Exception e) { Android.Util.Log.Error(Tag, "close failed: " + e); }
            base.OnDestroy();
            // The WPF application has ended and cannot run again in this process: end the process, so the next launch
            // starts WPF afresh (Android would otherwise keep the process cached and start only a new activity).
            Process.KillProcess(Process.MyPid());
            return;
        }
        base.OnDestroy();
    }

    private sealed class BackCallback(LibreWpfActivity owner) : Java.Lang.Object, Android.Window.IOnBackInvokedCallback
    {
        public void OnBackInvoked() => owner.HandleBack();
    }

    public void SurfaceCreated(ISurfaceHolder holder) { }

    public void SurfaceChanged(ISurfaceHolder holder, Android.Graphics.Format format, int width, int height)
    {
        _width = (uint)Math.Max(1, width);
        _height = (uint)Math.Max(1, height);
        try
        {
            if (s_dawn == null) Start(holder.Surface!);
            else if (_nativeWindow == 0) AttachSurface(holder.Surface!);
            if (!_attached) Adopt();
        }
        catch (Exception e)
        {
            Android.Util.Log.Error(Tag, "start failed: " + e);
            throw;
        }
        ScheduleFrame();
    }

    // The window's surface goes away when the activity leaves the screen (home, another app, the lock screen) while the
    // activity lives on: release the swapchain and the native window, keep the Dawn device and every WPF object.
    public void SurfaceDestroyed(ISurfaceHolder holder)
    {
        CancelFrame();
        CoverSurface();
        if (s_dawn == null || _nativeWindow == 0) return;
        s_dawn.Context.DetachExternalNativePresentationSurface();
        ANativeWindowRelease(_nativeWindow);
        _nativeWindow = 0;
    }

    // The first surface of an activity that found WPF already running (it was recreated): follow this activity's
    // configuration and resumed state.
    private void Adopt()
    {
        _attached = true;
        if (s_host == null) return;
        UpdateTheme(Resources!.Configuration!);
        ApplyInsets();
        s_host.SetActive(_resumed);
        ApplySystemBarIcons();
    }

    // A new surface for the same activity: attach it to the existing Dawn device and redraw the whole frame.
    private void AttachSurface(Android.Views.Surface surface)
    {
        _nativeWindow = ANativeWindowFromSurface(JNIEnv.Handle, surface.Handle);
        if (_nativeWindow == 0) throw new InvalidOperationException("ANativeWindow_fromSurface returned null.");
        try
        {
            using var source = DawnNativeWindowSource.CreateAndroid(_nativeWindow);
            s_dawn!.AttachNativePresentation(source, _width, _height);
        }
        catch
        {
            // Leave no half-attached window behind: the next SurfaceChanged tries again.
            ANativeWindowRelease(_nativeWindow);
            _nativeWindow = 0;
            throw;
        }
        s_host?.InvalidateRender();
    }

    // Not visible: no dispatcher pump and no GPU work until the activity is started again. Leaving the screen is the app's
    // last reliable moment to save state (AppLifecycle.EnteredBackground).
    protected override void OnStop()
    {
        _stopped = true;
        CancelFrame();
        if (s_host != null) AppLifecycle.RaiseEnteredBackground();
        base.OnStop();
    }

    protected override void OnStart()
    {
        base.OnStart();
        _stopped = false;
        AppLifecycle.RaiseLeavingBackground();
        ScheduleFrame();
    }

    // Resumed: the window on top is the active WPF window. Paused (multi-window focus elsewhere, a dialog over the activity,
    // on the way to the background) deactivates it.
    protected override void OnResume()
    {
        base.OnResume();
        _resumed = true;
        s_host?.SetActive(true);
        // Another app may have copied while this one was away (Android tells only the app in front).
        if (s_host != null) CheckClipboard();
        // Contrast is no configuration change: the user may have switched it in Settings while away.
        UpdateHighContrast();
#if LIBREWPF_MAUI_ESSENTIALS
        Microsoft.Maui.ApplicationModel.Platform.OnResume(this);
#endif
    }

    protected override void OnPause()
    {
        _resumed = false;
        s_host?.SetActive(false);
        base.OnPause();
    }

    private void Start(Android.Views.Surface surface)
    {
        _nativeWindow = ANativeWindowFromSurface(JNIEnv.Handle, surface.Handle);
        if (_nativeWindow == 0) throw new InvalidOperationException("ANativeWindow_fromSurface returned null.");
        using var source = DawnNativeWindowSource.CreateAndroid(_nativeWindow);
        s_dawn = DawnGpuContext.CreateNativePresentation(source);
        s_dawn.AttachNativePresentation(source, _width, _height);
        WgpuContext context = s_dawn.Context;

        System.Windows.Media.ProGPU.ProGpuWpfNativeMediaServices.Initialize();
        RegisterFonts();
        s_host = new LibreWpfSurfaceHost(context, context.SwapChainFormat);
        UseClipboard();
        // Before Run, so an app that starts with ThemeMode.System gets the right colours on its first frame.
        UpdateTheme(Resources!.Configuration!);
        s_host.Resize(_width, _height, Resources!.DisplayMetrics!.Density);
        ApplyInsets();
        // The platform owns the loop: Run raises Startup, shows the main window and returns; Choreographer keeps it going.
        LibreWpfEntry.CreateApplication().Run();
        // The activity was resumed before its surface existed.
        s_host.SetActive(_resumed);
        ApplySystemBarIcons();
        _attached = true;
    }

    // The SDK packs the app's and LibreWPF's fonts as assets; WPF reads fonts from files, so copy them out and register them.
    private void RegisterFonts()
    {
        foreach (string name in LibreWpfEntry.Fonts)
        {
            string path = System.IO.Path.Combine(FilesDir!.AbsolutePath, name);
            if (!System.IO.File.Exists(path))
            {
                using var asset = Assets!.Open(name);
                using var file = System.IO.File.Create(path);
                asset.CopyTo(file);
            }
            System.Windows.Media.ApplicationFonts.AddFile(path);
        }
    }

    private void ApplyInsets()
    {
        if (s_host == null || _view?.RootWindowInsets is not { } insets || !OperatingSystem.IsAndroidVersionAtLeast(30)) return;
        var bars = insets.GetInsets(WindowInsets.Type.SystemBars() | WindowInsets.Type.DisplayCutout());
        // The soft keyboard reports as the IME inset over the bottom of the window.
        var ime = insets.GetInsets(WindowInsets.Type.Ime());
        // Insets are in pixels; the padding sits under the device-scale transform, so give it in dp.
        double d = Resources!.DisplayMetrics!.Density;
        s_host.SetSafeArea(bars.Left / d, bars.Top / d, bars.Right / d, bars.Bottom / d);
        s_host.SetInputPane(ime.Bottom / d);
    }

    // A dark-mode or text size switch arrives here instead of recreating the activity (ConfigChanges.UiMode and FontScale in
    // the generated [Activity]).
    public override void OnConfigurationChanged(Android.Content.Res.Configuration newConfig)
    {
        base.OnConfigurationChanged(newConfig);
        UpdateTheme(newConfig);
    }

    // Light or dark and the text size: WPF's system theme and PlatformTheme follow the configuration; the bar icons follow the new page background.
    private void UpdateTheme(Android.Content.Res.Configuration configuration)
    {
        if (s_host == null) return;
        var night = configuration.UiMode & Android.Content.Res.UiMode.NightMask;
        PlatformTheme.Set(night == Android.Content.Res.UiMode.NightYes, known: night != Android.Content.Res.UiMode.NightUndefined);
        PlatformTheme.SetFontScale(configuration.FontScale);
        UpdateHighContrast();
        LibreWpfSurfaceHost.PumpDispatcher();
        // Every brush may have changed: redraw the whole frame.
        s_host.InvalidateRender();
        ApplySystemBarIcons();
    }

    // High-contrast text (Settings > Accessibility; a secure setting with no public getter), or on Android 14 and later a
    // contrast level above the default (0 is the default, 1 the highest).
    private void UpdateHighContrast()
    {
        if (s_host == null) return;
        bool high = Android.Provider.Settings.Secure.GetInt(ContentResolver, "high_text_contrast_enabled", 0) == 1;
        if (!high && OperatingSystem.IsAndroidVersionAtLeast(34)
            && GetSystemService(UiModeService) is Android.App.UiModeManager uiMode)
            high = uiMode.Contrast > 0;
        PlatformTheme.SetHighContrast(high);
    }

    // The page runs under the system bars: dark icons over a light page, light ones over a dark page (the host decides from the background).
    private void ApplySystemBarIcons()
    {
        if (s_host == null || !OperatingSystem.IsAndroidVersionAtLeast(30) || Window?.InsetsController is not { } bars) return;
        const int light = (int)(WindowInsetsControllerAppearance.LightStatusBars | WindowInsetsControllerAppearance.LightNavigationBars);
        bars.SetSystemBarsAppearance(s_host.PrefersDarkSystemBarIcons ? light : 0, light);
    }

    private void CoverSurface()
    {
        if (_view == null || _covered) return;
        var value = new Android.Util.TypedValue();
        // The theme's window background (LibreWpfTheme: light or dark with the system); only a plain colour can cover it.
        if (Theme!.ResolveAttribute(Android.Resource.Attribute.WindowBackground, value, true) &&
            value.Type >= Android.Util.DataType.FirstColorInt && value.Type <= Android.Util.DataType.LastColorInt)
        {
            _view.SetBackgroundColor(new Android.Graphics.Color(value.Data));
            _covered = true;
        }
    }

    private void ScheduleFrame()
    {
        if (_frameScheduled || _stopped || _nativeWindow == 0) return;
        _frameScheduled = true;
        Choreographer.Instance!.PostFrameCallback(this);
    }

    private void CancelFrame()
    {
        if (!_frameScheduled) return;
        _frameScheduled = false;
        Choreographer.Instance!.RemoveFrameCallback(this);
    }

    public void DoFrame(long frameTimeNanos)
    {
        if (!_frameScheduled) return;
        _frameScheduled = false;
        try
        {
            RenderFrame();
        }
        catch (Exception e)
        {
            Android.Util.Log.Error(Tag, "frame failed: " + e);
        }
        ScheduleFrame();
    }

    private void RenderFrame()
    {
        if (s_host == null || s_dawn == null) return;
        WgpuContext context = s_dawn.Context;
        s_host.Resize(_width, _height, Resources!.DisplayMetrics!.Density);
        ApplyInsets();
        LibreWpfSurfaceHost.PumpDispatcher();
        // A TextBox or PasswordBox gained or lost keyboard focus: show, reconfigure or hide the keyboard.
        if (s_host.UpdateTextInput()) _view?.SetTextInput(s_host.TextInput);
        else _view?.SyncTextDocument();
        // A long press, a handle drag or Select All opened, moved or closed the edit menu.
        if (s_host.UpdateTextSelection()) _view?.SetEditMenu(s_host.EditMenu);
        // Every vsync pumps the dispatcher (timers, bindings, input); the GPU frame runs only when WPF changed something.
        if (!s_host.NeedsRender) return;
        if (!context.TryReconfigureIfNeeded(_width, _height)) return;

        var surfaceTexture = new SurfaceTexture();
        context.Api.SurfaceGetCurrentTexture(context.Surface, &surfaceTexture);
        if (surfaceTexture.Status != SurfaceGetCurrentTextureStatus.Success)
        {
            if (surfaceTexture.Texture != null) context.Api.TextureRelease(surfaceTexture.Texture);
            s_host.InvalidateRender();
            if (surfaceTexture.Status is SurfaceGetCurrentTextureStatus.Outdated or SurfaceGetCurrentTextureStatus.Lost)
                context.TryConfigureSwapChain(_width, _height, refreshCapabilities: true);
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
            s_host.Render(view);
            context.Api.SurfacePresent(context.Surface);
            // The surface has a frame now: let it show through.
            if (_covered)
            {
                _view?.SetBackgroundColor(Android.Graphics.Color.Transparent);
                _covered = false;
            }
        }
        finally
        {
            if (view != null) context.Api.TextureViewRelease(view);
            context.Api.TextureRelease(surfaceTexture.Texture);
        }
    }

    // MotionEvent coordinates are already in surface pixels.
    public bool OnTouch(View? v, MotionEvent? e)
    {
        if (s_host == null || e == null) return false;
        double x = e.GetX(), y = e.GetY();
        switch (e.ActionMasked)
        {
            case MotionEventActions.Down: s_host.PointerDown(x, y); break;
            case MotionEventActions.Move: s_host.PointerMove(x, y); break;
            case MotionEventActions.Up: s_host.PointerUp(x, y); s_host.PointerLeave(); break;
            case MotionEventActions.Cancel: s_host.PointerLeave(); break;
        }
        return true;
    }

    internal LibreWpfSurfaceHost? Host => s_host;

    // The system clipboard behind WPF's Clipboard (text). The clip's timestamp tells when another app copied; reading it,
    // unlike the clip itself, shows no "pasted from your clipboard" notice. The text is read only when WPF pastes.
    private static long s_clipTimestamp;

    private static Android.Content.ClipboardManager Clipboard =>
        (Android.Content.ClipboardManager)Application.Context.GetSystemService(Android.Content.Context.ClipboardService)!;

    private static long ClipTimestamp() => Clipboard.PrimaryClipDescription?.Timestamp ?? 0;

    private static void UseClipboard()
    {
        s_clipTimestamp = ClipTimestamp();
        LibreWpfSurfaceHost.UsePlatformClipboard(
            static () => Clipboard.PrimaryClip is { ItemCount: > 0 } clip
                ? clip.GetItemAt(0)?.CoerceToText(Application.Context)?.ToString()
                : null,
            static text =>
            {
                if (text == null) Clipboard.ClearPrimaryClip();
                else Clipboard.PrimaryClip = Android.Content.ClipData.NewPlainText("text", text);
                // The app's own copy is not a change from outside: WPF keeps its richer copy of it.
                s_clipTimestamp = ClipTimestamp();
            });
    }

    private static void CheckClipboard()
    {
        long timestamp = ClipTimestamp();
        if (timestamp == s_clipTimestamp) return;
        s_clipTimestamp = timestamp;
        LibreWpfSurfaceHost.PlatformClipboardChanged();
    }

    internal static bool ClipboardHasText() =>
        Clipboard.PrimaryClipDescription is { } description &&
        (description.HasMimeType(Android.Content.ClipDescription.MimetypeTextPlain) ||
         description.HasMimeType(Android.Content.ClipDescription.MimetypeTextHtml));

    [System.Runtime.InteropServices.DllImport("android", EntryPoint = "ANativeWindow_fromSurface")]
    private static extern nint ANativeWindowFromSurface(nint environment, nint surface);

    [System.Runtime.InteropServices.DllImport("android", EntryPoint = "ANativeWindow_release")]
    private static extern void ANativeWindowRelease(nint window);
}

/// <summary>
/// The SurfaceView is also the text editor the soft keyboard talks to: its InputConnection turns committed and composing
/// text into WPF text and delete-key input for the focused element, and hardware keys go the same way.
/// </summary>
internal sealed class LibreWpfSurfaceView : SurfaceView
{
    private readonly LibreWpfActivity _owner;
    private TextInputOptions? _textInput;

    public LibreWpfSurfaceView(LibreWpfActivity owner) : base(owner)
    {
        _owner = owner;
        Focusable = true;
        FocusableInTouchMode = true;
    }

    private Android.Views.InputMethods.InputMethodManager Ime =>
        (Android.Views.InputMethods.InputMethodManager)Context!.GetSystemService(Android.Content.Context.InputMethodService)!;

    internal void SetTextInput(TextInputOptions? options)
    {
        _textInput = options;
        if (options == null)
        {
            Ime.HideSoftInputFromWindow(WindowToken, Android.Views.InputMethods.HideSoftInputFlags.None);
            return;
        }
        RequestFocus();
        // A new editor configuration (another field, a password box): the keyboard reconnects and reads it.
        Ime.RestartInput(this);
        Ime.ShowSoftInput(this, Android.Views.InputMethods.ShowFlags.Implicit);
    }

    public override bool OnCheckIsTextEditor() => _textInput != null;

    private LibreWpfInputConnection? _connection;

    // A change the keyboard did not make (a tap moving the caret, a button clearing the box) is reported to it.
    internal void SyncTextDocument() => _connection?.Sync();

    // ---- Edit menu: the floating text toolbar (a floating ActionMode) with the standard Cut, Copy, Paste and Select All
    // the focused element accepts; the chosen one runs as the WPF command.
    private ActionMode? _actionMode;
    private EditMenuRequest? _editMenu;

    internal void SetEditMenu(EditMenuRequest? menu)
    {
        _editMenu = menu;
        if (menu == null)
        {
            ActionMode? shown = _actionMode;
            _actionMode = null;
            shown?.Finish();
            return;
        }
        if (_actionMode != null)
        {
            _actionMode.Invalidate();
            _actionMode.InvalidateContentRect();
            return;
        }
        _actionMode = StartActionMode(new EditMenuCallback(this), ActionModeType.Floating);
    }

    private sealed class EditMenuCallback(LibreWpfSurfaceView view) : ActionMode.Callback2
    {
        public override bool OnCreateActionMode(ActionMode? mode, IMenu? menu) => true;

        public override bool OnPrepareActionMode(ActionMode? mode, IMenu? menu)
        {
            if (menu == null || view._editMenu is not { } edit) return false;
            menu.Clear();
            if (edit.CanCut) menu.Add(0, Android.Resource.Id.Cut, 0, Android.Resource.String.Cut);
            if (edit.CanCopy) menu.Add(0, Android.Resource.Id.Copy, 1, Android.Resource.String.Copy);
            if (edit.CanPaste && LibreWpfActivity.ClipboardHasText()) menu.Add(0, Android.Resource.Id.Paste, 2, Android.Resource.String.Paste);
            if (edit.CanSelectAll) menu.Add(0, Android.Resource.Id.SelectAll, 3, Android.Resource.String.SelectAll);
            return true;
        }

        public override bool OnActionItemClicked(ActionMode? mode, IMenuItem? item)
        {
            if (view._owner.Host is not { } host || item == null) return false;
            EditAction? action = item.ItemId switch
            {
                Android.Resource.Id.Cut => EditAction.Cut,
                Android.Resource.Id.Copy => EditAction.Copy,
                Android.Resource.Id.Paste => EditAction.Paste,
                Android.Resource.Id.SelectAll => EditAction.SelectAll,
                _ => null,
            };
            if (action == null) return false;
            host.ExecuteEdit(action.Value);
            LibreWpfSurfaceHost.PumpDispatcher();
            return true;
        }

        // Closed by the system (a tap outside, back), not because the host closed it.
        public override void OnDestroyActionMode(ActionMode? mode)
        {
            if (mode == null || view._actionMode?.Handle != mode.Handle) return;
            view._actionMode = null;
            if (view._editMenu is { } menu) view._owner.Host?.DismissEditMenu(menu);
        }

        // Where the toolbar points: the selection, in the view's pixels.
        public override void OnGetContentRect(ActionMode? mode, View? owner, Android.Graphics.Rect? outRect)
        {
            if (outRect == null || view._editMenu is not { } edit) return;
            System.Windows.Rect r = edit.Target;
            outRect.Set((int)r.Left, (int)r.Top, (int)Math.Ceiling(r.Right), (int)Math.Ceiling(r.Bottom));
        }
    }

    public override Android.Views.InputMethods.IInputConnection? OnCreateInputConnection(Android.Views.InputMethods.EditorInfo? outAttrs)
    {
        if (_textInput is not { } options || outAttrs == null || _owner.Host is not { } host)
            return null;
        var type = options.Scope switch
        {
            TextInputScope.Number => Android.Text.InputTypes.ClassNumber | Android.Text.InputTypes.NumberFlagDecimal | Android.Text.InputTypes.NumberFlagSigned,
            TextInputScope.Phone => Android.Text.InputTypes.ClassPhone,
            TextInputScope.Email => Android.Text.InputTypes.ClassText | Android.Text.InputTypes.TextVariationEmailAddress,
            TextInputScope.Url => Android.Text.InputTypes.ClassText | Android.Text.InputTypes.TextVariationUri,
            _ => Android.Text.InputTypes.ClassText | Android.Text.InputTypes.TextFlagCapSentences,
        };
        // Autocorrection needs the text around the caret, which the keyboard sees only in a TextBox (TextDocument).
        TextDocumentState? document = options.Password ? null : host.TextDocument();
        if (document != null && options.Scope == TextInputScope.Text)
            type |= Android.Text.InputTypes.TextFlagAutoCorrect;
        if (options.Password)
            type = Android.Text.InputTypes.ClassText | Android.Text.InputTypes.TextVariationPassword;
        if (options.Multiline && (type & Android.Text.InputTypes.MaskClass) == Android.Text.InputTypes.ClassText)
            type |= Android.Text.InputTypes.TextFlagMultiLine;
        outAttrs.InputType = type;
        var action = options.Multiline ? Android.Views.InputMethods.ImeAction.None : Android.Views.InputMethods.ImeAction.Done;
        outAttrs.ImeOptions = (Android.Views.InputMethods.ImeFlags)(int)action | Android.Views.InputMethods.ImeFlags.NoExtractUi;
        outAttrs.InitialSelStart = document?.SelectionStart ?? -1;
        outAttrs.InitialSelEnd = document?.SelectionEnd ?? -1;
        return _connection = new LibreWpfInputConnection(this, host);
    }

    // Hardware keyboards (and adb shell input text) arrive as key events rather than through the InputConnection.
    public override bool OnKeyDown(Keycode keyCode, KeyEvent? e)
    {
        if (_textInput != null && _owner.Host is { } host && e != null && LibreWpfInputConnection.TrySendKey(host, e))
            return true;
        return base.OnKeyDown(keyCode, e);
    }
}

/// <summary>
/// The keyboard's editing commands, applied to the focused WPF element. The keyboard's view of the text is not kept: the
/// composing text (a word being typed, a CJK reading) is replaced by deleting what was last composed and typing the new text.
/// </summary>
// With a TextBox, the keyboard sees its text and selection (LibreWpfSurfaceHost.TextDocument): it reads the words around
// the caret, replaces them for autocorrection and suggestions, and composes over a region of the text. A password or a
// rich text box has no such document: the keyboard then sees only the text it is composing, which ends at the WPF caret.
internal sealed class LibreWpfInputConnection(View view, LibreWpfSurfaceHost host) : Android.Views.InputMethods.BaseInputConnection(view, false)
{
    private string _composing = "";
    private int _composeStart = -1, _composeLength;
    private TextDocumentState? _known;

    private Android.Views.InputMethods.InputMethodManager Ime =>
        (Android.Views.InputMethods.InputMethodManager)view.Context!.GetSystemService(Android.Content.Context.InputMethodService)!;

    // Called every frame: tells the keyboard where the selection and the composing region are now, once per frame as an
    // EditText does after a batch of edits. A change the keyboard did not make also ends its composition.
    internal void Sync()
    {
        // The composing region is underlined, as an EditText does.
        host.SetComposition(_composeStart, _composeStart < 0 ? 0 : _composeLength);
        TextDocumentState? document = host.TextDocument();
        if (document == null) return;
        if (document != _known)
        {
            _composeStart = -1;
            _known = document;
            _pending = true;
        }
        if (!_pending) return;
        _pending = false;
        int composeEnd = _composeStart < 0 ? -1 : _composeStart + _composeLength;
        Ime.UpdateSelection(view, document.SelectionStart, document.SelectionEnd, _composeStart, composeEnd);
    }

    private bool _pending;

    // The keyboard changed the text, the selection or the composing region: report it on the next frame.
    private void Report(TextDocumentState? document = null)
    {
        _known = document ?? host.TextDocument();
        _pending = true;
    }

    // What new text replaces: the composing region, else the selection.
    private (int Start, int Length) Target(TextDocumentState document) =>
        _composeStart >= 0 ? (_composeStart, _composeLength) : (document.SelectionStart, document.SelectionLength);

    // The composing text ends at the WPF caret: retype only what changed after the common prefix.
    private void ReplaceComposing(string text) => host.ReplaceComposition(_composing, text);

    public override bool CommitText(Java.Lang.ICharSequence? text, int newCursorPosition)
    {
        string value = text?.ToString() ?? "";
        if (host.TextDocument() is { } document)
        {
            var (start, length) = Target(document);
            host.ReplaceTextRange(start, length, value);
            _composeStart = -1;
            Report();
            return true;
        }
        ReplaceComposing(value);
        _composing = "";
        return true;
    }

    public override bool SetComposingText(Java.Lang.ICharSequence? text, int newCursorPosition)
    {
        string value = text?.ToString() ?? "";
        if (host.TextDocument() is { } document)
        {
            var (start, length) = Target(document);
            host.ReplaceTextRange(start, length, value);
            _composeStart = value.Length == 0 ? -1 : start;
            _composeLength = value.Length;
            Report();
            return true;
        }
        ReplaceComposing(value);
        _composing = value;
        return true;
    }

    // The keyboard composes over a word already in the text (to correct or complete it).
    public override bool SetComposingRegion(int start, int end)
    {
        if (host.TextDocument() is not { } document) return true;
        int from = Math.Clamp(Math.Min(start, end), 0, document.Text.Length);
        int to = Math.Clamp(Math.Max(start, end), from, document.Text.Length);
        _composeStart = from == to ? -1 : from;
        _composeLength = to - from;
        Report(document);
        return true;
    }

    public override bool FinishComposingText()
    {
        _composing = "";
        _composeStart = -1;
        Report();
        return true;
    }

    public override bool DeleteSurroundingText(int beforeLength, int afterLength)
    {
        _composing = "";
        if (host.TextDocument() is { } document)
        {
            int afterEnd = Math.Min(document.Text.Length, document.SelectionEnd + Math.Max(0, afterLength));
            host.ReplaceTextRange(document.SelectionEnd, afterEnd - document.SelectionEnd, "");
            int beforeStart = Math.Max(0, document.SelectionStart - Math.Max(0, beforeLength));
            host.ReplaceTextRange(beforeStart, document.SelectionStart - beforeStart, "");
            _composeStart = -1;
            Report();
            return true;
        }
        for (int i = 0; i < beforeLength; i++) host.DeleteBackward();
        for (int i = 0; i < afterLength; i++) host.SendKey("Delete");
        return true;
    }

    // Android 14: a suggestion replaces a word in place. The base class would edit its own (empty) editable instead.
    public override bool ReplaceText(int start, int end, Java.Lang.ICharSequence text, int newCursorPosition, Android.Views.InputMethods.TextAttribute? textAttribute)
    {
        if (host.TextDocument() is not { } document) return base.ReplaceText(start, end, text, newCursorPosition, textAttribute);
        int from = Math.Clamp(Math.Min(start, end), 0, document.Text.Length);
        int to = Math.Clamp(Math.Max(start, end), from, document.Text.Length);
        host.ReplaceTextRange(from, to - from, text?.ToString() ?? "");
        _composeStart = -1;
        Report();
        return true;
    }

    public override bool SetSelection(int start, int end)
    {
        if (host.TextDocument() == null) return true;
        host.SelectTextRange(Math.Min(start, end), Math.Abs(end - start));
        Report();
        return true;
    }

    public override Java.Lang.ICharSequence? GetTextBeforeCursorFormatted(int n, Android.Views.InputMethods.GetTextFlags flags)
    {
        if (host.TextDocument() is not { } document) return base.GetTextBeforeCursorFormatted(n, flags);
        int start = Math.Max(0, document.SelectionStart - Math.Max(0, n));
        return new Java.Lang.String(document.Text[start..document.SelectionStart]);
    }

    public override Java.Lang.ICharSequence? GetTextAfterCursorFormatted(int n, Android.Views.InputMethods.GetTextFlags flags)
    {
        if (host.TextDocument() is not { } document) return base.GetTextAfterCursorFormatted(n, flags);
        int end = Math.Min(document.Text.Length, document.SelectionEnd + Math.Max(0, n));
        return new Java.Lang.String(document.Text[document.SelectionEnd..end]);
    }

    public override Java.Lang.ICharSequence? GetSelectedTextFormatted(Android.Views.InputMethods.GetTextFlags flags)
    {
        if (host.TextDocument() is not { } document) return base.GetSelectedTextFormatted(flags);
        return document.SelectionLength == 0 ? null : new Java.Lang.String(document.Text.Substring(document.SelectionStart, document.SelectionLength));
    }

    public override Android.Views.InputMethods.ExtractedText? GetExtractedText(Android.Views.InputMethods.ExtractedTextRequest? request, Android.Views.InputMethods.GetTextFlags flags)
    {
        if (host.TextDocument() is not { } document) return base.GetExtractedText(request, flags);
        return new Android.Views.InputMethods.ExtractedText
        {
            Text = new Java.Lang.String(document.Text),
            StartOffset = 0,
            PartialStartOffset = -1,
            PartialEndOffset = -1,
            SelectionStart = document.SelectionStart,
            SelectionEnd = document.SelectionEnd,
        };
    }

    public override bool PerformEditorAction(Android.Views.InputMethods.ImeAction actionCode)
    {
        _composing = "";
        _composeStart = -1;
        host.SendKey("Enter");
        Report();
        return true;
    }

    public override bool SendKeyEvent(KeyEvent? e)
    {
        if (e != null && e.Action == KeyEventActions.Down)
        {
            _composing = "";
            _composeStart = -1;
            TrySendKey(host, e);
            Report();
        }
        return true;
    }

    internal static bool TrySendKey(LibreWpfSurfaceHost host, KeyEvent e)
    {
        switch (e.KeyCode)
        {
            case Keycode.Del: host.DeleteBackward(); return true;
            case Keycode.ForwardDel: host.SendKey("Delete"); return true;
            case Keycode.Enter or Keycode.NumpadEnter: host.SendKey("Enter"); return true;
            case Keycode.DpadLeft: host.SendKey("Left"); return true;
            case Keycode.DpadRight: host.SendKey("Right"); return true;
            case Keycode.DpadUp: host.SendKey("Up"); return true;
            case Keycode.DpadDown: host.SendKey("Down"); return true;
            case Keycode.MoveHome: host.SendKey("Home"); return true;
            case Keycode.MoveEnd: host.SendKey("End"); return true;
            case Keycode.Tab: host.SendKey("Tab"); return true;
        }
        int unicode = e.UnicodeChar;
        if (unicode <= 0) return false;
        host.InsertText(char.ConvertFromUtf32(unicode));
        return true;
    }
}
