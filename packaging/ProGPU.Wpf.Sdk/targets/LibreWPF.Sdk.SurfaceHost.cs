using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.ProGPU;
using System.Windows.Threading;
using ProGPU.Backend;
using ProGPU.Wpf.Interop;
using Silk.NET.WebGPU;
using ProGpuCompositor = global::ProGPU.Scene.Compositor;

// Compiled into every iOS, Android and browser head of a LibreWPF.Sdk single project (LibreWPF.Sdk.SingleProject.targets; turn off with
// EnableLibreWpfSurfaceHost=false). It needs PresentationFramework types (Window, Border, Binding), which ProGPU.Wpf sits below,
// so it ships as source with the SDK instead of in a package assembly.
namespace LibreWPF.Hosting;

/// <summary>The keyboard an editable element asks for (<see cref="LibreWpfSurfaceHost.TextInput"/>).</summary>
internal sealed record TextInputOptions(bool Password, bool Multiline, TextInputScope Scope);

/// <summary>The keyboard layout, from the element's <c>InputScope</c>.</summary>
internal enum TextInputScope { Text, Number, Phone, Email, Url }

/// <summary>
/// Hosts a WPF element on one GPU surface without a WPF <see cref="Window"/> and without the Silk-bound
/// <c>ProGpuWpfWindowHost</c>: a portable PresentationSource owns layout and input, the public
/// <see cref="ProGpuWpfCompositionTarget"/> renders the visual tree, and the platform (UIKit here, nothing
/// on the macOS check) supplies the surface, the frame clock and the pointer events.
/// </summary>
/// <remarks>
/// The public replay overloads record in pixel coordinates, so the device scale is applied inside WPF
/// with a LayoutTransform just below the root and the source is sized in pixels. Input therefore arrives in pixels too.
/// </remarks>
internal sealed unsafe class LibreWpfSurfaceHost : IDisposable
{
    // WpfInputEventKind / WpfMouseButton values, as PortableWindowInputEvent carries them.
    private const int KindKeyDown = 0, KindKeyUp = 1, KindTextInput = 2;
    private const int KindMouseMove = 3, KindMouseDown = 4, KindMouseUp = 5, KindMouseLeave = 7;
    private const int ButtonLeft = 1;

    private readonly IPortablePresentationSourceHost _source;
    private readonly IPortableWindowActivationServiceRegistrar _input;
    private readonly ProGpuWpfCompositionTarget _target;
    private readonly Border _root;
    private readonly Border _scaled;
    private readonly ScaleTransform _scale = new();
    private uint _pixelWidth = 1, _pixelHeight = 1;
    private double _deviceScale = 1;
    // Set when WPF asks for a frame (the source's RenderRequested, as the desktop window host uses it), when the surface
    // changes, and on input; Render clears it. The platform clock ticks every vsync, but the GPU work runs only when this is set.
    private bool _needsRender = true;

