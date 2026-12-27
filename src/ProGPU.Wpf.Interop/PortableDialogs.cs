using System.Numerics;

namespace ProGPU.Wpf.Interop;

/// <summary>What <c>MessageBox.Show</c> asks for. Buttons and icons have the numbers of Windows.</summary>
public sealed record PortableMessageBoxPage(string Text, string Caption)
{
    /// <summary>The button set: 0 for OK, 1 for OK and Cancel, up to 6 for Cancel, Try Again and Continue.</summary>
    public int Buttons { get; init; }

    /// <summary>16 error, 32 question, 48 warning, 64 information; 0 for none.</summary>
    public int Icon { get; init; }

    /// <summary>The number of the default button from 0.</summary>
    public int DefaultButton { get; init; }

    public bool RightToLeft { get; init; }

    public bool RightAlign { get; init; }

    public PortableDialogLook Look { get; init; } = new();
}

/// <summary>How dialogs look, from the theme of the application and the system.</summary>
public sealed record PortableDialogLook
{
    public double FontSize { get; init; } = 12;

    /// <summary>Light text on a dark background.</summary>
    public bool IsDark { get; init; }

    /// <summary>The colors of a high contrast scheme; null for the usual look.</summary>
    public PortableDialogContrastColors? HighContrast { get; init; }
}

/// <summary>Red, green, blue and alpha from 0 to 1.</summary>
public sealed record PortableDialogContrastColors(
    Vector4 Window, Vector4 Text, Vector4 Highlight, Vector4 HighlightText, Vector4 DisabledText, Vector4 Link);

/// <summary>Has the contents and the behavior of dialogs. The presentation framework gives them a window.</summary>
public interface IPortableDialogService
{
    /// <summary>Shows a message box and returns when it is closed.</summary>
    /// <returns>The number of the pressed button from 0, or -1 if the window or the thread ended without an answer.</returns>
    int ShowMessageBox(PortableMessageBoxPage page, IPortableDialogView view);
}

/// <summary>Gives windows of the presentation framework to the dialogs that a program shows itself.</summary>
public interface IPortableDialogViewFactory
{
    /// <summary>True for a window of the presentation framework.</summary>
    bool IsOwner(object owner);

    /// <summary>True while a window of the application is the active one.</summary>
    bool HasActiveWindow { get; }

    PortableDialogLook GetLook();

    /// <param name="owner">A window that is not visible counts as null, and null as the active window.</param>
    IPortableDialogView Create(object? owner);
}

/// <summary>The window of a dialog, in device-independent units.</summary>
public interface IPortableDialogView
{
    /// <summary>The largest contents that fit on the screen.</summary>
    PortableSize MaximumSize { get; }

    /// <summary>The fonts that the framework uses for a text, the one of its first character first.</summary>
    IReadOnlyList<PortableTextFont> GetFonts(string text);

    /// <summary>Called once, before anything else is changed or shown.</summary>
    void Attach(IPortableDialogContent content);

    void Update(string caption, PortableSize size, bool canClose);

    /// <summary>What the dialog shows has changed: it has to be drawn, and these are the parts for a screen reader.</summary>
    void Invalidate(IReadOnlyList<PortableDialogNode> nodes);

    /// <summary>Shows the window and returns when it has been closed.</summary>
    void RunModal();

    void Close();

    bool SetClipboardText(string text);
}

/// <summary>The keys of a dialog that are no characters.</summary>
public enum PortableDialogKey
{
    Enter,
    Space,
    Escape,
    Tab,
    Left,
    Right,
    Up,
    Down,
    Home,
    End,
    PageUp,
    PageDown,
    F1,
}

[Flags]
public enum PortableDialogModifiers
{
    None = 0,
    Shift = 1,
    Control = 2,
    Alt = 4,
    Command = 8,
}

/// <summary>What the window tells its dialog. Points are in the contents, from the top left corner.</summary>
public interface IPortableDialogContent
{
    void Draw(IPortableDialogCanvas canvas);

    /// <summary>The room for the contents has changed: a smaller surface, a keyboard on it.</summary>
    void SetMaximumSize(PortableSize size);

