using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using ProGPU.Backend;
using ProGPU.Wpf.Interop;

namespace System.Windows.Media.ProGPU.Platform;

public interface IWpfPlatformServices
{
    IWpfClipboard Clipboard { get; }

    IWpfColorDialogService ColorDialogs { get; }

    IWpfCursorService Cursors { get; }

    IWpfDispatcherService Dispatcher { get; }

    IWpfDragDropService DragDrop { get; }

    IWpfFileDialogService FileDialogs { get; }

    IWpfFontDialogService FontDialogs { get; }

    IWpfInputService Input { get; }

    IWpfLauncher Launcher { get; }

    IWpfMessageBoxService MessageBoxes { get; }

    IWpfMonitorService Monitors { get; }

    IWpfTimerService Timers { get; }

    IWpfWindowDecorationService WindowDecorations { get; }

    IWpfWindowEventService WindowEvents { get; }
}

public interface IWpfClipboard
{
    ValueTask<string?> GetTextAsync(CancellationToken cancellationToken = default);

    ValueTask SetTextAsync(string? text, CancellationToken cancellationToken = default);
}

public interface IWpfColorDialogService
{
    int? Show(WpfColorDialogOptions options);
}

public interface IWpfCursorService
{
    bool SetCursor(object inputSource, WpfCursor cursor);
}

public interface IWpfDispatcherService
{
    event EventHandler? WorkAvailable;

    bool CheckAccess();

    IWpfDispatcherOperation Post(Action callback, WpfDispatcherPriority priority = WpfDispatcherPriority.Normal);

    bool ProcessPending();
}

public interface IWpfDispatcherOperation : IDisposable
{
    WpfDispatcherPriority Priority { get; }

    bool IsCanceled { get; }

    bool IsCompleted { get; }

    bool Cancel();
}

public interface IWpfDragDropService
{
    event EventHandler<WpfDragDropEventArgs>? DragDropReceived;

    IDisposable Attach(object window);
}

public interface IWpfFileDialogService
{
    ValueTask<string?> OpenFileAsync(WpfFileDialogOptions options, CancellationToken cancellationToken = default);

    async ValueTask<string[]?> OpenFilesAsync(
        WpfFileDialogOptions options,
        CancellationToken cancellationToken = default)
    {
        string? selectedPath = await OpenFileAsync(options, cancellationToken).ConfigureAwait(false);
        return selectedPath == null ? null : [selectedPath];
    }

    ValueTask<string?> SaveFileAsync(WpfFileDialogOptions options, CancellationToken cancellationToken = default);

    ValueTask<string?> PickFolderAsync(CancellationToken cancellationToken = default);

    async ValueTask<string[]?> PickFoldersAsync(
        WpfFileDialogOptions options,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(options);
        string? selectedPath = await PickFolderAsync(cancellationToken).ConfigureAwait(false);
        return selectedPath == null ? null : [selectedPath];
    }
}

public interface IWpfFontDialogService
{
    WpfFontDialogResult? Show(WpfFontDialogOptions options);
}

public interface IWpfLauncher
{
    ValueTask OpenUriAsync(Uri uri, CancellationToken cancellationToken = default);

    ValueTask OpenFileAsync(string path, CancellationToken cancellationToken = default);
}

public interface IWpfMessageBoxService
{
    string Show(WpfMessageBoxOptions options);
}

public interface IWpfInputService
{
    event EventHandler<WpfInputEventArgs>? InputReceived;

    IDisposable Attach(object window);
}

public interface IWpfMonitorService
{
    IReadOnlyList<WpfMonitorInfo> GetMonitors();

    bool TryGetPointerScreenPosition(out double x, out double y)
    {
        x = y = 0;
        return false;
    }

    /// <summary>
    /// A point inside the screen the platform treats as the current one for a window that opens
    /// without an owner, in the same desktop coordinates as <see cref="GetMonitors"/>. macOS opens
    /// new windows on the screen with focus (<c>NSScreen.main</c>), not where the pointer happens to
    /// be, so a launcher or terminal on another display does not decide where an app appears. False
    /// leaves the pointer rule (WPF's own) in force.
    /// </summary>
    bool TryGetFocusedScreenPosition(out double x, out double y)
    {
        x = y = 0;
        return false;
    }
}

public interface IWpfTimerService
{
    IWpfTimer CreateTimer(TimeSpan interval, Action callback, bool isRepeating = true);
}