    /// <summary>
    /// A host for <see cref="Window"/>s: this host registers itself as LibreWPF's window host, so <c>new Window().Show()</c>,
    /// <c>Application.Run(window)</c> or an <c>App.xaml</c> <c>StartupUri</c> puts that window on the surface, full screen; the
    /// last window shown is on top. <c>Application.Run</c> returns once the application has started (the platform owns
    /// the loop); call it after creating this host.
    /// </summary>
    public LibreWpfSurfaceHost(WgpuContext context, TextureFormat renderFormat)
        : this(context, renderFormat, new Border())
    {
        _input.Register(CreateWindowCallbacks());
        PlatformInsets.Host = this;
        PlatformTheme.Register();
        // The platform owns the event loop: Application.Run starts the application (Startup, StartupUri, MainWindow)
        // and returns, and every frame's PumpDispatcher keeps it running (PresentationFramework reads this switch).
        AppContext.SetSwitch("LibreWPF.Application.PlatformOwnsRunLoop", true);
        // Platform callbacks (touches, frames) run outside any dispatcher operation: give them the dispatcher's context,
        // so an await started in a WPF handler resumes on this thread, as Dispatcher.Run arranges on the desktop.
        if (SynchronizationContext.Current is not DispatcherSynchronizationContext)
            SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(Dispatcher.CurrentDispatcher));
    }

    public LibreWpfSurfaceHost(WgpuContext context, TextureFormat renderFormat, UIElement content)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(content);
        // What ProGpuWpfWindowHost would do: portable media backend plus text, geometry, document and rasterizer services.
        ProGpuWpfNativeMediaServices.Initialize();
        if (!PortableWpfServiceRegistry.TryGetWindowActivationService(PortableWpfServiceKey.PresentationFramework, out var input))
            throw new InvalidOperationException("PresentationFramework has not registered its portable activation service.");
        _input = input;

        // The scale sits below the source root: WPF hit-tests in the root's own (untransformed) space,
        // so a transform on the root itself would make input points land at scaled-up positions.
        _scaled = new Border { Child = content, LayoutTransform = _scale };
        _root = new Border { Child = _scaled };
        // The safe-area padding sits in _root: paint it with the content's background so the system bars sit on the page.
        if (content is System.Windows.Controls.Control control)
            _root.SetBinding(Border.BackgroundProperty, new System.Windows.Data.Binding(nameof(control.Background)) { Source = control });
        _source = PortablePresentationSourceHost.Create();
        _source.RootVisual = _root;
        _source.RenderRequested += (_, _) => _needsRender = true;
        _target = new ProGpuWpfCompositionTarget(
            context, new ProGpuCompositor(context, renderFormat), ownsContext: false, ownsCompositor: true);
    }

    public UIElement Root => _root;

    public object PresentationSource => _source;

    public ProGpuWpfCompositionTarget Target => _target;

    /// <summary>Whether the next tick should render: something changed since the last <see cref="Render"/>.</summary>
    public bool NeedsRender => _needsRender;

    /// <summary>Forces the next tick to render (a new surface, a lost swap chain).</summary>
    public void InvalidateRender() => _needsRender = true;

    /// <summary>Sizes the source to the surface in pixels; <paramref name="scale"/> is points-to-pixels.</summary>
    public void Resize(uint pixelWidth, uint pixelHeight, double scale)
    {
        pixelWidth = Math.Max(1, pixelWidth);
        pixelHeight = Math.Max(1, pixelHeight);
        // Called every tick by the platform hosts: only a real change re-lays out and renders.
        if (pixelWidth == _pixelWidth && pixelHeight == _pixelHeight && scale == _deviceScale)
            return;
        _pixelWidth = pixelWidth;
        _pixelHeight = pixelHeight;
        _deviceScale = scale;
        _scale.ScaleX = _scale.ScaleY = scale;
        _source.SetDeviceScale(1, 1);
        _source.SetClientSize(_pixelWidth, _pixelHeight);
        // The occluded rect is in the window's units, so it follows the size.
        ApplyInsets();
    }

    private Thickness _safeArea;
    private double _inputPaneHeight;

    /// <summary>
    /// The system areas (status bar, home indicator, cutouts) in points, like UIKit's safe-area insets. Content is kept out
    /// of them unless a window opts out (<see cref="PlatformInsets.AppliesSafeAreaProperty"/>); every window can read them
    /// (<see cref="PlatformInsets.SafeAreaInsetsProperty"/>).
    /// </summary>
    public void SetSafeArea(double left, double top, double right, double bottom)
    {
        var safeArea = new Thickness(left, top, right, bottom);
        if (_safeArea == safeArea)
            return;
        _safeArea = safeArea;
        ApplyInsets();
    }

    /// <summary>
    /// The height of the soft keyboard (or another input pane) over the bottom of the surface, in points; 0 when hidden.
    /// The layout area shrinks by it unless a window opts out (<see cref="PlatformInsets.AvoidsInputPaneProperty"/>).
    /// </summary>
    public void SetInputPane(double occludedHeight)
    {
        occludedHeight = Math.Max(0, occludedHeight);
        if (_inputPaneHeight == occludedHeight)
            return;
        _inputPaneHeight = occludedHeight;
        ApplyInsets();
    }

    private void ApplyInsets()
    {
        _scaled.Padding = PaddingFor(null);
        foreach (Window window in _windows)
            PublishInsets(window);
        LayOutWindow();
        _needsRender = true;
    }

    private void PublishInsets(Window window)
    {
        window.SetValue(PlatformInsets.SafeAreaInsetsPropertyKey, _safeArea);
        double scale = _deviceScale <= 0 ? 1 : _deviceScale;
        double width = _pixelWidth / scale, height = _pixelHeight / scale;
        window.SetValue(PlatformInsets.InputPaneOccludedRectPropertyKey,
            _inputPaneHeight > 0 ? new Rect(0, Math.Max(0, height - _inputPaneHeight), width, Math.Min(height, _inputPaneHeight)) : Rect.Empty);
    }

    // What the host keeps clear for a window (or the plain content when null): the safe area unless the window opted out,
    // and at the bottom the input pane unless it opted out of that.
    private Thickness PaddingFor(Window? window)
    {
        bool safe = window == null || PlatformInsets.GetAppliesSafeArea(window);
        bool avoid = window == null || PlatformInsets.GetAvoidsInputPane(window);
        Thickness padding = safe ? _safeArea : default;
        if (avoid && _inputPaneHeight > 0)
            padding.Bottom = Math.Max(padding.Bottom, _inputPaneHeight);
        return padding;
    }

    // A window changed one of its PlatformInsets opt-outs.
    internal void OnInsetsPreferenceChanged(Window window)
    {
        if (_windows.Contains(window))
            LayOutWindow();
    }

    // ---- Window mode -------------------------------------------------------------------------------------------------
    // A Window must be the root of its tree, so it becomes the source's root visual. Its template root (the Border every
    // theme's Window template starts with) carries the device scale, as _scaled does for a plain element: the root itself
    // stays untransformed, so pixel input hit-tests correctly. The safe area becomes the window's BorderThickness, painted
    // with its Background, in points (inside the scale).
    private readonly List<Window> _windows = new();

    /// <summary>
    /// Whether the system bars (status bar, home indicator, Android navigation bar) over the page should use dark icons:
    /// true when the background under them (the active window's, else the content's) is a light solid colour.
    /// The platform head applies it (Android <c>WindowInsetsController</c> light bars, iOS <c>UIStatusBarStyle.DarkContent</c>).
    /// </summary>
    public bool PrefersDarkSystemBarIcons
    {
        get
        {
            Brush? background = ActiveWindow?.Background ?? _root.Background;
            if (background is not SolidColorBrush { Color: var c })
                return false;
            // Relative luminance (sRGB weights, no gamma: good enough to pick black or white icons).
            return (0.2126 * c.R + 0.7152 * c.G + 0.0722 * c.B) / 255.0 > 0.5;
        }
    }

    /// <summary>The window on the surface, if this host shows windows.</summary>
    public Window? ActiveWindow => _windows.Count == 0 ? null : _windows[^1];

    /// <summary>
    /// Raises <see cref="PlatformNavigation.BackRequestedEvent"/> for the platform's back gesture, from the focused element
    /// of the window on top (else its content, else the window), bubbling. Returns true when a handler marked it handled: the window
    /// then stays open. Otherwise the head closes the window (<see cref="RequestClose"/>).
    /// </summary>
    public bool RequestBack()
    {
        if (ActiveWindow is not { } window)
            return false;
        UIElement target = System.Windows.Input.Keyboard.FocusedElement is UIElement focused &&
            ReferenceEquals(Window.GetWindow(focused), window) ? focused
            // Bubbling goes up only: with nothing focused, start at the page so handlers on it and on the window both run.
            : window.Content as UIElement ?? window;
        var args = new RoutedEventArgs(PlatformNavigation.BackRequestedEvent, target);
        target.RaiseEvent(args);
        _needsRender = true;
        return args.Handled;
    }

    /// <summary>
    /// Asks the window on the surface to close, as the platform's back gesture would: WPF raises <c>Closing</c> (which can
    /// cancel) and then <c>Closed</c>. Returns true when the window closed (or there was none), false when it was canceled.
    /// </summary>
    public bool RequestClose()
    {
        if (ActiveWindow is not { } window)
            return true;
        _input.TryCloseWindow(window, out PortableWindowCloseResult result);
        return result != PortableWindowCloseResult.Canceled;
    }

    /// <summary>
    /// The platform is ending the app (activity destroyed, scene disconnected): closes every window, top first, through
    /// WPF's own close (Closing, Closed), then shuts the application down. A Closing handler cannot keep the app alive here.
    /// </summary>
    public void CloseAll()
    {
        for (int i = _windows.Count - 1; i >= 0; i--)
        {
            if (i < _windows.Count)
                _windows[i].Close();
        }
        System.Windows.Application.Current?.Shutdown();
        PumpDispatcher();
    }

    private PortableWindowActivationCallbacks CreateWindowCallbacks() => new(
        activate: window => window as Window,
        show: activation => ShowWindow((Window)activation),
        hide: activation => RemoveWindow((Window)activation),
        close: activation => RemoveWindow((Window)activation),
        dispose: activation => RemoveWindow((Window)activation),
        // A phone has no window frame, position or title bar: those requests are accepted and ignored.
        setTitle: static (_, _) => { },
        setClientSize: static (_, _, _) => { },
        setPosition: static (_, _, _) => { },
        setTopmost: static (_, _) => { },
        setWindowState: static (_, _) => { },
        setWindowBorder: static (_, _, _) => { },
        requestActivation: static _ => true,
        setIcon: static (_, _) => { })
    {
        RunDialog = RunDialog,
        // The dialog's window is already off the surface when WPF releases it: nothing native to wait for.
        ReleaseDialog = static (_, release) => release(),
    };

    // A window shown over another one that asks for its own size (an Owner, a Width or Height, SizeToContent) floats: it is
    // drawn as a centred card over a dimmed picture of the window below (a VisualBrush), and only the card takes input, as a
    // modal dialog would. Every other window fills the screen. The requested size is remembered before the host makes the
    // window full screen (its root is the source's root, so it always spans the surface).
    private sealed record FloatingWindow(double Width, double Height, SizeToContent SizeToContent, ControlTemplate? Template);
    private readonly Dictionary<Window, FloatingWindow> _floating = new();
    private readonly Dictionary<Window, ControlTemplate> _floatingTemplates = new();

    /// <summary>Whether <paramref name="window"/> is drawn as a centred card over the window below it.</summary>
    public bool IsFloating(Window window) => _floating.ContainsKey(window);

    private void ShowWindow(Window window)
    {
        if (!_windows.Contains(window) && _windows.Count > 0 && !_floating.ContainsKey(window) &&
            (window.Owner != null || !double.IsNaN(window.Width) || !double.IsNaN(window.Height) ||
             window.SizeToContent != SizeToContent.Manual))
        {
            _floating[window] = new FloatingWindow(window.Width, window.Height, window.SizeToContent, window.Template);
            window.SizeToContent = SizeToContent.Manual;
        }
        _windows.Remove(window);
        _windows.Add(window);
        PublishInsets(window);
        AttachActiveWindow();
    }

    private void RemoveWindow(Window window)
    {
        if (!_windows.Remove(window))
            return;
        _floatingTemplates.Remove(window);
        if (_floating.Remove(window, out FloatingWindow? floating))
        {
            window.Template = floating.Template;
            window.Width = floating.Width;
            window.Height = floating.Height;
            window.SizeToContent = floating.SizeToContent;
        }
        else if (window.Template != null && VisualTreeHelper.GetChildrenCount(window) > 0 &&
            VisualTreeHelper.GetChild(window, 0) is FrameworkElement templateRoot)
            templateRoot.ClearValue(FrameworkElement.LayoutTransformProperty);
        AttachActiveWindow();
    }

    private void AttachActiveWindow()
    {
        object root = (object?)ActiveWindow ?? _root;
        if (!ReferenceEquals(_source.RootVisual, root))
            _source.RootVisual = root;
        LayOutWindow();
        UpdateActivation();
        _needsRender = true;
    }

    private bool _appActive;
    private Window? _activatedWindow;

    /// <summary>
    /// The platform's foreground state (iOS scene active, Android activity resumed). While the app is active the window on
    /// top of the surface is the active WPF window (<see cref="Window.IsActive"/>, <c>Activated</c>) and <see cref="Application.Activated"/> is
    /// raised; when the app is interrupted (another app, the app switcher, a system alert) both are deactivated.
    /// </summary>
    public void SetActive(bool active)
    {
        _appActive = active;
        // Application.Activated comes before the window's Activated, and Deactivated after it, as on Win32.
        if (active)
            _input.TrySetApplicationActivationState(true);
        UpdateActivation();
        if (!active)
            _input.TrySetApplicationActivationState(false);
        PumpDispatcher();
    }

    private void UpdateActivation()
    {
        Window? target = _appActive ? ActiveWindow : null;
        if (ReferenceEquals(target, _activatedWindow))
            return;
        if (_activatedWindow is { } previous &&
            !(_input.TryIsWindowDisposed(previous, out bool disposed) && disposed))
            _input.TrySetActivationState(previous, false);
        _activatedWindow = target;
        if (target != null)
            _input.TrySetActivationState(target, true);
    }

    private void LayOutWindow()
    {
        if (ActiveWindow is not { } window)
            return;
        window.Width = _pixelWidth;
        window.Height = _pixelHeight;
        if (_floating.TryGetValue(window, out FloatingWindow? floating))
        {
            LayOutFloatingWindow(window, floating);
            _needsRender = true;
            return;
        }
        window.ApplyTemplate();
        if (VisualTreeHelper.GetChildrenCount(window) > 0 && VisualTreeHelper.GetChild(window, 0) is FrameworkElement templateRoot)
            templateRoot.LayoutTransform = _scale;
        window.BorderThickness = PaddingFor(window);
        if (window.BorderBrush != window.Background)
            window.SetBinding(Control.BorderBrushProperty, new System.Windows.Data.Binding(nameof(Window.Background)) { Source = window });
        _needsRender = true;
    }

    // Grid (the dimmed window below, full surface, device scale like a full-screen window's template root)
    //   Border card (the window's Background, centred, the requested size within the safe area)
    //     AdornerDecorator > ContentPresenter (the window's Content)
    // The scale sits on the root, as on a full-screen window (a nested LayoutTransform rendered off-screen before LibreWPF
    // replayed a visual's transform inside its offset).
    private void LayOutFloatingWindow(Window window, FloatingWindow floating)
    {
        int index = _windows.IndexOf(window);
        Window? below = index > 0 ? _windows[index - 1] : null;
        double scale = _deviceScale <= 0 ? 1 : _deviceScale;
        Thickness safe = PaddingFor(window);
        double maxWidth = Math.Max(1, _pixelWidth / scale - safe.Left - safe.Right - 32);
        double maxHeight = Math.Max(1, _pixelHeight / scale - safe.Top - safe.Bottom - 32);
        // Centred in what the safe area and the keyboard leave, 16 from their edges.
        var margin = new Thickness(safe.Left + 16, safe.Top + 16, safe.Right + 16, safe.Bottom + 16);

        var backdrop = new DrawingGroup();
        if (below != null)
            backdrop.Children.Add(new GeometryDrawing(new VisualBrush(below) { Stretch = Stretch.Fill }, null,
                new RectangleGeometry(new Rect(0, 0, _pixelWidth, _pixelHeight))));
        backdrop.Children.Add(new GeometryDrawing(new SolidColorBrush(System.Windows.Media.Color.FromArgb(0x66, 0, 0, 0)), null,
            new RectangleGeometry(new Rect(0, 0, _pixelWidth, _pixelHeight))));

        // Re-layout (a keyboard, a rotation, new insets) keeps the card's template: a new one would rebuild the window's
        // visual tree and take keyboard focus away from the element being typed into.
        if (_floatingTemplates.TryGetValue(window, out ControlTemplate? existing) && ReferenceEquals(window.Template, existing) &&
            VisualTreeHelper.GetChildrenCount(window) > 0 && VisualTreeHelper.GetChild(window, 0) is Grid { Children.Count: > 0 } grid &&
            grid.Children[0] is Border built)
        {
            // The backdrop holds the window below and the surface size: refresh it, the template stays.
            grid.Background = new DrawingBrush(backdrop) { Stretch = Stretch.Fill };
            built.Margin = margin;
            built.MaxWidth = maxWidth;
            built.MaxHeight = maxHeight;
            if (!double.IsNaN(floating.Width) && floating.SizeToContent is SizeToContent.Manual or SizeToContent.Height)
                built.Width = Math.Min(floating.Width, maxWidth);
            if (!double.IsNaN(floating.Height) && floating.SizeToContent is SizeToContent.Manual or SizeToContent.Width)
                built.Height = Math.Min(floating.Height, maxHeight);
            return;
        }

        var root = new FrameworkElementFactory(typeof(Grid));
        root.SetValue(Panel.BackgroundProperty, new DrawingBrush(backdrop) { Stretch = Stretch.Fill });
        root.SetValue(FrameworkElement.LayoutTransformProperty, _scale);
        var card = new FrameworkElementFactory(typeof(Border));
        card.SetValue(Border.BackgroundProperty, new TemplateBindingExtension(Control.BackgroundProperty));
        card.SetValue(Border.CornerRadiusProperty, new CornerRadius(8));
        card.SetValue(FrameworkElement.HorizontalAlignmentProperty, HorizontalAlignment.Center);
        card.SetValue(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Center);
        card.SetValue(FrameworkElement.MarginProperty, margin);
        card.SetValue(FrameworkElement.MaxWidthProperty, maxWidth);
        card.SetValue(FrameworkElement.MaxHeightProperty, maxHeight);
        if (!double.IsNaN(floating.Width) && floating.SizeToContent is SizeToContent.Manual or SizeToContent.Height)
            card.SetValue(FrameworkElement.WidthProperty, Math.Min(floating.Width, maxWidth));
        if (!double.IsNaN(floating.Height) && floating.SizeToContent is SizeToContent.Manual or SizeToContent.Width)
            card.SetValue(FrameworkElement.HeightProperty, Math.Min(floating.Height, maxHeight));
        var adorner = new FrameworkElementFactory(typeof(System.Windows.Documents.AdornerDecorator));
        adorner.AppendChild(new FrameworkElementFactory(typeof(ContentPresenter)));
        card.AppendChild(adorner);
        root.AppendChild(card);
        var template = new ControlTemplate(typeof(Window)) { VisualTree = root };
        _floatingTemplates[window] = template;
        window.Template = template;
        window.ApplyTemplate();
    }

    // ShowDialog blocks until the dialog ends, but the platform owns the event loop. On iOS the host runs the main run loop
    // nested (UIKit's own modal pattern): the display link keeps pumping WPF and rendering, touches keep arriving. Android has
    // no public way to nest its looper, so ShowDialog is refused there; show the window (it floats) and react to Closed.
    private static void RunDialog(object activation, Func<bool> keepRunning)
    {
        if (!OperatingSystem.IsIOS())
            throw new PlatformNotSupportedException(
                "Window.ShowDialog cannot block on this platform (its looper cannot run nested). Call Show() and handle Closed instead.");
        while (keepRunning())
            CFRunLoopRunInMode(s_defaultRunLoopMode.Value, 0.05, 1);
    }

    private static readonly Lazy<nint> s_defaultRunLoopMode = new(static () =>
    {
        nint coreFoundation = System.Runtime.InteropServices.NativeLibrary.Load(
            "/System/Library/Frameworks/CoreFoundation.framework/CoreFoundation");
        return System.Runtime.InteropServices.Marshal.ReadIntPtr(
            System.Runtime.InteropServices.NativeLibrary.GetExport(coreFoundation, "kCFRunLoopDefaultMode"));
    });

    [System.Runtime.InteropServices.DllImport("/System/Library/Frameworks/CoreFoundation.framework/CoreFoundation")]
    private static extern int CFRunLoopRunInMode(nint mode, double seconds, byte returnAfterSourceHandled);

    /// <summary>Runs the WPF work that is due (input, data binding, layout, render callbacks) without blocking.</summary>
    public static void PumpDispatcher()
    {
        var frame = new DispatcherFrame();
        Dispatcher.CurrentDispatcher.BeginInvoke(DispatcherPriority.Background, () => frame.Continue = false);
        Dispatcher.PushFrame(frame);
    }

    /// <summary>Replays the visual tree and renders it into <paramref name="targetView"/> (a surface or offscreen texture).</summary>
    public void Render(TextureView* targetView)
    {
        _needsRender = false;
        UIElement root = (UIElement?)ActiveWindow ?? _root;
        root.UpdateLayout();
        // A style change (a theme dictionary swapped for dark mode, a new implicit Window style) re-templates the window and
        // drops the scale on its template root: put the host's layout back before drawing.
        if (ActiveWindow is { } window && !_floating.ContainsKey(window) && !HasHostLayout(window))
        {
            LayOutWindow();
            root.UpdateLayout();
        }
        _target.ReplayVisualSubtree(root, _pixelWidth, _pixelHeight);
        _target.Render(_pixelWidth, _pixelHeight, _pixelWidth, _pixelHeight, 1f, targetView);
    }

    private bool HasHostLayout(Window window) =>
        window.BorderThickness == PaddingFor(window) &&
        (VisualTreeHelper.GetChildrenCount(window) == 0 ||
         VisualTreeHelper.GetChild(window, 0) is not FrameworkElement templateRoot ||
         ReferenceEquals(templateRoot.LayoutTransform, _scale));

    // ---- Text input --------------------------------------------------------------------------------------------------
    // The platform keyboard (iOS UIKeyInput, Android InputConnection) types into the focused WPF element through the same
    // portable key and text events as a desktop keyboard. The host only says when an editable element has keyboard focus.

    private IInputElement? _textTarget;

    /// <summary>What the platform keyboard should look like; null when no editable element has keyboard focus.</summary>
    public TextInputOptions? TextInput { get; private set; }

    /// <summary>
    /// Re-reads the keyboard focus after the dispatcher ran. Returns true when the editable target changed (gained, lost or
    /// moved to another element): the head then shows, reconfigures or hides its keyboard. Only a change is reported, so a
    /// keyboard the user dismissed stays down until focus moves.
    /// </summary>
    public bool UpdateTextInput()
    {
        IInputElement? focused = System.Windows.Input.Keyboard.FocusedElement;
        TextInputOptions? options = focused switch
        {
            System.Windows.Controls.Primitives.TextBoxBase { IsEnabled: true, IsReadOnly: false } box =>
                new TextInputOptions(false, box.AcceptsReturn, ScopeOf(box)),
            PasswordBox { IsEnabled: true } => new TextInputOptions(true, false, TextInputScope.Text),
            _ => null,
        };
        IInputElement? target = options == null ? null : focused;
        if (ReferenceEquals(target, _textTarget))
            return false;
        _textTarget = target;
        TextInput = options;
        return true;
    }

    private static TextInputScope ScopeOf(DependencyObject element)
    {
        if (System.Windows.Input.InputMethod.GetInputScope(element) is not { Names.Count: > 0 } scope ||
            scope.Names[0] is not System.Windows.Input.InputScopeName name)
            return TextInputScope.Text;
        return name.NameValue switch
        {
            System.Windows.Input.InputScopeNameValue.Number or System.Windows.Input.InputScopeNameValue.Digits or
                System.Windows.Input.InputScopeNameValue.NumberFullWidth => TextInputScope.Number,
            System.Windows.Input.InputScopeNameValue.TelephoneNumber or
                System.Windows.Input.InputScopeNameValue.TelephoneLocalNumber => TextInputScope.Phone,
            System.Windows.Input.InputScopeNameValue.EmailSmtpAddress or
                System.Windows.Input.InputScopeNameValue.EmailUserName => TextInputScope.Email,
            System.Windows.Input.InputScopeNameValue.Url => TextInputScope.Url,
            _ => TextInputScope.Text,
        };
    }

    /// <summary>Types <paramref name="text"/> into the focused element; a line break is the Enter key.</summary>
    public void InsertText(string text)
    {
        for (int i = 0; i < text.Length; i++)
        {
            char c = text[i];
            if (c == '\n' && i > 0 && text[i - 1] == '\r')
                continue;
            if (c is '\n' or '\r')
                SendKey("Enter");
            else
                Send(new PortableWindowInputEvent(KindTextInput, character: c));
        }
    }

    /// <summary>
    /// Replaces the <paramref name="count"/> characters before the caret with <paramref name="text"/>: an input method
    /// updating the text it is composing (iOS marked text, Android composing text) or committing its final text.
    /// </summary>
    public void ReplaceBeforeCaret(int count, string text)
    {
        for (int i = 0; i < count; i++)
            SendKey("Back");
        InsertText(text);
    }

    /// <summary>
    /// The input method changed the text it is composing, which ends at the caret, from <paramref name="oldText"/> to
    /// <paramref name="newText"/>: retypes only what follows their common prefix.
    /// </summary>
    public void ReplaceComposition(string oldText, string newText)
    {
        int same = 0;
        while (same < oldText.Length && same < newText.Length && oldText[same] == newText[same])
            same++;
        ReplaceBeforeCaret(oldText.Length - same, newText[same..]);
    }

    /// <summary>
    /// Where the caret of the focused editable element is, in surface pixels (the input method's candidate window goes
    /// next to it); the element's bounds when it has no caret position; null without an editable element.
    /// </summary>
    public Rect? TextInputCaretRect()
    {
        if (_textTarget is not Visual visual)
            return null;
        Rect local = visual is TextBox box && box.GetRectFromCharacterIndex(box.CaretIndex) is { IsEmpty: false } caret
            ? caret
            : new Rect(((UIElement)visual).RenderSize);
        DependencyObject top = visual;
        while (VisualTreeHelper.GetParent(top) is { } parent)
            top = parent;
        try
        {
            return ReferenceEquals(top, visual) ? local : visual.TransformToAncestor((Visual)top).TransformBounds(local);
        }
        catch (InvalidOperationException)
        {
            return null;
        }
    }

    /// <summary>The keyboard's delete key: removes the selection or the character before the caret.</summary>
    public void DeleteBackward() => SendKey("Back");

    /// <summary>Presses and releases a WPF <see cref="System.Windows.Input.Key"/> by name ("Enter", "Left", "Delete", ...).</summary>
    public void SendKey(string key)
    {
        Send(new PortableWindowInputEvent(KindKeyDown, key: key));
        Send(new PortableWindowInputEvent(KindKeyUp, key: key));
    }

    private bool Send(PortableWindowInputEvent input)
    {
        _needsRender = true;
        return _input.TryProcessPresentationSourceInputEvent(_source, input);
    }

    public bool PointerDown(double x, double y) => Send(KindMouseMove, x, y, 0) | Send(KindMouseDown, x, y, ButtonLeft);

    public bool PointerMove(double x, double y) => Send(KindMouseMove, x, y, 0);

    public bool PointerUp(double x, double y) => Send(KindMouseUp, x, y, ButtonLeft);

    public bool PointerLeave() => Send(KindMouseLeave, 0, 0, 0);

    private bool Send(int kind, double x, double y, int button)
    {
        _needsRender = true;
        return _input.TryProcessPresentationSourceInputEvent(_source, new PortableWindowInputEvent(kind, x: x, y: y, button: button));
    }

    public void Dispose()
    {
        _target.Dispose();
        _source.Dispose();
    }
}