    /// <returns>True if the dialog used the key.</returns>
    bool KeyDown(PortableDialogKey key, PortableDialogModifiers modifiers, bool isRepeat);

    void KeyUp(PortableDialogKey key);

    /// <summary>A key that is a character, once for each press.</summary>
    bool CharacterDown(char character, PortableDialogModifiers modifiers, bool isRepeat);

    void PointerDown(PortablePoint point, bool isTouch);

    void PointerMove(PortablePoint point);

    void PointerUp(PortablePoint point);

    void PointerLeave();

    /// <summary>Positive steps go down.</summary>
    bool Wheel(double steps);

    /// <summary>The pointer or the keyboard went to another window.</summary>
    void CancelInput();

    /// <summary>Copies the text of the dialog.</summary>
    void Copy();

    /// <summary>The close button of the window. False when the window has to stay.</summary>
    bool Closing();

    /// <summary>The window is gone.</summary>
    void Closed();

    /// <summary>Presses a node, for a screen reader.</summary>
    bool Invoke(int nodeId);

    bool SetFocus(int nodeId);
}

public enum PortableDialogNodeKind
{
    Text,
    Heading,
    Button,
}

/// <param name="Id">For <see cref="IPortableDialogContent.Invoke"/>; -1 for a text.</param>
public readonly record struct PortableDialogNode(
    int Id, PortableDialogNodeKind Kind, string Name, PortableRect Bounds, bool IsEnabled, bool IsFocused);

public readonly record struct PortableDialogPen(Vector4 Color, double Thickness, bool HasRoundCaps, bool HasRoundJoins);

/// <summary>One font, one size. The positions are those of the glyph origins, from <see cref="Origin"/>.</summary>
public sealed record PortableDialogGlyphs(
    ushort[] Indices, Vector2[] Positions, PortablePoint Origin, double FontSize, Vector4 Color)
{
    /// <summary>The font object of the renderer.</summary>
    public required object NativeFont { get; init; }

    /// <summary>The font if it came from <see cref="IPortableDialogView.GetFonts"/>.</summary>
    public PortableTextFont? Font { get; init; }

    /// <summary>The file of a font that the renderer found by itself.</summary>
    public string? FontPath { get; init; }

    public int FaceIndex { get; init; }
}

/// <summary>The few operations a dialog is drawn with, so that any renderer of the framework can show it.</summary>
public interface IPortableDialogCanvas
{
    void DrawRectangle(Vector4? fill, PortableDialogPen? pen, PortableRect rect, double radius);

    void DrawEllipse(Vector4? fill, PortableDialogPen? pen, PortablePoint center, double radiusX, double radiusY);

    void DrawPath(Vector4? fill, PortableDialogPen? pen, PortableGeometryPath path);

    void DrawGlyphs(PortableDialogGlyphs glyphs);

    void PushClip(PortableRect rect);

    void PopClip();
}

public static partial class PortableWpfServiceRegistry
{
    private static readonly PortableDefaultServiceSlot<IPortableDialogService> s_dialogs = new();

    /// <summary>Null when no renderer has brought dialogs.</summary>
    public static IPortableDialogService? DialogService => s_dialogs.Current;

    public static IDisposable RegisterDialogService(IPortableDialogService service) => s_dialogs.Register(service);

    /// <summary>Installs the default without replacing an explicit service.</summary>
    public static void EnsureDialogService(IPortableDialogService service) => s_dialogs.EnsureDefault(service);

    private static readonly PortableDefaultServiceSlot<IPortableDialogViewFactory> s_dialogViews = new();

    /// <summary>Null when the presentation framework is not loaded.</summary>
    public static IPortableDialogViewFactory? DialogViews => s_dialogViews.Current;

    public static IDisposable RegisterDialogViews(IPortableDialogViewFactory views) => s_dialogViews.Register(views);

    /// <summary>Installs the default without replacing explicit views.</summary>
    public static void EnsureDialogViews(IPortableDialogViewFactory views) => s_dialogViews.EnsureDefault(views);
}