public interface IWpfTimer : IDisposable
{
    TimeSpan Interval { get; }

    bool IsEnabled { get; }

    void Start();

    void Stop();
}

public interface IWpfWindowDecorationService
{
    bool TryBeginDragMove(object window);

    bool TryShowSystemMenu(object window, double desktopX, double desktopY)
    {
        return false;
    }

    void TrackDragMoveInput(object window, WpfInputEventArgs input)
    {
    }

    bool TryContinueDragMove(object window, WpfInputEventArgs input)
    {
        return false;
    }

    void EndDragMove(object window)
    {
    }

    bool TryActivate(object window)
    {
        return false;
    }

    /// <summary>
    /// Removes the platform's default rounded *native window* corners for a borderless window.
    /// macOS has rounded every window's corners since Big Sur, including borderless ones, which
    /// shows up on a splash/notification-style window as unwanted rounding. A no-op where the
    /// platform does not round windows or the caller never asks.
    /// </summary>
    void ApplySquareCorners(object window)
    {
    }

    bool TryShowWithoutActivation(object window)
    {
        return false;
    }

    bool TryConfigurePopupOwner(object ownerWindow, object popupWindow)
    {
        return false;
    }

    bool TryPreparePopupOwner(object ownerWindow, object popupWindow)
    {
        return TryConfigurePopupOwner(ownerWindow, popupWindow);
    }

    bool TryShowOwnedPopup(object ownerWindow, object popupWindow, Action showWithoutActivation)
    {
        showWithoutActivation();
        return true;
    }
}

public interface IWpfWindowEventService
{
    event EventHandler<WpfWindowEventArgs>? WindowEventReceived;

    IDisposable Attach(object window);
}

public sealed class WpfFileDialogOptions
{
    public string? Title { get; set; }

    public string? InitialDirectory { get; set; }

    public string? DefaultDirectory { get; set; }

    public string? SuggestedFileName { get; set; }

    /// <summary>The patterns of all file types together, for dialogs without a list of types.</summary>
    public IReadOnlyList<string> FileTypePatterns { get; set; } = Array.Empty<string>();

    /// <summary>The file types as WPF writes them, <c>Text|*.txt|All files|*.*</c>; null for the patterns alone.</summary>
    public string? Filter { get; set; }

    /// <summary>Which type of <see cref="Filter"/> is selected, from 1.</summary>
    public int FilterIndex { get; set; } = 1;

    /// <summary>The extension of a saved file that gets none.</summary>
    public string? DefaultExtension { get; set; }

    public bool AllowMultipleSelection { get; set; }

    /// <summary>The window the dialog belongs to, as the desktop portal of Linux names it; empty for none.</summary>
    internal string ParentWindow { get; set; } = string.Empty;
}

public sealed class WpfMessageBoxOptions
{
    public object? Owner { get; set; }

    /// <summary>
    /// Gets or sets an explicit native owner when the managed <see cref="Owner"/> cannot be
    /// resolved to an active ProGPU window. Win32 and X11 process-backed dialogs can use this
    /// handle for native modal ownership; Cocoa and Wayland process-backed dialogs currently
    /// leave the dialog unparented because their native handles cannot be safely passed to a
    /// separate dialog process.
    /// </summary>
    public NativeWindowHandle OwnerNativeHandle { get; set; } = NativeWindowHandle.Empty;

    public string MessageBoxText { get; set; } = string.Empty;

    public string Caption { get; set; } = string.Empty;

    public string Button { get; set; } = "OK";

    public string Icon { get; set; } = "None";

    public string DefaultResult { get; set; } = "None";

    public string Options { get; set; } = "None";

    public string FallbackResult { get; set; } = "OK";
}

public sealed class WpfColorDialogOptions
{
    public int InitialArgb { get; set; } = unchecked((int)0xFF000000);

    public IReadOnlyList<int> CustomColors { get; set; } = Array.Empty<int>();
}

public sealed class WpfFontDialogOptions
{
    public string FamilyName { get; set; } = "Courier New";

    public float Size { get; set; } = 10f;

    public int Style { get; set; }

    public string Unit { get; set; } = "Point";

    public bool ShowEffects { get; set; } = true;

    public bool ShowColor { get; set; }

    public int MinSize { get; set; }

    public int MaxSize { get; set; }
}