/// <summary>The platform's navigation gestures, as routed events on WPF elements.</summary>
public static class PlatformNavigation
{
    /// <summary>
    /// The platform's back gesture or button (Android). Bubbles from the focused element of the window on top (its content
    /// when nothing is focused) up to the window. Mark it handled to stay on the window (close a panel, go back a page); unhandled, the window closes as
    /// before (Closing can still cancel), and the app ends when no window is left.
    /// </summary>
    public static readonly RoutedEvent BackRequestedEvent = EventManager.RegisterRoutedEvent(
        "BackRequested", RoutingStrategy.Bubble, typeof(RoutedEventHandler), typeof(PlatformNavigation));

    public static void AddBackRequestedHandler(UIElement element, RoutedEventHandler handler) =>
        element.AddHandler(BackRequestedEvent, handler);

    public static void RemoveBackRequestedHandler(UIElement element, RoutedEventHandler handler) =>
        element.RemoveHandler(BackRequestedEvent, handler);
}

/// <summary>
/// The phone's light or dark appearance and text size. The host reports the appearance to WPF as the system theme, so
/// <c>Application.ThemeMode = ThemeMode.System</c> (Fluent) follows it; an app with its own theme dictionaries reads
/// <see cref="IsDark"/> and handles <see cref="Changed"/> (raised on the UI thread). The text size is not applied by
/// the host (WPF font sizes are absolute): an app that wants to follow it multiplies its font sizes by
/// <see cref="FontScale"/>.
/// </summary>
public static class PlatformTheme
{
    private static readonly Source s_source = new();
    private static IDisposable? s_registration;

