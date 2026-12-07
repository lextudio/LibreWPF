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
    private SurfaceView? _view;
    private nint _nativeWindow;
    private DawnGpuContext? _dawn;
    private LibreWpfSurfaceHost? _host;
    private uint _width, _height;
    private bool _frameScheduled;
    private bool _stopped;
    private bool _resumed;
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
        // Cold start from a link (an [IntentFilter] the app adds to its partial LibreWpfActivity): read in OnStartup.
        if (AppLifecycle.TryParseUri(Intent?.DataString, out Uri launchUri)) AppLifecycle.SetLaunchUri(launchUri);
        _view = new SurfaceView(this);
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
        if (_host == null) { Finish(); return; }
        // A page that handles PlatformNavigation.BackRequested keeps its window.
        if (_host.RequestBack()) { LibreWpfSurfaceHost.PumpDispatcher(); return; }
        if (_host.RequestClose() && _host.ActiveWindow == null)
            Finish();
    }

    // A link opened the running app; the activity is single-top, so it is delivered here instead of a second activity.
    protected override void OnNewIntent(Android.Content.Intent? intent)
    {
        base.OnNewIntent(intent);
#if LIBREWPF_MAUI_ESSENTIALS
        Microsoft.Maui.ApplicationModel.Platform.OnNewIntent(intent);
#endif
        if (_host != null && AppLifecycle.TryParseUri(intent?.DataString, out Uri uri)) AppLifecycle.RaiseUriActivated(uri);
    }

    public override void OnTrimMemory(Android.Content.TrimMemory level)
    {
        base.OnTrimMemory(level);
        // Running low while in the foreground, or the process is on the kill list in the background.
        if (_host != null && level is Android.Content.TrimMemory.RunningLow or Android.Content.TrimMemory.RunningCritical
                or Android.Content.TrimMemory.Complete)
            AppLifecycle.RaiseMemoryPressure();
    }

    public override void OnLowMemory()
    {
        base.OnLowMemory();
        if (_host != null) AppLifecycle.RaiseMemoryPressure();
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
        if (IsFinishing && _host != null)
        {
            try { _host.CloseAll(); }
            catch (Exception e) { Android.Util.Log.Error(Tag, "close failed: " + e); }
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
            if (_dawn == null) Start(holder.Surface!);
            else if (_nativeWindow == 0) AttachSurface(holder.Surface!);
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
        if (_dawn == null || _nativeWindow == 0) return;
        _dawn.Context.DetachExternalNativePresentationSurface();
        ANativeWindowRelease(_nativeWindow);
        _nativeWindow = 0;
    }

    // A new surface for the same activity: attach it to the existing Dawn device and redraw the whole frame.
    private void AttachSurface(Android.Views.Surface surface)
    {
        _nativeWindow = ANativeWindowFromSurface(JNIEnv.Handle, surface.Handle);
        if (_nativeWindow == 0) throw new InvalidOperationException("ANativeWindow_fromSurface returned null.");
        try
        {
            using var source = DawnNativeWindowSource.CreateAndroid(_nativeWindow);
            _dawn!.AttachNativePresentation(source, _width, _height);
        }
        catch
        {
            // Leave no half-attached window behind: the next SurfaceChanged tries again.
            ANativeWindowRelease(_nativeWindow);
            _nativeWindow = 0;
            throw;
        }
        _host?.InvalidateRender();
    }

    // Not visible: no dispatcher pump and no GPU work until the activity is started again. Leaving the screen is the app's
    // last reliable moment to save state (AppLifecycle.EnteredBackground).
    protected override void OnStop()
    {
        _stopped = true;
        CancelFrame();
        if (_host != null) AppLifecycle.RaiseEnteredBackground();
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
        _host?.SetActive(true);
#if LIBREWPF_MAUI_ESSENTIALS
        Microsoft.Maui.ApplicationModel.Platform.OnResume(this);
#endif
    }

    protected override void OnPause()
    {
        _resumed = false;
        _host?.SetActive(false);
        base.OnPause();
    }

    private void Start(Android.Views.Surface surface)
    {
        _nativeWindow = ANativeWindowFromSurface(JNIEnv.Handle, surface.Handle);
        if (_nativeWindow == 0) throw new InvalidOperationException("ANativeWindow_fromSurface returned null.");
        using var source = DawnNativeWindowSource.CreateAndroid(_nativeWindow);
        _dawn = DawnGpuContext.CreateNativePresentation(source);
        _dawn.AttachNativePresentation(source, _width, _height);
        WgpuContext context = _dawn.Context;

        System.Windows.Media.ProGPU.ProGpuWpfNativeMediaServices.Initialize();
        RegisterFonts();
        _host = new LibreWpfSurfaceHost(context, context.SwapChainFormat);
        // Before Run, so an app that starts with ThemeMode.System gets the right colours on its first frame.
        UpdateTheme(Resources!.Configuration!);
        _host.Resize(_width, _height, Resources!.DisplayMetrics!.Density);
        ApplyInsets();
        // The platform owns the loop: Run raises Startup, shows the main window and returns; Choreographer keeps it going.
        LibreWpfEntry.CreateApplication().Run();
        // The activity was resumed before its surface existed.
        _host.SetActive(_resumed);
        ApplySystemBarIcons();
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
        if (_host == null || _view?.RootWindowInsets is not { } insets || !OperatingSystem.IsAndroidVersionAtLeast(30)) return;
        var bars = insets.GetInsets(WindowInsets.Type.SystemBars() | WindowInsets.Type.DisplayCutout());
        // The soft keyboard reports as the IME inset over the bottom of the window.
        var ime = insets.GetInsets(WindowInsets.Type.Ime());
        // Insets are in pixels; the padding sits under the device-scale transform, so give it in dp.
        double d = Resources!.DisplayMetrics!.Density;
        _host.SetSafeArea(bars.Left / d, bars.Top / d, bars.Right / d, bars.Bottom / d);
        _host.SetInputPane(ime.Bottom / d);
    }

    // A dark-mode switch arrives here instead of recreating the activity (ConfigChanges.UiMode in the generated [Activity]).
    public override void OnConfigurationChanged(Android.Content.Res.Configuration newConfig)
    {
        base.OnConfigurationChanged(newConfig);
        UpdateTheme(newConfig);
    }

    // Light or dark: WPF's system theme and PlatformTheme follow the night mode; the bar icons follow the new page background.
    private void UpdateTheme(Android.Content.Res.Configuration configuration)
    {
        if (_host == null) return;
        var night = configuration.UiMode & Android.Content.Res.UiMode.NightMask;
        PlatformTheme.Set(night == Android.Content.Res.UiMode.NightYes, known: night != Android.Content.Res.UiMode.NightUndefined);
        LibreWpfSurfaceHost.PumpDispatcher();
        // Every brush may have changed: redraw the whole frame.
        _host.InvalidateRender();
        ApplySystemBarIcons();
    }

    // The page runs under the system bars: dark icons over a light page, light ones over a dark page (the host decides from the background).
    private void ApplySystemBarIcons()
    {
        if (_host == null || !OperatingSystem.IsAndroidVersionAtLeast(30) || Window?.InsetsController is not { } bars) return;
        const int light = (int)(WindowInsetsControllerAppearance.LightStatusBars | WindowInsetsControllerAppearance.LightNavigationBars);
        bars.SetSystemBarsAppearance(_host.PrefersDarkSystemBarIcons ? light : 0, light);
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
        if (_host == null || _dawn == null) return;
        WgpuContext context = _dawn.Context;
        _host.Resize(_width, _height, Resources!.DisplayMetrics!.Density);
        ApplyInsets();
        LibreWpfSurfaceHost.PumpDispatcher();
        // Every vsync pumps the dispatcher (timers, bindings, input); the GPU frame runs only when WPF changed something.
        if (!_host.NeedsRender) return;
        if (!context.TryReconfigureIfNeeded(_width, _height)) return;

        var surfaceTexture = new SurfaceTexture();
        context.Api.SurfaceGetCurrentTexture(context.Surface, &surfaceTexture);
        if (surfaceTexture.Status != SurfaceGetCurrentTextureStatus.Success)
        {
            if (surfaceTexture.Texture != null) context.Api.TextureRelease(surfaceTexture.Texture);
            _host.InvalidateRender();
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
            _host.Render(view);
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
        if (_host == null || e == null) return false;
        double x = e.GetX(), y = e.GetY();
        switch (e.ActionMasked)
        {
            case MotionEventActions.Down: _host.PointerDown(x, y); break;
            case MotionEventActions.Move: _host.PointerMove(x, y); break;
            case MotionEventActions.Up: _host.PointerUp(x, y); _host.PointerLeave(); break;
            case MotionEventActions.Cancel: _host.PointerLeave(); break;
        }
        return true;
    }

    [System.Runtime.InteropServices.DllImport("android", EntryPoint = "ANativeWindow_fromSurface")]
    private static extern nint ANativeWindowFromSurface(nint environment, nint surface);

    [System.Runtime.InteropServices.DllImport("android", EntryPoint = "ANativeWindow_release")]
    private static extern void ANativeWindowRelease(nint window);
}