public sealed class WpfFontDialogResult
{
    public WpfFontDialogResult(string familyName, float size, int style, string unit)
    {
        FamilyName = familyName;
        Size = size;
        Style = style;
        Unit = unit;
    }

    public string FamilyName { get; }

    public float Size { get; }

    public int Style { get; }

    public string Unit { get; }
}

public enum WpfCursor
{
    Default,
    Arrow,
    IBeam,
    Crosshair,
    Hand,
    SizeWE,
    SizeNS,
    SizeNWSE,
    SizeNESW,
    SizeAll,
    No,
    Wait,
    AppStarting
}

public enum WpfDispatcherPriority
{
    Inactive = 0,
    SystemIdle = 1,
    ApplicationIdle = 2,
    ContextIdle = 3,
    Background = 4,
    Input = 5,
    Loaded = 6,
    Render = 7,
    DataBind = 8,
    Normal = 9,
    Send = 10
}

[Flags]
public enum WpfDragDropEffects
{
    None = 0,
    Copy = 1,
    Move = 2,
    Link = 4
}

public enum WpfDragDropEventKind
{
    Drop = 0,
    DragEnter = 1,
    DragOver = 2,
    DragLeave = 3
}

/// <summary>Files and text, from a system that tells of nothing else.</summary>
public sealed class WpfDragDropData : IPortableClipboardData
{
    public WpfDragDropData(IReadOnlyList<string>? files = null, string? text = null)
    {
        Files = files ?? Array.Empty<string>();
        Text = text;
    }

    public IReadOnlyList<string> Files { get; }

    public string? Text { get; }

    public bool ContainsFiles => Files.Count > 0;

    public bool ContainsText => !string.IsNullOrEmpty(Text);

    IReadOnlyList<string> IPortableClipboardData.Formats =>
        [.. ContainsFiles ? ["FileDrop"] : Array.Empty<string>(), .. ContainsText ? ["UnicodeText"] : Array.Empty<string>()];

    object? IPortableClipboardData.GetData(string format) => format switch
    {
        "FileDrop" when ContainsFiles => Files.ToArray(),
        "UnicodeText" when ContainsText => Text,
        _ => null,
    };
}

public sealed class WpfDragDropEventArgs : EventArgs
{
    public WpfDragDropEventArgs(
        WpfDragDropEventKind kind,
        IPortableClipboardData data,
        WpfDragDropEffects allowedEffects = WpfDragDropEffects.Copy,
        WpfDragDropEffects acceptedEffect = WpfDragDropEffects.None,
        double x = 0,
        double y = 0)
    {
        ArgumentNullException.ThrowIfNull(data);

        Kind = kind;
        Data = data;
        AllowedEffects = allowedEffects;
        AcceptedEffect = acceptedEffect;
        X = x;
        Y = y;
    }

    public WpfDragDropEventKind Kind { get; }

    public IPortableClipboardData Data { get; }

    public WpfDragDropEffects AllowedEffects { get; }

    public WpfDragDropEffects AcceptedEffect { get; set; }

    public double X { get; }

    public double Y { get; }
}

public readonly record struct WpfMonitorInfo(
    string Name,
    int X,
    int Y,
    int Width,
    int Height,
    double DpiScale,
    bool IsPrimary)
{
    public int WorkAreaX { get; init; } = X;

    public int WorkAreaY { get; init; } = Y;

    public int WorkAreaWidth { get; init; } = Width;

    public int WorkAreaHeight { get; init; } = Height;

    public bool UsesLogicalCoordinates { get; init; }
}

public enum WpfWindowEventKind
{
    Activated,
    Deactivated,
    FilesDropped,
    Shown,
    Hidden,
    WindowPositionChanging,
    WindowPositionChanged,
    WindowSizeChanged,
    NonClientMouseMove,
    NonClientMouseDown,
    NonClientMouseUp,
    NonClientMouseDoubleClick,
    WindowStateChanged
}

public sealed class WpfWindowEventArgs : EventArgs
{
    public WpfWindowEventArgs(
        WpfWindowEventKind kind,
        IReadOnlyList<string>? files = null,
        int? left = null,
        int? top = null,
        int? width = null,
        int? height = null,
        WpfMouseButton button = WpfMouseButton.None,
        int hitTestCode = 0,
        int? screenX = null,
        int? screenY = null,
        ProGpuWpfWindowState? windowState = null)
    {
        Kind = kind;
        WindowState = windowState;
        Files = files ?? Array.Empty<string>();
        Left = left;
        Top = top;
        Width = width;
        Height = height;
        Button = button;
        HitTestCode = hitTestCode;
        ScreenX = screenX;
        ScreenY = screenY;
    }