    /// <summary>Whether the system appearance is dark.</summary>
    public static bool IsDark { get; private set; }

    /// <summary>
    /// The user's text size relative to the default, 1.0 at the default size (Android font scale; iOS Dynamic Type,
    /// as the scaling of the 17-point body text).
    /// </summary>
    public static double FontScale { get; private set; } = 1.0;

    /// <summary>The system appearance or <see cref="FontScale"/> changed.</summary>
    public static event EventHandler? Changed;

    internal static void Register() => s_registration ??= PortableWpfServiceRegistry.RegisterSystemThemeSource(s_source);

    // Called by the platform head at start and on every appearance change; repeated values raise nothing.
    internal static void Set(bool isDark, bool known = true)
    {
        if (s_source.Known && known && IsDark == isDark)
            return;
        IsDark = isDark;
        s_source.Known = known;
        s_source.Raise();
        Changed?.Invoke(null, EventArgs.Empty);
    }

    // Called by the platform head at start and on every text size change; repeated values raise nothing.
    internal static void SetFontScale(double scale)
    {
        if (!(scale > 0) || Math.Abs(scale - FontScale) < 0.001)
            return;
        FontScale = scale;
        Changed?.Invoke(null, EventArgs.Empty);
    }

    private sealed class Source : IPortableSystemThemeSource
    {
        public bool Known;

        public PortableWpfServiceKey ServiceKey => PortableWpfServiceKey.PresentationFramework;

        public bool TryGetSystemTheme(out PortableSystemTheme theme)
        {
            theme = !Known ? PortableSystemTheme.Unknown : IsDark ? PortableSystemTheme.Dark : PortableSystemTheme.Light;
            return Known;
        }

        public event EventHandler? SystemThemeChanged;

        public void Raise() => SystemThemeChanged?.Invoke(this, EventArgs.Empty);
    }
}

/// <summary>
/// Where the platform overlaps a window on a phone: the system areas (status bar, home indicator, cutouts, navigation bar)
/// and the soft keyboard. The host sets the read-only values on every window it shows, in device-independent units of
/// the window; it keeps the window's content clear of both unless the window opts out, for example to draw edge to edge
/// and pad its own content with <see cref="GetSafeAreaInsets"/>.
/// </summary>
public static class PlatformInsets
{
    internal static LibreWpfSurfaceHost? Host;

    internal static readonly DependencyPropertyKey SafeAreaInsetsPropertyKey = DependencyProperty.RegisterAttachedReadOnly(
        "SafeAreaInsets", typeof(Thickness), typeof(PlatformInsets), new PropertyMetadata(default(Thickness)));

    /// <summary>The system areas over the window's edges. Read-only; set by the host.</summary>
    public static readonly DependencyProperty SafeAreaInsetsProperty = SafeAreaInsetsPropertyKey.DependencyProperty;