    public WpfWindowEventKind Kind { get; }

    public IReadOnlyList<string> Files { get; }

    public int? Left { get; }

    public int? Top { get; }

    public int? Width { get; }

    public int? Height { get; }

    public WpfMouseButton Button { get; }

    public int HitTestCode { get; }

    public int? ScreenX { get; }

    public int? ScreenY { get; }

    public ProGpuWpfWindowState? WindowState { get; }
}

public enum WpfInputEventKind
{
    KeyDown,
    KeyUp,
    TextInput,
    MouseMove,
    MouseDown,
    MouseUp,
    MouseWheel,
    MouseLeave,
    MouseCancel
}

public enum WpfMouseButton
{
    None,
    Left,
    Right,
    Middle,
    XButton1,
    XButton2,
    Other
}

[Flags]
public enum WpfInputModifiers
{
    None = 0,
    Shift = 1,
    Control = 2,
    Alt = 4,
    Super = 8
}

public sealed class WpfInputEventArgs : EventArgs
{
    internal WpfInputEventArgs(PortablePointerInput input, WpfInputModifiers modifiers)
        : this(input.Kind switch
        {
            PortablePointerEventKind.Move or PortablePointerEventKind.Drag or PortablePointerEventKind.Enter => WpfInputEventKind.MouseMove,
            PortablePointerEventKind.Down => WpfInputEventKind.MouseDown,
            PortablePointerEventKind.Up => WpfInputEventKind.MouseUp,
            PortablePointerEventKind.Scroll => WpfInputEventKind.MouseWheel,
            PortablePointerEventKind.Leave => WpfInputEventKind.MouseLeave,
            PortablePointerEventKind.Cancel => WpfInputEventKind.MouseCancel,
            _ => throw new ArgumentOutOfRangeException(nameof(input))
        }, x: input.X, y: input.Y, deltaX: input.ScrollX, deltaY: input.ScrollY,
            button: input.Button switch
            {
                -1 => WpfMouseButton.None, 0 => WpfMouseButton.Left, 1 => WpfMouseButton.Right,
                2 => WpfMouseButton.Middle, 3 => WpfMouseButton.XButton1, 4 => WpfMouseButton.XButton2,
                _ => WpfMouseButton.Other
            }, modifiers: modifiers)
    {
        NativePointer = input;
    }

    public WpfInputEventArgs(
        WpfInputEventKind kind,
        string? key = null,
        int scanCode = 0,
        char? character = null,
        double x = 0,
        double y = 0,
        double deltaX = 0,
        double deltaY = 0,
        WpfMouseButton button = WpfMouseButton.None,
        WpfInputModifiers modifiers = WpfInputModifiers.None)
    {
        Kind = kind;
        Key = key;
        ScanCode = scanCode;
        Character = character;
        X = x;
        Y = y;
        DeltaX = deltaX;
        DeltaY = deltaY;
        Button = button;
        Modifiers = modifiers;
    }

    public WpfInputEventKind Kind { get; }

    public string? Key { get; }

    public int ScanCode { get; }

    public char? Character { get; }

    public double X { get; }

    public double Y { get; }

    public double DeltaX { get; }

    public double DeltaY { get; }

    public WpfMouseButton Button { get; }

    public WpfInputModifiers Modifiers { get; }

    public PortablePointerInput? NativePointer { get; }

    /// <summary>When a button went down or up by the system, in the range of Environment.TickCount; null if unknown.</summary>
    internal int? Timestamp { get; set; }

    internal WpfInputEventArgs WithPointerCoordinates(double x, double y, double deltaX, double deltaY)
    {
        var result = NativePointer is { } native
            ? new WpfInputEventArgs(native.WithCoordinates(x, y, deltaX, deltaY), Modifiers)
            : new WpfInputEventArgs(Kind, Key, ScanCode, Character, x, y, deltaX, deltaY, Button, Modifiers);
        result.Handled = Handled;
        result.Timestamp = Timestamp;
        return result;
    }

    public bool Handled { get; set; }
}