    public static Thickness GetSafeAreaInsets(Window window) => (Thickness)window.GetValue(SafeAreaInsetsProperty);

    internal static readonly DependencyPropertyKey InputPaneOccludedRectPropertyKey = DependencyProperty.RegisterAttachedReadOnly(
        "InputPaneOccludedRect", typeof(Rect), typeof(PlatformInsets), new PropertyMetadata(Rect.Empty));

    /// <summary>The part of the window the soft keyboard covers; <see cref="Rect.Empty"/> when it is hidden. Read-only; set by the host.</summary>
    public static readonly DependencyProperty InputPaneOccludedRectProperty = InputPaneOccludedRectPropertyKey.DependencyProperty;

    public static Rect GetInputPaneOccludedRect(Window window) => (Rect)window.GetValue(InputPaneOccludedRectProperty);

    /// <summary>Whether the host keeps the window's content out of the safe area (default true). False draws edge to edge.</summary>
    public static readonly DependencyProperty AppliesSafeAreaProperty = DependencyProperty.RegisterAttached(
        "AppliesSafeArea", typeof(bool), typeof(PlatformInsets), new PropertyMetadata(true, OnPreferenceChanged));

    public static bool GetAppliesSafeArea(Window window) => (bool)window.GetValue(AppliesSafeAreaProperty);

    public static void SetAppliesSafeArea(Window window, bool value) => window.SetValue(AppliesSafeAreaProperty, value);

    /// <summary>Whether the host shrinks the window's layout area above the soft keyboard (default true).</summary>
    public static readonly DependencyProperty AvoidsInputPaneProperty = DependencyProperty.RegisterAttached(
        "AvoidsInputPane", typeof(bool), typeof(PlatformInsets), new PropertyMetadata(true, OnPreferenceChanged));

    public static bool GetAvoidsInputPane(Window window) => (bool)window.GetValue(AvoidsInputPaneProperty);

    public static void SetAvoidsInputPane(Window window, bool value) => window.SetValue(AvoidsInputPaneProperty, value);

    private static void OnPreferenceChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is Window window)
            Host?.OnInsetsPreferenceChanged(window);
    }
}

/// <summary>
/// The phone app's background state, raised by the LibreWPF.Sdk entry points (iOS scene, Android activity). WPF itself has
/// no such notion: <see cref="Window.Activated"/> and <see cref="Window.Deactivated"/> follow interruptions, these events
/// follow the app leaving and coming back to the screen. They also carry the links the app is opened with and the
/// system's low-memory warnings.
/// </summary>
public static class AppLifecycle
{
    /// <summary>Whether the app is in the background (not on screen).</summary>
    public static bool IsInBackground { get; private set; }

    /// <summary>
    /// The app left the screen. Save state here, synchronously: the system may end the process at any time afterwards
    /// without another callback (iOS gives the app a few seconds; Android may kill a stopped process). Frames are paused,
    /// so work posted to the dispatcher from here runs when the app comes back, if at all.
    /// </summary>
    public static event EventHandler? EnteredBackground;

    /// <summary>The app is coming back to the screen; frames resume right after.</summary>
    public static event EventHandler? LeavingBackground;

    internal static void RaiseEnteredBackground()
    {
        if (IsInBackground) return;
        IsInBackground = true;
        EnteredBackground?.Invoke(null, EventArgs.Empty);
        LibreWpfSurfaceHost.PumpDispatcher();
    }

    internal static void RaiseLeavingBackground()
    {
        if (!IsInBackground) return;
        IsInBackground = false;
        LeavingBackground?.Invoke(null, EventArgs.Empty);
    }

    /// <summary>
    /// The link (custom scheme or app link) that started the app, if any; set before <c>Application.Startup</c>, so
    /// <c>OnStartup</c> can open the right page. The app declares the schemes it handles (iOS <c>CFBundleURLTypes</c>,
    /// Android an <c>[IntentFilter]</c> on its partial <c>LibreWPF.Hosting.LibreWpfActivity</c>).
    /// </summary>
    public static Uri? LaunchUri { get; private set; }

    /// <summary>A link opened the app while it was already running (it may be coming back from the background).</summary>
    public static event EventHandler<UriActivatedEventArgs>? UriActivated;

    /// <summary>
    /// The system is short of memory (iOS memory warning, Android <c>onTrimMemory</c> at a running-low level or
    /// <c>onLowMemory</c>): drop caches and anything that can be rebuilt, or the process may be ended.
    /// </summary>
    public static event EventHandler? MemoryPressure;

    // Before Run: the cold-start link. After: a warm one.
    internal static void SetLaunchUri(Uri uri) => LaunchUri = uri;

    internal static void RaiseUriActivated(Uri uri)
    {
        UriActivated?.Invoke(null, new UriActivatedEventArgs(uri));
        LibreWpfSurfaceHost.PumpDispatcher();
    }

    internal static void RaiseMemoryPressure()
    {
        MemoryPressure?.Invoke(null, EventArgs.Empty);
        LibreWpfSurfaceHost.PumpDispatcher();
    }

    internal static bool TryParseUri(string? text, out Uri uri) => Uri.TryCreate(text, UriKind.Absolute, out uri!);
}

/// <summary>The link an <see cref="AppLifecycle.UriActivated"/> carries.</summary>
public sealed class UriActivatedEventArgs(Uri uri) : EventArgs
{
    public Uri Uri { get; } = uri;
}
